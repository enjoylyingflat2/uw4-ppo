// Time-optimal sailing on the real wind/current field.
// Core speed formula (SailingRules.CalcShipRawSpeed) is re-implemented natively for speed and checked against the
// real method (reflection, read-only) on random samples before use.
// Dijkstra on 16-px tiles with 16 move directions; output = tick matrix between ports, villages and proof spots,
// for both season layers (months 1-6 / 7-12). Flagship: given ship type with best rig, full crew, no rowing.
using System.Reflection;
using System.Text.Json;
using Uw4.Bot.Harness;
using Uw4.Bot.Video;
using Uw4.Core.Original;
using Uw4.Core.Sailing;
using Uw4.Data;

string root = args.Length > 0 ? args[0] : "D:/UW4_PPO_dottas";
string outPath = args.Length > 1 ? args[1] : "D:/UW4_PPO/huamei/notes/route_ticks.json";
int windOffset = args.Length > 2 ? int.Parse(args[2]) : 10;   // global daily offset, 0..20
int gust = args.Length > 3 ? int.Parse(args[3]) : 0;
int shipType = args.Length > 4 ? int.Parse(args[4]) : 25;
byte[] rig = args.Length > 5 ? args[5].Split(',').Select(byte.Parse).ToArray() : new byte[] { 13, 13, 13 };
int eqBits = args.Length > 6 ? int.Parse(args[6]) : 3;
int threads = args.Length > 7 ? int.Parse(args[7]) : 4;

var data = BotSession.GameData.Load(root);
var s = HeadlessVideo.StartAtTitle(data, 20261124);
var bs = BotSession.Attach(s, data, "route");
var rb = bs.Queries.For(s.World);
SailingRules sail = rb.Sailing;
var tables = SailTables.Load(data.DataDir);
const int TW = 2500, TH = 1250, TP = 16, CC = 800, CW = 50, CH = 25;

var ship = new Ship { ShipTypeId = (byte)shipType, SailConfig = rig, EquipmentFlags = (ushort)eqBits, RoomTypes = new byte[31], SpecialFlags = 13 };
ship.SailorCount = (ushort)rb.Ships.RequiredCrew(ship);
SailPower P = rb.Ships.SailPower(ship);
int[] dirT = Enumerable.Range(0, 256).Select(sail.Dir).ToArray();

int Thrust(int heading, int sa, int wa, int ws)
{
    int edi = P.Main + P.Front, ebp = P.Lateen + P.Mizzen;
    int absDiff = Math.Abs(heading - wa);
    if (absDiff < 32) { edi = P.Main * absDiff / 32 + P.Front; ebp = P.Lateen * absDiff / 32 + P.Mizzen; }
    int d1 = dirT[(sa + 64) & 255], d2 = dirT[(sa + heading - wa + 64) & 255];
    long raw = sa > 42 && sa < 214 ? (long)d1 * d2 * ebp * ws / 131072 : ((long)d1 * edi + ((long)ebp << 7)) * d2 * ws / 131072;
    return raw <= 0 ? 96 : (int)raw + ebp + 192;
}
int SpeedFrom(int thrust, int heading, int cd, int cs)
{
    long term = (long)dirT[(cd - heading + 64) & 255] * cs * thrust / 256;
    long sq = (long)thrust * thrust + (long)cs * cs + term;
    return (int)OriginalMath.ISqrtScaled((uint)Math.Clamp(sq, 0, uint.MaxValue), 1);
}

// ---- validate native formula against Core on random samples ----
MethodInfo calc = typeof(SailingRules).GetMethod("CalcShipRawSpeed", BindingFlags.Instance | BindingFlags.NonPublic)!;
var rnd = new Random(1); int bad = 0;
for (int i = 0; i < 3000; i++)
{
    int h = rnd.Next(256), sa = rnd.Next(256), wa = rnd.Next(256), ws = rnd.Next(6, 23), cd = rnd.Next(16) << 4, cs = rnd.Next(16);
    int core = (int)calc.Invoke(sail, new object?[] { ship, h, sa, false, 100, new SeaConditions(wa, ws, cd, cs), new List<Ship> { ship }, null, false })!;
    int mine = SpeedFrom(Thrust(h, sa, wa, ws), h, cd, cs);
    if (core != mine && bad++ < 5) Console.WriteLine($"MISMATCH h{h} sa{sa} wa{wa} ws{ws} cd{cd} cs{cs}: core {core} mine {mine}");
}
Console.WriteLine($"formula check: {3000 - bad}/3000 match");
if (bad > 0) return;

// ---- 16 move directions ----
(int dx, int dy)[] moves = { (0,-1),(1,-2),(1,-1),(2,-1),(1,0),(2,1),(1,1),(1,2),(0,1),(-1,2),(-1,1),(-2,1),(-1,0),(-2,-1),(-1,-1),(-1,-2) };
int[] mHead = moves.Select(m => ((int)Math.Round(Math.Atan2(m.dx, -m.dy) / (2 * Math.PI) * 256) + 256) & 255).ToArray();
double[] mLen = moves.Select(m => TP * Math.Sqrt(m.dx * m.dx + m.dy * m.dy)).ToArray();

// best thrust per (move dir, wind angle, wind speed): manual sail angle chosen freely
int[,,] bestT = new int[16, 256, 32];
Parallel.For(0, 16, d => { for (int wa = 0; wa < 256; wa++) for (int ws = 0; ws < 32; ws++) { int b = 0; for (int sa = 0; sa < 256; sa++) { if (sa > 63 && sa < 193) continue; b = Math.Max(b, Thrust(mHead[d], sa, wa, ws)); } /* legal sail angles -63..63 (SailingRules.LinkedSailAngle) */ bestT[d, wa, ws] = b; } });

