using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// claude line, B (TAS) full route: money from the Hangzhou plaza engine and influence from dice-aligned treats cost no
/// game days, so the route is ordered purely by geography: East Asia front half, then west round India, Africa, the
/// Mediterranean, the North Sea and the New World, back through Basra and South-East Asia, and the East Asia tail
/// (Osaka gate, Korf, #153) last before the Hangzhou ending. Steps that are not ready are skipped (see AdvanceRoute).
/// </summary>
public sealed partial class HuameiRunner
{
    private static readonly bool RouteB = EnvInt("HM_ROUTE_B", 0) == 1;
    private static readonly int RouteBStop = EnvInt("HM_ROUTE_B_STOP", 99);   // build only segments < this (testing)

    private const int Kyoto = 57, Basra = 38, Manila = 49;
    private const int Lisbon = 11, Ceuta = 12, Seville = 13, Genoa = 15, Athens = 19, Istanbul = 22, Alexandria = 25;
    private const int StGeorge = 29, Sofala = 34, London = 0, Amsterdam = 2, Havana = 61, Veracruz = 65, Malacca = 47, Jakarta = 50;

    private long _truceDayB = -1;
    private int _ceutaWaited;
    private static readonly int CeutaWait = EnvInt("HM_CEUTA_WAIT", 0);
    private int PlayCount(int ev) => _bs.Session.PlayedEvents.Count(e => e == ev);
    private static readonly bool NoGate = EnvInt("HM_NO_GATE", 0) == 1;
    private bool WestDone() => NoGate || new[] { 148, 149, 154 }.All(OwnsItem);
    private bool AfricaIndiaDone() => NoGate || new[] { 150, 151 }.All(OwnsItem);
    private bool SeaDone() => NoGate || OwnsItem(152);
    private bool Mine(int pid) => W.GetPerson(pid).ForceId == PF;

    private RouteStep EvStep(string name, int ev, int town, int fac, Func<bool>? ready = null)
        => new(name, () => Played(ev), _ => town, Enter(town, fac), Ready: ready);

    private RouteStep BuyStep(string name, int item, int town, Func<bool>? skip = null)
        => new(name, () => OwnsItem(item) || (skip?.Invoke() ?? false), _ => town,
            (here, o) => { if (here == town) o.Add(NewOrder(here, OrderKind.GuildBuyItem, $"buy #{item}", targetItemId: item, maxGold: 400_000, reserveGold: 20_000)); });

    private RouteStep MeetStep(string name, int pid, int town, Func<bool>? skip = null)
        => new(name, () => TalkMark(pid) >= 1 || (skip?.Invoke() ?? false), _ => town,
            (here, o) => { if (here == town) o.Add(NewOrder(here, OrderKind.Drink, $"drink, meet #{pid}", targetItemId: -1)); });

    private RouteStep GiftStep(string name, int pid, int item, int town, Func<bool>? skip = null)
        => new(name, () => TalkMark(pid) >= 2 || (skip?.Invoke() ?? false), _ => town,
            (here, o) => { if (here == town) o.Add(NewOrder(here, OrderKind.Drink, $"gift #{item} to #{pid}", targetItemId: item)); },
            Ready: () => OwnsItem(item) && TalkMark(pid) >= 1);

    /// <summary>Region influence at least minAbs and first by a margin, bought with dice-aligned treats at one town.</summary>
    private RouteStep TreatFirstStep(string name, int region, int minAbs, int town, Func<bool>? skip = null)
    {
        int Target() => Math.Max(minAbs, BestRival(region, out _) + 60);
        return new(name, () => (skip?.Invoke() ?? false) || Influence(region) >= Target() && IsFirst(region), _ => town,
            (here, o) =>
            {
                if (here != town) return;
                int target = Target();
                Note($"[TREAT] d{_bs.ElapsedDays} {_bs.TownName(here)} region {region} inf {Influence(region)} -> {target} gold {_bs.Gold:N0} treats {_port.TreatCount} hits {_port.TreatHits}");
                _port.TreatOffset = TreatOffsetEnv;
                bool plaza = FacilityOpenAt(here, FPlaza);
                for (int k = 0; k < Math.Max(1, target - Influence(region) + 2); k++)
                {
                    if (plaza) o.Add(NewOrder(here, OrderKind.PlazaBurn, "plaza: line up the treat roll"));
                    o.Add(NewOrder(here, OrderKind.TreatFarm, $"treat to {target}", maxGold: target, reserveGold: 20_000));
                }
            });
    }

