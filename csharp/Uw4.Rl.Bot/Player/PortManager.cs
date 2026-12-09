using System.Text.RegularExpressions;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Core.Text;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>進港後要做的事（依序）。</summary>
public enum PortTask { Palace, TradeSell, Quest, CoreGuildBuy, Invest, Shipyard, Inn, CrewAlloc, Tavern, Deck, Letter, TradeBuy, Pier }

/// <summary>主線港內步驟的種類（Phase 3 的 QuestPlayer 產生）。</summary>
public enum QuestStepKind { Enter, GuildBuy, InvestEco, InvestMil, Contract, Drink, BuyCargo, Letter, Rumor }

/// <summary>
/// 主線港內步驟：進某設施（觸發事件）、或在設施裡做事（公會買寶物、商業／軍事投資、簽約）。Amount＝投資／簽約金額。
/// Phase 3.6：BuyCargo＝交易所買進商品 ItemId 到 Amount 格（腳本分支要貨艙裝著）；Letter＝同業公會交涉文書（ItemId＝文書種類 0..5、Amount＝對象勢力）。
/// </summary>
public sealed record QuestPortStep(QuestStepKind Kind, int Facility, string Why, int? ItemId = null, int Amount = 0)
{
    /// <summary>到設施那一刻才算的金額（投資衝勢力值：前一步改了佔有率／錢）；回 0＝這步不用做了。</summary>
    public Func<int>? AmountNow { get; init; }

    public int EffectiveAmount => AmountNow?.Invoke() ?? Amount;
}

/// <summary>
/// 進港標準作業（像人類熟手）：（沒有佔有率就先去王宮／總督府簽合約）→ 賣貨 →（錢多就商業投資擴大佔有率）→ 造船廠（修船、有餘裕買船）→ 旅館（疲勞高）→ 酒館（補水手）→ 甲板（空的核心艙位補人）
/// → 決定下一段目標並買貨 → 碼頭補給、出港。
/// 設計成「畫面驅動的狀態機」：每一步只看目前等待點＋本次靠港的任務佇列決定動作，
/// 所以事件插進來（劇情把人帶進別的設施、教學事件直接開碼頭）也不會亂：不是自己任務的設施就離開。
/// </summary>
public sealed partial class PortManager : IYesNoPolicy
{
    public const int FacilityExchange = 1, FacilityShipyard = 2, FacilityPier = 3, FacilityTavern = 4, FacilityInn = 8;

    private readonly BotSession _bs;
    private readonly UiDriver _ui;
    private readonly TradePlanner _planner;
    private readonly SeaNavigator _nav;
    private readonly List<string> _log;
    private readonly Func<int, GoalDecision> _decide;

    private int _visitSerial = -1;
    private readonly Queue<PortTask> _tasks = new();
    private PortTask? _current;
    private bool _entered;
    private int _visitTown = Uw4Constants.NO_TOWN;
    private int _departFailures;

    // 本次靠港的決定
    private GoalDecision? _plan;
    private bool _wantShip;
    private bool _shipTried;
    private int _recruitRounds;
    private bool _restDone;
    private int _legsHeld;
    private int? _plannedSellTown;
    private int _deckOps;
    private int _visitsSinceDeck = 99;
    private int _lastShipCount;
    private int _lastCompanions = -1;

    // 交易視窗的進度
    private int _tradeShip;
    private bool _tradeConfirmSent;
    private long _pendingMargin;
    private readonly HashSet<(int Ship, int Slot)> _tradeSkipped = new();

    public PortManager(BotSession bs, UiDriver ui, TradePlanner planner, SeaNavigator nav, List<string> log, Func<int, GoalDecision> decide)
    {
        _bs = bs;
        _ui = ui;
        _planner = planner;
        _nav = nav;
        _log = log;
        _decide = decide;
    }

    /// <summary>Phase 3：靠港時問主線要做的港內步驟（null＝沒有主線玩家）。</summary>
    public Func<int, IReadOnlyList<QuestPortStep>>? QuestSteps { get; set; }

    /// <summary>Phase 4.4：是否處於 7/7 霸者之證集齊後的終局直奔（略過非必要投資／改造／地方艦隊／買貨）。</summary>
    public Func<bool>? EndgameRush { get; set; }

    /// <summary>每完成一個主線港內步驟回報一次（步驟, 進設施前後播過的事件數差）。</summary>
    public Action<QuestPortStep>? QuestStepDone { get; set; }

    private readonly Queue<QuestPortStep> _questQueue = new();
    private QuestPortStep? _questStep;
    private int _questFills;
    private int _questFillEvents = -1;

    public int QuestStepsRun { get; private set; }

    public int ShipsBought { get; private set; }
    public int RecruitSessions { get; private set; }
    public int InnStays { get; private set; }
    public int DeckAssignments { get; private set; }
    public int Departures { get; private set; }

    /// <summary>本次靠港選定的目標（出港時交給導航）。</summary>
    public GoalDecision? Plan => _plan;

    private World W => _bs.World;

    private RuleBook R => _bs.Queries.For(W);

    private int Town => _bs.CurrentTown;

    /// <summary>
    /// 本港某設施能不能用。Phase 3.9：城市怒氣（TownFlags 位元 2）時 Core 只開碼頭 3、王宮 6、總督府 7（ba6747a；造船廠、酒館、交易所、公會、旅館…都說 141），
    /// 怒氣港的其他設施一律當作沒開——第一版在攻破的盧安達反覆靠港想修船，旗艦耐久卡在 17%，出港就被堵在港口的敵艦打，僚艦一艘艘沉掉、最後海戰戰敗。
    /// </summary>
    private bool FacilityOpen(int town, int f) => town < W.Towns.Length && (W.Towns[town].FacilityBitmask & (1u << f)) != 0
        && (Phase39Flags.OldAngry || (W.Towns[town].TownFlags & 4) == 0 || f is FacilityPier or 6 or 7);

    // ───────────────────────── 靠港：建任務 ─────────────────────────

    private void NewVisit()
    {
        _visitSerial = _bs.ArrivalSerial;
        _visitTown = Town;
        _tasks.Clear();
        _current = null;
        _entered = false;
        _plan = null;
        _shipTried = false;
        _sellTried = false;
        _restDone = false;
        _departFailures = 0;
        _recruitPlanned = false;
        _rescueDepartTried = false;
        _leanRetryWanted = _leanRetryDone = false;
        _shipBuyMenuSeen = false;
        _autoSailFailedHere = false;
        _threatWaits = 0;
        _longInnDone = false;
        _innMulti = false;
        _visitsSinceDeck++;
        _pierBounces = 0;
        _pierLeaveTries = 0;
        _departRetryRounds = 0;
        _postAngryFilled = false;
        _questStepRetried = false;
        _palaceMenuSeen = false;
        _palaceBlockedHere = false;
        _shareMilInvest = false;
        _shareMilPicks = 0;
        _milUnlockPicks = 0;
        _coreGuildItem = -1;
        _coreGuildBought = false;
        var held = _planner.HeldCargo();
        _legsHeld = held.Count > 0 ? _legsHeld + 1 : 0;

        int town = Town;
        bool damaged = _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.85);
        _wantShip = WantShip();
        // 破產自救：錢不夠補給與買貨、又有不只一艘船 → 去造船廠賣一艘。
        _wantSell = _planner.WantSellShip();
        _soldThisVisit = false;
        // Phase 3.8 破產自救：現金 < 5,000 而且「沒貨可賣」（沒帶貨，或本港沒佔有率／沒交易所賣不掉）→ 本港有造船廠就賣一艘僚艦；
        // 帶著賣不掉的貨、本港可簽約 → 只簽 1 袋的「自救合約」把貨賣掉（杏太郎帶著 9 格貨在 0 佔有率的希拉雷奧湟困了 1,400 天）。
        bool cargoSellableHere = held.Count > 0 && _planner.Share(town) > 0 && FacilityOpen(town, FacilityExchange);
        _rescueContract = false;
        if (_bs.Gold < 5000 && !cargoSellableHere)
        {
            if (_bs.ShipCount > 1 && FacilityOpen(town, FacilityShipyard) && !_wantSell)
            {
                _wantSell = true;
                RescueActions++;
                if (_log.Count < 20000) _log.Add($"[破產自救] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)} 金 {_bs.Gold}、{(held.Count > 0 ? $"帶 {held.Count} 格貨賣不掉" : "沒有貨")} → 造船廠賣一艘僚艦");
            }
            if (held.Count > 0 && _planner.Contractable(town) && FacilityOpen(town, FacilityExchange) && _bs.Gold >= _planner.ContractFee(town) + 3000)
            {
                _rescueContract = true;
                RescueActions++;
                if (_log.Count < 20000) _log.Add($"[破產自救] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)} 金 {_bs.Gold}、帶 {held.Count} 格貨 → 簽 1 袋自救合約（{_planner.ContractFee(town)} 金）好把貨賣掉");
            }
        }
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int required = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        bool needCrew = _bs.PlayerShips.Any(s => s.SailorCount == 0) || sailors < required;

