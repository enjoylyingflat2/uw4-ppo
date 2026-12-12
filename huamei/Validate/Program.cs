// Validate the planner in the real Core: title -> Li Huamei opening (TrialPolicy) -> at sea after leaving Hangzhou,
// then sail to a target port either with our planner (optimal manual heading + legal best sail angle) or with the
// existing bot SeaNavigator. Compare actual ticks with the planner's prediction.
using Huamei;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Video;
using Uw4.Core.Flow;
using Uw4.Core.Sailing;
using Uw4.Core.Time;
using Uw4.Data;

string root = args[0]; int target = int.Parse(args[1]); string mode = args[2];   // mode: plan | nav
uint seed = args.Length > 3 ? uint.Parse(args[3]) : 20261124;
var data = BotSession.GameData.Load(root);
var s = HeadlessVideo.StartAtTitle(data, seed);
var bs = BotSession.Attach(s, data, "validate");
var log = new List<string>();
var policy = new TrialPolicy(bs, 3, log);
var driver = new TrialDriver(s, new SessionExecutor(s), signEveryStep: false);
var W = s.World;
SailingRules sail = bs.Queries.For(W).Sailing;
var shipsR = bs.Queries.For(W).Ships;
var planner = new Planner(SailTables.Load(data.DataDir), sail);