    private bool FacilityOpenAt(int town, int f)
        => town < W.Towns.Length && (W.Towns[town].FacilityBitmask & (1u << f)) != 0 && ((W.Towns[town].TownFlags & 4) == 0 || f is 3 or 6 or 7);

    private List<RouteStep> BuildRouteB()
    {
        var r = new List<RouteStep>();
        // ── segment 0: Hangzhou, day 0 ──
        r.Add(FarmStep());
        if (EnvInt("HM_TEST_GOODS", 0) == 1) r.Add(GoodsStep("泉州買茶 2（測試）", 32, 2, new[] { 55 }));
        r.Add(TreatFirstStep("請全場到東亞第一", 5, TreatEa > 0 ? TreatEa : 1500, Hangzhou, () => OwnsItem(186) || OwnsItem(153)));
        r.Add(new("寄停戰信給來島", () => !AtWar(17) || OwnsItem(186) || _truceDayB >= 0 && _bs.ElapsedDays - _truceDayB < 16, _ => Hangzhou,
            (here, o) =>
            {
                if (here != Hangzhou) return;
                _truceDayB = _bs.ElapsedDays;
                if (R.Crew.FindFlagshipRolePerson(1) != (int)W.ProtagonistId)
                {
                    _port.HeroRoomType = 6;
                    o.Add(NewOrder(here, OrderKind.ApplyDeck, "Huamei to the aide's cabin (letters)"));
                }
                Note($"[TRUCE-B] d{_bs.ElapsedDays} EA {Influence(5)} vs #17 {W.Forces[17].SeaAreaInfluence.Sum(x => (int)x)}");
                o.Add(NewOrder(here, OrderKind.SendTruce, "truce to Kurushima", targetItemId: 17));
            }));
        r.Add(FastShipStep());
        r.Add(BuyStep("京城公會買黑琉璃碗 #142", 142, Kyoto, () => TalkMark(226) >= 2));
        r.Add(new("E108 杭州公會拿 #186", () => OwnsItem(186) || OwnsItem(160) || OwnsItem(153), _ => Hangzhou, Enter(Hangzhou, FGuild), Ready: () => !AtWar(17)));
        // ── segment 1: East Asia front half ──
        if (RouteBStop > 1)
        {
            r.Add(new("E141 南洋廣場", () => Played(141), here => Nearest(here, 81, 49, 47, 48),
                (here, o) => { if (here is 81 or 49 or 47 or 48) o.Add(NewOrder(here, OrderKind.EnterFacility, "E141 plaza", facilityId: FPlaza)); }));
            r.Add(MeetStep("大阪酒館認識櫻子", 231, Osaka, () => Played(278)));
            r.Add(EvStep("E278 大阪酒館", 278, Osaka, FTavern, () => Played(141)));
            r.Add(EvStep("E279 澳門酒館", 279, Macau, FTavern));
            r.Add(EvStep("E280 澳門碼頭", 280, Macau, FDock));
            r.Add(EvStep("E281 澳門總督府", 281, Macau, FGov));
            r.Add(EvStep("E282 大阪酒館", 282, Osaka, FTavern, () => Played(281)));
        }
        // ── segment 2: India (Calicut, Basra) ──
        if (RouteBStop > 2)
        {
            r.Add(BuyStep("卡利亥特公會買遺跡地圖 #171", 171, Calicut, () => Played(277) || Flag(34)));
            r.Add(EvStep("E134 卡利亥特廣場收塞維", 134, Calicut, FPlaza));
            r.Add(MeetStep("卡利亥特酒館認識委奈治爾", 226, Calicut, () => OwnsItem(177)));
            r.Add(GiftStep("卡利亥特酒館送黑琉璃碗", 226, 142, Calicut, () => OwnsItem(177)));
            r.Add(TreatFirstStep("請全場到印度第一", 3, 1100, Calicut, () => Played(274) && OwnsItem(177)));
            r.Add(EvStep("E116 卡利亥特酒館拿 #177", 116, Calicut, FTavern, () => TalkMark(226) >= 2 && IsFirst(3)));
            r.Add(EvStep("E129 巴斯拉酒館收阿爾", 129, Basra, FTavern));
            r.Add(EvStep("E274 巴斯拉造船廠", 274, Basra, FYard, () => Influence(3) >= 1000));
        }
        if (RouteBStop > 3) r.AddRange(SegWest());
        if (RouteBStop > 4) r.AddRange(SegReturn());
        return r;
    }

