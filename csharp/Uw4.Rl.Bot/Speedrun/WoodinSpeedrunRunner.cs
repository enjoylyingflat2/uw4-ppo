using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Bot.Video;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

public sealed record SpeedrunConfig(
    int Hero = 5,
    int Seed = 1,
    string Gate = "1a",
    string OpeningMode = "B", // "B" = 特訂複製 2 艘 #25；"A" = 先改艙速出航對照
    bool StripArmorOnCopy = true, // true: 23d / 43.8k 乾淨樣板；false: 27d / 49.4k 保留裝甲尾砲
    bool FlipSquareSailsOnAuto = true,
    long DepartIndiaGold = 240000,
    long MaxIndiaDay = 175,
    bool FromTitle = false,
    string RecordVideoPath = "",
    long MaxDays = 600,
    int MaxSteps = 120000,
    double Minutes = 5.0,
    string ResumePath = "", // dev benchmark: continue from a UW4SR_DUMP_PHASES snapshot
    int UntilPhase = -1); // dev benchmark: stop once the run enters a phase above this one

public sealed record Gate1AResult(
    int Seed,
    string Gate,
    string OpeningMode,
    bool FromTitle,
    bool Gate1AOk,
    long Days,
    int Steps,
    long Ships5Day,
    long AutoSailDay,
    long E243Day,
    long Item184Day,
    long MalaccaDay,
    long Gold,
    int Ships,
    int CargoCap,
    bool EvanActive,
    int Docks,
    bool GameOver,
    bool ReturnedTitle,
    string Stop,
    string FailCode,
    double Sec,
    string VideoPath,
    long CharlieDay = -1,
    long Proof196Day = -1,
    long Saeki188Day = -1,
    long HangzhouMil7kDay = -1,
    int RapidGunShips = 0,
    long Proof197Day = -1,
    bool Gate1BOk = false,
    long India184Day = -1,
    long E224Day = -1,
    long Proof194Day = -1,
    long Sher37Day = -1,
    long Proof193Day = -1,
    bool Gate2Ok = false,
    long Proof192Day = -1,
    bool Gate3Ok = false,
    long Proof198Day = -1,
    long Proof195Day = -1,
    bool Ending = false,
    bool Gate4Ok = false,
    long[]? PhaseDays = null,
    NavalBattleStats? Naval = null,
    SortedDictionary<int, NavalBattleStats>? NavalByPhase = null);

/// <summary>
/// 伍丁專用單圈分段速通引擎（07 v2 實作，獨立於 QuestPlayer／PortManager.NewVisit）。
/// 支援 Gate 1A（P0：巴斯拉→麻六甲）與 Gate 1B（P1+P2：東南亞 #196＋東亞 #197＋杭州 7000 軍港連射砲戰艦），
/// 並原生支援 TrialDriver.StartAtTitle → VideoTape 錄影與等價重播驗證！
/// </summary>
public sealed partial class WoodinSpeedrunRunner : IYesNoPolicy
{
    private readonly BotSession.GameData _data;
    private readonly SpeedrunConfig _cfg;
    private readonly List<string> _log = new();

    private BotSession _bs = null!;
    private UiDriver _ui = null!;
    private SeaNavigator _nav = null!;
    private TradePlanner _planner = null!;
    private CombatIntent _combat = null!;
    private NavalBattleController _battle = null!;
    private NavalBattleTracker _battleStats = null!; // per process run: a resumed snapshot counts only its own segment
    private SpeedrunPortExecutor _port = null!;

    private int _nextOrderId = 1;
    private bool _openingDone;
    private bool _sailsFlipped;
    private bool _inTitle;
    private bool _wasAtSea;
    private bool _inBattle;

    /// <summary>Round 25: phases in SpeedrunFlags.KitePhases (default P6 Pasha hunt) fight with the P8-proven pure rapid-fire kite
    /// (orbit 74 keeps the whole line inside the #5 effective range 86; the old 84 orbit left trailing ships out of range,
    /// so v11b s11 needed 1,200 steps to take Pasha's flagship 80->50 and retreated, chasing him for 4,200 days).</summary>
    private void ApplyPhaseKite()
    {
        bool pure = _phase >= 8 || SpeedrunFlags.KitePhases.Contains(_phase);
        _battle.PureRapidKite = pure;
        _battle.KiteOrbitDist = pure ? 74 : 84;
        _battle.KiteThreatDist = pure ? 60 : 68;
        _battle.EarlyBattle = SpeedrunFlags.EarlyFix && !pure;
        _battle.StationFight = SpeedrunFlags.NavalFix && _phase == 2; // Saeki only: in P6/P7 it cost s11/s3 60-84 days
        _battle.KeepBoardingDistance = Norm4On && _combat.HuntFleet < 0
            && (_phase == 7 || _phase == 8 && !_saveDone && SpeedrunFlags.SaveGold > 0);
    }
    private bool _combatDeckApplied;
    private int _calicutRuinTries;
    private bool _e243PierVisited;

    // 里程碑紀錄
    private long _ships5Day = -1;
    private long _autoSailDay = -1;
    private long _e243Day = -1;
    private long _item167Day = -1;
    private long _item184Day = -1;
    private long _malaccaDay = -1;
    private long _charlieDay = -1;
    private long _proof196Day = -1;
    private long _saeki188Day = -1;
    private long _hzMil7kDay = -1;
    private long _proof197Day = -1;
    private long _e224Day = -1;
    private long _proof194Day = -1;
    private long _sher37Day = -1;
    private long _proof193Day = -1;
    private long _proof192Day = -1;
    private int _docks;

    // Gate 1B/2/3/4 海上探索、追艦與顯式攻港狀態
    private int _activeSearchItem = -1;
    private int _searchTries;
    private int _activeHuntFleet = -1;
    private int _huntStartEngaged;
    private int _activeSiegeTown = -1;
    private (int X, int Y)? _siegeSpot;
    private int _chaseFiredStep = -1000;
    private int _siegeFiredStep = -1000;
    private int _lastUnwantedSiegeTown = -1;
    private long _chaseStartDay = -1;
    private int _lastChaseUpdateStep = -1000;
    private int _phase; // 0=P0印度洋, 1=P1東南亞(#196), 2=P2東亞(#197)
    private int _maxPhase;
    private readonly long[] _phaseDays = { 0, -1, -1, -1, -1, -1, -1, -1, -1, -1 }; // first-entry day of each phase
    private bool _resumed; // first town step after --resume: phase update already ran before the dump

    // L2 單航段求生：上層分開保存原定目標與目前航段
    private int _goalTown = -1;
    private int _lastGoalTown = -1;
    private int _bounceCount;

    // VideoTape 錄影支援
    private TapeWriter? _tape;
    private int _tapeOps;

    public WoodinSpeedrunRunner(BotSession.GameData data, SpeedrunConfig cfg)
    {
        _data = data;
        _cfg = cfg;
    }

    public IReadOnlyList<string> Log => _log;

    private World W => _bs.World;
    private RuleBook R => _bs.Queries.For(W);