if (mode == "yardbig")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var yard = bs.Queries.For(W).Shipyard;
    foreach (int t in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 22, 24, 61, 62 })
    {
        IReadOnlyList<Uw4.Core.Text.ShipBuildSpec> specs;
        try { specs = yard.BuildableSpecs(t, 4); } catch { continue; }
        Console.WriteLine($"T{t} eco {W.Towns[t].EconomyDev} mil {W.Towns[t].MilitaryDev}: " + string.Join(" ", specs.Select(x => $"{x.Id}:{yard.AdjustShipPriceByMarket(t, yard.ShipTypeBaseCost(x.Id))}")));
    }
    return;
}
if (mode == "item")
{
    foreach (int i in new[] { 21, 148, 149, 150, 154 })
        Console.WriteLine($"ITEM {i} flags {W.Items[i].Flags} pos ({W.Items[i].PosX},{W.Items[i].PosY}) home {W.Items[i].HomeTownId}");
    return;
}
if (mode == "destroy")
{
    var kn = new Uw4.Bot.Graph.GameKnowledge(System.IO.Path.Combine(root, "data"), System.IO.Path.Combine(root, "saves"));
    for (int h = 0; h < 7; h++)
    {
        var g = Uw4.Bot.Graph.EventGraphBuilder.Build(kn, h);
        foreach (var kv in g.ByEvent)
            foreach (var e in kv.Value.Effects)
                if (e.Effect.Class == 9 || kv.Key is 255 or 267 or 296 or 288)
                    Console.WriteLine($"hero {h} E{kv.Key} pc {e.Pc} cls {e.Effect.Class} sub {e.Effect.Sub} {e.Effect.Summary} core={e.ReachableInCore}");
    }
    return;
}
if (mode == "req")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var rq = bs.Queries.For(W).Requests;
    var sl = Uw4.Core.Persistence.WorldRequests.Slots(W);
    Console.WriteLine($"hero level {rq.HeroLevel()}");
    for (int i = 0; i < Uw4.Core.Persistence.WorldRequests.PoolCount; i++)
    {
        var r = sl[i];
        if (r.IssuerTownId >= 97) continue;
        Console.WriteLine($"REQ {i} kind {r.Kind} {Uw4.Core.Rules.GuildRequestRules.KindNames[r.Kind]} issuer T{r.IssuerTownId} target T{r.TargetTownId} cid {r.CommodityId} crates {r.Crates} item {r.ItemId} reward {rq.Reward(r)}");
    }
    return;
}
if (mode == "rew")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var q = bs.Queries.For(W); var rq = q.Requests;
    int[] issuers = { 54, 59, 56, 47, 42, 0, 22, 34, 65 };
    int[] cids = { 25, 24, 56, 87 };
    foreach (int a in issuers)
    {
        var rows = new List<(long, string)>();
        for (int t = 0; t < 97; t++)
        {
            if (t == a) continue;
            int ra = Uw4.Core.Rules.TownQueries.RegionOf(W, a), rt = Uw4.Core.Rules.TownQueries.RegionOf(W, t);
            long D = Uw4.Core.Rules.GuildRequestRules.RegionDistance[Math.Clamp(ra, 0, 6), Math.Clamp(rt, 0, 6)];
            long d = rq.RouteSteps(a, t);
            long k0 = D * d * 1000, k7 = D * d * 1200;
            long k2 = cids.Max(c => D * ((long)q.Prices.GetSellPriceByArea(t, c, 4) * 3 * 5 / 2 + d * 1000));
            rows.Add((k2, $"T{a}->T{t} r{ra}->r{rt} D{D} d{d} doc {k0:N0} item {k7:N0} goods(3crates,best) {k2:N0}"));
        }
        foreach (var r in rows.OrderByDescending(x => x.Item1).Take(3)) Console.WriteLine("REW " + r.Item2);
    }
    return;
}
if (mode == "schem")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var ab = bs.Queries.For(W).Ability;
    int staffRoom = Uw4.Core.Rules.CrewRules.RoleToRoomType(2);
    var rows = new List<(int, string)>();
    for (int i = 0; i < 235; i++)
    {
        var pp = W.Persons[i];
        int sc = ab.GetPersonStat(i, 8, staffRoom, 0);
        int aim = ab.GetPersonStat(i, 6, 1, 0);
        int sw = ab.GetPersonStat(i, 5, 0, 0);
        bool leader = Enumerable.Range(0, 24).Any(f => W.Forces[f].LeaderPersonId == i && W.Forces[f].CapitalTownId < 97);
        rows.Add((sc, $"P{i} {pp.FirstName}{pp.LastName} force {pp.ForceId} state {pp.State} type {pp.PersonType} scheme {sc} aim {aim} sword {sw}{(leader ? " LEADER" : "")}"));
    }
    foreach (var r in rows.OrderByDescending(x => x.Item1).Take(40)) Console.WriteLine("SC " + r.Item2);
    for (int it = 0; it < W.Items.Length; it++)
    {
        var item = W.Items[it];
        if (item.EquipEffectType == 19 || item.EquipEffectType == 2 && false) Console.WriteLine($"SC item {it} effect {item.EquipEffectType} bonus {item.BonusValue} home T{item.HomeTownId} flags {item.Flags}");
    }
    var rb = bs.Queries.For(W);
    foreach (int t in new[] { 42, 38, 43, 0, 2, 5, 13, 54, 59, 47 })
        Console.WriteLine($"SC yard T{t} r{Uw4.Core.Rules.TownQueries.RegionOf(W, t)} build [{string.Join(" ", rb.Shipyard.BuildableSpecs(t, 4).Select(x => x.Id))}]");
    { int fl0 = W.Fleets[W.PlayerFleetId].ShipInstanceIds[0]; Console.WriteLine($"SC flagship {fl0} type {W.Ships[fl0].ShipTypeId} rooms [{string.Join(",", W.Ships[fl0].RoomTypes)}] cabins [{string.Join(",", W.FlagshipCabinPersonIds.Take(W.Ships[fl0].RoomTypes.Length))}]"); }
    foreach (int pid in new[] { 3, 13, 14, 15, 24 }) Console.WriteLine($"SC member P{pid} seaLv {Uw4.Core.Rules.AbilityRules.ExpLevel(W.Persons[pid].SeaExp)} tradeLv {Uw4.Core.Rules.AbilityRules.ExpLevel(W.Persons[pid].TradeExp)} scheme {ab.GetPersonStat(pid, 8, staffRoom, 0)} stats [{string.Join(",", W.Persons[pid].Stats)}] type {W.Persons[pid].PersonType}");
    foreach (int f in new[] { 4, 12, 16, 17, 19 }) { int L = W.Forces[f].LeaderPersonId; Console.WriteLine($"SC leader F{f} P{L} {W.Persons[L].FirstName} scheme {ab.GetPersonStat(L, 8, 0, 0)}"); }
    return;
}
if (mode == "hshare")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    foreach (int f in new[] { 4, 12, 16, 17, 19 })
    {
        var fo = W.Forces[f];
        var reg = Enumerable.Range(0, 7).Select(r => (int)fo.SeaAreaInfluence[r]).ToArray();
        var sum = new double[7];
        for (int t = 0; t < 97; t++)
        {
            var tw = W.Towns[t];
            foreach (var fs in tw.ForceShares)
            {
                if (fs.ForceId != f || fs.SharePercent == 0) continue;
                int r = Uw4.Core.Rules.TownQueries.RegionOf(W, t);
                int k = tw.EconomyDev + tw.MilitaryDev + 1000;
                sum[r] += fs.SharePercent * k / 2000.0;
                string others = string.Join(" ", tw.ForceShares.Where(x => x.ForceId != 255 && x.ForceId != f).Select(x => $"F{x.ForceId}:{x.SharePercent}"));
                Console.WriteLine($"HS F{f} T{t} r{r} share {fs.SharePercent} eco {tw.EconomyDev} mil {tw.MilitaryDev} inf/pt {k / 2000.0:F2} gold/inf {1000.0 * tw.EconomyDev / k:F0} cap={(t == fo.CapitalTownId)} others [{others}]");
            }
        }
        Console.WriteLine($"HS F{f} inf [{string.Join(",", reg)}] shareSum [{string.Join(",", sum.Select(x => x.ToString("F0")))}]");
    }
    return;
}
if (mode == "subj")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    int P = W.PlayerForceId;
    int totA = W.Forces[P].SeaAreaInfluence.Sum(x => (int)x);
    Console.WriteLine($"SUBJ player F{P} totInf {totA} inf [{string.Join(",", W.Forces[P].SeaAreaInfluence)}]");
    var abil = bs.Queries.For(W).Ability;
    foreach (int pid in Enumerable.Range(0, 235).Where(i => W.Persons[i].ForceId == P))
        Console.WriteLine($"SUBJ member P{pid} eloquence {abil.GetPersonStat(pid, 7, 0, 0)}");
    for (int f = 0; f < 24; f++)
    {
        var fo = W.Forces[f]; if (fo.CapitalTownId >= 97) continue;
        int totB = fo.SeaAreaInfluence.Sum(x => (int)x);
        int reg = Uw4.Core.Rules.TownQueries.RegionOf(W, fo.CapitalTownId);
        int capInf = W.Forces[P].SeaAreaInfluence[reg];
        long ratio = (totA + capInf * 4L) * 5 / Math.Max(1, totB);
        int fr = Uw4.Core.Rules.SchemeRules.Friendship(W, P, f);
        Console.WriteLine($"SUBJ F{f} cap T{fo.CapitalTownId} r{reg} totB {totB} capInf {capInf} ratio {ratio} friendship {fr} gold {fo.TreasuryGold}");
    }
    return;
}
if (mode == "house")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var q = bs.Queries.For(W);
    foreach (int f in new[] { 4, 12, 16, 17, 19 })
    {
        var fo = W.Forces[f];
        Console.WriteLine($"F{f} {fo.Name} treasury {fo.TreasuryGold} capital T{fo.CapitalTownId} leader P{fo.LeaderPersonId}");
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            var fl = W.Fleets[i];
            if (i == W.PlayerFleetId || fl.ShipInstanceIds[0] == 208) continue;
            if (fl.CommanderPersonId == 236 || W.Persons[fl.CommanderPersonId].ForceId != f) continue;
            var ships = fl.ShipInstanceIds.Where(c => c != 208).Select(c => $"{c}");
            Console.WriteLine($"   fleet {i} cmd P{fl.CommanderPersonId}{(fl.CommanderPersonId == fo.LeaderPersonId ? " LEADER" : "")} flags {fl.NavigationFlags} ships {string.Join(" ", ships)}");
        }
    }
    return;
}
if (mode == "inf")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var L = new List<string> { $"day {bs.ElapsedDays} player force {W.PlayerForceId} gold {W.Forces[W.PlayerForceId].TreasuryGold}" };
    for (int f = 0; f < W.Forces.Length && f < 24; f++)
    {
        var fo = W.Forces[f]; if (fo.CapitalTownId == 98) continue;
        L.Add($"F{f} cap T{fo.CapitalTownId} gold {fo.TreasuryGold} inf [{string.Join(",", fo.SeaAreaInfluence.Take(7))}] sum {fo.SeaAreaInfluence.Take(7).Sum(x => x)}");
    }
    for (int t = 0; t < 97; t++)
    {
        var tw = W.Towns[t]; var sh = tw.ForceShares;
        L.Add($"T{t} reg {Uw4.Core.Rules.TownQueries.RegionOf(W, t)} eco {tw.EconomyDev} mil {tw.MilitaryDev} shares {string.Join(" ", sh.Where(x => x.ForceId != 26 && x.ForceId != 255).Select(x => $"F{x.ForceId}:{x.SharePercent}"))}");
    }
    File.WriteAllLines("D:/UW4_PPO/huamei/notes/influence_day0.txt", L);
    Console.WriteLine("wrote influence_day0.txt"); return;
}
if (mode == "trade")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var rbk = bs.Queries.For(W);
    var L = new List<string> { "town\tslot\tcid\tname\tgrade\tbuy\tstock\tsupply\tbestSellTown\tbestSell\tratio\tsellTowns>2x" };
    using var cj = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "commodities.json")));
    var cname = new Dictionary<int, string>();
    foreach (var e in (cj.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array ? cj.RootElement : cj.RootElement.EnumerateObject().First().Value).EnumerateArray())
        cname[e.GetProperty("id").GetInt32()] = e.GetProperty("name").GetString()!;
    for (int t = 0; t < 97; t++)
        for (int sl = 0; sl < 5; sl++)
        {
            int cid = rbk.Specialty.GetSpecialtyCommodity(t, sl, true);
            int gr = rbk.Specialty.GetSpecialtyGrade(t, sl);
            if (cid == 106 || cid < 0 || gr >= 5) continue;
            uint buy = rbk.Prices.GetBuyPrice(t, cid, gr);
            int bestT = -1; uint best = 0; int n2 = 0;
            for (int u = 0; u < 97; u++)
            {
                if (u == t) continue;
                uint sp = rbk.Prices.GetSellPrice(u, cid, gr);
                if (sp > best) { best = sp; bestT = u; }
                if (sp > 2 * buy) n2++;
            }
            var ts = W.Towns[t].SpecialtySlots[sl];
            int supply = W.TownStatics[t].SpecialtySlots[sl].BaseSupply * (W.Towns[t].EconomyDev / 50 + 100) / 100;
            L.Add($"{t}\t{sl}\t{cid}\t{cname.GetValueOrDefault(cid, "?")}\t{gr}\t{buy}\t{ts.Stock}\t{supply}\t{bestT}\t{best}\t{(double)best / Math.Max(1, buy):F2}\t{n2}");
        }
    File.WriteAllLines("D:/UW4_PPO/huamei/notes/trade_day0.tsv", L);
    var S = new List<string>();
    foreach (var (cid, gr) in new[] { (60, 4), (61, 4), (0, 0) }.Take(0)) { }
    var items = L.Skip(1).Select(l => l.Split('\t')).Select(a => (cid: int.Parse(a[2]), gr: int.Parse(a[4]), name: a[3])).Distinct().ToList();
    S.Add("cid\tgrade\tname\t" + string.Join("\t", Enumerable.Range(0, 97).Select(u => $"T{u}")));
    foreach (var it in items) S.Add($"{it.cid}\t{it.gr}\t{it.name}\t" + string.Join("\t", Enumerable.Range(0, 97).Select(u => rbk.Prices.GetSellPrice(u, it.cid, it.gr))));
    File.WriteAllLines("D:/UW4_PPO/huamei/notes/trade_sell_day0.tsv", S);
    Console.WriteLine($"wrote trade_day0.tsv {L.Count - 1} rows"); return;
}
if (mode == "crew")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var rbk = bs.Queries.For(W);
    var ab = rbk.Ability;
    var fl = W.Fleets[W.PlayerFleetId];
    var ids = new HashSet<int>();
    foreach (var pid in W.FlagshipCabinPersonIds) if (pid != 236) ids.Add(pid);
    for (int pid = 0; pid < W.Persons.Length; pid++) if (W.GetPerson(pid).ForceId == W.PlayerForceId) ids.Add(pid);
    foreach (int it in new[] { 112, 113 })
        Console.WriteLine($"ITEM {it}: " + System.Text.Json.JsonSerializer.Serialize(W.Items[it], new System.Text.Json.JsonSerializerOptions { IncludeFields = true }));
    for (int pid = 0; pid < W.Persons.Length; pid++)
    {
        int ac; try { ac = ab.CalcAccountingCap(pid); } catch { continue; }
        var pp = W.GetPerson(pid);
        if (ac >= 150) Console.WriteLine($"CAND P{pid} acct {ac} force {pp.ForceId}");
    }
    foreach (var pid in ids.OrderBy(x => x))
        Console.WriteLine($"P{pid} force {W.GetPerson(pid).ForceId} acct {ab.CalcAccountingCap(pid)} purserRole? {(rbk.Crew.FindFlagshipRolePerson(3) == pid)}");
    return;
}
if (mode == "yard")
{
    for (int g = 0; g < 20000 && !(s.Screen.TopScreen == ScreenId.TownSceneView && s.Screen.Dialogs.Count == 0 && s.Screen.Event == null && (s.Screen.TownInfo?.TownId ?? -1) >= 0); g++)
    { var op0 = policy.Next(); var r0 = driver.Execute(op0); policy.Observe(op0, r0.Ok, r0.Reason); }
    var yard = bs.Queries.For(W).Shipyard;
    using var tj = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "town_statics.json")));
    var tn = tj.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("id").GetInt32(), e => e.GetProperty("name").GetString()!);
    var lines = new List<string> { $"day {bs.ElapsedDays} gold {W.Forces[W.PlayerForceId].TreasuryGold}" };
    for (int t = 0; t < W.Towns.Length && t < 100; t++)
    {
        if (!tn.ContainsKey(t)) continue;
        IReadOnlyList<Uw4.Core.Text.ShipBuildSpec> specs;
        try { specs = yard.BuildableSpecs(t, 4); } catch { continue; }
        var ids = specs.Select(x => x.Id).ToHashSet();
        string fast = string.Join(" ", new[] { 25, 7, 5, 14, 4, 1 }.Where(ids.Contains).Select(id => $"{id}:{yard.AdjustShipPriceByMarket(t, yard.ShipTypeBaseCost(id))}"));
        if (fast.Length > 0) lines.Add($"T{t} {tn[t]} eco {W.Towns[t].EconomyDev} mil {W.Towns[t].MilitaryDev} market {W.Towns[t].MarketFlag} -> {fast}");
    }
    File.WriteAllLines("D:/UW4_PPO/huamei/notes/yards_day0.txt", lines);
    Console.WriteLine($"wrote yards ({lines.Count - 1} towns)");
    return;
}
// 1) let the trial policy play until we are at sea
for (int g = 0; g < 20000 && s.Screen.TopScreen != ScreenId.OceanSceneView; g++)
{ var op = policy.Next(); var r = driver.Execute(op); policy.Observe(op, r.Ok, r.Reason); }
var fleet = W.Fleets[W.PlayerFleetId];
Console.WriteLine($"at sea: tick {W.WorldTick} day {bs.ElapsedDays} pos ({fleet.PosX},{fleet.PosY})");
using var tdoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(data.DataDir, "town_statics.json")));
var tel = tdoc.RootElement.EnumerateArray().First(e => e.GetProperty("id").GetInt32() == target);
string targetName = tel.GetProperty("name").GetString()!;
int teX = tel.GetProperty("sea_entry_x").GetInt32(), teY = tel.GetProperty("sea_entry_y").GetInt32();