    private bool Gone(int force) => W.Forces[force].CapitalTownId == Uw4Constants.NO_TOWN || W.Forces[force].OverlordForceId == PF;

    private readonly HashSet<(int Cid, int Town)> _goodsBan = new();
    private readonly Dictionary<(int Cid, int Town), int> _goodsTries = new();

    private bool GoodsTownOk(int cid, int t)
        => !_goodsBan.Contains((cid, t)) && TownQueries.IsActive(W, t) && (R.Town.GetPlayerShare(t) > 0 || _port.AvailableShareRoom(t) > 0);

    /// <summary>Buy crates of one commodity at the nearest candidate town where Li holds or can contract a share.</summary>
    private RouteStep GoodsStep(string name, int cid, int crates, int[] towns, Func<bool>? skip = null)
        => new(name, () => (skip?.Invoke() ?? false) || _port.CratesOf(cid) >= crates,
            here => towns.Where(t => GoodsTownOk(cid, t)).DefaultIfEmpty(-1).OrderBy(t => t < 0 ? 1e9 : t == here ? 0 : _planner.Days(here, t)).First(),
            (here, o) =>
            {
                if (!towns.Contains(here) || !GoodsTownOk(cid, here)) return;
                int sh = R.Town.GetPlayerShare(here);
                int tries = _goodsTries.TryGetValue((cid, here), out int k) ? k + 1 : 1;
                _goodsTries[(cid, here)] = tries;
                if (tries > 3) { _goodsBan.Add((cid, here)); Note($"[GOODS-BAN] {cid} at {_bs.TownName(here)}"); return; }
                Note($"[GOODS-STEP] d{_bs.ElapsedDays} {_bs.TownName(here)} cid {cid} have {_port.CratesOf(cid)}/{crates} share {sh} room {_port.AvailableShareRoom(here)}");
                if (sh <= 0) o.Add(NewOrder(here, OrderKind.ContractTown, $"contract for {cid}", maxBags: 30, reserveGold: 20_000));
                o.Add(NewOrder(here, OrderKind.TradeSingleVisit, $"goods:{cid}x{crates}", targetItemId: cid, maxBags: crates, reserveGold: 20_000));
            }, Ready: () => towns.Any(t => GoodsTownOk(cid, t)));

    private RouteStep SearchStep(string name, int item, Func<bool>? ready = null)
        => new(name, () => OwnsItem(item), _ => -1, SeaPoint: () => (W.Items[item].PosX, W.Items[item].PosY), SearchItem: item, Ready: ready);

