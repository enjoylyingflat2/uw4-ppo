// Tick matrix between all ports (sea entry), villages and proof spots, for both season layers,
// using the shared, in-Core validated Planner (open-sea routing with coast allowed only near the source,
// legal sail angles, Core speed formula). Flagship: given ship type and rig, full crew.
// args: root out windOffset gust shipType rig(eg 13,13,13) eqBits threads
using System.Text.Json;
using Huamei;
using Uw4.Bot.Harness;
using Uw4.Bot.Video;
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
var tables = SailTables.Load(data.DataDir);
var ship = new Ship { ShipTypeId = (byte)shipType, SailConfig = rig, EquipmentFlags = (ushort)eqBits, RoomTypes = new byte[31], SpecialFlags = 13 };
int req = rb.Ships.RequiredCrew(ship);
SailPower P = rb.Ships.SailPower(ship);
Planner Make() { var p = new Planner(tables, rb.Sailing); p.SetShip(P, req, req, false, false); return p; }

// ---- points: ports (sea entry), villages, proof spots ----
var pts = new List<(string Name, int X, int Y)>();
using (var j = JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "town_statics.json"))))
    foreach (var e in j.RootElement.EnumerateArray()) pts.Add(($"T{e.GetProperty("id").GetInt32()} {e.GetProperty("name").GetString()}", e.GetProperty("sea_entry_x").GetInt32(), e.GetProperty("sea_entry_y").GetInt32()));
using (var j = JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "supply_villages.json"))))
    foreach (var e in j.RootElement.GetProperty("villages").EnumerateArray()) pts.Add(($"V{e.GetProperty("id").GetInt32()} {e.GetProperty("name").GetString()}", e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32()));
int[][] proof = { new[]{148,22552,3512}, new[]{149,22248,6536}, new[]{150,24424,10872}, new[]{151,25608,8328}, new[]{152,33736,8456}, new[]{153,32328,7784}, new[]{154,10888,8984}, new[]{21,20712,9992} };
foreach (var p in proof) pts.Add(($"P{p[0]}", p[1], p[2]));

var p0 = Make();
int[] node = pts.Select(p => p0.Snap(p.X, p.Y)).ToArray();
int n = pts.Count;
var ticks = new int[2][][];
var sw = System.Diagnostics.Stopwatch.StartNew();
var local = new ThreadLocal<Planner>(Make);
for (int layer = 0; layer < 2; layer++)
{
    var m = new int[n][]; ticks[layer] = m; int L = layer;
    Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
    {
        var (dist, _) = local.Value!.Run(L, node[i], windOffset, gust);
        m[i] = node.Select(v => float.IsInfinity(dist[v]) ? -1 : (int)Math.Round(dist[v])).ToArray();
    });
    Console.WriteLine($"layer {layer} done {sw.Elapsed.TotalSeconds:F0}s");
}
int unreachable = ticks[0].Sum(r => r.Count(x => x < 0));
var outObj = new { ship = shipType, rig, eqBits, windOffset, gust, sailPower = new[] { P.Front, P.Main, P.Mizzen, P.Lateen },
    points = pts.Select((p, i) => new { name = p.Name, x = p.X, y = p.Y, tile = node[i] }).ToArray(), ticks };
File.WriteAllText(outPath, JsonSerializer.Serialize(outObj, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
Console.WriteLine($"wrote {outPath}: {n} points, unreachable pairs (layer 0) {unreachable}");
