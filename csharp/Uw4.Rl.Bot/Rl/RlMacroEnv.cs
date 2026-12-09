using Uw4.Bot.Graph;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Bot.Quest;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Rl;

/// <summary>
/// UW4 宏動作環境（供攻略劇本老師、單元測試與 Python Gymnasium / MaskablePPO Bridge 共用）：
/// - 嚴守紅線：觀測與遮罩只讀玩家可觀測世界狀態，不讀 seed／RngState、不呼叫 7 處禁函式、不複製世界試擲。
/// - 每次 StepMacro(actionId) 推進底層執行器直到下一次靠港決策邊界（或海上超過 35 天／對局結束）。
/// - 執行器手腳交由修好的 BasePlayer＋PortManager＋QuestPlayer 葉子負責，上層僅選擇 0..12 平坦宏動作槽位。
/// </summary>
public sealed class RlMacroEnv
{
    private readonly BotSession.GameData _gameData;
    private readonly GameKnowledge _knowledge;
    private readonly bool _fastMode;
    private readonly long _maxDays;
    private readonly int _maxSteps;
    private readonly TimeSpan _wallBudget;

    private BotSession? _bs;
    private QuestPlayer? _qp;
    private int _hero = 5;
    private bool _done;
    private long _lastDay;
    private int _lastCerts;
    private int _lastMustDone;
    private int _currentTown = -1;
    private bool _hitDecideBoundary;
    private MacroAction _lastAction = MacroAction.FocusRegion3;
    private DateTime _deadline;
    private long _lastWarUpgradeDay = -999;
    private long _lastAccelDay = -999;
    private long _sofalaTriedDay = -999;
    private long _lastProxyFormDay = -999;
    private long _lastSailSprintDay = -999;
    private long _lastRecruitDay = -999;
    private long _charlieTriedDay = -999;
    private long _sherTriedDay = -999;
    private int _nagapurStepsTaken;

    // 伍丁必留主隊夥伴（Core 查證：#88 米哈易爾、#37 謝爾、#21 查理）
    private static readonly int[] WoodinKeepInFleet = [88, 37, 21];
    // 伍丁順路預購公會遺跡地圖（#166 索法拉巴斯拉地圖、#164 雅加達麻六甲寺院地圖、#161 斯德哥爾摩漢堡教堂地圖）
    private static readonly int[] WoodinPrebuyMaps = [166, 164, 161];

    public RlMacroEnv(string root, bool fastMode = true, long maxDays = 10000, int maxSteps = 600000, TimeSpan? wallBudget = null)
    {
        _gameData = BotSession.GameData.Load(root);
        _knowledge = new GameKnowledge(Path.Combine(root, "data"), Path.Combine(root, "saves"));
        _fastMode = fastMode;
        _maxDays = maxDays;
        _maxSteps = maxSteps;
        _wallBudget = wallBudget ?? TimeSpan.FromMinutes(15);
    }

    public BotSession? Session => _bs;
    public QuestPlayer? Quest => _qp;
    public BasePlayer? Player => _qp?.Base;
    public bool IsDone => _done;

    /// <summary>開新局並推進至開局事件後第一個宏決策點（可選 recordTapePath 錄製 ActionTape 供 tape-replay／Godot 錄影）。</summary>
    public MacroStepResult Reset(int hero, int seed, string? recordTapePath = null, bool preferSchemeB = false, bool contractThrottle = false, bool fastOpeningV58 = false, bool fastPortOps = false, bool fastEconomyReady = false, bool tavernTreatAll = false)
    {
        _hero = hero;
        uint rngSeed = (uint)seed * 1000u + (uint)hero;
        _bs = BotSession.StartHero(_gameData, hero, rngSeed);
        _bs.FastMode = _fastMode;
        if (!string.IsNullOrWhiteSpace(recordTapePath))
        {
            _bs.Tape = ActionTape.Open(recordTapePath, _bs, hero, rngSeed);
        }
        _qp = new QuestPlayer(_knowledge, _bs, hero, seed);
        _qp.Base.Port.PreferSchemeBOpening = preferSchemeB;
        _qp.Base.Port.OpeningContractThrottle = contractThrottle;
        _qp.Base.Port.FastOpeningV58 = fastOpeningV58;
        _qp.Base.Port.FastPortOps = fastPortOps;
        _qp.Base.Port.TavernTreatAll = tavernTreatAll;
        _qp.FastEconomyReady = fastEconomyReady;
        if (hero == 5)
        {
            foreach (int pid in WoodinKeepInFleet)
                _qp.Base.Port.ExtraProtectedCompanions.Add(pid);
            foreach (int itemId in WoodinPrebuyMaps)
                _qp.PrebuyGuildItems.Add(itemId);
            // 伍丁先收印度洋米哈易爾 #88，再沿東進環球圈攻略
            _qp.ForcedFocusRegion = 3;
        }
        _qp.Base.OnDecideBoundary = town =>
        {
            _currentTown = town;
            _hitDecideBoundary = true;
        };
        _qp.Base.BeginMacroRun();
        _deadline = DateTime.UtcNow + _wallBudget;
        _done = false;
        _lastDay = 0;
        _lastCerts = 0;
        _lastMustDone = 0;
        _lastWarUpgradeDay = -999;
        _lastAccelDay = -999;
        _sofalaTriedDay = -999;
        _lastProxyFormDay = -999;
        _lastSailSprintDay = -999;
        _lastRecruitDay = -999;
        _charlieTriedDay = -999;
        _sherTriedDay = -999;
        _nagapurStepsTaken = 0;
        _currentTown = _bs.CurrentTown;
        if (_currentTown == Uw4Constants.NO_TOWN) _currentTown = hero == 5 ? 38 : 0;

        // 推進到開局劇情（如伍丁 E37）播完，最多 200 步避免跳過第一次港內整備。
        AdvanceUntilBoundary(maxMicroSteps: 200, maxDeltaDays: 5);
        return BuildResult(reward: 0f);
    }

