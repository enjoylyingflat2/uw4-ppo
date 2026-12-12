using Uw4.Bot.Graph;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Quest;

/// <summary>卡關前緣快照（連續 180 天沒有主線進展時記一次）。</summary>
public sealed record FrontierDump(long Day, int Step, string Text);

/// <summary>
/// L3 主線玩家：把 L2 雷達（<see cref="LiveEventRadar"/>）的葉子子目標排成 HTN 目標，插在 <see cref="BasePlayer"/> 的目標最前面。
/// 安全底線（防餓死、修船、募兵、清疲勞、破產賣船）仍由 PortManager／SeaNavigator 的固定流程先做；錢不夠就讓給跑商。
/// 每次靠港順手觸發本港就緒的主線事件（EventsAtFacility 預檢）；某個葉子去了沒用就冷卻並記下原因，改追別的分支。
/// 七位主角同一套程式，劇情知識全部來自事件依賴圖與 Core 的即時狀態。
/// </summary>
public sealed partial class QuestPlayer : ITacticalGoal
{
    private readonly BotSession _bs;
    private readonly int _hero;

    private readonly Dictionary<string, long> _cooldown = new();
    private readonly Dictionary<string, int> _failures = new();
    private RadarResult? _cached;
    private string _cacheKey = "";
    private QuestLeaf? _active;
    private int _activeTown = -1;
    private int _activeArrival = -1;
    private int _searchTries;
    private (int X, int Y)? _searchSpot;
    private long _lastProgressDay;
    private string _lastProgressSig = "";
    private int _lastHeldSig;
    private long _lastDumpDay = -1;
    private long _lastDay = -1;
    private int _replanCountdown;

    public QuestPlayer(GameKnowledge k, BotSession bs, int hero, int seed)
    {
        _bs = bs;
        _hero = hero;
        Base = new BasePlayer(bs, hero, seed);
        Radar = new LiveEventRadar(k, bs, hero);
        Influence = new InfluencePlanner(bs);
        Base.Goals.Insert(0, this);
        Base.Port.QuestSteps = PortSteps;
        Base.OceanOverride = Ocean;
        Base.EventChoice = ChooseEventOption;
        Base.StepHook = Step;
        Base.Navigator.WantVillageDock = WantVillage;
        Base.Port.KeepSlots = cid => Math.Max(SafeScan()?.KeepCargo.GetValueOrDefault(cid) ?? 0, _protBootKeep?.GetValueOrDefault(cid) ?? 0);
        Base.Port.LetterAttempted = OnLetter;
        Base.Port.WantPower = () => _powerShortDay >= 0 && _bs.ElapsedDays - _powerShortDay <= 90;
        // Phase 3.8：最近 120 天有「要靠海戰破局」的需求（獨佔港、第一名空額不足）且存款 ≥ 50 萬 → 港內比照「有危險」汰換大船、換砲、帶足戰鬥水手。
        Base.Port.CampaignPrep = () => _bs.ElapsedDays - _campaignWantDay <= 120 && _bs.Gold >= 500000;
        // Phase 3.9：主線一年內要靠海戰破局（或宣戰只差戰力）且存款 ≥ 100 萬 → 戰艦改造（砲台、兵員室、裝甲、最佳大砲）。
        // Phase 4.0：存款門檻交給 PortManager（戰艦配置 60～80 萬；3.9 固定 100 萬）。
        Base.Port.WarRefitWanted = () => _bs.Gold >= (Phase40Flags.NoWarRefit ? 1000000 : 600000) && (_bs.ElapsedDays - _campaignWantDay <= 365 || (_powerShortDay >= 0 && _bs.ElapsedDays - _powerShortDay <= 180));
        // Phase 3.9：決戰形態——作戰中、或主攻海域（作戰目標勢力的港）5 天內且 60 天內有作戰需求、存款 ≥ 30 萬 → 就地募滿戰鬥水手。
        Base.Port.WarForm = WarFormNow;
        // Phase 3.8：城市怒氣的港只在主線刻意要在那裡投資、付得起解怒費時才靠（BasePlayer 預設一律不靠）。
        Base.Navigator.AllowAngryDock = AngryDockOk;
        // 刻意宣戰或正在擠它市佔（P0-1 路線）的交戰對象不求和——但艦隊戰力不到 1200（打不過、會被追殺）時保命優先，照常送停戰。
        // Phase 4.0 防自我破壞停戰：刻意宣戰的對象，只要我方戰力仍 ≥ 它最強艦隊的 0.85 倍就絕不送停戰（3.9 拉斐爾種子 7 戰力 782 < 900 就對剛宣戰的西魯韋拉停戰，又再宣戰）。
        Base.Port.KeepWar = f =>
        {
            if (W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN) return false;
            double myStrat = Phase42Flags.NoRapid42 ? Nav.MyPower() : Nav.War.StrategicPower(f);
            double foe = StrongestFleet(f);
            bool rapidKite = !Phase44Flags.NoTruce44 && Nav.War.RapidGunShips() >= 3 && !Nav.War.ForceHasDangerousLongRange(f)
                && _bs.PlayerShips.FirstOrDefault() is Ship flag && flag.CannonId == 5 && flag.RoomTypes.Count(r => r == 8) >= 3;
            bool squeezedRecently = _lastSqueeze.TryGetValue(f, out long sq) && _bs.ElapsedDays - sq < 120;
            bool trappedWeak = !Phase44Flags.NoTruce44 && !rapidKite && Base.Port.ActiveProxyFleets() == 0 && _bs.Gold < 500000
                && (!_lastSqueeze.TryGetValue(f, out long sq2) || _bs.ElapsedDays - sq2 >= 365) && Nav.MyPower() < foe * 1.4;
            if ((_intentWar.Contains(f) || squeezedRecently) && !trappedWeak
                && (myStrat >= WarPowerNeed || (!Phase40Flags.NoTruceGuard && myStrat >= foe * 0.85 && CountTruceBlock())))
                return true;
            if (!Phase41Flags.NoWarCap && WarTarget(f))
            {
                // Phase 4.4b（通用）：只在「0 地方艦隊」的經濟困境且尚未取得連射砲 #5 風箏壓制時放寬停戰止血，
                // 避免像伍丁 S6 擋 900 次停戰、撤 720 次且始終組不出地方艦隊；已有 ≥ 1 支地方艦隊時維持 Phase 4.3 門檻（1.05x）不傷攻勢。
                if (!Phase44Flags.NoTruce44 && !rapidKite && Base.Port.ActiveProxyFleets() == 0)
                {
                    if (_bs.Gold < 600000 && !_intentWar.Contains(f)) return false;
                    if (_bs.ElapsedDays >= 2000) return Nav.MyPower() >= foe * 1.65 && CountTruceBlock41();
                }
                return myStrat >= foe * 1.05 && CountTruceBlock41();
            }
            return false;
        };
        Base.Port.EndgameRush = () => !Phase44Flags.NoRush44 && EndgameRush;
        // Phase 4.1：地方艦隊不抽主線保留同伴、目標港偏好主線缺勢力值的大海域。
        Base.Port.ProtectedCompanions = ProtectedCompanions;
        Base.Port.MinFleetCargoSlots = () => Radar.MaxNeededCargoSlots();
        Base.Port.ProxyWantRegions = () => SafeScan() is RadarResult pr ? pr.Leaves.Where(l => l.Kind == LeafKind.GainShare && l.Region is int).Select(l => l.Region!.Value).ToHashSet() : new HashSet<int>();
        StartAliveForces = AliveForces();
        StartProtectedBits = ProtectedBits();
        _aliveLast = new HashSet<int>(StartAliveForces);
        _protLast = new Dictionary<int, uint>(StartProtectedBits);
    }

    private RadarResult? SafeScan()
    {
        try { return Scan(); }
        catch { return null; }
    }

    public BasePlayer Base { get; }
    public LiveEventRadar Radar { get; }
    public InfluencePlanner Influence { get; }

    /// <summary>衝勢力值時保留的週轉金（跑商本錢＋補給修船）。</summary>
    // （Phase 3.7 試過提高到 5 萬＋1.2 萬×船，拉斐爾 4 個種子的主線推進反而變差，維持原值。）
    // Phase 3.8：再與 PortManager.SafetyReserve（募滿必要水手＋滿載補給 ×3）取大。
    private long InfluenceReserve => Math.Max(30000 + 6000L * _bs.ShipCount, Base.Port.SafetyReserve);

    private long InfluenceBudget => Math.Max(0, (long)_bs.Gold - InfluenceReserve);

    /// <summary>Phase 3.7：主攻海域衝勢力值的預算——存款 &gt; 30 萬時可花資金的 80%，否則照一般預算。</summary>
    private long ConcentratedBudget => _bs.Gold > 300000 ? Math.Min(InfluenceBudget, (long)(Spendable * 0.8)) : InfluenceBudget;

    /// <summary>大海域勢力值葉子還差多少（第一名條件＝贏過最高的他方 50 點）。</summary>
    private int InfluenceNeed(QuestLeaf leaf)
    {
        if (leaf.Region is not int region) return 0;
        int target = leaf.FirstPlace ? Influence.BestOther(region) + 50 : leaf.TargetInfluence;
        return target - Influence.Current(region);
    }

    public int InfluenceInvestActions { get; private set; }
    public string Name => "Quest";

    public List<string> Log => Base.Log;

    /// <summary>為何沒觸發／冷卻的診斷（報告用）。</summary>
    public List<string> Diagnostics { get; } = new();

    public List<FrontierDump> Frontiers { get; } = new();

    /// <summary>最近一次（每 30 天）的前緣快照：局末回到標題時 Core 已清空事件狀態，就用這份。</summary>
    public string LastFrontier { get; private set; } = "";

    public bool EndingReached { get; private set; }
    public long EndingDay { get; private set; } = -1;

    public Dictionary<LeafKind, int> LeafChosen { get; } = new();
    public int SeaSearches { get; private set; }
    public int SeaSearchHits { get; private set; }
    public string CurrentGoal { get; private set; } = "";

    /// <summary>主線事件（結局閉包內）第一次完成的日子（事件編號 → 天）。</summary>
    public SortedDictionary<int, long> ClosureCompletions { get; } = new();

    /// <summary>霸者之證取得的日子。</summary>
    public SortedDictionary<int, long> ProofDays { get; } = new();

    /// <summary>必經事件完成數（依一路記下的完成史；回標題後 Core 會清空事件狀態，不能只看局末）。</summary>
    public (int Done, int Total) MustHistory() => (Radar.Closure.Must.Count(s => ClosureCompletions.ContainsKey(Radar.Graph.BySeq[s].EventNumber)), Radar.Closure.Must.Count);

    public (int Done, int Total) AllHistory() => (ClosureCompletions.Count, Radar.Closure.All.Count);

    public HashSet<int> StartAliveForces { get; }
    public Dictionary<int, uint> StartProtectedBits { get; }

    private World W => _bs.World;
    private RuleBook R => _bs.Queries.For(W);
    private SeaNavigator Nav => Base.Navigator;
    private TradePlanner Planner => Base.Planner;

    // ───────────────────────── 雷達快取 ─────────────────────────

    public RadarResult Scan()
    {
        int itemSig = 0;
        for (int i = 0; i < Math.Min(208, W.Items.Length); i++) itemSig = itemSig * 31 + W.Items[i].Flags + W.Items[i].HomeTownId;
        string key = $"{_bs.PlayedEventCount}|{_bs.ElapsedDays}|{_bs.ArrivalSerial}|{itemSig}|{_bs.Gold / 5000}";
        if (_cached != null && key == _cacheKey) return _cached;
        _cacheKey = key;
        _cached = Radar.Scan();
        return _cached;
    }

    // ───────────────────────── 目標選擇（HTN 葉子 → 目的地） ─────────────────────────

    private sealed record Target(QuestLeaf Leaf, int? Town, int X, int Y, double Days, double Cost, int? Facility)
    {
        /// <summary>Phase 3.8：主動作戰（攻港／獵艦）；null＝一般目標。</summary>
        public CombatOp? Op { get; init; }
    }

    private (int X, int Y) Here(int town) => town < Uw4Constants.TOWN_COUNT && town < W.TownStatics.Length
        ? (W.TownStatics[town].SeaEntryX, W.TownStatics[town].SeaEntryY)
        : Nav.FleetPos();

    private double DaysTo(int fx, int fy, int tx, int ty) => PassMap.PixelDistance(fx, fy, tx, ty) * 1.35 / Nav.PlanPixelsPerDay + 0.5;

    private bool Cooling(string key) => _cooldown.TryGetValue(key, out long until) && _bs.ElapsedDays < until;

    private void Fail(QuestLeaf leaf, string why, string? extraKey = null)
    {
        string key = extraKey ?? leaf.Key;
        int n = _failures[key] = _failures.GetValueOrDefault(key) + 1;
        long days = Math.Min(240, 30L * n);
        // Phase 4.1：座標已明朗的霸者之證海上探索失敗多半是暫時的（斷糧回港、停船點沒貼近），冷卻最多 20 天——4.0 拉斐爾 #151 冷卻累加到 240 天、前後空轉 2,500 天。
        if (!Phase41Flags.NoRadarFix && ProofSearchRegion(leaf) >= 0) days = Math.Min(days, 20);
        // 追擊海上艦隊（如巴夏 E12、佐伯 E6）：前 2 次短冷卻 15/25 天；V5.10 第 3 次起拉長至 90 天，
        // 避免目標停港或找不到時連續空追 8 次浪費 350–500 天把東亞卡爆 450 天強制換區。
        if (leaf.Kind == LeafKind.ChaseFleet)
            days = n <= 2 ? Math.Min(days, why.Contains("找不到") ? 15 : 25) : Math.Min(days, 90);
        // 消滅敵勢力與衝勢力值：絕不可沉睡 150～240 天（s=10 新大陸曾因此空轉 3,013 天），封頂 25／30 天。
        else if (leaf.Kind == LeafKind.DestroyForce)
            days = Math.Min(days, 25);
        else if (ForcedFocusRegion is int ff && leaf.Kind == LeafKind.GainShare && (InTree(leaf, ff) || leaf.Region == ff))
            days = Math.Min(days, 30);
        _cooldown[key] = _bs.ElapsedDays + days;
        string line = $"第 {_bs.ElapsedDays} 天／第 {_bs.Steps} 步：{leaf.Text} → {why}（第 {n} 次，冷卻 {days} 天）";
        if (Diagnostics.Count < 400) Diagnostics.Add(line);
        if (Log.Count < 20000) Log.Add("[主線冷卻] " + line);
    }

    /// <summary>可用於主線花費的錢（保留補給、修船、募兵、跑商週轉金）。</summary>
    private long Spendable => Math.Max(0, (long)_bs.Gold - Math.Max(20000, Base.Port.SafetyReserve));