Ship flag = W.Ships[fleet.ShipInstanceIds[0]];
var fleetShips = fleet.ShipInstanceIds.Where(id => id != 208).Select(id => W.Ships[id]).ToList();
planner.SetShip(shipsR.SailPower(flag), shipsR.RequiredCrew(flag), flag.SailorCount, fleetShips.Any(x => x.SpecialFlags == 0), fleetShips.Any(x => x.SpecialFlags == 7));
int layer = Calendar.At(W.WorldTick).MonthIndex <= 5 ? 0 : 1;
int goal = planner.Snap(teX, teY);
int start = planner.Snap(fleet.PosX, fleet.PosY);
var (dist0, _) = planner.Run(layer, start, W.WindAngleOffset, W.WindGustFlag, goal);
Console.WriteLine($"ship type {flag.ShipTypeId} rig {string.Join(",", flag.SailConfig)} power F{planner.P.Front} M{planner.P.Main} Mz{planner.P.Mizzen} L{planner.P.Lateen} crew {flag.SailorCount}/{shipsR.RequiredCrew(flag)} maxTurn {sail.MaxTurn()} wind off {W.WindAngleOffset} gust {W.WindGustFlag}");
Console.WriteLine($"PREDICTED ticks to {targetName}: {dist0[goal]:F0}");

