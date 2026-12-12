using Uw4.Bot.Harness;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>
/// Phase 3.9 戰艦甲板改造（造船廠「改造」；七主角共用，全部照 Core 規則）：
/// <list type="bullet">
/// <item>Core 規則（RemodelSession／ShipyardRules）：艙室 7 兵員室（+60 水手容量、上限 4 間）、8 武裝砲台（+20 必要水手、上限 4 間、舷側砲彈威力 ×(3n＋1)）、
/// 9 物資倉庫（+100 水糧容量、至少留 2 間）、10 貨物倉庫（上限 5 間）彼此輪替（點一次換下一種）；裝甲板（船體 bit 2，大型船 +10 耐久）每艘都能裝，
/// 二層裝甲（bit 3）要劇情旗標 30。費用：艙室互換免費（工期 2 天），砲台數增加收「大砲估值」全額差（威力權重×{1,3,9,27,81}[砲台數]×20），
/// 換大砲收「新估值 − 舊估值÷2」，船體裝備每項 800～1200 金。</item>
/// <item>決戰配置：砲台 4（錢不夠就 3）＋本港最好的大砲＋裝甲；剩下的艙位在「兵員室」與「物資倉庫」間取最佳——
/// 決戰水手上限＝Min(容量, 水糧撐 <see cref="WarFormDays"/> 天的人數)，水糧每間倉庫 100（水、糧各半）、每 10 人每天吃 1；
/// 貨艙保留 3 間（主線買貨、跑商）。</item>
/// </list>
/// </summary>
public sealed partial class PortManager
{
    /// <summary>決戰形態要保留的續航天數（募滿戰鬥水手後至少還能航行這麼久）。</summary>
    public static int WarFormDays => Phase40Flags.WarFormDays;

    /// <summary>Phase 3.9：主線要靠海戰破局（攻港／獵艦／交戰中擠市佔）且資金充裕 → 規劃戰艦改造。</summary>
    public Func<bool>? WarRefitWanted { get; set; }

    /// <summary>Phase 3.9：決戰形態（在主攻海域準備開戰）→ 水手募到「水糧撐 WarFormDays 天」的上限。</summary>
    public Func<bool>? WarForm { get; set; }

    public int Refits { get; private set; }
    public List<string> RefitLog { get; } = new();

    /// <summary>決戰形態靠港次數、募兵到決戰上限的次數（報告用）。</summary>
    public int WarFormVisits { get; private set; }

    private sealed record RefitPlan(byte[] Rooms, int Hull, int Cannon, long Cost, string Note, double Before, double After)
    {
        /// <summary>Phase 4.0：目標帆裝（追加頂帆 bit 4、三角帆 bit 8）；null＝不動。</summary>
        public byte[]? Sail { get; init; }
    }

    public enum RefitIntent { Auto, MerchantCargo, SailsOnly, War }

    /// <summary>上層（宏動作／策略）可明確指定本次進船廠的改造意圖；null／Auto 則依現況自動規劃。</summary>
    public RefitIntent? ForcedRefitIntent { get; set; }

    /// <summary>上層覆寫戰艦改造門檻與保留金（null＝使用預設值，不再鎖死 60/80 萬）。</summary>
    public long? WarRefitGoldOverride { get; set; }
    public long? WarRefitKeepOverride { get; set; }

    /// <summary>商船擴貨艙完成的船數（報告／測試用）。</summary>
    public int CargoRefits { get; private set; }

    private readonly List<int> _refitQueue = new();
    private readonly Dictionary<int, RefitPlan> _refitPlans = new();
    private readonly Dictionary<int, long> _refitDay = new();
    private readonly Dictionary<int, long> _cargoRefitDay = new();
    private int _refitShip = -1;
    private long _refitKeepGold;
    private const long SailRefitKeep = 15000;
    private const long SailRefitMinGold = 30000;
    private bool _refitMenuTried;
    private readonly int[] _refitClicks = new int[31];
    private int _refitHullClicks;
    private readonly int[] _refitSailClicks = new int[9];
    private int _refitBowClicks, _refitSternClicks;
    private bool _refitCannonOpened;
    private long _lastRefitPlanDay = -9999;

    private static readonly bool NoRefit = Environment.GetEnvironmentVariable("UW4BOT_NOREFIT") == "1";

    /// <summary>
    /// 改造的存款門檻。第一版 40 萬就改（貨艙 4→2、砲台錢一次花掉），拉斐爾 4 種子消融：改造版必經 55、關掉改造 69——
    /// 跑商是買勢力值的錢源，貨艙砍半後存款一輩子到不了 60 萬。改成 100 萬以上、只動用 100 萬以上的部分，貨艙保留 3 間。
    /// </summary>
    private const long RefitMinGold = 1000000;
    private const int KeepCargo = 3;

    private bool RefitPending => _refitQueue.Count > 0;

    private static int CountOf(byte[] rooms, int t) => rooms.Count(r => r == t);

    /// <summary>
    /// 規劃本港要改造哪些船（靠港建任務時呼叫）。條件：主線要海戰、本港有造船廠且未怒氣、存款 ≥ 40 萬、30 天內沒規劃過。
    /// 每艘大型船算一份決戰配置，費用照船廠實際市況與船木工折扣，預算＝存款 − Max(25 萬, 安全週轉金)。
    /// </summary>
    private readonly HashSet<int> _refitPickedOnce = new();