        // 佔有率 0 的港交易所不開交易視窗（905）：先簽合約；簽得成之後同一趟就能賣貨、買貨。
        // Phase 3.9 城市怒氣（被玩家攻擊過）：Core ba6747a 起碼頭照常可補給、出港，王宮軍事投資在 0%／他方 100% 獨佔下也能付費解怒；
        // 只有造船廠、酒館、交易所、公會、旅館…不開。所以只在「解怒有用」時才做軍事投資：我方在這港有佔有率（投資同時加佔有率、解怒後交易所能用），
        // 或主線正要在這港做事（AllowAngryDock）。不再為了出港硬投（Phase 3.8 的舊軟鎖已由 Core 修掉）。
        _angryInvest = (W.Towns[town].TownFlags & 4) != 0 && (FacilityOpen(town, 6) || FacilityOpen(town, 7))
            && (_planner.Share(town) > 0 || _nav.AllowAngryDock?.Invoke(town) == true) && AboveReserve >= R.Palace.MilitaryStep(town) * 5L;
        if (_angryInvest)
        {
            _angryTries = 0;
            if (_log.Count < 20000) _log.Add($"[城市怒氣] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)} 怒氣中（造船廠、交易所…不開；碼頭照常）：到王宮／總督府軍事投資解怒（我方佔有率 {_planner.Share(town)}%、金 {_bs.Gold:N0}）");
            _tasks.Enqueue(PortTask.Palace);
        }
        bool rush = EndgameRush?.Invoke() == true;
        if (!_angryInvest && (!rush || _rescueContract) && _planner.Contractable(town) && (WantContract(town) || _rescueContract)) _tasks.Enqueue(PortTask.Palace);
        // R2 升級（三層防呆）：
        // ① 首選伍丁自有獨佔船廠 #54 杭州（26 萬即啟動，18.8 萬直衝 7,000 解鎖連射砲＋160 東亞勢力）；
        // ② 次選任一自有 100% 獨佔造船廠（mil≥3500、40 萬起動）；
        // ③ 保底（杜絕 v6 s=2 坐擁 2,477 萬金卻 rapid=0 悲劇！）：若存款 ≥ 80 萬且全圖仍無 7,000 軍港，放寬至任一非敵獨佔 mil≥4500 造船廠！
        // 全程嚴守納哥普爾滅前絕不對亞丁 #39／索哥德拉 #76 做軍事投資。
        int ownShare = _planner.Share(town);
        bool isOwnMonopoly = ownShare >= 100;
        bool nagapurAlive = W.ProtagonistId == 5 && W.Forces.Length > 14 && W.Forces[14].CapitalTownId != Uw4Constants.NO_TOWN;
        bool blockAdenMil = nagapurAlive && (town == 39 || town == 76);
        bool isHangzhouRapid = W.ProtagonistId == 5 && town == 54 && isOwnMonopoly;
        bool notEnemyMonopoly = W.Towns[town].ForceShares[0].ForceId == W.PlayerForceId || W.Towns[town].ForceShares[0].SharePercent < 100;
        long neededMilPool = NeededMilPoolFor7000(town);
        bool milEligible = isHangzhouRapid
            ? _bs.Gold >= 260000 && W.Towns[town].MilitaryDev >= 3500
            : isOwnMonopoly
                ? _bs.Gold >= 400000 && W.Towns[town].MilitaryDev >= 3500
                : (_bs.Gold >= 800000 && notEnemyMonopoly && W.Towns[town].MilitaryDev >= 4500);
        _milUnlockInvest = !rush && !Phase41Flags.NoRapidKite && !_angryInvest && !blockAdenMil && milEligible
            && (W.Towns[town].TownFlags & 4) == 0 && (FacilityOpen(town, 6) || FacilityOpen(town, 7)) && FacilityOpen(town, FacilityShipyard)
            && W.Towns[town].MilitaryDev < 7000 && neededMilPool > 0
            && !_planner.KnownTowns().Any(t => _planner.HasShipyard(t) && W.Towns[t].MilitaryDev >= 7000)
            && AboveReserve >= R.Palace.MilitaryStep(town) * 10L;
        if (_milUnlockInvest && !_tasks.Contains(PortTask.Palace)) _tasks.Enqueue(PortTask.Palace);
        if (held.Count > 0) _tasks.Enqueue(PortTask.TradeSell);
        _questQueue.Clear();
        _questStep = null;
        _questFills = 0;
        _questFillEvents = -1;
        if (FillQuest()) for (int i = 0; i < _questQueue.Count; i++) _tasks.Enqueue(PortTask.Quest);
        if (!rush && _bs.ShipCount >= 5)
        {
            _coreGuildItem = NextCoreGuildItem(town);
            if (_coreGuildItem >= 0) _tasks.Enqueue(PortTask.CoreGuildBuy);
        }
        if (!rush && WantInvest(town)) _tasks.Enqueue(PortTask.Invest);
        if (!rush)
        {
            PlanFleetUpgrade(town);
            // Phase 3.9 戰艦改造（含換砲）：有規劃就不另做 Phase 3.6 的單純換砲。
            PlanWarRefit(town);
            if (RefitPending) _upgRemodelShip = -1;
            // Phase 4.0 地方艦隊：主艦隊本身沒有汰換／賣船／補船時才規劃（艦隊要滿 5 艘，新船才會停進本城船塢）。
            if (!UpgradePending && !_wantSell && !_wantShip) PlanProxy(town);
            else _proxyBuyLeft = 0;
        }
        else
        {
            _wantShip = false;
            _upgBuy = false;
            _upgSellShipId = -1;
            _upgRemodelShip = -1;
            _refitQueue.Clear();
            _refitPlans.Clear();
            _refitShip = -1;
            _proxyBuyLeft = 0;
            _proxyForm = false;
        }
        PlanRecall(town);
        if (damaged || _wantShip || _wantSell || UpgradePending || RefitPending || ProxyBusy) _tasks.Enqueue(PortTask.Shipyard);
        if (_bs.PlayerFleet.Fatigue >= 40) _tasks.Enqueue(PortTask.Inn);
        // 有船水手低於必要人數、但全隊總數夠：先在城裡重新分配（不花錢、不需要酒館）。
        // 水手遠多於必要（＞1.5 倍）也重新分配：多的人解雇，水糧可撐的天數才夠遠航（Core：可航行天數＝Min(水,糧)×10÷水手）。
        // Phase 3.7：以「必要人數×1.15」算的滿補給續航不到 40 天 → 精簡水手（只帶必要人數的 1.04 倍）。
        // 主線要宣戰卻只差戰力、資金 ≥ 30 萬：改成滿編水手（戰力＝耐久＋2×水手）。
        // 實測（拉斐爾 4 個種子）滿編後宣戰變多、海戰頻繁、跑商與主線反而變差（證 0 vs 2、必經合計 43 vs 66），預設關閉；UW4BOT_FULLCREW=1 才開。
        bool full = WantPower?.Invoke() == true && _bs.Gold >= 300000 && Environment.GetEnvironmentVariable("UW4BOT_FULLCREW") == "1";
        // 交戰中或一年內被強敵逼退過不精簡（旗艦水手太少會被接舷全滅：華梅第 378 天旗艦只剩 17 人）。
        // Phase 3.8 戰鬥水手：準備主動海戰時水手帶到「滿補給仍可航行 30 天」的上限（必要人數的 1.15～1.6 倍）——戰力＝耐久＋2×水手，接舷也看水手。
        double combatFactor = 0;
        // Phase 3.9 決戰形態：已在主攻海域準備開戰（QuestPlayer.WarForm）→ 水手募到「滿補給仍可航行 WarFormDays 天」的上限（不超過容量）；
        // 離開主攻海域後下一次靠港就回到精簡／一般編制（多的人在分配水手時解雇）。
        double normalRange = R.Pier.SupplyCapacity() / 2.0 * 10 / Math.Max(1, required * 1.15);
        // Phase 4.1f/h：重武裝 4 砲台主力艦隊（必要水手大、1.15x 水手續航 ＜ 24 天）在非決戰形態（跨洋趕路）時必須維持精簡水手 1.04x（續航 25 天）——
        // 原本 !AtWarAny() 與 CampaignPrep 的 combatFactor=1.15 會讓精簡失效，續航從 25 天掉到 22 天，並在每次出港觸發「長航段先裁水手」435 次、卡死大西洋。
        bool heavyOceanTransit = !Phase41Flags.NoRapidKite && normalRange < 24 && (_nav.War.RapidGunShips() >= 3 || required >= 500);
        // Phase 4.2c：已成形 ≥3 艘 3 砲台連射砲 #5 主力艦隊時，海戰靠射程 98 風箏點殺而非白刃接舷；
        // 決戰形態不再把水手暴募到只剩 17 天續航（避免伍丁種子 4 帶 704 水手 5/7 餓死、麗璐種子 2 盧安達→開普敦 17.6 天連折返 10 次）。
        bool rapidFleet = !Phase42Flags.NoRapid42 && _nav.War.RapidGunShips() >= 3;
        bool warForm = !full && !rapidFleet && required > 0 && WarForm?.Invoke() == true;
        if (warForm)
        {
            int capAll = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
            double sustain = R.Pier.SupplyCapacity() / 2.0 * 10 / WarFormDays;
            combatFactor = Math.Max(1.15, Math.Min(capAll, sustain) / required);
            WarFormVisits++;
            if (_log.Count < 20000) _log.Add($"[決戰形態] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)}：水手 {sailors} → 目標 {(int)(required * combatFactor)}（必要 {required}、容量 {capAll}、水糧 {R.Pier.SupplyCapacity()} 撐 {WarFormDays} 天），目前戰力 {_nav.MyPower():F0}");
        }
        else if (!full && !rapidFleet && !heavyOceanTransit && CampaignPrep?.Invoke() == true && required > 0)
            combatFactor = Math.Clamp(R.Pier.SupplyCapacity() / 2.0 * 10 / 30 / required, 1.15, 1.6);
        bool lean = !full && combatFactor <= 0 && Environment.GetEnvironmentVariable("UW4BOT_NOLEAN") != "1"
                    && (rapidFleet || heavyOceanTransit || (!AtWarAny() && Endangered?.Invoke() != true && normalRange < 40));
        _ui.LeanCrew = lean;
        _ui.FullCrew = full;
        _ui.CombatCrewFactor = combatFactor;
        if (combatFactor > 0 && sailors < required * combatFactor * 0.92) needCrew = true;
        if (full && sailors < _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s)) * 0.9) needCrew = true;
        bool overCrewed = lean ? sailors > required * 1.08 + 3 : combatFactor > 0 ? sailors > required * combatFactor * 1.1 + 5 : sailors > required * 1.35 + 5;
        if ((_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) && sailors >= _bs.ShipCount) || overCrewed) _tasks.Enqueue(PortTask.CrewAlloc);
        // 每 8 次靠港進一次酒館喝一杯（打聽傳聞、讓酒館相關劇情有機會觸發），錢夠才喝。
        _visitCount++;
        _drinkWanted = !rush && _visitCount % 8 == 0 && _bs.Gold >= 5000;
        if (needCrew || _wantShip || _drinkWanted) _tasks.Enqueue(PortTask.Tavern);
        _truceTarget = TruceTarget();
        // Phase 3.6：先用 Core 的文書選單／對象清單預檢（SchemeRules.LetterMenu／LetterTargets）——對象不在本海域清單裡就不進公會。
        // Phase 3.5 的「停戰」只看有沒有交戰勢力，進了公會選單才發現對象不在名單上，在 SelectForceView 與文書選單間無窮打轉（赫德拉姆、杏太郎時間停止）。
        if (_truceTarget >= 0 && FacilityOpen(town, 5) && LetterPossible(town, 3, _truceTarget)) _tasks.Enqueue(PortTask.Letter);
        else _truceTarget = -1;
        int companions = CompanionCount();
        if (_visitsSinceDeck >= 6 || _bs.ShipCount != _lastShipCount || companions != _lastCompanions || EquipWanted() || DeckUpgradeWanted()) _tasks.Enqueue(PortTask.Deck);
        _lastCompanions = companions;
        if (!rush || _bs.Gold < 80000) _tasks.Enqueue(PortTask.TradeBuy);
        _tasks.Enqueue(PortTask.Pier);
        _lastShipCount = _bs.ShipCount;
        if (Environment.GetEnvironmentVariable("UW4BOT_TRACE_TOWN") is string tt && tt == _bs.TownName(town))
            foreach (string t in _bs.Trace.Skip(Math.Max(0, _bs.Trace.Count - 40))) _log.Add("[軌跡] " + t);
        if (_log.Count < 20000) _log.Add($"[港] 第 {_bs.Steps} 步 第 {_bs.ElapsedDays} 天 靠 {_bs.TownName(town)}：金 {_bs.Gold}、船 {_bs.ShipCount}、水手 {sailors}/{required}、疲勞 {_bs.PlayerFleet.Fatigue}、帶貨 {held.Count}；任務 {string.Join("→", _tasks)}");
    }

    /// <summary>向主線玩家要港內步驟（同一次靠港最多問 6 輪；只有劇情前進過才再問；force＝怒氣剛解除時強制重問一次）。回傳是否拿到新步驟。</summary>
    private bool FillQuest(bool force = false)
    {
        if (QuestSteps == null || (!force && _questFills >= 6)) return false;
        int played = _bs.PlayedEventCount;
        if (!force && _questFills > 0 && played == _questFillEvents) return false;
        _questFills++;
        _questFillEvents = played;
        IReadOnlyList<QuestPortStep> steps;
        try { steps = QuestSteps(Town); }
        catch (Exception ex)
        {
            if (_log.Count < 20000) _log.Add($"[主線] 問港內步驟例外：{ex.GetType().Name}: {ex.Message}");
            return false;
        }
        foreach (QuestPortStep st in steps) _questQueue.Enqueue(st);
        return steps.Count > 0;
    }

    /// <summary>買船條件：艦隊未滿 5 艘、錢夠買一艘並留下募兵與跑商週轉金。實際買哪艘在選船視窗看價格決定。</summary>
    private bool WantShip() => _planner.WantShip();

    /// <summary>簽合約：錢夠至少 3 袋並留下週轉金。</summary>
    private bool WantContract(int town) => _planner.WantContract(town);

    /// <summary>本港目前透過商業投資實際買得到的佔有率點數：空額＋交戰中敵對勢力超出本據地保底的份額（照 Core TownShareRules）。</summary>
    internal int ObtainableSharePoints(int town)
    {
        if (town >= W.Towns.Length) return 0;
        int myShare = _planner.Share(town);
        if (myShare >= 100) return 0;
        int free = _planner.FreeSharePoints(town);
        int warTake = 0;
        if (myShare > 0)
        {
            int me = W.PlayerForceId;
            foreach (TownForceShare fs in W.Towns[town].ForceShares)
            {
                int f = fs.ForceId;
                if (f == Uw4Constants.NO_FORCE || f == me || fs.SharePercent == 0 || f >= W.Forces.Length) continue;
                int lo = Math.Min(me, f), hi = Math.Max(me, f);
                if (hi >= W.Forces[lo].DiplomaticStates.Length || W.Forces[lo].DiplomaticStates[hi] != 2) continue;
                int floor = W.Forces[f].CapitalTownId == town ? ActiveForceFleets(f) : 0;
                warTake += Math.Max(0, fs.SharePercent - floor);
            }
        }
        return Math.Min(100 - myShare, free + warTake);
    }

    private int ActiveForceFleets(int force)
    {
        int n = 0;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet fl = W.Fleets[i];
            if ((fl.NavigationFlags & 1) != 0) continue;
            if (_nav.War.FleetForceOf(fl) == force && fl.ShipInstanceIds.Any(id => id != Uw4Constants.NO_SHIP)) n++;
        }
        return n;
    }

    /// <summary>上層顯式要求「單趟買滿 100%（含交戰敵方份額）」的目標港；null 時被動跑商維持保守節制，不抽乾早中期資金。</summary>
    public int? FullInvestTownId { get; set; }

    /// <summary>上層顯式全域開啟單趟買滿 100% 模式（預設 false，僅由宏動作／老師在需要時打開）。</summary>
    public bool AggressiveFullInvest { get; set; }

    private bool HasAtWarEnemyBuyout(int town)
    {
        if (town < 0 || town >= Uw4Constants.TOWN_COUNT || town >= W.Towns.Length) return false;
        // 僅在成型連射砲主力艦隊（≥3 艘）且現金寬裕（≥60 萬）時自動買斷交戰敵港，絕不在前期抽乾買船／組地方艦隊本錢！
        if (_bs.Gold < 600000 || _nav.War.RapidGunShips() < 3 || _planner.Share(town) <= 0 || ObtainableSharePoints(town) <= 0) return false;
        int me = W.PlayerForceId;
        foreach (TownForceShare fs in W.Towns[town].ForceShares)
        {
            if (fs.ForceId != Uw4Constants.NO_FORCE && fs.ForceId != me && fs.SharePercent > 0
                && fs.ForceId < W.Forces.Length && SchemeRules.State(W, me, fs.ForceId) == 2)
                return true;
        }
        return false;
    }

    private bool IsFullInvestTown(int town) => AggressiveFullInvest || FullInvestTownId == town || HasAtWarEnemyBuyout(town) || IsHangzhouMonopolyTarget(town);

    /// <summary>伍丁東亞自有獨佔船廠（#54 杭州 mil=3,800、95% 空額）：在尚未解鎖 7,000 軍港且存款 ≥ 26 萬時一次買斷 100% 獨佔，
    /// 接著以半價（step=10，僅 18.8 萬）直衝武裝 7,000 提早 2,000 天解鎖連射砲 #5 並補 +160 東亞勢力！不抽乾印度洋／東南亞資金。</summary>
    private bool IsHangzhouMonopolyTarget(int town)
        => W.ProtagonistId == 5 && town == 54 && !Phase41Flags.NoRapidKite && _bs.Gold >= 260000
            && _planner.Share(54) > 0 && _planner.Share(54) < 100 && _planner.FreeSharePoints(54) > 0
            && W.Towns[54].MilitaryDev < 7000
            && !_planner.KnownTowns().Any(t => _planner.HasShipyard(t) && W.Towns[t].MilitaryDev >= 7000);

    /// <summary>R2 開局方案 B 開關（由上層策略或 UW4BOT_SCHEME_B=1 啟用）：前期買 2 艘 #25 快速滿 5 船滾雪球，24 萬後零冷卻無縫升級大船。</summary>
    public bool PreferSchemeBOpening { get; set; } = Environment.GetEnvironmentVariable("UW4BOT_SCHEME_B") == "1";

    // 核心貿易樞紐港維持商業投資（拉高商業發展度以擴充特產配額與解鎖麝香／蜂蜜等高價品）。
    private static readonly HashSet<int> CommercialTradeHubs = new() { 38, 40, 41, 43, 44 };

    // R2 零繞路公會必買寶物（僅在已靠該港且存款充裕時順手買，買完由 PortManager.Deck 同港立刻裝備！）。
    private static readonly (int ItemId, long MinGold)[] CoreSpeedItems =
    [
        (94, 120000),  // 精製火藥的秘傳書（砲術 +47，杭州公會）
        (112, 100000), // 紀伊國屋的算盤（會計 +39，大阪公會，解鎖雙倍超買）
        (89, 90000),   // 戰鼓（劍術 +15，大阪公會）
        (92, 100000),  // 亞歷山大遠征記（劍術 +32，亞力山卓公會）
        (124, 60000),  // 羅盤（測量 +24，塞爾維亞公會）
        (81, 150000),  // 黃金圓規（測量 +57，漢堡公會）
    ];

    private int NextCoreGuildItem(int town)
    {
        if (!FacilityOpen(town, 5) || (W.Towns[town].TownFlags & 4) != 0) return -1;
        foreach (var (id, minGold) in CoreSpeedItems)
        {
            if (id >= W.Items.Length || _coreGuildTried.Contains(id)) continue;
            Item it = W.Items[id];
            if (it.HomeTownId == town && (it.Flags & 8) != 0 && (it.Flags & 4) == 0 && _bs.Gold >= minGold)
                return id;
        }
        return -1;
    }

    /// <summary>依 Core TownEconomyRules.ConvertPool 精算本港武裝度推到 7,000 還需多少軍事投資池（獨佔 step=10，非獨佔 step=20）。</summary>
    private long NeededMilPoolFor7000(int town)
    {
        if (town < 0 || town >= W.Towns.Length) return 0;
        Town t = W.Towns[town];
        if (t.MilitaryDev >= 7000) return 0;
        int step = _planner.Share(town) >= 100 ? 10 : 20;
        long total = 0;
        int v = t.MilitaryDev;
        while (v < 7000)
        {
            int band = v / 1000 + 1;
            int next = Math.Min(7000, band * 1000);
            total += (long)(next - v) * band * step;
            v = next;
        }
        return Math.Max(0, total - t.MilitaryInvestAccum);
    }

    /// <summary>
    /// R2 省錢投資規則（Core InvestmentRules vs PalaceRules）：商投與軍投給的佔有率與勢力值完全相同，
    /// 除貿易樞紐港與「納哥普爾尚未滅亡前的亞丁 #39／索哥德拉 #76」外，只要軍投單價較便宜就改走王宮／總督府軍事投資（省 12%～33%）。
    /// 亞丁／索哥德拉在納哥普爾滅亡搶回後，自然切為軍投省 ~25%+！
    /// </summary>
    internal bool PreferMilitaryShareInvest(int town)
    {
        if (town < 0 || town >= Uw4Constants.TOWN_COUNT || town >= W.Towns.Length) return false;
        if (_palaceBlockedHere || !(FacilityOpen(town, 6) || FacilityOpen(town, 7))) return false;
        if (W.ProtagonistId == 5 && (town == 39 || town == 76) && W.Forces.Length > 14 && W.Forces[14].CapitalTownId != Uw4Constants.NO_TOWN)
            return false;
        if (CommercialTradeHubs.Contains(town)) return false;
        return R.Palace.MilitaryStep(town) < _planner.InvestStep(town);
    }

    /// <summary>商業投資：顯式全買模式可達 100%（含交戰敵方份額）；被動模式維持 < 80% 僅買空額、不抽乾現金也不亂惹地方勢力。</summary>
    private bool WantInvest(int town)
    {
        int share = _planner.Share(town);
        if (share <= 0 || _bs.Gold < InvestFloor + 20000) return false;
        if (IsFullInvestTown(town)) return share < 100 && ObtainableSharePoints(town) > 0;
        return share < 80 && _planner.FreeSharePoints(town) > 0;
    }

    /// <summary>
    /// Phase 3.8 經濟硬護欄：任何主線／一般投資、簽約、買船、換砲之後至少要留下的安全週轉金
    /// ＝ Max(15,000, 募滿全艦隊必要水手的費用 ＋ 滿載補給費 × 3)。募兵每人約 48 金（酒館每輪 cost 金募 cost/48 人）；
    /// 補給以本港（在海上時用 2＋2 金）水糧單價 × 物資容量估。Phase 3.7 麗璐、杏太郎都是大額投資後困在逆風區、靠水手與補給慢慢燒光到 0 金。
    /// </summary>
    public long SafetyReserve
    {
        get
        {
            // 對照實驗：UW4BOT_NORESERVE=1 關閉 Phase 3.8 經濟硬護欄（安全週轉金固定 0）。
            if (NoReserve) return 0;
            try
            {
                int required = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
                int cap = R.Pier.SupplyCapacity();
                int t = Town;
                int unit = t < Uw4Constants.TOWN_COUNT ? (R.Pier.WaterPrice(t) + R.Pier.FoodPrice(t) + 1) / 2 : 2;
                return Math.Max(15000L, required * 48L + (long)cap * Math.Max(1, unit) * 3);
            }
            catch
            {
                return 15000L + 6000L * _bs.ShipCount;
            }
        }
    }

    private static readonly bool NoReserve = Environment.GetEnvironmentVariable("UW4BOT_NORESERVE") == "1";

    /// <summary>扣掉安全週轉金後還能花的錢。</summary>
    public long AboveReserve => Math.Max(0, (long)_bs.Gold - SafetyReserve);

    /// <summary>被經濟護欄擋下或縮減的投資／簽約／買船／換砲次數（報告用）。</summary>
    public int ReserveClamps { get; private set; }

    /// <summary>破產自救次數（賣船、低價貨短程跑商、為了賣貨簽最小合約）。</summary>
    public int RescueActions { get; private set; }

    /// <summary>投資只動用「高於這條線」的錢：艦隊未滿 5 艘時先存買船錢（多一艘船＝多 2～5 格貨艙，回本比投資快）。</summary>
    private long InvestFloor => _bs.ShipCount < 5 ? 45000 + 20000L * _bs.ShipCount : 60000;

    /// <summary>下一個要做的任務（跳過本港沒開的設施、沒有佔有率時的交易）。</summary>
    private PortTask? NextTask()
    {
        while (_tasks.Count > 0)
        {
            PortTask t = _tasks.Dequeue();
            // Phase 3.9/4.2b：怒氣港碼頭照常可出港（Core ba6747a），只在「解怒有用」（_angryInvest）且王宮／總督府沒被事件擋回時再多投幾次（最多 6 次）。
            if (t == PortTask.Pier && _angryInvest && !_palaceBlockedHere && (W.Towns[Town].TownFlags & 4) != 0 && (FacilityOpen(Town, 6) || FacilityOpen(Town, 7)) && _angryTries < 10
                && AboveReserve >= R.Palace.MilitaryStep(Town) * 5L)
            {
                _angryInvest = true;
                _tasks.Clear();
                _tasks.Enqueue(PortTask.Palace);
                _tasks.Enqueue(PortTask.Pier);
                return PortTask.Palace;
            }
            if (t is PortTask.TradeBuy or PortTask.Pier && _questQueue.Count == 0 && FillQuest())
            {
                // 主線步驟做完後劇情前進了（例：同一港酒館→城門→酒館的連鎖事件）：再問一次，插在買貨／出港之前。
                var rest = _tasks.ToList();
                _tasks.Clear();
                for (int i = 0; i < _questQueue.Count; i++) _tasks.Enqueue(PortTask.Quest);
                _tasks.Enqueue(t);
                foreach (PortTask r in rest) _tasks.Enqueue(r);
                continue;
            }
            if (t == PortTask.Quest)
            {
                bool ok = false;
                while (_questQueue.Count > 0)
                {
                    QuestPortStep step = _questQueue.Peek();
                    if (step.AmountNow != null && step.EffectiveAmount <= 0)
                    {
                        _questQueue.Dequeue();
                        if (_log.Count < 20000) _log.Add($"[主線] {_bs.TownName(Town)} {step.Kind} 金額 0（空額用完或預算不足，金 {_bs.Gold}；{Uw4.Bot.Quest.InfluencePlanner.LastNote}），略過");
                        continue;
                    }
                    if (!FacilityOpen(Town, step.Facility))
                    {
                        _questQueue.Dequeue();
                        if (_log.Count < 20000) _log.Add($"[主線] {_bs.TownName(Town)} 的 {Uw4.Core.Flow.GameSession.FacilityName(step.Facility)} 沒開，略過：{step.Why}");
                        continue;
                    }
                    ok = true;
                    break;
                }
                if (!ok) continue;
                return t;
            }
            int f = FacilityOf(t);
            if (t == PortTask.Palace) f = FacilityOpen(Town, 6) ? 6 : 7;
            if (f >= 0 && !FacilityOpen(Town, f)) continue;
            if (t is PortTask.TradeSell or PortTask.TradeBuy or PortTask.Invest && _planner.Share(Town) <= 0) continue;
            return t;
        }
        return null;
    }

    private int FacilityOf(PortTask t) => t switch
    {
        PortTask.Letter or PortTask.CoreGuildBuy => 5,
        PortTask.Palace => FacilityOpen(Town, 6) ? 6 : 7,
        PortTask.TradeSell or PortTask.TradeBuy or PortTask.Invest => FacilityExchange,
        PortTask.Shipyard => FacilityShipyard,
        PortTask.Inn => FacilityInn,
        PortTask.Tavern => FacilityTavern,
        PortTask.Pier => FacilityPier,
        PortTask.Quest => _questStep?.Facility ?? (_questQueue.Count > 0 ? _questQueue.Peek().Facility : -1),
        _ => -1, // 甲板、分配水手是城鎮底部 HUD 鈕，不是設施
    };

    /// <summary>決定下一段目標（只決定一次；交易所買貨與碼頭出港都用它）。</summary>
    private GoalDecision EnsurePlan()
    {
        if (_plan != null) return _plan;
        _plan = _decide(Town);
        if (_log.Count < 20000) _log.Add($"[規劃] {_bs.TownName(Town)}：{_plan.Kind} {_plan.Reason}");
        return _plan;
    }

    // ───────────────────────── 城鎮畫面 ─────────────────────────

    public bool TownStep(PendingInput p)
    {
        if (_bs.ArrivalSerial != _visitSerial || Town != _visitTown) NewVisit();
        if (W.CurrentFacilityId != 13)
        {
            // 城鎮畫面但「在設施裡」（事件把人留在設施狀態）：底部 HUD 不能按，只能點招牌。
            if (_log.Count < 20000) _log.Add($"[港] 城鎮畫面但 CurrentFacilityId={W.CurrentFacilityId}");
        }
        if (_current != null && _entered)
        {
            // Phase 4.2b：進王宮／總督府時被可重複事件（6.2）直接請回街道、完全沒開過 PalaceMenu（蒂雅馬加撒第 8218 天無窮進總督府時間停止）→
            // 本次靠港不再重試解怒／王宮，避免 _angryTries 永遠不遞增而死鎖。
            if (!Phase42Flags.NoEscape42 && _current == PortTask.Palace && !_palaceMenuSeen)
            {
                _palaceBlockedHere = true;
                _angryInvest = false;
                if (_log.Count < 20000) _log.Add($"[港] {_bs.TownName(Town)} 王宮／總督府進門即被事件退回街道，停止本次解怒重試");
            }
            // Phase 4.3h（通用）：主線港內動作步驟（公會買寶物／買主線商品／投資／簽約／發送文書／酒館喝一杯）進設施時若觸發進門事件
            // 直接退回街道（完全沒開到設施選單，_menuPicks == 0），原地補進設施 1 次完成真正動作，避免誤判沒買成而套 30 天冷卻。
            if (!Phase43Flags.NoCommit43 && _current == PortTask.Quest && _questStep != null
                && _questStep.Kind != QuestStepKind.Enter && _menuPicks == 0 && !_questStepRetried
                && FacilityOpen(Town, _questStep.Facility))
            {
                _questStepRetried = true;
                if (_questStep.Kind == QuestStepKind.BuyCargo) ResetTradeSession();
                _guildBought = false;
                if (_log.Count < 20000) _log.Add($"[主線] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 進 {Uw4.Core.Flow.GameSession.FacilityName(_questStep.Facility)} 被進門事件退回，補進一次完成 {_questStep.Kind}");
                return _ui.Do(new EnterFacility(_questStep.Facility), "補進主線設施");
            }
            _current = null;
            _entered = false;
            // Phase 4.3h（通用）：在怒氣港經王宮／總督府軍事投資解除怒氣後，原本被怒氣關閉的設施（城門／酒館／公會等）剛重開，
            // 立刻強制重問一次主線港內步驟並插隊到出港之前，避免被碼頭劇情事件擋出港而在城裡空轉（伍丁杭州 E222）。
            if (!Phase43Flags.NoCommit43 && _angryTries > 0 && !_postAngryFilled && Town < W.Towns.Length && (W.Towns[Town].TownFlags & 4) == 0)
            {
                _postAngryFilled = true;
                if (FillQuest(force: true))
                {
                    var rest = _tasks.ToList();
                    _tasks.Clear();
                    for (int i = 0; i < _questQueue.Count; i++) _tasks.Enqueue(PortTask.Quest);
                    foreach (PortTask t in rest) _tasks.Enqueue(t);
                }
                if (FullInvestTownId == Town && _planner.Share(Town) > 0 && ObtainableSharePoints(Town) > 0 && !_tasks.Contains(PortTask.Invest))
                {
                    var rest = _tasks.ToList();
                    _tasks.Clear();
                    _tasks.Enqueue(PortTask.Invest);
                    foreach (PortTask t in rest) _tasks.Enqueue(t);
                }
            }
        }
        if (_current == null)
        {
            _current = NextTask();
            if (_current == null)
            {
                // 任務都做完卻還在城裡（例如出港檢查失敗、碼頭沒開）：重排一輪，碼頭沒開就只能靠酒館／旅館讓時間走（極少見）。
                if (!FacilityOpen(Town, FacilityPier))
                {
                    _bs.Session.DismissAllDialogs();
                    if (_log.Count < 20000) _log.Add($"[港] {_bs.TownName(Town)} 沒有開碼頭，無法出港");
                }
                _pierBounces++;
                // Phase 4.2 怒氣港碼頭阻擋脫困（解決 NOWARCAP 麻六甲第 8333 天 E166 擋出港＋酒館因怒氣關閉的 CrewAlloc 時間停止）：
                // 若碼頭被可重複事件踢回城鎮且城仍在怒氣中、且王宮沒被事件退回，繼續解怒（最多 12 次，不重設 _angryTries）；若有新主線步驟先做；卡多次則進旅館過日。
                if (!Phase42Flags.NoEscape42 && _pierBounces >= 2)
                {
                    long milStep = Math.Max(1, R.Palace.MilitaryStep(Town));
                    // Phase 4.2e：怒氣港碼頭被劇情事件擋住出不了港（伍丁種子 5 第 7158 天杭州只剩 39,695 金 < 護欄+5袋）→
                    // 豁免經濟護欄，只要現金還買得起 1 袋軍事投資就進王宮／總督府解怒脫困，絕不卡在碼頭時間停止。
                    if (!_palaceBlockedHere && _angryTries < 16 && (W.Towns[Town].TownFlags & 4) != 0 && (FacilityOpen(Town, 6) || FacilityOpen(Town, 7)) && _bs.Gold >= milStep)
                    {
                        _angryInvest = true;
                        _tasks.Enqueue(PortTask.Palace);
                        _tasks.Enqueue(PortTask.Pier);
                    }
                    else if (_questQueue.Count == 0 && FillQuest())
                    {
                        for (int i = 0; i < _questQueue.Count; i++) _tasks.Enqueue(PortTask.Quest);
                        _tasks.Enqueue(PortTask.Pier);
                    }
                    else if (_pierBounces >= 4 && FacilityOpen(Town, FacilityInn) && _bs.Gold >= 50)
                    {
                        _restDone = false;
                        _innMulti = false;
                        _tasks.Enqueue(PortTask.Inn);
                        _tasks.Enqueue(PortTask.Pier);
                    }
                }
                if (_tasks.Count == 0)
                {
                    if (Phase42Flags.NoEscape42 || _bs.PlayerShips.Any(s => s.SailorCount == 0 || s.SailorCount < R.Ships.RequiredCrew(s)))
                        _tasks.Enqueue(PortTask.CrewAlloc);
                    _tasks.Enqueue(PortTask.Tavern);
                    _tasks.Enqueue(PortTask.Pier);
                }
                _current = NextTask();
                if (_current == null) return _ui.Escape();
            }
        }
        PortTask task = _current.Value;
        if (task == PortTask.CrewAlloc)
        {
            _entered = true;
            return _ui.Do(new OpenCrewAlloc(), "重新分配水手");
        }
        if (task == PortTask.Deck)
        {
            _entered = true;
            _deckOps = 0;
            _visitsSinceDeck = 0;
            BeginEquip();
            BeginDeckPlan();
            return _ui.Do(new OpenDeck(), "甲板檢查");
        }
        if (task == PortTask.Quest)
        {
            if (_questStep != null) QuestStepDone?.Invoke(_questStep);
            _questStep = _questQueue.Dequeue();
            _questStepRetried = false;
            QuestStepsRun++;
            if (_log.Count < 20000) _log.Add($"[主線] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 進 {Uw4.Core.Flow.GameSession.FacilityName(_questStep.Facility)}：{_questStep.Why}");
        }
        else if (_questStep != null)
        {
            QuestStepDone?.Invoke(_questStep);
            _questStep = null;
        }
        _entered = true;
        if (task is PortTask.TradeSell or PortTask.TradeBuy or PortTask.Invest || _questStep is { Kind: QuestStepKind.BuyCargo }) ResetTradeSession();
        _menuPicks = 0;
        _guildBought = false;
        if (task == PortTask.Palace)
        {
            _palaceMenuSeen = false;
        }
        if (task == PortTask.TradeBuy) EnsurePlan();
        return _ui.Do(new EnterFacility(FacilityOf(task)), task.ToString());
    }

    // ───────────────────────── 設施選單 ─────────────────────────

    /// <summary>港內的選單（交易所、造船廠、酒館、旅館、碼頭、出港）。不是港內選單回 false。</summary>
    public bool HandleMenu(PendingInput p)
    {
        PortTask? task = _current;
        switch (p.Screen)
        {
            case ScreenId.TradeMenu:
                if (_menuPicks == 0 && task == PortTask.Quest && _questStep is { Kind: QuestStepKind.InvestEco } ie && ie.EffectiveAmount > 0)
                {
                    _menuPicks++;
                    _amount = ie.EffectiveAmount;
                    _amountWhy = "主線商業投資";
                    if (_ui.ChooseByText(p, "商業投資")) return true;
                }
                if (_menuPicks == 0 && task == PortTask.Quest && _questStep is { Kind: QuestStepKind.BuyCargo } && !_tradeConfirmSent && !_tradeDone)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "交易")) return true;
                }
                // 每次進交易所只選一次功能：選了「交易」卻又回到主選單（例如佔有率 0 被拒、結算完）就離開，絕不在選單上打轉。
                if (_menuPicks == 0 && (task is PortTask.TradeSell or PortTask.TradeBuy) && !_tradeConfirmSent && !_tradeDone)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "交易")) return true;
                }
                if (task == PortTask.Invest)
                {
                    bool fullMode = IsFullInvestTown(Town);
                    int maxRounds = fullMode ? 5 : 1;
                    if (_menuPicks < maxRounds)
                    {
                        int obt = fullMode ? ObtainableSharePoints(Town) : _planner.FreeSharePoints(Town);
                        int step = _planner.InvestStep(Town);
                        long budget = Math.Max(0, (long)_bs.Gold - InvestFloor);
                        // 顯式全買模式：一次靠港連投最多 5 輪直達 100%（含交戰敵方份額）；被動跑商模式：最多 1 輪花 1/3 餘錢，不抽乾週轉金。
                        long investCap = fullMode ? Math.Min(budget, step * 20L) : Math.Min(budget / 3, step * 20L);
                        long spend = Math.Min(investCap, step * (long)obt);
                        if (obt > 0 && spend >= step)
                        {
                            _menuPicks++;
                            _amount = (int)(spend / step * step);
                            _amountWhy = "商業投資";
                            if (_ui.ChooseByText(p, "商業投資")) return true;
                        }
                    }
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.PalaceMenu:
                _palaceMenuSeen = true;
                if (_menuPicks == 0 && task == PortTask.Quest && _questStep is { Kind: QuestStepKind.InvestMil or QuestStepKind.Contract } qs && qs.EffectiveAmount > 0)
                {
                    _menuPicks++;
                    _amount = qs.EffectiveAmount;
                    _amountWhy = qs.Kind == QuestStepKind.Contract ? "主線合約" : "主線軍事投資";
                    if (_ui.ChooseByText(p, qs.Kind == QuestStepKind.Contract ? "合約" : "軍事投資")) return true;
                }
                if (_menuPicks < 10 && task == PortTask.Palace && _angryInvest && _angryTries < 14 && (W.Towns[Town].TownFlags & 4) != 0 && UiDriver.FindOption(p, "軍事投資") != null)
                {
                    _menuPicks++;
                    _angryTries++;
                    long step = Math.Max(1, R.Palace.MilitaryStep(Town));
                    long avail = !Phase42Flags.NoEscape42 && _pierBounces >= 2 ? _bs.Gold : AboveReserve;
                    _amount = (int)Math.Min(int.MaxValue, Math.Min(step * 20, avail / step * step));
                    _amountWhy = "解除怒氣軍事投資";
                    AngryInvests++;
                    if (_amount >= step && _ui.ChooseByText(p, "軍事投資")) return true;
                }
                if (_milUnlockPicks < 6 && task == PortTask.Palace && _milUnlockInvest && UiDriver.FindOption(p, "軍事投資") != null)
                {
                    long needPool = NeededMilPoolFor7000(Town);
                    long step = Math.Max(1, R.Palace.MilitaryStep(Town));
                    if (needPool <= 0 || AboveReserve < step)
                    {
                        _milUnlockInvest = false;
                    }
                    else
                    {
                        _menuPicks++;
                        _milUnlockPicks++;
                        long needAligned = ((needPool + step - 1) / step) * step;
                        long spend = Math.Min(Math.Min(step * 20, needAligned), AboveReserve / step * step);
                        _amount = (int)Math.Min(int.MaxValue, spend);
                        _amountWhy = "解鎖連射砲軍事投資";
                        _bs.P41.Add("mil.unlock");
                        if (_amount >= step && _ui.ChooseByText(p, "軍事投資")) return true;
                        _milUnlockInvest = false;
                    }
                }
                if ((_menuPicks == 0 || (_angryInvest && (W.Towns[Town].TownFlags & 4) == 0)) && task == PortTask.Palace && _planner.Contractable(Town)
                    && UiDriver.FindOption(p, "合約") != null)
                {
                    _menuPicks++;
                    int fee = _planner.ContractFee(Town);
                    long bags = Math.Min(Math.Clamp((_bs.Gold - 8000) / 5 / fee, 1, 20), _planner.FreeSharePoints(Town));
                    _amount = (int)(bags * fee);
                    _amountWhy = "合約";
                    if (_rescueContract)
                    {
                        _amount = fee;
                        _amountWhy = "自救合約";
                        _rescueContract = false;
                    }
                    if (_ui.ChooseByText(p, "合約")) return true;
                }
                if (task == PortTask.Palace && _shareMilInvest && _planner.Share(Town) > 0 && UiDriver.FindOption(p, "軍事投資") != null)
                {
                    bool fullMode = IsFullInvestTown(Town);
                    int maxRounds = fullMode ? 5 : 1;
                    if (_shareMilPicks < maxRounds)
                    {
                        int obt = fullMode ? ObtainableSharePoints(Town) : _planner.FreeSharePoints(Town);
                        int step = Math.Max(1, R.Palace.MilitaryStep(Town));
                        long budget = Math.Max(0, (long)_bs.Gold - InvestFloor);
                        long investCap = fullMode ? Math.Min(budget, step * 20L) : Math.Min(budget / 3, step * 20L);
                        long spend = Math.Min(investCap, step * (long)obt);
                        if (obt > 0 && spend >= step)
                        {
                            _menuPicks++;
                            _shareMilPicks++;
                            _amount = (int)(spend / step * step);
                            _amountWhy = "省錢軍事買股";
                            if (_ui.ChooseByText(p, "軍事投資")) return true;
                        }
                    }
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.ShipyardMenu:
                if (Environment.GetEnvironmentVariable("UW4BOT_DEBUG") == "1")
                    _log.Add($"[造船廠] task={task} want={_wantShip} tried={_shipTried} 金={_bs.Gold} 選項={string.Join("、", p.MenuOptions?.Select(o => o.Text) ?? [])}");
                if (task == PortTask.Shipyard && _upgSellShipId >= 0 && !_upgSellTried)
                {
                    _upgSellTried = true;
                    if (_ui.ChooseByText(p, "賣出")) return true;
                }
                if (task == PortTask.Shipyard && _wantSell && !_sellTried)
                {
                    _sellTried = true;
                    if (_ui.ChooseByText(p, "賣出")) return true;
                }
                if (task == PortTask.Shipyard && _wantShip && !_shipTried && (_upgSellShipId < 0 || _bs.ShipCount < 5))
                {
                    _shipTried = true;
                    if (_ui.ChooseByText(p, "購買")) return true;
                    if (_log.Count < 20000) _log.Add($"[買船] {_bs.TownName(Town)} 造船廠選單沒有「購買」：{string.Join("、", p.MenuOptions?.Select(o => o.Text + (o.Enabled ? "" : "✗")) ?? [])}");
                }
                if (task == PortTask.Shipyard && !_upgCaptainTried && StrongerThanFlagship() is int cap)
                {
                    _upgCaptainTried = true;
                    _upgCaptainShip = cap;
                    if (_ui.ChooseByText(p, "船塢")) return true;
                    _upgCaptainShip = -1;
                }
                if (task == PortTask.Shipyard && RefitMenu(p)) return true;
                if (task == PortTask.Shipyard && _upgRemodelShip >= 0 && !_upgRemodelTried)
                {
                    _upgRemodelTried = true;
                    if (_ui.ChooseByText(p, "改造")) return true;
                }
                if (task == PortTask.Shipyard && ProxyShipyardMenu(p)) return true;
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.ShipyardBuyMenu:
                if (!_wantShip && _proxyBuyLeft > 0 && ProxyBuyMenu(p)) return true;
                if (_wantShip && !_shipBuyMenuSeen)
                {
                    _shipBuyMenuSeen = true;
                    if (_ui.ChooseByText(p, "標準")) return true;
                }
                if (_shipBuyMenuSeen && _wantShip)
                {
                    // 選了「標準船體」卻直接回到購買選單：沒有選船視窗＝店家說了 254（艦隊與船塢都滿）或 255（本港造不出船）。
                    _planner.MarkShipyardTried(Town);
                    _wantShip = false;
                    string said = _bs.Session.DialogLog.Count > 0 ? _bs.Session.DialogLog[^1].Text : "";
                    if (_log.Count < 20000) _log.Add($"[買船] {_bs.TownName(Town)} 標準船體買不到：{said}");
                }
                _shipBuyMenuSeen = false;
                return _ui.ChooseByText(p, "取消") || _ui.LeaveMenu(p);

            case ScreenId.TavernMenu:
                if (task == PortTask.Quest && _questStep is { Kind: QuestStepKind.Rumor, ItemId: int rf } rumor)
                {
                    // 每次靠港有上限，且不對已在途的計謀重複付款。
                    int share = W.Towns[rumor.Amount].ForceShares.Where(s => s.ForceId == rf).Sum(s => s.SharePercent);
                    int queued = W.SchemeSlots.Count(s => s.Kind == 8 && s.ForceA == W.PlayerForceId && s.ForceB == rf && s.TargetTownId == rumor.Amount);
                    if (++_menuPicks <= 6 && share > queued * 4 && _bs.Gold >= SafetyReserve + 1000 && R.Schemes.FreePlayerSlot() >= 0
                        && _ui.ChooseByText(p, "確定計劃")) return true;
                    return _ui.LeaveMenu(p);
                }
                if (_menuPicks == 0 && task == PortTask.Quest && _questStep is { Kind: QuestStepKind.Drink })
                {
                    _menuPicks++;
                    Drinks++;
                    if (_ui.ChooseByText(p, "喝一杯")) return true;
                }
                if (task == PortTask.Tavern && _drinkWanted)
                {
                    _drinkWanted = false;
                    Drinks++;
                    if (_ui.ChooseByText(p, "喝一杯")) return true;
                }
                if (task == PortTask.Tavern && _recruitPlanned == false)
                {
                    _recruitPlanned = true;
                    int rounds = RecruitRoundsNeeded();
                    if (rounds > 0)
                    {
                        _recruitRounds = rounds;
                        RecruitSessions++;
                        if (_ui.ChooseByText(p, "募集水手")) return true;
                    }
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.InnMenu:
                if (task == PortTask.Inn && !_restDone)
                {
                    _restDone = true;
                    InnStays++;
                    if (_innMulti && _ui.ChooseByText(p, "連續住宿")) return true;
                    if (_ui.ChooseByText(p, "住宿一日")) return true;
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.InnDaysMenu:
                if (_innMulti)
                {
                    _innMulti = false;
                    if (_ui.ChooseByText(p, _bs.PlayerFleet.Fatigue >= 60 ? "１０日" : "３日")) return true;
                }
                return _ui.ChooseByText(p, "取消") || _ui.LeaveMenu(p);

            case ScreenId.PierMenu:
                // Phase 4.3g（常駐安全）：若非 Pier 任務（如主線進碼頭觸發事件，蒂雅 E202 帶 6.2 參數 0x83 要求留在碼頭）反覆點「離開碼頭」3 次仍被拉回碼頭，
                // 直接切換為 Pier 任務出海脫困，根治 Menu/PierMenu 時間停止（蒂雅 S2 第 7512 天）。
                if (task != PortTask.Pier && _pierLeaveTries >= 3)
                {
                    if (_questStep != null) { QuestStepDone?.Invoke(_questStep); _questStep = null; }
                    _current = task = PortTask.Pier;
                    _pierLeaveTries = 0;
                }
                if (task == PortTask.Pier)
                {
                    GoalDecision plan = EnsurePlan();
                    if (plan.Destination == null)
                    {
                        // 沒地方去：再找一次（閒逛），還是沒有就離開碼頭（下一輪會重排）。
                        _plan = _planner.Wander(Town);
                        plan = _plan;
                    }
                    // Phase 3.8：絕不 0 金、水糧不夠到最近港就硬出港——碼頭的補給檢查（進碼頭時）已經用掉手上所有的錢，
                    // 這時的可航行天數就是實際能撐的天數；不到「最近其他港 ×1.3＋1 天」就先賣一艘僚艦（本港有造船廠）再回來補給。
                    if (plan.Destination != null && _departFailures < 3 && !_rescueDepartTried && Town < Uw4Constants.TOWN_COUNT)
                    {
                        int sd = _nav.SailableDays();
                        int near = _nav.NearestKnownTown(W.TownStatics[Town].SeaEntryX, W.TownStatics[Town].SeaEntryY, Town);
                        double needNear = near >= 0 ? _planner.Days(Town, near) * 1.3 + 1 : 0;
                        if (near >= 0 && sd < needNear && _bs.Gold < 5000)
                        {
                            _rescueDepartTried = true;
                            if (_bs.ShipCount > 1 && FacilityOpen(Town, FacilityShipyard) && !_soldThisVisit)
                            {
                                RescueActions++;
                                _wantSell = true;
                                _sellTried = false;
                                _tasks.Enqueue(PortTask.Shipyard);
                                _tasks.Enqueue(PortTask.Pier);
                                if (_log.Count < 20000) _log.Add($"[破產自救] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 補給後只能航行 {sd} 天（最近的 {_bs.TownName(near)} 要 {needNear:F0} 天）、金 {_bs.Gold} → 先賣一艘僚艦再補給出港");
                                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);
                            }
                            if (_log.Count < 20000) _log.Add($"[破產自救] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 補給後只能航行 {sd} 天、金 {_bs.Gold}，本港沒有造船廠或只剩旗艦，無法變現——照計畫出港（記錄：經濟崩潰）");
                        }
                    }
                    if (plan.Destination != null && _departFailures < 3)
                    {
                        _departFailures++;
                        if (_ui.ChooseByText(p, "出港")) return true;
                    }
                    if (_departFailures >= 3)
                    {
                        // Phase 4.3g（常駐安全）：出港檢查連敗 3 次（多半某艘船缺水手，如拉斐爾 S6 亞丁僅剩 2/458 人且酒館招不到人）——
                        // 第 1 輪先分配水手＋酒館補人；第 2 輪起若本港有造船廠且 >1 艘船就賣掉多餘僚艦降需求，否則住旅館過日推進時間並刷新酒館／怒氣，絕不原日空轉。
                        _departRetryRounds++;
                        _departFailures = 0;
                        _recruitPlanned = false;
                        if (_departRetryRounds >= 2 && _bs.ShipCount > 1 && FacilityOpen(Town, FacilityShipyard))
                        {
                            RescueActions++;
                            _wantSell = true;
                            _sellTried = false;
                            _soldThisVisit = false;
                            _tasks.Enqueue(PortTask.Shipyard);
                            _tasks.Enqueue(PortTask.CrewAlloc);
                            _tasks.Enqueue(PortTask.Tavern);
                            _tasks.Enqueue(PortTask.Pier);
                        }
                        else
                        {
                            if (_departRetryRounds >= 2 && (W.Towns[Town].TownFlags & 4) != 0 && (FacilityOpen(Town, 6) || FacilityOpen(Town, 7)) && !_palaceBlockedHere && _bs.Gold >= R.Palace.MilitaryStep(Town))
                            {
                                _angryInvest = true;
                                _pierBounces = Math.Max(_pierBounces, 2);
                                _tasks.Enqueue(PortTask.Palace);
                            }
                            if (_departRetryRounds >= 2 && FacilityOpen(Town, FacilityInn))
                            {
                                _restDone = false;
                                _innMulti = true;
                                _tasks.Enqueue(PortTask.Inn);
                            }
                            _tasks.Enqueue(PortTask.CrewAlloc);
                            _tasks.Enqueue(PortTask.Tavern);
                            _tasks.Enqueue(PortTask.Pier);
                        }
                    }
                }
                else _pierLeaveTries++;
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.DepartMenu:
                // Phase 3.7/4.2：出港口外 150 像素內有強敵（交戰、海盜或敵意態勢）→ 先住旅館讓它漂開；
                // Phase 4.2 殘血堵港脫困：耐久 < 45% 時改連續住 3 日、最多等 12 次，避免如伍丁種子 4 第 2314 天殘血 10/70 硬撞 17 像素外敵艦隊。
                bool lowHull = !Phase42Flags.NoEscape42 && _nav.MinHullRatio() < 0.45;
                int maxWaits = lowHull ? 12 : 3;
                double waitRatio = lowHull ? 1.2 : 1.5;
                if (task == PortTask.Pier && _threatWaits < maxWaits && (AtWarAny() || !Phase42Flags.NoEscape42) && FacilityOpen(Town, FacilityInn)
                    && _nav.ThreatNear(W.TownStatics[Town].SeaEntryX, W.TownStatics[Town].SeaEntryY, 150, waitRatio) is string threat)
                {
                    _threatWaits++;
                    ThreatWaits++;
                    _restDone = false;
                    _innMulti = lowHull;
                    var rest = _tasks.ToList();
                    _tasks.Clear();
                    _tasks.Enqueue(PortTask.Inn);
                    _tasks.Enqueue(PortTask.Pier);
                    foreach (PortTask t in rest) _tasks.Enqueue(t);
                    if (_log.Count < 20000) _log.Add($"[避敵] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 港外有強敵（{threat}），先{(lowHull ? "殘血連續住宿 3 日" : "住宿一天")}再出港（第 {_threatWaits} 次）");
                    if (!_ui.ChooseByText(p, "取消") && !_ui.LeaveMenu(p)) return false;
                    _current = null;
                    return true;
                }
                // Phase 4.0 長航前清疲勞：這一段估計 > 12 天而疲勞 ≥ 10（或疲勞 ≥ 25）→ 先「連續住宿 3 日」（每天 −5～9、港內過日再 −2～6；只花 3 金）。
                // 3.9 只在疲勞 ≥ 40 住一晚——拉斐爾種子 1 帶著疲勞出發走盧安達→開普敦 57 天，疲勞 100 水手崩潰。
                if (task == PortTask.Pier && !_longInnDone && !Phase40Flags.NoInn && FacilityOpen(Town, FacilityInn) && _bs.Gold >= 5000
                    && _plan?.Destination is SeaDestination lp && lp.TownId is int lpt && Town < Uw4Constants.TOWN_COUNT)
                {
                    int fat = _bs.PlayerFleet.Fatigue;
                    double leg = _planner.Days(Town, _planner.HopToward(Town, lp).TownId ?? lpt);
                    if ((leg > 12 && fat >= 10) || fat >= 25)
                    {
                        _longInnDone = true;
                        _innMulti = true;
                        _restDone = false;
                        _bs.P40.Add("inn.longleg");
                        var rest3 = _tasks.ToList();
                        _tasks.Clear();
                        _tasks.Enqueue(PortTask.Inn);
                        _tasks.Enqueue(PortTask.Pier);
                        foreach (PortTask t in rest3) _tasks.Enqueue(t);
                        if (_log.Count < 20000) _log.Add($"[長航清疲勞] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)}：下一段約 {leg:F0} 天、疲勞 {fat} → 先連續住宿再出港");
                        if (!_ui.ChooseByText(p, "取消") && !_ui.LeaveMenu(p)) return false;
                        _current = null;
                        return true;
                    }
                }
                if (task == PortTask.Pier && _plan?.Destination is SeaDestination planned)
                {
                    SeaDestination d = _planner.HopToward(Town, planned);
                    if (d != planned && _log.Count < 20000) _log.Add($"[規劃] {_bs.TownName(planned.TownId ?? 0)} 超出補給範圍，先到中繼港 {_bs.TownName(d.TownId ?? 0)}");
                    d = StarveGate(d);
                    if (_leanRetryWanted && !_leanRetryDone)
                    {
                        // Phase 3.9：長航段先裁成精簡水手（分配水手視窗裡多的人解雇）再回碼頭出港。
                        _leanRetryWanted = false;
                        _leanRetryDone = true;
                        LeanRetries++;
                        _ui.LeanCrew = true;
                        _ui.CombatCrewFactor = 0;
                        _ui.FullCrew = false;
                        var rest2 = _tasks.ToList();
                        _tasks.Clear();
                        _tasks.Enqueue(PortTask.CrewAlloc);
                        _tasks.Enqueue(PortTask.Pier);
                        foreach (PortTask t in rest2) _tasks.Enqueue(t);
                        if (_log.Count < 20000) _log.Add($"[長程逆風] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)}：長航段水糧不夠 → 先裁成精簡水手（{_bs.PlayerShips.Sum(sh => (int)sh.SailorCount)} 人）再出港");
                        if (!_ui.ChooseByText(p, "取消") && !_ui.LeaveMenu(p)) return false;
                        // 已取消出港；先離開碼頭，回街道才會取出已排好的 CrewAlloc。
                        _current = null;
                        return true;
                    }
                    _nav.SetDestination(d);
                    // Phase 3.7：同一段（本港→同一目的港）60 天內已因「水糧估計不夠」折返 2 次以上：這次照走，只在真的快斷糧時才改道
                    //（估計航速在出港頭幾天偏低，30 天的航程被估成 37 天，盧安達→開普敦來回折返上百次）。
                    if (d.TownId is int cd && _nav.RecentTurnBacks(Town, cd, 60) >= 2 && _lastGateSailable >= _lastGateNeed + 2)
                    {
                        _nav.CommitLeg = true;
                        if (_log.Count < 20000) _log.Add($"[導航] {_bs.TownName(Town)}→{_bs.TownName(cd)} 近 60 天已折返 {_nav.RecentTurnBacks(Town, cd, 60)} 次：這趟堅持走完（只在可航行 ≤4 天或明顯不夠時改道）");
                    }
                    // 碼頭自動移動（優先）：起訖兩港都有玩家佔有率、航線走得到時才試；檢查不過（測量室、艦長室沒人）會改手動出海。
                    _autoSailStage = 0;
                    _autoSailTarget = d.TownId is int dt && R.Sailing.IsPassableForPlayer(Town) && R.Sailing.IsPassableForPlayer(dt)
                        && R.Sailing.AutoSailPath(Town, dt) is { Count: > 0 } ? dt : -1;
                    _plannedSellTown = _plan.Kind == GoalKind.TradeAndGrow && _plan.BuyHere is { Count: > 0 } ? d.TownId : _plannedSellTown;
                    Departures++;
                    if (Environment.GetEnvironmentVariable("UW4BOT_TRACE_DEPART") is string td && td == _bs.TownName(Town))
                        foreach (string t in _bs.Trace.Skip(Math.Max(0, _bs.Trace.Count - 40))) _log.Add("[出港前軌跡] " + t);
                    if (_lastDepartDay == _bs.ElapsedDays && _lastDepartTown == Town && _log.Count < 20000)
                        foreach (string t in _bs.Trace.Skip(Math.Max(0, _bs.Trace.Count - 25))) _log.Add("[重複出港軌跡] " + t);
                    _lastDepartDay = _bs.ElapsedDays;
                    _lastDepartTown = Town;
                    if (_log.Count < 20000) _log.Add($"[出港] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} → {(d.TownId is int t ? _bs.TownName(t) : $"({d.X},{d.Y})")}：{_plan.Reason}");
                    if (_autoSailTarget >= 0 && !_autoSailFailedHere && _bs.ElapsedDays >= _autoSailRetryDay && _ui.ChooseByText(p, "自動移動")) return true;
                    if (_ui.ChooseByText(p, "出海")) return true;
                }
                return _ui.ChooseByText(p, "取消") || _ui.LeaveMenu(p);

            case ScreenId.GuildMenu:
                if (_menuPicks == 0 && task == PortTask.Quest && _questStep is { Kind: QuestStepKind.GuildBuy })
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "購買寶物")) return true;
                }
                if (_menuPicks == 0 && task == PortTask.CoreGuildBuy && _coreGuildItem >= 0 && !_coreGuildBought)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "購買寶物")) return true;
                }
                if (_menuPicks == 0 && LetterWanted(task) is (int lk, int lt))
                {
                    _menuPicks++;
                    _letterSent = false;
                    _letterKind = lk;
                    _letterTarget = lt;
                    if (_ui.ChooseByText(p, "發送交涉文書")) return true;
                    LetterDone(sent: false);
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.LetterMenu:
                if (!_letterSent && _letterKind >= 0 && LetterWanted(task) != null && _ui.ChooseByText(p, Uw4.Core.Rules.SchemeRules.LetterNames[_letterKind])) return true;
                // 沒有這個選項（說明力不足、對象不在清單）或已經送過：記下並離開（一段時間內不再試），絕不在選單間打轉。
                LetterDone(sent: false);
                return _ui.ChooseByText(p, "取消") || _ui.LeaveMenu(p);

            case ScreenId.PlanMenu when task == PortTask.Quest && _questStep?.Kind == QuestStepKind.Rumor:
                if (_menuPicks <= 6 && _ui.ChooseByText(p, "壞話")) return true;
                _menuPicks = 7;
                return _ui.LeaveMenu(p);
            case ScreenId.SelectForceView or ScreenId.SelectTownView when task == PortTask.Quest && _questStep is { Kind: QuestStepKind.Rumor, ItemId: int force } rumorStep:
                int id = p.Screen == ScreenId.SelectForceView ? force : rumorStep.Amount;
                if (_menuPicks <= 6 && p.Panel is SelectListPanel targets && IndexOf(targets.Ids, id) is int ri && ri >= 0)
                    return _ui.Do(new ChooseMenuItem(ri), "酒館計劃對象");
                _menuPicks = 7;
                return _ui.LeaveMenu(p);
            case ScreenId.SelectForceView:
                if (!_letterSent && _letterKind >= 0 && LetterWanted(task) != null)
                {
                    // 選勢力窗的列＝SelectListPanel.Ids（勢力編號）：用編號比對而不是名稱。
                    int idx = p.Panel is SelectListPanel sl ? IndexOf(sl.Ids, _letterTarget) : -1;
                    if (idx < 0 && p.MenuOptions?.FirstOrDefault(o => o.Enabled && o.Text == _bs.Data.Texts.ForceDisplayName(W, _letterTarget)) is MenuChoice mc0) idx = mc0.Index;
                    if (idx >= 0 && p.MenuOptions?.FirstOrDefault(o => o.Index == idx && o.Enabled) is MenuChoice mc && _ui.Do(new ChooseMenuItem(mc.Index), "文書對象"))
                    {
                        LetterDone(sent: true);
                        return true;
                    }
                }
                // Phase 3.6 修正：對象不在選單裡 → 先記「已送／今天試過」（_letterSent、_lastTruceDay）再離開；
                // 否則回到文書選單又選同一種文書 → 又到選勢力窗 → 時間停止（Phase 3.5 赫德拉姆、杏太郎）。
                LetterDone(sent: false);
                return _ui.LeaveMenu(p);

            case ScreenId.DockMenu when _upgCaptainShip >= 0 && !_upgCaptainMenu:
                _upgCaptainMenu = true;
                if (_ui.ChooseByText(p, "任命艦長")) return true;
                _upgCaptainShip = -1;
                return _ui.ChooseByText(p, "離開", "取消") || _ui.LeaveMenu(p);
            case ScreenId.DockMenu when _recallFid >= 0 && _upgCaptainShip < 0 && !_proxyForm:
                if (RecallDockMenu(p)) return true;
                return _ui.ChooseByText(p, "離開", "取消") || _ui.LeaveMenu(p);
            case ScreenId.SelectProxyFleetView:
                return RecallPickFleet(p);
            case ScreenId.InfoMenu when _cureActive:
                return CureInfoMenu(p);
            case ScreenId.DockMenu when _proxyForm && _upgCaptainShip < 0:
                if (ProxyDockMenu(p)) return true;
                return _ui.ChooseByText(p, "離開", "取消") || _ui.LeaveMenu(p);
            case ScreenId.ProxyOrderMenu:
                return ProxyOrderMenu(p);
            case ScreenId.DockMenu or ScreenId.PierDockMenu or ScreenId.PlazaMenu:
                _upgCaptainShip = -1;
                return _ui.ChooseByText(p, "離開", "取消") || _ui.LeaveMenu(p);
        }
        return false;
    }

    private bool _guildBought;
    private bool _longInnDone;
    private bool _innMulti;
    private bool _angryInvest;
    private bool _milUnlockInvest;
    private int _angryTries;

    /// <summary>為了解除城市怒氣做的軍事投資次數（報告用）。</summary>
    public int AngryInvests { get; private set; }
    private bool _rescueContract;
    private bool _rescueDepartTried;
    private bool _shipBuyMenuSeen;
    private int _visitCount;
    private bool _drinkWanted;

    public int Drinks { get; private set; }
    private bool _wantSell;
    private bool _sellTried;
    private bool _soldThisVisit;

    public int ShipsSold { get; private set; }
    private int _autoSailStage;
    private int _autoSailTarget = -1;
    private bool _autoSailFailedHere;
    private string _autoSailReason = "";
    private long _autoSailRetryDay;

    public int AutoSails { get; private set; }

    /// <summary>港外有強敵而留港等待的天數（報告用）。</summary>
    public int ThreatWaits { get; private set; }

    private int _threatWaits;
    private int _pierBounces;
    private int _pierLeaveTries;
    private int _departRetryRounds;
    private bool _postAngryFilled;
    private bool _questStepRetried;
    private bool _palaceMenuSeen;
    private bool _palaceBlockedHere;
    private bool _shareMilInvest;
    private int _shareMilPicks;
    private int _milUnlockPicks;
    private int _coreGuildItem = -1;
    private bool _coreGuildBought;
    private readonly HashSet<int> _coreGuildTried = new();
    private long _lastDepartDay = -1;
    private int _lastDepartTown = -1;
    private int _menuPicks;
    private int _amount;
    private string _amountWhy = "";

    public int Contracts { get; private set; }

    /// <summary>主線（保護港發展、擠勢力市佔）投入的金額。</summary>
    public long QuestInvested { get; private set; }
    public int Investments { get; private set; }
    public long InvestedGold { get; private set; }
    private bool _recruitPlanned;
    private bool _tradeDone;

    /// <summary>
    /// 要募幾輪：目標＝各船必要水手總和的 1.2 倍（不超過容量），每輪約募 cost/48 人（cost＝經濟發展/5＋500）。
    /// 錢只花到「保留跑商週轉金」為止。
    /// </summary>
    private int RecruitRoundsNeeded()
    {
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int required = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int target = _ui.FullCrew ? cap : _ui.CombatCrewFactor > 0 ? Math.Min(cap, (int)(required * _ui.CombatCrewFactor) + 2)
            : Math.Min(cap, _ui.LeanCrew ? (int)(required * 1.05) + 1 : (int)(required * 1.15) + 2);
        int deficit = target - sailors;
        if (deficit <= 0 && !_bs.PlayerShips.Any(s => s.SailorCount == 0)) return 0;
        int cost = W.Towns[Town].EconomyDev / 5 + 500;
        int perRound = Math.Max(1, cost / 48);
        int rounds = (int)Math.Ceiling(Math.Max(1, deficit) / (double)perRound);
        long affordable = Math.Max(0, (_bs.Gold - 800) / cost);
        return (int)Math.Min(rounds, affordable);
    }

    /// <summary>
    /// 新船的評分：預設艙室裡的貨艙數（上限 5）× 10 ＋ 物資倉庫 × 3（續航）＋ 砲台 × 1 − 划槳室 × 8 ＋ 價格／萬（同分取大船）。
    /// 物資倉庫決定水糧容量（可航行天數＝Min(水,糧)×10÷水手），遠洋要靠它；伍丁買的巨型阿拉伯船物資倉庫少、水手多，只能航行 15 天，困在西非。
    /// </summary>
    private double ShipValue(ShipChoice c)
    {
        Uw4.Core.Text.ShipBuildSpec? spec = _bs.Data.Texts.Facilities.BuildSpecs.FirstOrDefault(sp => sp.Id == c.ShipTypeId);
        if (spec == null) return c.Price / 10000.0;
        int cargo = Math.Min(5, spec.DefaultCabins.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE));
        int supply = spec.DefaultCabins.Count(r => r == 9);
        int guns = spec.DefaultCabins.Count(r => r == 8);
        int rowing = spec.DefaultCabins.Count(r => r == 11);
        return cargo * 10 + supply * 3 + guns - rowing * 8 + c.Price / 10000.0;
    }

    /// <summary>R2 開局擴編（未滿 5 船、金 &lt; 35 萬）：看重「可擴充貨艙數（上限 5）」與「保留跑商本錢買齊 5 船」，優先選 #25 這類 ~2.6 萬可擴 5 艙中型船。</summary>
    private double EarlySnowballShipValue(ShipChoice c, long budget, int needShips)
    {
        Uw4.Core.Text.ShipBuildSpec? spec = _bs.Data.Texts.Facilities.BuildSpecs.FirstOrDefault(sp => sp.Id == c.ShipTypeId);
        if (spec == null) return ShipValue(c);
        int potCargo = Math.Min(5, spec.DefaultCabins.Count(r => r is 7 or 10 or 21 or 22));
        int supply = spec.DefaultCabins.Count(r => r == 9);
        int rowing = spec.DefaultCabins.Count(r => r == 11);
        double score = potCargo * 16 + supply * 4 - rowing * 12;
        if (rowing == 0 && potCargo >= 4 && supply >= 2)
        {
            if (needShips >= 2 && c.Price * (long)needShips <= budget - 25000)
                score += 80.0 - c.Price / 5000.0;
            else if (needShips == 1 && c.Price <= budget - 30000)
                score += 40.0 - c.Price / 10000.0;
        }
        return score;
    }

    // ───────────────────────── 其他等待點（選船、字盤…） ─────────────────────────

    public bool HandleOther(PendingInput p)
    {
        switch (p.Kind)
        {
            case PendingKind.Item when p.Screen == ScreenId.ItemInfoView:
                return _ui.Do(((_questStep is { Kind: QuestStepKind.GuildBuy } gb && p.InfoItemId == gb.ItemId)
                    || (_current == PortTask.CoreGuildBuy && _coreGuildItem >= 0 && p.InfoItemId == _coreGuildItem))
                    ? new ConfirmItemInfo() : new CancelItemSelect());
            case PendingKind.Item:
                if (_questStep is { Kind: QuestStepKind.GuildBuy, ItemId: int want } && p.ItemIds?.Contains(want) == true && !_guildBought)
                {
                    _guildBought = true;
                    if (_log.Count < 20000) _log.Add($"[主線] {_bs.TownName(Town)} 公會購買寶物 {want}（持有 {_bs.Gold} 金）");
                    return _ui.Do(new SelectItemSlot(want), "公會買寶物");
                }
                if (_current == PortTask.CoreGuildBuy && _coreGuildItem >= 0 && !_coreGuildBought)
                {
                    int wantCore = _coreGuildItem;
                    _coreGuildTried.Add(wantCore);
                    _coreGuildBought = true;
                    if (p.ItemIds?.Contains(wantCore) == true)
                    {
                        if (_log.Count < 20000) _log.Add($"[核心寶物] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 公會順手購買寶物 #{wantCore}（持有 {_bs.Gold:N0} 金）");
                        return _ui.Do(new SelectItemSlot(wantCore), "公會買核心寶物");
                    }
                    _coreGuildItem = -1;
                }
                return _ui.Do(new CancelItemSelect());
            case PendingKind.Ship when p.ShipKind == ShipSelectKind.Sell && p.ShipChoices is { Count: > 0 } upList && _upgSellShipId >= 0:
            {
                int pick = Enumerable.Range(0, upList.Count).FirstOrDefault(i => upList[i].ShipId == _upgSellShipId && upList[i].Enabled, -1);
                // R2 防呆：港內 Quest／Invest 可能已花掉現金；賣船前再次確認「賣後預算仍買得起目標大船」，否則取消賣船杜絕賣中買小無限循環！
                if (pick >= 0 && _upgBuyMinPrice > 0)
                {
                    long postSellBudget = Math.Min((long)_bs.Gold + upList[pick].Price - UpgradeReserve, _upgradeSpare);
                    if (postSellBudget < _upgBuyMinPrice)
                    {
                        pick = -1;
                        _upgBuy = false;
                        _upgBuyType = -1;
                        _upgBuyMinPrice = 0;
                    }
                }
                if (pick >= 0)
                {
                    ShipUpgrades++;
                    string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 汰換：賣掉小船 {upList[pick].Name}（{upList[pick].Price:N0} 金），準備買大船";
                    if (UpgradeLog.Count < 100) UpgradeLog.Add(line);
                    if (_log.Count < 20000) _log.Add("[艦隊升級] " + line);
                    _wantShip = true;
                    _shipTried = false;
                }
                _upgSellShipId = -1;
                return _ui.Do(new SelectShipSlot(pick));
            }
            case PendingKind.Ship when p.ShipKind == ShipSelectKind.DockCaptain && p.ShipChoices is { Count: > 0 } capList:
            {
                int pick = _upgCaptainShip >= 0 && !_upgCaptainPicked ? Enumerable.Range(0, capList.Count).FirstOrDefault(i => capList[i].ShipId == _upgCaptainShip, -1) : -1;
                _upgCaptainPicked = true;
                return _ui.Do(new SelectShipSlot(pick));
            }
            case PendingKind.Person when p.Screen == ScreenId.CaptainSelectView && _proxyStage == 1:
                return ProxyPickCommander(p);
            case PendingKind.DockShipSwap when _proxyStage is 2 or 3:
                return ProxySwap(p);
            case PendingKind.TargetPort when p.Screen == ScreenId.ProxyTownSelect:
                return ProxyPickTown(p);
            case PendingKind.Ship when p.ShipKind == ShipSelectKind.BuyStandard && p.ShipChoices is { Count: > 0 } proxyChoices && _proxyBuyAwait && !_wantShip:
                return ProxyBuyPick(proxyChoices);
            case PendingKind.Person when p.Screen == ScreenId.CaptainSelectView && _upgCaptainShip >= 0 && p.PersonChoices?.Contains((int)W.ProtagonistId) == true:
            {
                string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 換旗艦：主角改乘 {_bs.Data.Texts.ShipDisplayName(W, _upgCaptainShip)}（耐久 {W.Ships[_upgCaptainShip].MaxDurability}）";
                if (UpgradeLog.Count < 100) UpgradeLog.Add(line);
                if (_log.Count < 20000) _log.Add("[艦隊升級] " + line);
                _upgCaptainShip = -1;
                return _ui.Do(new SelectPerson((int)W.ProtagonistId), "主角當旗艦艦長");
            }
            case PendingKind.Person:
                return _ui.Do(new CancelPersonSelect());
            case PendingKind.Ship when p.ShipKind == ShipSelectKind.Remodel && p.ShipChoices is { Count: > 0 } remList:
            {
                if (_refitMenuTried && (RefitPending || _refitShip >= 0)) return RefitPickShip(p, remList);
                int pick = _upgRemodelShip >= 0 && !_upgRemodelPicked ? Enumerable.Range(0, remList.Count).FirstOrDefault(i => remList[i].ShipId == _upgRemodelShip && remList[i].Enabled, -1) : -1;
                _upgRemodelPicked = true;
                return _ui.Do(new SelectShipSlot(pick));
            }
            case PendingKind.Remodel when p.Remodel is RemodelSession rs:
            {
                if (_refitShip >= 0) return RefitSession(rs);
                if (rs.CannonSelectOpen)
                {
                    int best = rs.CannonChoices.Count > 0 ? rs.CannonChoices.Max() : -1;
                    if (best > rs.CannonId) return _ui.Do(new SelectCannon(best), "換砲");
                    return _ui.Do(new CancelCannonSelect());
                }
                if (_upgCannon >= 0 && rs.CannonId < _upgCannon && rs.CannonChoices.Contains(_upgCannon) && !_upgCannonOpened)
                {
                    _upgCannonOpened = true;
                    return _ui.Do(new OpenCannonSelect(), "開大砲選單");
                }
                if (_upgCannon >= 0 && rs.CannonId >= _upgCannon)
                {
                    CannonUpgrades++;
                    string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 改造：{_bs.Data.Texts.ShipDisplayName(W, _upgRemodelShip)} 換上大砲 #{rs.CannonId}（金 {_bs.Gold:N0}）";
                    if (UpgradeLog.Count < 100) UpgradeLog.Add(line);
                    if (_log.Count < 20000) _log.Add("[艦隊升級] " + line);
                    _upgCannon = -1;
                    return _ui.Do(new ConfirmRemodel(), "確定改造");
                }
                _upgCannon = -1;
                return _ui.Do(new CancelRemodel());
            }
            case PendingKind.Ship when p.ShipKind == ShipSelectKind.Sell && p.ShipChoices is { Count: > 0 } sellList:
            {
                // 破產自救：賣掉最值錢的非旗艦船一艘（Core 的清單本來就排除主角座艦），賣一艘就停。
                if (!_wantSell || _soldThisVisit) return _ui.Do(new SelectShipSlot(-1));
                int pick = Enumerable.Range(0, sellList.Count).Where(i => sellList[i].Enabled).OrderByDescending(i => sellList[i].Price).FirstOrDefault(-1);
                if (pick >= 0)
                {
                    _soldThisVisit = true;
                    ShipsSold++;
                    if (_log.Count < 20000) _log.Add($"[賣船] {_bs.TownName(Town)} 金 {_bs.Gold} 太少，賣掉 {sellList[pick].Name}（{sellList[pick].Price} 金）");
                }
                return _ui.Do(new SelectShipSlot(pick));
            }
            case PendingKind.Ship when p.ShipKind == ShipSelectKind.BuyStandard && p.ShipChoices is { Count: > 0 } choices:
            {
                // 留 2.5 萬週轉金（募兵＋買貨）；依造船規格挑「貨艙多、划槳室少」的船（划槳室每間要 40 名水手，吃水糧又吃錢），
                // 同分取較貴（＝較大）的。第一版挑最貴的買到槳帆船，募兵後只剩一千多金而破產（主角 1）。
                bool upgrade = _upgBuy;
                // 艦隊升級（汰換大船）套硬護欄；一般補船（開局擴編）維持原週轉金，否則開局第一艘就只買得起小船、成長大幅變慢。
                long budget = upgrade ? Math.Min(_bs.Gold - UpgradeReserve, _upgradeSpare) : _bs.Gold - _planner.ShipBuyReserve();
                int pick = -1;
                double bestScore = double.MinValue;
                for (int i = 0; i < choices.Count; i++)
                {
                    if (!choices[i].Enabled || choices[i].Price > budget) continue;
                    if (upgrade && Rowing(choices[i].ShipTypeId) > 1) continue;
                    double score;
                    if (upgrade)
                    {
                        score = TypePrice(choices[i].ShipTypeId) / 1000.0 + SupplyRooms(choices[i].ShipTypeId) * 15 + ShipValue(choices[i]) * 0.01;
                        if (_upgBuyType >= 0 && choices[i].ShipTypeId == _upgBuyType) score += 1e6;
                    }
                    else if (PreferSchemeBOpening && _bs.ShipCount < 5 && _bs.Gold < 350000 && _bs.ElapsedDays < 150)
                    {
                        score = EarlySnowballShipValue(choices[i], budget, 5 - _bs.ShipCount);
                    }
                    else
                    {
                        score = ShipValue(choices[i]);
                    }
                    if (score > bestScore)
                    {
                        bestScore = score;
                        pick = i;
                    }
                }
                if (pick >= 0)
                {
                    ShipsBought++;
                    long remainingGold = _bs.Gold - choices[pick].Price;
                    bool buyAnother = PreferSchemeBOpening && !upgrade && _bs.ShipCount + 1 < 5 && remainingGold >= 30000;
                    _wantShip = buyAnother;
                    _shipTried = !buyAnother;
                    if (buyAnother) _shipBuyMenuSeen = false;
                    _upgBuy = false;
                    if (upgrade && UpgradeLog.Count < 100) UpgradeLog.Add($"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 買大船 {choices[pick].Name}（{choices[pick].Price:N0} 金）");
                    if (_log.Count < 20000) _log.Add($"[買船] {_bs.TownName(Town)} 買 {choices[pick].Name}（{choices[pick].Price} 金，持有 {_bs.Gold}）");
                    // 買了新船（0 名水手）：接下來先在城裡重新分配、再去酒館補人（插在佇列最前面，不要排到出港之後）
                    var rest = _tasks.Where(t => t is not (PortTask.Tavern or PortTask.CrewAlloc)).ToList();
                    _tasks.Clear();
                    _tasks.Enqueue(PortTask.CrewAlloc);
                    _tasks.Enqueue(PortTask.Tavern);
                    foreach (PortTask t in rest) _tasks.Enqueue(t);
                    _recruitPlanned = false;
                    return _ui.Do(new SelectShipSlot(pick));
                }
                if (pick < 0) _planner.MarkShipyardTried(Town, choices.Any(c => c.Enabled) ? 30 : 120);
                if (pick < 0 && _log.Count < 20000)
                    _log.Add($"[買船] {_bs.TownName(Town)} 沒有買得起的船（預算 {budget}）：{string.Join("、", choices.Select(c => $"{c.Name} {c.Price}{(c.Enabled ? "" : "✗")}"))}");
                _wantShip = false;
                return _ui.Do(new SelectShipSlot(pick));
            }
            case PendingKind.Ship:
                return _ui.Do(new SelectShipSlot(p.ShipKind == ShipSelectKind.Repair && p.ShipChoices is { Count: > 0 } ? 0 : -1));
            case PendingKind.Text:
                return _ui.Do(new ConfirmShipName(null));
            case PendingKind.AutoSailTarget:
                return _autoSailStage == 10 ? AutoSailConfirm(p) : AutoSailStep(p);
            case PendingKind.Amount:
            {
                // 數字盤（商業投資、合約共用 CommercialInvest）：照任務決定的金額，夾在 min..max、對齊級距；沒任務就取消（0）。
                int amount = 0;
                // Phase 3.8 經濟硬護欄：投入後至少留下 SafetyReserve（破產自救的最小合約只留 3,000：為了能把船上的貨賣掉）。
                // 一般跑商合約（開新交易港、金額小）不套硬護欄：實測開局 3 萬金硬留 1.5 萬，合約全被擋，前 700 天停在 2 艘船（拉斐爾必經 20→3）。
                long cap = _amountWhy == "自救合約" ? Math.Max(0, (long)_bs.Gold - 3000)
                    : _amountWhy == "解除怒氣軍事投資" ? (!Phase42Flags.NoEscape42 && _pierBounces >= 2 ? _bs.Gold : AboveReserve)
                    : _amountWhy == "合約" ? Math.Max(0, (long)_bs.Gold - 8000)
                    : AboveReserve;
                if (_amount > 0 && _amount > cap)
                {
                    ReserveClamps++;
                    if (_log.Count < 20000) _log.Add($"[經濟護欄] {_bs.TownName(Town)} {_amountWhy} 想投 {_amount:N0}，金 {_bs.Gold:N0} 只能動用 {cap:N0}（安全週轉金 {SafetyReserve:N0}）");
                    _amount = (int)Math.Min(int.MaxValue, cap);
                }
                if (_amount > 0 && _amount < p.MinAmount) _amount = 0;
                if (_amount > 0 && p.MaxAmount >= p.MinAmount && p.MinAmount > 0)
                {
                    int step = Math.Max(1, p.Step);
                    amount = Math.Clamp(_amount, p.MinAmount, p.MaxAmount) / step * step;
                    if (amount < p.MinAmount) amount = p.MinAmount;
                    if (_amountWhy is "合約" or "自救合約" or "主線合約") Contracts++; else Investments++;
                    if (_amountWhy.StartsWith("主線", StringComparison.Ordinal)) QuestInvested += amount;
                    InvestedGold += amount;
                    if (_log.Count < 20000) _log.Add($"[{_amountWhy}] {_bs.TownName(Town)} 投入 {amount} 金（一袋 {p.Step}，佔有率 {_planner.Share(Town)}%）");
                }
                _amount = 0;
                return _ui.Do(new CommercialInvest(amount), _amountWhy);
            }
        }
        return false;
    }

    /// <summary>
    /// 自動移動的航線圖（w30 §4.2，照人類操作）：點目的港開右側面板 → 按「自動移動」。港不在這張海區圖上就切到全世界圖再點；
    /// 面板檢查不過（測量室／艦長室沒人、無航線）Core 會說原因並留在圖上 → 按「出海」改手動，導航器接手。
    /// </summary>
    private bool AutoSailStep(PendingInput p)
    {
        int dest = _autoSailTarget;
        if (dest < 0 || _autoSailStage > 4) return GoManual();
        _autoSailStage++;
        if (_autoSailStage == 1 || _autoSailStage == 3)
        {
            if (_bs.TrySubmit(new OpenRouteMapTownInfo(dest))) { _autoSailStage = 10; return true; }
            _autoSailReason = _bs.LastReject ?? "";
            // Phase 3.7 修正：目的港不在目前這張海區圖上 → 切到「目的港所屬的海區圖」再點。
            // 第一版切到全世界圖（7），但 Core 的 IsDrawnPort 在全世界圖上一律回 false（港只畫在自己的海區圖），
            // 拉斐爾 綠角→拉斯帕馬斯 自動移動 66 次全失敗，只能手動頂著信風北上。
            if (_autoSailStage == 1 && _bs.TrySubmit(new SwitchRouteMapArea(RouteMapAreaOf(dest))))
            {
                _autoSailStage = 2; // 切到目的港的海區圖後，下一步（stage 3）再點一次
                return true;
            }
            return GoManual();
        }
        return GoManual();
    }

    /// <summary>
    /// 港所在的航線圖海區（與 Core Batch2ScreenBuilder.TownArea 同一張對照：物價海域 0..3→0、4..9→1、10..11→2、12..13→3、14..15→4、16..18→5、19..20→6，
    /// 其他依港座標落在哪一區）。
    /// </summary>
    private int RouteMapAreaOf(int town)
    {
        TownStatic st = W.TownStatics[town];
        return st.SeaAreaId switch
        {
            <= 3 => 0,
            <= 9 => 1,
            <= 11 => 2,
            <= 13 => 3,
            <= 15 => 4,
            <= 18 => 5,
            <= 20 => 6,
            _ => R.Sailing.Routes.AreaAt(st.MapX, st.MapY),
        };
    }

    private bool GoManual()
    {
        _autoSailFailedHere = true;
        string said = string.Join("／", _bs.Session.DialogLog.Skip(Math.Max(0, _bs.Session.DialogLog.Count - 2)).Select(d => d.Text));
        // 「沒有測量員」「艦長室沒人」是艦隊編制問題，短期內不會自己變好：60 天內不再試自動移動（甲板配置換人後再試）。
        if (said.Contains("測量員") || said.Contains("艦長")) _autoSailRetryDay = _bs.ElapsedDays + 60;
        if (_log.Count < 20000) _log.Add($"[自動移動] {_bs.TownName(Town)} → {(_autoSailTarget >= 0 ? _bs.TownName(_autoSailTarget) : "?")} 不能自動移動，改手動出海（stage {_autoSailStage}；拒絕：{_autoSailReason}；對話：{said}）");
        return _ui.Do(new AutoSailGoManual(), "改手動出海");
    }

    /// <summary>航線圖面板已開（stage 10）：按「自動移動」；被接受但還停在圖上＝檢查沒過。</summary>
    public bool AutoSailConfirm(PendingInput p)
    {
        if (_autoSailStage != 10) return AutoSailStep(p);
        _autoSailStage = 11;
        if (!_bs.TrySubmit(new ConfirmAutoSailMove())) return GoManual();
        PendingInput after = _bs.Pending;
        if (after.Kind == PendingKind.AutoSailTarget) return true; // 下一步會走到 GoManual（stage 11 > 4）
        AutoSails++;
        if (_log.Count < 20000) _log.Add($"[自動移動] {_bs.TownName(Town)} → {_bs.TownName(_autoSailTarget)}");
        return true;
    }

    // ───────────────────────── 甲板（核心艙位最佳配艙與換人） ─────────────────────────

    public enum DeckMode { Default, Sail, Trade, Battle }

    /// <summary>上層（宏動作／策略）可指定的甲板配置模式；預設 Default 供一般均衡與舊 Bot 使用。</summary>
    public DeckMode DesiredDeckMode { get; set; } = DeckMode.Default;

    private DeckMode _appliedDeckMode = DeckMode.Default;
    private readonly Dictionary<int, int> _deckTargetPlan = new();
    private int _deckPickUnassigned = -1;
    private long _deckLastOptimizeDay = -999;

    /// <summary>
    /// 旗艦艙室的配置優先順序：修復 Phase 4.0 把 17（飼養室）誤當參謀室（19）的錯誤，並提供航海／交易／戰鬥三組預設優先順序。
    /// </summary>
    private static readonly int[] RoomPriority = { 5, 3, 6, 20, 0, 4, 1, 8, 19, 7, 14, 15, 13, 18, 17, 16, 2 };
    private static readonly int[] RoomPriority40 = { 5, 3, 6, 20, 0, 4, 15, 13, 19, 1, 8, 16, 7, 14, 18, 17, 2 };
    private static readonly int[] RoomPrioritySail = { 5, 3, 4, 15, 13, 0, 1, 16, 19, 6, 20, 8, 7, 14, 18, 17, 2 };
    private static readonly int[] RoomPriorityTrade = { 5, 3, 20, 6, 4, 15, 13, 0, 19, 1, 16, 8, 7, 14, 18, 17, 2 };
    private static readonly int[] RoomPriorityBattle = { 5, 3, 8, 7, 4, 15, 13, 19, 14, 16, 0, 1, 6, 20, 18, 17, 2 };

    private int RoomRank(int roomType) => RoomRank(roomType, DesiredDeckMode);

    private static int RoomRank(int roomType, DeckMode mode)
    {
        int[] table = mode switch
        {
            DeckMode.Sail => RoomPrioritySail,
            DeckMode.Trade => RoomPriorityTrade,
            DeckMode.Battle => RoomPriorityBattle,
            _ => Phase40Flags.NoDeck ? RoomPriority : RoomPriority40,
        };
        int i = Array.IndexOf(table, roomType);
        return i < 0 ? 99 : i;
    }

    /// <summary>純計算最佳旗艦配艙（不擲骰、不呼 AutoArrange）：回傳 slot -> personId。</summary>
    internal Dictionary<int, int> ComputeOptimalDeck(DeckMode mode)
    {
        var result = new Dictionary<int, int>();
        int flag = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flag == Uw4Constants.NO_SHIP || flag >= W.Ships.Length) return result;
        Ship ship = W.Ships[flag];
        RuleBook r = R;
        int hero = (int)W.ProtagonistId;
        var assigned = new HashSet<int>();

        // 主角永遠留在艦長室（房型 5）。
        for (int slot = 0; slot < ship.RoomTypes.Length && slot < W.FlagshipCabinPersonIds.Length; slot++)
        {
            if (ship.RoomTypes[slot] == 5)
            {
                result[slot] = hero;
                assigned.Add(hero);
                break;
            }
        }

        // 所有可用同伴（已排除僚艦艦長與地方艦隊提督）。
        var livingSlots = Enumerable.Range(0, Math.Min(ship.RoomTypes.Length, W.FlagshipCabinPersonIds.Length))
            .Where(slot => DeckData.IsLivingCabin(ship.RoomTypes[slot]) && ship.RoomTypes[slot] != 5)
            .OrderBy(slot => RoomRank(ship.RoomTypes[slot], mode))
            .ThenBy(slot => slot)
            .ToList();

        foreach (int slot in livingSlots)
        {
            int room = ship.RoomTypes[slot];
            IReadOnlyList<int> cands;
            try { cands = r.Deck.RankCandidates(room); }
            catch { continue; }
            int bestPid = -1;
            int bestVal = -1;
            foreach (int pid in cands)
            {
                if (pid == hero || assigned.Contains(pid)) continue;
                if (!r.Deck.CheckPlace(pid, room).Ok) continue;
                int val = r.Deck.AbilityIn(pid, room);
                if (val > bestVal)
                {
                    bestVal = val;
                    bestPid = pid;
                }
            }
            if (bestPid >= 0)
            {
                result[slot] = bestPid;
                assigned.Add(bestPid);
            }
        }
        return result;
    }

    /// <summary>檢查目前甲板是否有值得進甲板升級／換人的空缺或能力提升（純查詢、不擲骰）。</summary>
    private bool DeckUpgradeWanted()
    {
        if (DesiredDeckMode != _appliedDeckMode) return true;
        if (_bs.ElapsedDays - _deckLastOptimizeDay < 15) return false;
        int flag = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flag == Uw4Constants.NO_SHIP || flag >= W.Ships.Length) return false;
        Ship ship = W.Ships[flag];
        var opt = ComputeOptimalDeck(DesiredDeckMode);
        RuleBook r = R;
        foreach (var (slot, wantPid) in opt)
        {
            int curPid = W.FlagshipCabinPersonIds[slot];
            if (curPid == wantPid) continue;
            int room = ship.RoomTypes[slot];
            if (curPid == Uw4Constants.NO_PERSON) return true;
            // 重要能力艙（測量 3、副官 6、會計 20、舵輪 4、砲台 8、參謀 19、水兵 7、料理 15、木工 13）：新候選人明顯較強就換人。
            if (room is 3 or 6 or 20 or 4 or 8 or 19 or 7 or 15 or 13)
            {
                int curVal = r.Deck.AbilityIn(curPid, room);
                int wantVal = r.Deck.AbilityIn(wantPid, room);
                if (wantVal >= curVal + 5) return true;
            }
        }
        return false;
    }

    private void BeginDeckPlan()
    {
        _deckTargetPlan.Clear();
        _deckTried.Clear();
        _deckPickUnassigned = -1;
        try
        {
            foreach (var kv in ComputeOptimalDeck(DesiredDeckMode))
                _deckTargetPlan[kv.Key] = kv.Value;
        }
        catch { _deckTargetPlan.Clear(); }
    }

    /// <summary>
    /// 甲板步驟（穿裝備＋最佳配艙與換人）：先處理慶祝／救命道具／全職位換裝（含海員一覽），
    /// 再以純計算的 <see cref="_deckTargetPlan"/> 透過真實 UI 拿起／互換／未配置把最適人選到位。
    /// </summary>
    public bool DeckStep(PendingInput p)
    {
        // Phase 3.7：海戰全滅勝利的慶祝甲板（DeckFlow.ShowVictoryFlashAsync）只收 EventAdvance；第一版送 Leave 被拒，卡死整局（拉斐爾第 5861 天）。
        if (p.Panel is DeckPanel { VictoryFlash: true }) return _ui.Do(new DeckOp(DeckOpKind.EventAdvance), "慶祝甲板");
        if (++_deckOps > 70)
        {
            if (EquipActive) EquipGiveUp("甲板步數用完");
            _equipQueue.Clear();
            _deckTargetPlan.Clear();
            _deckPickUnassigned = -1;
            return p.Panel is DeckPanel ? _ui.Do(new DeckOp(DeckOpKind.Leave)) : _ui.Do(new PanelOp(PanelOpKind.Close));
        }
        // 海上救命道具優先；再穿裝備（全 6 職位＋海員一覽未上艙同伴），穿完才做艙室最佳配置與互換。
        if (CureStep(p) is bool cu) return cu;
        if (EquipStep(p) is bool eq) return eq;
        switch (p.Panel)
        {
            case DeckPanel deck:
                if (deck.EventFlashSlot >= 0) return _ui.Do(new DeckOp(DeckOpKind.EventAdvance));
                if (!deck.Personnel) return _ui.Do(new DeckOp(DeckOpKind.ToggleMode));
                if (deck.RegisterMenuOpen) return _ui.Do(new DeckOp(DeckOpKind.Leave));

                // 若手上正拿著人：優先放進他在 _deckTargetPlan 應去的位置，否則退回未配置池。
                if (deck.HeldPersonId != Uw4Constants.NO_PERSON)
                {
                    int held = deck.HeldPersonId;
                    int targetSlot = -1;
                    foreach (var kv in _deckTargetPlan)
                    {
                        if (kv.Value == held) { targetSlot = kv.Key; break; }
                    }
                    if (targetSlot >= 0)
                    {
                        DeckSlotView? ts = deck.Slots.FirstOrDefault(s => s.Slot == targetSlot);
                        if (ts != null && ts.PersonId != held && !_deckTried.Contains(targetSlot * 1000 + held))
                        {
                            _deckTried.Add(targetSlot * 1000 + held);
                            DeckAssignments++;
                            _autoSailRetryDay = 0;
                            return _ui.Do(new DeckOp(DeckOpKind.Slot, targetSlot), $"配置 {ts.RoomName}");
                        }
                    }
                    return _ui.Do(new DeckOp(DeckOpKind.Unassigned), "放回未配置");
                }

                // 手上沒人：依優先順序找第一個尚未就位的目標艙位，把目標人選拿起來（從其他艙或未配置池）。
                foreach (var kv in _deckTargetPlan.OrderBy(x =>
                {
                    DeckSlotView? sv = deck.Slots.FirstOrDefault(s => s.Slot == x.Key);
                    return sv == null ? 999 : RoomRank(sv.RoomType);
                }).ThenBy(x => x.Key))
                {
                    int targetSlot = kv.Key;
                    int wantPid = kv.Value;
                    DeckSlotView? sv = deck.Slots.FirstOrDefault(s => s.Slot == targetSlot);
                    if (sv == null || sv.PersonId == wantPid) continue;
                    int opKey = targetSlot * 1000 + wantPid;
                    if (_deckTried.Contains(opKey)) continue;

                    DeckSlotView? src = deck.Slots.FirstOrDefault(s => s.PersonId == wantPid);
                    if (src != null)
                    {
                        return _ui.Do(new DeckOp(DeckOpKind.Slot, src.Slot), $"拿起調派往 {sv.RoomName}");
                    }
                    if (deck.HasUnassigned)
                    {
                        _deckPickUnassigned = wantPid;
                        return _ui.Do(new DeckOp(DeckOpKind.Unassigned), $"從未配置拿起往 {sv.RoomName}");
                    }
                    _deckTried.Add(opKey);
                }

                _appliedDeckMode = DesiredDeckMode;
                _deckLastOptimizeDay = _bs.ElapsedDays;
                _deckTried.Clear();
                _deckTargetPlan.Clear();
                return _ui.Do(new DeckOp(DeckOpKind.Leave));

            case RecommendPanel:
                return _ui.Do(new PanelOp(PanelOpKind.Cancel));

            case PersonSelectPanel ps:
            {
                if (_deckPickUnassigned >= 0)
                {
                    int pick = _deckPickUnassigned;
                    _deckPickUnassigned = -1;
                    if (ps.SelectMode && ps.People.Any(c => c.PersonId == pick && !c.Assigned))
                        return _ui.Do(new PanelOp(PanelOpKind.Pick, pick), "選未配置夥伴");
                }
                return _ui.Do(new PanelOp(PanelOpKind.Cancel));
            }
            default:
                return _ui.Escape();
        }
    }

    /// <summary>Phase 4.1：正在甲板穿裝備（人物情報／選物／詳情窗也交給 DeckStep）。</summary>
    public bool EquipBusy => EquipActive || _cureActive;

    // ───────────────────────── Phase 3.6：出港防餓死硬閘門 ─────────────────────────

    public int StarveHolds { get; private set; }

    /// <summary>Phase 3.9：長航段水糧不夠而改走中繼港的次數、為了長航段先裁成精簡水手的次數（報告用）。</summary>
    public int LongLegHolds { get; private set; }

    /// <summary>Phase 3.9：死結突圍次數（報告用）。</summary>
    public int DeadlockEscapes { get; private set; }
    public int LeanRetries { get; private set; }

    private bool _leanRetryWanted;
    private bool _leanRetryDone;

    /// <summary>裁成精簡水手（必要人數 ×1.04＋1）後補滿水糧的可航行天數夠不夠這個長航段；夠、而且還沒試過 → 標記「先裁水手再出港」。</summary>
    private bool LeanRetryHelps(double need)
    {
        if (_leanRetryDone) return false;
        int sailors = _bs.PlayerShips.Sum(sh => (int)sh.SailorCount);
        int lean = (int)(_bs.PlayerShips.Sum(sh => R.Ships.RequiredCrew(sh)) * 1.04) + _bs.ShipCount;
        if (sailors <= lean + 3) return false;
        double leanDays = R.Pier.SupplyCapacity() / 2.0 * 10 / Math.Max(1, lean);
        double nowDays = R.Pier.SupplyCapacity() / 2.0 * 10 / Math.Max(1, sailors);
        // 裁了能多撐一成以上就裁（第一版要裁完 ≥ 估計×1.5＋1 才裁，蒂雅哈瓦那→布利斯特 72 天對 105 天沒裁，大西洋上斷糧；裁成精簡可撐 96 天）。
        if (leanDays < nowDays * 1.1) return false;
        _leanRetryWanted = true;
        return true;
    }

    private double _lastGateSailable, _lastGateNeed;

    /// <summary>
    /// 出港前精算：目前水糧可航行天數（Core PierRules.SailableDays＝Min(水,糧)×10÷水手）對比去目的地的保守估計（航線天數；海面座標再加回最近港）。
    /// 不到估計 × 1.5 ＋ 1 天 → 沿航線改挑「現有水糧夠到」的最遠中繼港；連最近的已知港都不夠（多半是水手太多或物資倉庫太少）→
    /// 改去最近的已知港並記一次攔下（麗璐／華梅／伍丁／蒂雅 Phase 3.5 長航斷糧回標題的防呆）。
    /// </summary>
    private SeaDestination StarveGate(SeaDestination d)
    {
        int here = Town;
        if (here >= Uw4Constants.TOWN_COUNT) return d;
        // 出港選單之後 Core 才問「補充嗎？」（碼頭補滿水糧）：用「補滿後」的可航行天數＝物資容量／2×10÷水手（PierRules.SailableDays 的同一條式子）。
        int sailors = Math.Max(1, _bs.PlayerShips.Sum(sh => (int)sh.SailorCount));
        int sailable = Math.Max(_nav.SailableDays(), R.Pier.SupplyCapacity() / 2 * 10 / sailors);
        double pxPerDay = Math.Clamp(_nav.LongPixelsPerDay * 0.7, 40, Phase41Flags.NoRapidKite ? 90 : 150);
        // R2 修復跨洲歐氏距離陷阱：攻港／海搜等海面座標（TownId == null）若緊鄰某座有效港（如攻港目標城），先對應到該錨點港走真實海路 SailRoutes，
        // 絕不以跨陸橋直線距離誤把艦隊送進波斯灣死胡同（索哥德拉→亞丁→荷姆玆→巴斯拉）。
        int anchorTown = d.TownId ?? -1;
        if (anchorTown < 0 && !d.Why.Contains("補給村"))
        {
            double bestAnchorPx = double.MaxValue;
            for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < W.Towns.Length; t++)
            {
                if (!TownQueries.IsActive(W, t)) continue;
                double apx = PassMap.PixelDistance(d.X, d.Y, W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY);
                if (apx < bestAnchorPx) { bestAnchorPx = apx; anchorTown = t; }
            }
            if (bestAnchorPx > 1200) anchorTown = -1;
        }
        double need;
        if (d.TownId is int dt) need = Uw4.Bot.Nav.RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, here, dt) / pxPerDay + 1;
        else if (anchorTown >= 0 && anchorTown != here)
        {
            double routePx = Uw4.Bot.Nav.RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, here, anchorTown);
            double tailPx = PassMap.PixelDistance(W.TownStatics[anchorTown].SeaEntryX, W.TownStatics[anchorTown].SeaEntryY, d.X, d.Y) * 1.35;
            need = (routePx + tailPx) / pxPerDay + 1;
        }
        else
        {
            TownStatic st = W.TownStatics[here];
            double px = PassMap.PixelDistance(st.SeaEntryX, st.SeaEntryY, d.X, d.Y) * 1.35;
            // Phase 4.2：主線補給村（如東北亞科爾夫 #22）停靠即補滿 100% 水糧，只需單程續航，不加回程像素。
            if (Phase42Flags.NoEscape42 || !d.Why.Contains("補給村"))
            {
                int back = _nav.NearestKnownTown(d.X, d.Y);
                if (back >= 0) px += PassMap.PixelDistance(d.X, d.Y, W.TownStatics[back].SeaEntryX, W.TownStatics[back].SeaEntryY) * 1.35;
            }
            need = px / pxPerDay + 1;
        }
        _lastGateSailable = sailable;
        _lastGateNeed = need;
        // Phase 3.9 死結突圍（西非：杏太郎、赫德拉姆）：60 天內從本港出發已緊急折返 ≥ 3 次（不論目的地）→ 不再照原計畫，
        // 改去現有水糧到得了、評分最高的港：有造船廠 +3、我方有佔有率 +3（賣得掉貨、可簽約）、大港 +2、有交易所 +1、每 10 天航程 −1。
        // 西非北上頂風時，往南／東南的聖喬治、或順風的港自然勝出；Phase 3.8 杏太郎在綠角出港即折返 7,000 次。
        if (!Phase39Flags.NoEscape && _nav.RecentTurnBacksFrom(here, 60) >= 3 && !d.Why.StartsWith("死結突圍", StringComparison.Ordinal))
        {
            int esc = -1;
            double escScore = double.MinValue;
            foreach (int t in _planner.KnownTowns())
            {
                if (t == here || _planner.Avoided(t) || !TownQueries.IsActive(W, t) || _nav.IsHostileMonopoly(t)) continue;
                double dd = Uw4.Bot.Nav.RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, here, t) / pxPerDay + 1;
                if (dd * 1.3 + 1 > sailable) continue;
                // 逆風修正：頂風方向的港天數放大（西非北上頂風）。
                dd /= _nav.WindFactor(W.TownStatics[here].SeaEntryX, W.TownStatics[here].SeaEntryY, W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY);
                double sc = (_planner.HasShipyard(t) ? 3 : 0) + (_planner.Share(t) > 0 ? 3 : 0) + (W.TownStatics[t].IsMajorPort ? 2 : 0)
                    + (FacilityOpen(t, FacilityExchange) ? 1 : 0) - dd / 10 - (_nav.RecentTurnBacks(here, t, 120) * 3);
                if (sc > escScore)
                {
                    escScore = sc;
                    esc = t;
                }
            }
            if (esc >= 0 && esc != d.TownId)
            {
                DeadlockEscapes++;
                if (d.TownId is int failedT) _planner.MarkFailed(failedT);
                if (_log.Count < 20000) _log.Add($"[死結突圍] 第 {_bs.ElapsedDays} 天 {_bs.TownName(here)}：60 天內出港後折返 {_nav.RecentTurnBacksFrom(here, 60)} 次（可航行 {sailable} 天、金 {_bs.Gold:N0}）→ 改去到得了的 {_bs.TownName(esc)}（評分 {escScore:F1}；原目的 {(d.TownId is int o ? _bs.TownName(o) : "海面")}）");
                return SeaDestination.Town(W, esc, "死結突圍：" + d.Why);
            }
        }
        // Phase 4.0：決戰形態（水手帶到只撐 14 天）遇到長一點的航段（盧安達→開普敦逆風 17 天）會出港就緊急折返、無限循環（v4 拉斐爾種子 12 後期 600 天）——
        // 水手多於必要 1.2 倍、而且續航不到估計 ×1.6＋2 天就先裁成精簡水手再走。
        if (!Phase40Flags.P40Off && d.TownId is int && sailable < need * 1.6 + 2 && _bs.PlayerShips.Sum(sh => (int)sh.SailorCount) > _bs.PlayerShips.Sum(sh => R.Ships.RequiredCrew(sh)) * 1.2
            && LeanRetryHelps(need))
        {
            _bs.P40.Add("lean.warform");
            return d;
        }
        if (sailable >= need * 1.5 + 1) return d;
        // Phase 4.2c/4.3l：主線補給村（如東北亞科爾夫 #22）單程續航夠（×1.15），或沿途可經 1 個以上中繼補給村（如北海道 #18）免費補滿水糧接力抵達 →
        // 必要時先裁成精簡水手再放行出港（修拉斐爾 S4 持 6/7 霸者之證與 2,579 萬金卡在大阪↔長崎 2,500 天無法北上科爾夫觸發 E345）。
        if (!Phase42Flags.NoEscape42 && d.TownId == null && d.Why.Contains("補給村"))
        {
            if (sailable >= need * 1.15) return d;
            if (!Phase43Flags.NoCommit43 && _bs.PlayerShips.Sum(sh => (int)sh.SailorCount) > _bs.PlayerShips.Sum(sh => R.Ships.RequiredCrew(sh)) * 1.15
                && LeanRetryHelps(need * 0.8))
                return d;
            TownStatic hst = W.TownStatics[here];
            double relaySpd = Phase43Flags.NoCommit43 ? pxPerDay : Math.Max(pxPerDay, Math.Clamp(_nav.LongPixelsPerDay * 0.85, 60, 180));
            double maxHopPx = Math.Max(400, (sailable - 1.5) * relaySpd / 1.15);
            if (!Phase43Flags.NoCommit43)
            {
                // 通用多段補給村 BFS 接力可達檢查
                var visited = new HashSet<int>();
                var q = new Queue<(int X, int Y)>();
                q.Enqueue((hst.SeaEntryX, hst.SeaEntryY));
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    if (PassMap.PixelDistance(cur.X, cur.Y, d.X, d.Y) <= maxHopPx * 1.15) return d;
                    double curRem = PassMap.PixelDistance(cur.X, cur.Y, d.X, d.Y);
                    foreach (var v in _bs.Data.Texts.SupplyVillages)
                    {
                        if (!visited.Add(v.Id)) continue;
                        int vx = v.X + 16, vy = v.Y + 16;
                        double d1 = PassMap.PixelDistance(cur.X, cur.Y, vx, vy);
                        double d2 = PassMap.PixelDistance(vx, vy, d.X, d.Y);
                        if (d1 <= maxHopPx && d2 + 250 < curRem) q.Enqueue((vx, vy));
                    }
                }
            }
            else
            {
                double totalPx = PassMap.PixelDistance(hst.SeaEntryX, hst.SeaEntryY, d.X, d.Y);
                foreach (var v in _bs.Data.Texts.SupplyVillages)
                {
                    int vx = v.X + 16, vy = v.Y + 16;
                    double d1 = PassMap.PixelDistance(hst.SeaEntryX, hst.SeaEntryY, vx, vy);
                    double d2 = PassMap.PixelDistance(vx, vy, d.X, d.Y);
                    if (d2 + 400 < totalPx && d1 * 1.25 / pxPerDay + 2 <= sailable && d2 * 1.2 / pxPerDay + 2 <= sailable * 1.15)
                        return d;
                }
            }
        }
        StarveHolds++;
        // 沿續航安全航線找現有水糧到得了的最遠港（只排除敵獨佔與怒氣港，絕不排除開普敦／麻六甲等暫時黑名單樞紐；若全被怒氣封死再退回一般安全航線）。
        int hop = -1;
        IReadOnlyList<Uw4.Core.Sailing.SailRoute>? path = null;
        if (anchorTown >= 0 && anchorTown != here)
        {
            if (Phase41Flags.NoRapidKite)
                path = _bs.Data.Texts.SailRoutes.Path(here, anchorTown);
            else
            {
                path = Uw4.Bot.Nav.RouteDistance.SafePath(W, _bs.Data.Texts.SailRoutes, here, anchorTown, sailable * pxPerDay * 0.95, t => !_nav.IsHostileMonopoly(t) && !_nav.AngryBlocked(t));
                if (path is not { Count: > 0 })
                    path = Uw4.Bot.Nav.RouteDistance.SafePath(W, _bs.Data.Texts.SailRoutes, here, anchorTown, sailable * pxPerDay * 0.95, t => !_nav.IsHostileMonopoly(t));
            }
        }
        if (path is { Count: > 0 })
        {
            int cur = here;
            double acc = 0;
            foreach (var r in path)
            {
                int next = Uw4.Core.Sailing.SailRoutes.OtherEnd(r, cur);
                if (next < 0) break;
                acc += r.Length / pxPerDay + 1;
                if (acc * 1.5 + 1 > sailable) break;
                if (next < Uw4Constants.TOWN_COUNT && TownQueries.IsActive(W, next) && !_planner.Avoided(next) && (next == d.TownId || !_nav.IsHostileMonopoly(next))) hop = next;
                cur = next;
            }
            // Phase 4.1h：分段大洋橋（例如綠角→伯南布哥→卡恩內）：若安全航線多於一段、第一段比直達更短且水糧達 85% 以上，採用第一段當跨洋中繼站。
            if (hop < 0 && !Phase41Flags.NoRapidKite && path.Count > 1)
            {
                int first = Uw4.Core.Sailing.SailRoutes.OtherEnd(path[0], here);
                double firstNeed = path[0].Length / pxPerDay + 1;
                if (first >= 0 && first < Uw4Constants.TOWN_COUNT && TownQueries.IsActive(W, first) && !_planner.Avoided(first) && !_nav.IsHostileMonopoly(first)
                    && firstNeed < need - 1 && sailable >= firstNeed * 0.85)
                    hop = first;
            }
        }
        if (hop < 0)
        {
            double best = double.MaxValue;
            foreach (int t in _planner.KnownTowns())
            {
                if (t == here || _planner.Avoided(t) || _nav.IsHostileMonopoly(t)) continue;
                double dd = Uw4.Bot.Nav.RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, here, t) / pxPerDay + 1;
                // 中繼港要「更接近目的地」（海面目標優先用錨點港真實海路天數比，徹底消除蘇伊士陸橋跨洲誤導）。
                bool closer = anchorTown >= 0 ? _planner.Days(t, anchorTown) < _planner.Days(here, anchorTown)
                    : PassMap.PixelDistance(W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY, d.X, d.Y) + 100 < PassMap.PixelDistance(W.TownStatics[here].SeaEntryX, W.TownStatics[here].SeaEntryY, d.X, d.Y);
                if (dd * 1.5 + 1 <= sailable && dd < best && closer)
                {
                    best = dd;
                    hop = t;
                }
            }
        }
        string why = $"可航行 {sailable} 天＜去{(d.TownId is int x ? _bs.TownName(x) : $"({d.X},{d.Y})")}估計 {need:F1} 天×1.5＋1";
        if (hop >= 0)
        {
            if (_log.Count < 20000) _log.Add($"[防餓死] 第 {_bs.ElapsedDays} 天 {_bs.TownName(here)}：{why} → 改去 {_bs.TownName(hop)}");
            return SeaDestination.Town(W, hop, "防餓死中繼：" + d.Why);
        }
        // Phase 3.9 長程逆風：估計 > 18 天的長航段、水糧又不到估計 ×1.5＋1（Phase 3.8 華梅「卡恩內→聖多明尼加」可航行 45 天對估計 32 天照樣出發，
        // 頂風走了 46 天斷糧回標題）→ 先試「裁成精簡水手」（每 10 人每天吃 1 份水糧，少帶人就多撐幾天）；裁了還不夠，就改去現有水糧到得了、
        // 最接近目的地的已知港，並把目的港記一次失敗（兩次就 120 天內不選）。
        if (!Phase39Flags.NoLeanRetry && need > 12 && d.TownId is int)
        {
            if (LeanRetryHelps(need)) return d; // DepartMenu 會先裁水手再出港
        }
        // 改道只在「長航段、而且這段一年內已經因水糧不夠折返過」或「估計 30 天以上的大洋航段、水糧連估計九成都不到」時才做——第一版只看估計（航速打七折、很保守），
        // 把印度洋上 15～25 天的正常航段擋了 440 次，拉斐爾 4 種子必經 66→40。
        if (!Phase39Flags.NoDivert && need > 18 && d.TownId is int longT2 && (_nav.RecentTurnBacks(here, longT2, 365) >= 1 || (need > 30 && sailable < need * 0.9)))
        {
            int longT = longT2;
            int alt = -1;
            double bestToward = double.MaxValue;
            foreach (int t in _planner.KnownTowns())
            {
                if (t == here || _planner.Avoided(t)) continue;
                double dd = Uw4.Bot.Nav.RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, here, t) / pxPerDay + 1;
                double toward = _planner.Days(t, longT);
                if (dd * 1.5 + 1 <= sailable && dd <= 18 && toward < bestToward)
                {
                    bestToward = toward;
                    alt = t;
                }
            }
            if (alt >= 0)
            {
                LongLegHolds++;
                _planner.MarkFailed(longT);
                if (_log.Count < 20000) _log.Add($"[長程逆風] 第 {_bs.ElapsedDays} 天 {_bs.TownName(here)}：{why}（長航段）→ 不硬闖，改去到得了的 {_bs.TownName(alt)}（到 {_bs.TownName(longT)} 約 {bestToward:F0} 天），{_bs.TownName(longT)} 記失敗一次");
                return SeaDestination.Town(W, alt, "長程逆風中繼：" + d.Why);
            }
        }
        // Phase 3.7：可航行天數連（保守）估計的 65% 都不到（明顯到不了，不只是安全餘裕不夠）→ 不出發去送死，
        // 改去現有水糧到得了的任何已知港（就算不是順路）。Phase 3.7 試跑拉斯帕馬斯→聖約翰 45 天對估計 63 天出發，大西洋上斷糧回到標題；
        // 門檻不能更嚴：估計用的航速是長期均速的 7 成，92% 就攔會把去印度洋的必要航程全擋掉（8 局必經事件都停在 10/35）。
        if (sailable < need * 0.65)
        {
            int any = -1;
            double bestAny = double.MaxValue;
            foreach (int t in _planner.KnownTowns())
            {
                if (t == here || _planner.Avoided(t)) continue;
                double dd = Uw4.Bot.Nav.RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, here, t) / pxPerDay + 1;
                double toward = anchorTown >= 0 ? _planner.Days(t, anchorTown) : PassMap.PixelDistance(W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY, d.X, d.Y) / pxPerDay;
                if (dd * 1.3 + 1 <= sailable && toward < bestAny)
                {
                    bestAny = toward;
                    any = t;
                }
            }
            if (any >= 0)
            {
                if (_log.Count < 20000) _log.Add($"[防餓死] 第 {_bs.ElapsedDays} 天 {_bs.TownName(here)}：{why}，連估計都不夠（不出發送死）→ 改去到得了的 {_bs.TownName(any)}");
                return SeaDestination.Town(W, any, "防餓死中繼：" + d.Why);
            }
        }
        if (_log.Count < 20000) _log.Add($"[防餓死] 第 {_bs.ElapsedDays} 天 {_bs.TownName(here)}：{why}，附近也沒有夠近的港（水手 {_bs.PlayerShips.Sum(sh => (int)sh.SailorCount)}、物資容量 {R.Pier.SupplyCapacity()}），照原計畫但導航會緊急改道");
        return d;
    }

    // ───────────────────────── Phase 3.6：艦隊升級（汰換小船、主角換乘大船、換砲） ─────────────────────────

    private int _upgSellShipId = -1;
    private bool _upgSellTried;
    private bool _upgBuy;
    private int _upgBuyType = -1;
    private long _upgBuyMinPrice;
    private int _upgCaptainShip = -1;
    private bool _upgCaptainTried, _upgCaptainMenu, _upgCaptainPicked;
    private int _upgRemodelShip = -1;
    private int _upgCannon = -1;
    private bool _upgRemodelTried, _upgRemodelPicked, _upgCannonOpened;
    private long _lastUpgradeDay = -9999;
    private readonly Dictionary<int, long> _remodelTried = new();

    public int ShipUpgrades { get; private set; }
    public int CannonUpgrades { get; private set; }
    public List<string> UpgradeLog { get; } = new();

    /// <summary>主線刻意宣戰的勢力（不送停戰）。</summary>
    public Func<int, bool>? KeepWar { get; set; }

    /// <summary>Phase 3.7：主線想宣戰（擠市佔衝第一名）卻只差艦隊戰力：比照「有危險」提早換大船、換砲。</summary>
    public Func<bool>? WantPower { get; set; }

    /// <summary>Phase 3.8：主線準備主動海戰（攻港／獵艦）且資金 ≥ 50 萬：比照「有危險」汰換大船、換砲、帶足戰鬥水手（但保留 30 天續航）。</summary>
    public Func<bool>? CampaignPrep { get; set; }

    /// <summary>Phase 3.7：最近有沒有被強敵逼得撤退（BasePlayer 接海戰控制器）。</summary>
    public Func<bool>? Endangered { get; set; }

    /// <summary>升級時至少保留的錢（主線投資與週轉；交戰中 3 萬、平時 6 萬，Phase 3.6 是固定 10 萬）。</summary>
    private long UpgradeReserve => Math.Max(_upgradeReserve, SafetyReserve);

    private long _upgradeReserve = 60000;
    private long _upgradeSpare = long.MaxValue;

    /// <summary>和任何有本據地的勢力交戰中。</summary>
    public bool AtWarAny() => Enumerable.Range(0, Math.Min(24, W.Forces.Length)).Any(f => f != W.PlayerForceId && W.Forces[f].CapitalTownId != Uw4Constants.NO_TOWN
        && Uw4.Core.Rules.SchemeRules.State(W, W.PlayerForceId, f) == 2);

    private bool UpgradePending => _upgSellShipId >= 0 || _upgBuy || _upgRemodelShip >= 0 || StrongerThanFlagship() != null;

    private int SupplyRooms(int typeId) => _bs.Data.Texts.Facilities.BuildSpecs.FirstOrDefault(sp => sp.Id == typeId)?.DefaultCabins.Count(r => r == 9) ?? 0;

    private int Rowing(int typeId) => _bs.Data.Texts.Facilities.BuildSpecs.FirstOrDefault(sp => sp.Id == typeId)?.DefaultCabins.Count(r => r == 11) ?? 0;

    /// <summary>船型的基準價（新船價，未含物價修正）：當作「船有多大／多強」的代表值。</summary>
    private long TypePrice(int typeId)
    {
        Uw4.Core.Text.ShipBuildSpec? spec = _bs.Data.Texts.Facilities.BuildSpecs.FirstOrDefault(sp => sp.Id == typeId);
        if (spec == null) return 0;
        try { return R.Shipyard.NewShipBasePrice(spec); }
        catch { return 0; }
    }

    /// <summary>Phase 4.0 頂級大型船：大型西班牙方帆 6、戰列艦 15、北海大船 16..19、鐵甲船 33。</summary>
    internal static readonly HashSet<int> TopShipTypes = new() { 6, 15, 16, 17, 18, 19, 33 };

    /// <summary>船型的基本耐久（ship_types.json durability_hp，經 ShipRules.TypeOf）。</summary>
    private int TypeDurability(int typeId)
    {
        try { return R.Ships.TypeOf(new Ship { ShipTypeId = (byte)typeId }).DurabilityHp; }
        catch { return 0; }
    }

    /// <summary>艦隊裡比旗艦大很多（基準價 ≥ 1.5 倍）的船：主角換乘它當旗艦（船塢「任命艦長」選主角）。</summary>
    private int? StrongerThanFlagship()
    {
        var ids = _bs.PlayerFleet.ShipInstanceIds.Where(id => id != Uw4Constants.NO_SHIP).Select(id => (int)id).ToList();
        if (ids.Count < 2) return null;
        long flag = TypePrice(W.Ships[ids[0]].ShipTypeId);
        int best = -1;
        long bestP = (long)(flag * 1.5);
        foreach (int id in ids.Skip(1))
        {
            Ship sh = W.Ships[id];
            if (sh.SailorCount == 0) continue;
            long pr = TypePrice(sh.ShipTypeId);
            // Phase 4.0：頂級大船（耐久比旗艦高 15 以上、不比旗艦便宜）也換乘——旗艦沉＝GameOver，耐久最高的船當旗艦。
            // Phase 4.1：門檻 +15 → +8（大型西班牙方帆 80 對旗艦巨型阿拉伯船 70 也要換乘，否則舊旗艦永遠汰換不掉）；頂級船不看價格。
            int durGap = Phase41Flags.NoFleet ? 15 : 8;
            bool topSh = !Phase41Flags.NoFleet && TopShipTypes.Contains(sh.ShipTypeId);
            if (!Phase40Flags.NoTopShip && best < 0 && (pr >= flag || topSh) && TypeDurability(sh.ShipTypeId) >= TypeDurability(W.Ships[ids[0]].ShipTypeId) + durGap && (pr <= bestP || topSh))
            {
                best = id;
                continue;
            }
            if (pr > bestP)
            {
                bestP = pr;
                best = id;
            }
        }
        return best >= 0 ? best : null;
    }

    /// <summary>
    /// Phase 3.6 艦隊升級（資金充裕 &gt; 30 萬後）：本港造船廠能造的最大船，基準價是我方最小船的 1.8 倍以上 → 汰換（艦隊滿 5 艘先賣最小的非旗艦）；
    /// 艦隊裡有比旗艦大很多的船 → 主角換乘；有砲台的船大砲不是本港可裝最好的 → 改造換砲。45 天內只規劃一次。
    /// </summary>
    private void PlanFleetUpgrade(int town)
    {
        _upgSellShipId = -1;
        _upgBuy = false;
        _upgBuyType = -1;
        _upgBuyMinPrice = 0;
        _upgSellTried = _upgCaptainTried = _upgCaptainMenu = _upgCaptainPicked = false;
        _upgRemodelShip = -1;
        _upgCannon = -1;
        _upgRemodelTried = _upgRemodelPicked = _upgCannonOpened = false;
        _upgCaptainShip = -1;
        // Phase 3.7：有危險時提早換大船（Phase 3.6 四位主角 700～2100 天艦隊戰力仍只有 95～1000，被 1700～4700 的艦隊擊沉）：
        // 和人交戰中 8 萬、一年內被 ≥1.5 倍的艦隊逼得撤退過 15 萬就開始汰換（週轉金只留 3／6 萬）；
        // 沒有危險照舊 40 萬——實測拉斐爾（沒被追殺）15 萬就換船會把跑商本錢換成船，資金成長只剩四分之一（ablation：430 萬 vs 50 萬）。
        bool atWar = AtWarAny();
        // 「想宣戰但戰力不夠」只在 30 萬以上才提早換船：拉斐爾第 693 天為此用 17 萬換了大型方帆船，逆風南下開普敦再也過不去（0 次靠港）。
        bool danger = atWar || Endangered?.Invoke() == true || (WantPower?.Invoke() == true && _bs.Gold >= 300000) || CampaignPrep?.Invoke() == true;
        _upgradeReserve = atWar ? 60000 : danger ? 80000 : 100000;
        // Phase 4.1：存款 ≥ 100 萬時解除 45 天冷卻；方案 B（開局買 #25）在存款 ≥ 24 萬後若艦隊仍有中型船（SizeClass <= 1），
        // 也解除 45 天冷卻立即無縫換成大型船（#26/#29），確保進東南亞打仗前已全換大船吃滿 PlanWarRefit！
        bool rich41 = !Phase41Flags.NoFleet && _bs.Gold >= 1000000;
        bool schemeBSwap = PreferSchemeBOpening && _bs.Gold >= 240000 && _bs.PlayerShips.Skip(1).Any(sh => R.Ships.SizeClass(sh) <= 1);
        long upgFloor = atWar ? 80000 : danger ? 150000 : (schemeBSwap ? 240000 : 400000);
        if (!FacilityOpen(town, FacilityShipyard) || _bs.Gold < upgFloor || (_bs.ElapsedDays - _lastUpgradeDay < 45 && !rich41 && !schemeBSwap)) return;
        try
        {
            RuleBook r = R;
            // 早期升級最多動用一半存款（Phase 3.7：15 萬就換大船，但不把跑商本錢一次花光）。
            long spare = Math.Min(_bs.Gold - UpgradeReserve, _bs.Gold >= 400000 ? long.MaxValue : _bs.Gold * (atWar ? 6 : 5) / 10);
            _upgradeSpare = spare;
            var choices = r.Shipyard.StandardShipChoices(town).Where(c => c.Enabled && c.Price <= spare && Rowing(c.ShipTypeId) <= 1).ToList();
            var ids = _bs.PlayerFleet.ShipInstanceIds.Where(id => id != Uw4Constants.NO_SHIP).Select(id => (int)id).ToList();
            // Phase 4.1b 頂級戰艦全面換裝（無價差枷鎖）：存款 ≥ 120 萬（有危險 ≥ 80 萬）時，本港可造耐久最高的頂級船
            //（戰列艦 90、北海大船 85、大型西班牙方帆 80、鐵甲船 100）只要比艦隊裡最弱的僚艦耐久高 8 以上就汰換——
            // 門檻從第一版的 50/80 萬提高到 80/120 萬，保護早期跑商與組地方艦隊的本錢。
            bool topRich = !Phase41Flags.NoFleet && _bs.Gold >= (danger ? 800000 : 1200000);
            ShipChoice? top41 = topRich ? choices.Where(c => TopShipTypes.Contains(c.ShipTypeId)).OrderByDescending(c => TypeDurability(c.ShipTypeId)).ThenBy(c => c.Price).FirstOrDefault() : null;
            if (top41 != null && ids.Count > 0)
            {
                int topDur = TypeDurability(top41.ShipTypeId);
                _upgBuyType = top41.ShipTypeId;
                if (ids.Count < 5)
                {
                    _upgBuy = true;
                    _wantShip = true;
                    _bs.P41.Add("fleet.topbuy");
                }
                else
                {
                    int victim = ids.Skip(1).OrderBy(id => TypeDurability(W.Ships[id].ShipTypeId)).ThenBy(id => TypePrice(W.Ships[id].ShipTypeId)).First();
                    if (TypeDurability(W.Ships[victim].ShipTypeId) + 8 <= topDur)
                    {
                        _upgSellShipId = victim;
                        _upgBuy = true;
                        _upgBuyMinPrice = top41.Price;
                        _bs.P41.Add("fleet.topswap");
                        if (_log.Count < 20000) _log.Add($"[頂級戰艦] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)}：{_bs.Data.Texts.ShipDisplayName(W, victim)}（耐久 {TypeDurability(W.Ships[victim].ShipTypeId)}）→ {top41.Name}（耐久 {topDur}、{top41.Price:N0} 金）");
                    }
                }
            }
            if (!_upgBuy) _upgBuyType = -1;
            if (!_upgBuy && choices.Count > 0 && ids.Count > 0)
            {
                ShipChoice best = choices.OrderByDescending(c => TypePrice(c.ShipTypeId)).First();
                long bestP = TypePrice(best.ShipTypeId);
                long weakest = ids.Min(id => TypePrice(W.Ships[id].ShipTypeId));
                // Phase 4.0：頂級大型船（戰列艦、大型西班牙方帆、北海大船、鐵甲船）在資金充裕時放寬到 1.15 倍、而且耐久要比被換掉的船高——
                // Phase 3.9 的 1.8 倍讓艦隊永遠停在寬身船（戰列艦價格不到它的 1.8 倍），戰力上限鎖死。
                bool top = !Phase40Flags.NoTopShip && TopShipTypes.Contains(best.ShipTypeId) && _bs.Gold >= (danger ? 500000 : 800000);
                double mult = top ? 1.15 : 1.8;
                int bestDur = TypeDurability(best.ShipTypeId);
                if (top && ids.All(id => TypeDurability(W.Ships[id].ShipTypeId) >= bestDur)) top = false;
                if (!top) mult = 1.8;
                if (bestP >= weakest * mult && bestP >= 20000)
                {
                    if (ids.Count < 5)
                    {
                        _upgBuy = true;
                        _wantShip = true;
                    }
                    else
                    {
                        int victim = top ? ids.Skip(1).OrderBy(id => TypeDurability(W.Ships[id].ShipTypeId)).ThenBy(id => TypePrice(W.Ships[id].ShipTypeId)).First()
                            : ids.Skip(1).OrderBy(id => TypePrice(W.Ships[id].ShipTypeId)).First();
                        if (bestP >= TypePrice(W.Ships[victim].ShipTypeId) * mult && (!top || TypeDurability(W.Ships[victim].ShipTypeId) < bestDur))
                        {
                            _upgSellShipId = victim;
                            _upgBuy = true;
                            _upgBuyMinPrice = best.Price;
                        }
                    }
                }
            }
            int cannons = r.Shipyard.AvailableCannonTypesCount(W.Towns[town].MilitaryDev);
            long cannonGoldGate = cannons > 5 ? 200000 : (atWar ? 120000 : danger ? 200000 : 450000);
            if (cannons > 0 && _bs.Gold >= cannonGoldGate)
            {
                int bestCannon = cannons - 1;
                foreach (int id in ids)
                {
                    Ship sh = W.Ships[id];
                    if (sh.CannonId < bestCannon && sh.RoomTypes.Contains((byte)8) && !(_remodelTried.TryGetValue(id, out long rd) && _bs.ElapsedDays - rd < 365))
                    {
                        _remodelTried[id] = _bs.ElapsedDays;
                        _upgRemodelShip = id;
                        _upgCannon = bestCannon;
                        break;
                    }
                }
            }
            if (_upgBuy || _upgRemodelShip >= 0) _lastUpgradeDay = _bs.ElapsedDays;
            if ((_upgBuy || _upgRemodelShip >= 0) && _log.Count < 20000)
                _log.Add($"[艦隊升級] {_bs.TownName(town)} 規劃：{(_upgBuy ? $"買大船{(_upgSellShipId >= 0 ? $"（先賣 {_bs.Data.Texts.ShipDisplayName(W, _upgSellShipId)}）" : "")}" : "")}{(_upgRemodelShip >= 0 ? $" 換砲 #{_upgCannon}" : "")}（金 {_bs.Gold:N0}）");
        }
        catch (Exception ex)
        {
            if (_log.Count < 20000) _log.Add($"[艦隊升級] 規劃例外：{ex.Message}");
        }
    }

    private int _truceTarget = -1;
    private bool _letterSent;
    private int _letterKind = -1;
    private int _letterTarget = -1;
    private bool _letterSending;

    public int LettersSent { get; private set; }

    /// <summary>每種文書寄出次數（0 親善…3 停戰、4 宣戰布告、5 威壓）。</summary>
    public int[] LetterCounts { get; } = new int[6];

    /// <summary>文書寄出紀錄（報告用）。</summary>
    public List<string> LetterLog { get; } = new();

    private static int IndexOf(IReadOnlyList<int> ids, int v)
    {
        for (int i = 0; i < ids.Count; i++) if (ids[i] == v) return i;
        return -1;
    }

    /// <summary>用 Core 的規則預檢：本港公會能寄種類 kind 的文書給 target 嗎（可發送交涉文書、選單有這種、對象在清單上、計謀格有空）。</summary>
    public bool LetterPossible(int town, int kind, int target)
    {
        try
        {
            RuleBook r = R;
            if (!FacilityOpen(town, 5) || !r.Guild.DiplomacyEnabled(town) || r.Schemes.FreePlayerSlot() < 0) return false;
            return r.Schemes.LetterMenu(town).Contains(kind) && r.Schemes.LetterTargets(kind, town).Contains(target);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>目前任務要寄的文書（種類, 對象）；沒有回 null。</summary>
    private (int Kind, int Target)? LetterWanted(PortTask? task)
    {
        if (task == PortTask.Letter && _truceTarget >= 0) return (3, _truceTarget);
        if (task == PortTask.Quest && _questStep is { Kind: QuestStepKind.Letter, ItemId: int k } qs) return (k, qs.Amount);
        return null;
    }

    private void LetterDone(bool sent)
    {
        _letterSent = true;
        if (_letterKind < 0)
        {
            _letterSending = false;
            return;
        }
        if (_letterKind == 3 || _current == PortTask.Letter) _lastTruceDay = _bs.ElapsedDays;
        string name = _letterTarget >= 0 ? _bs.Data.Texts.ForceDisplayName(W, _letterTarget) : "?";
        string kindName = Uw4.Core.Rules.SchemeRules.LetterNames[_letterKind];
        if (sent)
        {
            _letterSending = true;
            LettersSent++;
            LetterCounts[_letterKind]++;
            if (_letterKind == 3) Truces++;
            string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 同業公會寄「{kindName}」給 {name}#{_letterTarget}（戰力 {_nav.MyPower():F0}、金 {_bs.Gold:N0}）";
            if (LetterLog.Count < 300) LetterLog.Add(line);
            if (_log.Count < 20000) _log.Add("[外交] " + line);
        }
        else
        {
            _letterSending = false;
            if (_log.Count < 20000) _log.Add($"[外交] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)}「{kindName}」給 {name} 寄不出（選單或對象清單沒有），離開");
        }
        LetterAttempted?.Invoke(_letterKind, _letterTarget, sent);
        _letterKind = -1;
    }

    /// <summary>文書寄出（或確定寄不出）時通知主線（種類, 對象, 是否寄出）。</summary>
    public Action<int, int, bool>? LetterAttempted { get; set; }
    private long _lastTruceDay = -9999;
    private long _lastWarLogDay = -9999;

    public int Truces { get; private set; }

    /// <summary>
    /// 停戰對象（Phase 3.5）：和玩家交戰中、還存在的勢力（船多的優先；華梅開局就和來島家交戰，被追殺到戰敗）。
    /// 錢要夠文書費（1000）＋週轉金，60 天內只試一次（文書是排進計謀欄、月底才結算）。沒有就回 -1。
    /// </summary>
    private int TruceTarget()
    {
        if (_bs.ElapsedDays - _lastTruceDay < 60 || _bs.Gold < 6000) return -1;
        int me = W.PlayerForceId;
        double my = Math.Max(1, _nav.MyPower());
        int best = -1;
        double bestPower = 0;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
        {
            if (f == me || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN) continue;
            int lo = Math.Min(me, f), hi = Math.Max(me, f);
            if (hi >= W.Forces[lo].DiplomaticStates.Length || W.Forces[lo].DiplomaticStates[hi] != 2) continue;
            if (KeepWar?.Invoke(f) == true) continue; // 主線刻意宣戰（擠市佔滅勢力）的對象：不求和
            // 在港裡看不到電腦艦隊的戰力（MobileShips 只有視野內的艦隊才有值），改用「船數」估：交戰中就送停戰，船多的優先。
            int ships = 0;
            foreach (Fleet fl in W.Fleets)
            {
                // Phase 4.0：Fleet.ForceId 不可信（Core 由司令推算勢力），改用 FleetForceOf。
                int flForce = Phase40Flags.NoForceFix ? fl.ForceId : _nav.War.FleetForceOf(fl);
                if (flForce != f || (fl.NavigationFlags & 1) != 0) continue;
                ships += fl.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP);
            }
            if (_log.Count < 20000 && _bs.ElapsedDays - _lastWarLogDay >= 30)
            {
                _lastWarLogDay = _bs.ElapsedDays;
                _log.Add($"[外交] 與 {_bs.Data.Texts.ForceDisplayName(W, f)} 交戰中：對方船 {ships} 艘、我方戰力 {my:F0}");
            }
            if (ships > bestPower)
            {
                bestPower = ships;
                best = f;
            }
        }
        return best;
    }

    /// <summary>玩家勢力的人數（有人入隊／離隊就重新檢查甲板）。</summary>
    private int CompanionCount() => W.Persons.Take(Uw4Constants.NO_PERSON).Count(x => x.ForceId == W.PlayerForceId);

    private readonly HashSet<int> _deckTried = new();

    // ───────────────────────── 交易視窗 ─────────────────────────

    private void ResetTradeSession()
    {
        _tradeShip = 0;
        _tradeConfirmSent = false;
        _tradeDone = false;
        _pendingMargin = 0;
        _tradeSkipped.Clear();
        _cargoBought = 0;
        _keptThisSession.Clear();
    }

    public bool TradeStep(PendingInput p)
    {
        TradingViewState? tv = _bs.Session.Screen.Trading;
        if (tv == null) return _ui.Escape();
        if (_tradeConfirmSent)
        {
            // 結算後還留在視窗（896 或被拒）：放棄這一輪，避免來回。
            _tradeDone = true;
            return _ui.Do(new CancelTrade());
        }
        bool selling = _current == PortTask.TradeSell;
        var ships = tv.Ships.Where(s => s.HasShip).Select(s => s.ShipSlot).ToList();
        if (_current == PortTask.Quest && _questStep is { Kind: QuestStepKind.BuyCargo, ItemId: int qc } qb) return QuestBuyCargo(tv, ships, qc, qb.Amount);
        if (selling)
        {
            while (_tradeShip < ships.Count)
            {
                int slot = ships[_tradeShip];
                if (tv.SelectedShipSlot != slot) return _ui.Do(new SelectShip(slot));
                foreach (CargoView c in tv.CargoSlots)
                {
                    if (!c.IsRoom || c.CommodityId is not int cid || c.IsNewPurchase || _tradeSkipped.Contains((slot, c.CargoSlot))) continue;
                    if (KeepSlots?.Invoke(cid) is int keep && keep > _keptThisSession.GetValueOrDefault(cid))
                    {
                        _keptThisSession[cid] = _keptThisSession.GetValueOrDefault(cid) + 1;
                        // Phase 3.6：主線腳本分支要貨艙裝著的商品（例：E321 要商品 63）：跑商不賣。
                        _tradeSkipped.Add((slot, c.CargoSlot));
                        continue;
                    }
                    uint price = c.UnitPrice ?? 0;
                    int cost = c.CostPrice ?? 0;
                    bool dest = _plannedSellTown == Town;
                    if (_planner.ShouldSellHere(Town, cid, c.Grade ?? 1, cost, price, dest, _legsHeld))
                    {
                        _pendingMargin += (long)price - cost;
                        return _ui.Do(new MoveCargoToSell(slot, c.CargoSlot), $"賣 {c.Name}");
                    }
                    _tradeSkipped.Add((slot, c.CargoSlot));
                }
                _tradeShip++;
            }
            return Settle(tv);
        }

        // 買：照規劃的商品（目的港預估賣價）買，單價（含雙倍價）仍有賺頭、錢在預算內才買；一艘滿了換下一艘。
        IReadOnlyDictionary<int, uint> want = _plan?.BuyHere ?? new Dictionary<int, uint>();
        long budget = _planner.TradeBudget() - tv.TotalExpense;
        OfferView? offer = tv.Offers
            .Where(o => o.Remaining > 0 && want.TryGetValue(o.CommodityId, out uint sell) && sell > o.Price * 1.08 + 20 && o.Price <= budget)
            .OrderByDescending(o => (double)want[o.CommodityId] - o.Price)
            .FirstOrDefault();
        if (offer != null)
        {
            while (_tradeShip < ships.Count)
            {
                int slot = ships[_tradeShip];
                if (tv.SelectedShipSlot != slot) return _ui.Do(new SelectShip(slot));
                bool free = tv.CargoSlots.Any(c => c.IsRoom && c.CommodityId == null);
                if (free) return _ui.Do(new BuySpecialty(offer.OfferRow), $"買 {offer.Name}");
                _tradeShip++;
            }
        }
        return Settle(tv);
    }

    private int _cargoBought;

    /// <summary>主線要留在貨艙的商品格數（商品 → 格數；只留這麼多格，其餘照常賣）；null＝沒有主線玩家。</summary>
    public Func<int, int>? KeepSlots { get; set; }

    private readonly Dictionary<int, int> _keptThisSession = new();

    /// <summary>主線：買進商品 cid 直到貨艙有 need 格（各船依序找空貨艙格）。沒有空格或本港不賣就結算離開（下次靠港再試）。</summary>
    private bool QuestBuyCargo(TradingViewState tv, List<int> ships, int cid, int need)
    {
        int have = _planner.HeldCargo().Count(h => h.Cid == cid) + _cargoBought;
        OfferView? offer = tv.Offers.FirstOrDefault(o => o.CommodityId == cid && o.Remaining > 0 && o.Price <= Math.Max(0, _bs.Gold - 3000));
        if (have < need && offer != null)
        {
            while (_tradeShip < ships.Count)
            {
                int slot = ships[_tradeShip];
                if (tv.SelectedShipSlot != slot) return _ui.Do(new SelectShip(slot));
                if (tv.CargoSlots.Any(c => c.IsRoom && c.CommodityId == null))
                {
                    _cargoBought++;
                    QuestCargoBuys++;
                    if (_log.Count < 20000) _log.Add($"[主線] {_bs.TownName(Town)} 買進主線要的商品 {offer.Name}#{cid}（{have + 1}/{need} 格）");
                    return _ui.Do(new BuySpecialty(offer.OfferRow), $"主線買 {offer.Name}");
                }
                _tradeShip++;
            }
            if (_log.Count < 20000) _log.Add($"[主線] {_bs.TownName(Town)} 要買商品 #{cid} 但沒有空貨艙格（已有 {have}/{need}）");
        }
        else if (have < need && _log.Count < 20000) _log.Add($"[主線] {_bs.TownName(Town)} 交易所沒有賣商品 #{cid}（或錢不夠）");
        _cargoBought = 0;
        return Settle(tv);
    }

    public int QuestCargoBuys { get; private set; }

    private bool Settle(TradingViewState tv)
    {
        if (tv.TotalIncome == 0 && tv.TotalExpense == 0)
        {
            _tradeDone = true;
            return _ui.Do(new CancelTrade());
        }
        _tradeConfirmSent = true;
        _bs.TradeIncome += tv.TotalIncome;
        _bs.TradeExpense += tv.TotalExpense;
        _bs.TradeMargin += _pendingMargin;
        if (tv.TotalIncome > 0) _bs.TradesSettled++;
        if (tv.TotalExpense > 0) _plannedSellTown = _plan?.Destination?.TownId;
        if (_current == PortTask.TradeSell && tv.TotalIncome > 0 && _planner.HeldCargo().Count == tv.CargoSlots.Count(c => c.CommodityId != null)) { }
        if (_log.Count < 20000) _log.Add($"[交易] {_bs.TownName(Town)} {(_current == PortTask.TradeSell ? "賣" : "買")}：收入 {tv.TotalIncome}、支出 {tv.TotalExpense}、毛利 {_pendingMargin}");
        _pendingMargin = 0;
        return _ui.Do(new ConfirmTrade());
    }

    // ───────────────────────── 是／否 ─────────────────────────

    // KeepWar applies to incoming offers too. Resolve the displayed sender exactly as Core did.
    internal static bool? IncomingTrucePolicy(BotSession session, YesNoAsk ask, Func<int, bool>? keepWar)
    {
        if (ask.MsgId != 382 || keepWar == null) return null;
        var w = session.World;
        var texts = session.Data.Texts;
        string template = texts.TemplateOrPlaceholder(382);
        int sender = -1;
        for (int f = 0; f < Math.Min(24, w.Forces.Length); f++)
        {
            if (f == w.PlayerForceId || Uw4.Core.Rules.SchemeRules.State(w, w.PlayerForceId, f) != 2) continue;
            string name = texts.ForceDisplayName(w, f);
            if (string.IsNullOrEmpty(name)) continue;
            if (ask.Text != Uw4.Core.Text.MessageFormatter.Format(template, new[] { name })) continue;
            if (sender >= 0) return null; // Identical names: no defensible sender match.
            sender = f;
        }
        return sender >= 0 && keepWar(sender) ? false : null;
    }

    public bool? Decide(YesNoAsk a)
    {
        if (IncomingTrucePolicy(_bs, a, KeepWar) is bool truce) return truce;
        if (RefitYesNo(a) is bool rf) return rf;
        if (EquipYesNo(a) is bool eqa) return eqa;
        if (_recallFid >= 0 && _recallStage >= 2 && a.MsgId == 278) return true; // Phase 4.1：解散地方艦隊確認（召回主線同伴）
        // Phase 4.0：地方艦隊組成（272 這個人當提督嗎、「這樣可以嗎？」）答是；月底地方艦隊報告（99）答否——錢照樣入帳，跳過報告對話。
        if (_proxyStage is >= 1 and <= 5 && (a.MsgId == 272 || a.Has("這樣可以嗎"))) return true;
        if (a.MsgId == 99 && !Phase40Flags.P40Off) return false;
        switch (a.MsgId)
        {
            case 54 or 958 or 951 or 957 or 961: return true; // 補給
            case 962: return false; // 不改比例
            case 947 or 945: return ParseNumber(a.Text) is not long cost || _bs.Gold >= cost; // 修船
            case 257: return true; // 買船（只有我們自己按了購買才會出現）
            case 310: return true; // 船名
            case 1387 or 1390: return true; // 住宿
            case 64 or 991 when _questStep is { Kind: QuestStepKind.Drink } && _current == PortTask.Quest: return true; // 主線：女侍再喝一杯、送心願禮物
            case 64 or 991: return false;
        }
        if (_current == PortTask.Letter && a.Has("停戰")) return true;
        // 交涉文書確認（1304..「給%s送去%s的文書嗎？」、威壓指數低的警告 1332..）：寄之前已用 Core 預檢過，一律答是。
        if (_current == PortTask.Quest && _questStep?.Kind == QuestStepKind.Rumor
            && (a.MsgId is >= 1121 and <= 1128 or >= 1188 and <= 1195)) return true;
        if (_letterSending) return true;
        if (_upgCaptainShip >= 0 && a.MsgId == 265) return true; // 換旗艦確認
        if (a.Has("再募集嗎"))
        {
            _recruitRounds--;
            return _recruitRounds > 0;
        }
        if (a.Has("募集水手")) return _recruitRounds > 0;
        if (a.BaseScreen == ScreenId.TradingView) return true; // 交易結算確認
        return null;
    }

    private static long? ParseNumber(string text)
    {
        // 全形數字先轉半形
        var norm = new string(text.Select(ch => ch is >= '０' and <= '９' ? (char)('0' + (ch - '０')) : ch).ToArray());
        Match m = Regex.Match(norm, "[0-9]+");
        return m.Success && long.TryParse(m.Value, out long v) ? v : null;
    }

    /// <summary>出港後重設（下一次靠港重新建任務）。</summary>
    public void OnDeparted()
    {
        _current = null;
        _entered = false;
        _recruitPlanned = false;
    }
}
