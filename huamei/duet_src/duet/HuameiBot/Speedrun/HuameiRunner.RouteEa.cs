using System.Collections.Generic;
using System.Linq;
using System;
using Uw4.Core.Rules;
using Uw4.Data;
using Uw4.Core.Flow;

namespace Uw4.Bot.Speedrun;

/// <summary>East Asia proof #153 (route v1): plaza E141 → Calicut map #171 → Osaka/Macau chain → gate and ruin 18 → Korf #179.</summary>
public sealed partial class HuameiRunner
{
    private const int Osaka = 59, Macau = 56, Calicut = 42, Hangzhou = 54, Korf = 22;

    private const int Hokkaido = 18;
    private static readonly int EconGold = EnvInt("HM_ECON_GOLD", 200_000);

    private int SupplyRooms(int sid) => W.Ships[sid].RoomTypes.Count(r => r == 9);
    private bool SupplyRoomsOk() => ShipIds().All(i => W.Ships[i].RoomTypes.Count(r => r == 10) <= KeepCargo);
    private static readonly int KeepCargo = EnvInt("HM_KEEP_CARGO", 1);

    private void AddSupplyRefit(int here, List<PortOrder> o)
    {
        foreach (int sid in ShipIds())
        {
            byte[] cur = W.Ships[sid].RoomTypes, want = (byte[])cur.Clone();
            for (int k = want.Length - 1; k >= 0; k--)
                if (want[k] == 10 && want.Count(r => r == 10) > KeepCargo) want[k] = 9;
            if (!want.SequenceEqual(cur) && !_origRooms.ContainsKey(sid)) _origRooms[sid] = (byte[])cur.Clone();
            if (!want.SequenceEqual(cur)) o.Add(NewOrder(here, OrderKind.RemodelShip, $"supply refit #{sid}", targetShipId: sid, desiredCabins: want));
        }
    }

    private readonly Dictionary<int, byte[]> _origRooms = new();

    private bool CargoRestored() => ShipIds().All(i => !_origRooms.TryGetValue(i, out byte[]? r) || W.Ships[i].RoomTypes.Count(x => x == 10) >= r.Count(x => x == 10));

    private void AddCargoRestore(int here, List<PortOrder> o)
    {
        foreach (int sid in ShipIds())
            if (_origRooms.TryGetValue(sid, out byte[]? r) && !W.Ships[sid].RoomTypes.SequenceEqual(r))
                o.Add(NewOrder(here, OrderKind.RemodelShip, $"cargo restore #{sid}", targetShipId: sid, desiredCabins: (byte[])r.Clone()));
    }

    private static readonly int InvestKeep = EnvInt("HM_INVEST_KEEP", 30_000);
    private int _investSerial = -1;

    /// <summary>EA first place: invest at East Asia ports where Li holds shares (one invest per visit), trade in between.</summary>
    /// <summary>
    /// Influence bought at one EA town: each share point is worth (eco + mil + 1000) / 2000 influence, and a point taken
    /// from a force at war with us also takes that much from them. Eco points cost EconomyDev/2, mil points MilitaryDev/2;
    /// the cheaper kind goes first, capped by the free plus squeezable share room.
    /// </summary>
    private (double Gain, int Eco, int Mil, int Points) InvestPlan(int t, long budget)
    {
        if (!TownQueries.IsActive(W, t) || _planner.Share(t) <= 0 || budget <= 0) return default;
        int room = _port.AvailableShareRoom(t);
        if (room <= 0) return default;
        var town = W.Towns[t];
        int occ = town.ForceShares.Where(x => x.ForceId != Uw4Constants.NO_FORCE).Sum(x => (int)x.SharePercent);
        int unocc = Math.Max(0, 100 - occ);
        double k = (town.EconomyDev + town.MilitaryDev + 1000) / 2000.0;
        int se = _planner.InvestStep(t);
        int sm = SpeedrunGuards.IsMilitaryInvestForbidden(t) || town.MilitaryDev >= 9900 ? int.MaxValue : Math.Max(1, R.Palace.MilitaryStep(t));
        int eco = 0, mil = 0;
        long left = budget;
        int free = Math.Min(room, 100);
        foreach (bool ecoFirst in se <= sm ? new[] { true, false } : new[] { false, true })
        {
            int step = ecoFirst ? se : sm;
            if (step == int.MaxValue || free <= 0) continue;
            int n = (int)Math.Min(free, left / step);
            if (n <= 0) continue;
            if (ecoFirst) eco = n; else mil = n;
            free -= n;
            left -= (long)n * step;
        }
        int pts = eco + mil;
        int squeeze = Math.Max(0, pts - unocc);
        return (k * (pts + squeeze), eco, mil, pts);
    }