    /// <summary>執行一個離散宏動作（0..12），回傳下一個宏決策點的觀測、獎勵、終止旗標與合法遮罩。</summary>
    public MacroStepResult StepMacro(int actionId)
    {
        if (_bs == null || _qp == null) throw new InvalidOperationException("Must call Reset() before StepMacro().");
        if (_done) return BuildResult(reward: 0f);
        if (actionId < 0 || actionId >= MacroSpace.ActionCount)
            throw new ArgumentOutOfRangeException(nameof(actionId), $"Action {actionId} out of [0, {MacroSpace.ActionCount - 1}].");

        bool[] mask = ComputeActionMask();
        if (!mask[actionId])
        {
            // 若上層傳入被遮罩的非法動作，安全退回第一個合法動作（Mask 單元測試另外驗證非空與合法性）。
            actionId = Array.IndexOf(mask, true);
            if (actionId < 0) actionId = (int)MacroAction.TradeMerchant;
        }

        _lastAction = (MacroAction)actionId;
        ApplyMacroAction(_lastAction);

        long dayBefore = _bs.ElapsedDays;
        int certsBefore = _qp.HeldProofCount;
        int mustBefore = CountMustDone();

        AdvanceUntilBoundary(maxMicroSteps: 20000, maxDeltaDays: 60);

        long dayAfter = _bs.ElapsedDays;
        int certsAfter = _qp.HeldProofCount;
        int mustAfter = CountMustDone();

        float reward = ComputeReward(dayAfter - dayBefore, certsAfter - certsBefore, mustAfter - mustBefore);
        _lastDay = dayAfter;
        _lastCerts = certsAfter;
        _lastMustDone = mustAfter;

        if (_done && _bs.Tape != null)
        {
            try { _bs.Tape.Close(_bs, _qp.Base.StopReason); }
            catch { }
        }
        return BuildResult(reward);
    }

    private void ApplyMacroAction(MacroAction act)
    {
        QuestPlayer qp = _qp!;
        PortManager port = qp.Base.Port;
        BotSession bs = _bs!;

        // 先重設前一次宏動作的覆寫
        qp.MacroYieldToTrade = false;
        qp.MacroOverrideGoal = null;
        qp.SuppressNonEndingWork = false;
        port.DesiredDeckMode = PortManager.DeckMode.Default;
        port.ForcedRefitIntent = null;
        port.WarRefitGoldOverride = null;
        port.WarRefitKeepOverride = null;
        port.AggressiveFullInvest = false;
        port.FullInvestTownId = null;
        port.ForcedProxyForm = false;

        switch (act)
        {
            case >= MacroAction.FocusRegion0 and <= MacroAction.FocusRegion6:
                {
                    int reg = (int)act;
                    bool switched = qp.ForcedFocusRegion != reg;
                    qp.ForcedFocusRegion = reg;
                    if (switched) qp.ClearRegionCooldowns(reg);
                    port.DesiredDeckMode = PortManager.DeckMode.Default;
                    break;
                }
            case MacroAction.TradeMerchant:
                qp.MacroYieldToTrade = true;
                port.DesiredDeckMode = PortManager.DeckMode.Trade;
                port.ForcedRefitIntent = PortManager.RefitIntent.MerchantCargo;
                break;

            case MacroAction.UpgradeWarFleet:
                _lastWarUpgradeDay = bs.ElapsedDays;
                port.DesiredDeckMode = PortManager.DeckMode.Battle;
                port.ForcedRefitIntent = PortManager.RefitIntent.War;
                port.WarRefitGoldOverride = 280000;
                port.WarRefitKeepOverride = 100000;
                qp.MacroOverrideGoal = ctx => PickBestShipyardGoal(ctx);
                break;

            case MacroAction.FullInvestFocusRegion:
                {
                    int reg = CurrentOrFocusRegion();
                    port.DesiredDeckMode = PortManager.DeckMode.Trade;
                    port.AggressiveFullInvest = true;
                    qp.MacroOverrideGoal = ctx => PickFullInvestTownGoal(ctx, reg);
                    break;
                }
            case MacroAction.AttackFocusForce:
                {
                    int reg = CurrentOrFocusRegion();
                    bool switched = qp.ForcedFocusRegion != reg;
                    qp.ForcedFocusRegion = reg;
                    if (switched) qp.ClearRegionCooldowns(reg);
                    port.DesiredDeckMode = PortManager.DeckMode.Battle;
                    port.AggressiveFullInvest = true;
                    port.WarRefitGoldOverride = 280000;
                    port.WarRefitKeepOverride = 100000;
                    qp.MacroOverrideGoal = ctx => PickAttackBuyoutGoal(ctx, reg);
                    break;
                }
            case MacroAction.RushEndingPort:
                {
                    qp.SuppressNonEndingWork = true;
                    port.DesiredDeckMode = PortManager.DeckMode.Sail;
                    port.ForcedRefitIntent = PortManager.RefitIntent.SailsOnly;
                    qp.MacroOverrideGoal = ctx => BuildEndgameRushGoal(ctx);
                    break;
                }
            case MacroAction.RegionAccelerator:
                {
                    _lastAccelDay = bs.ElapsedDays;
                    port.DesiredDeckMode = PortManager.DeckMode.Trade;
                    port.AggressiveFullInvest = true;
                    qp.MacroOverrideGoal = ctx => PickWoodinAcceleratorGoal(ctx);
                    break;
                }
            case MacroAction.FormProxyFleet:
                {
                    _lastProxyFormDay = bs.ElapsedDays;
                    port.ForcedProxyForm = true;
                    port.DesiredDeckMode = PortManager.DeckMode.Trade;
                    qp.MacroOverrideGoal = ctx => PickProxyShipyardGoal(ctx);
                    break;
                }
            case MacroAction.FastSailSprint:
                {
                    _lastSailSprintDay = bs.ElapsedDays;
                    port.DesiredDeckMode = PortManager.DeckMode.Sail;
                    port.ForcedRefitIntent = PortManager.RefitIntent.SailsOnly;
                    qp.MacroOverrideGoal = ctx => PickSailUpgradeGoal(ctx);
                    break;
                }
            case MacroAction.RecruitKeyCompanion:
                {
                    _lastRecruitDay = bs.ElapsedDays;
                    port.DesiredDeckMode = PortManager.DeckMode.Sail;
                    qp.MacroOverrideGoal = ctx => PickKeyCompanionGoal(ctx);
                    break;
                }
        }
    }

