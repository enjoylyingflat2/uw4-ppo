// Shared sailing planner: native copy of the Core speed formula (checked against SailingRules.CalcShipRawSpeed)
// plus Dijkstra on 16-px tiles with 16 move directions over the real wind/current field.
using System.Reflection;
using Uw4.Core.Original;
using Uw4.Core.Sailing;
using Uw4.Data;

namespace Huamei;

public sealed class Planner
{
    public const int TW = 2500, TH = 1250, TP = 16, CC = 800, CW = 50, CH = 25;
    public static readonly (int dx, int dy)[] Moves = { (0,-1),(1,-2),(1,-1),(2,-1),(1,0),(2,1),(1,1),(1,2),(0,1),(-1,2),(-1,1),(-2,1),(-1,0),(-2,-1),(-1,-1),(-1,-2) };
    public static readonly int[] MoveHeading = Moves.Select(m => ((int)Math.Round(Math.Atan2(m.dx, -m.dy) / (2 * Math.PI) * 256) + 256) & 255).ToArray();
    static readonly double[] MoveLen = Moves.Select(m => TP * Math.Sqrt(m.dx * m.dx + m.dy * m.dy)).ToArray();

    readonly ISailTables _t;
    readonly int[] _dir;
    public SailPower P;
    public int CrewNum = 1, CrewDen = 1;      // speed * num / den for crew shortage
    public int FleetPctNum = 1, FleetPctDen = 1;

    public Planner(ISailTables tables, SailingRules sail) { _t = tables; _dir = Enumerable.Range(0, 256).Select(sail.Dir).ToArray(); }

    public void SetShip(SailPower p, int required, int crew, bool anyFlag0, bool anyFlag7)
    {
        P = p;
        if (required > 0 && crew < required) { CrewNum = required + crew; CrewDen = 2 * required; } else { CrewNum = CrewDen = 1; }
        FleetPctNum = 1; FleetPctDen = 1;
        if (anyFlag0) { FleetPctNum = 11; FleetPctDen = 10; }   // approx of speed += speed/10
        if (anyFlag7) { FleetPctNum *= 4; FleetPctDen *= 5; }
    }

    public static bool LegalSail(int sa) => !(sa > 63 && sa < 193);

    public int Thrust(int heading, int sa, int wa, int ws)
    {
        int edi = P.Main + P.Front, ebp = P.Lateen + P.Mizzen;
        int absDiff = Math.Abs(heading - wa);
        if (absDiff < 32) { edi = P.Main * absDiff / 32 + P.Front; ebp = P.Lateen * absDiff / 32 + P.Mizzen; }
        int d1 = _dir[(sa + 64) & 255], d2 = _dir[(sa + heading - wa + 64) & 255];
        long raw = sa > 42 && sa < 214 ? (long)d1 * d2 * ebp * ws / 131072 : ((long)d1 * edi + ((long)ebp << 7)) * d2 * ws / 131072;
        return raw <= 0 ? 96 : (int)raw + ebp + 192;
    }

    public int Speed(int thrust, int heading, int cd, int cs)
    {
        long term = (long)_dir[(cd - heading + 64) & 255] * cs * thrust / 256;
        long sq = (long)thrust * thrust + (long)cs * cs + term;
        int sp = (int)OriginalMath.ISqrtScaled((uint)Math.Clamp(sq, 0, uint.MaxValue), 1);
        sp = sp * CrewNum / CrewDen;
        return sp * FleetPctNum / FleetPctDen;
    }

    public (int sa, int thrust) BestSail(int heading, int wa, int ws)
    {
        int best = -1, bsa = 0;
        for (int sa = 0; sa < 256; sa++) { if (!LegalSail(sa)) continue; int th = Thrust(heading, sa, wa, ws); if (th > best) { best = th; bsa = sa; } }
        return (bsa, best);
    }

    public bool Pass(int tx, int ty) { if (ty < 0 || ty >= TH) return false; tx = ((tx % TW) + TW) % TW; return _t.CellClass(tx, ty) != 2; }

    public (int wa, int ws, int cd, int cs) Sea(int layer, int tx, int ty, int windOffset, int gust)
    {
        int gx = Math.Min(Math.Max(tx, 0) * TP / CC, CW - 1), gy = Math.Min(Math.Max(ty, 0) * TP / CC, CH - 1);
        ushort w = _t.Climate(layer, gx, gy); ushort cu = _t.Current(gx, gy);
        return ((windOffset + ((w & 15) << 4)) & 255, gust + ((w >> 4) & 15) + 6, (cu & 15) << 4, (cu >> 4) & 15);
    }

