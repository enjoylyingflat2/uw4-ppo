using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Core.Flow;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>一局的結果（報表用）。</summary>
public sealed record RunResult(int Hero, string StopReason, long Days, int Steps, double Seconds);

/// <summary>
/// 通用 UW4 基礎玩家：七位主角共用同一套引擎（不寫死任何主角的劇本），
/// 把 BotSession／UiDriver／SeaNavigator／PortManager／TradePlanner／NavalBattleController／InvariantOracle 串起來。
/// 每一步只看 Core 此刻的等待點分派給負責的元件；元件的動作被拒時由 UiDriver 走逃生路徑。
/// Phase 3 接入點：<see cref="Goals"/>（在最前面插 HTN 產生的目標即可覆蓋預設跑商）。
/// </summary>
public sealed class BasePlayer : IYesNoPolicy
{
    private readonly BotSession _bs;
    private readonly int _hero;
    private readonly UiDriver _ui;
    private readonly SeaNavigator _nav;
    private readonly TradePlanner _planner;
    private readonly PortManager _port;
    private readonly NavalBattleController _battle;

    private bool _inBattle;
    private BattleAudioPhase _lastBattlePhase;
    private int _lastArrivalChecked = -1;
    private long _lastInvariantDay;
    private uint _lastTickSeen;
    private int _stepsSinceTick;
    private bool _wasAtSea;
    private string _preBattleFleets = "";

    public BasePlayer(BotSession bs, int hero, int seed)
    {
        _bs = bs;
        _hero = hero;
        _ui = new UiDriver(bs, Log);
        _nav = new SeaNavigator(bs, bs.Queries, Log);
        _planner = new TradePlanner(bs, _nav, seed);
        _nav.OnDiversion = town =>
        {
            _planner.MarkFailed(town);
            Log.Add($"[規劃] {bs.TownName(town)} 這趟到不了（緊急改道），記一次失敗");
        };
        _port = new PortManager(bs, _ui, _planner, _nav, Log, Decide);
        _battle = new NavalBattleController(bs, _nav, Log, Combat);
        _port.Endangered = () => _battle.LastDangerDay >= 0 && bs.ElapsedDays - _battle.LastDangerDay <= 365;
        // 城市怒氣的港：Phase 3.9 起（Core ba6747a 修掉軟鎖）碼頭照常補給、出港，王宮軍事投資在 0%／他方 100% 獨佔下也能付費解怒；
        // 但造船廠、酒館、交易所…仍不開，所以平常不把它當目的港（AllowAngryDock 預設 null＝不靠，緊急時照靠）；
        // QuestPlayer 會在「主線要在該港做事、有王宮／總督府、付得起解怒費」時放行。
        Oracle = new InvariantOracle(bs, hero);
        Goals.Add(new RepairGoal());
        Goals.Add(new TradeAndGrowGoal());
        Goals.Add(new ExploreNearbyPortsGoal());
        Goals.Add(new ExpandShareGoal());
        Goals.Add(new UpgradeFleetGoal());
    }

    /// <summary>行動日誌（靠港、交易、出港、海戰、拒絕、卡點）。</summary>
    public List<string> Log { get; } = new();

    public InvariantOracle Oracle { get; }

    /// <summary>Phase 3.8：主動作戰意圖（攻港／獵艦；主線設定，海戰控制器與是否題共用）。</summary>
    public CombatIntent Combat { get; } = new();

    /// <summary>戰術目標（依序評估，取分數最高者）。Phase 3 在這裡插入 HTN 目標。</summary>
    public List<ITacticalGoal> Goals { get; } = new();

    public SeaNavigator Navigator => _nav;
    public PortManager Port => _port;
    public TradePlanner Planner => _planner;
    public NavalBattleController Battle => _battle;
    public UiDriver Ui => _ui;

    public string StopReason { get; private set; } = "";

    /// <summary>Phase 3：海上每一步先問主線（海上探索、改目的地）；回 null 交給導航。</summary>
    public Func<PlayerAction?>? OceanOverride { get; set; }