    private long InvestBudget => Math.Max(0, (long)_bs.Gold - InvestKeep);

    private int BestInvestTown(int here)
    {
        int best = -1;
        double bestRate = 0;
        foreach (int t in EaTowns)
        {
            var pl = InvestPlan(t, InvestBudget);
            if (pl.Points <= 0) continue;
            double days = t == here ? 0 : _planner.Days(here, t);
            double rate = pl.Gain / (days + pl.Points / 20.0 + 2);
            if (rate > bestRate) { bestRate = rate; best = t; }
        }
        return best;
    }

    private void InvestEa(int here, List<PortOrder> o)
    {
        if (!EaTowns.Contains(here) || _investSerial == _bs.ArrivalSerial || _bs.Gold < InvestKeep + 20_000) return;
        var pl = InvestPlan(here, InvestBudget);
        BestRival(5, out int rival);
        Note($"[INVEST] d{_bs.ElapsedDays} {_bs.TownName(here)} gold {_bs.Gold:N0} EA {Influence(5)} vs #{rival} {(rival >= 0 ? W.Forces[rival].SeaAreaInfluence[5] : 0)}; plan eco {pl.Eco} mil {pl.Mil} gain {pl.Gain:F0} war17={AtWar(17)}");
        if (pl.Points <= 0) return;
        _investSerial = _bs.ArrivalSerial;
        if (pl.Eco > 0) o.Add(NewOrder(here, OrderKind.InvestEco, "東亞勢力 eco", maxBags: pl.Eco, reserveGold: InvestKeep));
        if (pl.Mil > 0) o.Add(NewOrder(here, OrderKind.InvestMil, "東亞勢力 mil", maxBags: pl.Mil, reserveGold: InvestKeep));
    }

    /// <summary>Head for the best place to buy influence once there is money to spend; otherwise trade (-1).</summary>
    private int InvestDest(int here) => _bs.Gold >= InvestKeep + InvestMinSpend ? BestInvestTown(here) : -1;
    private static readonly int InvestMinSpend = EnvInt("HM_INVEST_MIN", 40_000);

    private RouteStep VillageStep(string name, int village)
    {
        int serialAtStart = -1;
        return new RouteStep(name, () =>
            {
                if (serialAtStart < 0) serialAtStart = _villageSerial;
                return _villageSerial > serialAtStart && _villageDocked.TryGetValue(village, out long d) && d >= 0 && _villageLast == village;
            }, _ => -1, SeaPoint: () => VillagePoint(village), Village: village);
    }