    public Gate1AResult Run()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        uint rngSeed = (uint)_cfg.Seed * 1000u + (uint)_cfg.Hero;
        bool recordVideo = !string.IsNullOrWhiteSpace(_cfg.RecordVideoPath);

        System.Text.Json.Nodes.JsonObject? snap = string.IsNullOrEmpty(_cfg.ResumePath) ? null : PhaseSnapshot.Read(_cfg.ResumePath);
        if (snap != null)
        {
            _bs = BotSession.Attach(PhaseSnapshot.StartSession(snap, _data), _data, "resume");
        }
        else if (_cfg.FromTitle || recordVideo)
        {
            GameSession s = HeadlessVideo.StartAtTitle(_data, rngSeed);
            _bs = BotSession.Attach(s, _data, $"speedrun_title_{_cfg.Hero}");
            _inTitle = true;
            if (recordVideo)
            {
                var head = new TapeHead
                {
                    Source = "headless（Uw4.Rl.Bot woodin-speedrun）",
                    Hero = _cfg.Hero,
                    Seed = rngSeed,
                    BotSeed = (uint)_cfg.Seed,
                    DataFingerprint = VideoTape.DataFingerprint(_data.Root, _cfg.Hero),
                    Commit = "gate1a",
                    StartRuleSig = VideoTape.RuleSig(s),
                    StartFlowSig = VideoTape.FlowSig(s),
                    Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };
                _tape = new TapeWriter(_cfg.RecordVideoPath, head);
                HookVideoTape(s);
            }
        }
        else
        {
            _bs = BotSession.StartHero(_data, _cfg.Hero, rngSeed);
            _bs.FastMode = true;
            _inTitle = false;
        }

        if (SpeedrunFlags.StartGold > 0 && snap == null) W.Forces[W.PlayerForceId].TreasuryGold = SpeedrunFlags.StartGold; // diagnostic only
        if (SpeedrunFlags.ResumeGold > 0 && snap != null) W.Forces[W.PlayerForceId].TreasuryGold = SpeedrunFlags.ResumeGold; // diagnostic only (segment benchmark)
        _ui = new UiDriver(_bs, _log);
        _nav = new SeaNavigator(_bs, _bs.Queries, _log);
        _planner = new TradePlanner(_bs, _nav, _cfg.Seed);
        // 顯式攻港開城後（或 P7+ 遇 NPC 攻港致任務港怒氣），允許靠港進王宮軍投解怒（嚴守亞丁#39/索哥德拉#76零軍投硬護欄！）
        _nav.AllowAngryDock = t => !SpeedrunGuards.IsMilitaryInvestForbidden(t)
            && t >= 0 && t < W.Towns.Length
            && ((W.Towns[t].FacilityBitmask & ((1u << 6) | (1u << 7))) != 0)
            && _bs.Gold >= 25000 && (_planner.Share(t) > 0 || (_phase >= 7 && t is 0 or 2 or 5 or 7)
                // P8: a port we sieged stays angry; with free share its palace still takes a contract (seed 28: Jamaica 33% free)
                || (_phase == 8 && AvailableShareRoom(t) > 0));
        _combat = new CombatIntent();
        _battle = new NavalBattleController(_bs, _nav, _log, _combat) { StalemateSteps = 1200 };
        _battleStats = new NavalBattleTracker(_bs);
        _battleStats.Attach(_bs.Session);
        _port = new SpeedrunPortExecutor(_bs, _ui, _planner, _nav, _log);
        if (snap != null)
        {
            PhaseSnapshot.Apply(snap, SnapshotObjects());
            _bs.ResyncEpoch();
            _resumed = true;
        }

        DateTime deadline = DateTime.UtcNow + TimeSpan.FromMinutes(_cfg.Minutes);
        string stop = "";
        string failCode = "";
        bool gameOver = false;
        bool returnedTitle = false;

        try
        {
            while (true)
            {
                if (_bs.ElapsedDays >= _cfg.MaxDays) { stop = $"達到 {_cfg.MaxDays} 天"; failCode = "MaxDays"; break; }
                if (_bs.Steps >= _cfg.MaxSteps) { stop = $"達到 {_cfg.MaxSteps} 步"; failCode = "MaxSteps"; break; }
                if (DateTime.UtcNow > deadline) { stop = "逾時"; failCode = "WallTimeout"; break; }

                UpdateMilestones();
                if (!_inTitle) RecordMilestones();
                if (_cfg.Gate == "1a" && _malaccaDay >= 0 && _e243Day >= 0 && (_item167Day >= 0 || _item184Day >= 0))
                {
                    stop = $"Gate 1A 達標（第 {_bs.ElapsedDays} 天抵麻六甲，E243=d{_e243Day}、#167=d{_item167Day}）";
                    break;
                }
                if (_cfg.Gate == "1b" && _proof196Day >= 0 && _proof197Day >= 0 && CountRapidGunShips() >= 3)
                {
                    stop = $"Gate 1B 達標（第 {_bs.ElapsedDays} 天完成 #196=d{_proof196Day}、#197=d{_proof197Day}、連射戰艦={CountRapidGunShips()}）";
                    break;
                }
                if (_cfg.Gate == "2" && _proof196Day >= 0 && _proof197Day >= 0 && _item184Day >= 0 && _e224Day >= 0
                    && _proof194Day >= 0 && _sher37Day >= 0 && _proof193Day >= 0)
                {
                    stop = $"Gate 2 達標（第 {_bs.ElapsedDays} 天完成 4證 #197=d{_proof197Day} #196=d{_proof196Day} #194=d{_proof194Day} #193=d{_proof193Day} + 印度#184=d{_item184Day} + 謝爾#37=d{_sher37Day}）";
                    break;
                }
                if (_cfg.Gate == "3" && _proof196Day >= 0 && _proof197Day >= 0 && _item184Day >= 0 && _e224Day >= 0
                    && _proof194Day >= 0 && _sher37Day >= 0 && _proof193Day >= 0 && _proof192Day >= 0 && CountRapidGunShips() >= 4)
                {
                    stop = $"Gate 3 達標（第 {_bs.ElapsedDays} 天完成 5證 #192=d{_proof192Day} + 連射戰艦={CountRapidGunShips()}/{_bs.ShipCount}）";
                    break;
                }

                if (_cfg.Gate == "4" && EndingReached())
                {
                    stop = $"Gate 4 done: official ending on day {_bs.ElapsedDays} (#198=d{_proof198Day} #195=d{_proof195Day})";
                    break;
                }
                if (_cfg.UntilPhase >= 0 && _maxPhase > _cfg.UntilPhase) // _maxPhase: raised at the first town of the phase (same point as the dump)
                {
                    stop = $"entered P{_maxPhase} on day {_bs.ElapsedDays} (--until-phase {_cfg.UntilPhase})";
                    break;
                }

                PendingInput p = _bs.Pending;
                if (p.Kind == PendingKind.GameOver) { gameOver = true; stop = $"GameOver（第 {_bs.ElapsedDays} 天）"; failCode = "GameOver"; break; }

                // 標題與開局流程
                if (_inTitle)
                {
                    if (p.Screen == ScreenId.TownSceneView && W.Fleets.Length > 0 && _bs.CurrentTown != Uw4Constants.NO_TOWN)
                    {
                        _inTitle = false;
                    }
                    else
                    {
                        StepTitleOrOpening(p);
                        continue;
                    }
                }
                else if (p.Screen == ScreenId.TitleView)
                {
                    returnedTitle = true;
                    stop = $"回到標題畫面（第 {_bs.ElapsedDays} 天）";
                    failCode = "ReturnedTitle";
                    break;
                }

                StepGameplay(p);
            }
        }
        finally
        {
            if (_tape != null)
            {
                _tape.End(new TapeEnd
                {
                    Stop = stop,
                    Ops = _tapeOps,
                    Days = _bs.ElapsedDays,
                    RuleSig = VideoTape.RuleSig(_bs.Session),
                    FlowSig = VideoTape.FlowSig(_bs.Session),
                });
                _tape.Dispose();
                _tape = null;
            }
        }