    private GoalDecision? PickProxyShipyardGoal(PlayerContext ctx)
    {
        BotSession bs = _bs!;
        World w = bs.World;
        int here = ctx.CurrentTown;
        if (ctx.Planner.HasShipyard(here) && (w.Towns[here].TownFlags & 4) == 0)
            return null;
        int bestTown = -1;
        double bestDays = double.MaxValue;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!ctx.Planner.HasShipyard(t) || (w.Towns[t].TownFlags & 4) != 0) continue;
            double d = ctx.Planner.Days(here, t);
            if (d <= 25 && d < bestDays)
            {
                bestDays = d;
                bestTown = t;
            }
        }
        if (bestTown < 0) return null;
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, bestTown, bs.TownName(bestTown)), 910, $"前往船廠 {bs.TownName(bestTown)} 籌組地方艦隊加速資金與勢力");
    }

    private GoalDecision? PickSailUpgradeGoal(PlayerContext ctx)
    {
        BotSession bs = _bs!;
        World w = bs.World;
        int here = ctx.CurrentTown;
        if (_qp!.Base.Port.CountMissingSails() < 3 || bs.Gold < 40000) return null;
        if (ctx.Planner.HasShipyard(here) && (w.Towns[here].TownFlags & 4) == 0)
            return null;
        int bestTown = -1;
        double bestDays = double.MaxValue;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!ctx.Planner.HasShipyard(t) || (w.Towns[t].TownFlags & 4) != 0) continue;
            double d = ctx.Planner.Days(here, t);
            if (d <= 20 && d < bestDays)
            {
                bestDays = d;
                bestTown = t;
            }
        }
        if (bestTown < 0) return null;
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, bestTown, bs.TownName(bestTown)), 895, $"前往船廠 {bs.TownName(bestTown)} 加滿全隊追加帆提速");
    }

    private GoalDecision? PickKeyCompanionGoal(PlayerContext ctx)
    {
        if (_hero != 5) return null;
        BotSession bs = _bs!;
        World w = bs.World;
        int here = ctx.CurrentTown;
        // 1. 東南亞嘉定 #81 收查理 #21（免去日後 391 天里斯本 E145 繞路，東亞 E261 直接在旅館 100% 合成！）
        if (!PersonInPlayerForce(21) && here != 81 && bs.ElapsedDays - _charlieTriedDay >= 150 && (w.Towns[81].TownFlags & 4) == 0 && ctx.Planner.Days(here, 81) <= 35)
        {
            _charlieTriedDay = bs.ElapsedDays;
            return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, 81, bs.TownName(81)), 930, "直取嘉定交易所招募查理 #21（省去里斯本繞路）");
        }
        // 2. 地中海亞力山卓 #25 收謝爾 #37（限已進入地中海 Region 1 且 E243 米哈易爾已同行，絕不從印度洋／非洲半路硬拉！）
        bool inMed = here >= 0 && here < Uw4Constants.TOWN_COUNT && TownQueries.RegionOf(w, here) == 1;
        if (inMed && HasMikhail() && !PersonInPlayerForce(37) && here != 25 && bs.ElapsedDays - _sherTriedDay >= 180 && (w.Towns[25].TownFlags & 4) == 0)
        {
            _sherTriedDay = bs.ElapsedDays;
            return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, 25, bs.TownName(25)), 930, "直取亞力山卓招募謝爾 #37（解鎖地中海＋印度洋主線）");
        }
        return null;
    }

    private GoalDecision? PickBestShipyardGoal(PlayerContext ctx)
    {
        BotSession bs = _bs!;
        World w = bs.World;
        int here = ctx.CurrentTown;
        int bestTown = -1;
        double bestScore = double.MinValue;
        bool hasRapidPort = false;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (ctx.Planner.HasShipyard(t) && (w.Towns[t].TownFlags & 4) == 0 && w.Towns[t].MilitaryDev >= 7000)
            {
                hasRapidPort = true;
                break;
            }
        }
        int warships3g = bs.PlayerShips.Count(s => s.RoomTypes.Count(r => r == 8) >= 3);
        int rapidShips = _qp!.Base.Navigator.War.RapidGunShips();
        bool onlyNeedRapid = warships3g >= 4 && rapidShips < 3;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!ctx.Planner.HasShipyard(t)) continue;
            if ((w.Towns[t].TownFlags & 4) != 0) continue;
            int mil = w.Towns[t].MilitaryDev;
            if (onlyNeedRapid)
            {
                if (hasRapidPort && mil < 7000) continue;
                if (!hasRapidPort && mil < 4500) continue;
            }
            else if (mil < 2500) continue;
            double days = t == here ? 0 : ctx.Planner.Days(here, t);
            double maxDays = mil >= 7000 ? 100 : 40;
            if (days > maxDays) continue;
            double bonus = mil >= 7000 ? 6000.0 : (!hasRapidPort && mil >= 4500 && bs.Gold >= 550000 ? 2000.0 : 0.0);
            double score = mil + bonus - days * 95.0;
            if (score > bestScore)
            {
                bestScore = score;
                bestTown = t;
            }
        }
        if (bestTown < 0 || bestTown == here) return null;
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, bestTown, bs.TownName(bestTown)), 900, $"前往高武裝軍港 {bs.TownName(bestTown)}（武裝 {w.Towns[bestTown].MilitaryDev}）改造戰艦");
    }

    private GoalDecision? PickAttackBuyoutGoal(PlayerContext ctx, int region)
    {
        BotSession bs = _bs!;
        World w = bs.World;
        if (bs.Gold < 150000) return null;
        int here = ctx.CurrentTown;
        int me = w.PlayerForceId;
        int bestTown = -1;
        double bestScore = double.MinValue;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(w, t) || TownQueries.RegionOf(w, t) != region) continue;
            bool angry = (w.Towns[t].TownFlags & 4) != 0;
            if (angry && bs.Gold < 250000) continue;
            if (ctx.Planner.Share(t) <= 0) continue;
            // 專門針對「已開城或已有份額、且同港仍有交戰中敵方勢力可擠」的港，一口氣單趟解怒＋買滿 100% 踢除敵勢力！
            bool hasWarEnemy = false;
            foreach (TownForceShare fs in w.Towns[t].ForceShares)
            {
                if (fs.ForceId != Uw4Constants.NO_FORCE && fs.ForceId != me && fs.SharePercent > 0 && IsAtWarWith(fs.ForceId))
                {
                    hasWarEnemy = true;
                    break;
                }
            }
            if (!hasWarEnemy) continue;
            int obt = _qp!.Base.Port.ObtainableSharePoints(t);
            if (obt <= 0) continue;
            int step = Math.Max(1, ctx.Planner.InvestStep(t));
            if (bs.Gold < _qp.Base.Port.SafetyReserve + step * 5L) continue;
            double days = t == here ? 0 : ctx.Planner.Days(here, t);
            if (days > 35) continue;
            double score = obt * 60.0 - days * 50.0 - (angry ? 100.0 : 0.0);
            if (score > bestScore)
            {
                bestScore = score;
                bestTown = t;
            }
        }
        if (bestTown < 0) return null;
        _qp!.Base.Port.FullInvestTownId = bestTown;
        if (bestTown == here) return null;
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, bestTown, bs.TownName(bestTown)), 910, $"攻城後立即買斷 {bs.TownName(bestTown)} 100% 擠出敵對勢力");
    }

    private GoalDecision? PickFullInvestTownGoal(PlayerContext ctx, int region)
    {
        BotSession bs = _bs!;
        World w = bs.World;
        int here = ctx.CurrentTown;
        int bestTown = -1;
        double bestScore = double.MinValue;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(w, t) || TownQueries.RegionOf(w, t) != region) continue;
            if ((w.Towns[t].TownFlags & 4) != 0) continue;
            int obt = _qp!.Base.Port.ObtainableSharePoints(t);
            if (obt <= 0) continue;
            int step = Math.Max(1, ctx.Planner.InvestStep(t));
            if (bs.Gold < _qp.Base.Port.SafetyReserve + step * 5L) continue;
            double days = t == here ? 0 : ctx.Planner.Days(here, t);
            if (days > 25) continue;
            double score = obt * 50.0 - step * 0.05 - days * 45.0;
            if (score > bestScore)
            {
                bestScore = score;
                bestTown = t;
            }
        }
        if (bestTown < 0) return null;
        _qp!.Base.Port.FullInvestTownId = bestTown;
        if (bestTown == here) return null;
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, bestTown, bs.TownName(bestTown)), 880, $"前往 {bs.TownName(bestTown)} 單趟買滿 100% 佔有率");
    }

    private GoalDecision? BuildEndgameRushGoal(PlayerContext ctx)
    {
        BotSession bs = _bs!;
        int here = ctx.CurrentTown;
        // 伍丁結局：先確定 E113（Seq 112）已觸發（任意港），再直奔巴斯拉（38）觸發 E114！
        int endingTown = _hero == 5 ? 38 : bs.World.Forces[bs.World.PlayerForceId].CapitalTownId;
        if (endingTown < 0 || endingTown >= Uw4Constants.TOWN_COUNT) endingTown = 38;
        bool e113Done = _hero != 5 || _qp!.Radar.Live.Completed(112);
        if (!e113Done)
        {
            int near = ctx.Planner.KnownTowns()
                .Where(t => t != here && (bs.World.Towns[t].TownFlags & 4) == 0)
                .OrderBy(t => ctx.Planner.Days(here, t))
                .FirstOrDefault(-1);
            if (near >= 0)
                return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(bs.World, near, bs.TownName(near)), 10000, $"集齊 7/7 霸證，先靠最近港 {bs.TownName(near)} 觸發 E113");
        }
        if (here == endingTown)
            return null;
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(bs.World, endingTown, bs.TownName(endingTown)), 10000, $"集齊 7/7 霸證，直奔結局港 {bs.TownName(endingTown)} 觸發 E114");
    }

    private GoalDecision? PickWoodinAcceleratorGoal(PlayerContext ctx)
    {
        if (_hero != 5) return null;
        BotSession bs = _bs!;
        World w = bs.World;
        int here = ctx.CurrentTown;

        // 加速器 1：納哥普爾破產合約（Core 查證 4 步：索科特拉 #76 100% → 亞丁 #39 100% → 達 20 萬進任一非卡利亥特印度洋港觸發 E45(seq 44) → 進卡利亥特 #42 簽約 E46(seq 45)！）
        bool inIndianOcean = here >= 0 && here < Uw4Constants.TOWN_COUNT && TownQueries.RegionOf(w, here) == 3;
        bool nagapurAlive = 14 < w.Forces.Length && w.Forces[14].CapitalTownId != Uw4Constants.NO_TOWN;
        bool atWarNagapur = IsAtWarWith(14);
        bool e45Done = _qp!.Radar.Live.Completed(44);
        bool e46Done = _qp.Radar.Live.Completed(45);
        if (inIndianOcean && nagapurAlive && !atWarNagapur && !e46Done && _nagapurStepsTaken < 12)
        {
            int s76 = ctx.Planner.Share(76);
            int s39 = ctx.Planner.Share(39);
            if (s76 < 100 && bs.Gold >= 90000 && _qp.Base.Port.ObtainableSharePoints(76) > 0 && here != 76)
            {
                _nagapurStepsTaken++;
                _qp.Base.Port.FullInvestTownId = 76;
                return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, 76, bs.TownName(76)), 920, "納哥普爾合約加速：前往索科特拉買滿 100%");
            }
            if (s39 < 100 && bs.Gold >= 90000 && _qp.Base.Port.ObtainableSharePoints(39) > 0 && here != 39)
            {
                _nagapurStepsTaken++;
                _qp.Base.Port.FullInvestTownId = 39;
                return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, 39, bs.TownName(39)), 920, "納哥普爾合約加速：前往亞丁買滿 100%");
            }
            if (s76 >= 100 && s39 >= 100 && !e45Done && bs.Gold >= 205000)
            {
                // 必須先進一個「非卡利亥特 (#42)」且不等於目前的印度洋港觸發 E45 提案事件！
                int[] triggerCandidates = [40, 41, 38, 76, 39];
                int pick = triggerCandidates
                    .Where(t => t != here && t != 42 && (w.Towns[t].TownFlags & 4) == 0)
                    .OrderBy(t => ctx.Planner.Days(here, t))
                    .FirstOrDefault(-1);
                if (pick >= 0)
                {
                    _nagapurStepsTaken++;
                    return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, pick, bs.TownName(pick)), 920, $"納哥普爾合約加速：進 {bs.TownName(pick)} 觸發 E45 破產提案");
                }
            }
            if (e45Done && !e46Done && bs.Gold >= 110000 && here != 42)
            {
                _nagapurStepsTaken++;
                return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, 42, bs.TownName(42)), 920, "納哥普爾合約加速：進卡利亥特簽約觸發 E46 破產");
            }
        }

        // 加速器 2：索法拉 #34 預購 #166 去帝王清真寺的地圖（2,000 金；靠港時由 PrebuyGuildItems 自動買下）
        if (!_qp!.Radar.Live.ItemHeld(166) && bs.Gold >= 20000 && here != 34 && bs.ElapsedDays - _sofalaTriedDay >= 180 && ctx.Planner.Days(here, 34) <= 20)
        {
            _sofalaTriedDay = bs.ElapsedDays;
            return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(w, 34, bs.TownName(34)), 860, "前往索法拉預購 #166 帝王清真寺地圖");
        }

        return null;
    }

    private void AdvanceUntilBoundary(int maxMicroSteps, int maxDeltaDays)
    {
        BotSession bs = _bs!;
        BasePlayer bp = _qp!.Base;
        long startDay = bs.ElapsedDays;
        _hitDecideBoundary = false;

        for (int i = 0; i < maxMicroSteps; i++)
        {
            if (bs.ElapsedDays >= _maxDays)
            {
                _done = true;
                break;
            }
            if (bs.Steps >= _maxSteps)
            {
                _done = true;
                break;
            }
            if (DateTime.UtcNow > _deadline)
            {
                _done = true;
                break;
            }
            if (!bp.StepOnce())
            {
                _done = true;
                break;
            }
            if (_qp.EndingReached)
            {
                _done = true;
                break;
            }
            // 一旦完成靠港整備並進入 Decide(town) 邊界，或海上已過 maxDeltaDays 天，暫停交棒給上層！
            if (_hitDecideBoundary && i > 0)
            {
                break;
            }
            if (bs.ElapsedDays - startDay >= maxDeltaDays)
            {
                break;
            }
        }
    }

    private float ComputeReward(long deltaDays, int deltaCerts, int deltaMust)
    {
        // 強化速度導向獎勵：每日時間壓力 + 早拿霸證速度加權 + 全區間通關速度獎金（特別重賞 ≤ 3,650 天 10 年內通關！）
        float r = -0.004f * Math.Max(0, deltaDays);
        if (deltaCerts > 0)
        {
            float earlyCertBonus = Math.Max(0f, (6000f - _bs!.ElapsedDays) / 1000f);
            r += (10.0f + earlyCertBonus) * deltaCerts;
        }
        if (deltaMust > 0) r += 1.0f * deltaMust;
        if (_done)
        {
            if (_qp!.EndingReached)
            {
                float speedBonus = Math.Max(0f, (10000f - _bs!.ElapsedDays) / 80f);
                float sub10yrJackpot = Math.Max(0f, (3650f - _bs.ElapsedDays) / 30f);
                r += 100.0f + speedBonus + sub10yrJackpot;
            }
            else if (_qp.Base.StopReason.Contains("GameOver") || _qp.Base.StopReason.Contains("標題"))
            {
                r -= 50.0f;
            }
        }
        return r;
    }

    /// <summary>建構 64 維唯讀觀測（100% 玩家可觀測資訊，絕不碰 seed／RngState）。</summary>
    public float[] ComputeObs()
    {
        float[] obs = new float[MacroSpace.ObsDim];
        BotSession bs = _bs!;
        QuestPlayer qp = _qp!;
        World w = bs.World;
        int here = CurrentTownSafe();
        int curReg = here >= 0 && here < Uw4Constants.TOWN_COUNT ? TownQueries.RegionOf(w, here) : -1;
        int focReg = qp.CurrentFocusRegion;

        for (int r = 0; r < 7; r++)
        {
            obs[r] = qp.IsProofHeld(r) ? 1f : 0f;
            int proofId = r < qp.Radar.Proofs.Count ? qp.Radar.Proofs[r] : -1;
            obs[7 + r] = proofId >= 0 && proofId < w.Items.Length && (w.Items[proofId].Flags & 1) != 0 ? 1f : 0f;
            obs[14 + r] = Math.Clamp(qp.Influence.Current(r) / 3000f, 0f, 2f);
            obs[21 + r] = Math.Clamp(qp.Influence.BestOther(r) / 3000f, 0f, 2f);
            obs[28 + r] = Math.Clamp((float)EstimateRegionDistanceDays(here, r) / 120f, 0f, 2f);
            obs[35 + r] = curReg == r ? 1f : 0f;
            obs[42 + r] = focReg == r ? 1f : 0f;
        }

        obs[49] = (float)Math.Log10(1.0 + Math.Max(0, bs.Gold)) / 7f;
        obs[50] = bs.ShipCount / 5f;
        obs[51] = bs.PlayerShips.Sum(s => s.RoomTypes.Count(rt => rt == 10)) / 25f;
        obs[52] = Math.Clamp((float)qp.Base.Navigator.MyPower() / 5000f, 0f, 2f);
        obs[53] = Math.Clamp(bs.ElapsedDays / 3650f, 0f, 3f);
        obs[54] = qp.Base.Port.ActiveProxyFleets() / 5f;
        obs[55] = qp.Base.Navigator.War.RapidGunShips() / 5f;
        obs[56] = bs.PlayerShips.Count(s => s.RoomTypes.Count(rt => rt == 8) >= 3) / 5f;

        // 關鍵阻擋勢力與伍丁進度標記（全為玩家介面可觀測資訊）
        obs[57] = !qp.Radar.Live.ItemHeld(188) ? 1f : 0f; // 佐伯 #20（金銅布錢 #188 未得）
        obs[58] = ForceAlive(9) ? 1f : 0f;   // 巴夏 #9
        obs[59] = ForceAlive(18) ? 1f : 0f;  // 瑪爾德納德 #18
        obs[60] = ForceAlive(19) ? 1f : 0f;  // 埃斯康特 #19
        obs[61] = HasMikhail() ? 1f : 0f; // 米哈易爾同行（Core E243 設 flag 4 / seq 242，非 Person.ForceId）
        obs[62] = PersonInPlayerForce(37) ? 1f : 0f; // 謝爾 #37 在隊
        obs[63] = PersonInPlayerForce(21) ? 1f : 0f; // 查理 #21 在隊

        // V4 新增 8 維操作狀態觀測（100% 玩家介面可觀測資訊）
        obs[64] = Math.Clamp((float)qp.Base.Navigator.LongPixelsPerDay / 400f, 0f, 2f);
        obs[65] = Math.Clamp(qp.Base.Navigator.SailableDays() / 40f, 0f, 2f);
        obs[66] = Math.Clamp(qp.Base.Port.CountMissingSails() / 15f, 0f, 2f);
        obs[67] = qp.Base.Port.CanFormProxyFleetNow(here) ? 1f : 0f;
        obs[68] = ForceAlive(14) ? 1f : 0f; // 納哥普爾 #14 存活
        obs[69] = Math.Clamp((qp.Base.Planner.Share(76) + qp.Base.Planner.Share(39)) / 200f, 0f, 1f);
        obs[70] = IsAtWarAny() ? 1f : 0f;
        obs[71] = Math.Clamp(MaxFocusRivalMilDev(focReg >= 0 ? focReg : CurrentOrFocusRegion()) / 10000f, 0f, 1.5f);
        return obs;
    }

    private bool IsAtWarAny()
    {
        if (_bs == null) return false;
        World w = _bs.World;
        int me = w.PlayerForceId;
        for (int f = 0; f < w.Forces.Length; f++)
            if (f != me && ForceAlive(f) && IsAtWarWith(f))
                return true;
        return false;
    }

    private float MaxFocusRivalMilDev(int reg)
    {
        if (_bs == null || reg < 0 || reg >= 7) return 0f;
        World w = _bs.World;
        int me = w.PlayerForceId;
        int maxMil = 0;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(w, t) || TownQueries.RegionOf(w, t) != reg) continue;
            bool hasRival = false;
            foreach (TownForceShare fs in w.Towns[t].ForceShares)
                if (fs.ForceId != Uw4Constants.NO_FORCE && fs.ForceId != me && fs.SharePercent > 0 && ForceAlive(fs.ForceId))
                {
                    hasRival = true;
                    break;
                }
            if (hasRival && w.Towns[t].MilitaryDev > maxMil)
                maxMil = w.Towns[t].MilitaryDev;
        }
        return maxMil;
    }

    private bool PersonInPlayerForce(int pid)
        => _bs != null && pid >= 0 && pid < _bs.World.Persons.Length && _bs.World.Persons[pid].ForceId == _bs.World.PlayerForceId;

    /// <summary>Core 查證：伍丁開局收米哈易爾 E243（seq 242）設定事件旗標 4（非變更 Persons[88].ForceId）。</summary>
    private bool HasMikhail()
        => (_qp != null && _qp.Radar.Live.Completed(242)) || PersonInPlayerForce(88);

    /// <summary>建構 13 維合法動作遮罩（保證至少 1 格為 true）。</summary>
    public bool[] ComputeActionMask()
    {
        bool[] mask = new bool[MacroSpace.ActionCount];
        BotSession bs = _bs!;
        QuestPlayer qp = _qp!;

        bool all7 = qp.HeldProofCount >= qp.Radar.Proofs.Count && qp.Radar.Proofs.Count > 0;
        if (all7)
        {
            mask[(int)MacroAction.RushEndingPort] = true;
            return mask;
        }

        for (int r = 0; r < 7; r++)
            mask[r] = !qp.IsProofHeld(r);

        mask[(int)MacroAction.TradeMerchant] = true;

        int warships = bs.PlayerShips.Count(s => s.RoomTypes.Count(rt => rt == 8) >= 3);
        int rapid = qp.Base.Navigator.War.RapidGunShips();
        bool flagNotRapid = bs.PlayerShips.FirstOrDefault() is Ship fs0 && !(fs0.CannonId == 5 && fs0.RoomTypes.Count(rt => rt == 8) >= 3);
        mask[(int)MacroAction.UpgradeWarFleet] = bs.Gold >= 350000
            && (warships < 4 || rapid < 3 || flagNotRapid)
            && bs.ElapsedDays - _lastWarUpgradeDay >= 90;

        int foc = CurrentOrFocusRegion();
        mask[(int)MacroAction.FullInvestFocusRegion] = bs.Gold >= 150000 && RegionHasObtainableShare(foc);

        double power = qp.Base.Navigator.MyPower();
        mask[(int)MacroAction.AttackFocusForce] = power >= 2000 && RegionHasAliveRival(foc);

        int here = CurrentTownSafe();
        bool inIndianOcean = here >= 0 && here < Uw4Constants.TOWN_COUNT && TownQueries.RegionOf(bs.World, here) == 3;
        int s76 = qp.Base.Planner.Share(76);
        int s39 = qp.Base.Planner.Share(39);
        bool e45Done = qp.Radar.Live.Completed(44);
        bool e46Done = qp.Radar.Live.Completed(45);
        bool nagapurActionable = inIndianOcean && bs.ShipCount >= 4 && ForceAlive(14) && !IsAtWarWith(14) && !e46Done && _nagapurStepsTaken < 12
            && ((s76 < 100 && bs.Gold >= 140000 && qp.Base.Port.ObtainableSharePoints(76) > 0 && here != 76)
                || (s39 < 100 && bs.Gold >= 140000 && qp.Base.Port.ObtainableSharePoints(39) > 0 && here != 39)
                || (s76 >= 100 && s39 >= 100 && !e45Done && bs.Gold >= 210000)
                || (e45Done && !e46Done && bs.Gold >= 120000 && here != 42));
        bool sofalaNeed = !qp.Radar.Live.ItemHeld(166) && bs.Gold >= 20000 && here != 34
            && bs.ElapsedDays - _sofalaTriedDay >= 180
            && bs.ElapsedDays - _lastAccelDay >= 45
            && qp.Base.Planner.Days(here, 34) <= 20;
        // 納哥普爾合約四步驟連貫執行，上限 12 次防無限迴圈；完成 E46 後立刻停手！
        mask[(int)MacroAction.RegionAccelerator] = _hero == 5 && (nagapurActionable || sofalaNeed);

        // V4 新增 3 個中粒度主動操作動作遮罩
        mask[(int)MacroAction.FormProxyFleet] = qp.Base.Port.CanFormProxyFleetNow(here)
            && bs.ElapsedDays - _lastProxyFormDay >= 90;

        mask[(int)MacroAction.FastSailSprint] = bs.ShipCount >= 4
            && bs.ElapsedDays - _lastSailSprintDay >= 90
            && qp.Base.Port.CountMissingSails() >= 3
            && bs.Gold >= 60000;

        bool needCharlie = !PersonInPlayerForce(21) && here != 81
            && bs.ElapsedDays - _charlieTriedDay >= 150
            && (bs.World.Towns[81].TownFlags & 4) == 0 && qp.Base.Planner.Days(here, 81) <= 35;
        bool inMed = here >= 0 && here < Uw4Constants.TOWN_COUNT && TownQueries.RegionOf(bs.World, here) == 1;
        bool needSher = inMed && HasMikhail() && !PersonInPlayerForce(37) && here != 25
            && bs.ElapsedDays - _sherTriedDay >= 180
            && (bs.World.Towns[25].TownFlags & 4) == 0;
        mask[(int)MacroAction.RecruitKeyCompanion] = _hero == 5
            && bs.ElapsedDays - _lastRecruitDay >= 30
            && (needCharlie || needSher);

        return mask;
    }

    private MacroStepResult BuildResult(float reward)
    {
        BotSession bs = _bs!;
        QuestPlayer qp = _qp!;
        bool terminated = _done && (qp.EndingReached || qp.Base.StopReason.Contains("GameOver") || qp.Base.StopReason.Contains("標題"));
        bool truncated = _done && !terminated;
        return new MacroStepResult(
            Obs: ComputeObs(),
            Reward: reward,
            Terminated: terminated,
            Truncated: truncated,
            ActionMask: ComputeActionMask(),
            Days: bs.ElapsedDays,
            Steps: bs.Steps,
            Gold: bs.Gold,
            Certs: qp.HeldProofCount,
            EndingReached: qp.EndingReached,
            StopReason: qp.Base.StopReason,
            TownId: CurrentTownSafe(),
            FocusRegion: qp.CurrentFocusRegion);
    }

    private int CurrentTownSafe()
    {
        if (_bs == null) return 38;
        int d = _bs.CurrentTown;
        if (d != Uw4Constants.NO_TOWN && d < Uw4Constants.TOWN_COUNT) return d;
        return _currentTown >= 0 && _currentTown < Uw4Constants.TOWN_COUNT ? _currentTown : 38;
    }

    private int CurrentOrFocusRegion()
    {
        if (_qp != null && _qp.CurrentFocusRegion is >= 0 and < 7) return _qp.CurrentFocusRegion;
        int t = CurrentTownSafe();
        int r = _bs != null ? TownQueries.RegionOf(_bs.World, t) : 3;
        return r is >= 0 and < 7 ? r : 3;
    }

    private bool ForceAlive(int f) => _bs != null && f >= 0 && f < _bs.World.Forces.Length && _bs.World.Forces[f].CapitalTownId != Uw4Constants.NO_TOWN;

    private bool IsAtWarWith(int f)
    {
        if (_bs == null) return false;
        World w = _bs.World;
        int me = w.PlayerForceId;
        int lo = Math.Min(me, f), hi = Math.Max(me, f);
        return lo >= 0 && hi < w.Forces.Length && hi < w.Forces[lo].DiplomaticStates.Length && w.Forces[lo].DiplomaticStates[hi] == 2;
    }

    private bool RegionHasObtainableShare(int reg)
    {
        if (_bs == null || _qp == null) return false;
        World w = _bs.World;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
            if (TownQueries.IsActive(w, t) && TownQueries.RegionOf(w, t) == reg && _qp.Base.Port.ObtainableSharePoints(t) > 0)
                return true;
        return false;
    }

    private bool RegionHasAliveRival(int reg)
    {
        if (_bs == null) return false;
        World w = _bs.World;
        int me = w.PlayerForceId;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(w, t) || TownQueries.RegionOf(w, t) != reg) continue;
            foreach (TownForceShare fs in w.Towns[t].ForceShares)
                if (fs.ForceId != Uw4Constants.NO_FORCE && fs.ForceId != me && fs.SharePercent > 0 && ForceAlive(fs.ForceId))
                    return true;
        }
        return false;
    }

    private double EstimateRegionDistanceDays(int fromTown, int region)
    {
        if (_bs == null || _qp == null) return 60;
        World w = _bs.World;
        double best = 120;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(w, t) || TownQueries.RegionOf(w, t) != region) continue;
            double d = t == fromTown ? 0 : _qp.Base.Planner.Days(fromTown, t);
            if (d < best) best = d;
        }
        return best;
    }

    private int CountMustDone() => _qp == null ? 0 : _qp.Radar.Closure.Must.Count(seq => _qp.Radar.Live.Completed(seq));
}