    private List<RouteStep> BuildRoute()
    {
        var r = new List<RouteStep>
        {
            new($"跑商存錢到 {EconGold:N0}", () => _bs.Gold >= EconGold, _ => -1, Econ: true),
            new("跑商、投資到東亞第一", () => IsFirst(5) || OwnsItem(186) || OwnsItem(160) || OwnsItem(153), InvestDest, InvestEa, Live: true, Econ: !SmartInvest),
            new("來島停戰", () => !AtWar(17) || OwnsItem(186) || OwnsItem(160) || OwnsItem(153), _ => -1, Live: true, Econ: true),
            new("E108 杭州公會拿 #186", () => OwnsItem(186) || OwnsItem(160) || OwnsItem(153), _ => Hangzhou, Enter(Hangzhou, FGuild)),
            new("E141 南洋廣場", () => Played(141),
                here => Nearest(here, 81, 49, 47, 48),
                (here, o) => { if (here is 81 or 49 or 47 or 48) o.Add(NewOrder(here, OrderKind.EnterFacility, "E141 plaza", facilityId: FPlaza)); }),
            new("卡利亥特公會買遺跡地圖 #171", () => OwnsItem(171) || Played(277) || Flag(34),
                _ => Calicut,
                (here, o) =>
                {
                    if (here != Calicut) return;
                    o.Add(NewOrder(here, OrderKind.GuildBuyItem, "buy #171", targetItemId: 171, maxGold: 6_000, reserveGold: 2_000));
                },
                NeedGold: () => 6_000, Ready: () => !ShelfReserved(171, Calicut)),
            new("大阪酒館認識櫻子", () => TalkMark(231) != 0 || Played(278),
                _ => Osaka,
                (here, o) => { if (here == Osaka) o.Add(NewOrder(here, OrderKind.Drink, "drink, meet Sakurako", targetItemId: -1)); }),
            new("E278 大阪酒館", () => Played(278), _ => Osaka, Enter(Osaka, FTavern)),
            new("E279 澳門酒館", () => Played(279), _ => Macau, Enter(Macau, FTavern), NeedGold: () => 2_500),
            new("E280 澳門碼頭", () => Played(280), _ => Macau, Enter(Macau, FDock)),
            new("E281 澳門總督府", () => Played(281), _ => Macau, Enter(Macau, FGov)),
            new("E282 大阪酒館", () => Played(282), _ => Osaka, Enter(Osaka, FTavern)),
            new("E277 大阪城門、遺跡 18、E96", () => Flag(34) || Played(96), _ => Osaka, Enter(Osaka, FGate), Ready: () => OwnsItem(171)),
            new("大阪改物資艙（去科爾夫）", () => SupplyRoomsOk(), _ => Osaka,
                (here, o) => { if (HasFacility(here, FYard)) AddSupplyRefit(here, o); }, Ready: () => Flag(34)),
            VillageStep("北海道補給（去）", Hokkaido) with { Ready = () => Flag(34) },
            new("科爾夫 E305 拿 #179", () => OwnsItem(179) || Played(305), _ => -1,
                SeaPoint: () => VillagePoint(Korf), Village: Korf, Ready: () => Flag(34)),
            VillageStep("北海道補給（回）", Hokkaido) with { Ready = () => OwnsItem(179) },
            new("恢復貨艙", () => CargoRestored(), here => HasFacility(here, FYard) ? here : Hangzhou,
                (here, o) => { if (HasFacility(here, FYard)) AddCargoRestore(here, o); }, Ready: () => OwnsItem(179)),
            new("E109 東亞碼頭合成竹地圖 #160", () => OwnsItem(160) || OwnsItem(153), here => EaTowns.Contains(here) ? here : Hangzhou,
                (here, o) => { if (EaTowns.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E109 dock", facilityId: FDock)); }),
            new("海上探索東亞霸者之證 #153", () => OwnsItem(153), _ => -1, SeaPoint: () => (W.Items[153].PosX, W.Items[153].PosY), SearchItem: 153),
        };
        if (Abacus)
        {
            // Money v2: Kinokuniya abacus (#112, Osaka guild, accounting +39) on #13 → purser ≥160 → overbuy at double price.
            r.InsertRange(0, new List<RouteStep>
            {
                new($"跑商存錢到 {AbacusGold:N0}（買算盤前）", () => _bs.Gold >= AbacusGold || OwnsItem(112) || _port.Wears(13, 112), _ => -1, Econ: true),
                new("大阪公會買算盤 #112", () => OwnsItem(112) || _port.Wears(13, 112), _ => Osaka,
                    (here, o) => { if (here == Osaka) o.Add(NewOrder(here, OrderKind.GuildBuyItem, "buy abacus #112", targetItemId: 112, maxGold: 22_000, reserveGold: 3_000)); },
                    NeedGold: () => 22_000),
                new("#13 裝上算盤", () => _port.Wears(13, 112), here => here,
                    (here, o) => { Note($"[ABACUS] d{_bs.ElapsedDays} equip; wears={_port.Wears(13, 112)} acc={R.Ability.CalcAccountingCap(13)}"); o.Add(NewOrder(here, OrderKind.EquipItem, "equip abacus on #13", targetItemId: 112, facilityId: 13)); }),
            });
        }
        if (Lotus)
        {
            // Indian Ocean half 1 (lotus #177) on the same trip as the Kinkakuji map: bowl #142 from its home guild,
            // meet Venaicher (#226) and give the bowl at the Calicut tavern, then enter the tavern as Indian Ocean #1.
            int bowlTown = W.Items[142].HomeTownId;
            bool LotusDone() => OwnsItem(177);
            int at = r.FindIndex(x => x.Name.StartsWith("E141"));
            r.InsertRange(at, new List<RouteStep>
            {
                new($"{_bs.TownName(bowlTown)}公會買黑琉璃碗 #142", () => OwnsItem(142) || TalkMark(226) >= 2 || LotusDone(), _ => bowlTown,
                    (here, o) => { if (here == bowlTown) o.Add(NewOrder(here, OrderKind.GuildBuyItem, "buy bowl #142", targetItemId: 142, maxGold: 12_000, reserveGold: 2_000)); },
                    NeedGold: () => 12_000),
            });
            int map = r.FindIndex(x => x.Name.StartsWith("卡利亥特公會買遺跡地圖"));
            r.InsertRange(map + 1, new List<RouteStep>
            {
                new("卡利亥特酒館認識委奈治爾", () => TalkMark(226) >= 1 || LotusDone(), _ => Calicut,
                    (here, o) => { if (here == Calicut) o.Add(NewOrder(here, OrderKind.Drink, "drink, meet Venaicher", targetItemId: -1)); }),
                new("卡利亥特酒館送黑琉璃碗", () => TalkMark(226) >= 2 || LotusDone(), _ => Calicut,
                    (here, o) => { if (here == Calicut) o.Add(NewOrder(here, OrderKind.Drink, "gift bowl #142", targetItemId: 142)); },
                    Ready: () => OwnsItem(142)),
                Campaign("印度洋第一（投資小港）", 3, LotusFloor, Calicut) with { Ready = () => !LotusDone() },
                new("卡利亥特酒館拿不枯萎的蓮葉 #177", LotusDone, _ => Calicut, Enter(Calicut, FTavern),
                    Ready: () => TalkMark(226) >= 2 && IsFirst(3)),
            });
        }
        if (SqueezeForce >= 0)
        {
            int first = r.FindIndex(x => x.Name.StartsWith("跑商、投資到東亞第一"));
            r.Insert(first, SqueezeStep(SqueezeForce));
        }
        if (Spice == 1)
        {
            int eq = r.FindIndex(x => x.Name.StartsWith("#13 裝上算盤"));
            r.InsertRange(eq + 1, SpiceSteps());
        }
        if (TreatEa > 0)
        {
            int inv = r.FindIndex(x => x.Name.StartsWith("跑商、投資到東亞第一"));
            r[inv] = TreatStep($"請全場到東亞 {TreatEa}", 5, TreatEa, Hangzhou);
        }
        if (FarmGold > 0) r.Insert(0, FarmStep());
        if (FastShip == 2)
        {
            int f0 = r.FindIndex(x => x.Name.StartsWith("廣場刷錢"));
            r.Insert(f0 + 1, FastShipStep());
        }
        if (FastShip == 1)
        {
            int e141 = r.FindIndex(x => x.Name.StartsWith("E141"));
            r.Insert(e141, FastShipStep());
        }
        if (InvestLast)
        {
            // Story chain first (trading on every hop), then invest, truce and E108 just before E109.
            var mid = r.Skip(1).Take(3).ToList();
            r.RemoveRange(1, 3);
            int e109 = r.FindIndex(x => x.Name.StartsWith("E109"));
            r.InsertRange(e109, mid);
        }
        return r;
    }

    private static readonly bool Lotus = EnvInt("HM_LOTUS", 0) == 1;
    private static readonly int LotusFloor = EnvInt("HM_LOTUS_FLOOR", 0);
    private static readonly int AbacusGold = EnvInt("HM_ABACUS_GOLD", 60_000);
    private static readonly bool SmartInvest = EnvInt("HM_SMART_INVEST", 1) == 1;
    private static readonly bool InvestLast = EnvInt("HM_INVEST_LAST", 0) == 1;
}
