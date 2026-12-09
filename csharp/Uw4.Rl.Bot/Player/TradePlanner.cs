using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>某港某特產槽此刻的報價（規劃用的估計；實際以交易視窗為準）。</summary>
public sealed record SpecialtyOffer(int Town, int Slot, int CommodityId, int Grade, uint Price, int Quota)
{
    /// <summary>Phase 4.0：主計長雙倍價多買的那一份。</summary>
    public bool Double { get; init; }
}

/// <summary>
/// 跑商規劃器：只用「已發現、可停靠、航程在補給範圍內」的港，估「買入地 → 賣出地」的每格貨艙利潤 ÷ 航程天數，
/// 挑報酬最高的路線（含「先空船去 A 買、再去 B 賣」的兩段式）。認識的港太少時改排短程探索。
/// 物價直接用 Core 的 PriceRules（影子規則簿）算，和交易所實際報價同一個公式；配額依玩家佔有率（TradeCartRules.GetBuyQuota）。
/// </summary>
public sealed class TradePlanner
{
    private readonly BotSession _bs;
    private readonly SeaNavigator _nav;
    private readonly Random _rng;

    public TradePlanner(BotSession bs, SeaNavigator nav, int seed)
    {
        _bs = bs;
        _nav = nav;
        _rng = new Random(seed * 7919 + 13);
    }

    /// <summary>最近一次規劃的說明（報表與日誌用）。</summary>
    public string LastReason { get; private set; } = "";

    /// <summary>R2 鎖區護欄：當上層強制鎖定主攻大海域且艦隊已在該區時，跑商與閒逛優先鎖在同大海域內，防止跨洋回逃。</summary>
    public Func<int?>? FocusRegion { get; set; }

    private int? ActiveFocusRegion(int here)
    {
        if (here < 0 || here >= Uw4Constants.TOWN_COUNT || here >= W.Towns.Length) return null;
        if (FocusRegion?.Invoke() is int fr && fr >= 0 && TownQueries.RegionOf(W, here) == fr) return fr;
        return null;
    }

    private World W => _bs.World;

    private RuleBook R => _bs.Queries.For(W);