var nav = new SeaNavigator(bs, bs.Queries, log);
var battle = new Uw4.Bot.Player.NavalBattleController(bs, nav, log, new Uw4.Bot.Player.CombatIntent());
int battles = 0;
if (mode == "nav") nav.SetDestination(SeaDestination.Town(W, target, "validate"));
uint t0 = W.WorldTick; int steps = 0, replans = 0, sailPress = 0;
List<int>? path = null; int lastPlanTick = -1; long lastFine = -1; uint lastFineTick = 0; int stuck = 0, unstick = 0;
const string GOAL = "驗證航線";
while (steps++ < 200000)
{
    var scr = s.Screen; var p = s.Pending;
    if (!bs.AtSea && scr.TownInfo?.TownId == target) break;
    TrialOp op;
    if (p?.Kind == PendingKind.YesNo)
    {
        string text = p.Text ?? data.Messages.Text(p.MsgId) ?? scr.YesNo?.Text ?? "";
        bool yes = text.Contains("停靠") ? text.Contains(targetName) : UiDriver.DefaultYesNo(new YesNoAsk(p.MsgId, text, scr.BaseScreen));
        op = new TrialOp(TrialOpKind.YesNo, null, yes, GOAL, text, "test");
    }
    else if (p?.Kind == PendingKind.EventDialog || p?.Kind == PendingKind.GameOver) op = new TrialOp(TrialOpKind.Submit, new AdvanceDialog(), false, GOAL, "event", "test");
    else if (p?.Kind == PendingKind.Menu) op = new TrialOp(TrialOpKind.Submit, UiDriver.MenuAction(p.Screen, -1), false, GOAL, "menu default", "test");
    else if (scr.Dialogs.Count > 0) op = new TrialOp(TrialOpKind.Dismiss, null, false, GOAL, "dismiss", "test");
    else if (scr.TopScreen == ScreenId.NavalBattleView || scr.NavalBattle != null && p?.Screen == ScreenId.NavalBattleView)
    {
        if (battles == 0 || steps % 500 == 0) Console.WriteLine($"  battle at tick {W.WorldTick}");
        battles++;
        var a = battle.NextAction(scr.NavalBattle);
        op = new TrialOp(TrialOpKind.Submit, a, false, GOAL, "battle", "test");
    }
    else if (scr.TopScreen == ScreenId.OceanSceneView && mode == "nav")
    {
        var a = nav.NextAction();
        op = new TrialOp(a is SailStep ? TrialOpKind.SeaStep : TrialOpKind.Submit, a, false, GOAL, "nav", "test", Sea: a is SailStep);
    }
    else if (scr.TopScreen == ScreenId.OceanSceneView && sail.IsHalfSail)
        op = new TrialOp(TrialOpKind.Submit, new ToggleHalfSail(false), false, GOAL, "full sail", "test");
    else if (scr.TopScreen == ScreenId.OceanSceneView && unstick > 0)
    { unstick--; op = new TrialOp(TrialOpKind.SeaStep, new SailStep(1), false, GOAL, "unstick", "test", Sea: true); if (unstick == 0) path = null; }
    else if (scr.TopScreen == ScreenId.OceanSceneView)
    {
        var fm = W.MobileShips[fleet.MobileShipIds[0]]; long fine = (long)fm.FinePosX * 100000 + fm.FinePosY;
        if (W.WorldTick != lastFineTick)
        {
            if (fine == lastFine) { if (++stuck >= 1) { unstick = 6; stuck = 0; continue; } } else stuck = 0;
            lastFine = fine; lastFineTick = W.WorldTick;
        }
        int fx = fleet.PosX, fy = fleet.PosY; int here = (fy / Planner.TP) * Planner.TW + fx / Planner.TP;
        int idx = path?.IndexOf(here) ?? -1;
        if (path == null || (idx < 0 && path.Select(t => Math.Abs(t % Planner.TW - fx / Planner.TP) + Math.Abs(t / Planner.TW - fy / Planner.TP)).Min() > 3) || (int)W.WorldTick - lastPlanTick > 48)
        {
            int lay = Calendar.At(W.WorldTick).MonthIndex <= 5 ? 0 : 1;
            var (_, prev) = planner.Run(lay, planner.Snap(fx, fy), W.WindAngleOffset, W.WindGustFlag, goal);
            path = new List<int>(); for (int v = goal; v >= 0; v = prev[v]) path.Add(v); path.Reverse();
            replans++; lastPlanTick = (int)W.WorldTick; idx = 0;
        }
        if (idx < 0)
        {   // nearest path node
            int bi = 0, bd = int.MaxValue;
            for (int k = 0; k < path.Count; k++) { int d = Math.Abs(path[k] % Planner.TW - fx / Planner.TP) + Math.Abs(path[k] / Planner.TW - fy / Planner.TP); if (d < bd) { bd = d; bi = k; } }
            idx = bi;
        }
        int wp = path[Math.Min(idx + 2, path.Count - 1)];
        int heading = sail.DirectionTo(fx, fy, (wp % Planner.TW) * Planner.TP + 8, (wp / Planner.TW) * Planner.TP + 8);
        // sail angle: best legal for the CURRENT heading
        var sea = sail.ConditionsAt(fx, fy);
        int cur = sail.FlagshipHeading;
        var (bsa, _) = planner.BestSail(cur, sea.WindAngle, sea.WindSpeed);
        int curSa = (sbyte)W.PlayerFleetSailAngle, want = (sbyte)(byte)bsa;
        if (Math.Abs(want - curSa) >= 4 && sailPress < 40)
        {
            op = new TrialOp(TrialOpKind.Submit, new TurnSail(want > curSa ? 4 : -4), false, GOAL, "sail", "test");
            sailPress++;
        }
        else { op = new TrialOp(TrialOpKind.SeaStep, new SailStep(1, heading), false, GOAL, "sail", "test", Sea: true); sailPress = 0; }
    }
    else
    {   // town / other screens on the way: let the trial policy handle (e.g. supply prompts) - log it
        Console.WriteLine($"unexpected screen {scr.TopScreen} pending {p?.Kind} at tick {W.WorldTick}");
        break;
    }
    if (steps % 200 == 0 || (W.WorldTick - t0) % 24 == 0 && op.Kind == TrialOpKind.SeaStep && steps < 3000)
        Console.WriteLine($"  t{W.WorldTick - t0} pos ({fleet.PosX},{fleet.PosY}) head {sail.FlagshipHeading} sa {(sbyte)W.PlayerFleetSailAngle} speed {sail.LastSpeed} top {s.Screen.TopScreen} op {op.Kind} {op.Action} pend {p?.Kind}");
    var rr = driver.Execute(op);
    if (!rr.Ok && op.Action is TurnSail) sailPress = 99;
}
var ps = s.Pending; var sc2 = s.Screen;
Console.WriteLine($"END state: top {sc2.TopScreen} base {sc2.BaseScreen} pending {ps?.Kind} {ps?.Screen} text {ps?.Text ?? data.Messages.Text(ps?.MsgId)} dialogs {sc2.Dialogs.Count} event {sc2.Event != null} atSea {bs.AtSea} pos ({fleet.PosX},{fleet.PosY}) tick {W.WorldTick}");
Console.WriteLine($"battle steps {battles}");
Console.WriteLine($"{mode}: arrived={(!bs.AtSea && s.Screen.TownInfo?.TownId == target)} ACTUAL ticks {W.WorldTick - t0} ({(W.WorldTick - t0) / 48.0:F1} d) steps {steps} replans {replans} town {s.Screen.TownInfo?.TownId}");

