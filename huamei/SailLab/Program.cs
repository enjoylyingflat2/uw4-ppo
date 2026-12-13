// Sail lab: ship speed polars from the real Core formula (SailingRules.CalcShipRawSpeed via reflection, read-only).
// For every ship type and every legal sail rig (masts that exist: square/lateen, top sail, jib; hull bit 0 for medium/large, bit 1 for large only),
// compute speed (fine px/tick) vs relative wind direction, with best manual sail angle and with auto trim.
using System.Reflection;
using Uw4.Bot.Harness;
using Uw4.Bot.Video;
using Uw4.Core.Sailing;
using Uw4.Data;

string root = args.Length > 0 ? args[0] : "D:/UW4_PPO_dottas";
int windSpeed = args.Length > 1 ? int.Parse(args[1]) : 12;
var data = BotSession.GameData.Load(root);
var s = HeadlessVideo.StartAtTitle(data, 20261124);
var bs = BotSession.Attach(s, data, "saillab");
var rb = bs.Queries.For(s.World);
var sail = rb.Sailing; var shipsR = rb.Ships;
MethodInfo calc = typeof(SailingRules).GetMethod("CalcShipRawSpeed", BindingFlags.Instance | BindingFlags.NonPublic)!;
int Speed(Ship sh, int heading, int sailAngle, SeaConditions sea) =>
    (int)calc.Invoke(sail, new object?[] { sh, heading, sailAngle, false, 100, sea, new List<Ship> { sh }, null, false })!;

var types = data.Texts.ShipTypeStats;
using var jdoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "ship_types.json")));
var jt = jdoc.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("id").GetInt32(), e => (Name: e.GetProperty("name").GetString()!, Sail: e.GetProperty("sail_config").EnumerateArray().Select(x => (byte)x.GetInt32()).ToArray()));
var rows = new List<string>();
Console.WriteLine($"wind speed {windSpeed}; speed unit = fine px/tick (128 fine = 1 px; 48 ticks/day)");
Console.WriteLine("type name | rig | best-manual mean / min / max | auto mean | px/day manual mean");
foreach (var kv in types.OrderBy(k => k.Key))
{
    int tid = kv.Key; var st = kv.Value;
    byte[] baseSail = jt[tid].Sail;
    var masts = Enumerable.Range(0, 3).Where(p => (baseSail[p] & 1) != 0).ToArray();
    double bestMean = -1; string bestRig = ""; int bMin = 0, bMax = 0; double bAuto = 0;
    int nOpt = 1 << (3 * masts.Length + 2);
    for (int code = 0; code < nOpt; code++)
    {
        var sc = new byte[3];
        for (int p = 0; p < 3; p++) sc[p] = (byte)(baseSail[p] & 1);
        for (int i = 0; i < masts.Length; i++)
        {
            int c = (code >> (3 * i)) & 7;
            sc[masts[i]] |= (byte)(((c & 1) != 0 ? 2 : 0) | ((c & 2) != 0 ? 4 : 0) | ((c & 4) != 0 ? 8 : 0));
        }
        int eq = (code >> (3 * masts.Length)) & 3;
        // Core remodel (RemodelSession.ApplyHullControl): bow sail bit 0 only size class >= 1, stern sail bit 1 only size class 2
        int size = shipsR.SizeClass(new Ship { ShipTypeId = (byte)tid });
        if ((eq & 1) != 0 && size < 1 || (eq & 2) != 0 && size < 2) continue;
        var sh = new Ship { ShipTypeId = (byte)tid, SailConfig = sc, EquipmentFlags = (ushort)eq, RoomTypes = new byte[31], SpecialFlags = 13 };
        sh.SailorCount = (ushort)shipsR.RequiredCrew(sh);
        long sum = 0, sumAuto = 0; int mn = int.MaxValue, mx = 0;
        for (int rel = 0; rel < 256; rel += 4)
        {
            var sea = new SeaConditions(rel, windSpeed, 0, 0);
            int best = 0;
            for (int a = 0; a < 256; a++) best = Math.Max(best, Speed(sh, 0, a, sea));
            int auto = Speed(sh, 0, (byte)((sbyte)(byte)(rel & 255) / 2), sea);
            sum += best; sumAuto += auto; mn = Math.Min(mn, best); mx = Math.Max(mx, best);
        }
        double mean = sum / 64.0;
        if (mean > bestMean) { bestMean = mean; bestRig = string.Join(",", sc) + $" eq{eq}"; bMin = mn; bMax = mx; bAuto = sumAuto / 64.0; }
    }
    string line = $"{tid,2} size{shipsR.SizeClass(new Ship { ShipTypeId = (byte)tid })} {jt[tid].Name} | {bestRig} | {bestMean:F0} / {bMin} / {bMax} | {bAuto:F0} | {bestMean * 48 / 128:F0}";
    Console.WriteLine(line); rows.Add(line);
}
