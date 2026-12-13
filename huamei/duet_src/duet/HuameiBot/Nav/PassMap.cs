using Uw4.Core.Sailing;
using Uw4.Data;

namespace Uw4.Bot.Nav;

/// <summary>
/// 全世界 2500×1250 格（每格 16 像素）的可航行地圖與 A* 尋路。
/// 為什麼要自己尋路而不是只用 sail_routes 的航線：航線只連「港到港」，而且只有 200 條；
/// 探索未知港、去補給村、海上脫困、從任意位置返航都需要「任意點到任意點」繞陸地。
/// 地圖是靜態資料（world_cellclass.bin），整個行程只建一次、七位主角共用。
/// 格等級：0＝陸地（Core 的 IsPassable 為假）、1＝可航行但上下左右有陸地（沿岸，Core 的撞岸判定在格邊會擋）、2＝開闊海面。
/// </summary>
public sealed class PassMap
{
    public const int W = Uw4Constants.MAP_TILE_WIDTH;
    public const int H = Uw4Constants.MAP_TILE_HEIGHT;
    public const int Tile = Uw4Constants.MAP_TILE_PIXELS;

    private static readonly object BuildLock = new();
    private static PassMap? _shared;

    private readonly byte[] _level = new byte[W * H];

    // A* 工作陣列（每條執行緒一份、重用；以世代戳記代替每次清空 3 百萬格）。七位主角平行跑時各執行緒互不干擾。
    [ThreadStatic] private static int[]? _g;
    [ThreadStatic] private static int[]? _from;
    [ThreadStatic] private static int[]? _stamp;
    [ThreadStatic] private static bool[]? _closed;
    [ThreadStatic] private static int _gen;