    public IEnumerable<int> KnownTowns()
    {
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < W.Towns.Length; t++)
        {
            if (TownQueries.IsActive(W, t) && (W.Towns[t].TownFlags & 2) != 0) yield return t;
        }
    }

    public int KnownCount => KnownTowns().Count();

    /// <summary>玩家在該港的佔有率（0＝不能交易：交易所會說 905 拒絕開交易視窗，trade.md 4.2）。</summary>
    public int Share(int town) => R.Town.GetPlayerShare(town);

    /// <summary>能交易的港：已知、可停靠、玩家佔有率 &gt; 0。</summary>
    public IEnumerable<int> TradeTowns() => KnownTowns().Where(t => Share(t) > 0 && !Avoided(t));

    public int TradeTownCount => TradeTowns().Count();

    /// <summary>可以簽「合約」取得佔有率的港：王宮或總督府開著、玩家沒有佔有率、有空的佔有槽且不是他方獨佔、總和未滿 100。</summary>
    public bool Contractable(int town)
    {
        Town t = W.Towns[town];
        bool palace = (t.FacilityBitmask & (1u << 6)) != 0 || (t.FacilityBitmask & (1u << 7)) != 0;
        if (!palace || Share(town) > 0) return false;
        if (t.ForceShares.Any(s => s.ForceId != Uw4Constants.NO_FORCE && s.SharePercent >= 100)) return false;
        if (!t.ForceShares.Any(s => s.ForceId == Uw4Constants.NO_FORCE)) return false;
        return t.ForceShares.Sum(s => s.ForceId == Uw4Constants.NO_FORCE ? 0 : s.SharePercent) < 100;
    }

    /// <summary>
    /// 要不要在這港簽合約（規劃「去哪簽」與港內「簽不簽」共用同一條規則，避免規劃說去簽、到了港又不簽而來回打轉）：
    /// 錢夠 3 袋＋週轉金，且能交易的港還少於 4 個、或手頭已很寬裕。
    /// </summary>
    public bool WantContract(int town) => _bs.Gold >= ContractFee(town) * 3L + 8000 && (TradeTownCount < 4 || _bs.Gold >= 60000);

    /// <summary>
    /// 本港用投資還拿得到的佔有率點數：沒人佔的百分比＋交戰中勢力的份額（一般投資 apply_diplo＝false 只擠交戰勢力；TownShareRules.ApplyIncrease）。
    /// 0＝再投資也不會增加佔有率（錢只進投資池變發展度）。Phase 3 第一版不看這個，拉斐爾十年在瓦倫西亞 12% 的港灌了 300 萬金，佔有率紋風不動。
    /// </summary>
    public int FreeSharePoints(int town)
    {
        Town t = W.Towns[town];
        int me = W.PlayerForceId, mine = 0, occupied = 0, squeeze = 0;
        foreach (TownForceShare s in t.ForceShares)
        {
            if (s.ForceId == Uw4Constants.NO_FORCE) continue;
            occupied += s.SharePercent;
            if (s.ForceId == me) { mine += s.SharePercent; continue; }
            int lo = Math.Min(me, s.ForceId), hi = Math.Max(me, s.ForceId);
            if (hi >= W.Forces[lo].DiplomaticStates.Length || W.Forces[lo].DiplomaticStates[hi] != 2) continue;
            // 商業／軍事投資不能擠掉敵方本據地為現役艦隊保留的份額。
            int floor = W.Forces[s.ForceId].CapitalTownId == town
                ? W.Fleets.Count(f => (f.NavigationFlags & 1) == 0 && _nav.War.FleetForceOf(f) == s.ForceId) : 0;
            squeeze += Math.Max(0, s.SharePercent - floor);
        }
        return Math.Max(0, Math.Min(100 - mine, Math.Max(0, 100 - occupied) + squeeze));
    }

    /// <summary>合約一袋的價錢（PalaceRules.MinContractFee：(經濟＋武裝)/4）；一袋＝佔有率 1 點。</summary>
    public int ContractFee(int town) => Math.Max(1, (W.Towns[town].EconomyDev + W.Towns[town].MilitaryDev) / 4);

    /// <summary>商業投資一袋（經濟發展/2）；有佔有率時一袋＝佔有率 1 點（InvestmentRules）。</summary>
    public int InvestStep(int town) => Math.Max(1, W.Towns[town].EconomyDev / 2);

    /// <summary>兩港之間的估計航行天數（直線 × 1.35 繞路 ÷ 估計航速 ＋ 進出港 1 天）。</summary>
    public double Days(int a, int b)
    {
        double d = RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, a, b);
        return d / _nav.PlanPixelsPerDay + 1;
    }

    // ── 黑名單：緊急改道兩次以上的目的港，120 天內不再排（避免「出港→半路折返→再出港」的無限循環） ──
    private readonly Dictionary<int, int> _failures = new();
    private readonly Dictionary<int, long> _avoidUntil = new();

    public void MarkFailed(int town)
    {
        _failures[town] = _failures.GetValueOrDefault(town) + 1;
        if (_failures[town] >= 2)
        {
            _avoidUntil[town] = _bs.ElapsedDays + 120;
            _failures[town] = 0;
        }
    }

    // Phase 3.8：城市怒氣中（攻擊過）而且不准靠的港也算避開（碼頭、交易所都不開；第一版跑商一直選它、被導航改道 2,000 多次）。
    public bool Avoided(int town) => (_avoidUntil.TryGetValue(town, out long until) && _bs.ElapsedDays < until) || _nav.AngryBlocked(town);

    /// <summary>補滿水糧後的可航行天數（補給比例 50%：Min(水,糧)×10÷水手），航程不能超過它的七成。</summary>
    public double MaxTripDays()
    {
        int cap = R.Pier.SupplyCapacity();
        int sailors = Math.Max(1, _bs.PlayerShips.Sum(s => (int)s.SailorCount));
        double full = cap / 2.0 * 10 / sailors;
        return Math.Max(4, full * 0.7);
    }

    /// <summary>全艦隊貨艙房間數（每艘最多 5 格，交易視窗一艘船 5 個貨艙格）。</summary>
    public int CargoCapacity() => _bs.PlayerShips.Sum(s => Math.Min(5, s.RoomTypes.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE)));

    public List<(int Cid, int Grade, int Cost)> HeldCargo()
    {
        var list = new List<(int, int, int)>();
        foreach (Ship s in _bs.PlayerShips)
        {
            int rooms = Math.Min(5, s.RoomTypes.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE));
            for (int j = 0; j < rooms && j < s.CargoSlots.Length; j++)
            {
                ShipCargoSlot c = s.CargoSlots[j];
                if (c.CommodityId != Uw4Constants.NO_COMMODITY) list.Add((c.CommodityId, c.Grade, c.BuyPrice));
            }
        }
        return list;
    }

    public uint SellPrice(int town, int cid, int grade) => R.Prices.GetSellPrice(town, cid, grade);

    /// <summary>某港目前開放的特產與估計報價、可買數（正常配額；配額 0 但本月沒人買過時可試買 1 件）。</summary>
    public List<SpecialtyOffer> OffersAt(int town)
    {
        var list = new List<SpecialtyOffer>();
        RuleBook r = R;
        for (int slot = 0; slot < 5; slot++)
        {
            int grade = r.Specialty.GetSpecialtyGrade(town, slot);
            int cid = r.Specialty.GetSpecialtyCommodity(town, slot, true);
            if (grade >= Uw4Constants.NO_SLOT || cid == Uw4Constants.NO_COMMODITY) continue;
            TownSpecialtySlot ts = W.Towns[town].SpecialtySlots[slot];
            int quota = r.Cart.GetBuyQuota(town, slot);
            if (quota == 0 && ts.MonthlyBought == 0 && ts.Stock > 0) quota = 1;
            uint price = r.Prices.GetBuyPrice(town, cid, grade);
            if (quota > 0) list.Add(new SpecialtyOffer(town, slot, cid, grade, price, quota));
            // Phase 4.0：主計長（會計 ≥ 160）、佔有率未滿 100%：正常配額買完後可用雙倍價買到庫存上限（TradeCartRules.UpdateOverbuyDoublePrice）。
            int extra = ts.Stock - Math.Max(0, quota);
            if (extra > 0 && PurserOverbuy(town)) list.Add(new SpecialtyOffer(town, slot, cid, grade, price * 2, extra) { Double = true });
        }
        return list;
    }

    private (long Day, int Town, bool Ok) _purserCache = (-1, -1, false);

    /// <summary>主計長能不能雙倍價多買（Core PurserCanOverbuy：旗艦主計室有人、會計能力 ≥ 160、本港玩家佔有率 &lt; 100）。</summary>
    public bool PurserOverbuy(int town)
    {
        if (Phase40Flags.NoTrend || town >= Uw4Constants.TOWN_COUNT) return false;
        if (_purserCache.Day == _bs.ElapsedDays && _purserCache.Town == town) return _purserCache.Ok;
        bool ok = false;
        try
        {
            RuleBook r = R;
            int purser = r.Crew.FindFlagshipRolePerson(Uw4Constants.PURSER_FLEET_ROLE);
            ok = Share(town) < 100 && purser != Uw4Constants.NO_PERSON && r.Ability.CalcAccountingCap(purser) >= Uw4Constants.PURSER_OVERBUY_CAPABILITY;
        }
        catch { ok = false; }
        _purserCache = (_bs.ElapsedDays, town, ok);
        return ok;
    }

    /// <summary>
    /// 本港賣不賣這件貨：本港價格不低於「範圍內其他已知港最高價」的 85%、或已連續帶了 3 段航程、
    /// 或本港就是當初規劃的賣出地且不虧太多（≥ 進價 90%）。
    /// </summary>
    public bool ShouldSellHere(int here, int cid, int grade, int cost, uint priceHere, bool isPlannedDestination, int legsHeld)
    {
        if (legsHeld >= 3) return true;
        if (isPlannedDestination && priceHere >= cost * 0.9) return true;
        double best = 0;
        double range = MaxTripDays();
        foreach (int t in TradeTowns())
        {
            if (t == here || Days(here, t) > range) continue;
            best = Math.Max(best, SellPrice(t, cid, grade));
        }
        return priceHere >= best * 0.85 && (priceHere >= cost || best < cost);
    }

    /// <summary>可用於買貨的錢：保留修船、補給、募兵的週轉金。</summary>
    public long TradeBudget()
    {
        long gold = _bs.Gold;
        // 週轉金：補給、修船、募兵。錢少時保留比例降到三分之一，小本也要能做生意（不然只會坐吃山空）。
        long reserve = Math.Min(1500 + 300L * _bs.ShipCount, gold / 3);
        return Math.Max(0, gold - reserve);
    }

    /// <summary>在 here 買、到 dest 賣的估計利潤與要買的商品（commodity → dest 估計賣價）。</summary>
    private (double Profit, Dictionary<int, uint> Buys) BuyValue(int here, int dest, int freeRooms, long budget)
    {
        var buys = new Dictionary<int, uint>();
        double profit = 0;
        var offers = OffersAt(here)
            .Select(o => (o, sell: SellPrice(dest, o.CommodityId, o.Grade)))
            // 雙倍價那一份要扣掉雙倍成本後仍有 ≥ 20% 淨利（黃金、香料、絲綢…這類高利差特產）。
            .Where(x => x.o.Double ? x.sell > x.o.Price * 1.2 : x.sell > x.o.Price * 1.08 + 20)
            .OrderByDescending(x => (double)x.sell - x.o.Price)
            .ToList();
        foreach (var (o, sell) in offers)
        {
            if (freeRooms <= 0) break;
            if (budget < o.Price) continue;
            int units = Math.Min(Math.Min(o.Quota, freeRooms), (int)(budget / Math.Max(1u, o.Price)));
            if (units <= 0) continue;
            profit += units * ((double)sell - o.Price);
            // Phase 4.0 流行品：目的港流行中的商品每賣一件海域勢力值 +1（SettlementRules 步驟 10；麗璐 ×2），折算約 300 金。
            if (!Phase40Flags.NoTrend && dest < W.Towns.Length && W.Towns[dest].TrendSlots.Any(ts => ts.CommodityId == o.CommodityId)) profit += units * 300.0;
            freeRooms -= units;
            budget -= units * (long)o.Price;
            buys[o.CommodityId] = sell;
        }
        return (profit, buys);
    }

    /// <summary>順路貨：本港（有佔有率）買、到 dest（有佔有率）賣的商品清單；Phase 3 主線航段順便跑商用。</summary>
    public Dictionary<int, uint> BuyFor(int here, int dest)
    {
        if (here >= Uw4Constants.TOWN_COUNT || dest >= Uw4Constants.TOWN_COUNT || Share(here) <= 0 || Share(dest) <= 0) return new Dictionary<int, uint>();
        int free = Math.Max(0, CargoCapacity() - HeldCargo().Count);
        return BuyValue(here, dest, free, TradeBudget()).Buys;
    }

    /// <summary>TradeAndGrow：挑「每天利潤」最高的路線。沒有像樣的路線回 null（讓探索或其他目標接手）。</summary>
    public GoalDecision? PlanTrade(int here)
    {
        if (here >= Uw4Constants.TOWN_COUNT) return null;
        double range = MaxTripDays();
        var held = HeldCargo();
        int free = Math.Max(0, CargoCapacity() - held.Count);
        long budget = TradeBudget();
        bool canBuyHere = Share(here) > 0;
        // 航程超過補給範圍的港也列入（出港時沿航線找中繼港分段補給，見 HopToward），只是距離本身就會讓分數變低。
        var allTowns = TradeTowns().Where(t => t != here && Days(here, t) <= range * 2.5 && Reachable(here, t)).ToList();
        int? focusReg = ActiveFocusRegion(here);
        var towns = focusReg is int fr0
            ? allTowns.Where(t => TownQueries.RegionOf(W, t) == fr0).ToList()
            : allTowns;
        if (towns.Count == 0) towns = allTowns;

        double bestScore = 0;
        GoalDecision? best = null;
        foreach (int b in towns)
        {
            double days = Days(here, b);
            double heldValue = held.Sum(h => Math.Max(0, (double)SellPrice(b, h.Cid, h.Grade) - h.Cost));
            var (buyProfit, buys) = canBuyHere ? BuyValue(here, b, free, budget) : (0.0, new Dictionary<int, uint>());
            double score = (heldValue + buyProfit) / (days + 1.5);
            if (score > bestScore && heldValue + buyProfit >= 150)
            {
                bestScore = score;
                best = new GoalDecision(GoalKind.TradeAndGrow, SeaDestination.Town(W, b, "跑商賣出"), score,
                    $"本港買 {buys.Count} 種、帶貨 {held.Count} 件 → {_bs.TownName(b)} 預估利潤 {heldValue + buyProfit:F0}／{days:F1} 天")
                { BuyHere = buys };
            }
        }
        // 兩段式：空船（或帶著貨）先去 A 買，再去 B 賣。只在本港沒有好貨時考慮，分數打八折。
        if (best == null || best.BuyHere is not { Count: > 0 })
        {
            int capacity = CargoCapacity();
            foreach (int a in towns)
            {
                double da = Days(here, a);
                foreach (int b in TradeTowns())
                {
                    if (b == a) continue;
                    if (focusReg is int fr1 && TownQueries.RegionOf(W, b) != fr1) continue;
                    double db = Days(a, b);
                    if (db > range * 2.5 || !Reachable(a, b)) continue;
                    var (p, _) = BuyValue(a, b, Math.Max(0, capacity - held.Count), budget);
                    double score = p / (da + db + 3) * 0.8;
                    if (score > bestScore && p >= 300)
                    {
                        bestScore = score;
                        best = new GoalDecision(GoalKind.TradeAndGrow, SeaDestination.Town(W, a, "跑商買入"), score,
                            $"去 {_bs.TownName(a)} 買、再賣到 {_bs.TownName(b)} 預估利潤 {p:F0}／{da + db:F1} 天");
                    }
                }
            }
        }
        if (best != null) LastReason = best.Reason;
        return best;
    }

    /// <summary>
    /// 探索：找航程範圍內最近的未發現港。已知港越少分數越高（換算成「每天等值金幣」和跑商比較）。
    /// </summary>
    public GoalDecision? PlanExplore(int here)
    {
        int known = KnownCount;
        (int x, int y) = here < Uw4Constants.TOWN_COUNT
            ? (W.TownStatics[here].SeaEntryX, W.TownStatics[here].SeaEntryY)
            : _nav.FleetPos();
        double range = MaxTripDays() * 0.8;
        int best = -1;
        double bestDays = double.MaxValue;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < W.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(W, t) || (W.Towns[t].TownFlags & 2) != 0 || Avoided(t)) continue;
            TownStatic st = W.TownStatics[t];
            double px = here < Uw4Constants.TOWN_COUNT
                ? RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, here, t)
                : PassMap.PixelDistance(x, y, st.SeaEntryX, st.SeaEntryY) * 1.5;
            double days = px / _nav.PlanPixelsPerDay + 1;
            // 回程也要夠：去程不超過範圍的一半多一點
            if (days > range * 0.6) continue;
            // 同距離時隨機打散，避免每局都走一模一樣的路
            days += _rng.NextDouble() * 0.5;
            if (days < bestDays)
            {
                bestDays = days;
                best = t;
            }
        }
        if (best < 0) return null;
        double value = known < 6 ? 100000 : 4000.0 / (known + 1);
        double score = value / (bestDays + 1);
        return new GoalDecision(GoalKind.ExploreNearbyPorts, SeaDestination.Town(W, best, "探索未知港"), score,
            $"探索 {_bs.TownName(best)}（已知 {known} 港，約 {bestDays:F1} 天）");
    }

    /// <summary>
    /// 擴張：錢夠時去最近的「可簽合約」已知港取得佔有率（之後才能在那裡交易）。能交易的港越少分數越高。
    /// </summary>
    public GoalDecision? PlanExpand(int here)
    {
        double range = MaxTripDays() * 0.8;
        int best = -1;
        double bestDays = double.MaxValue;
        foreach (int t in KnownTowns())
        {
            if (t == here || Avoided(t) || !Contractable(t) || !WantContract(t)) continue;
            double d = here < Uw4Constants.TOWN_COUNT ? Days(here, t) : 3;
            if (d > range) continue;
            if (d < bestDays)
            {
                bestDays = d;
                best = t;
            }
        }
        if (best < 0) return null;
        int tradeTowns = TradeTownCount;
        double value = tradeTowns < 3 ? 50000 : 6000.0 / tradeTowns;
        return new GoalDecision(GoalKind.FightOrInvestForce, SeaDestination.Town(W, best, "簽合約取得佔有率"), value / (bestDays + 1),
            $"去 {_bs.TownName(best)} 簽合約（能交易的港 {tradeTowns} 個，約 {bestDays:F1} 天，一袋 {ContractFee(best)} 金）");
    }

    private readonly Dictionary<int, long> _shipyardTried = new();

    /// <summary>港內買船沒成（太貴、沒有可買的船）：這個造船廠一段時間內不再專程去（預設 120 天；只是錢不夠時 30 天）。</summary>
    public void MarkShipyardTried(int town, int days = 120) => _shipyardTried[town] = _bs.ElapsedDays + days;

    /// <summary>
    /// 想買船的門檻（PortManager 同一條）：艦隊未滿 5 艘、錢夠買一艘並留下募兵與跑商週轉金。
    /// Phase 3.5：交易所賣價不隨數量下跌、每格貨艙＝一批貨，所以「船數 × 貨艙格」就是跑商的規模；
    /// 第二、三艘船回本最快（一艘 2 萬的中型船就多 4 格貨艙），門檻放低，讓雪球早點滾起來。
    /// </summary>
    public bool WantShip() => _bs.ShipCount < 5 && _bs.Gold >= ShipBuyThreshold(_bs.ShipCount);

    public static long ShipBuyThreshold(int ships) => ships switch
    {
        <= 1 => 26000,
        2 => 34000,
        3 => 45000,
        _ => 60000,
    };

    /// <summary>買船時至少要留下的錢（募兵＋補給＋第一趟貨）。</summary>
    public long ShipBuyReserve() => 7000 + 2500L * _bs.ShipCount;

    /// <summary>破產自救：錢快見底、又有不只一艘船 → 要到有造船廠的港賣一艘。</summary>
    public bool WantSellShip() => (_bs.Gold < 3000 || (_bs.Gold < 5000 && HeldCargo().Count == 0)) && _bs.ShipCount > 1;

    /// <summary>有造船廠（招牌位元 2）的港。</summary>
    /// <summary>有可用的造船廠（Phase 3.9：城市怒氣中的港造船廠不開，不算）。</summary>
    public bool HasShipyard(int town) => town < Uw4Constants.TOWN_COUNT && (W.Towns[town].FacilityBitmask & (1u << 2)) != 0 && (Phase39Flags.OldAngry || (W.Towns[town].TownFlags & 4) == 0);

    /// <summary>
    /// 修船：有船耐久低於 60%、本港又沒有造船廠時，去最近的有造船廠的已知港（分數壓過主線）。
    /// Phase 3.5：蒂雅在牙買加（沒造船廠）船傷了，出港→「緊急：船體耐久過低」→折回牙買加，無限循環把錢燒光到 1 金。
    /// </summary>
    public GoalDecision? PlanRepair(int here)
    {
        if (here >= Uw4Constants.TOWN_COUNT || _nav.MinHullRatio() >= 0.6 || HasShipyard(here)) return null;
        if (Phase39Flags.OldRepair) return PlanRepairOld(here);
        // Phase 3.9：排除「緊急改道兩次以上」的避開港，優先選現有水糧到得了（航程 ≤ 七成補給天數）的造船廠。
        // 第一版不看避開也不看到不到得了：赫德拉姆在綠角（沒造船廠）耐久 21%，一直選逆風北上 78 天外的塞爾維亞，
        // 可航行只有 23 天，出港→緊急折返重複 1,140 次（西非死結）。
        double range = MaxTripDays();
        int best = -1, bestReach = -1;
        double bestDays = double.MaxValue, bestReachDays = double.MaxValue;
        foreach (int t in KnownTowns())
        {
            if (t == here || !HasShipyard(t) || Avoided(t) || _nav.IsHostileMonopoly(t)) continue;
            double d = WindDays(here, t);
            if (d < bestDays)
            {
                bestDays = d;
                best = t;
            }
            if (d <= range && d < bestReachDays)
            {
                bestReachDays = d;
                bestReach = t;
            }
        }
        if (bestReach >= 0)
            return new GoalDecision(GoalKind.UpgradeFleet, SeaDestination.Town(W, bestReach, "修船"), 2e6,
                $"船體耐久 {_nav.MinHullRatio():P0}，本港沒有造船廠，去 {_bs.TownName(bestReach)} 修船（約 {bestReachDays:F1} 天）");
        if (best < 0) return null;
        // 最近的造船廠在補給範圍外：先到「到得了、而且離該造船廠更近」的中繼港（西非北上頂風時，往南／東南的港多半就是這種）。
        int hop = -1;
        double hopLeft = Days(here, best);
        foreach (int t in KnownTowns())
        {
            if (t == here || Avoided(t) || _nav.IsHostileMonopoly(t)) continue;
            double d = WindDays(here, t);
            if (d > range) continue;
            double left = Days(t, best);
            if (left < hopLeft - 2)
            {
                hopLeft = left;
                hop = t;
            }
        }
        if (hop < 0) return null; // 到不了任何更近的港：不硬去（避免出港→折返無限循環），照常跑商／主線
        RepairHops++;
        return new GoalDecision(GoalKind.UpgradeFleet, SeaDestination.Town(W, hop, "修船中繼"), 2e6,
            $"船體耐久 {_nav.MinHullRatio():P0}，最近的造船廠 {_bs.TownName(best)} 約 {bestDays:F0} 天超出補給範圍（{range:F0} 天），先到 {_bs.TownName(hop)}（離它 {hopLeft:F0} 天）");
    }

    private GoalDecision? PlanRepairOld(int here)
    {
        int best = -1;
        double bestDays = double.MaxValue;
        foreach (int t in KnownTowns())
        {
            if (t == here || !HasShipyard(t)) continue;
            double d = Days(here, t);
            if (d < bestDays)
            {
                bestDays = d;
                best = t;
            }
        }
        if (best < 0) return null;
        return new GoalDecision(GoalKind.UpgradeFleet, SeaDestination.Town(W, best, "修船"), 2e6,
            $"船體耐久 {_nav.MinHullRatio():P0}，本港沒有造船廠，去 {_bs.TownName(best)} 修船（約 {bestDays:F1} 天）");
    }

    /// <summary>Phase 3.9：逆風修正後的航程天數（here 的入口往 t 的方位，在目前風下的有效航速比例）。</summary>
    public double WindDays(int here, int t)
    {
        double d = Days(here, t);
        if (here >= Uw4Constants.TOWN_COUNT || t >= Uw4Constants.TOWN_COUNT) return d;
        TownStatic a = W.TownStatics[here], b = W.TownStatics[t];
        return d / _nav.WindFactor(a.SeaEntryX, a.SeaEntryY, b.SeaEntryX, b.SeaEntryY);
    }

    /// <summary>Phase 3.9：修船走中繼港的次數（報告用）。</summary>
    public int RepairHops { get; private set; }

    /// <summary>
    /// 升級艦隊：想買船但本港沒有造船廠時，去航程內最近、有造船廠的已知港（加勒比、印度洋有不少港沒造船廠）。
    /// </summary>
    public GoalDecision? PlanUpgradeFleet(int here)
    {
        bool sell = WantSellShip();
        if ((!WantShip() && !sell) || here >= Uw4Constants.TOWN_COUNT) return null;
        if (HasShipyard(here) && !(_shipyardTried.TryGetValue(here, out long h) && _bs.ElapsedDays < h)) return null;
        double range = MaxTripDays() * 0.8;
        int best = -1;
        double bestDays = double.MaxValue;
        foreach (int t in KnownTowns())
        {
            if (t == here || Avoided(t) || !HasShipyard(t)) continue;
            if (_shipyardTried.TryGetValue(t, out long until) && _bs.ElapsedDays < until) continue;
            // Phase 3.9：破產自救賣船時用逆風修正後的天數（頂風的港估得比較遠）。
            double d = sell ? WindDays(here, t) : Days(here, t);
            if (d > range || d >= bestDays) continue;
            bestDays = d;
            best = t;
        }
        if (best < 0) return null;
        if (sell)
            return new GoalDecision(GoalKind.UpgradeFleet, SeaDestination.Town(W, best, "賣船自救"), 1e5,
                $"破產自救（金 {_bs.Gold}、船 {_bs.ShipCount}），去有造船廠的 {_bs.TownName(best)} 賣一艘（約 {bestDays:F1} 天）");
        return new GoalDecision(GoalKind.UpgradeFleet, SeaDestination.Town(W, best, "買船"), 20000 / (bestDays + 1),
            $"想買船（金 {_bs.Gold}、船 {_bs.ShipCount}），去有造船廠的 {_bs.TownName(best)}（約 {bestDays:F1} 天）");
    }

    /// <summary>
    /// 分段補給：目的港超出補給範圍時，沿 sail_routes 的最短航線找「範圍內最遠的已知中繼港」先去那裡（到港後重新規劃，通常會繼續往目的地）。
    /// </summary>
    public SeaDestination HopToward(int here, SeaDestination dest)
    {
        if (dest.TownId is not int target || here >= Uw4Constants.TOWN_COUNT) return dest;
        double range = MaxTripDays();
        if (Days(here, target) <= range) return dest;
        double safeLegPx = (range / 0.7) * Math.Max(60, _nav.PlanPixelsPerDay) * 0.72;
        IReadOnlyList<Uw4.Core.Sailing.SailRoute>? path = Phase41Flags.NoRapidKite
            ? _bs.Data.Texts.SailRoutes.Path(here, target)
            : (RouteDistance.SafePath(W, _bs.Data.Texts.SailRoutes, here, target, safeLegPx, t => !_nav.IsHostileMonopoly(t) && !_nav.AngryBlocked(t))
                ?? RouteDistance.SafePath(W, _bs.Data.Texts.SailRoutes, here, target, safeLegPx, t => !_nav.IsHostileMonopoly(t)));
        if (path is not { Count: > 1 }) return dest;
        int cur = here, hop = -1, first = -1;
        double acc = 0;
        foreach (var r in path)
        {
            int next = Uw4.Core.Sailing.SailRoutes.OtherEnd(r, cur);
            if (next < 0) break;
            acc += r.Length / _nav.PlanPixelsPerDay + 1;
            if (first < 0 && next < Uw4Constants.TOWN_COUNT && TownQueries.IsActive(W, next) && !Avoided(next)) first = next;
            if (acc > range * 0.85) break;
            // 未發現的港也可當中繼（順路開圖；靠過去 Core 一樣會問停靠）。
            if (next < Uw4Constants.TOWN_COUNT && TownQueries.IsActive(W, next) && !Avoided(next)) hop = next;
            cur = next;
        }
        if (hop < 0 && !Phase41Flags.NoRapidKite) hop = first;
        return hop >= 0 && hop != target ? SeaDestination.Town(W, hop, $"中繼補給（往 {_bs.TownName(target)}）") : dest;
    }

    /// <summary>
    /// 走得到：航程在補給範圍內，或沿航線找得到範圍內的中繼港（HopToward 會分段）。
    /// 第一版只看「範圍 2.5 倍內」，蒂雅從希拉雷奧湟橫渡大西洋去聖多明尼加（40 天、中途沒港）餓死回標題。
    /// </summary>
    public bool Reachable(int a, int b)
    {
        double range = MaxTripDays();
        if (Days(a, b) <= range) return true;
        SeaDestination d = SeaDestination.Town(W, b, "");
        SeaDestination hop = HopToward(a, d);
        return hop.TownId is int h && h != b && Days(a, h) <= range;
    }

    /// <summary>都沒有可做的事：隨機去航程內的另一個已知港（讓時間前進、物價變動、可能遇到新港）。</summary>
    private int _wanderHome = -1;
    private long _wanderUntil;

    public GoalDecision Wander(int here)
    {
        // Phase 3.5（伍丁 17 萬→0 的主因之一）：沒有好路線時每到一港就重新亂選，結果在西非兩個小港之間來回、每趟都在付補給費。
        // 選定「回據點」後黏著 90 天，沿途分段（HopToward）一路回去，到了才重選。
        // R2 鎖區護欄：若已鎖定主攻海域，取消任何跨海區的舊回據點目標。
        int? focusReg = ActiveFocusRegion(here);
        if (_wanderHome >= 0 && focusReg is int frw && TownQueries.RegionOf(W, _wanderHome) != frw) _wanderHome = -1;
        if (_wanderHome >= 0 && _wanderHome != here && _bs.ElapsedDays < _wanderUntil && !Avoided(_wanderHome))
            return new GoalDecision(GoalKind.TradeAndGrow, SeaDestination.Town(W, _wanderHome, "回據點"), 0.01, $"沒有好路線，繼續回據點 {_bs.TownName(_wanderHome)}");
        _wanderHome = -1;
        GoalDecision d = WanderPick(here);
        if (d.Destination?.TownId is int t && d.Destination.Why == "回據點")
        {
            _wanderHome = t;
            _wanderUntil = _bs.ElapsedDays + 90;
        }
        return d;
    }

    private GoalDecision WanderPick(int here)
    {
        double range = MaxTripDays() * 0.8;
        int? focusReg = ActiveFocusRegion(here);
        // 閒逛優先去「能交易、佔有率最高」的港（鎖區時限同海域），沒有才隨機去範圍內的已知港。
        int home = TradeTowns()
            .Where(t => t != here && (focusReg == null || TownQueries.RegionOf(W, t) == focusReg.Value))
            .OrderByDescending(t => Share(t) * (W.Towns[t].EconomyDev + 1000))
            .FirstOrDefault(-1);
        if (home < 0 && focusReg == null)
            home = TradeTowns().Where(t => t != here).OrderByDescending(t => Share(t) * (W.Towns[t].EconomyDev + 1000)).FirstOrDefault(-1);
        if (home >= 0 && (_rng.Next(3) > 0 || _bs.Gold < 20000))
            return new GoalDecision(GoalKind.TradeAndGrow, SeaDestination.Town(W, home, "回據點"), 0.01, $"沒有好路線，回佔有率最高的 {_bs.TownName(home)}（{Share(home)}%）");
        var towns = KnownTowns().Where(t => t != here && !Avoided(t)
            && (focusReg == null || TownQueries.RegionOf(W, t) == focusReg.Value)
            && (here >= Uw4Constants.TOWN_COUNT || Days(here, t) <= range)).ToList();
        if (towns.Count == 0 && focusReg != null)
            towns = KnownTowns().Where(t => t != here && !Avoided(t) && TownQueries.RegionOf(W, t) == focusReg.Value).OrderBy(t => Days(here, t)).Take(2).ToList();
        if (towns.Count == 0)
            towns = KnownTowns().Where(t => t != here && !Avoided(t) && (here >= Uw4Constants.TOWN_COUNT || Days(here, t) <= range)).ToList();
        if (towns.Count == 0 && here < Uw4Constants.TOWN_COUNT) towns = KnownTowns().Where(t => t != here).OrderBy(t => Days(here, t)).Take(1).ToList();
        if (towns.Count == 0) return new GoalDecision(GoalKind.TradeAndGrow, null, 0, "沒有其他已知港");
        int pick = towns[_rng.Next(towns.Count)];
        return new GoalDecision(GoalKind.TradeAndGrow, SeaDestination.Town(W, pick, "閒逛"), 0.01, $"沒有好路線，閒逛到 {_bs.TownName(pick)}");
    }
}