    private RouteStep DockStep(string name, int ev, int[] towns, Func<bool>? ready = null)
        => new(name, () => Played(ev), here => Nearest(here, towns),
            (here, o) => { if (towns.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, $"E{ev} dock", facilityId: FDock)); }, Ready: ready);

    private int[] RegionTownsB(int region) => Enumerable.Range(0, Math.Min(97, W.Towns.Length))
        .Where(t => TownQueries.IsActive(W, t) && TownQueries.RegionOf(W, t) == region).ToArray();

    /// <summary>West: Africa east, St George, Mediterranean, North Sea, New World.</summary>
    private List<RouteStep> SegWest()
    {
        int[] afr = RegionTownsB(2), med = RegionTownsB(1), ns = RegionTownsB(0), nw = RegionTownsB(6);
        return new List<RouteStep>
        {
            // Africa (first visit; E47 plays on any Africa town and starts the war with #12)
            TreatFirstStep("請全場到非洲第一", 2, 1100, Sofala, () => Played(290) && Played(49)),
            new("E49 索法拉（#12 已除）", () => Played(49), _ => Sofala, (h, o) => { }, Ready: () => Gone(12) && IsFirst(2)),
            EvStep("E290 聖喬治公會", 290, StGeorge, FGuild, () => Influence(2) >= 1000),
            EvStep("E140 聖喬治碼頭收曼努埃爾", 140, StGeorge, FDock),
            BuyStep("聖喬治公會買 #165", 165, StGeorge, () => Played(288)),
            // Mediterranean
            BuyStep("塞維亞公會買漢尼拔戰記 #111", 111, Seville),
            FastShipStepAt(Seville, EnvInt("HM_MED_SHIP", 5), () => EnvInt("HM_MED_SHIP", 5) < 0 || Flag(33)),
            GoodsStep("買甲冑 5", 93, 5, new[] { Seville, Genoa, 8 }, () => Played(291)),
            GoodsStep("買洋槍 5", 90, 5, new[] { Seville, Lisbon, London, 3 }, () => Played(292)),
            BuyStep("熱那亞公會買 #136", 136, Genoa, () => TalkMark(223) >= 2),
            BuyStep("雅典公會買 #164", 164, Athens, () => Played(267)),
            TreatFirstStep("請全場到地中海第一", 1, 1100, Istanbul, () => Played(268) && Played(120)),
            new("E268 地中海酒館", () => Played(268), here => med.Contains(here) && FacilityOpenAt(here, FTavern) ? here : Istanbul,
                (here, o) => { if (med.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E268 tavern", facilityId: FTavern)); }, Ready: () => Influence(1) >= 1000),
            EvStep("E269 伊斯坦堡公會", 269, Istanbul, FGuild, () => Played(268)),
            // E106 (leave Istanbul) starts the clock, E92 at Ceuta, E93 back at Istanbul within 30 days sets flag 33; a late
            // return asks to retry, so the leg repeats until it is fast enough.
            new("休達往返（30 天內）", () => Flag(33), here => PlayCount(106) > PlayCount(92) ? Ceuta : PlayCount(92) > PlayCount(93) ? Istanbul : here == Istanbul ? Ceuta : Istanbul,
                (here, o) =>
                {
                    // TAS: wait N days at Istanbul before the timed leg (branch search picks N); counts once per attempt
                    if (here == Istanbul && PlayCount(106) == PlayCount(92) && PlayCount(92) == PlayCount(93) && _ceutaWaited < CeutaWait)
                    {
                        _ceutaWaited++;
                        o.Add(NewOrder(here, OrderKind.RestAtInn, $"wait for the Ceuta leg {_ceutaWaited}/{CeutaWait}"));
                    }
                }, Ready: () => Played(269)),
            EvStep("E267 伊斯坦堡城門、遺跡 8", 267, Istanbul, FGate, () => Flag(33) && OwnsItem(164)),
            new("E91 伊斯坦堡街上 #182", () => OwnsItem(182), _ => Istanbul, (h, o) => { }, Ready: () => Played(267)),
            MeetStep("亞力山卓酒館認識內莉", 223, Alexandria),
            GiftStep("亞力山卓酒館送 #136", 223, 136, Alexandria),
            EvStep("E221 亞力山卓酒館", 221, Alexandria, FTavern, () => TalkMark(223) >= 2),
            EvStep("E120 亞力山卓遺跡 #175", 120, Alexandria, FRuin, () => Played(221) && IsFirst(1)),
            new("E121 地中海公會", () => Played(121), here => Nearest(here, med),
                (here, o) => { if (med.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E121 guild", facilityId: FGuild)); }, Ready: () => OwnsItem(175)),
            EvStep("E137 亞力山卓碼頭收鐵禮列（備用）", 137, Alexandria, FDock, () => !Mine(26) && !Mine(7)),
            DockStep("E122 地中海碼頭合成", 122, med, () => Played(121) && OwnsItem(182)),
            SearchStep("海上探索地中海霸者之證 #149", 149, () => Played(122)),
            // North Sea
            BuyStep("阿姆斯特丹公會買 #128", 128, Amsterdam, () => TalkMark(215) >= 2),
            GoodsStep("買大砲 2", 91, 2, new[] { London, 9 }, () => Played(293)),
            MeetStep("倫敦酒館認識瑪麗", 215, London),
            GiftStep("倫敦酒館送 #128", 215, 128, London),
            TreatFirstStep("請全場到北海第一", 0, 800, London, () => Played(256) && Played(124)),
            DockStep("E256 北海碼頭", 256, ns, () => TalkMark(215) >= 2 && Influence(0) >= 700),
            EvStep("E257 倫敦公會（借藥）", 257, London, FGuild, () => Played(256)),
            EvStep("E124 倫敦碼頭（#4 已除）", 124, London, FDock, () => Gone(4) && IsFirst(0)),
            EvStep("E125 阿姆斯特丹酒館 #181", 125, Amsterdam, FTavern, () => Played(124)),
            // New World
            TreatFirstStep("請全場到新大陸 2000", 6, 2100, Havana, () => Played(298)),
            EvStep("E298 哈瓦那公會", 298, Havana, FGuild, () => Influence(6) >= 2000),
            new("E34 加勒比入港", () => Played(34), here => here == Havana ? 62 : Havana, (h, o) => { }, Ready: () => Played(298)),
            EvStep("E299 哈瓦那公會（幽靈船後）", 299, Havana, FGuild, () => Played(29)),
            BuyStep("委拉克路斯公會買 #172", 172, Veracruz, () => Played(296)),
            EvStep("E296 哈瓦那城門、遺跡 19", 296, Havana, FGate, () => Played(299) && OwnsItem(172)),
            new("E102 哈瓦那街上 #180", () => OwnsItem(180), _ => Havana, (h, o) => { }, Ready: () => Played(296)),
            EvStep("E127 委拉克路斯總督府（#19 已除）", 127, Veracruz, FGov, () => Gone(19)),
            new("喀勞 E301 #187", () => OwnsItem(187) || Played(301), _ => -1, SeaPoint: () => VillagePoint(17), Village: 17, Ready: () => Played(127)),
            DockStep("E128 新大陸碼頭合成", 128, nw, () => OwnsItem(180) && OwnsItem(187)),
            SearchStep("海上探索新大陸霸者之證 #154", 154, () => Played(128)),
            // North Sea, second visit (30 days after E257)
            EvStep("E261 倫敦公會（還藥）", 261, London, FGuild, () => Played(257)),
            EvStep("E255 倫敦城門、遺跡 0", 255, London, FGate, () => Played(261)),
            new("E90 倫敦街上 #174", () => OwnsItem(174), _ => London, (h, o) => { }, Ready: () => Played(255)),
            DockStep("E126 北海碼頭合成", 126, ns, () => OwnsItem(174) && OwnsItem(181)),
            SearchStep("海上探索北海霸者之證 #148", 148, () => Played(126)),
        };
    }

    /// <summary>Return: West Africa deliveries, Africa proof, Basra, India proof, South-East Asia, East Asia tail, ending.</summary>
    private List<RouteStep> SegReturn()
    {
        int[] afr = RegionTownsB(2), ind = RegionTownsB(3), sea = RegionTownsB(4), ea = RegionTownsB(5);
        var list = new List<RouteStep>
        {
            EvStep("E291 聖喬治交甲冑", 291, StGeorge, FGuild, () => Played(290) && _port.CratesOf(93) >= 5),
            EvStep("E292 聖喬治交洋槍", 292, StGeorge, FGuild, () => Played(291) && _port.CratesOf(90) >= 5),
            EvStep("E293 聖喬治交大砲", 293, StGeorge, FGuild, () => Played(292) && _port.CratesOf(91) >= 2),
            EvStep("E288 聖喬治城門、遺跡 10", 288, StGeorge, FGate, () => Played(293) && OwnsItem(165)),
            new("E99 聖喬治街上 #176", () => OwnsItem(176), _ => StGeorge, (h, o) => { }, Ready: () => Played(288)),
            DockStep("E119 非洲碼頭合成", 119, afr, () => OwnsItem(176) && OwnsItem(183)),
            SearchStep("海上探索非洲霸者之證 #150", 150, () => Played(119)),
            EvStep("E275 巴斯拉造船廠（查理）", 275, Basra, FYard, () => Mine(21) && !Flag(30)),
            EvStep("E276 巴斯拉公會 #184", 276, Basra, FGuild, () => Flag(30)),
            new("E117 印度旅館合成", () => Played(117), here => Nearest(here, ind.Where(t => FacilityOpenAt(t, FInn)).ToArray()),
                (here, o) => { if (ind.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E117 inn", facilityId: FInn)); },
                Ready: () => OwnsItem(177) && OwnsItem(184)),
            SearchStep("海上探索印度霸者之證 #151", 151, () => Played(117)),
            // South-East Asia
            GoodsStep("買魚翅 1", 21, 1, new[] { 55, 84, 93 }, () => Played(264) || Played(265)),
            BuyStep("雅加達公會買 #168", 168, Jakarta, () => Played(262)),
            TreatFirstStep("請全場到東南亞第一", 4, 1100, Malacca, () => Played(263) && Played(112)),
            EvStep("E263 麻六甲公會", 263, Malacca, FGuild, () => Mine(25) && Mine(20) && Influence(4) >= 1000),
            new("E105 東南亞出港", () => Played(105), here => here == Malacca ? 51 : Malacca, (h, o) => { }, Ready: () => Played(263)),
            EvStep("E264 麻六甲公會（魚翅）", 264, Malacca, FGuild, () => Played(263) && _port.CratesOf(21) >= 1 && !Played(265)),
            EvStep("E262 麻六甲城門、遺跡 14", 262, Malacca, FGate, () => (Played(264) || Played(265)) && OwnsItem(168)),
            EvStep("E266 麻六甲城門 #178", 266, Malacca, FGate, () => Played(262)),
            DockStep("E112 東南亞碼頭（#16 已除）", 112, sea.Where(t => t != Malacca).ToArray(), () => Gone(16) && IsFirst(4)),
            EvStep("E113 麻六甲碼頭", 113, Malacca, FDock, () => Played(112)),
            new("關島 E300 #185", () => OwnsItem(185) || Played(300), _ => -1, SeaPoint: () => VillagePoint(20), Village: 20, Ready: () => Played(113)),
            DockStep("E114 東南亞碼頭合成", 114, sea, () => OwnsItem(178) && OwnsItem(185)),
            SearchStep("海上探索東南亞霸者之證 #152", 152, () => Played(114)),
            // East Asia tail
            EvStep("E277 大阪城門、遺跡 18、E96", 277, Osaka, FGate, () => OwnsItem(171) && Played(282)),
            new("大阪改物資艙（去科爾夫）", () => SupplyRoomsOk() || OwnsItem(179), _ => Osaka,
                (here, o) => { if (HasFacility(here, FYard)) AddSupplyRefit(here, o); }, Ready: () => Flag(34)),
            new("科爾夫 E305 拿 #179", () => OwnsItem(179) || Played(305), _ => -1, SeaPoint: () => VillagePoint(Korf), Village: Korf, Ready: () => Flag(34)),
            new("E109 東亞碼頭合成竹地圖 #160", () => OwnsItem(160) || OwnsItem(153), here => ea.Contains(here) ? here : Hangzhou,
                (here, o) => { if (ea.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E109 dock", facilityId: FDock)); }, Ready: () => OwnsItem(179) && OwnsItem(186)),
            SearchStep("海上探索東亞霸者之證 #153", 153, () => OwnsItem(160)),
            new("E54/E56 杭州結局", () => Played(56), _ => Hangzhou, (h, o) => { },
                Ready: () => new[] { 148, 149, 150, 151, 152, 153, 154 }.All(OwnsItem)),
        };
        // phase gates: Africa/India after the west, South-East Asia after Africa/India, the East Asia tail after South-East Asia
        int sea0 = list.FindIndex(x => x.Name.StartsWith("買魚翅")), ea0 = list.FindIndex(x => x.Name.StartsWith("E277"));
        for (int i = 0; i < list.Count; i++)
        {
            Func<bool> gate = i < sea0 ? WestDone : i < ea0 ? () => WestDone() && AfricaIndiaDone() : () => WestDone() && AfricaIndiaDone() && SeaDone();
            var st = list[i];
            Func<bool>? ready = st.Ready;
            list[i] = st with { Ready = () => gate() && (ready?.Invoke() ?? true) };
        }
        return list;
    }
}