    // Coast tiles (class 1) have extra edge collision in Core: they stay passable (straits are coast), but cost
    // CoastPenalty x unless near the endpoints, so routes keep off the shore where open sea exists.
    int _sx, _sy, _gx = -999, _gy = -999;
    public int CoastRadius = 1;
    bool Open(int tx, int ty)
    {
        if (ty < 0 || ty >= TH) return false;
        int wx = ((tx % TW) + TW) % TW;
        byte c = _t.CellClass(wx, ty);
        if (c == 0) return true;
        return c != 2;
    }
    // Core IsBlocked: a coast tile blocks only within 5 px of an edge whose orthogonal neighbour is land.
    // So coast tiles with no land neighbour are as good as open sea; the others are kept for straits/ports.
    public float CoastPenalty = 3f;
    float TileMul(int tx, int ty)
    {
        int wx = ((tx % TW) + TW) % TW;
        if (_t.CellClass(wx, ty) != 1 || Near(wx, ty, _sx, _sy) || Near(wx, ty, _gx, _gy)) return 1f;
        bool landNb = !Pass(wx - 1, ty) || !Pass(wx + 1, ty) || !Pass(wx, ty - 1) || !Pass(wx, ty + 1);
        return landNb ? CoastPenalty : 1f;
    }
    bool Near(int x, int y, int cx, int cy) { int dx = Math.Abs(x - cx); dx = Math.Min(dx, TW - dx); return dx <= CoastRadius && Math.Abs(y - cy) <= CoastRadius; }
    bool MoveOk(int tx, int ty, int d)
    {
        var (dx, dy) = Moves[d];
        if (!Open(tx + dx, ty + dy)) return false;
        if (Math.Abs(dx) + Math.Abs(dy) == 1) return true;
        if (Math.Abs(dx) == 1 && Math.Abs(dy) == 1) return Open(tx + dx, ty) && Open(tx, ty + dy);   // no corner cutting
        return Open(tx + dx / (Math.Abs(dx) == 2 ? 2 : 1), ty + dy / (Math.Abs(dy) == 2 ? 2 : 1));
    }

    /// <summary>Dijkstra from src tile; returns ticks to every tile and predecessor (tile index), wind fixed per call.</summary>
    public (float[] dist, int[] prev) Run(int layer, int src, int windOffset, int gust, int stopAt = -1)
    {
        var bestT = new int[16, 256, 32];
        for (int d = 0; d < 16; d++) for (int wa = 0; wa < 256; wa++) for (int ws = 0; ws < 32; ws++) bestT[d, wa, ws] = -1;
        _sx = src % TW; _sy = src / TW;
        if (stopAt >= 0) { _gx = stopAt % TW; _gy = stopAt / TW; } else { _gx = _gy = -999; }
        var dist = new float[TW * TH]; Array.Fill(dist, float.PositiveInfinity);
        var prev = new int[TW * TH]; Array.Fill(prev, -1);
        var pq = new PriorityQueue<int, float>();
        dist[src] = 0; pq.Enqueue(src, 0);
        while (pq.TryDequeue(out int u, out float du))
        {
            if (du > dist[u]) continue;
            if (u == stopAt) break;
            int ux = u % TW, uy = u / TW;
            if (!Pass(ux, uy)) continue;
            var (wa, ws, cd, cs) = Sea(layer, ux, uy, windOffset, gust);
            for (int d = 0; d < 16; d++)
            {
                if (!MoveOk(ux, uy, d)) continue;
                int th = bestT[d, wa, ws];
                if (th < 0) th = bestT[d, wa, ws] = BestSail(MoveHeading[d], wa, ws).thrust;
                int sp = Math.Max(1, Speed(th, MoveHeading[d], cd, cs));
                float w = (float)(MoveLen[d] * 128.0 / sp);
                int vx = ((ux + Moves[d].dx) % TW + TW) % TW, vy = uy + Moves[d].dy;
                w *= TileMul(vx, vy);
                int v = vy * TW + vx; float nd = du + w;
                if (nd < dist[v]) { dist[v] = nd; prev[v] = u; pq.Enqueue(v, nd); }
            }
        }
        return (dist, prev);
    }

    public int Snap(int x, int y)
    {
        int tx0 = x / TP, ty0 = y / TP;
        for (int r = 0; r < 40; r++)
            for (int dy = -r; dy <= r; dy++) for (int dx = -r; dx <= r; dx++)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                int tx = ((tx0 + dx) % TW + TW) % TW, ty = ty0 + dy;
                if (Pass(tx, ty)) return ty * TW + tx;
            }
        return ty0 * TW + tx0;
    }

    public static MethodInfo CoreSpeed => typeof(SailingRules).GetMethod("CalcShipRawSpeed", BindingFlags.Instance | BindingFlags.NonPublic)!;
}