    /// <summary>把雷達葉子換成具體目標（去哪、多遠）；做不了（錢不夠、冷卻中、沒地點）回 null。</summary>
    private Target? Resolve(QuestLeaf leaf, int here)
    {
        if (Cooling(leaf.Key) || (_hardCooldown.TryGetValue(leaf.Key, out long hc) && _bs.ElapsedDays < hc)) return null;
        (int hx, int hy) = Here(here);
        double kindPenalty = leaf.Kind switch
        {
            LeafKind.TriggerEvent or LeafKind.SeaSearch => 0,
            LeafKind.ExploreRuin or LeafKind.BuyGuildItem or LeafKind.Barmaid => 0.5,
            // Phase 4.3 關鍵修正：Subjugate 與 BuyCommodity 原本漏列在 switch 內、全部掉進 _ => 1000；
            // Subjugate 只在真的能寄出時才 Resolve，給高優先（2）立即勸降；BuyCommodity 排在 GainShare（10）之後（35），避免開局還沒滾起經濟就跨洲亂買未來商品。
            LeafKind.Subjugate when !Phase43Flags.NoCombat43 => 2,
            LeafKind.BuyCommodity when !Phase43Flags.NoCombat43 => 35,
            LeafKind.GainShare => 10,
            LeafKind.DevelopProtectedPort => 10,
            LeafKind.ChaseFleet => 8,
            LeafKind.DestroyForce => 60,
            _ => 1000,
        };
        // Phase 3.5：必經事件（每條路都繞不開的，DependencyClosure.Must）的葉子優先——第一版在多條備選路線的葉子間打轉
        //（拉斐爾在大阪女侍、各海域勢力值之間跳來跳去，真正擋住北海證據的 E52「海域 0 第一名」反而沒人專心做）。
        bool must = leaf.For != null && Radar.Closure.Must.Contains(leaf.For.Seq);
        double depthBonus = Math.Min(3, leaf.Depth * 0.1) + (leaf.Key == _committedKey ? 15 : 0) + (must ? 30 : 0);
        Target? TownTarget(int town, int? fac = null)
        {
            if (town >= Uw4Constants.TOWN_COUNT || town >= W.Towns.Length || !TownQueries.IsActive(W, town)) return null;
            if (Cooling(leaf.Key + "@" + town)) return null;
            TownStatic st = W.TownStatics[town];
            double d = town == here ? 0 : here < Uw4Constants.TOWN_COUNT ? Planner.Days(here, town) : DaysTo(hx, hy, st.SeaEntryX, st.SeaEntryY);
            return new Target(leaf, town, st.SeaEntryX, st.SeaEntryY, d, d + kindPenalty - depthBonus, fac ?? leaf.Facility);
        }
        Target? Point(int x, int y)
        {
            (int sx, int sy) = SnapToSea(x, y);
            int anchor = here < Uw4Constants.TOWN_COUNT ? NearestTown(sx, sy) : -1;
            double d = anchor >= 0
                ? Planner.Days(here, anchor) + DaysTo(W.TownStatics[anchor].SeaEntryX, W.TownStatics[anchor].SeaEntryY, sx, sy)
                : DaysTo(hx, hy, sx, sy);
            return new Target(leaf, null, sx, sy, d, d + kindPenalty - depthBonus, null);
        }
        switch (leaf.Kind)
        {
            case LeafKind.TriggerEvent when leaf.Village != null && leaf.X is int vx && leaf.Y is int vy:
                return Point(vx, vy);
            case LeafKind.TriggerEvent when EventBlocked(leaf):
                return null;
            case LeafKind.TriggerEvent:
                {
                    IEnumerable<int> towns = leaf.Towns ?? (leaf.Town is int t0 ? new[] { t0 } : Array.Empty<int>());
                    if (leaf.Group == 4) towns = towns.Where(t => t != here); // 靠港事件：要從海上靠進來
                    return towns.Select(t => TownTarget(t)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
                }
            case LeafKind.SeaSearch when leaf.X is int sx && leaf.Y is int sy:
                {
                    Target? st0 = Point(sx, sy);
                    if (st0 == null || Phase41Flags.NoRadarFix) return st0;
                    (int qx, int qy) = SearchSpot(sx, sy);
                    return st0 with { X = qx, Y = qy };
                }
            case LeafKind.BuyGuildItem when leaf.Town is int gt:
                // V5.9 Repair B：伍丁開局／東南亞／東亞階段不專程西航 100+ 天繞去非洲索法拉買 #166（巴斯拉遺跡地圖），
                // 等環球圈自然抵達非洲（ForcedFocusRegion == 2）、中後期（已 ≥ 4 證）或人本就在 15 天內時再順手買。
                if (_hero == 5 && leaf.ItemId == 166 && ForcedFocusRegion != 2 && ProofDays.Count < 4)
                {
                    if (TownTarget(gt, 5) is Target t166 && t166.Days > 15) return null;
                }
                return Spendable >= leaf.Gold ? TownTarget(gt, 5) : null;
            case LeafKind.ExploreRuin when leaf.Town is int rt:
                return TownTarget(rt);
            case LeafKind.Barmaid when leaf.Town is int bt:
                return _bs.Gold >= 100 ? TownTarget(bt, 4) : null;
            case LeafKind.DevelopProtectedPort when leaf.Town is int pt:
                return Spendable >= 30000 && CanDevelop(pt) ? TownTarget(pt) : null;
            case LeafKind.DestroyForce when leaf.ForceId is int f:
                {
                    // Phase 3.8：被它 100% 獨佔的港 → 攻港開城；交戰中 → 獵它的落單艦隊（勝一場附近港各 −2%）。
                    Target? CombatOpt() => CombatTarget(DestroyCombat(f, here, Scan()), leaf, f, TownTarget, (x, y) => Point(x, y));
                    // Phase 3.6（P0-1 實戰）：原版的商業／軍事投資只擠得動「空額」與「交戰中（外交狀態 2）」勢力的佔有率。
                    // 1. 先評估擠得完嗎（它的港都不是受保護母港、不是獨佔、總成本在可花的錢內）；
                    // 2. 還沒交戰 → 戰力與資金達標後到同業公會寄「宣戰布告」（SchemeRules 種類 4，8..12 天後結算成交戰）；
                    // 3. 交戰中 → 依序到它有佔有率的港簽約＋投資，把它的市佔壓到 0 → Core 的 CheckLostTown → DissolveForce。
                    if (!DestroyFeasible(f, out string why))
                    {
                        if (CombatOpt() is Target ct) return ct;
                        // Phase 4.0 漸進消耗戰：打得過它最強的艦隊就先宣戰（之後獵艦每勝一場附近港 −2%、攻港開城 −12%、能投資的港持續擠），
                        // 不再要求「手上現金一次買斷」——3.9 赫德拉姆／蒂雅手握 120～145 萬金卻 5,000 天什麼都不攻。
                        if (AttritionOk(f, out string an))
                        {
                            if (!AtWar(f))
                            {
                                if (WarReady(out string wr0))
                                {
                                    if (LetterTown(4, f, TownTarget) is Target lt)
                                    {
                                        _attritionFor.Add(f);
                                        return lt;
                                    }
                                    // Phase 4.1c/h：戰力與資金都達標但 LetterTown 回 null（通常因尚未照面或未踏入該勢力海域，如新大陸埃斯康特軍）→
                                    // 先開船進該勢力所在海域的任一可停港（若該海域尚無已知港，也允許未發現的已啟用港），不再卡死原地。
                                    if (!Phase41Flags.NoRapidKite && ForceTowns(f).FirstOrDefault(-1) is int ft0 && ft0 >= 0)
                                    {
                                        int fReg = TownQueries.RegionOf(W, ft0);
                                        Target? approach = Planner.KnownTowns()
                                            .Where(t => !Planner.Avoided(t) && TownQueries.RegionOf(W, t) == fReg && t != here)
                                            .Select(t => TownTarget(t)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
                                        approach ??= Enumerable.Range(0, Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length))
                                            .Where(t => TownQueries.IsActive(W, t) && !Planner.Avoided(t) && TownQueries.RegionOf(W, t) == fReg && t != here)
                                            .Select(t => TownTarget(t)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
                                        if (approach != null) return approach;
                                    }
                                }
                                _destroyNote = $"消耗戰 {_bs.Data.Texts.ForceName(f)}#{f}：{an}，但宣戰前{(wr0.Length > 0 ? wr0 : "尚未照面／無法寄宣戰書")}";
                                return null;
                            }
                            if (ForceTowns(f).Where(t => Influence.Option(t) != null).Select(t => TownTarget(t)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault() is Target sq2) return sq2;
                            // Phase 4.1c：已交戰但對方艦隊都在 > 6 天外且暫無可投資港 → 開往對方海域的鄰近可停港（進入戰區啟動決戰形態與獵艦／攻港）。
                            if (!Phase41Flags.NoRapidKite && ForceTowns(f).FirstOrDefault(-1) is int ft1 && ft1 >= 0)
                            {
                                int fReg = TownQueries.RegionOf(W, ft1);
                                if (here >= Uw4Constants.TOWN_COUNT || TownQueries.RegionOf(W, here) != fReg)
                                {
                                    Target? stage = Planner.KnownTowns()
                                        .Where(t => !Planner.Avoided(t) && TownQueries.RegionOf(W, t) == fReg && (W.Towns[t].TownFlags & 4) == 0)
                                        .Select(t => TownTarget(t)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
                                    if (stage != null) return stage;
                                }
                            }
                        }
                        _destroyNote = $"消滅 {_bs.Data.Texts.ForceName(f)}#{f} 不可行：{why}{(an.Length > 0 ? "；" + an : "")}" + (_destroyNote.Length > 0 ? "；" + _destroyNote : "");
                        return null;
                    }
                    if (!AtWar(f))
                    {
                        if (!WarReady(out string notReady))
                        {
                            _destroyNote = $"宣戰 {_bs.Data.Texts.ForceName(f)}#{f} 前先準備：{notReady}";
                            return null;
                        }
                        return LetterTown(4, f, TownTarget) ?? CombatOpt();
                    }
                    if (Spendable < 80000 || _bs.ShipCount < 4) return CombatOpt();
                    return ForceTowns(f).Where(t => Influence.Option(t) != null).Select(t => TownTarget(t)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault() ?? CombatOpt();
                }
            case LeafKind.BuyCommodity when leaf.Commodity is int cid:
                {
                    if (HeldCargo(cid) >= leaf.Slots) return null;
                    // 產這種商品的港（已知、可交易；沒有佔有率但能簽約的也行——到港先簽約再買）。
                    Target? knownBuy = Planner.KnownTowns().Where(t => !Planner.Avoided(t) && SellsCommodity(t, cid) && (Planner.Share(t) > 0 || (Planner.Contractable(t) && Spendable >= 30000)))
                        .Select(t => TownTarget(t, 1)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
                    if (knownBuy != null || Phase43Flags.NoCombat43 || Spendable < 30000) return knownBuy;
                    // Phase 4.3：已知港沒賣該特產時，僅在該產地港位於目前所在大海域或主攻大海域且存款充裕（≥15 萬）時允許前往尚未發現港，避免開局跨半個地球買遠期商品。
                    int hereRegC = here < Uw4Constants.TOWN_COUNT ? TownQueries.RegionOf(W, here) : -1;
                    if (_bs.Gold < 150000) return null;
                    return Enumerable.Range(0, Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length))
                        .Where(t => TownQueries.IsActive(W, t) && !Planner.Avoided(t) && SellsCommodity(t, cid)
                            && (TownQueries.RegionOf(W, t) == hereRegC || TownQueries.RegionOf(W, t) == _focus)
                            && (Planner.Share(t) > 0 || Planner.Contractable(t)))
                        .Select(t => TownTarget(t, 1)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
                }
            case LeafKind.Subjugate when leaf.ForceId is int sf:
                {
                    int kind = SubjugateKind(sf, out string sw);
                    if (kind < 0)
                    {
                        _destroyNote = sw;
                        return null;
                    }
                    return LetterTown(kind, sf, TownTarget);
                }
            case LeafKind.GainShare when leaf.Town is int st2:
                {
                    if (Spendable >= 15000 && (Planner.Share(st2) > 0 || Planner.Contractable(st2))) return TownTarget(st2);
                    // Phase 4.3：單港佔有率目標（例：麗璐 E30 塞爾維亞 ≥ 1%）被敵勢力 100% 獨佔時，改走攻港開城或宣戰破獨佔，不再永遠卡死。
                    if (!Phase43Flags.NoCombat43 && st2 < W.Towns.Length && TownQueries.IsActive(W, st2) && Planner.Share(st2) == 0 && !TownShareRules.IsProtectedHomePort(W, st2))
                    {
                        TownForceShare top = W.Towns[st2].ForceShares[0];
                        if (top.ForceId != Uw4Constants.NO_FORCE && top.ForceId != W.PlayerForceId && top.ForceId < W.Forces.Length && top.SharePercent >= 100)
                        {
                            var spare = SpareForces(Scan());
                            if (!spare.Contains(top.ForceId) && (AtWar(top.ForceId) || AttritionOk(top.ForceId, out _)))
                            {
                                if (SiegeReady(out _) && PickSiegeTown(new[] { st2 }, here, spare, out _) == st2)
                                    return CombatTarget((st2, -1, $"單港破獨佔攻港：{_bs.TownName(st2)}（開城 −12% 打開主線簽約缺口）"), leaf, top.ForceId, TownTarget, (x, y) => Point(x, y));
                                if (!AtWar(top.ForceId) && WarReady(out _) && LetterTown(4, top.ForceId, TownTarget) is Target wt2) return wt2;
                            }
                        }
                    }
                    return null;
                }
            case LeafKind.GainShare when leaf.Region is int region:
                {
                    // Phase 3.5 BuildInfluenceGoal：估算補足差額要花多少，錢不夠就先跑商存錢（不要每次路過灑幾千塊）；
                    // 夠了就去「每點勢力值最便宜、還有空額」的港集中投資（距離打折）。
                    int need = InfluenceNeed(leaf);
                    if (need <= 0) return null;
                    var opts = Influence.Options(region);
                    (long est, double reach) = Influence.Estimate(region, need);
                    // Phase 3.8/4.1c：空額不夠 → 第一名條件走 FirstPlaceCombat；非第一名數值門檻（如東亞 ≥ 2000）全區被獨佔時走 RegionBreakCombat 攻港破獨佔。
                    Target? FirstCombat() => leaf.FirstPlace
                        ? CombatTarget(FirstPlaceCombat(region, here, Scan()), leaf, -1, TownTarget, (x, y) => Point(x, y))
                        : CombatTarget(RegionBreakCombat(region, here, Scan()), leaf, -1, TownTarget, (x, y) => Point(x, y));
                    if (opts.Count == 0 || reach < need)
                    {
                        if (FirstCombat() is Target fc) return fc;
                        // Phase 4.0：第一名對手打得過就直接宣戰（消耗戰：獵艦、攻港、擠市佔），不再等「兩次開城補滿差距」。
                        if (leaf.FirstPlace && AttritionRival(region) is int rv0 && WarReady(out _) && LetterTown(4, rv0, TownTarget) is Target rt)
                        {
                            _warFor[leaf.Key] = rv0;
                            _attritionFor.Add(rv0);
                            return rt;
                        }
                        _warSkipNote = "";
                        // Phase 3.6：這個海域的空額不夠補足差額 → 對海域裡佔有率多、艦隊弱的勢力宣戰，讓它的佔有率變成「擠得動」。
                        if (WarOpening(region) is int wf)
                        {
                            if (WarReady(out string wr))
                            {
                                _warFor[leaf.Key] = wf;
                                if (LetterTown(4, wf, TownTarget) is Target wt) return wt;
                            }
                            else _influenceWaiting = $"海域 {region} 空額只夠 {reach:F0}/{need} 點，想對 {_bs.Data.Texts.ForceName(wf)}#{wf} 宣戰但{wr}";
                        }
                        if (opts.Count == 0)
                        {
                            // Phase 4.1e：該大海域已無任何佔有率空額且無可宣戰對手（例如全非洲已被我方 100% 獨佔，勢力值 1289＜2000）→
                            // 到我方高佔有率且發展度尚低的港投資商業／武裝，靠月底發展度增量直接拉高該海域勢力值（TownEconomyRules.cs:560）！
                            if (!Phase41Flags.NoRapidKite && InfluenceBudget >= 40000)
                            {
                                var devOpts = Influence.DevOptions(region);
                                if (devOpts.Count > 0)
                                {
                                    Target? devBest = devOpts.Take(6).Select(d => TownTarget(d.Town)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
                                    if (devBest != null) return devBest;
                                }
                            }
                            if (_influenceWaiting.Length == 0) _influenceWaiting = $"海域 {region} 沒有空額、也沒有打得過的宣戰對象{(_warSkipNote.Length > 0 ? "（" + _warSkipNote + "）" : "")}";
                            return null;
                        }
                    }
                    long gate = Math.Min(est, 120000);
                    if (InfluenceBudget < Math.Max(20000, gate))
                    {
                        if (FirstCombat() is Target fc2) return fc2;
                        _influenceWaiting = $"海域 {region} 勢力值差 {need}（估計要 {est:N0} 金），可投資 {InfluenceBudget:N0}，先跑商";
                        return null;
                    }
                    Target? best = null;
                    double bestScore = double.MaxValue;
                    foreach (InfluenceOption o in opts.Take(12))
                    {
                        Target? tt = TownTarget(o.Town);
                        if (tt == null) continue;
                        // Phase 3.7：同樣的每點成本，偏好一港就能吃下大部分差額的大港（少跑幾趟）。
                        double capacity = Math.Min(1.0, o.MaxInfluence / Math.Max(1.0, need));
                        double score = o.GoldPerInfluence * (1 + tt.Days / 25.0) / (0.35 + 0.65 * capacity);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = tt;
                        }
                    }
                    return best;
                }
            case LeafKind.ChaseFleet:
                {
                    Fleet? fl = FindFleet(leaf);
                    Fleet? targetFl = fl ?? (!Phase43Flags.NoCombat43 ? FindFleet(leaf, includeDocked: true) : null);
                    // 戰力檢查：若目標艦隊戰力明顯強於我方且我方尚未成形連射砲風箏艦隊，先別白追浪費數百天（讓位給跑商／換艦）。
                    if (targetFl != null)
                    {
                        int tfForce = Nav.War.FleetForceOf(targetFl);
                        double foeP = Nav.FleetPower(targetFl);
                        double myP = tfForce >= 0 && tfForce < W.Forces.Length ? Nav.War.StrategicPower(tfForce) : Nav.MyPower();
                        bool rapidReady = Nav.War.RapidGunShips() >= 3;
                        if (!rapidReady && foeP > 400 && myP < foeP * 0.95)
                            return null;
                    }
                    // Phase 4.3（七主角通用）：目標艦隊在超過 25 天外或暫時停港中時，不再回 null（做不動），改開往該艦隊所在海域的最近港就近攔截
                    // （解開拉斐爾 E18 貝拉肯蘇／E16 朱里安、赫德拉姆 E11／E6／E12、伍丁 E29／E6／E12、蒂雅 E7／E6 等跨洲追艦死鎖）。
                    if (fl == null && !Phase43Flags.NoCombat43)
                    {
                        if (targetFl != null && targetFl.CurrentTownId < Uw4Constants.TOWN_COUNT && targetFl.CurrentTownId != here)
                            return TownTarget(targetFl.CurrentTownId);
                        return null;
                    }
                    if (fl == null) return null;
                    // 艦隊會移動：25 天內且現有水糧一半以內直接海上攔截；更遠則先開往它附近的錨港，抵達戰區後立刻攔截。
                    Target? pt = Point(fl.PosX, fl.PosY);
                    if (pt != null && pt.Days <= Math.Min(25, Math.Max(6, Nav.SailableDays() * 0.5))) return pt;
                    if (!Phase43Flags.NoCombat43)
                    {
                        int near = NearestTown(fl.PosX, fl.PosY);
                        if (near >= 0 && near != here) return TownTarget(near);
                    }
                    return null;
                }
        }
        return null;
    }

    /// <summary>
    /// Phase 4.1：海上探索的停船點——離寶物座標最近、Core 細座標判定不撞岸（SailingRules.IsBlocked）的像素（每 4 像素取樣、40 像素內）。
    /// 4.0 用 SnapToSea 吸附到 16 像素海格中心，再量「到吸附點」的距離判定到了沒（拉斐爾吠陀本集 #151 在岸邊 (25608,8328)：
    /// 吸附點 (25608,8344) 離寶物 16 像素，船停在吸附點 25 像素外就開探索，其實離寶物 40 &gt; 半徑 32，連撿 10 輪、冷卻 2,500 天）。
    /// </summary>
    private (int X, int Y) SearchSpot(int ix, int iy)
    {
        if (Phase41Flags.NoRadarFix) return SnapToSea(ix, iy);
        PassMap map = PassMap.Shared(R.Sailing);
        Uw4.Core.Sailing.SailingRules sail = R.Sailing;
        (int X, int Y)? best = null;
        double bd = double.MaxValue;
        for (int dy = -40; dy <= 40; dy += 4)
            for (int dx = -40; dx <= 40; dx += 4)
            {
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d >= bd || d > 40) continue;
                int px = ix + dx, py = iy + dy;
                if (map.LevelAtPixel(px + Uw4Constants.WORLD_PIXEL_WIDTH, py) <= 0) continue;
                if (sail.IsBlocked(px * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2, py * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2)) continue;
                bd = d;
                best = (px, py);
            }
        return best ?? SnapToSea(ix, iy);
    }

    private (int X, int Y) SnapToSea(int x, int y)
    {
        PassMap map = PassMap.Shared(R.Sailing);
        if (map.LevelAtPixel(x, y) > 0) return (x, y);
        if (map.NearestSea(x, y, 4) is (int tx, int ty)) return (tx * PassMap.Tile + PassMap.Tile / 2, ty * PassMap.Tile + PassMap.Tile / 2);
        return (x, y);
    }

    private int FindFleetIndex(QuestLeaf leaf, bool includeDocked = false)
    {
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) != 0 || f.CommanderPersonId >= 235) continue;
            if (!includeDocked && (f.NavigationFlags & 8) == 0) continue;
            if (leaf.Commander is int c && f.CommanderPersonId != c) continue;
            if (leaf.ForceId is int force && W.GetPerson(f.CommanderPersonId).ForceId != force) continue;
            if (leaf.Commander == null && leaf.ForceId == null) continue;
            return i;
        }
        return -1;
    }

    private Fleet? FindFleet(QuestLeaf leaf, bool includeDocked = false)
    {
        int idx = FindFleetIndex(leaf, includeDocked);
        return idx >= 0 ? W.Fleets[idx] : null;
    }

    private bool AtWar(int force)
    {
        int me = W.PlayerForceId, lo = Math.Min(me, force), hi = Math.Max(me, force);
        return lo != hi && hi < W.Forces[lo].DiplomaticStates.Length && W.Forces[lo].DiplomaticStates[hi] == 2;
    }

    /// <summary>勢力有正佔有率的港。</summary>
    private IEnumerable<int> ForceTowns(int force)
    {
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            if (W.Towns[t].ForceShares.Any(s => s.ForceId == force && s.SharePercent > 0)) yield return t;
        }
    }

    private bool CanDevelop(int town)
    {
        Town t = W.Towns[town];
        bool trade = (t.FacilityBitmask & 2u) != 0 && Planner.Share(town) > 0;
        bool palace = (t.FacilityBitmask & ((1u << 6) | (1u << 7))) != 0;
        return trade || palace;
    }

    /// <summary>
    /// 挑最好的目標（冷卻、錢不夠、等待類的都略過）。
    /// Phase 3.7 區域集中攻略：主攻海域（<see cref="Focus"/>）霸者之證依賴子樹裡的葉子大幅優先（成本 −80）；
    /// 其他海域的「大海域勢力值」葉子在主攻海域還有事可做時一律不選（不為了別區的勢力值半路離開）；
    /// 其他非主攻葉子只在很近（≤ 6 天）時順手做（＋30），遠的＋250（幾乎不選）；
    /// 任何海域的霸者之證情報位元已設（海上探索就緒）＝最高優先（−300），立刻出海撿證。
    /// 主攻海域暫時沒有任何做得動的葉子時，退回不分海域的一般挑法（並計時，太久就換主攻海域）。
    /// </summary>
    private Target? Choose(int here, bool atSea, Func<Target, bool>? filter = null)
    {
        RadarResult r = Scan();
        if (r.EndingDone) return null;
        UpdateFocus(here, r);
        Target? best = null, fallback = null;
        bool focusHad = false;
        bool rush44 = !Phase44Flags.NoRush44 && EndgameRush;
        IEnumerable<QuestLeaf> pool = rush44
            ? r.Leaves
            : r.Leaves.Concat(ProtectedPortLeaves()).Concat(GearLeaves()).Concat(RecruitLeaves());
        foreach (QuestLeaf leaf in pool)
        {
            Target? t;
            try { t = Resolve(leaf, here); }
            catch (Exception ex)
            {
                if (Diagnostics.Count < 400) Diagnostics.Add($"Resolve 例外 {leaf.Text}: {ex.Message}");
                continue;
            }
            if (t == null) continue;
            // 目標港就是此港：港內步驟已經做過（或做不了），這次靠港算失敗，換別的。
            // 出港事件就緒於本港：這次出港本身就會觸發，不必專程安排。
            if (!atSea && leaf.Kind == LeafKind.TriggerEvent && leaf.Group == 6 && leaf.Towns?.Contains(here) == true) continue;
            if (!atSea && t.Town == here && leaf.Kind is not (LeafKind.DevelopProtectedPort or LeafKind.DestroyForce or LeafKind.GainShare)) continue;
            if (filter != null && !filter(t)) continue;
            if (leaf.Gear && t.Days > (leaf.Text.Contains("說明力") ? 25 : !Phase43Flags.NoCombat43 && leaf.Text.Contains("統率") ? 20 : 12)) continue;
            if (leaf.Recruit && t.Days > 15) continue;
            if (fallback == null || t.Cost < fallback.Cost) fallback = t;
            double cost = t.Cost;
            // Phase 4.1/4.4 終局衝刺：7/7 霸者之證到手後，結局事件（−2000）＞必經事件（−1200）＞其餘閉包觸發（−800），避免非必經支線（如 E71 朋沙科拉）和結局港平分搶路。
            if (EndgameRush && leaf.Kind is LeafKind.TriggerEvent or LeafKind.ChaseFleet && leaf.For != null && Radar.Closure.All.ContainsKey(leaf.For.Seq))
            {
                if (!Phase44Flags.NoRush44)
                    cost -= leaf.For.EventNumber == Radar.EndingEvent ? 2000 : Radar.Closure.Must.Contains(leaf.For.Seq) ? 1200 : 800;
                else cost -= 1000;
            }
            // Phase 4.1/4.3：說明力 ≥ 200 解鎖全圖威壓、統率裝備與免費同伴招募補地方艦隊提督——不受主攻海域限制，只專程跑近港。
            if (leaf.Gear) cost -= leaf.Text.Contains("說明力") ? 40 : (!Phase43Flags.NoCombat43 && leaf.Text.Contains("統率") ? 30 : 5);
            else if (leaf.Recruit) cost -= 45;
            // Phase 4.2/4.3（P0-2 實戰）：劇情必要保護港維持 15 萬即可；主動發展／建城門檻於 4.3 改由 ProtectedPortVoluntaryReady() 把關。
            else if (!Phase42Flags.NoEscape42 && leaf.Kind == LeafKind.DevelopProtectedPort && t.Days <= 25
                     && (leaf.For != null ? _bs.Gold >= 150000 : (Phase43Flags.NoProtGate43 ? _bs.Gold >= 300000 : ProtectedPortVoluntaryReady()))
                     && (!_protInvestDay.TryGetValue(t.Town ?? -1, out long pd) || _bs.ElapsedDays - pd >= 35))
                cost -= ProtectedUnlockLog.Count == 0 ? 95 : 40;
            else if (!Phase42Flags.NoEscape42 && leaf.ProtectedBootstrap && t.Days <= 20
                     && (Phase43Flags.NoProtGate43 ? _bs.Gold >= 300000 : ProtectedPortVoluntaryReady())
                     && ProtectedUnlockLog.Count == 0) cost -= 95;
            else if (ProofSearchRegion(leaf) >= 0)
            {
                if (!Phase43Flags.NoFocus43 && _focus >= 0 && InTree(leaf, _focus)) focusHad = true;
                cost -= 300;
            }
            else if (_focus >= 0 && FocusActive)
            {
                if (InTree(leaf, _focus) || leaf.Region == _focus)
                {
                    cost -= ForcedFocusRegion != null ? 150 : 80;
                    focusHad = true;
                }
                else if (leaf.Kind == LeafKind.GainShare && leaf.Region is int lr && lr != _focus) continue;
                else if (ForcedFocusRegion is 1 or 6 && here < Uw4Constants.TOWN_COUNT && TownQueries.RegionOf(W, here) == _focus && t.Town == 38 && t.Days > 45) continue;
                else cost += t.Days > 30 && ForcedFocusRegion != null ? 450 : (t.Days > 6 ? 250 : 30);
            }
            t = t with { Cost = cost };
            if (best == null || t.Cost < best.Cost) best = t;
        }
        if (_focus >= 0 && filter == null && FocusActive)
        {
            if (focusHad) _focusIdleSince = null;
            else _focusIdleSince ??= _bs.ElapsedDays;
        }
        // 主攻海域沒有任何做得動的葉子：若已資金寬裕且上層顯式指定主攻區，不跨洲拉回 >35 天外的遠港（如從地中海／新大陸倒飛 150 天回巴斯拉 E228）。
        bool allowFallback = fallback != null && (ForcedFocusRegion == null || _bs.Gold < 300000 || fallback.Days <= 35);
        if (_focus >= 0 && !focusHad && (best == null || best.Cost > 200) && allowFallback && (best == null || fallback!.Cost < best.Cost)) best = fallback;
        return best;
    }

    // ───────────────────────── Phase 3.7：區域集中攻略（Regional Focus） ─────────────────────────

    private Dictionary<int, HashSet<int>>? _proofTrees;
    private int _focus = -1;
    private long _focusCheckDay = -1;
    private long _focusSince;
    private long _focusProgressDay;
    private string _focusSig = "";
    private long? _focusIdleSince;
    private readonly Dictionary<int, long> _focusBan = new();

    /// <summary>目前主攻的大海域（0..6；-1＝沒有／證已全到手）。</summary>
    public int Focus => _focus;

    /// <summary>主攻海域切換紀錄（報告用）。</summary>
    public List<string> FocusLog { get; } = new();

    /// <summary>
    /// 每個大海域霸者之證的依賴子圖（記錄序號）：從「證的情報位元已設」與「持有證」的 Core 跑得到的產生事件出發，
    /// 各自用 <see cref="DependencyClosure"/> 反向展開，再與結局閉包取交集。共用的前置（例：開局劇情）會同時屬於多個海域。
    /// </summary>
    private Dictionary<int, HashSet<int>> ProofTrees => _proofTrees ??= BuildProofTrees();

    private Dictionary<int, HashSet<int>> BuildProofTrees()
    {
        var d = new Dictionary<int, HashSet<int>>();
        for (int a = 0; a < Radar.Proofs.Count; a++)
        {
            int item = Radar.Proofs[a];
            var set = new HashSet<int>();
            // Phase 4.2b：排除「同時寫入 ≥2 證的奪回事件」（麗璐 E70／E124、杏太郎 E17／E77／E78），只從該海域的單證情報事件展開子樹，
            // 讓七大海域子樹完全分離（麗璐不再七區都是 49 個事件）。無單證 ItemInfo 來源（如赫德拉姆北海 #148）才退回 ItemHeld。
            var infoProds = Radar.Graph.Producers(new FactKey(FactKind.ItemInfo, item))
                .Where(p => p.Value == 1 && p.Live && (Phase42Flags.NoRadar42 || !Radar.IsMultiProofRecapture(p.Node))).ToList();
            IEnumerable<Producer> prods = !Phase42Flags.NoRadar42 && infoProds.Count > 0
                ? infoProds
                : new[] { new FactKey(FactKind.ItemInfo, item), new FactKey(FactKind.ItemHeld, item) }
                    .SelectMany(fk => Radar.Graph.Producers(fk).Where(p => p.Value == 1 && p.Live && (Phase42Flags.NoRadar42 || !Radar.IsMultiProofRecapture(p.Node))));
            foreach (Producer p in prods)
            {
                try { set.UnionWith(DependencyClosure.Compute(Radar.Graph, p.Node, p.Effect.Pc).All.Keys); }
                catch { set.Add(p.Node.Seq); }
            }
            set.IntersectWith(Radar.Closure.All.Keys);
            d[a] = set;
        }
        return d;
    }

    private bool ProofHeld(int region) => region >= 0 && region < Radar.Proofs.Count && (ProofDays.ContainsKey(Radar.Proofs[region]) || Radar.Live.ItemHeld(Radar.Proofs[region]));

    /// <summary>葉子屬於大海域 a 的霸者之證依賴子樹（事件在子圖裡，或即時雷達追該海域霸者之證時走到的動態依賴如遺跡守門／女侍／商品，或就是去撿該海域的證）。</summary>
    private bool InTree(QuestLeaf leaf, int a)
    {
        if (a < 0 || a >= Radar.Proofs.Count) return false;
        if (leaf.ItemId == Radar.Proofs[a] && leaf.Kind == LeafKind.SeaSearch) return true;
        if (!Phase42Flags.NoRadar42 && leaf.ProofRegions.Count > 0) return leaf.ProofRegions.Contains(a);
        return leaf.For != null && ProofTrees.TryGetValue(a, out var tree) && tree.Contains(leaf.For.Seq);
    }

    /// <summary>葉子是「去撿某海域的霸者之證」（情報位元已設的海上探索）→ 該海域；否則 -1。</summary>
    private int ProofSearchRegion(QuestLeaf leaf)
    {
        if (leaf.Kind != LeafKind.SeaSearch || leaf.ItemId is not int id) return -1;
        for (int a = 0; a < Radar.Proofs.Count; a++) if (Radar.Proofs[a] == id) return a;
        return -1;
    }

    /// <summary>主攻海域的進度簽章：子樹完成事件數、證的情報位元、該海域勢力值（Phase 4.3 修正：原本加總七大海域導致他區地方艦隊每月重置計時，害華梅／蒂雅／伍丁在同一區枯等 1,700～5,400 天；且僅在該海域子樹真的還有未達標的 GainShare 葉子時才計入勢力值，避免已第一名後仍被地方艦隊月結拖住 2,500 天）。</summary>
    private string FocusSig(int a, RadarResult? r = null)
    {
        int done = ProofTrees.TryGetValue(a, out var tree) ? tree.Count(Radar.Live.Completed) : 0;
        int info = (W.Items[Radar.Proofs[a]].Flags & 1) != 0 ? 1 : 0;
        int inf = 0;
        if (!Phase43Flags.NoFocus43)
        {
            bool needInf = r == null || r.Leaves.Any(l => InTree(l, a) && l.Kind == LeafKind.GainShare && l.Region == a && InfluenceNeed(l) > 0);
            inf = needInf ? Influence.Current(a) / 100 : 0;
        }
        else for (int reg = 0; reg < 7; reg++) inf += Influence.Current(reg) / 100;
        return $"{done}|{info}|{inf}|{_lastHeldSig}";
    }

    /// <summary>
    /// 每天檢查一次主攻海域：證到手 → 換下一個；子樹無進展或連續無可做葉子 → 暫停並切換下一個（Phase 4.3 由 150/600 天縮短為 45/240 天，壓縮全局空轉）。
    /// </summary>
    /// <summary>RL 宏動作覆寫：強制主攻指定大海域（0..6），跳過舊 Bot 的 210 天停攻懲罰與自動亂切海域。</summary>
    public int? ForcedFocusRegion { get; set; }

    /// <summary>RL 宏動作覆寫：強制把本次港內決策交給商船跑商（TradeAndGrowGoal）。</summary>
    public bool MacroYieldToTrade { get; set; }

    /// <summary>V5.13 刀 3：已有地方艦隊或滿 5 船且現金足夠時，不再被後期 40 萬 EconomyTarget 拉回去純跑商。</summary>
    public bool FastEconomyReady { get; set; }

    /// <summary>RL 宏動作覆寫：在 Evaluate 最前面插入顯式宏目標（例如改戰艦、單趟買滿、攻港、直奔結局港、加速器）。</summary>
    public Func<PlayerContext, GoalDecision?>? MacroOverrideGoal { get; set; }

    /// <summary>RL 宏動作覆寫：集齊 7/7 霸證直奔結局港時，壓掉非結局的換砲遠征與召回插隊。</summary>
    public bool SuppressNonEndingWork { get; set; }

    /// <summary>靠港時若本港公會有賣且尚未持有、資金充裕就順手預購的寶物／遺跡地圖清單（避免後期跨海折返）。</summary>
    public HashSet<int> PrebuyGuildItems { get; } = new();

    /// <summary>目前主攻大海域編號（唯讀觀測用，-1 表示未定）。</summary>
    public int CurrentFocusRegion => _focus;

    /// <summary>是否已取得指定大海域（0..6）的霸者之證（唯讀觀測用）。</summary>
    public bool IsProofHeld(int region) => ProofHeld(region);

    /// <summary>已取得的霸者之證數量（0..7）。</summary>
    public int HeldProofCount => Enumerable.Range(0, Radar.Proofs.Count).Count(ProofHeld);

    /// <summary>清除指定大海域葉子的冷卻（宏動作顯式切換焦點時，不再被舊 Bot 120～210 天硬冷卻卡死）。</summary>
    public void ClearRegionCooldowns(int region)
    {
        _focusBan.Remove(region);
        _cooldown.Clear();
        _hardCooldown.Clear();
    }

    private void UpdateFocus(int here, RadarResult r)
    {
        if (ForcedFocusRegion is int forced && forced >= 0 && forced < Radar.Proofs.Count)
        {
            _focusBan.Remove(forced);
            if (_focus != forced)
            {
                _focus = forced;
                _focusSince = _bs.ElapsedDays;
                _focusProgressDay = _bs.ElapsedDays;
                _focusSig = FocusSig(forced, r);
                _focusIdleSince = null;
            }
            return;
        }
        long day = _bs.ElapsedDays;
        if (_focusCheckDay == day && (_focus < 0 || !ProofHeld(_focus))) return;
        _focusCheckDay = day;
        if (_focus >= 0)
        {
            if (ProofHeld(_focus))
            {
                FocusNote($"第 {day} 天 海域 {_focus} 的霸者之證到手（主攻 {day - _focusSince} 天）→ 換下一個主攻海域");
                _focus = -1;
            }
            else
            {
                string sig = FocusSig(_focus, r);
                if (sig != _focusSig)
                {
                    _focusSig = sig;
                    _focusProgressDay = day;
                }
                int stallLim = Phase43Flags.NoFocus43 ? 600 : 240;
                int idleLim = Phase43Flags.NoFocus43 ? 150 : 45;
                bool stalled = day - _focusProgressDay > stallLim;
                bool idle = _focusIdleSince is long s && day - s > idleLim;
                if (stalled || idle)
                {
                    int ban = Phase43Flags.NoFocus43 ? (idle ? 240 : 360) : (idle ? 150 : 210);
                    _focusBan[_focus] = day + ban;
                    FocusNote($"第 {day} 天 海域 {_focus} {(idle ? $"連續 {idleLim} 天沒有做得動的葉子" : $"子樹 {stallLim} 天沒有進展")} → 暫停主攻 {ban} 天；子樹葉子：{FocusLeafReport(r, _focus, here)}");
                    _focus = -1;
                }
            }
        }
        if (_focus < 0) PickFocus(here, r);
    }

    /// <summary>診斷：某海域子樹的葉子各自為什麼做不動（冷卻、硬冷卻、Resolve 回 null 的原因）。</summary>
    private string FocusLeafReport(RadarResult r, int a, int here)
    {
        var parts = new List<string>();
        foreach (QuestLeaf leaf in r.Leaves.Where(l => InTree(l, a)).Take(8))
        {
            string st;
            if (_hardCooldown.TryGetValue(leaf.Key, out long hc) && _bs.ElapsedDays < hc) st = $"硬冷卻到第 {hc} 天";
            else if (Cooling(leaf.Key)) st = $"冷卻到第 {_cooldown[leaf.Key]} 天";
            else
            {
                _influenceWaiting = "";
                _destroyNote = "";
                Target? t = null;
                try { t = Resolve(leaf, here); } catch (Exception ex) { st = "例外 " + ex.Message; }
                st = t != null ? $"可做（{t.Days:F0} 天{(Ready(t) ? "" : "、未準備好")}）" : $"做不動{(_influenceWaiting.Length > 0 ? "：" + _influenceWaiting : _destroyNote.Length > 0 ? "：" + _destroyNote : leaf.Kind == LeafKind.Wait ? "（等待）" : "")}";
                _influenceWaiting = "";
                _destroyNote = "";
            }
            parts.Add($"{leaf.Kind}「{Trim(leaf.Text, 50)}」{st}");
        }
        return parts.Count > 0 ? string.Join("｜", parts) : "（沒有葉子）";
    }

    private void FocusNote(string line)
    {
        if (FocusLog.Count < 200) FocusLog.Add(line);
        if (Log.Count < 20000) Log.Add("[主攻海域] " + line);
    }

    /// <summary>
    /// 挑主攻海域：證的情報位元已設（撿證就緒）＋1000；子樹完成比例 ×300（已經拿到線索的海域優先）；
    /// 目前所在海域＋40；剩下沒完成的子樹事件每個 −3；做得動的最近葉子天數 ×2 扣分（沒有做得動的 −400）。
    /// </summary>
    private void PickFocus(int here, RadarResult r)
    {
        long day = _bs.ElapsedDays;
        var cands = Enumerable.Range(0, Radar.Proofs.Count).Where(a => !ProofHeld(a)).ToList();
        if (cands.Count == 0) return;
        if (cands.All(a => _focusBan.TryGetValue(a, out long until) && day < until)) _focusBan.Clear();
        int curRegion = here < Uw4Constants.TOWN_COUNT ? TownQueries.RegionOf(W, here)
            : Nav.NearestKnownTown(Nav.FleetPos().X, Nav.FleetPos().Y) is int nt && nt >= 0 ? TownQueries.RegionOf(W, nt) : -1;
        int best = -1;
        double bestScore = double.MinValue;
        var notes = new List<string>();
        foreach (int a in cands)
        {
            if (_focusBan.TryGetValue(a, out long until) && day < until) continue;
            HashSet<int> tree = ProofTrees.GetValueOrDefault(a) ?? new HashSet<int>();
            int done = tree.Count(Radar.Live.Completed), total = Math.Max(1, tree.Count);
            double s = 0;
            if ((W.Items[Radar.Proofs[a]].Flags & 1) != 0) s += 1000;
            s += 300.0 * done / total;
            if (a == curRegion) s += 40;
            s -= 3 * (total - done);
            double minDays = double.MaxValue;
            bool anyReady = false;
            bool hasUnbeatableBoss = false;
            bool hasEasyLeaf = false;
            foreach (QuestLeaf leaf in r.Leaves.Where(l => InTree(l, a)))
            {
                if (!Phase43Flags.NoFocus43 && leaf.Kind == LeafKind.DestroyForce && leaf.ForceId is int bf
                    && StrongestFleet(bf) * 1.1 > Nav.War.StrategicPower(bf))
                    hasUnbeatableBoss = true;
                Target? t;
                try { t = Resolve(leaf, here); }
                catch { continue; }
                if (t != null)
                {
                    minDays = Math.Min(minDays, t.Days);
                    if (Ready(t))
                    {
                        anyReady = true;
                        if (leaf.Kind != LeafKind.DestroyForce) hasEasyLeaf = true;
                    }
                }
            }
            s -= minDays == double.MaxValue ? 400 : minDays * 2;
            // Phase 4.3：避免前期衝去撞戰力還打不贏的大 Boss 海域（如伍丁第 4 天先主攻巴夏軍 7,566 所在的地中海，卡死 1,735 天）。
            if (!Phase43Flags.NoFocus43)
            {
                if (minDays < double.MaxValue && !anyReady) s -= 120;
                if (hasUnbeatableBoss && !hasEasyLeaf) s -= 140;
            }
            notes.Add($"{a}:{s:F0}（子樹 {done}/{tree.Count}{(minDays == double.MaxValue ? "、無可做葉子" : $"、最近 {minDays:F0} 天")}）");
            if (s > bestScore)
            {
                bestScore = s;
                best = a;
            }
        }
        if (best < 0) return;
        _focus = best;
        _focusSince = day;
        _focusProgressDay = day;
        _focusSig = FocusSig(best, r);
        _focusIdleSince = null;
        FocusNote($"第 {day} 天 主攻海域 → {best}（{_bs.Data.Texts.ItemName(Radar.Proofs[best])}#{Radar.Proofs[best]}）；評分 {string.Join("、", notes)}");
    }

    /// <summary>港內順手投資／宣戰：主攻海域以外的大海域勢力值葉子不灌（錢集中在主攻海域）。</summary>
    private bool FocusAllows(QuestLeaf leaf) => _focus < 0 || !FocusActive || InTree(leaf, _focus) || leaf.Region == _focus || _focusIdleSince != null;

    /// <summary>
    /// 主攻海域的限制何時生效：存款 ≥ 30 萬（有能力大額灌注、宣戰）。之前照一般挑法（近的順手做、跑商滾雪球）——
    /// Phase 3.7 第一、二版從第 2 天就鎖定主攻海域，早期大半時間在等「主攻海域的長程目標」而只跑商，資金成長只剩原本的三分之一。
    /// </summary>
    private bool FocusActive => (_bs.Gold >= 300000 || (ForcedFocusRegion != null && _bs.ShipCount >= 5 && _bs.Gold >= 150000)) && !NoFocus;

    private static readonly bool NoFocus = Environment.GetEnvironmentVariable("UW4BOT_NOFOCUS") == "1";
    /// <summary>duet: go for every quest leaf as soon as gold covers supplies (HM_EAGER=1, HM_EAGER_GOLD).</summary>
    private static readonly bool Eager = Environment.GetEnvironmentVariable("HM_EAGER") == "1";
    private static readonly long EagerGold = long.TryParse(Environment.GetEnvironmentVariable("HM_EAGER_GOLD"), out long eg) ? eg : 20000;

    // ───────────────────────── ITacticalGoal：港內決定下一段 ─────────────────────────

    public GoalDecision? Evaluate(PlayerContext ctx)
    {
        int here = ctx.CurrentTown;
        CheckActiveAtPort(here);
        // Phase 3.8：港內重新規劃時作戰行動先放下（攻港前先靠到該港的話，下一次選定會從港口直接出擊）。
        if (_op != null)
        {
            _op = null;
            Combat.Clear();
        }
        // 錢太少：先讓跑商撐住（存錢也是 HTN 的一個子任務）。
        if (_bs.Gold < 6000 && !SuppressNonEndingWork) return Yield("錢少於 6000，先跑商");
        if (MacroOverrideGoal?.Invoke(ctx) is GoalDecision mg) return mg;
        if (MacroYieldToTrade && !SuppressNonEndingWork) return Yield("Macro: TRADE_MERCHANT");
        if (!SuppressNonEndingWork && RecallTrip(here) is GoalDecision rc) return rc;
        if (!SuppressNonEndingWork && !(!Phase44Flags.NoRush44 && EndgameRush) && GunHunt(here) is GoalDecision gh) return gh;
        Target? t = Choose(here, atSea: false);
        if (t != null && !Ready(t))
        {
            // Phase 3.7：最優先的（多半是主攻海域的）長程目標還沒準備好時，先做「已經準備好」的次佳目標（近的順手事），
            // 不要整段時間只跑商——Phase 3.7 第一版主攻海域 0 時 1358 天只選了 12 次葉子。
            Target? alt = Choose(here, atSea: false, filter: Ready);
            if (alt == null)
            {
                _gateSince ??= _bs.ElapsedDays;
                return Yield($"長程主線（{t.Leaf.Kind} 約 {t.Days:F0} 天：{Trim(t.Leaf.Text, 60)}）先跑商壯大艦隊（船 {_bs.ShipCount}、金 {_bs.Gold:N0}）");
            }
            t = alt;
        }
        if (t != null) _gateSince = null;
        if (t != null && TooLong(t))
        {
            Fail(t.Leaf, $"連續追了 {_bs.ElapsedDays - _leafSince[t.Leaf.Key]} 天還沒完成（多半是到不了：航程、補給或沿途港口不足）");
            _leafSince.Remove(t.Leaf.Key);
            return Yield("目標追太久，冷卻後先跑商");
        }
        if (t == null)
        {
            RadarResult r = Scan();
            string why = r.Leaves.Count == 0 ? "雷達沒有葉子" : $"葉子 {r.Leaves.Count} 個都在冷卻／等待／缺錢（{string.Join("；", r.Leaves.Take(3).Select(l => l.Kind + ":" + Trim(l.Text, 40)))}）";
            if (_influenceWaiting.Length > 0) why += "；" + _influenceWaiting;
            _influenceWaiting = "";
            if (_destroyNote.Length > 0) why += "；" + _destroyNote;
            _destroyNote = "";
            return Yield(why);
        }
        return Commit(t, here);
    }

    // ───────────────────────── Phase 4.1：召回地方艦隊提督 ─────────────────────────

    private long _recallTripDay = -999;

    /// <summary>
    /// 主線前緣事件卡在「X 屬玩家勢力，且沒被派去帶別支本勢力艦隊」而 X 正在帶地方艦隊 → 去那支艦隊停的港（或它的委任港），
    /// 靠港時 PortManager 走船塢「解散地方艦隊」召回（120 天內只專程跑一次）。
    /// </summary>
    private GoalDecision? RecallTrip(int here)
    {
        if (Phase41Flags.NoProxy41 || here >= Uw4Constants.TOWN_COUNT || _bs.ElapsedDays - _recallTripDay < 120) return null;
        if (Base.Port.RecallWanted() is not (int fid, int rt) || rt == here) return null;
        string? name = _bs.Data.Texts.FindPerson(W.Fleets[fid].CommanderPersonId)?.FullName;
        if (name == null || SafeScan() is not RadarResult r || !r.Pending.Any(pe => !pe.Ready && pe.Unmet.Any(u => u.Contains(name) && u.Contains("屬玩家勢力")))) return null;
        if (Planner.Days(here, rt) > 40) return null;
        _recallTripDay = _bs.ElapsedDays;
        _bs.P41.Add("proxy.recalltrip");
        if (Log.Count < 20000) Log.Add($"[地方艦隊] 第 {_bs.ElapsedDays} 天 主線卡在 {name} 帶著地方艦隊 #{fid} → 去 {_bs.TownName(rt)} 解散召回");
        int hop = HopTown(here, rt);
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(W, hop, hop == rt ? "召回地方艦隊提督" : $"召回中繼（往 {_bs.TownName(rt)}）"), 1e6, $"召回地方艦隊提督 {name}");
    }