    private PassMap(SailingRules sailing)
    {
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++) _level[y * W + x] = sailing.IsPassable(x, y) ? (byte)1 : (byte)0;
        }
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                if (_level[i] == 0) continue;
                bool clear = Raw(x - 1, y) && Raw(x + 1, y) && Raw(x, y - 1) && Raw(x, y + 1);
                if (clear) _level[i] = 2;
            }
        }
        MarkCramped();
    }

    /// <summary>
    /// Phase 3.9：狹窄水道（沿岸格、周圍 5×5 有 15 格以上是陸地）。A* 成本再 ×3——大阪灣西側的內海水道又窄又長，
    /// A* 因為「距離短」一直選它，實際航行在水道口卡住 40 天斷糧（華梅、拉斐爾種子 4）。真正的必經海峽沒有替代路線，照樣走得到。
    /// </summary>
    private readonly bool[] _cramped = new bool[W * H];

    private void MarkCramped()
    {
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                if (_level[i] != 1) continue;
                int land = 0;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        if ((dx != 0 || dy != 0) && !Raw(x + dx, y + dy)) land++;
                _cramped[i] = land >= 15;
            }
    }

    private static readonly bool NoCramped = Environment.GetEnvironmentVariable("UW4BOT_NOCRAMPED") == "1" || Uw4.Bot.Player.Phase39Flags.P39Off;

    /// <summary>取得（第一次呼叫時建立）共用地圖。</summary>
    public static PassMap Shared(SailingRules sailing)
    {
        lock (BuildLock) return _shared ??= new PassMap(sailing);
    }

    private bool Raw(int x, int y)
    {
        if (y < 0 || y >= H) return false;
        x = Wrap(x);
        return _level[y * W + x] != 0;
    }

    public static int Wrap(int x) => ((x % W) + W) % W;

    public int Level(int tx, int ty) => ty < 0 || ty >= H ? 0 : _level[ty * W + Wrap(tx)];

    public int LevelAtPixel(int px, int py) => Level(Math.DivRem(px, Tile).Quotient, Math.DivRem(py, Tile).Quotient);

    /// <summary>經度環繞的像素差（取近的一邊）。</summary>
    public static int WrapDx(int dx)
    {
        int ww = Uw4Constants.WORLD_PIXEL_WIDTH;
        if (dx < -ww / 2) dx += ww;
        if (dx > ww / 2) dx -= ww;
        return dx;
    }

    public static double PixelDistance(int ax, int ay, int bx, int by)
    {
        double dx = WrapDx(bx - ax), dy = by - ay;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>離 (px, py) 最近的可航行格（螺旋搜尋 radius 格內；優先開闊海面）。找不到回 null。</summary>
    public (int Tx, int Ty)? NearestSea(int px, int py, int radius = 24, int minLevel = 1)
    {
        int cx = px / Tile, cy = py / Tile;
        (int, int)? best = null;
        int bestD = int.MaxValue;
        for (int r = 0; r <= radius; r++)
        {
            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                    if (Level(cx + dx, cy + dy) < minLevel) continue;
                    int d = dx * dx + dy * dy;
                    if (d < bestD)
                    {
                        bestD = d;
                        best = (Wrap(cx + dx), cy + dy);
                    }
                }
            }
            if (best != null) return best;
        }
        return null;
    }

    /// <summary>
    /// A*（8 鄰、經度環繞）：開闊海面成本 10／14，沿岸格成本加倍三倍（讓路線離岸，避免 Core 的格邊撞岸）。
    /// 回傳像素座標的航點（已做視線平滑）；找不到路回 null。maxExpand 夾住最壞情況的耗時。
    /// </summary>
    public List<(int X, int Y)>? FindPath(int fromPx, int fromPy, int toPx, int toPy, int maxExpand = 2_500_000, IReadOnlySet<int>? avoid = null, IReadOnlySet<int>? forbidden = null, Func<int, int, int, double>? speedPx = null, double maxSpeed = 0)
    {
        (int, int)? s = NearestSea(fromPx, fromPy, 8) ;
        (int, int)? t = NearestSea(toPx, toPy, 24);
        if (s is not (int sx, int sy) || t is not (int tx, int ty)) return null;
        int start = sy * W + sx, goal = ty * W + tx;
        _g ??= new int[W * H];
        _from ??= new int[W * H];
        _stamp ??= new int[W * H];
        _closed ??= new bool[W * H];
        _gen++;
        if (_gen == int.MaxValue)
        {
            Array.Clear(_stamp!);
            _gen = 1;
        }
        var open = new PriorityQueue<int, int>();
        Touch(start, 0, -1);
        open.Enqueue(start, Heur(sx, sy, tx, ty));
        int expanded = 0;
        while (open.Count > 0)
        {
            int cur = open.Dequeue();
            if (_closed[cur]) continue;
            _closed[cur] = true;
            if (cur == goal) return speedPx != null ? SmoothTimed(Reconstruct(goal), forbidden, speedPx) : Smooth(Reconstruct(goal), forbidden);
            if (++expanded > maxExpand) return null;
            int cx = cur % W, cy = cur / W;
            int gc = _g[cur];
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = Wrap(cx + dx), ny = cy + dy;
                    if (ny < 0 || ny >= H) continue;
                    int lv = _level[ny * W + nx];
                    if (lv == 0) continue;
                    if (dx != 0 && dy != 0 && (Level(cx + dx, cy) == 0 || Level(cx, cy + dy) == 0)) continue;
                    int step = dx != 0 && dy != 0 ? 14 : 10;
                    // wind mode (UW4SR_WIND_ASTAR): cost = time at this cell and heading, scaled so the fastest open water stays 10/14 (keeps Heur admissible)
                    if (speedPx != null && maxSpeed > 0) step = (int)Math.Min(100_000, Math.Ceiling(step * maxSpeed / Math.Max(0.05 * maxSpeed, speedPx(nx * Tile + Tile / 2, ny * Tile + Tile / 2, DirOf(dx, dy)))));
                    if (lv == 1) step *= 3;
                    int ni = ny * W + nx;
                    if (!NoCramped && _cramped[ni]) step *= 3;
                    // 實跑卡住過的格（Core 的碰撞比這張圖細，某些岬角、海峽口實際過不去）：成本 ×12，盡量繞開但不封死。
                    if (avoid != null && avoid.Contains(ni)) step *= 12;
                    // 敵對 100% 獨佔港的 128px 砲擊警戒區：成本 ×250，強制繞行不擦邊觸發攻城死循環。
                    if (forbidden != null && forbidden.Contains(ni)) step *= 250;
                    int ng = gc + step;
                    if (_stamp[ni] == _gen && (_closed[ni] || _g[ni] <= ng)) continue;
                    Touch(ni, ng, cur);
                    open.Enqueue(ni, ng + Heur(nx, ny, tx, ty));
                }
            }
        }
        return null;
    }

    private void Touch(int i, int g, int from)
    {
        if (_stamp![i] != _gen)
        {
            _stamp[i] = _gen;
            _closed![i] = false;
        }
        _g![i] = g;
        _from![i] = from;
    }

    private static int Heur(int x, int y, int tx, int ty)
    {
        int dx = Math.Abs(x - tx);
        if (dx > W / 2) dx = W - dx;
        int dy = Math.Abs(y - ty);
        return 10 * Math.Max(dx, dy) + 4 * Math.Min(dx, dy);
    }

    private List<int> Reconstruct(int goal)
    {
        var list = new List<int>();
        for (int c = goal; c != -1; c = _from![c]) list.Add(c);
        list.Reverse();
        return list;
    }

    /// <summary>視線平滑：從目前點盡量往後找「整段都是開闊海面」看得到的格，減少轉舵次數。</summary>
    private List<(int X, int Y)> Smooth(List<int> cells) => Smooth(cells, null);

    private List<(int X, int Y)> Smooth(List<int> cells, IReadOnlySet<int>? forbidden)
    {
        var pts = new List<(int X, int Y)>();
        if (cells.Count == 0) return pts;
        int i = 0;
        pts.Add(Center(cells[0]));
        while (i < cells.Count - 1)
        {
            int best = i + 1;
            // 最多往前看 120 格（約 1900 像素），避免一次檢查太遠。
            for (int j = Math.Min(cells.Count - 1, i + 120); j > i + 1; j--)
            {
                if (LineClear(Center(cells[i]), Center(cells[j]), forbidden))
                {
                    best = j;
                    break;
                }
            }
            pts.Add(Center(cells[best]));
            i = best;
        }
        return pts;
    }

    /// <summary>Heading index 0..7 for a grid step (E, SE, S, SW, W, NW, N, NE order is irrelevant: the caller maps it).</summary>
    private static int DirOf(int dx, int dy) => (dx, dy) switch { (1, 0) => 0, (1, 1) => 1, (0, 1) => 2, (-1, 1) => 3, (-1, 0) => 4, (-1, -1) => 5, (0, -1) => 6, _ => 7 };

    /// <summary>Wind mode smoothing: merge a run of cells into one straight leg only when the straight leg is clear and not slower than the cell path.</summary>
    private List<(int X, int Y)> SmoothTimed(List<int> cells, IReadOnlySet<int>? forbidden, Func<int, int, int, double> speedPx)
    {
        var pts = new List<(int X, int Y)>();
        if (cells.Count == 0) return pts;
        double StepTime(int a, int b)
        {
            int ax = a % W, ay = a / W, bx = b % W, by = b / W;
            int dx = bx - ax; if (dx > 1) dx -= W; if (dx < -1) dx += W;
            int dy = by - ay;
            double len = (dx != 0 && dy != 0 ? 1.4142 : 1.0) * Tile;
            var c = Center(b);
            return len / Math.Max(0.01, speedPx(c.X, c.Y, DirOf(dx, dy)));
        }
        int i = 0;
        pts.Add(Center(cells[0]));
        while (i < cells.Count - 1)
        {
            int best = i + 1;
            for (int j = Math.Min(cells.Count - 1, i + 120); j > i + 1; j--)
            {
                var a = Center(cells[i]); var b = Center(cells[j]);
                if (!LineClear(a, b, forbidden)) continue;
                double tPath = 0;
                for (int k = i; k < j; k++) tPath += StepTime(cells[k], cells[k + 1]);
                double len = Math.Sqrt(Math.Pow(WrapDx(b.X - a.X), 2) + Math.Pow(b.Y - a.Y, 2));
                double ang = Math.Atan2(b.Y - a.Y, WrapDx(b.X - a.X));
                // speed of the straight leg: interpolate the two neighbouring octants (rounding to one octant can land on dead upwind
                // and reject a good merge, leaving a saw-tooth path), sampled at the wrapped midpoint.
                double o = ang / (Math.PI / 4), fl = Math.Floor(o), fr = o - fl;
                int o0 = (((int)fl) % 8 + 8) % 8, o1 = (o0 + 1) % 8;
                int mx = a.X + (int)(WrapDx(b.X - a.X) / 2), my = (a.Y + b.Y) / 2;
                double vLine = SmoothInterp ? speedPx(mx, my, o0) * (1 - fr) + speedPx(mx, my, o1) * fr
                                            : speedPx((a.X + b.X) / 2, (a.Y + b.Y) / 2, ((int)Math.Round(o) + 8) % 8); // 0=E,1=SE(y down),2=S,...
                double tLine = len / Math.Max(0.01, vLine);
                if (tLine <= tPath * 1.02) { best = j; break; }
            }
            pts.Add(Center(cells[best]));
            i = best;
        }
        return pts;
    }

    private static readonly bool SmoothInterp = Environment.GetEnvironmentVariable("UW4SR_SMOOTH_INTERP") == "1";

    private static (int X, int Y) Center(int cell) => ((cell % W) * Tile + Tile / 2, (cell / W) * Tile + Tile / 2);

    /// <summary>兩像素點連線（每 4 像素取樣）是否都在可航行、且起訖以外都在開闊海面。</summary>
    public bool LineClear((int X, int Y) a, (int X, int Y) b, IReadOnlySet<int>? forbidden = null)
    {
        int dx = WrapDx(b.X - a.X), dy = b.Y - a.Y;
        int n = Math.Max(1, (int)(Math.Sqrt((double)dx * dx + (double)dy * dy) / 4));
        for (int k = 0; k <= n; k++)
        {
            int x = a.X + dx * k / n, y = a.Y + dy * k / n;
            int lv = LevelAtPixel(Uw4Constants.WORLD_PIXEL_WIDTH + x, y);
            bool nearEnds = k <= 6 || k >= n - 6;
            if (lv == 0 || (lv == 1 && !nearEnds)) return false;
            if (forbidden != null && k > 0 && k < n)
            {
                int tx = Wrap((Uw4Constants.WORLD_PIXEL_WIDTH + x) / Tile), ty = y / Tile;
                if (ty >= 0 && ty < H && forbidden.Contains(ty * W + tx)) return false;
            }
        }
        return true;
    }
}