        EndBattle(); // a battle still open at the stop (GameOver, time limit) is counted too
        if (_dl != null) Console.WriteLine("DECISION_SUMMARY:" + _dl.Close());
        UpdateMilestones();
        bool evanActive = CheckEvanProxyActive();
        bool gate1aOk = _malaccaDay >= 0 && _e243Day >= 0 && (_item167Day >= 0 || _item184Day >= 0) && !gameOver && !returnedTitle;
        int rapidShips = CountRapidGunShips();
        bool gate1bOk = _proof196Day >= 0 && _proof197Day >= 0 && rapidShips >= 3 && !gameOver && !returnedTitle;
        bool gate2Ok = _proof196Day >= 0 && _proof197Day >= 0 && _item184Day >= 0 && _e224Day >= 0
            && _proof194Day >= 0 && _sher37Day >= 0 && _proof193Day >= 0 && !gameOver && !returnedTitle;
        bool gate3Ok = gate2Ok && _proof192Day >= 0 && rapidShips >= 4;
        bool ending = EndingReached();
        bool gate4Ok = ending && !gameOver && !returnedTitle;

        return new Gate1AResult(
            Seed: snap?["seed"]?.GetValue<int>() ?? _cfg.Seed,
            Gate: _cfg.Gate,
            OpeningMode: _cfg.OpeningMode,
            FromTitle: _cfg.FromTitle || recordVideo,
            Gate1AOk: gate1aOk,
            Days: _bs.ElapsedDays,
            Steps: _bs.Steps,
            Ships5Day: _ships5Day,
            AutoSailDay: _autoSailDay,
            E243Day: _e243Day,
            Item184Day: _item184Day >= 0 ? _item184Day : _item167Day,
            MalaccaDay: _malaccaDay,
            Gold: _bs.Gold,
            Ships: _bs.ShipCount,
            CargoCap: _planner.CargoCapacity(),
            EvanActive: evanActive,
            Docks: _docks,
            GameOver: gameOver,
            ReturnedTitle: returnedTitle,
            Stop: stop,
            FailCode: failCode,
            Sec: Math.Round(sw.Elapsed.TotalSeconds, 2),
            VideoPath: recordVideo ? _cfg.RecordVideoPath : "",
            CharlieDay: _charlieDay,
            Proof196Day: _proof196Day,
            Saeki188Day: _saeki188Day,
            HangzhouMil7kDay: _hzMil7kDay,
            RapidGunShips: rapidShips,
            Proof197Day: _proof197Day,
            Gate1BOk: gate1bOk,
            India184Day: _item184Day,
            E224Day: _e224Day,
            Proof194Day: _proof194Day,
            Sher37Day: _sher37Day,
            Proof193Day: _proof193Day,
            Gate2Ok: gate2Ok,
            Proof192Day: _proof192Day,
            Gate3Ok: gate3Ok,
            Proof198Day: _proof198Day,
            Proof195Day: _proof195Day,
            Ending: ending,
            Gate4Ok: gate4Ok,
            PhaseDays: (long[])_phaseDays.Clone(),
            Naval: _battleStats.Total,
            NavalByPhase: _battleStats.ByPhase);
    }

    private void EndBattle()
    {
        _inBattle = false;
        if (_battleStats.Finish(_phase) is string line && _log.Count < 20000) _log.Add(line);
        DlBattleEnd();
    }

    private Dictionary<string, object> SnapshotObjects() => new()
    {
        ["runner"] = this, ["bs"] = _bs, ["ui"] = _ui, ["nav"] = _nav, ["planner"] = _planner,
        ["combat"] = _combat, ["battle"] = _battle, ["port"] = _port,
    };

    /// <summary>Called right after UpdatePhase raised the phase: record the day and, with UW4SR_DUMP_PHASES, write s&lt;seed&gt;_p&lt;phase&gt;.json.</summary>
    private void OnPhaseRaised()
    {
        for (int k = _maxPhase + 1; k <= _phase && k < _phaseDays.Length; k++) _phaseDays[k] = _bs.ElapsedDays;
        int from = _maxPhase + 1;
        _maxPhase = _phase;
        if (SpeedrunFlags.DumpPhasesDir == "") return;
        for (int k = from; k <= _phase; k++)
            PhaseSnapshot.Write(System.IO.Path.Combine(SpeedrunFlags.DumpPhasesDir, $"s{_cfg.Seed}_p{k}.json"), _cfg.Seed, _phase, _bs.ElapsedDays, _bs.Session, SnapshotObjects());
    }

    private void HookVideoTape(GameSession s)
    {
        _bs.OnVideoAction = (act, ok, reason) =>
        {
            if (_tape == null) return;
            var r = new TapeRecord
            {
                N = ++_tapeOps,
                K = "a",
                Act = act.GetType().Name,
                Args = VideoTape.ArgsOf(act),
                Ok = ok,
                Reason = reason,
                Day = _bs.ElapsedDays,
                Tick = s.World.WorldTick,
                Gold = s.World.PlayerForceId < s.World.Forces.Length ? s.World.Forces[s.World.PlayerForceId].TreasuryGold : 0u,
                FlowSig = VideoTape.FlowSig(s),
                RuleSig = _tapeOps % 250 == 1 ? VideoTape.RuleSig(s) : null,
            };
            _tape.Write(r);
        };
        _bs.OnVideoYesNo = (yes, ok, reason) =>
        {
            if (_tape == null) return;
            var r = new TapeRecord
            {
                N = ++_tapeOps,
                K = "y",
                Yes = yes,
                Ok = ok,
                Reason = reason,
                Day = _bs.ElapsedDays,
                Tick = s.World.WorldTick,
                Gold = s.World.PlayerForceId < s.World.Forces.Length ? s.World.Forces[s.World.PlayerForceId].TreasuryGold : 0u,
                FlowSig = VideoTape.FlowSig(s),
                RuleSig = _tapeOps % 250 == 1 ? VideoTape.RuleSig(s) : null,
            };
            _tape.Write(r);
        };
        _bs.OnVideoDismiss = () =>
        {
            if (_tape == null) return;
            var r = new TapeRecord
            {
                N = ++_tapeOps,
                K = "d",
                Ok = true,
                Day = _bs.ElapsedDays,
                Tick = s.World.WorldTick,
                Gold = s.World.PlayerForceId < s.World.Forces.Length ? s.World.Forces[s.World.PlayerForceId].TreasuryGold : 0u,
                FlowSig = VideoTape.FlowSig(s),
            };
            _tape.Write(r);
        };
    }

    private void StepTitleOrOpening(PendingInput p)
    {
        if (p.Kind == PendingKind.EventDialog) { _ui.Do(new AdvanceDialog(), "標題對話"); return; }
        if (p.Kind == PendingKind.YesNo) { _bs.TryAnswer(true); return; }
        if (p.Kind == PendingKind.Menu)
        {
            switch (p.Screen)
            {
                case ScreenId.TitleView:
                    _ui.ChooseByText(p, "新遊戲", "開始");
                    return;
                case ScreenId.ScenarioSelectView:
                    _ui.Do(new ChooseMenuItem(_cfg.Hero), $"選主角 {_cfg.Hero}");
                    return;
                case ScreenId.PlayerStatusView:
                    _ui.Do(new ChooseMenuItem(0), "確認主角");
                    return;
                case ScreenId.SkillMenu:
                    var opts = p.MenuOptions ?? Array.Empty<MenuChoice>();
                    var picked = _bs.Session.Screen.Title?.PickedSkills ?? (IReadOnlyList<int>)Array.Empty<int>();
                    string[] prefer = { "會計", "交涉", "測量", "航海", "砲術" };
                    MenuChoice? c = prefer.Select(t => opts.FirstOrDefault(o => o.Enabled && !picked.Contains(o.Index) && o.Text.Contains(t)))
                        .FirstOrDefault(o => o != null)
                        ?? opts.FirstOrDefault(o => o.Enabled && !picked.Contains(o.Index));
                    if (c != null) _ui.Do(new ChooseMenuItem(c.Index), $"選技能 {c.Text.Trim()}");
                    else _ui.Escape();
                    return;
                default:
                    var first = p.MenuOptions?.FirstOrDefault(o => o.Enabled);
                    if (first != null) _ui.Do(UiDriver.MenuAction(p.Screen, first.Index), "開場選單");
                    else _ui.Escape();
                    return;
            }
        }
        _ui.HandleDefault(p);
    }

    private void StepGameplay(PendingInput p)
    {
        switch (p.Kind)
        {
            case PendingKind.EventDialog:
                _ui.Do(new AdvanceDialog(), "對話");
                return;
            case PendingKind.YesNo:
                _ui.AnswerYesNo(p, this);
                return;
            case PendingKind.Menu:
                if (p.Screen == ScreenId.EventChoiceMenu)
                {
                    // 實測 Core 驗證之所有劇情問答正解（先精確比對 E254 亞力山卓收謝爾與 E228 免費答題，避免全形數字子字串誤中！）：
                    // E183 [0] / E185 [2] / E187 [1]: scr E187 skips flag70 only for (0,2,1), so E187 gives #173 directly
                    if (SpeedrunFlags.KnifeSheath && TryChooseExactEventOption(p, "山上小屋的屋簷", "平穩和協調", "朋友")) return;
                    if (TryChooseExactEventOption(p, "三個全都明白了", "２", "８", "３４", "自己做", "２０", "２９", "５３", "８５", "９８")) return;
                    // E197 / E93 / E164 / E169 / E162 / E222 / E191(聖喬治面具滿分)：
                    if (_ui.ChooseByText(p, "水牛仰望著候鳥", "悔恨", "兩邊都不是", "青蛙", "戰", "人", "行", "靜", "周", "唐", "秦", "向右走")) return;
                    if (_ui.ChooseFirst(p)) return;
                }
                if (p.Screen == ScreenId.VillageMenu)
                {
                    _nav.OnVillageMenu();
                    if (_bs.PlayerFleet.Fatigue >= (SpeedrunFlags.SailFix ? 60 : 15) && _ui.ChooseByText(p, "住宿")) return;
                    if (_ui.ChooseByText(p, "補給")) return;
                    if (_nav.MinHullRatio() < 0.9 && _ui.ChooseByText(p, "修理船")) return;
                    if (_ui.ChooseByText(p, "出港")) return;
                }
                if (_port.HandleMenu(p)) return;
                _ui.HandleDefault(p);
                return;
            case PendingKind.Ship or PendingKind.Text or PendingKind.Amount or PendingKind.AutoSailTarget or PendingKind.Remodel or PendingKind.Item or PendingKind.Person:
                if (_port.HandleOther(p)) return;
                _ui.HandleDefault(p);
                return;
            case PendingKind.Action:
                if (p.Screen == ScreenId.TownSceneView)
                {
                    EndBattle();
                    if (_wasAtSea) { _wasAtSea = false; _port.OnDeparted(); _combat.Clear(); _activeSearchItem = -1; _searchTries = 0; _activeHuntFleet = -1; _activeSiegeTown = -1; _siegeSpot = null; }
                    if (_port.VisitSerial != _bs.ArrivalSerial || !_port.HasOrders)
                    {
                        if (_resumed) _resumed = false; // the dump was taken right here, after the phase update
                        else
                        {
                            if (_port.VisitSerial != _bs.ArrivalSerial) _docks++;
                            UpdatePhase();
                            if (_phase > _maxPhase) OnPhaseRaised();
                        }
                        _port.SkipTrade = Rich;
                        DlBeforePlan();
                        if (_phase == 0) PlanOrdersForCurrentPort();
                        else if (_phase <= 3) PlanOrdersForGate1B();
                        else if (_phase <= 6) PlanOrdersForGate2();
                        else if (_phase <= 7) PlanOrdersForGate3();
                        else PlanOrdersForGate4();
                        LoopGuardAfterPlan();
                        DlAfterPlan();
                    }
                    if (!_port.HandleTown(p)) _ui.HandleDefault(p);
                    return;
                }
                if (p.Screen == ScreenId.OceanSceneView)
                {
                    EndBattle();
                    if (!_wasAtSea) { _wasAtSea = true; _port.OnDeparted(); DlDeparted(); }
                    StepOceanGate1B();
                    DlAfterSeaStep();
                    return;
                }
                if (p.Screen == ScreenId.NavalBattleView)
                {
                    if (!_inBattle) { _inBattle = true; _battle.OnBattleStart(); ApplyPhaseKite(); DlBattleStart(); }
                    if (W.UnderFireTownId != Uw4Constants.NO_TOWN && W.UnderFireTownId != _combat.SiegeTown)
                        _lastUnwantedSiegeTown = W.UnderFireTownId;
                    int dlMark = _log.Count;
                    _ui.Do(_battle.NextAction(_bs.Session.Screen.NavalBattle), "海戰");
                    DlBattleStep(dlMark);
                    return;
                }
                if (p.Screen == ScreenId.TradingView) { _port.HandleTrade(p); return; }
                if (p.Screen is ScreenId.DeckPersonnelView or ScreenId.CabinRecommendView || p.Panel is DeckPanel or RecommendPanel or PersonSelectPanel)
                {
                    _port.HandleDeck(p);
                    return;
                }
                _ui.HandleDefault(p);
                return;
            default:
                _ui.HandleDefault(p);
                return;
        }
    }

    public bool? Decide(YesNoAsk ask)
    {
        if (_port.DecideYesNo(ask) is bool p) return p;
        if (LateTruceAnswer(ask) is bool lateTruce) return lateTruce;
        // 主動追擊目標艦隊（如佐伯艦隊 #4）時允許對該對象宣戰
        if (_combat.Active && _combat.AllowDeclareWar && (ask.MsgId is >= 1730 and <= 1744 || ask.Has("宣戰")))
        {
            _dl?.Exec(_phase, "WAR"); // declaring war on contact executes the hunt decision
            return true;
        }
        // 攻城戰嚴格限縮於顯式指定之 _combat.SiegeTown（Gate 1A/1B/2 永遠為 NO_TOWN 維持 100% 拒絕；Gate 3/4 顯式攻城才放行！）
        if (ask.BaseScreen == ScreenId.OceanSceneView && (ask.MsgId is >= 2028 and <= 2035 || ask.Has("攻打") || ask.Has("進攻") || ask.Has("砲擊城市")))
        {
            if (_combat.SiegeTown != Uw4Constants.NO_TOWN)
            {
                string sName = _bs.TownName(_combat.SiegeTown);
                if (string.IsNullOrEmpty(sName) || ask.Text.Contains(sName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
        // 靠港詢問：絕不靠敵對 100% 獨佔港（除非正準備顯式攻城），只靠目標港或求生港
        if (ask.BaseScreen == ScreenId.OceanSceneView && ask.Has("入港"))
        {
            for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < W.Towns.Length; t++)
            {
                if (!IsHostileExclusiveTown(t) || t == _combat.SiegeTown || t == _lateDockTown && _nav.Destination?.TownId == t) continue;
                string hName = _bs.TownName(t);
                if (!string.IsNullOrEmpty(hName) && ask.Text.Contains(hName, StringComparison.Ordinal))
                    return false;
            }
            if (_nav.Destination?.TownId is int dt && dt >= 0 && dt < W.TownStatics.Length)
            {
                string destName = _bs.TownName(dt);
                if (ask.Text.Contains(destName, StringComparison.Ordinal)) return true;
            }
            // 水糧不足或需要開沿岸跳板港時允許入港
            if (_nav.SailableDays() < 12 || _bs.PlayerFleet.Fatigue >= 40) return true;
            // 沿東進路線上的關鍵港（哥亞、卡利亥特、錫蘭、馬德拉斯、馬斯利巴丹、加爾各答、阿鎮、麻六甲）一律靠港開圖
            if (_phase == 0)
            {
                foreach (int keyTown in new[] { 43, 42, 44, 78, 79, 45, 80, 47 })
                    if (ask.Text.Contains(_bs.TownName(keyTown), StringComparison.Ordinal)) return true;
            }
            return false;
        }
        return null;
    }

    // ───────────────────────── P0（Gate 1A）顯式港內指令規劃 ─────────────────────────

    private void PlanOrdersForCurrentPort()
    {
        int town = _bs.CurrentTown;
        var orders = new List<PortOrder>();

        // EARLY_FIX: Basra's military investment first, so its pool converts on day 31 whatever the opening refits take
        bool basraFirst = SpeedrunFlags.EarlyFix && town == 38;
        if (basraFirst) RichBasraRapid(orders);

        // 1. 巴斯拉開局改造＋特訂複製 2 艘 #25（只做一次！）
        if (!_openingDone && town == 38)
        {
            _openingDone = true;
            EnqueueBasraOpening(orders);
        }

        // 1.5 Rich: rapid-fire warships from Basra, not Hangzhou (see RichBasraRapid)
        if (town == 38 && !basraFirst) RichBasraRapid(orders);

        // 2. 損壞修船（耐久 < 85%）
        if (_bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.85))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "修船"));

        // 3. 檢查水手與分配（確保每艘船達必要水手，開局特訂新船水手為 0！）
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)))
        {
            if (sailors < (int)(req * 1.05) + 2)
                orders.Add(NewOrder(town, OrderKind.RecruitSailors, "酒館募水手（請喝酒加速）", allowTreatAll: true));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, "分配水手"));
        }

        // 4. 甲板檢查：開局未配位、或哈希姆剛達測量 120 尚未進測量室 → 立刻配位！
        if (NeedsDeckUpdate())
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, "套用模板 A（含測量室晉升）", deckMode: DeckTemplate.SailTrade));

        // 5. 若剛解鎖自動航行、手握充裕資金且在造船廠港，視設定翻橫帆 [15,15,15]（5 艘 10d / 3 萬）
        if (_cfg.FlipSquareSailsOnAuto && !_sailsFlipped && HasSurveyor() && _bs.Gold >= 150000
            && (W.Towns[town].FacilityBitmask & (1u << 2)) != 0)
        {
            _sailsFlipped = true;
            foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
            {
                if (sid == Uw4Constants.NO_SHIP || sid >= W.Ships.Length) continue;
                Ship sh = W.Ships[sid];
                byte[] wantSail = (byte[])sh.SailConfig.Clone();
                for (int m = 0; m < 3 && m < wantSail.Length; m++)
                    if ((wantSail[m] & 1) != 0) wantSail[m] = (byte)(wantSail[m] | 2 | 4 | 8); // 橫帆＋全追加帆
                orders.Add(NewOrder(town, OrderKind.RemodelShip, $"翻橫帆 #{sid}", targetShipId: sid, desiredSails: wantSail));
            }
        }

        // 6. 印度洋東進主線鏈（實測 Core 事件圖）：
        //    哥亞(#43)碼頭 E243 → 卡利亥特(#42)入港 E100(需印度洋勢力≥1000) → 馬德拉斯(#78)入港 E101
        //    → 馬斯利巴丹(#79)入港 E102 → 加爾各答(#45)酒館(4) E197(選「悔恨」) → 馬德拉斯(#78)入港 E103 → 旅館(8) E198 取 #167！
        if (town == 43 && _e243Day < 0 && !_e243PierVisited)
        {
            _e243PierVisited = true;
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "哥亞碼頭觸發E243", facilityId: 3));
        }
        else if (town == 42)
        {
            if (_e243Day < 0 && !_e243PierVisited)
            {
                _e243PierVisited = true;
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "卡利亥特碼頭觸發E243", facilityId: 3));
            }
            if (_item184Day < 0 && (W.Items[167].Flags & 4) != 0 && _calicutRuinTries < 3)
            {
                _calicutRuinTries++;
                int fac = R.Ruins.IsDiscovered(42) && (W.Towns[42].FacilityBitmask & (1u << 9)) != 0 ? 9 : 11;
                orders.Add(NewOrder(town, OrderKind.EnterFacility, $"卡利亥特設施{fac}取#184", facilityId: fac));
            }
        }
        else if (town == 45 && !_bs.Session.PlayedEvents.Contains(197) && _bs.Session.PlayedEvents.Contains(102))
        {
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "加爾各答酒館觸發E197(選悔恨)", facilityId: 4));
        }
        else if (town == 78 && _item167Day < 0 && _bs.Session.PlayedEvents.Contains(103))
        {
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "馬德拉斯旅館觸發E198取#167地圖", facilityId: 8));
        }
        else if (town == 44 && _e243Day < 0 && !_e243PierVisited)
        {
            _e243PierVisited = true;
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "錫蘭碼頭觸發E243", facilityId: 3));
        }

        // 7. 決定下一站目的地（波斯灣短迴圈 vs 東進東南亞）
        int nextDest = ChooseNextDestination(town);
        _goalTown = nextDest;

        // 8. 過路港／波斯灣持股操作（嚴守亞丁 #39／索哥德拉 #76 零軍投硬規則！）
        if (town is 38 or 41 or 40 && _planner.FreeSharePoints(town) > 0 && _bs.Gold >= 85000 && !ReadyToLeaveGulf())
        {
            // 波斯灣三港只補溫和商投拉高特產配額，不抽乾買貨週轉金
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"波斯灣商投增配額({_bs.TownName(town)})", maxBags: 15, maxGold: 30000, reserveGold: 60000));
        }
        else if (town is 43 or 42 or 44 or 78 or 45 or 80 or 47 && _planner.Share(town) <= 0 && _bs.Gold >= 20000)
        {
            // 東進沿岸樞紐港只簽 1 袋開交易所與自動航行（每港 1 天、<3,000 金！）
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"1袋開通{_bs.TownName(town)}", maxBags: 1, maxGold: 8000, reserveGold: 15000));
        }

        // 9. 單趟交易籃投影賣買合一（+1 天完成賣＋買！）
        bool doTrade = (town is 38 or 41 or 40)
            || (_planner.Share(town) > 0 && (_planner.HeldCargo().Count > 0 || (nextDest >= 0 && _planner.Share(nextDest) > 0 && _bs.Gold < 280000)));
        if (doTrade && _planner.Share(town) > 0)
        {
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"賣買合一→{_bs.TownName(nextDest)}", destinationTownId: nextDest, reserveGold: 15000));
        }

        // 10. 出港（優先自動移動，否則手動導航）
        orders.Add(NewOrder(town, OrderKind.Depart, $"出港往{_bs.TownName(nextDest)}", destinationTownId: nextDest, allowAutoSail: true));

        if (_log.Count < 4000)
            _log.Add($"[速通港] d{_bs.ElapsedDays} {_bs.TownName(town)}({town}) gold={_bs.Gold:N0} ships={_bs.ShipCount} indInf={W.Forces[W.PlayerForceId].SeaAreaInfluence[3]} e243={_e243Day} e100={_bs.Session.PlayedEvents.Contains(100)} e102={_bs.Session.PlayedEvents.Contains(102)} #167={_item167Day} → {_bs.TownName(nextDest)}({nextDest}) | {string.Join("→", orders.Select(x => x.Kind))}");
        _port.BeginVisit(orders);
    }

    private void EnqueueBasraOpening(List<PortOrder> orders)
    {
        // 開局船隊：slot 0 = 旗艦 #26, slot 1 = 2 號船 #26, slot 2 = 3 號船 #25
        byte[] sids = _bs.PlayerFleet.ShipInstanceIds.Where(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length).ToArray();
        if (sids.Length < 3) return;
        int flagId = sids[0];
        int ship2Id = sids[1];
        int ship3Id = sids[2]; // #25 中型阿拉伯帆船
        // EARLY_FIX rich: no cargo holds, no merchant layout (no trading; the 5-cargo refits were all undone by the rapid-fire
        // refit at d43-d68). While Basra's military climbs to 7000 (pool converts on day 31), lay out the warships now: gun and
        // supply rooms and full sails on the three ships, then two special-order copies of the flagship (#26 巨型阿拉伯船:
        // hull 70, crew base 10, vs the #25's 50 and 5; the #25 copies left the Saeki fleet at 2,966 vs 3,499). After day 31
        // only the cannon changes (1 day a ship, EnqueueRapidFireUpgrade) instead of five 5-7 day refits.
        if (SpeedrunFlags.EarlyFix && Rich)
        {
            foreach (int sid in sids)
            {
                Ship sh = W.Ships[sid];
                byte[] sails = (byte[])sh.SailConfig.Clone();
                for (int m = 0; m < 3 && m < sails.Length; m++) if ((sails[m] & 1) != 0) sails[m] = (byte)(sails[m] | 2 | 4 | 8);
                orders.Add(NewOrder(38, OrderKind.RemodelShip, $"rich warship layout #{sid}(type={sh.ShipTypeId})", targetShipId: sid,
                    desiredCabins: FitGunSlots(sh, RichWarshipCabins(sh.RoomTypes)), desiredSails: sails, maxDays: 20));
            }
            orders.Add(NewOrder(38, OrderKind.BuyCustomShip, "rich copy flagship #4", targetShipId: flagId, reserveGold: 1_000_000));
            orders.Add(NewOrder(38, OrderKind.BuyCustomShip, "rich copy flagship #5", targetShipId: flagId, reserveGold: 1_000_000));
            orders.Add(NewOrder(38, OrderKind.RecruitSailors, "rich opening crew", allowTreatAll: true, crewFactor: 1.05));
            orders.Add(NewOrder(38, OrderKind.CrewAlloc, "rich opening crew alloc", crewFactor: 1.05));
            return;
        }

        // 步驟 1：先把 3 號船 #25 改造成標準 5 貨艙＋3 物資倉＋0 砲台樣板
        Ship s3 = W.Ships[ship3Id];
        byte[] s3Rooms = BuildMerchantCabins(s3.RoomTypes, targetCargo: 5);
        byte[] s3Sails = (byte[])s3.SailConfig.Clone();
        if (_cfg.OpeningMode == "B")
            for (int m = 0; m < 3 && m < s3Sails.Length; m++) if ((s3Sails[m] & 1) != 0) s3Sails[m] = (byte)(s3Sails[m] | 4 | 8);
        // 船體：拆原船首砲換首帆 (bit 0)，可選拆裝甲 (bit 2) 與尾砲 (bit 7) 省下 5,600 金／4 天（23d/43.8k vs 27d/49.4k）
        int s3Hull = s3.EquipmentFlags;
        s3Hull &= ~((1 << 6) | (1 << 8)); // 清船首砲/撞角
        if (_cfg.OpeningMode == "B") s3Hull |= 1; // 加船首帆
        if (_cfg.StripArmorOnCopy)
        {
            s3Hull &= ~(1 << 2); // 拆裝甲
            s3Hull &= ~(1 << 7); // 拆船尾砲
        }
        orders.Add(NewOrder(38, OrderKind.RemodelShip, "3號#25改5貨樣板", targetShipId: ship3Id,
            desiredCabins: s3Rooms, desiredSails: _cfg.OpeningMode == "B" ? s3Sails : null, desiredHullFlags: s3Hull));

        // 步驟 2：特別訂造複製 2 艘 #25 樣板（達 5 船 × 25 貨艙！）
        orders.Add(NewOrder(38, OrderKind.BuyCustomShip, "特訂複製第4艘#25", targetShipId: ship3Id, reserveGold: 40000));
        orders.Add(NewOrder(38, OrderKind.BuyCustomShip, "特訂複製第5艘#25", targetShipId: ship3Id, reserveGold: 30000));

        // 步驟 3：2 號船 #26 改 5 貨艙＋拆砲台（退款！）＋可選補追加帆
        Ship s2 = W.Ships[ship2Id];
        byte[] s2Rooms = BuildMerchantCabins(s2.RoomTypes, targetCargo: 5);
        byte[] s2Sails = (byte[])s2.SailConfig.Clone();
        for (int m = 0; m < 3 && m < s2Sails.Length; m++) if ((s2Sails[m] & 1) != 0) s2Sails[m] = (byte)(s2Sails[m] | 4 | 8);
        orders.Add(NewOrder(38, OrderKind.RemodelShip, "2號#26擴5貨拆砲", targetShipId: ship2Id,
            desiredCabins: s2Rooms, desiredSails: _cfg.OpeningMode == "B" ? s2Sails : null));

        // 步驟 4：方案 B 補齊旗艦追加帆（方案 A 略過以對照早 5～8 天出航效果）
        if (_cfg.OpeningMode == "B")
        {
            Ship s1 = W.Ships[flagId];
            byte[] s1Sails = (byte[])s1.SailConfig.Clone();
            for (int m = 0; m < 3 && m < s1Sails.Length; m++) if ((s1Sails[m] & 1) != 0) s1Sails[m] = (byte)(s1Sails[m] | 4 | 8);
            orders.Add(NewOrder(38, OrderKind.RemodelShip, "旗艦補追加帆", targetShipId: flagId, desiredSails: s1Sails));
        }

        // 步驟 5：重新分配水手（開局 457 名水手足以分給 5 艘船約 213 名必要水手，不需白花天數去酒館！）
        orders.Add(NewOrder(38, OrderKind.CrewAlloc, "開局5船分配水手"));
    }

    private static byte[] BuildMerchantCabins(byte[] cur, int targetCargo)
    {
        byte[] res = (byte[])cur.Clone();
        // 先將非必要砲台 (8) 與兵員室 (7) 清成貨艙 (10) 直到達 targetCargo，剩餘可改格全轉物資倉庫 (9) 衝續航！
        int cargo = res.Count(r => r == 10);
        for (int i = 0; i < res.Length; i++)
        {
            if (res[i] is 7 or 8 or 21 or 22)
            {
                if (cargo < targetCargo) { res[i] = 10; cargo++; }
                else res[i] = 9;
            }
        }
        // 若貨艙仍不足 targetCargo，把多餘物資倉轉貨艙
        for (int i = 0; i < res.Length && cargo < targetCargo; i++)
        {
            if (res[i] == 9) { res[i] = 10; cargo++; }
        }
        return res;
    }

    private bool ReadyToLeaveGulf()
    {
        if (_bs.ShipCount < 5) return false;
        if (RichWaitsBasraRapid) return false;
        if (_bs.ElapsedDays >= _cfg.MaxIndiaDay) return true;
        // 需先讓印度洋勢力 ≥ 1000（讓卡利亥特入港一次觸發 E100！）
        int indInf = W.Forces[W.PlayerForceId].SeaAreaInfluence[3];
        if (indInf < 1000 && _bs.ElapsedDays < _cfg.MaxIndiaDay - 15) return false;
        if (_bs.Gold >= _cfg.DepartIndiaGold) return true;
        if (HasSurveyor() && _bs.Gold >= 180000) return true;
        return false;
    }

    private int ChooseNextDestination(int town)
    {
        if (!ReadyToLeaveGulf())
        {
            // 固定高利近港短迴圈：巴斯拉 (38) → 荷姆玆 (41) → 馬斯喀特 (40) → 巴斯拉 (38)
            return town switch
            {
                // EARLY_FIX rich: stay at Basra (dock again) until the rapid-fire fleet is done. The port plan and its departure
                // are made on arrival; military reaches 7000 on day 31, inside the opening stay, and the planned Hormuz-Muscat
                // loop then delayed the 1-day cannon swaps by 14 days (s31: d45-d59).
                38 when SpeedrunFlags.EarlyFix && RichWaitsBasraRapid => 38,
                38 => 41,
                41 => 40,
                40 => 38,
                _ => 41,
            };
        }

        // 東進單掃鏈（零折返卡利亥特，一路順收 E243→E100→E101→E102→E197→E103→E198(#167)→麻六甲！）：
        // 注意：若本港剛剛排入了對應的 EnterFacility（E243 / E197 / E198），出港時該事件已於本港完成，
        // 故出港目的地直接指向下一站，絕不回頭指定 town 本身（省下 ~30 天空繞）！
        bool hasE243 = _e243Day >= 0 || town is 43 or 42 or 44;
        bool hasE100 = _bs.Session.PlayedEvents.Contains(100);
        bool hasE101 = _bs.Session.PlayedEvents.Contains(101) || (hasE100 && town == 78);
        bool hasE102 = _bs.Session.PlayedEvents.Contains(102) || (hasE101 && town == 79);
        bool hasE197 = _bs.Session.PlayedEvents.Contains(197) || (hasE102 && town == 45);
        bool has167 = _item167Day >= 0 || (town == 78 && _bs.Session.PlayedEvents.Contains(103));

        int target;
        if (!hasE243)
        {
            target = town switch { 38 or 41 => 40, 40 => 43, _ => 43 };
        }
        else if (!hasE100)
        {
            target = town == 42 ? 44 : 42; // 卡利亥特觸發 E100
        }
        else if (!has167)
        {
            if (!hasE101) target = town == 42 ? 44 : 78;       // 卡利亥特→錫蘭→馬德拉斯(E101)
            else if (!hasE102) target = 79;                    // 馬德拉斯→馬斯利巴丹(E102)
            else if (!hasE197) target = 45;                    // 馬斯利巴丹→加爾各答(酒館E197選悔恨)
            else target = town == 78 ? 80 : 78;                // 加爾各答→馬德拉斯(E103+旅館E198取#167)
        }
        else
        {
            // 已拿到 #167，直奔東南亞：阿鎮(80) → 麻六甲(47)
            target = town == 80 ? 47 : (town == 47 ? 47 : 80);
        }

        // 絕對不指定自己當目的地（除非已在終點麻六甲）
        if (target == town && town != 47) target = town == 80 ? 47 : 80;

        // L2 反彈防卡：同港對連續反彈，跳往下一沿岸港
        if (target == _lastGoalTown) _bounceCount++;
        else { _lastGoalTown = target; _bounceCount = 0; }
        if (_bounceCount >= 4 && target == 42) target = 44;
        if (_bounceCount >= 4 && target == 80) target = 47;
        return target;
    }

    private bool NeedsDeckUpdate()
    {
        int flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP || flagId >= W.Ships.Length) return false;
        byte[] rooms = W.Ships[flagId].RoomTypes;
        // 1. 若有合格測量員卻還沒坐進測量室 → 立刻進甲板晉升！
        int surveySlot = Array.IndexOf(rooms, (byte)3);
        if (surveySlot >= 0 && W.FlagshipCabinPersonIds[surveySlot] == Uw4Constants.NO_PERSON
            && R.Deck.RankCandidates(3).Count > 0)
            return true;
        // 2. 哈希姆升級切換：依海經／商經進度自動在舵輪 (4) ↔ 主計室 (20) 間切換
        int helmSlot = Array.IndexOf(rooms, (byte)4);
        int purserSlot = Array.IndexOf(rooms, (byte)20);
        if (surveySlot >= 0 && W.FlagshipCabinPersonIds[surveySlot] == Uw4Constants.NO_PERSON && !R.Deck.MeetsThreshold(35, 3))
        {
            Person h = W.GetPerson(35);
            int wantRoom = h.SeaExp < 3630 ? 4
                : h.TradeExp < 6750 ? 20
                : (30 * (AbilityRules.ExpLevel(h.SeaExp) + 1) * (AbilityRules.ExpLevel(h.SeaExp) + 1) - (int)h.SeaExp)
                  <= (30 * (AbilityRules.ExpLevel(h.TradeExp) + 1) * (AbilityRules.ExpLevel(h.TradeExp) + 1) - (int)h.TradeExp) ? 4 : 20;
            int wantSlot = wantRoom == 4 ? helmSlot : purserSlot;
            if (wantSlot >= 0 && W.FlagshipCabinPersonIds[wantSlot] != 35) return true;
        }
        // 3. 若主計室空著 → 立刻進甲板配置！
        if (purserSlot >= 0 && W.FlagshipCabinPersonIds[purserSlot] == Uw4Constants.NO_PERSON)
            return true;
        return false;
    }

    private bool HasSurveyor()
    {
        int flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP || flagId >= W.Ships.Length) return false;
        int surveySlot = Array.IndexOf(W.Ships[flagId].RoomTypes, (byte)3);
        return surveySlot >= 0 && W.FlagshipCabinPersonIds[surveySlot] != Uw4Constants.NO_PERSON;
    }

    private bool CheckEvanProxyActive()
    {
        // 伊文為人物 #66、開局地方艦隊槽 #68（GPT 審查更正！）
        if (68 < W.Fleets.Length && W.Fleets[68].ForceId == W.PlayerForceId && W.Fleets[68].CommanderPersonId == 66)
            return true;
        return W.Fleets.Any(f => f.ForceId == W.PlayerForceId && f.CommanderPersonId == 66);
    }

    private void UpdateMilestones()
    {
        if (W.Fleets.Length == 0 || W.PlayerFleetId >= W.Fleets.Length) return;
        if (_ships5Day < 0 && _bs.ShipCount >= 5) _ships5Day = _bs.ElapsedDays;
        if (_autoSailDay < 0 && HasSurveyor()) _autoSailDay = _bs.ElapsedDays;
        if (_e243Day < 0 && _bs.Session.PlayedEvents.Contains(243)) _e243Day = _bs.ElapsedDays;
        if (_item167Day < 0 && 167 < W.Items.Length && (W.Items[167].Flags & 4) != 0) _item167Day = _bs.ElapsedDays;
        if (_item184Day < 0 && 184 < W.Items.Length && (W.Items[184].Flags & 4) != 0) _item184Day = _bs.ElapsedDays;
        if (_malaccaDay < 0 && _bs.CurrentTown == 47) _malaccaDay = _bs.ElapsedDays;
        if (_charlieDay < 0 && HasCompanion(21)) _charlieDay = _bs.ElapsedDays;
        if (_proof196Day < 0 && OwnsItem(196)) _proof196Day = _bs.ElapsedDays;
        if (_saeki188Day < 0 && OwnsItem(188)) _saeki188Day = _bs.ElapsedDays;
        if (_hzMil7kDay < 0 && 54 < W.Towns.Length && W.Towns[54].MilitaryDev >= 7000) _hzMil7kDay = _bs.ElapsedDays;
        if (_proof197Day < 0 && OwnsItem(197)) _proof197Day = _bs.ElapsedDays;
        if (_e224Day < 0 && Played(224)) _e224Day = _bs.ElapsedDays;
        if (_proof194Day < 0 && OwnsItem(194)) _proof194Day = _bs.ElapsedDays;
        if (_sher37Day < 0 && HasCompanion(37)) _sher37Day = _bs.ElapsedDays;
        if (_proof193Day < 0 && OwnsItem(193)) _proof193Day = _bs.ElapsedDays;
        if (_proof192Day < 0 && OwnsItem(192)) _proof192Day = _bs.ElapsedDays;
    }

    private bool TryChooseExactEventOption(PendingInput p, params string[] exactTexts)
    {
        var opts = p.MenuOptions;
        if (opts == null || opts.Count == 0) return false;
        foreach (string target in exactTexts)
        {
            MenuChoice? hit = opts.FirstOrDefault(o => o.Enabled && string.Equals(o.Text.Trim(), target, StringComparison.Ordinal));
            if (hit != null)
            {
                _ui.Do(UiDriver.MenuAction(p.Screen, hit.Index), $"劇情正解 {hit.Text.Trim()}");
                return true;
            }
        }
        return false;
    }

    private PortOrder NewOrder(
        int townId, OrderKind kind, string why,
        int targetShipId = -1, byte[]? desiredCabins = null, byte[]? desiredSails = null,
        int? desiredHullFlags = null, int? desiredCannonId = null, int facilityId = -1, int targetItemId = -1,
        int maxBags = 20, long maxGold = 0, long reserveGold = 12000,
        bool allowTreatAll = true, int destinationTownId = -1,
        DeckTemplate deckMode = DeckTemplate.SailTrade, int maxDays = 15, bool allowAutoSail = true,
        int destX = -1, int destY = -1, double crewFactor = 1.08, bool sellOnly = false)
        => new(_nextOrderId++, townId, kind, why, targetShipId, desiredCabins, desiredSails,
            desiredHullFlags, desiredCannonId, facilityId, targetItemId, maxBags, maxGold, reserveGold,
            allowTreatAll, destinationTownId, deckMode, maxDays, allowAutoSail, destX, destY, crewFactor, sellOnly);
}