    // ───────────────────────── Phase 4.0：換砲遠征 ─────────────────────────

    private int _gunHuntTarget = -1;
    private long _gunHuntNext;
    private long _gunHuntUntil;
    private readonly Dictionary<int, long> _gunHuntDone = new();

    /// <summary>
    /// 主線要靠海戰破局、資金充裕（≥ 130 萬；有地方艦隊 ≥ 90 萬），大型船還沒有重加農（#4，武裝 ≥ 5000）／連射砲（#5，武裝 ≥ 7000；存款 ≥ 250 萬才追）→
    /// 主動去最近的已知高武裝造船港（25 天內）讓戰艦改造整隊換砲。到了港由 PortManager.PlanWarRefit 照常規劃（換砲可略過 120 天改造鎖）。
    /// </summary>
    private GoalDecision? GunHunt(int here)
    {
        if (Phase40Flags.NoGunHunt || here >= Uw4Constants.TOWN_COUNT) return null;
        if (_gunHuntTarget == here) { _gunHuntDone[here] = _bs.ElapsedDays; _gunHuntTarget = -1; _gunHuntNext = _bs.ElapsedDays + (Phase41Flags.NoFleet ? 0 : 60); return null; }
        // Phase 4.1：遠征全域冷卻 60 天（v2 伍丁 1,000 天內在 10 個港之間來回遠征）。
        if (_gunHuntTarget < 0 && _bs.ElapsedDays < _gunHuntNext) return null;
        if (_gunHuntTarget >= 0 && _bs.ElapsedDays < _gunHuntUntil && !Planner.Avoided(_gunHuntTarget))
        {
            int hop0 = HopTown(here, _gunHuntTarget);
            return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(W, hop0, hop0 == _gunHuntTarget ? "換砲遠征" : $"換砲遠征中繼（往 {_bs.TownName(_gunHuntTarget)}）"), 1e6, $"換砲遠征：去 {_bs.TownName(_gunHuntTarget)}（武裝 {W.Towns[_gunHuntTarget].MilitaryDev}）");
        }
        _gunHuntTarget = -1;
        if (Base.Port.WarRefitWanted?.Invoke() != true) return null;
        bool f41 = !Phase41Flags.NoFleet;
        long gate = f41 ? (Base.Port.ActiveProxyFleets() > 0 ? 800000 : 1000000) : Base.Port.ActiveProxyFleets() > 0 ? 900000 : 1300000;
        if (_bs.Gold < gate) return null;
        var big = _bs.PlayerShips.Where(s => R.Ships.SizeClass(s) == 2).ToList();
        // Phase 4.1/4.3：艦隊裡還有非頂級船 → 去造得出頂級戰艦的港；但若已經成形 5 艘大型連射砲 #5 主力艦（RapidGunShips ≥ 3），
        // 不再為替換巨型阿拉伯船／大型中國帆船反覆跑換砲遠征（修伍丁 S8 已有 5 艘 4 砲台連射砲卻連續遠征 38 趟錯失 7/7）。
        int weakDur = _bs.PlayerShips.Count() > 0 ? _bs.PlayerShips.Min(s => (int)R.Ships.TypeOf(s).DurabilityHp) : 999;
        // V5：一旦已有 ≥3 艘連射砲 #5 主力戰艦且滿編 ≥4 艘大船，戰力已穩壓全遊戲 NPC 與城防；
        // 禁止自動「換砲遠征」(score=1e6) 把艦隊從新大陸跨大西洋拉回塞爾維亞 300～500 天！需要追加升級交由上層 UpgradeWarFleet 決定。
        if (!Phase43Flags.NoCombat43 && Nav.War.RapidGunShips() >= 3 && big.Count >= 4) return null;
        bool rapidDone = !Phase43Flags.NoCombat43 && Nav.War.RapidGunShips() >= 3 && big.Count >= 5 && big.All(s => s.CannonId >= 5);
        bool needTop = f41 && !rapidDone && _bs.Gold >= 1000000 && (_bs.ShipCount < 5 || _bs.PlayerShips.Any(s => !PortManager.TopShipTypes.Contains(s.ShipTypeId)));
        if (big.Count < 3 && !needTop) return null;
        int want = _bs.Gold >= (!Phase43Flags.NoCombat43 && Base.Port.ActiveProxyFleets() >= 1 ? 800000
            : !Phase42Flags.NoRapid42 && Base.Port.ActiveProxyFleets() >= 2 ? 1000000
            : !Phase41Flags.NoRapidKite ? 1500000 : f41 ? 2000000 : 2500000) ? 5 : 4;
        bool needGun = big.Count >= 3 && !big.All(s => s.CannonId >= want);
        if (!needGun && !needTop) return null;
        int needMil = want == 5 ? 7000 : 5000;
        bool has7000 = needMil < 7000 || Planner.KnownTowns().Any(t => Planner.HasShipyard(t) && W.Towns[t].MilitaryDev >= 7000);
        // Phase 4.1b/4.2：想裝連射砲 #5 但全圖還沒任何港武裝 ≥ 7000 → 先找武裝 4500..6999 且可軍事投資的高武裝造船港去推過 7000（月底轉成武裝度）。
        int boostMin = Phase42Flags.NoRapid42 ? 5500 : 4500;
        bool CanBoost7000(int t) => !Phase41Flags.NoRapidKite && want == 5 && !has7000 && Planner.HasShipyard(t)
            && (W.Towns[t].FacilityBitmask & ((1u << 6) | (1u << 7))) != 0 && (W.Towns[t].TownFlags & 4) == 0
            && W.Towns[t].MilitaryDev >= boostMin && W.Towns[t].MilitaryDev < 7000 && W.Towns[t].MilitaryInvestAccum < 120000
            && (W.Towns[t].ForceShares[0].ForceId == W.PlayerForceId || W.Towns[t].ForceShares[0].SharePercent < 100);
        bool TopHere(int t)
        {
            if (!needTop || !Planner.HasShipyard(t)) return false;
            // Phase 4.1b：還沒裝滿目標砲時，不要為了買船跑去低武裝港（如武裝 1150 的伯南布哥），避免和 7000 軍港來回折返跑 10 趟。
            if (!Phase41Flags.NoRapidKite && needGun && W.Towns[t].MilitaryDev < 4500) return false;
            try { return R.Shipyard.StandardShipChoices(t).Any(c => c.Enabled && PortManager.TopShipTypes.Contains(c.ShipTypeId) && R.Ships.TypeOf(new Ship { ShipTypeId = (byte)c.ShipTypeId }).DurabilityHp >= weakDur + 8); }
            catch { return false; }
        }
        bool Good(int t) => (needGun && Planner.HasShipyard(t) && W.Towns[t].MilitaryDev >= needMil) || CanBoost7000(t) || TopHere(t);
        if (Good(here)) return null;
        int best = -1;
        double bestDays = !Phase43Flags.NoCombat43 && want == 5 && _bs.Gold >= 1000000 && Nav.War.RapidGunShips() < 3
            ? Math.Min(60, Planner.MaxTripDays() * 2.5)
            : !Phase42Flags.NoRapid42 && want == 5 && _bs.Gold >= 1200000
                ? Math.Min(50, Planner.MaxTripDays() * 2.2)
                : Math.Min(f41 && _bs.Gold >= 2000000 ? 40 : 25, Planner.MaxTripDays() * 1.6);
        foreach (int t in Planner.KnownTowns())
        {
            if (t == here || Planner.Avoided(t) || !Good(t)) continue;
            if (_gunHuntDone.TryGetValue(t, out long dd) && _bs.ElapsedDays - dd < 240) continue;
            double days = Planner.Days(here, t);
            if (days < bestDays)
            {
                bestDays = days;
                best = t;
            }
        }
        if (best < 0) return null;
        _gunHuntTarget = best;
        _gunHuntUntil = _bs.ElapsedDays + 90;
        _bs.P40.Add("gunhunt.trips");
        _bs.P40.Note($"第 {_bs.ElapsedDays} 天 換砲遠征：{_bs.TownName(here)} → {_bs.TownName(best)}（武裝 {W.Towns[best].MilitaryDev}、約 {bestDays:F0} 天；要大砲 #{want}、金 {_bs.Gold:N0}）");
        if (Log.Count < 20000) Log.Add($"[換砲遠征] 第 {_bs.ElapsedDays} 天 {_bs.TownName(here)} → {_bs.TownName(best)}（武裝 {W.Towns[best].MilitaryDev}、約 {bestDays:F0} 天，要大砲 #{want}）");
        int hop = HopTown(here, best);
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(W, hop, hop == best ? "換砲遠征" : $"換砲遠征中繼（往 {_bs.TownName(best)}）"), 1e6, $"換砲遠征：去 {_bs.TownName(best)}（武裝 {W.Towns[best].MilitaryDev}）");
    }

    private long? _gateSince;
    private readonly Dictionary<string, long> _leafSince = new();
    private int _leafSinceInfluence;
    private double _leafSinceEst;

    /// <summary>
    /// 長程主線的準備度（HTN 的「準備戰力與資金」前置任務）：8 天內的短程隨時做；更遠的要先有 3 艘船、4 萬金；
    /// 被這條擋超過 300 天就放寬（艦隊一直長不大也不能永遠不推主線）。
    /// </summary>
    /// <summary>Phase 4.1：7 顆霸者之證都到手（直衝官方結局）。</summary>
    private bool EndgameRush => !Phase41Flags.NoEndgame && Radar.Proofs.Count > 0 && Radar.Proofs.All(p => ProofDays.ContainsKey(p) || Radar.Live.ItemHeld(p));

    private bool Ready(Target t)
    {
        if (t.Days <= 8) return true;
        if (Eager) return _bs.Gold >= EagerGold;
        if (EndgameRush) return _bs.Gold >= 10000;
        // Phase 3.7：霸者之證的情報位元已設＝最後一步，有補給錢就出發撿證。
        if (ProofSearchRegion(t.Leaf) >= 0) return _bs.Gold >= 20000;
        // 已經在途中的長程目標（上一次就選它）：只要錢還夠補給就繼續，不要在好望角前一站被「存錢」拉回地中海。
        if (t.Leaf.Key == _committedKey) return _bs.Gold >= 10000;
        if (_gateSince is long since && _bs.ElapsedDays - since > 500) return true;
        // V5.13 刀 3：已有地方艦隊（≥8 萬）或已滿 5 船（≥15 萬）即放行主線，不再被 40 萬門檻拖回去跑商。
        if (FastEconomyReady && ForcedFocusRegion != null && _bs.ShipCount >= 4
            && ((Base.Port.ActiveProxyFleets() >= 1 && _bs.Gold >= 80000) || (_bs.ShipCount >= 5 && _bs.Gold >= 150000)))
            return true;
        // 已滿編 5 艘船且已有地方艦隊穩定現金流時，不再被後期 40 萬門檻卡住長程任務。
        if (ForcedFocusRegion != null && _bs.ShipCount >= 5 && Base.Port.ActiveProxyFleets() >= 1 && _bs.Gold >= 150000)
            return true;
        // Phase 3.5：像人類一樣先把雪球滾起來——遠程主線（繞好望角、去東亞找女侍……）一趟動輒半年、船艙空著，
        // 第一版只要 3 艘船、4 萬金就出發，結果十年都在環遊世界、金錢在 3～6 萬打轉。改成艦隊滿編（≥4 艘）且存到經濟門檻才出遠門。
        return _bs.ShipCount >= 4 && _bs.Gold >= EconomyTarget;
    }

    /// <summary>出遠門前的存款門檻：15 萬起，越後期越高（主線後段要大額投資、換戰艦）。</summary>
    private long EconomyTarget => Math.Min(400000, 150000 + 50L * _bs.ElapsedDays);

    /// <summary>Phase 4.4：7/7 集齊後屬於結局必經鏈的葉子（禁止跨洲返航途中被 TooLong／CountCommit 誤冷卻）。</summary>
    private bool IsEndingChain(QuestLeaf leaf) => !Phase44Flags.NoRush44 && EndgameRush && leaf.For != null
        && (leaf.For.EventNumber == Radar.EndingEvent || Radar.Closure.Must.Contains(leaf.For.Seq));

    /// <summary>同一個葉子連續 150 天都還是首選卻沒完成：判定到不了。</summary>
    private bool TooLong(Target t)
    {
        if (IsEndingChain(t.Leaf)) return false;
        foreach (string k in _leafSince.Keys.Where(k => k != t.Leaf.Key).ToList()) _leafSince.Remove(k);
        if (!_leafSince.TryGetValue(t.Leaf.Key, out long since))
        {
            _leafSince[t.Leaf.Key] = since = _bs.ElapsedDays;
            _leafSinceInfluence = t.Leaf.Region is int r0 ? Influence.Current(r0) : 0;
            _leafSinceEst = t.Days;
        }
        // Phase 4.0：遠程目標（例：斯德哥爾摩買長袍送到大阪，航線 250 天）的期限＝Max(150, 估計天數×1.6＋30)；3.9 固定 150 天，送禮永遠半路被判「到不了」。
        double limit = Phase40Flags.NoLongCommit ? 150 : Math.Max(150, _leafSinceEst * 1.6 + 30);
        if (_bs.ElapsedDays - since <= limit) return false;
        // 衝勢力值一直有進展（150 天內勢力值有上升）：重新計時，不算追太久。
        if (t.Leaf.Kind == LeafKind.GainShare && t.Leaf.Region is int r1 && Influence.Current(r1) > _leafSinceInfluence)
        {
            _leafSince[t.Leaf.Key] = _bs.ElapsedDays;
            _leafSinceInfluence = Influence.Current(r1);
            return false;
        }
        return true;
    }

    private readonly Dictionary<(int, int), int> _nearestTownCache = new();

    private static double SeaPathPixels(PassMap map, int fx, int fy, int tx, int ty)
    {
        if (map.LineClear((fx, fy), (tx, ty))) return PassMap.PixelDistance(fx, fy, tx, ty);
        var path = map.FindPath(fx, fy, tx, ty, maxExpand: 80_000);
        if (path is not { Count: > 1 }) return double.MaxValue;
        double sum = 0;
        for (int i = 1; i < path.Count; i++) sum += PassMap.PixelDistance(path[i - 1].X, path[i - 1].Y, path[i].X, path[i].Y);
        return sum;
    }

    private int NearestTown(int x, int y)
    {
        if (Phase43Flags.NoCommit43)
        {
            int best0 = -1;
            double bd0 = double.MaxValue;
            for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
            {
                if (!TownQueries.IsActive(W, t)) continue;
                double d = PassMap.PixelDistance(x, y, W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY);
                if (d < bd0) { bd0 = d; best0 = t; }
            }
            return best0;
        }
        var key = (x >> 5, y >> 5);
        if (_nearestTownCache.TryGetValue(key, out int cached) && cached < W.Towns.Length && TownQueries.IsActive(W, cached))
            return cached;
        var top = new List<(int Town, double Dist)>(96);
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            double d = PassMap.PixelDistance(x, y, W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY);
            top.Add((t, d));
        }
        if (top.Count == 0) return -1;
        top.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        PassMap map = PassMap.Shared(R.Sailing);
        int best = top[0].Town;
        // Phase 4.3k（跨半島／地峽修正）：僅當直線最近港的實海路長度遠大於直線距離（> 1.8 倍，確實被半島／地峽隔開，
        // 如貝魯特跨安那托利亞→黑海 #149），且另有前 6 近港的實海路縮短到 65% 以內（如伊斯坦堡），才切換錨港，不干擾正常沿岸。
        if (!map.LineClear((W.TownStatics[best].SeaEntryX, W.TownStatics[best].SeaEntryY), (x, y)))
        {
            double d0 = SeaPathPixels(map, W.TownStatics[best].SeaEntryX, W.TownStatics[best].SeaEntryY, x, y);
            if (d0 > top[0].Dist * 1.8)
            {
                double bestSea = d0;
                for (int i = 1; i < Math.Min(6, top.Count); i++)
                {
                    int t = top[i].Town;
                    double sd = SeaPathPixels(map, W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY, x, y);
                    if (sd < bestSea && sd < d0 * 0.65) { bestSea = sd; best = t; }
                }
            }
        }
        if (_nearestTownCache.Count > 512) _nearestTownCache.Clear();
        _nearestTownCache[key] = best;
        return best;
    }

    /// <summary>
    /// 往遠港分段：沿 sail_routes 最短航線，挑累計航程在補給範圍 60% 內最遠的港（已知或未發現都可以——順路開圖）；
    /// 目的港本身就在範圍內則直接去。
    /// </summary>
    private int HopTown(int here, int target)
    {
        if (here >= Uw4Constants.TOWN_COUNT || here == target) return target;
        double range = Planner.MaxTripDays();
        if (Planner.Days(here, target) <= range * 0.8) return target;
        // Phase 4.1h：以「滿補給續航 × 規劃航速 × 0.72」為單段上限求安全航線（避開布利斯特↔哈瓦那 9347px、拉斯帕馬斯↔聖約翰 5597px、綠角↔卡恩內 4078px 等斷糧大洋段）。
        double safeLegPx = (range / 0.7) * Math.Max(60, Nav.PlanPixelsPerDay) * 0.72;
        var path = Phase41Flags.NoRapidKite
            ? _bs.Data.Texts.SailRoutes.Path(here, target)
            : Uw4.Bot.Nav.RouteDistance.SafePath(W, _bs.Data.Texts.SailRoutes, here, target, safeLegPx, t => !Nav.IsHostileMonopoly(t));
        if (path is not { Count: > 0 }) return target;
        int cur = here, hop = -1, first = -1;
        double acc = 0;
        foreach (var r in path)
        {
            int next = Uw4.Core.Sailing.SailRoutes.OtherEnd(r, cur);
            if (next < 0) break;
            acc += r.Length / Nav.PlanPixelsPerDay + 1;
            // Phase 3.8：備援的「第一站」也要是已啟用的港（赫德拉姆劇本的班加西未啟用，拿它當中繼在入口外打轉到斷糧）。
            bool canStop = next < Uw4Constants.TOWN_COUNT && TownQueries.IsActive(W, next) && (next == target || !Nav.IsHostileMonopoly(next));
            if (first < 0 && canStop) first = next;
            if (acc > range * 0.6) break;
            if (canStop && !Planner.Avoided(next)) hop = next;
            cur = next;
        }
        if (hop < 0) hop = first;
        return hop >= 0 ? hop : target;
    }

    private long _lastYieldLog = -999;

    private GoalDecision? Yield(string why)
    {
        if (_bs.ElapsedDays - _lastYieldLog >= 30 && Log.Count < 20000)
        {
            _lastYieldLog = _bs.ElapsedDays;
            Log.Add($"[主線等待] 第 {_bs.ElapsedDays} 天（主攻海域 {_focus}、金 {_bs.Gold:N0}、船 {_bs.ShipCount}）：{why}");
        }
        CurrentGoal = "跑商（" + why + "）";
        _active = null;
        return null;
    }

    private string _committedKey = "";
    private int _influenceAtCommit;
    private string _influenceWaiting = "";

    private GoalDecision Commit(Target t, int here)
    {
        _committedKey = t.Leaf.Key;
        _active = t.Leaf;
        _influenceAtCommit = t.Leaf.Region is int cr ? Influence.Current(cr) : 0;
        _activeTown = t.Town ?? -1;
        _activeArrival = _bs.ArrivalSerial;
        _activeSince = _bs.ElapsedDays;
        _activePlays = PlayCount(t.Leaf);
        _searchTries = 0;
        _searchSpot = t.Town == null ? (t.X, t.Y) : null;
        LeafChosen[t.Leaf.Kind] = LeafChosen.GetValueOrDefault(t.Leaf.Kind) + 1;
        CountCommit(t.Leaf, t.Op?.Town is int opt1 && opt1 >= 0 && opt1 < Uw4Constants.TOWN_COUNT ? opt1 : t.Town);
        CurrentGoal = $"{t.Leaf.Kind}：{t.Leaf.Text}（約 {t.Days:F1} 天）";
        if (Log.Count < 20000) Log.Add($"[主線] 第 {_bs.ElapsedDays} 天 選定 {CurrentGoal}");
        if (t.Op != null) return CommitOp(t, here);
        SeaDestination dest;
        if (t.Town is int town)
        {
            int hop = HopTown(here, town);
            dest = SeaDestination.Town(W, hop, hop == town ? "主線" : $"主線中繼（往 {_bs.TownName(town)}）");
            if (hop != town && Log.Count < 20000) Log.Add($"[主線] {_bs.TownName(town)} 超出補給範圍，沿航線先到 {_bs.TownName(hop)}");
        }
        else
        {
            int anchor = here < Uw4Constants.TOWN_COUNT ? NearestTown(t.X, t.Y) : -1;
            int hop = anchor >= 0 ? HopTown(here, anchor) : -1;
            // Phase 3.7：海面目標不是「從這裡直接去得了」（超過補給範圍的 35%）而且離錨港比離這裡近得多 → 先到錨港（離目標最近的港），
            // 再從錨港出海探索。第一版在馬斯喀特↔荷姆玆來回 30 天：直接出海估 28 天＞可航行 17 天，防餓死改去「任何較近的港」（往回的荷姆玆）。
            (int hx0, int hy0) = Here(here);
            bool viaAnchor = anchor >= 0 && anchor != here
                && DaysTo(hx0, hy0, t.X, t.Y) > Planner.MaxTripDays() * 0.35
                && PassMap.PixelDistance(W.TownStatics[anchor].SeaEntryX, W.TownStatics[anchor].SeaEntryY, t.X, t.Y) + 150 < PassMap.PixelDistance(hx0, hy0, t.X, t.Y);
            if (!Phase43Flags.NoCommit43 && !viaAnchor && anchor >= 0 && anchor != here)
            {
                PassMap map = PassMap.Shared(R.Sailing);
                if (!map.LineClear((hx0, hy0), (t.X, t.Y)))
                {
                    double dDirect = PassMap.PixelDistance(hx0, hy0, t.X, t.Y);
                    double dHere = SeaPathPixels(map, hx0, hy0, t.X, t.Y);
                    double dAnch = SeaPathPixels(map, W.TownStatics[anchor].SeaEntryX, W.TownStatics[anchor].SeaEntryY, t.X, t.Y);
                    if (dHere > dDirect * 1.8 && dAnch < dHere * 0.65) viaAnchor = true;
                }
            }
            dest = anchor >= 0 && (hop != anchor || viaAnchor) ? SeaDestination.Town(W, hop, $"主線中繼（往海面目標，錨港 {_bs.TownName(anchor)}）")
                : HopForPoint(here, t.X, t.Y, t.Leaf.Village != null);
        }
        IReadOnlyDictionary<int, uint>? buys = null;
        if (dest.TownId is int dt && here < Uw4Constants.TOWN_COUNT)
        {
            try { buys = Planner.BuyFor(here, dt); } catch { buys = null; }
        }
        return new GoalDecision(t.Town != null ? GoalKind.GoToTown : GoalKind.GoToSeaCoord, dest, 1e6, "主線：" + t.Leaf.Text) { FacilityId = t.Facility, BuyHere = buys };
    }

    /// <summary>海面座標超出補給範圍：先到「範圍內、離目標最近」的已知港（比現在更近才換）。</summary>
    private SeaDestination HopForPoint(int here, int x, int y, bool isVillage = false)
    {
        (int hx, int hy) = Here(here);
        double range = Planner.MaxTripDays();
        double direct = DaysTo(hx, hy, x, y);
        string tag = isVillage && !Phase42Flags.NoEscape42 ? "主線補給村" : "主線海面目標";
        // Phase 4.2：補給村停靠即補滿 100% 水糧，單程門檻從 0.45 放寬至 0.85（原本科爾夫 #22 需走 18 天被 0.45 門檻永久攔截）。
        if (direct <= range * (isVillage && !Phase42Flags.NoEscape42 ? 0.85 : 0.45)) return new SeaDestination(null, x, y, tag);
        int best = -1;
        double bestD = PassMap.PixelDistance(hx, hy, x, y) - 200;
        foreach (int t in Planner.KnownTowns())
        {
            if (t == here || Planner.Avoided(t)) continue;
            TownStatic st = W.TownStatics[t];
            if (DaysTo(hx, hy, st.SeaEntryX, st.SeaEntryY) > range * 0.8) continue;
            double d = PassMap.PixelDistance(st.SeaEntryX, st.SeaEntryY, x, y);
            if (d < bestD)
            {
                bestD = d;
                best = t;
            }
        }
        return best >= 0 ? SeaDestination.Town(W, best, "主線中繼（往海面目標）") : new SeaDestination(null, x, y, tag);
    }

    /// <summary>靠到主線目標港、港內步驟做完後：葉子還沒完成 → 冷卻並記下原因。</summary>
    private void CheckActiveAtPort(int here)
    {
        if (_active == null || _activeTown < 0 || here != _activeTown || _bs.ArrivalSerial == _activeArrival) return;
        QuestLeaf leaf = _active;
        _active = null;
        if (LeafDone(leaf)) return;
        // 衝勢力值：這趟有灌進去（勢力值上升或剛投入月底轉勢力值的發展度投資）就算有進展，不誤判失敗套 30～60 天冷卻！
        if (leaf.Kind == LeafKind.GainShare && leaf.Region is int rg && (Influence.Current(rg) > _influenceAtCommit || _lastDevInvestDay >= _activeSince)) return;
        // Phase 4.2e：消滅勢力這趟實際擠了它的市佔（或剛寄出宣戰書）就算有進展，不誤判失敗套 240 天冷卻（修伍丁種子 8 坐擁 846 萬金擠完哈瓦那卻停擺 520 天）。
        if (!Phase42Flags.NoSpareFix && leaf.Kind == LeafKind.DestroyForce && leaf.ForceId is int df
            && ((_lastSqueeze.TryGetValue(df, out long sqd) && sqd >= _activeSince) || (!AtWar(df) && _bs.ElapsedDays - _activeSince <= 2))) return;
        if (leaf.Kind == LeafKind.TriggerEvent && leaf.Group == 6) return; // 出港事件：要離港那一刻才掃描，現在判失敗太早
        Fail(leaf, WhyNot(leaf, here), leaf.Kind == LeafKind.TriggerEvent ? leaf.Key + "@" + here : null);
    }

    private bool LeafDone(QuestLeaf leaf) => leaf.Kind switch
    {
        // Phase 3.6：記錄「已完成」在第一次播放後就一直是真（失敗分支也算）；要這次指派之後真的又播了一次才算完成，
        // 否則海上每一步都判「完成 → 重選同一個葉子」（拉斐爾 E321 7,622 次）。
        LeafKind.TriggerEvent when leaf.Recruit && leaf.Person is int rpid => rpid < W.Persons.Length && W.Persons[rpid].ForceId == W.PlayerForceId,
        LeafKind.TriggerEvent => leaf.Seq is int s && Radar.Live.Completed(s) && PlayCount(leaf) > _activePlays,
        LeafKind.SeaSearch or LeafKind.BuyGuildItem => leaf.ItemId is int id && Radar.Live.ItemHeld(id),
        LeafKind.ExploreRuin => leaf.Town is int t && R.Ruins.IsDiscovered(t),
        LeafKind.DestroyForce => leaf.ForceId is int f && W.Forces[f].CapitalTownId == 98,
        LeafKind.ChaseFleet => leaf.Seq is int s2 && Radar.Live.Completed(s2) && PlayCount(leaf) > _activePlays,
        LeafKind.BuyCommodity => leaf.Commodity is int cc && HeldCargo(cc) >= leaf.Slots,
        LeafKind.Subjugate => leaf.ForceId is int sf && sf < W.Forces.Length && W.Forces[sf].OverlordForceId == W.PlayerForceId,
        LeafKind.Barmaid when leaf.GiftRumor => leaf.ItemId is int gift && (W.Items[gift].Flags & 1) != 0,
        LeafKind.Barmaid => leaf.Person is int pid && W.GetPerson(pid).TalkMark >= leaf.Mark,
        _ => false,
    };

    /// <summary>去了卻沒成：用 Core 的觸發檢查與逐條需求說明原因（雷達漏判還是 Core 問題）。</summary>
    private string WhyNot(QuestLeaf leaf, int here)
    {
        if (leaf.Kind == LeafKind.TriggerEvent && leaf.Seq is int seq && leaf.For is EventNode n)
        {
            var key = leaf.Group switch
            {
                4 => Uw4.Core.Events.ScanKey.Dock(here),
                5 => Uw4.Core.Events.ScanKey.Town(here),
                6 => Uw4.Core.Events.ScanKey.Sea(here),
                _ => Uw4.Core.Events.ScanKey.Facility(here, leaf.Facility ?? 0),
            };
            LiveRecord? rec = Radar.Live.Record(seq);
            string check = Radar.Live.Check(seq, key);
            var unmet = Radar.ExplainUnmet(n);
            return $"到了 {_bs.TownName(here)} 仍未觸發：Core 觸發檢查＝{check}、記錄狀態＝{rec}、未滿足：{(unmet.Count > 0 ? string.Join("；", unmet.Take(4)) : "（無）")}";
        }
        return leaf.Kind switch
        {
            LeafKind.BuyGuildItem => $"公會沒買成（持有 {_bs.Gold} 金、陳列 {string.Join(",", R.Guild.StockOf(here))}）",
            LeafKind.Barmaid => $"女侍說服標記沒升（目前 {(leaf.Person is int pp ? W.GetPerson(pp).TalkMark : -1)}，金 {_bs.Gold}）",
            LeafKind.ExploreRuin => $"遺跡沒發現（招牌位元 {W.Towns[here].FacilityBitmask:X}、怒氣旗標 {(W.Towns[here].TownFlags & 4) != 0}）",
            _ => "沒有進展",
        };
    }

    // ───────────────────────── 港內步驟 ─────────────────────────

    private IReadOnlyList<QuestPortStep> PortSteps(int town)
    {
        var steps = new List<QuestPortStep>();
        if (town >= Uw4Constants.TOWN_COUNT || town >= W.Towns.Length) return steps;
        RadarResult r = Scan();
        if (r.EndingDone) return steps;
        var closureEvents = new HashSet<int>(Radar.Closure.All.Keys.Select(s => Radar.Graph.BySeq[s].EventNumber));
        foreach (int s in Radar.Closure.All.Keys) if (Radar.Live.Record(s) is LiveRecord lr && lr.CurrentEventNumber != 0) closureEvents.Add(lr.CurrentEventNumber);
        uint bits = W.Towns[town].FacilityBitmask;
        // Phase 3.6：雷達判定「必經分支條件還沒滿足」的事件（Core 觸發檢查會過、但進去只會播失敗分支），順手觸發也要略過。
        var notReady = new HashSet<int>(r.Pending.Where(x => !x.Ready).Select(x => x.Node.EventNumber));
        // 1. 本港就緒的主線事件（Core 預檢 EventsAtFacility）：低成本順手觸發。
        for (int f = 0; f <= 11; f++)
        {
            if (f == 3 || (bits & (1u << f)) == 0) continue; // 碼頭最後出港時本來就會進
            IReadOnlyList<int> evs;
            try { evs = Radar.Live.EventsAtFacility(town, f); }
            catch { continue; }
            int? ev = evs.FirstOrDefault(e => closureEvents.Contains(e) && !EventBlocked(e) && !notReady.Contains(e), -1) is int e2 && e2 >= 0 ? e2 : null;
            if (ev != null) steps.Add(new QuestPortStep(QuestStepKind.Enter, f, $"觸發主線 {Radar.Graph.Ev(ev.Value)}"));
            else if (!Phase43Flags.NoCombat43)
            {
                // Phase 4.3（七主角通用）：本港設施剛好有免費同伴加入事件就緒 → 順手進設施免費招募（0 航程、補地方艦隊提督人力）。
                int rec = evs.FirstOrDefault(e => Radar.RecruitEventNumbers.TryGetValue(e, out int rpid) && rpid < W.Persons.Length && W.Persons[rpid].ForceId != W.PlayerForceId && !EventBlocked(e), -1);
                if (rec >= 0) steps.Add(new QuestPortStep(QuestStepKind.Enter, f, $"順手招募同伴 {Radar.Graph.Ev(rec)}"));
            }
        }
        // 1b. 順路免費直收關鍵主線夥伴：嘉定 #81 交易所收查理 #21（免繞路里斯本）；亞力山卓 #25 酒館收謝爾 #37（秒解地中海＋印度洋）。
        if (W.ProtagonistId == 5)
        {
            if (town == 81 && (bits & (1u << 1)) != 0 && 21 < W.Persons.Length && W.Persons[21].ForceId != W.PlayerForceId)
                steps.Add(new QuestPortStep(QuestStepKind.Enter, 1, "順手進嘉定交易所收查理 #21"));
            if (town == 25 && (bits & (1u << 4)) != 0 && 37 < W.Persons.Length && W.Persons[37].ForceId != W.PlayerForceId)
                steps.Add(new QuestPortStep(QuestStepKind.Enter, 4, "順手進亞力山卓酒館收謝爾 #37"));
        }
        // 1c. 順路預購公會遺跡地圖／關鍵道具（0 繞路、避免後期跨海折返）
        if (PrebuyGuildItems.Count > 0 && (bits & (1u << 5)) != 0 && Spendable >= 15000)
        {
            try
            {
                foreach (int itemId in R.Guild.StockOf(town))
                {
                    if (PrebuyGuildItems.Contains(itemId) && !Radar.Live.ItemHeld(itemId))
                        steps.Add(new QuestPortStep(QuestStepKind.GuildBuy, 5, $"順路預購公會地圖 #{itemId}", itemId));
                }
            }
            catch { }
        }
        // 2. 雷達葉子落在本港的（＋資金充裕時主動發展自己的保護港）
        foreach (QuestLeaf leaf in r.Leaves.Concat(ProtectedPortLeaves()).Concat(GearLeaves()))
        {
            if (Cooling(leaf.Key)) continue;
            switch (leaf.Kind)
            {
                case LeafKind.TriggerEvent when leaf.Group == 5 && leaf.Towns?.Contains(town) == true:
                    {
                        int f = new[] { 4, 8, 1, 2, 0 }.FirstOrDefault(x => (bits & (1u << x)) != 0, -1);
                        if (f >= 0) steps.Add(new QuestPortStep(QuestStepKind.Enter, f, $"回街上再掃一次城鎮事件（{leaf.Text}）"));
                        break;
                    }
                case LeafKind.TriggerEvent when EventBlocked(leaf):
                    break;
                case LeafKind.TriggerEvent when leaf.Group == 7 && leaf.Facility is int lf && leaf.Towns?.Contains(town) == true:
                    steps.Add(new QuestPortStep(QuestStepKind.Enter, lf, leaf.Text));
                    break;
                case LeafKind.BuyGuildItem when leaf.Town == town && leaf.ItemId is int item && Spendable >= leaf.Gold:
                    steps.Add(new QuestPortStep(QuestStepKind.GuildBuy, 5, leaf.Text, item));
                    break;
                case LeafKind.Barmaid when leaf.Town == town:
                    steps.Add(new QuestPortStep(QuestStepKind.Drink, 4, leaf.Text, leaf.ItemId));
                    break;
                case LeafKind.ExploreRuin when leaf.Town == town && leaf.Facility is int rf:
                    steps.Add(new QuestPortStep(QuestStepKind.Enter, rf, leaf.Text));
                    break;
                case LeafKind.DevelopProtectedPort when leaf.Town == town && Spendable >= 30000:
                    Develop(town, leaf, steps);
                    break;
                case LeafKind.DestroyForce when leaf.ForceId is int wf0 && !AtWar(wf0):
                    if (WarReady(out _) && (DestroyFeasible(wf0, out _) || AttritionOk(wf0, out _)) && !LetterCooling(4, wf0) && !Base.Port.ProxySiegeRisk(wf0) && Base.Port.LetterPossible(town, 4, wf0))
                        steps.Add(new QuestPortStep(QuestStepKind.Letter, 5, "宣戰布告（為了擠市佔消滅它）：" + leaf.Text, 4, wf0));
                    break;
                case LeafKind.DestroyForce when Spendable >= 80000 && _bs.ShipCount >= 4 && leaf.ForceId is int force && W.Towns[town].ForceShares.Any(s => s.ForceId == force && s.SharePercent > 0):
                    {
                        int before = steps.Count;
                        Influence.Steps(town, "擠市佔消滅勢力：" + leaf.Text, () => (long)(Spendable * 0.85), steps, 10);
                        if (steps.Count > before) _lastSqueeze[force] = _bs.ElapsedDays;
                        break;
                    }
                case LeafKind.BuyCommodity when leaf.Commodity is int cc && HeldCargo(cc) < leaf.Slots && SellsCommodity(town, cc):
                    {
                        if (Planner.Share(town) <= 0)
                        {
                            Town tw = W.Towns[town];
                            int pal = (tw.FacilityBitmask & (1u << 6)) != 0 ? 6 : (tw.FacilityBitmask & (1u << 7)) != 0 ? 7 : -1;
                            if (pal < 0 || !Planner.Contractable(town)) break;
                            steps.Add(new QuestPortStep(QuestStepKind.Contract, pal, "簽約（為了買主線要的商品）：" + leaf.Text, Amount: (int)Math.Min(Spendable / 4, Planner.ContractFee(town) * 5L)));
                        }
                        steps.Add(new QuestPortStep(QuestStepKind.BuyCargo, 1, leaf.Text, cc, leaf.Slots));
                        break;
                    }
                // 不必攻城：已照面的主線敵手若在本海域有獨佔港或僅剩少量份額，可從友港依法散布壞話。
                case LeafKind.DestroyForce when leaf.ForceId is int foe && AtWar(foe) && !SpareForces(r).Contains(foe)
                     && (bits & (1u << PortManager.FacilityTavern)) != 0 && Spendable >= 6000
                     && R.Schemes.Scheming() >= 150 && R.Schemes.RegionRivals(town).Contains(foe):
                    {
                        int target = R.Schemes.PlanTowns(foe, town)
                            .Where(t => ShareIn(t, foe) <= 6 || (Planner.Share(t) == 0 && !Planner.Contractable(t)))
                            .OrderBy(t => ShareIn(t, foe)).FirstOrDefault(-1);
                        if (target >= 0) steps.Add(new QuestPortStep(QuestStepKind.Rumor, PortManager.FacilityTavern, leaf.Text, foe, target));
                        break;
                    }
                case LeafKind.Subjugate when leaf.ForceId is int sjf && SubjugateKind(sjf, out _) is int sk && sk >= 0 && !LetterCooling(sk, sjf) && Base.Port.LetterPossible(town, sk, sjf):
                    steps.Add(new QuestPortStep(QuestStepKind.Letter, 5, (sk == 5 ? "威壓：" : "親善交歡（先把友好度拉高再威壓）：") + leaf.Text, sk, sjf));
                    break;
                case LeafKind.GainShare when leaf.Region is int rgw && FocusAllows(leaf) && _warFor.TryGetValue(leaf.Key, out int warF) && !AtWar(warF) && WarReady(out _)
                                              && !LetterCooling(4, warF) && !Base.Port.ProxySiegeRisk(warF) && Base.Port.LetterPossible(town, 4, warF):
                    steps.Add(new QuestPortStep(QuestStepKind.Letter, 5, $"宣戰布告（海域 {rgw} 空額不足，讓它的佔有率擠得動）：{leaf.Text}", 4, warF));
                    break;
                case LeafKind.GainShare when leaf.Region is int rg && TownQueries.RegionOf(W, town) == rg && InfluenceNeed(leaf) > 0 && InfluenceBudget >= 5000 && FocusAllows(leaf)
                    && !(Base.Port.PreferSchemeBOpening && _bs.ShipCount < 5 && _bs.ElapsedDays < 90):
                    {
                        int before = steps.Count;
                        // Phase 3.7 大額集中灌注：存款 > 30 萬時一次動用可花資金的 80%（不再留一大筆在身上路過各港灑小錢）。
                        Influence.Steps(town, leaf.Text, () => ConcentratedBudget, steps, 10);
                        // Phase 4.1e：若全海域已無空額（獨佔完成但勢力值還差），順手在低發展度獨佔港投資發展度衝勢力值。
                        if (steps.Count == before && !Phase41Flags.NoRapidKite && Influence.Options(rg).Count == 0 && InfluenceBudget >= 40000)
                        {
                            Influence.DevSteps(town, leaf.Text, () => ConcentratedBudget, steps);
                            if (steps.Count > before) _lastDevInvestDay = _bs.ElapsedDays;
                        }
                        InfluenceInvestActions += steps.Count - before;
                        break;
                    }
                case LeafKind.GainShare when leaf.Town == town && Spendable >= 15000
                    && !(Base.Port.PreferSchemeBOpening && _bs.ShipCount < 5 && _bs.ElapsedDays < 90):
                    ShareSteps(town, leaf.Text, steps, 0.5);
                    break;
            }
        }
        // 去重（同設施同種類只做一次；同一次靠港已做過的不再做——事件播了卻沒解開時不要在同一設施打轉）
        if (_stepVisit != _bs.ArrivalSerial)
        {
            _stepVisit = _bs.ArrivalSerial;
            _stepsDone.Clear();
        }
        bool angry = !Phase39Flags.OldAngry && town < W.Towns.Length && (W.Towns[town].TownFlags & 4) != 0;
        var seen = new HashSet<string>();
        // Phase 4.3h：怒氣港尚未開放的設施（碼頭 3、王宮 6、總督府 7 以外）不先記進 _stepsDone，
        // 避免同一次靠港在王宮軍事投資解除怒氣後，先前被怒氣跳過的主線設施步驟（如杭州城門 E222）再也無法重跑。
        var result = steps.Where(s => (!angry || Phase43Flags.NoCommit43 || s.Facility is 3 or 6 or 7)
            && seen.Add($"{s.Kind}|{s.Facility}|{s.ItemId}") && _stepsDone.Add($"{s.Kind}|{s.Facility}|{s.ItemId}")).ToList();
        if (result.Count > 0 && Log.Count < 20000) Log.Add($"[主線] {_bs.TownName(town)} 港內步驟：{string.Join("；", result.Select(s => $"{s.Kind}@{GameSession.FacilityName(s.Facility)}"))}");
        return result;
    }

    private int _stepVisit = -1;
    private readonly HashSet<string> _stepsDone = new();

    /// <summary>保護港發展：商業投資（交易所，要有佔有率）與軍事投資（王宮／總督府），各用可花的錢的一部分。</summary>
    private void Develop(int town, QuestLeaf leaf, List<QuestPortStep> steps)
    {
        Town t = W.Towns[town];
        long budget = Spendable;
        if (budget < 5000) return;
        _protInvestDay[town] = _bs.ElapsedDays;
        bool needEco = t.EconomyDev < leaf.TargetEco, needMil = t.MilitaryDev < leaf.TargetMil;
        long each = needEco && needMil ? budget / 2 : budget;
        each = Math.Min(each, 300000);
        int palace = (t.FacilityBitmask & (1u << 6)) != 0 ? 6 : (t.FacilityBitmask & (1u << 7)) != 0 ? 7 : -1;
        if (needEco && (t.FacilityBitmask & 2u) != 0 && Planner.Share(town) <= 0 && palace >= 0 && Planner.Contractable(town))
            steps.Add(new QuestPortStep(QuestStepKind.Contract, palace, $"保護港簽約（為了商業投資 {t.EconomyDev}→{leaf.TargetEco}）", Amount: (int)Math.Min(each, Planner.ContractFee(town) * 10L)));
        if (needEco && (t.FacilityBitmask & 2u) != 0 && (Planner.Share(town) > 0 || (palace >= 0 && Planner.Contractable(town))))
            steps.Add(new QuestPortStep(QuestStepKind.InvestEco, 1, $"保護港商業投資（{t.EconomyDev}→{leaf.TargetEco}）", Amount: (int)each));
        if (needMil && palace >= 0)
            steps.Add(new QuestPortStep(QuestStepKind.InvestMil, palace, $"保護港軍事投資（{t.MilitaryDev}→{leaf.TargetMil}）", Amount: (int)each));
    }

    /// <summary>佔有率：沒有就簽約，有就商業投資（擠掉他方；P0-1 的投資路線）。</summary>
    private void ShareSteps(int town, string why, List<QuestPortStep> steps, double fraction)
    {
        long budget = (long)(Spendable * fraction);
        if (budget < 3000) return;
        Town t = W.Towns[town];
        int palace = (t.FacilityBitmask & (1u << 6)) != 0 ? 6 : (t.FacilityBitmask & (1u << 7)) != 0 ? 7 : -1;
        if (Planner.Share(town) <= 0)
        {
            if (palace >= 0 && Planner.Contractable(town))
                steps.Add(new QuestPortStep(QuestStepKind.Contract, palace, "簽約取得佔有率：" + why, Amount: (int)Math.Min(budget, Planner.ContractFee(town) * 40L)));
            return;
        }
        // 投資只擠得動「交戰中」的勢力與沒人佔的空額；擠不動就不要灌（錢只會進投資池）。
        int free = Planner.FreeSharePoints(town);
        if ((t.FacilityBitmask & 2u) != 0 && Planner.Share(town) < 100 && free > 0)
            steps.Add(new QuestPortStep(QuestStepKind.InvestEco, 1, "商業投資擠佔有率：" + why, Amount: (int)Math.Min(budget, Math.Min(free, 20) * (long)Planner.InvestStep(town))));
    }

    // ───────────────────────── 海上 ─────────────────────────

    private bool WantVillage()
    {
        if (_active is not { Kind: LeafKind.TriggerEvent, Village: int, X: int x, Y: int y }) return false;
        (int fx, int fy) = Nav.FleetPos();
        return PassMap.PixelDistance(fx, fy, x, y) < 90;
    }

    private PlayerAction? Ocean()
    {
        if (_op != null) return OceanOp();
        if (_active == null) return null;
        QuestLeaf leaf = _active;
        (int fx, int fy) = Nav.FleetPos();
        // Phase 3.6：導航已因斷糧／船傷／疲勞「緊急改道」去最近港：主線不要再把目的地改回去（拉斐爾追 E37 艦隊 74 天，
        // 每 40 步把目的地改回敵艦位置，蓋掉「疲勞過高→盧安達」的緊急改道，最後在海上回到標題）。
        if ((leaf.Kind is LeafKind.SeaSearch or LeafKind.ChaseFleet || leaf.Village != null) && Nav.Destination?.Why.StartsWith("緊急", StringComparison.Ordinal) == true && !LeafDone(leaf))
        {
            Fail(leaf, $"海上補給／船況告急（{Nav.Destination.Why}），先回港");
            _active = null;
            return null;
        }
        if (LeafDone(leaf))
        {
            if (leaf.Kind == LeafKind.SeaSearch) SeaSearchHits++;
            if (Log.Count < 20000) Log.Add($"[主線] 第 {_bs.ElapsedDays} 天 完成：{leaf.Text}");
            _active = null;
            return Replan();
        }
        switch (leaf.Kind)
        {
            case LeafKind.SeaSearch when _searchSpot is (int sx, int sy):
                {
                    double d = PassMap.PixelDistance(fx, fy, sx, sy);
                    double radius = Math.Max(24, R.SeaSearch.Radius() - 6);
                    // Phase 4.1：Core FindTreasure 量的是「艦隊到寶物座標」，不是到停船點；到了停船點附近但離寶物還超出半徑 → 繼續往停船點貼近。
                    bool inRange = d <= radius;
                    if (!Phase41Flags.NoRadarFix && leaf.X is int ix0 && leaf.Y is int iy0)
                    {
                        double dItem = PassMap.PixelDistance(fx, fy, ix0, iy0);
                        inRange = dItem <= R.SeaSearch.Radius() - 2;
                        if (!inRange && d <= 6 && Nav.Destination?.TownId == null)
                        {
                            Fail(leaf, $"停船點 ({sx},{sy}) 已到（離寶物 {dItem:F0}），仍超出探索半徑 {R.SeaSearch.Radius()}：寶物太靠陸地");
                            _active = null;
                            return Replan();
                        }
                        if (!inRange && Nav.Destination?.TownId == null && (Nav.Destination == null || Nav.Destination.X != sx || Nav.Destination.Y != sy))
                            Nav.SetDestination(new SeaDestination(null, sx, sy, "主線海上探索（貼近寶物）"));
                    }
                    if (Nav.Destination?.TownId == null && inRange)
                    {
                        if (_searchTries >= 3)
                        {
                            Fail(leaf, $"到了 ({fx},{fy})（距目標 {d:F0}、半徑 {R.SeaSearch.Radius()}）探索 3 次仍沒取得；寶物旗標 {W.Items[leaf.ItemId ?? 0].Flags}");
                            _active = null;
                            return Replan();
                        }
                        _searchTries++;
                        SeaSearches++;
                        if (Log.Count < 20000) Log.Add($"[主線] 第 {_bs.ElapsedDays} 天 在 ({fx},{fy}) 海上探索（距目標 {d:F0}）：{leaf.Text}");
                        return new OpenExplore();
                    }
                    if (Nav.Destination == null) Nav.SetDestination(new SeaDestination(null, sx, sy, "主線海上探索"));
                    break;
                }
            case LeafKind.TriggerEvent when leaf.Village != null && leaf.X is int vx && leaf.Y is int vy:
                {
                    if (Nav.Destination == null) Nav.SetDestination(new SeaDestination(null, vx, vy, "主線補給村"));
                    // 到了村子附近卻一直沒有停靠詢問（村還沒被發現、或已經停過）：繞一下；超過 40 天沒成就冷卻。
                    int villageLimit = Phase44Flags.NoVillage44 ? 60 : 95;
                    if (_bs.ElapsedDays - _activeSince > villageLimit)
                    {
                        Fail(leaf, $"{villageLimit} 天內沒能在補給村觸發");
                        _active = null;
                        return Replan();
                    }
                    break;
                }
            case LeafKind.ChaseFleet:
                {
                    int fIdx = FindFleetIndex(leaf);
                    if (fIdx >= 0)
                    {
                        Fleet cf = W.Fleets[fIdx];
                        (int cfx, int cfy) = Nav.FleetPos();
                        double dist = PassMap.PixelDistance(cfx, cfy, cf.PosX, cf.PosY);
                        if (dist <= 90 && Nav.MinHullRatio() >= 0.6 && _bs.Steps - _chaseFiredStep > 40)
                        {
                            bool slotted = false;
                            for (int p = 1; p < W.BattleParticipantSlots.Length; p++)
                                if (W.BattleParticipantSlots[p].FleetId == fIdx) { slotted = true; break; }
                            if (slotted)
                            {
                                int cfForce = Nav.War.FleetForceOf(cf);
                                bool neutral = cfForce != Uw4Constants.NO_FORCE && cfForce < W.Forces.Length && !AtWar(cfForce);
                                Combat.BeginHunt(fIdx, declare: neutral, "主線追艦開戰：" + leaf.Text);
                                _chaseFiredStep = _bs.Steps;
                                if (Log.Count < 20000) Log.Add($"[主線追艦] 第 {_bs.ElapsedDays} 天 ({cfx},{cfy}) 主動迎擊艦隊 #{fIdx}（{leaf.Text}）");
                                return new SelectBattleTarget("npc_fleet", fIdx);
                            }
                        }
                    }
                    if (--_replanCountdown <= 0)
                    {
                        _replanCountdown = 20;
                        Fleet? f = fIdx >= 0 ? W.Fleets[fIdx] : null;
                        if (f == null || _bs.ElapsedDays - _activeSince > 40)
                        {
                            Fail(leaf, f == null ? "找不到海上的目標艦隊" : "40 天追不到／沒觸發");
                            _active = null;
                            return Replan();
                        }
                        // 若目前正航向中繼錨港（Destination.TownId != null），除非目標艦隊已靠近到可安全直追的距離內，
                        // 否則不要覆蓋掉港口目的地，避免在遠洋半路無止盡追逐遠方艦隊導致斷糧折返死鎖。
                        double daysToFoe = DaysTo(fx, fy, f.PosX, f.PosY);
                        double closeCap = Math.Min(12, Math.Max(4, Nav.SailableDays() * 0.45));
                        if (Nav.Destination?.TownId == null || daysToFoe <= closeCap)
                            Nav.SetDestination(new SeaDestination(null, f.PosX, f.PosY, "主線追艦隊"));
                    }
                    break;
                }
        }
        return null;
    }

    private long _activeSince;
    private int _chaseFiredStep = -999;
    private long _lastDevInvestDay = -999;

    /// <summary>海上換目標：下一個葉子是海面目標就直接去；是港就去那港（太遠時讓導航的緊急改道與港內分段補給處理）；都沒有就回最近已知港。</summary>
    private PlayerAction? Replan()
    {
        (int fx, int fy) = Nav.FleetPos();
        Target? t = _bs.Gold >= 6000 ? Choose(Uw4Constants.NO_TOWN, atSea: true) : null;
        if (t != null && t.Days <= Math.Max(4, Nav.SailableDays() - 2) && t.Op != null)
        {
            // Phase 3.8：海上改選到作戰目標（攻港／獵艦）
            _active = t.Leaf;
            _activePlays = PlayCount(t.Leaf);
            LeafChosen[t.Leaf.Kind] = LeafChosen.GetValueOrDefault(t.Leaf.Kind) + 1;
            CountCommit(t.Leaf, t.Op?.Town is int opt2 && opt2 >= 0 && opt2 < Uw4Constants.TOWN_COUNT ? opt2 : t.Town);
            GoalDecision gd = CommitOp(t, Uw4Constants.NO_TOWN);
            if (gd.Destination != null) Nav.SetDestination(gd.Destination);
            return null;
        }
        if (t != null && t.Days <= Math.Max(4, Nav.SailableDays() - 2))
        {
            _active = t.Leaf;
            _activeTown = t.Town ?? -1;
            _activeArrival = _bs.ArrivalSerial;
            _activeSince = _bs.ElapsedDays;
            _activePlays = PlayCount(t.Leaf);
            _searchTries = 0;
            _searchSpot = t.Town == null ? (t.X, t.Y) : null;
            LeafChosen[t.Leaf.Kind] = LeafChosen.GetValueOrDefault(t.Leaf.Kind) + 1;
            CountCommit(t.Leaf, t.Op?.Town is int opt3 && opt3 >= 0 && opt3 < Uw4Constants.TOWN_COUNT ? opt3 : t.Town);
            CurrentGoal = $"{t.Leaf.Kind}：{t.Leaf.Text}（海上改目標，約 {t.Days:F1} 天）";
            if (Log.Count < 20000) Log.Add($"[主線] 第 {_bs.ElapsedDays} 天 海上選定 {CurrentGoal}");
            Nav.SetDestination(t.Town is int town ? SeaDestination.Town(W, town, "主線") : new SeaDestination(null, t.X, t.Y, "主線海面目標"));
            return null;
        }
        int near = Nav.NearestKnownTown(fx, fy);
        if (near >= 0) Nav.SetDestination(SeaDestination.Town(W, near, "主線海上目標完成，回最近港"));
        return null;
    }

    // ───────────────────────── 劇情選項 ─────────────────────────

    /// <summary>
    /// 劇情二選一：看正在播的事件、目前指令，對每個選項算「走這一支會產生結局閉包需要的事實／給寶物／讓人入隊」的效果數，
    /// 扣掉「讓人離隊」的；取最高分，平手選第一項（原版預設）。
    /// </summary>
    private readonly Dictionary<(int, int, long), int> _choiceSeen = new();

    private int? ChooseEventOption(PendingInput p)
    {
        try
        {
            (int ev, int pc) = Radar.Live.Playing;
            if (!Radar.Graph.ByEvent.TryGetValue(ev, out EventNode? node) || p.MenuOptions == null) return null;
            // 巴斯拉蓮葉五題答錯會清旗標 79，獎品在最後才發。選項按劇本原序顯示。
            if (_hero == 4 && ev == 170)
            {
                int answer = pc switch { 15 or 25 or 35 => 0, 45 or 55 => 2, _ => -1 };
                if (answer >= 0 && p.MenuOptions.Any(o => o.Index == answer && o.Enabled))
                    return answer;
            }
            var needed = Radar.Closure.NeededFacts;
            int best = -1;
            double bestScore = double.MinValue;
            foreach (MenuChoice o in p.MenuOptions.Where(o => o.Enabled))
            {
                double score = 0;
                foreach (ScriptEffect e in node.Effects.Where(e => e.ReachableInCore && e.Guards.Contains(new Decision(pc, o.Index))))
                {
                    foreach (FactWrite wr in e.Effect.Writes)
                    {
                        if (needed.Contains((wr.Fact, wr.Value))) score += 3;
                        if (wr.Fact.Kind == FactKind.ItemHeld && wr.Value == 1) score += 1;
                        if (wr.Fact.Kind == FactKind.PersonInForce) score += wr.Value == 1 ? 1 : -2;
                    }
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = o.Index;
                }
            }
            // 同一天同一個選單一再出現（例：出港事件問「要出發嗎」，選第一項＝不走又回碼頭，Bot 再按出港……赫德拉姆 1019 次、時間停止）：
            // 第 3 次起輪流改選別的項目，讓劇情往下走。
            var key = (ev, pc, _bs.ElapsedDays);
            int seen = _choiceSeen[key] = _choiceSeen.GetValueOrDefault(key) + 1;
            if (_choiceSeen.Count > 200) _choiceSeen.Clear();
            if (seen >= 3)
            {
                var enabled = p.MenuOptions.Where(o => o.Enabled).ToList();
                int pick = enabled[(seen - 2) % enabled.Count].Index;
                if (Log.Count < 20000) Log.Add($"[主線] E{ev}#{pc} 劇情選單同一天第 {seen} 次出現，改選第 {pick} 項（{enabled.First(o => o.Index == pick).Text}）");
                return pick;
            }
            if (best >= 0 && bestScore > 0 && Log.Count < 20000) Log.Add($"[主線] E{ev}#{pc} 劇情選項選第 {best} 項（{p.MenuOptions.First(o => o.Index == best).Text}，分數 {bestScore}）");
            return best >= 0 && bestScore > 0 ? best : null;
        }
        catch
        {
            return null;
        }
    }

    // ───────────────────────── 每步：結局偵測、進度、卡關前緣 ─────────────────────────

    private string? Step()
    {
        long day = _bs.ElapsedDays;
        // Phase 4.1h：必須等結局事件播完最後一句對話、執行 6.5 讓 Core 的 EventEngine.EndingRequested 真正變成 true 才停；
        // 原本只看 PlayedEvents.Contains(EndingEvent) 會在結局第一句對話就提早截斷，導致 ActionTape 的 EndingRequested＝False。
        bool endDone = Radar.Live.EndingRequested
            || (_bs.Session.PlayedEvents.Contains(Radar.EndingEvent) && _bs.Pending.Kind != PendingKind.EventDialog && _bs.Pending.Screen != ScreenId.EventChoiceMenu);
        if (!EndingReached && endDone)
        {
            EndingReached = true;
            EndingDay = day;
            Track(day);
            if (Log.Count < 20000) Log.Add($"[主線] 第 {day} 天 結局事件 E{Radar.EndingEvent} 播畢，EndingRequested＝{Radar.Live.EndingRequested}");
            return $"達成官方結局（E{Radar.EndingEvent}，第 {day} 天）";
        }
        if (day == _lastDay) return null;
        _lastDay = day;
        Track(day);
        SamplePower(day);
        Base.Port.TrackProxyLedger();
        if (day % 25 == 0 && Environment.GetEnvironmentVariable("UW4BOT_TRACE_EVENTS") is { Length: > 0 } te && _bs.Session.EventsEnabled)
        {
            // 除錯（選用）：UW4BOT_TRACE_EVENTS=52,144 → 每 25 天把雷達對這些事件的判斷寫進日誌。
            try
            {
                var want = te.Split(',').Select(int.Parse).ToHashSet();
                RadarResult rr = Scan();
                foreach (PendingEvent pe in rr.Pending.Where(x => want.Contains(x.Node.EventNumber)))
                    Log.Add($"[追蹤] 第 {day} 天 {Radar.Graph.Ev(pe.Node)} {(pe.Ready ? "就緒" : "受阻")}：{string.Join("；", pe.Unmet)}");
                foreach (QuestLeaf l in rr.Leaves.Where(l => (l.For != null && want.Contains(l.For.EventNumber)) || l.Region == 0))
                    Log.Add($"[追蹤] 第 {day} 天 葉子 {l.Kind}{(Cooling(l.Key) ? "（冷卻）" : "")}：{l.Text}；海域需求 {InfluenceNeed(l)}");
                foreach (string d in rr.DeadPaths.Where(d => want.Any(w => d.Contains($"E{w}「") || d.StartsWith($"E{w}："))))
                    Log.Add($"[追蹤] 第 {day} 天 死路：{d}");
                var marks = _bs.Data.Texts.Facilities.Barmaids.Where(b => b.PersonId < 235 && W.GetPerson(b.PersonId).TalkMark > 0)
                    .Select(b => $"{b.Name}#{b.PersonId}={W.GetPerson(b.PersonId).TalkMark}（禮物 {b.DesiredGiftName}#{b.DesiredGiftItemId} 持有={Radar.Live.ItemHeld(b.DesiredGiftItemId)}、旗標 {W.Items[b.DesiredGiftItemId].Flags}、本港 {W.Items[b.DesiredGiftItemId].HomeTownId}）");
                Log.Add($"[追蹤] 第 {day} 天 女侍說服標記：{string.Join("；", marks)}");
            }
            catch (Exception ex) { Log.Add("[追蹤] 例外 " + ex.Message); }
        }
        if (!_bs.FastMode && day % 30 == 0 && _bs.Session.EventsEnabled)
        {
            try { LastFrontier = $"（第 {day} 天的快照）" + Environment.NewLine + DumpFrontier(); } catch { /* 診斷失敗不影響遊戲 */ }
        }
        if (!_bs.FastMode && day - _lastProgressDay >= 180 && (_lastDumpDay < 0 || day - _lastDumpDay >= 180) && Frontiers.Count < 12)
        {
            _lastDumpDay = day;
            Frontiers.Add(new FrontierDump(day, _bs.Steps, DumpFrontier()));
        }
        return null;
    }

    /// <summary>播過的事件（依序；回標題前的最後一份）。</summary>
    public IReadOnlyList<int> PlayedHistory { get; private set; } = Array.Empty<int>();

    public int MaxPlayed { get; private set; }

    private void Track(long day)
    {
        try
        {
            var played = _bs.Session.PlayedEvents;
            if (played.Count >= MaxPlayed)
            {
                MaxPlayed = played.Count;
                PlayedHistory = played.ToList();
            }
        }
        catch { /* 換世界中 */ }
        foreach (int s in Radar.Closure.All.Keys)
        {
            int ev = Radar.Graph.BySeq[s].EventNumber;
            if (!ClosureCompletions.ContainsKey(ev) && Radar.Live.Completed(s)) ClosureCompletions[ev] = day;
        }
        foreach (int p in Radar.Proofs)
        {
            if (!ProofDays.ContainsKey(p) && Radar.Live.ItemHeld(p)) ProofDays[p] = day;
        }
        string sig = $"{ClosureCompletions.Count}|{ProofDays.Count}";
        if (sig != _lastProgressSig)
        {
            _lastProgressSig = sig;
            _lastProgressDay = day;
            _cooldown.Clear();
        }
        // 持有寶物變了（公會買到地圖、海上探索拿到、事件給的）：之前「去了沒用」的葉子多半就是缺這件，冷卻全部解除重試
        //（拉斐爾在雅典買到去岩窟村莊的地圖後，伊斯坦堡城門的遺跡探索還在冷卻，轉頭去了倫敦）。
        int held = 0;
        for (int i = 0; i < Math.Min(208, W.Items.Length); i++) if ((W.Items[i].Flags & 4) != 0) held = held * 31 + i;
        if (held != _lastHeldSig)
        {
            _lastHeldSig = held;
            _cooldown.Clear();
        }
        TrackPlays(day);
        TrackWorld(day);
    }

    /// <summary>主線推進前緣：必經完成數、霸者之證、最前面 5 個待解事件的逐條未滿足條件、目前目標。</summary>
    public string DumpFrontier()
    {
        RadarResult r = Radar.Scan();
        var sb = new System.Text.StringBuilder();
        (int md, int mt) = MustHistory();
        (int ad, int at) = AllHistory();
        sb.AppendLine($"- 必經事件完成 {md}/{mt}、閉包事件完成 {ad}/{at}；最後一次主線進展：第 {_lastProgressDay} 天");
        var held = ProofDays.Keys.ToList();
        sb.AppendLine($"- 霸者之證 {held.Count}/{Radar.Proofs.Count}：已取得 {Names(held)}；未取得 {Names(Radar.Proofs.Except(held))}");
        sb.AppendLine($"- 目前目標：{CurrentGoal}");
        sb.AppendLine($"- 金 {_bs.Gold:N0}、船 {_bs.ShipCount}、位置 {(_bs.AtSea ? "海上" : _bs.TownName(_bs.CurrentTown))}");
        // Phase 4.0 診斷：各大海域我方勢力值 vs 最高的他方（第一名條件＝贏它 50 點）、我方戰力 vs 該勢力最強艦隊。
        try
        {
            var regs = new List<string>();
            for (int rg = 0; rg < 7; rg++)
            {
                int best = -1, bestInf = -1;
                for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
                {
                    if (f == W.PlayerForceId || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN) continue;
                    if (W.Forces[f].SeaAreaInfluence[rg] > bestInf) { bestInf = W.Forces[f].SeaAreaInfluence[rg]; best = f; }
                }
                regs.Add($"海域{rg} 我 {Influence.Current(rg)} vs {(best >= 0 ? $"{_bs.Data.Texts.ForceName(best)}#{best} {bestInf}（最強艦隊 {StrongestFleet(best):F0}{(AtWar(best) ? "、交戰中" : "")}）" : "—")}");
            }
            sb.AppendLine($"- 勢力值：{string.Join("；", regs)}；我方戰力 {Nav.MyPower():F0}");
        }
        catch { }
        var front = r.Pending.Where(x => !x.Ready).OrderBy(x => x.Unmet.Count).ThenByDescending(x => x.Depth).Take(5).ToList();
        var ready = r.Pending.Where(x => x.Ready).Take(5).ToList();
        foreach (PendingEvent pe in ready) sb.AppendLine($"  - 就緒 {Radar.Graph.Ev(pe.Node)} @ {pe.Place}");
        foreach (PendingEvent pe in front)
        {
            sb.AppendLine($"  - 受阻 {Radar.Graph.Ev(pe.Node)} @ {pe.Place}（層 {pe.Depth}）");
            foreach (string u in pe.Unmet.Take(6)) sb.AppendLine($"    - ✗ {u}");
        }
        var leaves = r.Leaves.Take(8).Select(l => $"{l.Kind}{(Cooling(l.Key) ? "（冷卻中）" : "")}：{Trim(l.Text, 120)}");
        sb.AppendLine($"  - 葉子子目標（前 8）：");
        foreach (string l in leaves) sb.AppendLine($"    - {l}");
        return sb.ToString();
    }

    private string Names(IEnumerable<int> items) => string.Join("、", items.Select(i => $"{_bs.Data.Texts.ItemName(i)}#{i}(海域{W.Items[i].RegionIndex})")) is { Length: > 0 } s ? s : "—";

    private static string Trim(string s, int n) => s.Length > n ? s[..n] + "…" : s;

    // ───────────────────────── Phase 4.1：甲板裝備的公會購買 ─────────────────────────

    private static readonly int[] GearEffectToStat = { 2, 9, 0, 3, 2, 1, 7, 5, 6, 11, 11, 11, 11, 3, 9, 6, 11, 0, 7, 8, 4, 11, 11 };

    /// <summary>
    /// 外交官說明力 &lt; 200（威壓門檻）或主計長會計 &lt; 160（雙倍買門檻）時，同業公會陳列、買得起、穿上會生效的裝備品 → 公會購買葉子
    /// （例：里斯本公會的東方見聞錄 #88，效果房型 6＝外交官艙，說明力 +34；大阪的紀伊國屋算盤 #112，會計 +39）。全部從 Core 的道具資料推導。
    /// </summary>
    private IEnumerable<QuestLeaf> GearLeaves()
    {
        if (Phase41Flags.NoEquip || Spendable < 60000) yield break;
        RuleBook r = R;
        int el;
        int acc = 999;
        bool hasDip, hasPurser;
        int bestLead = 0;
        bool needLead = false;
        try
        {
            hasDip = r.Crew.FindFlagshipRolePerson(1) != Uw4Constants.NO_PERSON;
            el = r.Schemes.Eloquence();
            int purser = r.Crew.FindFlagshipRolePerson(3);
            hasPurser = purser != Uw4Constants.NO_PERSON;
            if (hasPurser) acc = r.Ability.CalcAccountingCap(purser);
            // Phase 4.3：若地方艦隊 < 3 支且目前沒有統率力 ≥ 150 的空閒提督候選人，尋找最接近 150 的同伴並允許在近港公會購買統率裝備推過門檻。
            if (!Phase43Flags.NoCombat43 && Base.Port.ActiveProxyFleets() < 3 && r.Proxy.CandidateCommanders().Count == 0)
            {
                var keep = ProtectedCompanions();
                for (int pid = 0; pid < Math.Min(Uw4Constants.NO_PERSON, W.Persons.Length); pid++)
                {
                    if (pid == (int)W.ProtagonistId || W.Persons[pid].ForceId != W.PlayerForceId || keep.Contains(pid)) continue;
                    if (W.Fleets.Any(fl => (fl.NavigationFlags & 1) == 0 && fl.CommanderPersonId == pid)) continue;
                    int lead = r.Proxy.Leadership(pid);
                    if (lead < 150 && lead > bestLead) bestLead = lead;
                }
                needLead = bestLead > 0;
            }
        }
        catch { yield break; }
        for (int i = 0; i < Math.Min(Uw4Constants.NO_ITEM, W.Items.Length); i++)
        {
            Item it = W.Items[i];
            if ((it.Flags & 4) != 0 || it.HomeTownId >= 97 || _bs.Data.Texts.ItemCategory(i) != 4) continue;
            // 穿上後 Core 會清掉持有旗標（DeckRules.Equip）：有人穿著＝已經有了；公會也要真的陳列（StockOf）。
            if (r.Deck.WearerOf(i) >= 0 || !r.Guild.StockOf(it.HomeTownId).Contains(i)) continue;
            int e = it.EquipEffectType;
            int stat = e < GearEffectToStat.Length ? GearEffectToStat[e] : 11;
            bool wantLead = needLead && stat == 1 && it.BonusValue >= 15 && bestLead + it.BonusValue >= 150;
            bool want = (hasDip && el < 200 && stat == 7 && e == 6) || (hasPurser && acc < 160 && e == 20 && acc + it.BonusValue >= 160) || wantLead;
            if (!want) continue;
            int town = it.HomeTownId;
            if (town >= W.Towns.Length || (W.Towns[town].FacilityBitmask & (1u << 5)) == 0 || (W.Towns[town].TownFlags & 4) != 0) continue;
            int price = r.Guild.BasePrice(i);
            if (Spendable < price * 2L + 50000) continue;
            string whyGear = stat == 7 ? $"外交官說明力 {el}+{it.BonusValue}" : wantLead ? $"提督統率力 {bestLead}+{it.BonusValue}" : $"主計長會計 {acc}+{it.BonusValue}";
            yield return new QuestLeaf(LeafKind.BuyGuildItem, $"（甲板裝備）到 {_bs.TownName(town)} 同業公會買 {_bs.Data.Texts.ItemName(i)}#{i}（{whyGear}）")
            { Town = town, Facility = 5, ItemId = i, Gold = price, Gear = true, Depth = 0 };
        }
    }

    private IReadOnlyList<QuestLeaf>? _recruitCache;
    private long _recruitDay = -999;

    /// <summary>Phase 4.3（七主角通用）：地方艦隊未滿 4 支且目前缺統率 ≥ 150 的空閒提督時，回傳就近免費同伴招募葉子。</summary>
    private IEnumerable<QuestLeaf> RecruitLeaves()
    {
        if (Phase43Flags.NoCombat43 || _bs.Gold < 200000 || Base.Port.ActiveProxyFleets() >= 4) yield break;
        bool need = false;
        try { need = R.Proxy.CandidateCommanders().Count == 0; } catch { yield break; }
        if (!need) yield break;
        if (_recruitCache == null || _bs.ElapsedDays - _recruitDay >= 20)
        {
            _recruitDay = _bs.ElapsedDays;
            try { _recruitCache = Radar.ScanRecruits(); }
            catch { _recruitCache = Array.Empty<QuestLeaf>(); }
        }
        foreach (QuestLeaf rl in _recruitCache) yield return rl;
    }

    // ───────────────────────── Phase 4.1：主線保留同伴 ─────────────────────────

    private HashSet<int>? _keepCompanions;
    private long _keepCompanionsDay = -999;

    /// <summary>
    /// 結局閉包裡還沒完成的事件（觸發條件＋各效果分支的必經條件），凡要求「某人屬玩家勢力」（含「且沒被派去帶別支本勢力艦隊」）的人物——
    /// 地方艦隊選提督時排除，已在帶地方艦隊的要召回。全部從事件依賴圖推導，不寫死人名。30 天重算一次。
    /// </summary>
    public IReadOnlySet<int> ProtectedCompanions()
    {
        if (_keepCompanions != null && _bs.ElapsedDays - _keepCompanionsDay < 30) return _keepCompanions;
        var set = new HashSet<int>();
        try
        {
            foreach (int seq in Radar.Closure.All.Keys)
            {
                if (Radar.Live.Completed(seq) || Radar.Live.Record(seq) is { Locked: true }) continue;
                EventNode n = Radar.Graph.BySeq[seq];
                var reqs = new List<Requirement>(n.TriggerRequirements);
                foreach (ScriptEffect e in n.Effects.Where(e => e.ReachableInCore)) reqs.AddRange(Radar.Graph.GuardRequirementsAt(n, e.Pc));
                foreach (Requirement r in reqs)
                    foreach (FactNeed a in r.Alternatives)
                        if (a.Fact.Kind == FactKind.PersonInForce && a.Allowed.Contains(1) && a.Fact.A < Uw4Constants.NO_PERSON && a.Fact.A != (int)W.ProtagonistId) set.Add(a.Fact.A);
            }
        }
        catch { /* 換世界中 */ }
        _keepCompanions = set;
        _keepCompanionsDay = _bs.ElapsedDays;
        return set;
    }

    // ───────────────────────── Phase 3.6：主動發展保護港（P0-2 實戰） ─────────────────────────

    /// <summary>
    /// 資金充裕（≥ 60 萬）時，主角自己的保護港（TownShareRules.IsProtectedHomePort）若有交易所（且有佔有率）或王宮／總督府可投資，
    /// 就照門檻表找下一段還沒開的設施，產生「發展保護港」葉子（商業＋武裝雙門檻分別投資，月結換算後由 Core 的 P0-2 解鎖）。
    /// 沒有任何投資管道的保護港（例：拉斐爾的朋沙科拉開局只有碼頭與酒館）只能等劇情開設施。
    /// </summary>
    /// <summary>Phase 4.3：保護港主動建城／投資的經濟門檻——需金 ≥ 120 萬且地方艦隊 ≥ 2（或第 6,200 天後 ≥ 60 萬且尚未解鎖），避免前中期拖慢五位保護港主角滾雪球。</summary>
    private bool ProtectedPortVoluntaryReady() =>
        (_bs.Gold >= 1200000 && Base.Port.ActiveProxyFleets() >= 2)
        || (_bs.ElapsedDays >= 6200 && _bs.Gold >= 600000 && ProtectedUnlockLog.Count == 0);

    private IEnumerable<QuestLeaf> ProtectedPortLeaves()
    {
        if (Phase42Flags.NoEscape42 ? _bs.Gold < 600000 : Phase43Flags.NoProtGate43 ? _bs.Gold < 250000 : !ProtectedPortVoluntaryReady())
        {
            _protBootKeep = null;
            yield break;
        }
        int g = W.ProtagonistId > 3 ? 2 : (int)W.ProtagonistId;
        // Phase 4.2c：已啟用（TownFlags bit0）的保護港即便尚未發現（bit1=0，劇情啟用時多半只設 bit0），也主動納入發展清單；靠港時 Core 會自動發現並開投資。
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownShareRules.IsProtectedHomePort(W, t) || !TownQueries.IsActive(W, t)
                || (Phase42Flags.NoEscape42 && (W.Towns[t].TownFlags & 2) == 0) || !CanDevelop(t)) continue;
            Town town = W.Towns[t];
            int eco = 0, mil = 0;
            foreach ((int e, int m, int bit) in LiveEventRadar.UnlockTable[g])
            {
                eco = Math.Max(eco, e);
                mil = Math.Max(mil, m);
                if (e >= 9999) break;
                if ((town.FacilityBitmask & (1u << bit)) != 0 && town.EconomyDev >= e && town.MilitaryDev >= m) continue;
                yield return new QuestLeaf(LeafKind.DevelopProtectedPort,
                    $"（主動）發展保護港 {_bs.TownName(t)} 到 商業 {eco}／武裝 {mil}（目前 {town.EconomyDev}／{town.MilitaryDev}），開 {GameSession.FacilityName(bit)}")
                { Town = t, Facility = bit, TargetEco = eco, TargetMil = mil, Depth = 0 };
                break;
            }
        }
        if (!Phase42Flags.NoEscape42 && (Phase43Flags.NoProtGate43 ? _bs.Gold >= 300000 : ProtectedPortVoluntaryReady()) && ProtectedUnlockLog.Count == 0)
        {
            if (_protBootCache == null || _bs.ElapsedDays - _protBootDay >= 10)
            {
                _protBootDay = _bs.ElapsedDays;
                try
                {
                    var res = Radar.ScanProtectedPort();
                    _protBootCache = res.Leaves;
                    _protBootKeep = res.KeepCargo;
                }
                catch
                {
                    _protBootCache = Array.Empty<QuestLeaf>();
                    _protBootKeep = null;
                }
            }
            foreach (QuestLeaf bl in _protBootCache) yield return bl;
        }
        else if (ProtectedUnlockLog.Count > 0) _protBootKeep = null;
    }

    private IReadOnlyList<QuestLeaf>? _protBootCache;
    private Dictionary<int, int>? _protBootKeep;
    private long _protBootDay = -999;

    // ───────────────────────── Phase 3.6：葉子打轉防呆 ─────────────────────────

    private readonly Dictionary<string, (int N, long Since, int Inf0)> _commits = new();
    private readonly Dictionary<string, long> _hardCooldown = new();

    /// <summary>
    /// 同一個葉子 200 天內被選定 10 次以上還沒完成（例：拉斐爾最後 650 天在綠角↔拉斯帕馬斯之間反覆「出發去斯德哥爾摩買長袍」）：
    /// 判定在打轉，硬冷卻 300 天（進度或持有寶物改變也不解除；一般冷卻會被清掉）。衝勢力值的葉子只要這段期間勢力值有上升就不算打轉。
    /// </summary>
    private readonly Dictionary<string, string> _commitSig = new();

    private void CountCommit(QuestLeaf leaf, int? goalTown = null)
    {
        int inf = leaf.Region is int r0 ? Influence.Current(r0) : 0;
        string psig = Phase43Flags.NoCommit43 ? "" : ProgressSig();
        bool progChanged = !Phase43Flags.NoCommit43 && _commitSig.TryGetValue(leaf.Key, out string? oldSig) && oldSig != psig;
        if (!_commits.TryGetValue(leaf.Key, out var c) || _bs.ElapsedDays - c.Since > 200 || progChanged)
        {
            c = (0, _bs.ElapsedDays, inf);
            // Phase 4.1g/4.3：新一輪追蹤或全局有新進展時重設最佳距離，避免舊航程的最佳距離讓新遠征永遠無法重設打轉計數。
            if (!Phase41Flags.NoRapidKite) _commitBest.Remove(leaf.Key);
        }
        if (!Phase43Flags.NoCommit43) _commitSig[leaf.Key] = psig;
        // Phase 3.8/4.1g/4.3：分段長程航行每到一站都會重選同一個葉子；Phase 4.3 改用與 HopTown 完全一致的 RouteDistance.SafePixels 量進度，
        // 避免船沿 SafePath 走安全大洋橋時標準最短路沒有遞減、在第 10 站被誤判打轉硬冷卻 300 天（修伍丁 S6 坐擁 1,395 萬金卡死巴斯拉／索法拉 2,806 天）。
        int? ct = leaf.Town ?? (leaf.Towns is { Count: 1 } ts0 ? ts0[0] : (!Phase41Flags.NoRapidKite ? goalTown : null));
        (int X, int Y)? targetPos = CommitTarget(leaf);
        if (targetPos == null && ct is int gt0 && gt0 >= 0 && gt0 < W.TownStatics.Length)
            targetPos = (W.TownStatics[gt0].SeaEntryX, W.TownStatics[gt0].SeaEntryY);
        double curDist = 0;
        if (Environment.GetEnvironmentVariable("UW4BOT_OLDCOMMIT") != "1" && targetPos is (int gx, int gy))
        {
            (int px, int py) = _bs.AtSea ? Nav.FleetPos() : Here(_bs.CurrentTown);
            double d = PassMap.PixelDistance(px, py, gx, gy);
            if (!Phase40Flags.NoLongCommit && !_bs.AtSea && _bs.CurrentTown < Uw4Constants.TOWN_COUNT && ct is int ctt && ctt != _bs.CurrentTown)
            {
                if (!Phase43Flags.NoCommit43)
                {
                    double safeLegPx = (Planner.MaxTripDays() / 0.7) * Math.Max(60, Nav.PlanPixelsPerDay) * 0.72;
                    d = Uw4.Bot.Nav.RouteDistance.SafePixels(W, _bs.Data.Texts.SailRoutes, _bs.CurrentTown, ctt, safeLegPx);
                }
                else d = Uw4.Bot.Nav.RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, _bs.CurrentTown, ctt);
            }
            curDist = d;
            double stepDelta = Phase43Flags.NoCommit43 ? 150 : 80;
            if (!_commitBest.TryGetValue(leaf.Key, out double bd) || d < bd - stepDelta)
            {
                _commitBest[leaf.Key] = d;
                if (c.N > 0) c = (0, _bs.ElapsedDays, inf);
            }
        }
        c.N++;
        _commits[leaf.Key] = c;
        int limit = Phase43Flags.NoCommit43 ? 10 : (curDist > 2000 ? 16 : 12);
        if (c.N < limit) return;
        // Phase 3.7/4.4：撿霸者之證與 7/7 終局必經返航永遠不硬冷卻（修拉斐爾 S4 返里斯本途中被冷卻轉向朋沙科拉）。
        if (ProofSearchRegion(leaf) >= 0 || IsEndingChain(leaf) || (ForcedFocusRegion != null && leaf.Kind == LeafKind.DestroyForce))
        {
            _commits[leaf.Key] = (0, _bs.ElapsedDays, inf);
            return;
        }
        if (leaf.Kind == LeafKind.GainShare && inf > c.Inf0 + 20)
        {
            _commits[leaf.Key] = (0, _bs.ElapsedDays, inf);
            return;
        }
        _commits.Remove(leaf.Key);
        if (!Phase43Flags.NoCommit43) _commitBest.Remove(leaf.Key);
        int hardDays = ForcedFocusRegion != null ? 45 : (Phase43Flags.NoCommit43 ? 300 : 120);
        _hardCooldown[leaf.Key] = _bs.ElapsedDays + hardDays;
        LoopBreaks++;
        string line = $"第 {_bs.ElapsedDays} 天：{leaf.Text} → {_bs.ElapsedDays - c.Since} 天內選了 {c.N} 次仍沒完成（打轉），硬冷卻 {hardDays} 天";
        if (Diagnostics.Count < 400) Diagnostics.Add(line);
        if (Log.Count < 20000) Log.Add("[主線冷卻] " + line);
    }

    public int LoopBreaks { get; private set; }

    private readonly Dictionary<string, double> _commitBest = new();

    /// <summary>葉子的地理目標（港入口或海面座標；沒有固定地點回 null）。</summary>
    private (int X, int Y)? CommitTarget(QuestLeaf leaf)
    {
        int? town = leaf.Town ?? (leaf.Towns is { Count: 1 } ts ? ts[0] : null);
        if (town is int t && t < W.TownStatics.Length) return (W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY);
        if (leaf.X is int x && leaf.Y is int y) return (x, y);
        return null;
    }

    // ───────────────────────── Phase 3.6：重複觸發防呆 ─────────────────────────

    private int _activePlays;
    private int _playedSeen;
    private HashSet<int>? _closureEventNumbers;
    private readonly Dictionary<int, (string Sig, long Day)> _evLastPlay = new();
    private readonly Dictionary<int, (string Sig, long Day)> _evBlocked = new();

    /// <summary>「播了沒進展」被擋下的次數（事件編號 → 次）。</summary>
    public Dictionary<int, int> ReplayBlocks { get; } = new();

    private HashSet<int> ClosureEventNumbers => _closureEventNumbers ??= new HashSet<int>(Radar.Closure.All.Keys.Select(s => Radar.Graph.BySeq[s].EventNumber));

    /// <summary>這個葉子對應的事件（含被改寫後的編號）播過幾次。</summary>
    private int PlayCount(QuestLeaf leaf)
    {
        if (leaf.Seq is not int s) return 0;
        int a = leaf.For?.EventNumber ?? -1;
        int b = Radar.Live.Record(s) is LiveRecord r && r.CurrentEventNumber != 0 ? r.CurrentEventNumber : a;
        int n = 0;
        try
        {
            foreach (int e in _bs.Session.PlayedEvents) if (e == a || e == b) n++;
        }
        catch { /* 換世界中 */ }
        return n;
    }

    /// <summary>進度簽章：閉包完成數、霸者之證數、持有寶物、隊伍人員、貨艙商品——任何一項變了都算「有進展」。</summary>
    private string ProgressSig()
    {
        int party = 0;
        for (int i = 0; i < Math.Min(Uw4Constants.NO_PERSON, W.Persons.Length); i++) if (W.Persons[i].ForceId == W.PlayerForceId) party = party * 31 + i;
        string cargo = string.Join(",", Planner.HeldCargo().Select(h => h.Cid).Distinct().OrderBy(x => x));
        return $"{ClosureCompletions.Count}|{ProofDays.Count}|{_lastHeldSig}|{party}|{cargo}";
    }

    /// <summary>
    /// 閉包事件第二次播放時進度簽章和第一次播完後一模一樣（事件沒退役、想要的事實也沒達成，例：E321 只播失敗分支）：
    /// 這個事件本輪冷卻（進度簽章改變或 90 天後才再試）——任何主角都不會再重複進同一設施數千次。
    /// </summary>
    private void TrackPlays(long day)
    {
        IReadOnlyList<int> played;
        try { played = _bs.Session.PlayedEvents; }
        catch { return; }
        if (played.Count < _playedSeen) _playedSeen = 0;
        if (played.Count == _playedSeen) return;
        string sig = ProgressSig();
        for (int i = _playedSeen; i < played.Count; i++)
        {
            int ev = played[i];
            if (!ClosureEventNumbers.Contains(ev) && !Radar.RecruitEventNumbers.ContainsKey(ev)) continue;
            if (_evLastPlay.TryGetValue(ev, out var last) && last.Sig == sig)
            {
                _evBlocked[ev] = (sig, day);
                ReplayBlocks[ev] = ReplayBlocks.GetValueOrDefault(ev) + 1;
                string line = $"第 {day} 天：{Radar.Graph.Ev(ev)} 又播了一次但沒有任何進展（事件沒退役、目標事實未達成）→ 本輪冷卻，改追它的未滿足條件";
                if (Diagnostics.Count < 400) Diagnostics.Add(line);
                if (Log.Count < 20000) Log.Add("[主線冷卻] " + line);
            }
            _evLastPlay[ev] = (sig, day);
        }
        _playedSeen = played.Count;
    }

    private bool EventBlocked(int ev) => _evBlocked.TryGetValue(ev, out var b) && _bs.ElapsedDays - b.Day < 90 && b.Sig == ProgressSig();

    private bool EventBlocked(QuestLeaf leaf)
    {
        if (leaf.For is not EventNode n) return false;
        if (EventBlocked(n.EventNumber)) return true;
        return leaf.Seq is int s && Radar.Live.Record(s) is LiveRecord r && r.CurrentEventNumber != 0 && EventBlocked(r.CurrentEventNumber);
    }

    // ───────────────────────── Phase 3.6：宣戰、威壓、貨艙 ─────────────────────────

    private readonly Dictionary<string, int> _warFor = new();
    private readonly HashSet<int> _intentWar = new();
    private readonly Dictionary<string, long> _letterCooldown = new();
    private readonly Dictionary<int, long> _lastSqueeze = new();
    private string _destroyNote = "";

    private static string LetterKey(int kind, int force) => $"{kind}:{force}";

    private bool LetterCooling(int kind, int force) => _letterCooldown.TryGetValue(LetterKey(kind, force), out long until) && _bs.ElapsedDays < until;

    private void OnLetter(int kind, int force, bool sent)
    {
        // 文書 8..12 天後才結算：寄出後 14 天內不重寄；親善交歡（0）拉長到 45 天避免連續狂寄燒錢；寄不出 30 天後再試。
        _letterCooldown[LetterKey(kind, force)] = _bs.ElapsedDays + (sent ? (kind == 0 && !Phase41Flags.NoEquip ? 45 : 14) : 30);
        if (sent && kind == 4) _intentWar.Add(force);
        if (sent && kind == 4 && _attritionFor.Contains(force))
        {
            _bs.P40.Add("attrition.declare");
            _bs.P40.Note($"第 {_bs.ElapsedDays} 天 消耗戰宣戰：{_bs.Data.Texts.ForceName(force)}#{force}（我方戰力 {Nav.MyPower():F0}、它最強艦隊 {StrongestFleet(force):F0}、金 {_bs.Gold:N0}）");
        }
        if (sent && kind == 4) WarsDeclared.Add($"第 {_bs.ElapsedDays} 天 對 {_bs.Data.Texts.ForceName(force)}#{force} 寄宣戰布告");
    }

    /// <summary>宣戰紀錄（報告用）。</summary>
    public List<string> WarsDeclared { get; } = new();

    private int HeldCargo(int cid) => Planner.HeldCargo().Count(h => h.Cid == cid);

    /// <summary>港 t 的特產（不論本月配額）有商品 cid。</summary>
    private bool SellsCommodity(int t, int cid)
    {
        try
        {
            RuleBook r = R;
            for (int slot = 0; slot < 5; slot++)
            {
                if (r.Specialty.GetSpecialtyGrade(t, slot) >= Uw4Constants.NO_SLOT) continue;
                if (r.Specialty.GetSpecialtyCommodity(t, slot, true) == cid) return true;
            }
        }
        catch { /* 換世界中 */ }
        return false;
    }

    /// <summary>到「能寄 kind 文書給 force」的同業公會（Core 預檢 LetterMenu／LetterTargets）；冷卻中或沒有港回 null。</summary>
    private Target? LetterTown(int kind, int force, Func<int, int?, Target?> townTarget)
    {
        if (LetterCooling(kind, force)) return null;
        if (kind == 4 && Base.Port.ProxySiegeRisk(force)) return null;
        return Planner.KnownTowns().Where(t => !Planner.Avoided(t) && Base.Port.LetterPossible(t, kind, force))
            .Select(t => townTarget(t, 5)).Where(t => t != null).OrderBy(t => t!.Cost).FirstOrDefault();
    }

    /// <summary>
    /// 宣戰前的戰力與資金門檻（HTN「準備戰力與資金」）：4 艘以上、艦隊戰力（耐久＋2×水手）≥ 1200、存款 ≥ 25 萬、同時交戰的勢力不超過 2 個。
    /// </summary>
    private bool WarReady(out string why)
    {
        int wars = 0;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++) if (f != W.PlayerForceId && W.Forces[f].CapitalTownId != Uw4Constants.NO_TOWN && AtWar(f)) wars++;
        double power = Nav.MyPower();
        int need = WarPowerNeed;
        int maxWars = _bs.Gold >= 800000 ? 3 : 2;
        // Phase 4.1/4.3：戰力與資金夠時放寬同時交戰數；連射砲 #5 主力艦隊（≥3 艘）即便剛花完投資現金回落，仍保留 6～12 交戰上限（修伍丁 S8 6/7 卡在「已與 2 個勢力交戰」2,700 天）。
        if (!Phase41Flags.NoWarCap)
        {
            int rapid = Nav.War.RapidGunShips();
            if (_bs.Gold >= 2000000 && (power >= 3500 || rapid >= 3)) maxWars = 12;
            else if (!Phase43Flags.NoCombat43 && rapid >= 3 && _bs.Gold >= 250000)
                maxWars = Math.Max(maxWars, _bs.Gold >= 800000 || Base.Port.ActiveProxyFleets() >= 2 ? 12 : 6);
            else if (power >= 6000 && _bs.Gold >= 1500000) maxWars = 6;
            else if (power >= 4500 && _bs.Gold >= 1200000) maxWars = 4;
            else if (power >= 3000 && _bs.Gold >= 1000000) maxWars = Math.Max(maxWars, 4);
            wars = 0;
            for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
            {
                if (f == W.PlayerForceId || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN || !AtWar(f)) continue;
                double sf = StrongestFleet(f);
                if (!Phase43Flags.NoCombat43 && rapid >= 3 && sf < 3500) continue;
                if (sf * 3 > Math.Max(power, Nav.War.StrategicPower(f))) wars++;
            }
        }
        why = _bs.ShipCount < 4 ? $"船 {_bs.ShipCount} 艘（要 ≥4）" : _bs.Gold < 250000 ? $"金 {_bs.Gold:N0}（要 ≥250,000）"
            : power < need ? $"艦隊戰力 {power:F0}（耐久＋2×水手，要 ≥{need}：先在造船廠換大船、換砲）" : wars >= maxWars ? $"已與 {wars} 個勢力交戰" : "";
        if (power < need && _bs.ShipCount >= 4) _powerShortDay = _bs.ElapsedDays;
        return why.Length == 0;
    }

    /// <summary>
    /// Phase 4.1 停戰紀律：f 是主線要消滅（DestroyForce 葉子）、要擠它市佔（雷達要勢力值的大海域裡它有佔有率）、或刻意宣戰的對象。
    /// 這種對象在我方戰力壓過它最強艦隊時不寄停戰（4.0 伍丁戰力 2,688 對最強 1,519 的埃斯皮諾沙連寄 8 次停戰）。
    /// </summary>
    private bool WarTarget(int f)
    {
        if (_intentWar.Contains(f) || _attritionFor.Contains(f)) return true;
        RadarResult? r = SafeScan();
        if (r == null) return false;
        if (r.Leaves.Any(l => l.Kind is LeafKind.DestroyForce && l.ForceId == f)) return true;
        var regions = r.Leaves.Where(l => l.Kind == LeafKind.GainShare && l.Region is int).Select(l => l.Region!.Value).ToHashSet();
        if (regions.Count == 0) return false;
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t) || !regions.Contains(TownQueries.RegionOf(W, t))) continue;
            if (W.Towns[t].ForceShares.Any(x => x.ForceId == f && x.SharePercent > 0)) return true;
        }
        return false;
    }

    private bool CountTruceBlock41()
    {
        _bs.P41.Add("truce.blocked41");
        return true;
    }

    /// <summary>
    /// Phase 3.7：宣戰要的艦隊戰力隨資金放寬——資金越多，交戰中被擊沉的損失越能靠換船補回，而大海域空額不夠時不宣戰就永遠擠不動：
    /// 80 萬以上 750、40 萬以上 950、其他 1200（Phase 3.6 固定 1200，拉斐爾 5 艘大船戰力 1150 上下，430 萬金卻一直不能宣戰）。
    /// </summary>
    private int WarPowerNeed => _bs.Gold >= 800000 ? 750 : _bs.Gold >= 400000 ? 900 : 1100;

    private long _powerShortDay = -1;
    private string _warSkipNote = "";

    /// <summary>
    /// 能不能靠投資把 force 擠到滅亡：它有佔有率的港要都不是受保護母港、不是它獨佔（≥100%）、要有王宮／總督府或交易所可投；
    /// 估計成本（各港它的佔有率 × 每袋金額）在可花的錢的 70% 內；港數不超過 10。
    /// </summary>
    private bool DestroyFeasible(int force, out string why) => DestroyFeasible(force, out why, assumeSieged: false);

    /// <summary>assumeSieged＝假設它的獨佔港都已攻港開城（佔有率 88%）：Phase 3.8 用來判斷「攻港之後擠得完嗎」。</summary>
    private bool DestroyFeasible(int force, out string why, bool assumeSieged)
    {
        var towns = ForceTowns(force).ToList();
        why = "";
        if (towns.Count == 0) { why = "它已沒有任何佔有率"; return false; }
        if (towns.Count > 18) { why = $"它有 {towns.Count} 個港的佔有率（太大）"; return false; }
        long cost = 0;
        foreach (int t in towns)
        {
            Town town = W.Towns[t];
            if (TownShareRules.IsProtectedHomePort(W, t)) { why = $"{_bs.TownName(t)} 是受保護母港（他方不能投資）"; return false; }
            int sh = town.ForceShares.Where(x => x.ForceId == force).Sum(x => x.SharePercent);
            bool palace = (town.FacilityBitmask & ((1u << 6) | (1u << 7))) != 0, exchange = (town.FacilityBitmask & 2u) != 0;
            if (sh >= 100 && assumeSieged && palace) sh = 88;
            if (sh >= 100) { why = $"{_bs.TownName(t)} 被它獨佔（合約、投資都不收）"; return false; }
            if (!palace && !(exchange && Planner.Share(t) > 0)) { why = $"{_bs.TownName(t)} 沒有可簽約／投資的設施"; return false; }
            long bag;
            try { bag = Math.Max(1, (long)Math.Min(R.Investment.CalcInvestRange(t, 0), palace ? R.Palace.MilitaryStep(t) : long.MaxValue)); }
            catch { bag = Math.Max(1, town.EconomyDev / 2); }
            cost += sh * bag;
        }
        if (cost > (long)(Math.Max(0, (long)_bs.Gold - InfluenceReserve) * 0.7) + (AtWar(force) ? 200000 : 0))
        {
            why = $"估計要 {cost:N0} 金（{towns.Count} 港），錢不夠";
            return false;
        }
        return true;
    }

    /// <summary>海域 region 空額不夠時要宣戰的對象：在該海域佔有率總和大、艦隊船少的勢力（不是玩家、同盟、宗主／附庸、受保護母港主人）。</summary>
    private int? WarOpening(int region)
    {
        int me = W.PlayerForceId, best = -1;
        double bestScore = 0;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
        {
            if (f == me || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN || AtWar(f)) continue;
            if (W.Forces[f].OverlordForceId == me || W.Forces[me].OverlordForceId == f) continue;
            int lo = Math.Min(me, f), hi = Math.Max(me, f);
            if (hi < W.Forces[lo].DiplomaticStates.Length && W.Forces[lo].DiplomaticStates[hi] == 1) continue;
            int share = 0;
            int monoShare = 0;
            for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
            {
                if (!TownQueries.IsActive(W, t) || TownQueries.RegionOf(W, t) != region || TownShareRules.IsProtectedHomePort(W, t)) continue;
                int m = W.Towns[t].ForceShares.Where(x => x.ForceId == f && x.SharePercent >= 100).Sum(x => x.SharePercent);
                monoShare += m;
                if (Influence.Option(t) == null && Planner.Share(t) == 0 && !Planner.Contractable(t)) continue;
                share += W.Towns[t].ForceShares.Where(x => x.ForceId == f && x.SharePercent < 100).Sum(x => x.SharePercent);
            }
            // Phase 4.1c：若該海域全部被 100% 獨佔（share < 15 但 monoShare >= 100，例如東亞來島家），也允許納入宣戰候選以便攻港破獨佔。
            int effShare = share >= 15 ? share : (!Phase41Flags.NoRapidKite && monoShare >= 100 ? monoShare / 4 : 0);
            if (effShare < 15) continue;
            int ships = 0;
            double strongest = 0;
            foreach (Fleet fl in W.Fleets)
            {
                // Phase 4.0：Fleet.ForceId 不可信，改用 FleetForce（由司令推算，和 Core FleetQueries 一致）。
                if ((Phase40Flags.NoForceFix ? fl.ForceId : FleetForce(fl)) != f || (fl.NavigationFlags & 1) != 0) continue;
                int n = fl.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP);
                ships += n;
                double p = Nav.FleetPower(fl);
                strongest = Math.Max(strongest, p > 0 ? p : n * 220.0);
            }
            // Phase 3.7：只對「最強一支艦隊打得過」（我方戰力 ≥ 它的 1.1 倍）的勢力宣戰——第一版戰力 993 對巴夏軍宣戰，第 3787 天被擊沉。
            // Phase 4.1b：改用 StrategicPower(f) 評估「決戰補人後／連射砲 #5 無傷風箏」的真實戰力，打破精簡水手雞生蛋死鎖。
            double myStrat = Nav.War.StrategicPower(f);
            if (strongest * 1.1 > myStrat)
            {
                if (_bs.ShipCount >= 4) _powerShortDay = _bs.ElapsedDays; // 讓港內滿編水手、提早換船
                _warSkipNote = $"{_bs.Data.Texts.ForceName(f)}#{f} 最強艦隊約 {strongest:F0}＞我方 {myStrat:F0}/1.1";
                continue;
            }
            double score = effShare / (1.0 + ships / 6.0);
            if (score > bestScore)
            {
                bestScore = score;
                best = f;
            }
        }
        return best >= 0 ? best : null;
    }

    /// <summary>
    /// 威壓的下一步（original_vassalage_oracle.md §3.3、§5.2）：成功指數（Core SubjugateIndex）＞ 255 → 寄威壓（5）；
    /// 否則友好度還沒到 95 → 先寄親善交歡（0）把友好度拉高；都不行回 -1（原因寫在 why）。外交官說明力要 ≥ 200。
    /// </summary>
    private int SubjugateKind(int force, out string why)
    {
        why = "";
        try
        {
            RuleBook r = R;
            int el = r.Schemes.Eloquence();
            if (el < 200) { why = $"威壓 {_bs.Data.Texts.ForceName(force)}：外交官說明力 {el} < 200"; return -1; }
            // Phase 4.1b 親善紀律：還沒持有目標勢力所在任一大海域的霸者之證、或正交戰中、或即使友好度拉滿 100 成功指數仍 ≤ 255 →
            // 絕不狂寄無效親善交歡（先前外交官破 200 後拉斐爾狂寄 59 封、蒂雅狂寄 34 封，把 3,000 天與國庫燒光）。
            if (!Phase41Flags.NoEquip)
            {
                bool hasProof = false;
                for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
                {
                    if (!TownQueries.IsActive(W, t)) continue;
                    if (!W.Towns[t].ForceShares.Any(s => s.ForceId == force && s.SharePercent > 0)) continue;
                    int rg = TownQueries.RegionOf(W, t);
                    if (rg < Radar.Proofs.Count && Radar.Live.ItemHeld(Radar.Proofs[rg])) { hasProof = true; break; }
                }
                if (!hasProof) { why = $"威壓 {_bs.Data.Texts.ForceName(force)}：尚未持有它所在大海域的霸者之證"; return -1; }
            }
            int idx = r.Schemes.SubjugateIndex(W.PlayerForceId, force, el);
            if (idx > 255) return 5;
            if (!Phase41Flags.NoEquip && AtWar(force)) { why = $"威壓 {_bs.Data.Texts.ForceName(force)}：交戰中不寄親善"; return -1; }
            int fr = SchemeRules.Friendship(W, W.PlayerForceId, force);
            if (!Phase41Flags.NoEquip && idx + (100 - fr) <= 255)
            {
                why = $"威壓 {_bs.Data.Texts.ForceName(force)}：即使友好度拉滿 100 指數仍只有 {idx + 100 - fr} ≤ 255，要先拉高勢力值";
                return -1;
            }
            if (fr < 95) return 0;
            why = $"威壓 {_bs.Data.Texts.ForceName(force)}：成功指數 {idx} ≤ 250（友好度已 {fr}），要再提高勢力值";
            return -1;
        }
        catch (Exception ex)
        {
            why = "威壓預檢例外：" + ex.Message;
            return -1;
        }
    }

    // ───────────────────────── Phase 3.6：P0-1／P0-2 實戰紀錄 ─────────────────────────

    private HashSet<int> _aliveLast;
    private Dictionary<int, uint> _protLast;
    private readonly Dictionary<int, long> _protInvestDay = new();
    private int _winsLast;
    private long _lastWinDay = -999;
    private HashSet<int> _warsLast = new();

    /// <summary>勢力滅亡紀錄（第幾天、誰、原因歸類：Bot 投資擠市佔／Bot 海戰／NPC 互打或其他）。</summary>
    public List<string> ForceDeaths { get; } = new();

    public int BotDestroyed { get; private set; }

    /// <summary>保護港新開設施紀錄（第幾天、哪港、開了什麼、Bot 有沒有投資過）。</summary>
    public List<string> ProtectedUnlockLog { get; } = new();

    private void TrackWorld(long day)
    {
        try
        {
            if (_bs.BattlesWon != _winsLast)
            {
                _winsLast = _bs.BattlesWon;
                _lastWinDay = day;
            }
            HashSet<int> alive = AliveForces();
            foreach (int f in _aliveLast.Where(f => !alive.Contains(f)))
            {
                string cause;
                if (_lastSqueeze.TryGetValue(f, out long sq) && day - sq <= 5)
                {
                    cause = "Bot 投資擠市佔（交戰中勢力佔有率歸 0 → P0-1 CheckLostTown → DissolveForce）";
                    BotDestroyed++;
                }
                else if (_warsLast.Contains(f) && day - _lastWinDay <= 3)
                {
                    cause = "Bot 海戰（剛打贏交戰中的它）";
                    BotDestroyed++;
                }
                else cause = "NPC 互打／其他（非 Bot 直接造成）";
                string line = $"第 {day} 天 {_bs.Data.Texts.ForceName(f)}#{f} 滅亡（本據地＝98）：{cause}";
                ForceDeaths.Add(line);
                if (Log.Count < 20000) Log.Add("[勢力滅亡] " + line);
            }
            _aliveLast = alive;
            _warsLast = alive.Where(AtWar).ToHashSet();
            foreach ((int t, uint before) in _protLast.ToList())
            {
                uint now = W.Towns[t].FacilityBitmask;
                uint opened = now & ~before;
                if (opened != 0)
                {
                    string what = string.Join("、", Enumerable.Range(0, 12).Where(b => (opened & (1u << b)) != 0).Select(b => GameSession.FacilityName(b)));
                    string by = _protInvestDay.TryGetValue(t, out long d0) ? $"Bot 第 {d0} 天最後一次投資" : "Bot 沒投資過（自然成長或事件）";
                    string line = $"第 {day} 天 保護港 {_bs.TownName(t)}({t}) 新開 {what}（商業 {W.Towns[t].EconomyDev}／武裝 {W.Towns[t].MilitaryDev}；{by}）";
                    ProtectedUnlockLog.Add(line);
                    if (Log.Count < 20000) Log.Add("[P0-2] " + line);
                }
                _protLast[t] = now;
            }
        }
        catch { /* 換世界中 */ }
    }

    // ───────────────────────── P0 實證統計 ─────────────────────────

    public HashSet<int> AliveForces() => Enumerable.Range(0, Math.Min(25, W.Forces.Length)).Where(f => W.Forces[f].CapitalTownId != 98).ToHashSet();

    public Dictionary<int, uint> ProtectedBits() => Enumerable.Range(0, Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length))
        .Where(t => TownShareRules.IsProtectedHomePort(W, t)).ToDictionary(t => t, t => W.Towns[t].FacilityBitmask);
}