bool Pass(int tx, int ty) { if (ty < 0 || ty >= TH) return false; tx = ((tx % TW) + TW) % TW; return tables.CellClass(tx, ty) != 2; }
// per layer, per tile, per dir: ticks to make the move (or +inf)
float[][] cost = new float[2][];
for (int layer = 0; layer < 2; layer++)
{
    var c = new float[TW * TH * 16]; cost[layer] = c; int L = layer;
    Parallel.For(0, TH, new ParallelOptions { MaxDegreeOfParallelism = threads }, ty =>
    {
        int gy = Math.Min(ty * TP / CC, CH - 1);
        for (int tx = 0; tx < TW; tx++)
        {
            int baseI = (ty * TW + tx) * 16;
            if (!Pass(tx, ty)) { for (int d = 0; d < 16; d++) c[baseI + d] = float.PositiveInfinity; continue; }
            int gx = Math.Min(tx * TP / CC, CW - 1);
            ushort w = tables.Climate(L, gx, gy); ushort cu = tables.Current(gx, gy);
            int wa = (windOffset + ((w & 15) << 4)) & 255, ws = gust + ((w >> 4) & 15) + 6;
            int cd = (cu & 15) << 4, cs = (cu >> 4) & 15;
            for (int d = 0; d < 16; d++)
            {
                var (dx, dy) = moves[d];
                bool ok = Pass(tx + dx, ty + dy) && (Math.Abs(dx) + Math.Abs(dy) < 3 || (Pass(tx + Math.Sign(dx), ty) || Pass(tx, ty + Math.Sign(dy))) && Pass(tx + dx / (Math.Abs(dx) == 2 ? 2 : 1), ty + dy / (Math.Abs(dy) == 2 ? 2 : 1)));
                if (!ok) { c[baseI + d] = float.PositiveInfinity; continue; }
                int sp = SpeedFrom(bestT[d, wa, ws], mHead[d], cd, cs);
                c[baseI + d] = (float)(mLen[d] * 128.0 / Math.Max(sp, 1));
            }
        }
    });
}

// ---- points: ports (sea entry), villages, proof spots ----
var pts = new List<(string Name, int X, int Y)>();
using (var j = JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "town_statics.json"))))
    foreach (var e in j.RootElement.EnumerateArray()) pts.Add(($"T{e.GetProperty("id").GetInt32()} {e.GetProperty("name").GetString()}", e.GetProperty("sea_entry_x").GetInt32(), e.GetProperty("sea_entry_y").GetInt32()));
using (var j = JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "supply_villages.json"))))
    foreach (var e in j.RootElement.GetProperty("villages").EnumerateArray()) pts.Add(($"V{e.GetProperty("id").GetInt32()} {e.GetProperty("name").GetString()}", e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32()));
int[][] proof = { new[]{148,22552,3512}, new[]{149,22248,6536}, new[]{150,24424,10872}, new[]{151,25608,8328}, new[]{152,33736,8456}, new[]{153,32328,7784}, new[]{154,10888,8984} };
foreach (var p in proof) pts.Add(($"P{p[0]}", p[1], p[2]));

int Snap(int x, int y)
{
    int tx0 = x / TP, ty0 = y / TP;
    for (int r = 0; r < 40; r++)
        for (int dy = -r; dy <= r; dy++) for (int dx = -r; dx <= r; dx++)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
            int tx = ((tx0 + dx) % TW + TW) % TW, ty = ty0 + dy;
            if (Pass(tx, ty) && tables.CellClass(tx, ty) == 0 || r > 3 && Pass(tx, ty)) return ty * TW + tx;
        }
    return ty0 * TW + tx0;
}
int[] node = pts.Select(p => Snap(p.X, p.Y)).ToArray();

float[] Dijkstra(int layer, int src)
{
    var dist = new float[TW * TH]; Array.Fill(dist, float.PositiveInfinity);
    var pq = new PriorityQueue<int, float>();
    dist[src] = 0; pq.Enqueue(src, 0);
    float[] c = cost[layer];
    while (pq.TryDequeue(out int u, out float du))
    {
        if (du > dist[u]) continue;
        int ux = u % TW, uy = u / TW, bi = u * 16;
        for (int d = 0; d < 16; d++)
        {
            float w = c[bi + d]; if (float.IsInfinity(w)) continue;
            int vx = ((ux + moves[d].dx) % TW + TW) % TW, vy = uy + moves[d].dy;
            int v = vy * TW + vx; float nd = du + w;
            if (nd < dist[v]) { dist[v] = nd; pq.Enqueue(v, nd); }
        }
    }
    return dist;
}

int n = pts.Count;
var ticks = new int[2][][];
var sw = System.Diagnostics.Stopwatch.StartNew();
for (int layer = 0; layer < 2; layer++)
{
    var m = new int[n][]; ticks[layer] = m; int L = layer;
    Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
    {
        var dist = Dijkstra(L, node[i]);
        m[i] = node.Select(v => float.IsInfinity(dist[v]) ? -1 : (int)Math.Round(dist[v])).ToArray();
    });
    Console.WriteLine($"layer {layer} done {sw.Elapsed.TotalSeconds:F0}s");
}
var outObj = new { ship = shipType, rig, eqBits, windOffset, gust, sailPower = new[] { P.Front, P.Main, P.Mizzen, P.Lateen },
    points = pts.Select((p, i) => new { name = p.Name, x = p.X, y = p.Y, tile = node[i] }).ToArray(), ticks };
File.WriteAllText(outPath, JsonSerializer.Serialize(outObj, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
Console.WriteLine($"wrote {outPath}: {n} points");