    /// <summary>Phase 3：劇情二選一（EventChoiceMenu）選哪一項；null＝用預設（第一項）。</summary>
    public Func<PendingInput, int?>? EventChoice { get; set; }

    /// <summary>Phase 3：每步開頭呼叫；回非 null 字串＝結束這局（原因）。</summary>
    public Func<string?>? StepHook { get; set; }

    /// <summary>給看門狗看的「現在在做什麼」。</summary>
    public volatile string Current = "";

    /// <summary>RL 宏動作環境用：初始化步進時鐘（與 Run 開頭等價）。</summary>
    internal void BeginMacroRun()
    {
        _lastTickSeen = _bs.World.WorldTick;
        if (!_bs.FastMode) Oracle.Check("開局");
    }

    /// <summary>RL 宏動作環境用：推進單一底層步；回傳 false 表示對局結束。</summary>
    internal bool StepOnce() => OneStep();

    /// <summary>RL 宏動作環境用：當 Decide(town) 被呼叫時觸發，讓外層 StepMacro 知道進入了新一次宏決策邊界。</summary>
    internal Action<int>? OnDecideBoundary { get; set; }

    /// <summary>挑目標：所有目標評估一輪取分數最高；都沒意見就閒逛。</summary>
    public GoalDecision Decide(int town)
    {
        OnDecideBoundary?.Invoke(town);
        var ctx = new PlayerContext(_bs, _nav, _planner, town);
        GoalDecision? best = null;
        foreach (ITacticalGoal g in Goals)
        {
            GoalDecision? d;
            try { d = g.Evaluate(ctx); }
            catch (Exception ex)
            {
                Oracle.Report(Severity.P1, "目標評估例外", $"{g.Name}: {ex.GetType().Name}: {ex.Message}");
                continue;
            }
            if (d == null || d.Done || d.Destination == null) continue;
            if (best == null || d.Score > best.Score) best = d;
        }
        return best ?? _planner.Wander(town);
    }