    private void PlanWarRefit(int town)
    {
        _refitPickedOnce.Clear();
        _refitQueue.Clear();
        _refitPlans.Clear();
        _refitShip = -1;
        _refitMenuTried = false;
        if (NoRefit || Phase39Flags.P39Off) return;
        if (!FacilityOpen(town, FacilityShipyard) || (W.Towns[town].TownFlags & 4) != 0) return;
        RefitIntent intent = ForcedRefitIntent ?? RefitIntent.Auto;
        bool war = intent == RefitIntent.War || (intent == RefitIntent.Auto && WarRefitWanted?.Invoke() == true);

        bool rapidPortUpgrade = WarConfig && W.Towns[town].MilitaryDev >= 7000
            && _bs.PlayerShips.Any(s => R.Ships.SizeClass(s) == 2 && s.CannonId < 5);
        long effWarGold = rapidPortUpgrade ? Math.Min(WarRefitGold, 250000) : WarRefitGold;

        // 明確要求商船擴艙，或一般模式尚未要改戰艦時：優先免費／低價把貨艙擴到 5 格（含萬用追加艙 21/22 與伍丁 3 號船兵員室），並順手追加帆。
        if (intent == RefitIntent.MerchantCargo || (intent == RefitIntent.Auto && !(war && _bs.Gold >= effWarGold)))
        {
            if (PlanMerchantCargoRefit(town, allowSails: !Phase40Flags.NoSail && _bs.Gold >= SailRefitMinGold,
                    allowDowngradeWarship: intent == RefitIntent.MerchantCargo))
                return;
        }
        // 僅追加帆（門檻由 15 萬降至 3 萬，每面帆僅約 1,000 金）。
        if (intent == RefitIntent.SailsOnly || (intent == RefitIntent.Auto && !Phase40Flags.NoWarRefit && !Phase40Flags.NoSail && !(war && _bs.Gold >= effWarGold) && _bs.Gold >= SailRefitMinGold && _bs.ElapsedDays - _lastSailPlanDay >= 60))
        {
            PlanSailRefit(town);
            return;
        }
        if (intent is RefitIntent.MerchantCargo or RefitIntent.SailsOnly) return;
        bool cannonUp = WarConfig && W.Towns[town].MilitaryDev >= 5000 && _bs.PlayerShips.Any(s => R.Ships.SizeClass(s) == 2 && s.CannonId < R.Shipyard.AvailableCannonTypesCount(W.Towns[town].MilitaryDev) - 1);
        if (!war || _bs.Gold < effWarGold || (_bs.ElapsedDays - _lastRefitPlanDay < 30 && !cannonUp && !rapidPortUpgrade && intent != RefitIntent.War)) return;
        try
        {
            RuleBook r = R;
            int mil = W.Towns[town].MilitaryDev;
            int bestCannon = r.Shipyard.AvailableCannonTypesCount(mil) - 1;
            // 預算＝存款 − Max(100 萬, 安全週轉金×2)（主線買勢力值、投資要留錢）；但人已站在 7000 軍港換 #5 連射砲時放寬保留金至 12 萬立即裝滿！
            _refitKeepGold = rapidPortUpgrade ? Math.Max(120000, SafetyReserve) : Math.Max(WarRefitKeep, SafetyReserve * 2);
            long budget = SpendableRefitGold;
            // 依艦隊順序（旗艦優先：旗艦沉＝GameOver）逐艘分配預算；120 天內改過的船不再改（除非之後更有錢再規劃）。
            var ships = _bs.PlayerFleet.ShipInstanceIds.Where(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length).Select(id => (int)id)
                .Where(id => r.Ships.SizeClass(W.Ships[id]) == 2 && !(_refitDay.TryGetValue(id, out long d) && _bs.ElapsedDays - d < 120 && !(WarConfig && bestCannon > W.Ships[id].CannonId))).ToList();
            if (ships.Count == 0) return;
            // 固定上限 3 砲台：3 砲台連射砲 #5 已達無敵風箏門檻，且每艘省 30 必要水手＋多留 1 格物資倉，
            // 徹底避免 4 砲台把大洋續航壓死在 13～17 天導致橫渡大西洋與加勒比海攻港無限緊急折返。
            int gCap = 3;
            long left = budget;
            var notes = new List<string>();
            int plannedFleetCargo = _bs.PlayerShips.Sum(ship => CountOf(ship.RoomTypes, 10));
            int needFleetCargo = Phase43Flags.NoCombat43 ? 0 : Math.Max(2, MinFleetCargoSlots?.Invoke() ?? 2);
            foreach (int id in ships)
            {
                int currentCargo = CountOf(W.Ships[id].RoomTypes, 10);
                // 後一艘以本批已排定的貨艙數為準，避免多艘同時規劃時各自重複扣同一批空間。
                int otherCargo = plannedFleetCargo - currentCargo;
                int reserve = Math.Clamp(needFleetCargo - otherCargo, 0, currentCargo);
                RefitPlan? plan = BestRefit(town, id, bestCannon, left, gCap, reserve);
                if (plan == null) continue;
                plannedFleetCargo = otherCargo + CountOf(plan.Rooms, 10);
                left -= plan.Cost;
                _refitPlans[id] = plan;
                _refitQueue.Add(id);
                notes.Add($"{_bs.Data.Texts.ShipDisplayName(W, id)}：{plan.Note}（約 {plan.Cost:N0} 金，戰力 {plan.Before:F0}→{plan.After:F0}）");
            }
            if (_refitQueue.Count > 0)
            {
                _lastRefitPlanDay = _bs.ElapsedDays;
                if (_log.Count < 20000) _log.Add($"[戰艦改造] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)}（武裝 {mil}、可裝大砲 #{bestCannon}、金 {_bs.Gold:N0}、預算 {budget:N0}）規劃：{string.Join("；", notes)}");
            }
        }
        catch (Exception ex)
        {
            if (_log.Count < 20000) _log.Add($"[戰艦改造] 規劃例外：{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>決戰形態的水手上限：每船 Min(容量, 本船水糧撐 WarFormDays 天) 的估計（艦隊水糧共用，這裡用本船倉庫數近似；只用來比較改造前後）。</summary>
    private static int WarCrew(int cap, int supplyRooms) => Math.Min(cap, supplyRooms * 100 / 2 * 10 / WarFormDays);

    /// <summary>Phase 4.3：未完成結局閉包事件所需的全艦隊最少貨艙格數（由 QuestPlayer 接上，避免零貨艙改造讓需帶 5 格貨的主線永久做不動）。</summary>
    public Func<int>? MinFleetCargoSlots { get; set; }

    /// <summary>精簡水手（必要 ×1.04）時這艘船自己的水糧撐幾天（每間倉庫 100、水糧各半、每 10 人每天 1 份）。</summary>
    private static double LeanRange(int supplyRooms, int required) => supplyRooms * 100 / 2.0 * 10 / Math.Max(1, required * 1.04);

    /// <summary>
    /// 一艘船的最佳決戰配置：列舉（砲台 g、兵員室 c、物資倉庫 s），貨艙保留 2 間（或目前載貨格數），在兩個約束下取決戰戰力最高者：
    /// ①物資倉庫只增不減；②精簡水手的續航 ≥ Min(28 天, 改造前)——每間砲台要多 20 名必要水手，Phase 3.9 第一版不管續航，
    /// 伍丁 5 艘船砲台 2→4 後必要水手 400→611、續航剩 12 天，在麻六甲一帶斷糧回標題；拉斐爾種子 4 則是倉庫 5→4 在那霸外斷糧。
    /// 大砲換本港可裝最好的（付不起就不換）；加裝甲板（劇情旗標 30 成立再加二層裝甲）。費用使用當前城鎮和船木工。
    /// </summary>
    private RefitPlan? BestRefit(int town, int shipId, int bestCannon, long budget, int gCap, int reserve)
    {
        RuleBook r = R;
        Ship ship = W.Ships[shipId];
        byte[] cur = ship.RoomTypes;
        bool figure = ShipyardRules.FigureheadOf(ship) != null;
        int sizeClass = r.Ships.SizeClass(ship);
        // 納入萬用追加艙（房型 21/22；中型格 24 與大型格 30 不可改砲台 8，由 AssignRespectingExtraSlots 嚴格遵守 Core 規則）。
        var slots = Enumerable.Range(0, cur.Length).Where(i => (cur[i] is >= 7 and <= 10 or 21 or 22) && !(figure && i == 4)).ToList();
        int maxCannonSlots = slots.Count(i => CanBeCannonSlot(sizeClass, i));
        int n = slots.Count;
        if (n < 6) return null;
        int loaded = ship.CargoSlots.Take(Math.Min(5, CountOf(cur, 10))).Count(c => c.CommodityId != Uw4Constants.NO_COMMODITY);
        int hull = ship.EquipmentFlags | (1 << 2) | (r.Shipyard.DoubleArmorUnlocked ? 1 << 3 : 0);
        int curG = CountOf(cur, 8), curC = CountOf(cur, 7), curS = Math.Max(2, CountOf(cur, 9));
        // Phase 4.0 戰艦配置（WarConfig）：貨艙降到 2 間（全隊 5 艘仍留 ≥ 10 格給主線商品）、精簡續航門檻 18 天、物資倉庫可以減到 4 間（續航照樣要過門檻）。
        // Phase 3.9 的「貨艙留 3、續航 ≥ Min(28, 改造前)、倉庫只增不減」把 11 格可改艙室的大船鎖死在砲台 1→1（加一間砲台多 20 名必要水手，續航就掉到 28 天以下）。
        bool warCfg = WarConfig;
        int keepCargo = warCfg ? 2 : KeepCargo;
        // 有穩定地方艦隊收入時，僚艦可只留下主線所需的貨艙，把空位全轉物資倉庫（續航 25→40 天、斷糧砍半）：
        // 實測（V5.10b）v0 大船線在 80 萬+1 地方艦隊即降 0 貨艙讓通關衝回 12/32、>=6/7=19、GO=0、title 砍半；
        // 但方案 B 前期現金較薄，需等資金 ≥ 200 萬＋≥2 地方艦隊才將僚艦降至 0 貨艙，避免經濟乾涸。
        bool v0EarlySupply = !PreferSchemeBOpening && ((_bs.Gold >= 800000 && ActiveProxyFleets() >= 1) || _bs.Gold >= 1500000 || ActiveProxyFleets() >= 2);
        if (warCfg && !Phase41Flags.NoFleet && shipId != _bs.PlayerFleet.ShipInstanceIds[0]
            && (v0EarlySupply || (_bs.Gold >= 2000000 && ActiveProxyFleets() >= 2) || (!Phase42Flags.NoRapid42 && _bs.Gold >= 1200000 && ActiveProxyFleets() >= 3)))
            keepCargo = 0;
        keepCargo = Math.Max(keepCargo, reserve);
        // 物資倉庫仍只增不減（v3 試過允許減到 4 間：配合決戰形態，3 局撤退後斷糧回標題）。
        int minSup = curS;
        int k = Math.Min(Math.Max(loaded, Math.Min(keepCargo, CountOf(cur, 10))), Math.Max(0, n - minSup - curG));
        if (k < Math.Max(reserve, loaded)) return null;
        int rest = n - k;
        byte[] sail = warCfg && !Phase40Flags.NoSail ? SailUpgrade(ship, out _) : ship.SailConfig;
        if (warCfg && !Phase40Flags.NoSail) hull = HullSails(ship, hull);
        double curRange = LeanRange(CountOf(cur, 9), r.Ships.RequiredCrew(ship));
        // 嚴格大洋續航保護：3 砲台戰艦改完精簡續航必須 ≥ 22 天（避免 t26 等小大船被改成 8～12 天續航而在東南亞／大西洋斷糧回標題）。
        // 若原本船的續航已低於 22 天，仍要求改完不低於 max(curRange, 18) 且優先增加物資倉而非再加砲台。
        double minRange = warCfg ? 22.0 : Math.Min(28, curRange);
        double before = WarRate(ship, cur, ship.CannonId, ship.EquipmentFlags);
        int[] cannons = bestCannon > ship.CannonId ? new[] { bestCannon, ship.CannonId } : new[] { (int)ship.CannonId };
        var options = new List<(byte[] Target, int G, int C, int S, double Rate, double Range)>();
        for (int g = curG; g <= Math.Min(Math.Min(3, maxCannonSlots), Math.Max(curG, gCap)); g++)
            for (int c = 0; c <= 4; c++)
            {
                int sup = rest - g - c;
                if (sup < minSup) continue;
                byte[] target = Assign(cur, slots, sizeClass, c, g, sup, k);
                var tmp = new Ship { ShipTypeId = ship.ShipTypeId, EquipmentFlags = (ushort)hull, SailConfig = sail, RoomTypes = target };
                double range = LeanRange(sup, r.Ships.RequiredCrew(tmp));
                // 若要增加砲台（g > curG），改完精簡續航必須 ≥ 22 天；不加砲台（僅換砲／加裝甲／補物資倉）則允許至少不低於原本續航。
                double reqRange = g > curG ? Math.Max(22.0, minRange) : Math.Min(22.0, curRange);
                if (range < reqRange - 0.01) continue;
                double rate = WarRate(ship, target, bestCannon > ship.CannonId ? bestCannon : ship.CannonId, hull);
                if (!Phase41Flags.NoRapidKite && warCfg && (bestCannon == 5 || ship.CannonId == 5))
                {
                    if (g == 3 && range >= 26) rate += 450;
                    else if (g >= 3 && range >= 22) rate += 260;
                }
                if (range >= 28) rate += 120;
                options.Add((target, g, c, sup, rate, range));
            }
        foreach (var o in options.OrderByDescending(o => o.Rate).ThenByDescending(o => o.Range))
        {
            foreach (int cannon in cannons)
            {
                if (o.Target.SequenceEqual(cur) && cannon == ship.CannonId && hull == ship.EquipmentFlags && sail.SequenceEqual(ship.SailConfig)) return null;
                long cost;
                try { cost = RefitPrice(town, ship, new RemodelPlan(sail, hull, o.Target, cannon, ship.Name)); }
                catch { continue; }
                if (cost > budget) continue;
                double after = WarRate(ship, o.Target, cannon, hull);
                // Phase 4.1b：重加農 #4 與連射砲 #5 的基礎威力都是 5，但射程 70→98 是決定性躍升（全遊戲 NPC 0 艘裝 #5）；
                // 原本 after == before 被 after < before * 1.05 擋掉，導致換過 #4 後永遠不換 #5。
                bool rapidUp = !Phase41Flags.NoRapidKite && cannon == 5 && ship.CannonId < 5;
                if (!rapidUp && after < before * 1.05) continue;
                bool sailUp = !sail.SequenceEqual(ship.SailConfig) || (hull & 3) != (ship.EquipmentFlags & 3);
                string note = $"砲台 {curG}→{o.G}、兵員室 {curC}→{o.C}、物資倉庫 {CountOf(cur, 9)}→{o.S}、貨艙 {CountOf(cur, 10)}→{k}、大砲 #{ship.CannonId}→#{cannon}{((hull & 12) != (ship.EquipmentFlags & 12) ? "、加裝甲" : "")}{(sailUp ? "、追加帆" : "")}、精簡續航 {curRange:F0}→{o.Range:F0} 天{(warCfg ? "（戰艦配置）" : "")}";
                return new RefitPlan(o.Target, hull, cannon, cost, note, before, after) { Sail = sailUp ? sail : null };
            }
        }
        return null;
    }

    // ───────────────────────── Phase 4.0：戰艦配置與追加帆 ─────────────────────────

    /// <summary>戰艦配置存款門檻（Auto 預設維持 80/60 萬避免過早砍半商船貨艙；上層可透過 WarRefitGoldOverride 或 ForcedRefitIntent=War 顯式切換）。</summary>
    private long WarRefitGold => WarRefitGoldOverride ?? (Phase40Flags.NoWarRefit ? RefitMinGold : ActiveProxyFleets() > 0 ? 600000 : 800000);

    /// <summary>戰艦改造後保留週轉金（可由上層覆寫）。</summary>
    private long WarRefitKeep => WarRefitKeepOverride ?? (Phase40Flags.NoWarRefit ? RefitMinGold : ActiveProxyFleets() > 0 ? 300000 : 500000);

    /// <summary>Core RemodelSession.CycleRoom 規則：中型格 24 與大型格 30（追加艙）不可改武裝砲台（8）。</summary>
    private static bool CanBeCannonSlot(int sizeClass, int slot)
        => !((sizeClass == 1 && slot == 24) || (sizeClass == 2 && slot == 30));

    /// <summary>
    /// 商船免費／低價擴貨艙（含萬用追加艙 21/22 與多餘兵員室 7，如伍丁 3 號船 1→4 貨艙 0 金幣）：
    /// 單船貨艙最多 5 間、不拆物資倉庫（避免長航缺糧）且 Auto 模式下絕不把已改裝的戰艦（≥3 砲台／已裝甲／已戰艦改造）改回商船。
    /// 可同時加裝便宜追加帆。冪等：已滿 5 格或無法更優則不動。
    /// </summary>
    private bool PlanMerchantCargoRefit(int town, bool allowSails, bool allowDowngradeWarship = false)
    {
        try
        {
            RuleBook r = R;
            _refitKeepGold = SailRefitKeep;
            long left = SpendableRefitGold;
            var notes = new List<string>();
            foreach (byte id0 in _bs.PlayerFleet.ShipInstanceIds)
            {
                if (id0 == Uw4Constants.NO_SHIP || id0 >= W.Ships.Length) continue;
                int id = id0;
                if (_cargoRefitDay.TryGetValue(id, out long cd) && _bs.ElapsedDays - cd < 30) continue;
                Ship ship = W.Ships[id];
                byte[] cur = ship.RoomTypes;
                // Auto 模式下，已經改裝成戰艦的船（≥3 砲台、大型船已加裝甲、或已做過戰艦改造）絕不降級改回商船。
                // 方案 B / V5.8 融合開局時檢查 SizeClass == 2，避免伍丁 Day-0 3 號中型船 #25 (eq=212) 被誤判為戰艦而無法免費改 5 貨艙！
                bool fastOpen = PreferSchemeBOpening || FastOpeningV58;
                bool armorWarship = fastOpen
                    ? (r.Ships.SizeClass(ship) == 2 && (ship.EquipmentFlags & 0b1100) != 0)
                    : (ship.EquipmentFlags & 0b1100) != 0;
                bool isWarship = CountOf(cur, 8) >= 3 || armorWarship || _refitDay.ContainsKey(id);
                if (!allowDowngradeWarship && isWarship) continue;
                int curK = CountOf(cur, 10);
                bool earlyStripGuns = (PreferSchemeBOpening && !AtWarAny() && _bs.ElapsedDays < 450 && ship.CannonId <= 3)
                    || (FastOpeningV58 && !AtWarAny() && _bs.ElapsedDays < 360 && ship.CannonId <= 2);
                if (curK >= 5 && !(earlyStripGuns && CountOf(cur, 8) > 0)) continue;

                bool figure = ShipyardRules.FigureheadOf(ship) != null;
                byte[] target = (byte[])cur.Clone();
                int k = curK;
                int minMerchantSup = fastOpen ? (r.Ships.SizeClass(ship) >= 1 ? 3 : 2) : 0;

                // 若原本精簡續航低於 22 天（例如 2 物資倉小船 t25/t26），優先把空餘兵員室／萬用艙（方案 B 和平前期含低階砲台 8）改成物資倉庫（9）救回續航，再擴充貨艙（10）！
                for (int i = 0; i < target.Length; i++)
                {
                    if (figure && i == 4) continue;
                    bool convertible = target[i] is (7 or 21 or 22) || (earlyStripGuns && target[i] == 8);
                    if (!convertible) continue;
                    var tmpCheck = new Ship { ShipTypeId = ship.ShipTypeId, EquipmentFlags = ship.EquipmentFlags, SailConfig = ship.SailConfig, RoomTypes = target };
                    double curSupRange = LeanRange(CountOf(target, 9), r.Ships.RequiredCrew(tmpCheck));
                    if (curSupRange < 22.0 || CountOf(target, 9) < minMerchantSup)
                    {
                        target[i] = 9;
                    }
                    else if (k < 5)
                    {
                        target[i] = 10;
                        k++;
                    }
                    else if (earlyStripGuns && target[i] == 8)
                    {
                        target[i] = 9;
                    }
                }
                // 僅當上層明確指定 MerchantCargo 且物資倉富餘（≥4 且轉完精簡續航仍 ≥28 天）時，才額外轉 1 間以上多餘物資倉。
                if (allowDowngradeWarship)
                {
                    int supCount = CountOf(target, 9);
                    for (int i = 0; i < target.Length && k < 5 && supCount > 3; i++)
                    {
                        if (figure && i == 4) continue;
                        if (target[i] != 9) continue;
                        var testRooms = (byte[])target.Clone();
                        testRooms[i] = 10;
                        var tmp = new Ship { ShipTypeId = ship.ShipTypeId, EquipmentFlags = ship.EquipmentFlags, SailConfig = ship.SailConfig, RoomTypes = testRooms };
                        if (LeanRange(supCount - 1, r.Ships.RequiredCrew(tmp)) >= 28.0)
                        {
                            target[i] = 10;
                            k++;
                            supCount--;
                        }
                    }
                }

                if (k <= curK && target.SequenceEqual(cur)) continue;

                // 順手在同一趟造船廠改造加上便宜追加帆（省一次 2 天工期）。
                byte[] sail = ship.SailConfig;
                int hull = ship.EquipmentFlags;
                bool sailUp = false;
                if (allowSails)
                {
                    byte[] candSail = SailUpgrade(ship, out int added);
                    int candHull = HullSails(ship, hull);
                    if (added > 0 || candHull != hull)
                    {
                        var tmpSail = new Ship { ShipTypeId = ship.ShipTypeId, EquipmentFlags = (ushort)candHull, SailConfig = candSail, RoomTypes = target };
                        if (LeanRange(CountOf(target, 9), r.Ships.RequiredCrew(tmpSail)) >= 20.0)
                        {
                            long sailCost;
                            try { sailCost = RefitPrice(town, ship, new RemodelPlan(candSail, candHull, target, ship.CannonId, ship.Name)); }
                            catch { sailCost = long.MaxValue; }
                            if (sailCost <= left)
                            {
                                sail = candSail;
                                hull = candHull;
                                sailUp = true;
                            }
                        }
                    }
                }

                long cost;
                try { cost = RefitPrice(town, ship, new RemodelPlan(sail, hull, target, ship.CannonId, ship.Name)); }
                catch { continue; }
                if (cost > left) continue;
                left -= cost;
                double rateBefore = WarRate(ship, cur, ship.CannonId, ship.EquipmentFlags);
                double rateAfter = WarRate(ship, target, ship.CannonId, hull);
                _refitPlans[id] = new RefitPlan(target, hull, ship.CannonId, cost,
                    $"商船擴艙 貨艙 {curK}→{k}{(sailUp ? "＋追加帆" : "")}（約 {cost:N0} 金）", rateBefore, rateAfter)
                { Sail = sailUp ? sail : null };
                _refitQueue.Add(id);
                _cargoRefitDay[id] = _bs.ElapsedDays;
                CargoRefits++;
                notes.Add($"{_bs.Data.Texts.ShipDisplayName(W, id)} 貨艙 {curK}→{k}（{cost:N0}金）");
            }
            if (_refitQueue.Count > 0)
            {
                if (_log.Count < 20000) _log.Add($"[商船擴艙] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)}（金 {_bs.Gold:N0}）規劃：{string.Join("；", notes)}");
                return true;
            }
        }
        catch (Exception ex)
        {
            if (_log.Count < 20000) _log.Add($"[商船擴艙] 規劃例外：{ex.GetType().Name}: {ex.Message}");
        }
        return false;
    }

    /// <summary>Phase 4.0 戰艦配置是否生效（關掉＝Phase 3.9 的鎖死配置）。</summary>
    private bool WarConfig => !Phase40Flags.NoWarRefit && !Phase39Flags.P39Off;

    private long _lastSailPlanDay = -9999;

    /// <summary>
    /// 追加帆：每根有帆的桅加頂帆（bit 4，橫帆力 +3、必要水手 +2）與三角帆（bit 8，縱帆力 +4、必要水手 +1）——ShipRules.SailPower／RequiredCrew。
    /// 改造費每項 1,000（ShipyardRules.RemodelRawCost）。
    /// </summary>
    private static byte[] SailUpgrade(Ship ship, out int added)
    {
        byte[] s = (byte[])ship.SailConfig.Clone();
        added = 0;
        for (int m = 0; m < s.Length && m < 3; m++)
        {
            if ((s[m] & 1) == 0) continue;
            if ((s[m] & 4) == 0) { s[m] |= 4; added++; }
            if ((s[m] & 8) == 0) { s[m] |= 8; added++; }
        }
        return s;
    }

    /// <summary>船首帆（bit 0，中大型船、船首沒有砲／撞角時）與船尾帆（bit 1，大型船、船尾沒有砲時）：前帆力 +16、後帆力 +24。</summary>
    private int HullSails(Ship ship, int hull)
    {
        int size = R.Ships.SizeClass(ship);
        if (size >= 1 && (hull & ((1 << 0) | (1 << 6) | (1 << 8))) == 0) hull |= 1 << 0;
        if (size == 2 && (hull & ((1 << 1) | (1 << 7))) == 0) hull |= 1 << 1;
        return hull;
    }

    /// <summary>回傳目前主力艦隊所有「可安全加裝（不跌破 20 天續航）」船隻尚未加裝的便宜追加帆總數（100% 玩家可觀測）。</summary>
    public int CountMissingSails()
    {
        int missing = 0;
        RuleBook r = R;
        foreach (byte id0 in _bs.PlayerFleet.ShipInstanceIds)
        {
            if (id0 == Uw4Constants.NO_SHIP || id0 >= W.Ships.Length) continue;
            Ship ship = W.Ships[id0];
            byte[] sail = SailUpgrade(ship, out int added);
            int hull = HullSails(ship, ship.EquipmentFlags);
            int hullAdd = ((hull & 1) != (ship.EquipmentFlags & 1) ? 1 : 0) + ((hull & 2) != (ship.EquipmentFlags & 2) ? 1 : 0);
            if (added + hullAdd == 0) continue;
            var tmp = new Ship { ShipTypeId = ship.ShipTypeId, EquipmentFlags = (ushort)hull, SailConfig = sail, RoomTypes = ship.RoomTypes };
            double before = LeanRange(CountOf(ship.RoomTypes, 9), r.Ships.RequiredCrew(ship));
            double after = LeanRange(CountOf(ship.RoomTypes, 9), r.Ships.RequiredCrew(tmp));
            if (after < Math.Min(20, before) - 0.01) continue;
            missing += added + hullAdd;
        }
        return missing;
    }

    /// <summary>
    /// 只追加帆（艙室、大砲、裝甲不動）：每艘還有可追加的帆、改完精簡續航仍 ≥ Min(20 天, 改造前) 的船都排進改造佇列。
    /// 60 天內只規劃一次。
    /// </summary>
    private void PlanSailRefit(int town)
    {
        try
        {
            _lastSailPlanDay = _bs.ElapsedDays;
            _refitKeepGold = SailRefitKeep;
            long left = SpendableRefitGold;
            var notes = new List<string>();
            foreach (byte id0 in _bs.PlayerFleet.ShipInstanceIds)
            {
                if (id0 == Uw4Constants.NO_SHIP || id0 >= W.Ships.Length) continue;
                int id = id0;
                Ship ship = W.Ships[id];
                byte[] sail = SailUpgrade(ship, out int added);
                int hull = HullSails(ship, ship.EquipmentFlags);
                if (added == 0 && hull == ship.EquipmentFlags) continue;
                var tmp = new Ship { ShipTypeId = ship.ShipTypeId, EquipmentFlags = (ushort)hull, SailConfig = sail, RoomTypes = ship.RoomTypes };
                double before = LeanRange(CountOf(ship.RoomTypes, 9), R.Ships.RequiredCrew(ship));
                double after = LeanRange(CountOf(ship.RoomTypes, 9), R.Ships.RequiredCrew(tmp));
                if (after < Math.Min(20, before) - 0.01) continue;
                long cost;
                try { cost = RefitPrice(town, ship, new RemodelPlan(sail, hull, ship.RoomTypes, ship.CannonId, ship.Name)); }
                catch { continue; }
                if (cost > left) continue;
                left -= cost;
                double rate = WarRate(ship, ship.RoomTypes, ship.CannonId, ship.EquipmentFlags);
                _refitPlans[id] = new RefitPlan(ship.RoomTypes, hull, ship.CannonId, cost, $"追加帆 {added} 面{((hull & 3) != (ship.EquipmentFlags & 3) ? "＋船首／船尾帆" : "")}、精簡續航 {before:F0}→{after:F0} 天", rate, rate) { Sail = sail };
                _refitQueue.Add(id);
                notes.Add($"{_bs.Data.Texts.ShipDisplayName(W, id)}（約 {cost:N0} 金）");
            }
            if (_refitQueue.Count > 0)
            {
                SailRefits += _refitQueue.Count;
                if (_log.Count < 20000) _log.Add($"[追加帆] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)}（金 {_bs.Gold:N0}）規劃：{string.Join("；", notes)}");
            }
        }
        catch (Exception ex)
        {
            if (_log.Count < 20000) _log.Add($"[追加帆] 規劃例外：{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>規劃了追加帆的船數（報告用）。</summary>
    public int SailRefits { get; private set; }

    /// <summary>某配置下這艘船的決戰戰力（滿耐久、水手＝WarCrew）。</summary>
    private double WarRate(Ship ship, byte[] rooms, int cannon, int hull)
    {
        var tmp = new Ship { ShipTypeId = ship.ShipTypeId, EquipmentFlags = (ushort)hull, SailConfig = ship.SailConfig, RoomTypes = rooms, SpecialFlags = ship.SpecialFlags };
        int cap = R.Ships.MaxCrewCapacity(tmp);
        int dur = R.Ships.MaxDurability(tmp);
        return WarPower.Rate(dur, WarCrew(cap, CountOf(rooms, 9)), _nav.War.Shell(cannon, rooms));
    }

    /// <summary>把可輪替的艙位（含萬用追加艙 21/22）分配成 c 兵員室、g 砲台、s 物資倉庫、k 貨艙：尊重追加艙不可改砲台的 Core 規則。</summary>
    private static byte[] Assign(byte[] cur, List<int> slots, int sizeClass, int c, int g, int s, int k)
    {
        byte[] t = (byte[])cur.Clone();
        var want = new Dictionary<int, int> { [7] = c, [8] = g, [9] = s, [10] = k };
        var freeCannon = new List<int>();
        var freeNoCannon = new List<int>();
        var have = new Dictionary<int, int> { [7] = 0, [8] = 0, [9] = 0, [10] = 0 };
        foreach (int i in slots)
        {
            int ty = cur[i];
            if (ty is >= 7 and <= 10 && have[ty] < want[ty]) have[ty]++;
            else if (CanBeCannonSlot(sizeClass, i)) freeCannon.Add(i);
            else freeNoCannon.Add(i);
        }
        int ci = 0;
        for (; have[8] < want[8] && ci < freeCannon.Count; have[8]++) t[freeCannon[ci++]] = 8;
        var freeRest = new List<int>(freeNoCannon);
        for (int j = ci; j < freeCannon.Count; j++) freeRest.Add(freeCannon[j]);
        int fi = 0;
        foreach (int ty in new[] { 7, 9, 10 })
            for (; have[ty] < want[ty] && fi < freeRest.Count; have[ty]++) t[freeRest[fi++]] = (byte)ty;
        return t;
    }

    /// <summary>造船廠選單：有改造佇列就進「改造」（每次靠港一次）。</summary>
    private bool RefitMenu(PendingInput p)
    {
        if (!RefitPending || _refitMenuTried) return false;
        _refitMenuTried = true;
        return _ui.ChooseByText(p, "改造");
    }

    /// <summary>改造選船：佇列裡下一艘（可選的）；沒有了就離開。</summary>
    private bool RefitPickShip(PendingInput p, IReadOnlyList<ShipChoice> list)
    {
        while (_refitQueue.Count > 0)
        {
            int id = _refitQueue[0];
            int idx = Enumerable.Range(0, list.Count).FirstOrDefault(i => list[i].ShipId == id && list[i].Enabled, -1);
            // Phase 4.1 防呆：同一次靠港同一艘船已經進過改造畫面（被拒的改造鈕 → 取消 → 又選同一艘，4.1 v1 麗璐第 4331 天時間停止）→ 跳過。
            if (idx >= 0 && !_refitPickedOnce.Add(id))
            {
                _refitQueue.RemoveAt(0);
                continue;
            }
            if (idx < 0)
            {
                _refitQueue.RemoveAt(0);
                continue;
            }
            _refitShip = id;
            Array.Clear(_refitClicks);
            _refitHullClicks = 0;
            Array.Clear(_refitSailClicks);
            _refitBowClicks = _refitSternClicks = 0;
            _refitCannonOpened = false;
            return _ui.Do(new SelectShipSlot(idx), "選改造的船");
        }
        _refitShip = -1;
        return _ui.Do(new SelectShipSlot(-1), "改造結束");
    }

    /// <summary>改造甲板畫面：照目標配置點艙位、裝甲、大砲，最後確定。</summary>
    private bool RefitSession(RemodelSession rs)
    {
        if (_refitRejected || !_refitPlans.TryGetValue(_refitShip, out RefitPlan? plan) || rs.ShipId != _refitShip)
        {
            // duet: a refused price quote cancels this remodel instead of re-confirming forever.
            if (_refitRejected) { _refitRejected = false; _refitQueue.Clear(); if (_refitShip >= 0) _refitDay[_refitShip] = _bs.ElapsedDays; }
            if (_refitQueue.Count > 0 && _refitQueue[0] == _refitShip) _refitQueue.RemoveAt(0);
            return _ui.Do(new CancelRemodel());
        }
        if (rs.CannonSelectOpen)
        {
            if (rs.CannonChoices.Contains(plan.Cannon) && plan.Cannon != rs.CannonId) return _ui.Do(new SelectCannon(plan.Cannon), "換砲");
            return _ui.Do(new CancelCannonSelect());
        }
        // 先點「要減少的種類」的格子（騰出上限），再點其他（追加艙 21/22 → 7 → 8 → 9 → 10 最多需 4～5 下）。
        var order = Enumerable.Range(0, Math.Min(rs.Rooms.Length, plan.Rooms.Length))
            .Where(i => rs.Rooms[i] != plan.Rooms[i] && _refitClicks[i] < 6)
            .OrderByDescending(i => (rs.Rooms[i] is 21 or 22) ? 0 : CountOf(rs.Rooms, rs.Rooms[i]) - CountOf(plan.Rooms, rs.Rooms[i]))
            .ToList();
        if (order.Count > 0)
        {
            int slot = order[0];
            _refitClicks[slot]++;
            return _ui.Do(new RemodelAction(slot), "改艙室");
        }
        if (plan.Sail is byte[] ps)
        {
            for (int mi = 0; mi < 3 && mi < ps.Length && mi < rs.Sail.Length; mi++)
            {
                if (((ps[mi] ^ rs.Sail[mi]) & 4) != 0 && _refitSailClicks[mi] < 2)
                {
                    _refitSailClicks[mi]++;
                    return _ui.Do(new RemodelAction(RemodelSession.TopSailControlBase + mi), "追加頂帆");
                }
                if (((ps[mi] ^ rs.Sail[mi]) & 8) != 0 && _refitSailClicks[3 + mi] < 2)
                {
                    _refitSailClicks[3 + mi]++;
                    return _ui.Do(new RemodelAction(RemodelSession.LateenControlBase + mi), "追加三角帆");
                }
            }
        }
        // 船首帆（bit 0）、船尾帆（bit 1）：輪替鈕，最多各點 3 次（無→帆）。
        if ((plan.Hull & 1) != 0 && (rs.Hull & 1) == 0 && (rs.Hull & ((1 << 6) | (1 << 8))) == 0 && _refitBowClicks < 1)
        {
            _refitBowClicks++;
            return _ui.Do(new RemodelAction(RemodelSession.HullBowControl), "追加船首帆");
        }
        if ((plan.Hull & 2) != 0 && (rs.Hull & 2) == 0 && (rs.Hull & (1 << 7)) == 0 && _refitSternClicks < 1)
        {
            _refitSternClicks++;
            return _ui.Do(new RemodelAction(RemodelSession.HullSternControl), "追加船尾帆");
        }
        if ((plan.Hull & (1 << 2)) != 0 && (rs.Hull & (1 << 2)) == 0 && _refitHullClicks < 2)
        {
            _refitHullClicks++;
            return _ui.Do(new RemodelAction(RemodelSession.HullArmorControl), "加裝甲板");
        }
        if ((plan.Hull & (1 << 3)) != 0 && (rs.Hull & (1 << 3)) == 0 && rs.DoubleArmorClickable && _refitHullClicks < 4)
        {
            _refitHullClicks++;
            return _ui.Do(new RemodelAction(RemodelSession.HullDoubleArmorControl), "加二層裝甲");
        }
        if (plan.Cannon != rs.CannonId && rs.CannonChoices.Contains(plan.Cannon) && !_refitCannonOpened)
        {
            _refitCannonOpened = true;
            return _ui.Do(new OpenCannonSelect(), "開大砲選單");
        }
        if (_refitQueue.Count > 0 && _refitQueue[0] == _refitShip) _refitQueue.RemoveAt(0);
        bool same = rs.Rooms.SequenceEqual(W.Ships[_refitShip].RoomTypes) && rs.Hull == W.Ships[_refitShip].EquipmentFlags && rs.CannonId == W.Ships[_refitShip].CannonId
            && rs.Sail.SequenceEqual(W.Ships[_refitShip].SailConfig);
        if (same) return _ui.Do(new CancelRemodel());
        _refitDay[_refitShip] = _bs.ElapsedDays;
        Refits++;
        string miss = Enumerable.Range(0, Math.Min(rs.Rooms.Length, plan.Rooms.Length)).Count(i => rs.Rooms[i] != plan.Rooms[i]) is int m and > 0 ? $"（{m} 格點不動，維持原樣）" : "";
        string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 改造 {_bs.Data.Texts.ShipDisplayName(W, _refitShip)}：{plan.Note}{miss}；估計決戰戰力 {plan.Before:F0}→{plan.After:F0}（金 {_bs.Gold:N0}）";
        if (RefitLog.Count < 200) RefitLog.Add(line);
        if (UpgradeLog.Count < 100) UpgradeLog.Add(line);
        if (_log.Count < 20000) _log.Add("[戰艦改造] " + line);
        return _ui.Do(new ConfirmRemodel(), "確定改造");
    }

    private bool _refitRejected;

    private long SpendableRefitGold => Math.Max(0, (long)_bs.Gold - _refitKeepGold);

    private long RefitPrice(int town, Ship ship, RemodelPlan plan)
    {
        var yard = R.Shipyard;
        long cost = yard.RemodelRawCost(town, ship, plan);
        if (cost <= 0) return 0; // 免費／退款的改造不預支退款。
        cost = yard.AdjustShipPriceByMarket(town, cost);
        return cost - cost * yard.CarpenterDiscountPercent() / 100;
    }

    /// <summary>改造實價確認：若本港價格、折扣或現金變了，不用保留用的資金。</summary>
    private bool? RefitYesNo(YesNoAsk a)
    {
        if (_refitShip < 0 || a.MsgId != 1467) return null;
        if (ParseNumber(a.Text) is long cost && cost <= SpendableRefitGold) return true;
        if (_log.Count < 20000) _log.Add($"[改造預算] 拒絕報價；現金 {_bs.Gold:N0}、保留 {_refitKeepGold:N0}");
        _refitRejected = true;
        return false;
    }
}