// ---- step 2 (optional): town ops after arrival, e.g. "abacus" = buy #112 at the guild, seat P13 as purser ----
if (args.Length > 4 && args[4] == "abacus" && s.Screen.TownInfo?.TownId == target)
{
    string Show() { var p2 = s.Pending; var sc = s.Screen; return $"top {sc.TopScreen} pend {p2?.Kind}/{p2?.Screen} panel {p2?.Panel?.GetType().Name} text {(p2?.Text ?? "").Replace("\n", " ")} dialogs {sc.Dialogs.Count} gold {W.Forces[W.PlayerForceId].TreasuryGold}"; }
    bool Do(PlayerAction a, string why)
    {
        var r = driver.Execute(new TrialOp(TrialOpKind.Submit, a, false, GOAL, why, "test"));
        Console.WriteLine($"  > {a} ({why}) ok={r.Ok} {r.Reason} | {Show()}");
        return r.Ok;
    }
    void Flush()
    {
        for (int k = 0; k < 50; k++)
        {
            var p3 = s.Pending;
            if (p3?.Kind == PendingKind.EventDialog) { Do(new AdvanceDialog(), "event"); continue; }
            if (s.Screen.Dialogs.Count > 0) { driver.Execute(new TrialOp(TrialOpKind.Dismiss, null, false, GOAL, "dismiss", "test")); continue; }
            break;
        }
    }
    Flush(); Console.WriteLine("in town: " + Show());
    Do(new EnterFacility(5), "guild"); Flush();
    Do(new SelectGuildMenu(0), "buy item"); Flush();
    Console.WriteLine("item window: " + Show());
    Console.WriteLine("  list: " + System.Text.Json.JsonSerializer.Serialize(s.Screen.ItemSelect, new System.Text.Json.JsonSerializerOptions { IncludeFields = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    var slotsR = Uw4.Core.Persistence.WorldRequests.Slots(W);
    for (int i = 0; i < Uw4.Core.Persistence.WorldRequests.PoolCount; i++) if (slotsR[i].IssuerTownId == 59 || slotsR[i].ItemId == 112) Console.WriteLine($"  request {i}: issuer {slotsR[i].IssuerTownId} kind {slotsR[i].Kind} item {slotsR[i].ItemId} target {slotsR[i].TargetTownId}");
    Console.WriteLine("  items home 59: " + string.Join(",", Enumerable.Range(0, W.Items.Length).Where(i => W.Items[i].HomeTownId == 59).Select(i => $"{i}(f{W.Items[i].Flags})")));
    Do(new SelectItemSlot(112), "abacus"); Flush();
    Do(new ConfirmItemInfo(), "buy"); 
    for (int k = 0; k < 10; k++)
    {
        var p4 = s.Pending;
        if (p4?.Kind == PendingKind.YesNo) { driver.Execute(new TrialOp(TrialOpKind.YesNo, null, true, GOAL, "yes", "test")); Console.WriteLine("  yes | " + Show()); continue; }
        if (s.Screen.Dialogs.Count > 0) { driver.Execute(new TrialOp(TrialOpKind.Dismiss, null, false, GOAL, "dismiss", "test")); continue; }
        break;
    }
    Do(new CancelItemSelect(), "close shelf"); Flush();
    Do(new SelectGuildMenu(3), "accept request"); Flush();
    Console.WriteLine("  request menu: " + Show());
    Do(UiDriver.MenuAction(ScreenId.GuildRequestMenu, 0), "pick row 0"); Flush();
    Do(UiDriver.MenuAction(ScreenId.RequestInfoView, 0), "decide");
    for (int k = 0; k < 10; k++)
    {
        var p5 = s.Pending;
        if (p5?.Kind == PendingKind.YesNo) { driver.Execute(new TrialOp(TrialOpKind.YesNo, null, true, GOAL, "yes", "test")); Console.WriteLine("  yes | " + Show()); continue; }
        if (s.Screen.Dialogs.Count > 0) { driver.Execute(new TrialOp(TrialOpKind.Dismiss, null, false, GOAL, "dismiss", "test")); continue; }
        break;
    }
    Do(new SelectGuildMenu(5), "leave guild"); Flush();
    const int PURSER = 13, ABACUS = 112;
    var rbq = bs.Queries.For(W);
    Do(new OpenDeck(), "deck");
    // seat P13 in the purser cabin (room type 3), taking him from the unassigned list if needed
    for (int k = 0; k < 20; k++)
    {
        var pp = s.Pending;
        if (s.Screen.Dialogs.Count > 0) { driver.Execute(new TrialOp(TrialOpKind.Dismiss, null, false, GOAL, "dismiss", "test")); continue; }
        if (pp?.Panel is DeckPanel deck)
        {
            if (!deck.Personnel) { Do(new DeckOp(DeckOpKind.ToggleMode), "personnel mode"); continue; }
            if (rbq.Crew.FindFlagshipRolePerson(3) == PURSER) break;
            var purserCab = deck.Slots.First(x => x.RoomType == 3);
            if (deck.HeldPersonId == PURSER)
            {
                Do(new DeckOp(DeckOpKind.Slot, purserCab.Slot), "place in purser cabin");
                if (s.Screen.Dialogs.Count > 0) { File.WriteAllText("D:/UW4_PPO/huamei/notes/_dlg.txt", System.Text.Json.JsonSerializer.Serialize(s.Screen.Dialogs, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })); break; }
                continue;
            }
            if (deck.HeldPersonId != 236) { Do(new DeckOp(DeckOpKind.Leave), "drop other"); continue; }
            var me13 = deck.Slots.FirstOrDefault(x => x.PersonId == PURSER);
            if (me13 != null) Do(new DeckOp(DeckOpKind.Slot, me13.Slot), "pick P13");
            else Do(new DeckOp(DeckOpKind.Unassigned), "open unassigned");
            continue;
        }
        Console.WriteLine($"  seat panel {pp?.Panel?.GetType().Name}: " + Show());
        if (pp?.Panel != null) { Do(new PanelOp(PanelOpKind.Pick, PURSER), "pick P13 from list"); continue; }
        break;
    }
    Console.WriteLine($"purser now P{rbq.Crew.FindFlagshipRolePerson(3)} | " + Show());
    // equip #112 on P13 (deck info mode -> person -> equip slot -> pick -> close -> yes)
    int stage = 0;
    for (int k = 0; k < 40; k++)
    {
        var pp = s.Pending;
        if (pp?.Kind == PendingKind.YesNo) { driver.Execute(new TrialOp(TrialOpKind.YesNo, null, true, GOAL, "yes equip", "test")); Console.WriteLine("  yes | " + Show()); continue; }
        if (s.Screen.Dialogs.Count > 0) { driver.Execute(new TrialOp(TrialOpKind.Dismiss, null, false, GOAL, "dismiss", "test")); continue; }
        switch (pp?.Panel)
        {
            case DeckPanel deck:
                if (stage >= 3) { k = 99; break; }
                if (deck.HeldPersonId != 236) { Do(new DeckOp(DeckOpKind.Leave), "drop held"); break; }
                if (deck.Personnel) { Do(new DeckOp(DeckOpKind.ToggleMode), "info mode"); break; }
                var sv = deck.Slots.FirstOrDefault(x => x.PersonId == PURSER);
                if (sv == null)
                {
                    Console.WriteLine("  P13 not on flagship deck; slots: " + string.Join(" ", deck.Slots.Select(x => $"[{x.Slot}:r{x.RoomType}:P{x.PersonId}]")));
                    Console.WriteLine($"  escortCaptain13 {bs.Queries.For(W).Deck.IsEscortCaptain(13)} fleet ships: " + string.Join(" ", W.Fleets[W.PlayerFleetId].ShipInstanceIds.Where(i => i != 208).Select(i => $"ship{i}")));
                    k = 99; break;
                }
                Do(new DeckOp(DeckOpKind.Slot, sv.Slot), "P13 info"); stage = 1; break;
            case PersonStatusPanel st:
                if (stage >= 2) { Do(new PanelOp(PanelOpKind.Close), "close status"); stage = 3; break; }
                var per = W.GetPerson(PURSER);
                int es = Enumerable.Range(2, 3).FirstOrDefault(i => i < per.EquippedItems.Length && per.EquippedItems[i] == 209, -1);
                Do(new PanelOp(PanelOpKind.EquipSlot, es), $"equip slot {es}"); stage = 2; break;
            case EquipListPanel list:
                if (list.Items.Any(x => x.ItemId == ABACUS)) Do(new PanelOp(PanelOpKind.Pick, ABACUS), "pick abacus");
                else { Console.WriteLine("  abacus not in list: " + string.Join(",", list.Items.Select(x => x.ItemId))); Do(new PanelOp(PanelOpKind.Close), "close list"); }
                break;
            case ItemDetailPanel:
                Do(new PanelOp(PanelOpKind.Close), "close detail (asks equip)"); break;
            default:
                Console.WriteLine("  panel? " + Show()); k = 99; break;
        }
    }
    Do(new DeckOp(DeckOpKind.Leave), "leave deck");
    Console.WriteLine($"FINAL purser P{rbq.Crew.FindFlagshipRolePerson(3)} acct {rbq.Ability.CalcAccountingCap(PURSER)} | " + Show());

    Console.WriteLine($"after buy: item112 flags {W.Items[112].Flags} home {W.Items[112].HomeTownId} | " + Show());
}