    public RunResult Run(long maxDays, int maxSteps, TimeSpan budget)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        DateTime end = DateTime.UtcNow + budget;
        _lastTickSeen = _bs.World.WorldTick;
        if (!_bs.FastMode) Oracle.Check("開局");
        while (true)
        {
            if (_bs.ElapsedDays >= maxDays) { StopReason = $"達到 {maxDays} 天"; break; }
            if (_bs.Steps >= maxSteps) { StopReason = $"達到 {maxSteps} 步"; break; }
            if (DateTime.UtcNow > end) { StopReason = "時間預算用完"; break; }
            if (!OneStep()) break;
        }
        if (!_bs.FastMode)
        {
            try { Oracle.Check("局末"); }
            catch (Exception ex) { Oracle.Report(Severity.P0, "局末檢查當掉", $"{ex.GetType().Name}: {ex.Message}"); }
        }
        return new RunResult(_hero, StopReason, _bs.ElapsedDays, _bs.Steps, sw.Elapsed.TotalSeconds);
    }

    private bool OneStep()
    {
        PendingInput p;
        try
        {
            p = _bs.Pending;
        }
        catch (Exception ex)
        {
            Oracle.Report(Severity.P0, "流程卡住", $"取等待點失敗：{ex.GetType().Name}: {ex.Message}");
            StopReason = "流程卡住（Core 沒有停在等待點）";
            return false;
        }
        if (!_bs.FastMode) Current = $"第 {_bs.Steps} 步 {p.Kind}/{p.Screen}";
        if (StepHook?.Invoke() is string stop)
        {
            StopReason = stop;
            return false;
        }
        if (_bs.Session.QuitRequested)
        {
            StopReason = "遊戲結束（玩家結束遊戲）";
            return false;
        }
        if (p.Kind == PendingKind.GameOver)
        {
            if (_inBattle) _bs.BattlesLost++;
            StopReason = $"GameOver（第 {_bs.ElapsedDays} 天，{(_inBattle ? "海戰戰敗" : "非海戰")}）";
            Oracle.Report(Severity.P1, "GameOver", $"{StopReason}；最近動作：{string.Join(" → ", _bs.RecentActions)}");
            return false;
        }

        if (p.Screen is ScreenId.TitleView or ScreenId.ScenarioSelectView)
        {
            // 局中回到標題（戰敗後回標題、勢力解散、結局、事件要求）：這一局就結束了，記下最近軌跡供查原因。
            StopReason = $"回到標題畫面（第 {_bs.ElapsedDays} 天{(_inBattle ? "，海戰中" : "")}）";
            Oracle.Report(Severity.P1, "回到標題", $"{StopReason}；最近動作：{string.Join(" → ", _bs.RecentActions)}");
            foreach (string t in _bs.Trace) Log.Add("[軌跡] " + t);
            // Phase 3.9：記下回標題前最後幾句台詞（查死因：斷糧、疲勞、事件…）與船況。
            try
            {
                foreach (var dl in _bs.Session.DialogLog.Skip(Math.Max(0, _bs.Session.DialogLog.Count - 8))) Log.Add("[最後台詞] " + dl.Text);
                Log.Add($"[回標題前] 可航行 {_nav.SailableDays()} 天、水手 {_bs.PlayerShips.Sum(s => (int)s.SailorCount)}、疲勞 {_bs.PlayerFleet.Fatigue}、船 {_bs.ShipCount}、金 {_bs.Gold}");
            }
            catch { }
            return false;
        }

        TrackBattle(p);
        TrackArrivalAndInvariants(p);

        try
        {
            Dispatch(p);
        }
        catch (Exception ex)
        {
            // 例外的最內層在 Bot 自己的程式碼 → 機器人的 bug（不算 Core 的）；否則是 Core 當掉（GameSession.Submit 原樣拋出規則的例外）。
            bool botBug = ex.TargetSite?.DeclaringType?.Assembly == typeof(BasePlayer).Assembly;
            string kind = botBug ? "Bot 例外" : "Core 當掉";
            Oracle.Report(botBug ? Severity.P1 : Severity.P0, kind, $"{p.Kind}/{p.Screen} → {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}\n最近動作：{string.Join(" → ", _bs.RecentActions)}");
            StopReason = $"{kind}（{ex.GetType().Name}）";
            return false;
        }
        _bs.FlushDialogs();

        if (_ui.ConsecutiveFailures > 60)
        {
            Oracle.Report(Severity.P0, "卡死", $"連續 {_ui.ConsecutiveFailures} 次動作與逃生都被拒，停在 {p.Kind}/{p.Screen}：{_bs.LastReject}；最近動作：{string.Join(" → ", _bs.RecentActions)}");
            StopReason = $"卡死（{p.Kind}/{p.Screen}）";
            return false;
        }
        uint tick = _bs.World.WorldTick;
        if (tick != _lastTickSeen)
        {
            _lastTickSeen = tick;
            _stepsSinceTick = 0;
        }
        else if (++_stepsSinceTick > 4000)
        {
            Oracle.Report(Severity.P0, "時間停止", $"連續 4000 步世界時間沒有前進，停在 {p.Kind}/{p.Screen}；最近動作：{string.Join(" → ", _bs.RecentActions)}");
            foreach (string t in _bs.Trace) Log.Add("[軌跡] " + t);
            StopReason = $"時間停止（{p.Kind}/{p.Screen}）";
            return false;
        }
        return true;
    }

    private void Dispatch(PendingInput p)
    {
        switch (p.Kind)
        {
            case PendingKind.EventDialog:
                _ui.Do(new AdvanceDialog());
                return;
            case PendingKind.YesNo:
                _ui.AnswerYesNo(p, this);
                return;
            case PendingKind.Menu:
                if (p.Screen == ScreenId.VillageMenu)
                {
                    VillageMenu(p);
                    return;
                }
                if (p.Screen == ScreenId.EventChoiceMenu && EventChoice?.Invoke(p) is int pick && p.MenuOptions?.Any(o => o.Index == pick && o.Enabled) == true)
                {
                    _ui.Do(new ChooseMenuItem(pick), "劇情選項");
                    return;
                }
                if (_port.HandleMenu(p)) return;
                _ui.HandleDefault(p);
                return;
            case PendingKind.Ship or PendingKind.Text or PendingKind.Amount or PendingKind.AutoSailTarget or PendingKind.Item or PendingKind.Remodel or PendingKind.Person
                or PendingKind.DockShipSwap or PendingKind.TargetPort:
                if (_port.HandleOther(p)) return;
                _ui.HandleDefault(p);
                return;
            case PendingKind.Action:
                ActionScreen(p);
                return;
            default:
                _ui.HandleDefault(p);
                return;
        }
    }

    private void ActionScreen(PendingInput p)
    {
        switch (p.Screen)
        {
            case ScreenId.TownSceneView:
                if (_wasAtSea)
                {
                    _wasAtSea = false;
                    _port.OnDeparted();
                }
                _port.TownStep(p);
                return;
            case ScreenId.OceanSceneView:
                if (!_wasAtSea)
                {
                    _wasAtSea = true;
                    _port.OnDeparted();
                }
                if (Environment.GetEnvironmentVariable("UW4BOT_DEBUG_THREAT") == "1") _preBattleFleets = _nav.DescribeNearbyFleets();
                // Phase 4.1：壞血病／鼠患／暴風雨／傳染病且手上有對應道具 → 資訊→持有寶物→使用（真實 UI）。
                if (_port.CureWanted())
                {
                    _port.BeginCure();
                    _ui.Do(new OpenInfo(), "海上用道具");
                    return;
                }
                _ui.Do(OceanOverride?.Invoke() ?? _nav.NextAction(), "航行");
                return;
            case ScreenId.NavalBattleView:
                _ui.Do(_battle.NextAction(_bs.Session.Screen.NavalBattle), "海戰");
                return;
            case ScreenId.TradingView:
                _port.TradeStep(p);
                return;
            case ScreenId.DeckPersonnelView or ScreenId.CabinRecommendView:
                _port.DeckStep(p);
                return;
        }
        if (p.Panel is DeckPanel or RecommendPanel or PersonSelectPanel || (_port.EquipBusy && p.Panel is PersonStatusPanel or EquipListPanel or ItemDetailPanel))
        {
            _port.DeckStep(p);
            return;
        }
        _ui.HandleDefault(p);
    }

    /// <summary>補給村選單：先補給，船傷了修船，然後出港。</summary>
    private void VillageMenu(PendingInput p)
    {
        _nav.OnVillageMenu();
        // Phase 4.0：偶數村有住宿（疲勞 0、壞血病／鼠患解除）——疲勞 ≥ 15 或中了壞血病／鼠患就先住。
        if (!Phase40Flags.NoVillage && (_bs.PlayerFleet.Fatigue >= 15 || _bs.World.PlayerFleetStatus is 0 or 1) && _ui.ChooseByText(p, "住宿")) return;
        if (_ui.ChooseByText(p, "補給")) return;
        if (_nav.MinHullRatio() < (Phase40Flags.NoVillage ? 0.8 : 0.95) && _ui.ChooseByText(p, "修理船")) return;
        if (_ui.ChooseByText(p, "出港")) return;
        _ui.HandleDefault(p);
    }

    /// <summary>海戰開始／結束偵測：從畫面的海戰旗標與音效階段歸類勝、撤退、不明。</summary>
    private void TrackBattle(PendingInput p)
    {
        bool inBattleScreen = p.Screen is ScreenId.NavalBattleView or ScreenId.BoardingView or ScreenId.DuelView or ScreenId.BootyCargoView;
        bool flag = inBattleScreen;
        if (!flag && (_inBattle || p.Kind is PendingKind.YesNo or PendingKind.BootyCargo or PendingKind.EventDialog))
        {
            try { flag = _bs.Session.Screen.InNavalBattle == true; } catch { flag = false; }
        }
        if (flag)
        {
            if (!_inBattle)
            {
                _inBattle = true;
                _lastBattlePhase = BattleAudioPhase.Combat;
                _battle.OnBattleStart();
                if (Log.Count < 20000) Log.Add($"[海戰] 開戰前附近艦隊：{_preBattleFleets}");
            }
            try
            {
                BattleAudioPhase ph = _bs.Session.Screen.BattleAudioPhase;
                if (ph != BattleAudioPhase.None && ph != BattleAudioPhase.Combat) _lastBattlePhase = ph;
            }
            catch { /* 畫面現算失敗不影響戰鬥 */ }
            return;
        }
        if (!_inBattle) return;
        _inBattle = false;
        bool won = _lastBattlePhase is BattleAudioPhase.VictoryFanfare or BattleAudioPhase.VictoryLoot or BattleAudioPhase.VictorySilent or BattleAudioPhase.AnnihilationCheer or BattleAudioPhase.FlagshipDamaged;
        Combat.OnBattleEnd(won, _lastBattlePhase.ToString());
        if (Log.Count < 20000) Log.Add($"[海戰結束] 第 {_bs.ElapsedDays} 天 phase {_lastBattlePhase} won {won}");
        switch (_lastBattlePhase)
        {
            case BattleAudioPhase.VictoryFanfare or BattleAudioPhase.VictoryLoot or BattleAudioPhase.VictorySilent or BattleAudioPhase.AnnihilationCheer or BattleAudioPhase.FlagshipDamaged:
                _bs.BattlesWon++;
                break;
            case BattleAudioPhase.RetreatSilent:
                _bs.BattlesRetreated++;
                break;
            default:
                _bs.BattlesUnknown++;
                break;
        }
        if (Log.Count < 20000) Log.Add($"[海戰] 結束（{_battle.Stance}）：{_lastBattlePhase}，旗艦耐久 {_nav.MinHullRatio():P0}");
        // V5.7d 外科手術修補：攻港戰撤退（RetreatSilent）後，若目的地仍是敵方 100% 獨佔港且非健康主力顯式攻城（或船傷／疲勞高／水糧低），
        // 立刻標記該港失敗並改道最近非敵獨佔已知友港，根治在摩加迪休／索哥德拉門口連撞 6 次活活餓死（零影響正常航線與正常開城！）。
        if (_lastBattlePhase == BattleAudioPhase.RetreatSilent
            && _nav.Destination?.TownId is int retTown && retTown < Uw4Constants.TOWN_COUNT
            && _nav.IsHostileMonopoly(retTown))
        {
            bool danger = _nav.MinHullRatio() < 0.7 || _nav.SailableDays() < 8 || _bs.PlayerFleet.Fatigue >= 65;
            bool notExplicitSiege = Combat.SiegeTown != retTown;
            if (notExplicitSiege || danger)
            {
                _planner.MarkFailed(retTown);
                _planner.MarkFailed(retTown); // 直接進 120 天避開清單，避免 3 天後再次重排撞港
                (int fx, int fy) = _nav.FleetPos();
                int alt = _nav.NearestKnownTown(fx, fy, exclude: retTown);
                if (alt >= 0)
                {
                    if (Log.Count < 20000) Log.Add($"[撤退避敵港] 第 {_bs.ElapsedDays} 天 從 {_bs.TownName(retTown)} 撤退後改道最近友港 {_bs.TownName(alt)}（耐久 {_nav.MinHullRatio():P0}、可航 {_nav.SailableDays()} 天、疲勞 {_bs.PlayerFleet.Fatigue}）");
                    _nav.SetDestination(SeaDestination.Town(_bs.World, alt, $"撤退避敵港（繞開 {_bs.TownName(retTown)}）"));
                }
            }
        }
    }

    private void TrackArrivalAndInvariants(PendingInput p)
    {
        if (_bs.FastMode) return;
        bool idleTown = p.Kind == PendingKind.Action && p.Screen == ScreenId.TownSceneView;
        if (idleTown && _bs.ArrivalSerial != _lastArrivalChecked)
        {
            _lastArrivalChecked = _bs.ArrivalSerial;
            Oracle.Check($"入港 {_bs.TownName(_bs.CurrentTown)}");
            _lastInvariantDay = _bs.ElapsedDays;
        }
        else if (_bs.ElapsedDays - _lastInvariantDay >= 30 && (idleTown || (p.Kind == PendingKind.Action && p.Screen == ScreenId.OceanSceneView)))
        {
            _lastInvariantDay = _bs.ElapsedDays;
            Oracle.Check($"第 {_bs.ElapsedDays} 天定期");
        }
    }

    // ───────────────────────── 是／否：海上靠港歸導航，其餘歸港內 ─────────────────────────

    public bool? Decide(YesNoAsk a)
    {
        // 海上靠港／補給村停靠詢問：訊息 70..76，依航海士個性有「在%s停靠嗎？」「停靠在%s嗎？」「停靠%s港嗎？」等句型。
        if (a.MsgId is >= 70 and <= 76 || a.Has("停靠"))
        {
            int? town = MatchTown(a.Text);
            return _nav.ShouldDock(town, isVillage: town == null);
        }
        // Phase 3.8 + V5.7c 精準攻港安全閥：
        // - 若主線已顯式指定攻港目標（Combat.SiegeTown != NO_TOWN），只對該港答是；
        // - 若未指定攻港目標（Combat.SiegeTown == NO_TOWN）：
        //   僅在「中繼／跑商／修船／緊急改道」或「船況／水糧危險／尚無連射砲主力戰艦」時才拒絕誤攻並改道最近友港，
        //   絕不誤殺成型主力艦隊（RapidGunShips >= 2 且健康）的順手開城！
        if (a.MsgId is >= 2028 and <= 2035)
        {
            int? st = MatchTown(a.Text);
            if (Combat.SiegeTown != Uw4Constants.NO_TOWN)
                return st is not int stId || stId == Combat.SiegeTown;
            string why = _nav.Destination?.Why ?? "";
            bool transitTask = why.Contains("中繼") || why.Contains("跑商") || why.Contains("緊急")
                || why.Contains("修船") || why.Contains("回據點") || why.Contains("避敵港");
            bool unsafeFleet = _nav.MinHullRatio() < 0.6 || _nav.SailableDays() < 6 || _nav.War.RapidGunShips() < 2;
            if (transitTask || unsafeFleet)
            {
                if (st is int denied && _nav.Destination?.TownId == denied)
                {
                    _planner.MarkFailed(denied);
                    (int fx, int fy) = _nav.FleetPos();
                    int alt = _nav.NearestKnownTown(fx, fy, exclude: denied);
                    if (alt >= 0)
                    {
                        if (Log.Count < 20000) Log.Add($"[避敵港] 第 {_bs.ElapsedDays} 天 拒絕誤攻 {_bs.TownName(denied)}（{why}），改道最近可停港 {_bs.TownName(alt)}");
                        _nav.SetDestination(SeaDestination.Town(_bs.World, alt, $"避敵港改道（繞開 {_bs.TownName(denied)}）"));
                    }
                }
                return false;
            }
        }
        if (a.MsgId is >= 1730 and <= 1744 && Combat.HuntFleet >= 0 && Combat.AllowDeclareWar)
        {
            Combat.SeaDeclarations++;
            return true;
        }
        return _port.Decide(a);
    }

    /// <summary>從問句裡找港名（取最長的吻合，避免短名誤中）。</summary>
    private int? MatchTown(string text)
    {
        World w = _bs.World;
        int? best = null;
        int bestLen = 0;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.TownStatics.Length; t++)
        {
            string name = w.TownStatics[t].Name;
            if (name.Length > bestLen && text.Contains(name, StringComparison.Ordinal))
            {
                best = t;
                bestLen = name.Length;
            }
        }
        return best;
    }
}
