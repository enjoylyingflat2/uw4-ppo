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

public sealed record HuameiConfig(
    uint Seed = 1,
    long MaxDays = 3650,
    int MaxSteps = 2_000_000,
    double Minutes = 30,
    string Stage = "econ",
    string? TapePath = null,
    string Commit = "");

public sealed record HuameiResult(uint Seed, long Days, int Steps, long Gold, int Ships, int Cargo, string Stop, double Sec,
    int Proofs, long[] ProofDays);

/// <summary>
/// Li Huamei (hero 3) route runner, rule A (docs/claude_line/AW): starts at the title's New Game, plays only normal player
/// actions through the same port executor, navigator and trade planner as the Woodin runner. Stage "econ" is the first
/// building block: the opening and a greedy East Asia trade loop, to measure how fast the 40,000 start grows.
/// </summary>
public sealed partial class HuameiRunner : IYesNoPolicy
{
    private readonly BotSession.GameData _data;
    private readonly HuameiConfig _cfg;
    private readonly List<string> _log = new();

    private BotSession _bs = null!;
    private UiDriver _ui = null!;
    private SeaNavigator _nav = null!;
    private TradePlanner _planner = null!;
    private CombatIntent _combat = null!;
    private NavalBattleController _battle = null!;
    private SpeedrunPortExecutor _port = null!;

    private int _nextOrderId = 1;
    private bool _inTitle;
    private bool _wasAtSea;
    private bool _departedNow;
    private bool _inBattle;
    private int _docks;
    private DuetRecorder? _rec;

    public HuameiRunner(BotSession.GameData data, HuameiConfig cfg)
    {
        _data = data;
        _cfg = cfg;
    }

    public IReadOnlyList<string> Log => _log;
    private World W => _bs.World;
    private RuleBook R => _bs.Queries.For(W);
    private int PF => W.PlayerForceId;
    private int Influence(int sea) => W.Forces[PF].SeaAreaInfluence[sea];

    public HuameiResult Run()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        uint rngSeed = (uint)_cfg.Seed;
        // HM_RESUME=<snapshot>: continue a route from a dumped fork point (dev tool: branch search on one segment)
        System.Text.Json.Nodes.JsonObject? snap = Environment.GetEnvironmentVariable("HM_RESUME") is { Length: > 0 } rp ? PhaseSnapshot.Read(rp) : null;
        GameSession s = snap != null ? PhaseSnapshot.StartSession(snap, _data) : HeadlessVideo.StartAtTitle(_data, rngSeed);
        _bs = BotSession.Attach(s, _data, snap != null ? "resume" : "huamei_title");
        if (_cfg.TapePath != null)
            _bs.Rec = _rec = new DuetRecorder(s, _data, _cfg.TapePath, rngSeed, _cfg.Commit, "duet/huamei-a route bot");
        _inTitle = true;

        _ui = new UiDriver(_bs, _log);
        _nav = new SeaNavigator(_bs, _bs.Queries, _log);
        _planner = new TradePlanner(_bs, _nav, (int)_cfg.Seed);
        _combat = new CombatIntent();
        _battle = new NavalBattleController(_bs, _nav, _log, _combat) { StalemateSteps = 1200, MonsterToEnd = true };
        _port = new SpeedrunPortExecutor(_bs, _ui, _planner, _nav, _log);
        if (snap != null)
        {
            _inTitle = false;
            _route = BuildRouteB();
            _nav.WantVillageDock = WantVillage;
            PhaseSnapshot.Apply(snap, SnapshotObjects());
            _bs.ResyncEpoch();
            _log.Add($"[RESUME] d{_bs.ElapsedDays} step {_stepIdx} {Cur?.Name} from {Environment.GetEnvironmentVariable("HM_RESUME")}");
        }

        _beatM = -1;
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromMinutes(_cfg.Minutes);
        string stop = "";
        while (true)
        {
            if (!_inTitle && _bs.ElapsedDays >= _cfg.MaxDays) { stop = $"max days {_cfg.MaxDays}"; break; }
            if (_bs.Steps >= _cfg.MaxSteps) { stop = $"max steps {_cfg.MaxSteps}"; break; }
            if (DateTime.UtcNow > deadline) { stop = "wall timeout"; break; }
            UpdateProofs();
            SqueezeMonthly();
            ReqWatch();
            FarmCountSale();
            if (EndingReached()) { stop = $"ending on day {_bs.ElapsedDays}"; break; }
            if (_stopAt != null) { stop = _stopAt; break; }

            PendingInput p = _bs.Pending;
            if (_bs.Steps / 1_000_000 != _beatM) { _beatM = _bs.Steps / 1_000_000; Note($"[BEAT] {_bs.Steps} d{_bs.ElapsedDays} screen {p.Screen} kind {p.Kind} step {(_route != null ? Cur?.Name : "")} town {_bs.CurrentTown} pos {W.Fleets[W.PlayerFleetId].PosX},{W.Fleets[W.PlayerFleetId].PosY} status {W.PlayerFleetStatus}"); }
            if (_route != null && W.Fleets.Length > 0)
            {
                string cg = string.Join(",", _bs.PlayerShips.SelectMany(x => x.CargoSlots).Where(c => c.CommodityId != 106).GroupBy(c => c.CommodityId).OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}"));
                if (cg != _cargoSeen) { Note($"[CARGO] d{_bs.ElapsedDays} {_cargoSeen} -> {cg} screen {p.Screen} town {_bs.CurrentTown} status {W.PlayerFleetStatus} ships {_bs.ShipCount}"); _cargoSeen = cg; }
            }
            if (p.Kind == PendingKind.GameOver) { stop = $"GameOver day {_bs.ElapsedDays}"; break; }
            if (_inTitle)
            {
                if (p.Screen == ScreenId.TownSceneView && W.Fleets.Length > 0 && _bs.CurrentTown != Uw4Constants.NO_TOWN)
                {
                    _inTitle = false;
                    if (Environment.GetEnvironmentVariable("HM_SCAN") is { Length: > 0 } scan) { ScanSpecialties(scan); stop = "scan"; break; }
                    if (_cfg.Stage == "quest") { stop = RunQuest(deadline); break; }
                    if (_cfg.Stage == "route")
                    {
                        _route = RouteB ? BuildRouteB() : BuildRoute();
                        _nav.WantVillageDock = WantVillage;
                        Note($"[ROUTE] start {_bs.TownName(_bs.CurrentTown)} gold {_bs.Gold:N0}; {_route.Count} steps");
                    }
                }
                else { StepTitleOrOpening(p); continue; }
            }
            else if (p.Screen == ScreenId.TitleView) { stop = $"returned to title day {_bs.ElapsedDays}"; break; }
            if (DayLog) DayAccount(p);
            StepGameplay(p);
        }
        if (_rec != null) { _rec.End(stop, _bs.ElapsedDays); _rec.Dispose(); }
        _log.Add($"[END] d{_bs.ElapsedDays} {stop} gold={_bs.Gold:N0} ships={_bs.ShipCount} cargo={_planner.CargoCapacity()}");
        return new HuameiResult(_cfg.Seed, _bs.ElapsedDays, _bs.Steps, _bs.Gold, _bs.ShipCount, _planner.CargoCapacity(), stop,
            Math.Round(sw.Elapsed.TotalSeconds, 1), _proofDays.Count(d => d >= 0), (long[])_proofDays.Clone());
    }

    private long _beatM;
    private Dictionary<string, object> SnapshotObjects() => new()
    {
        ["runner"] = this, ["bs"] = _bs, ["ui"] = _ui, ["nav"] = _nav, ["planner"] = _planner,
        ["combat"] = _combat, ["battle"] = _battle, ["port"] = _port,
    };
    private readonly HashSet<string> _dumped = new();
    /// <summary>HM_DUMP_AT=prefix1;prefix2 and HM_DUMP_DIR: write a fork point when a route step with that name prefix starts.</summary>
    // HM_DAYLOG=1: one [DAY] line per game day: where the day went (sea / port / battle / other), town, route step. Read-only.
    private static readonly bool DayLog = Environment.GetEnvironmentVariable("HM_DAYLOG") == "1";
    private long _dayAcc = -1;
    private int _dSea, _dPort, _dBattle, _dOther;
    private void DayAccount(PendingInput p)
    {
        long d = _bs.ElapsedDays;
        if (d != _dayAcc)
        {
            if (_dayAcc >= 0)
            {
                string mode = _dBattle > 0 ? "battle" : _dSea >= _dPort && _dSea >= _dOther ? "sea" : _dPort >= _dOther ? "port" : "other";
                (int fx, int fy) = _nav.FleetPos();
                Note($"[DAY] d{_dayAcc} {mode} town {_bs.CurrentTown} pos {fx},{fy} fat {_bs.PlayerFleet.Fatigue} flag {(_bs.PlayerFleet.ShipInstanceIds[0] is byte fl0 && fl0 != Uw4Constants.NO_SHIP ? $"{fl0}/t{W.Ships[fl0].ShipTypeId}/s{SailSum(fl0)}" : "-")} ships {_bs.ShipCount} step {(Cur as RouteStep)?.Name}");
            }
            _dayAcc = d; _dSea = _dPort = _dBattle = _dOther = 0;
        }
        if (p.Screen == ScreenId.NavalBattleView) _dBattle++;
        else if (p.Screen == ScreenId.OceanSceneView) _dSea++;
        else if (p.Screen == ScreenId.TownSceneView || _bs.CurrentTown != Uw4Constants.NO_TOWN) _dPort++;
        else _dOther++;
    }

    private void MaybeDump(string stepName)
    {
        string? at = Environment.GetEnvironmentVariable("HM_DUMP_AT"), dir = Environment.GetEnvironmentVariable("HM_DUMP_DIR");
        if (string.IsNullOrEmpty(at) || string.IsNullOrEmpty(dir)) return;
        foreach (string pre in at.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!stepName.StartsWith(pre) || !_dumped.Add(pre)) continue;
            string path = System.IO.Path.Combine(dir, $"s{_cfg.Seed}_{_dumped.Count}_d{_bs.ElapsedDays}.json");
            PhaseSnapshot.Write(path, (int)_cfg.Seed, _stepIdx, _bs.ElapsedDays, _bs.Session, SnapshotObjects());
            _log.Add($"[DUMP] d{_bs.ElapsedDays} {stepName} -> {path}");
            if (Environment.GetEnvironmentVariable("HM_STOP_AFTER_DUMP") == "1") _stopAt = $"dumped {stepName} day {_bs.ElapsedDays}";
        }
    }
    private string _cargoSeen = "";

    // ───────────────────────── proofs and ending ─────────────────────────

    /// <summary>Huamei's seven proofs #148..#154 (North Sea .. New World, sea area order).</summary>
    private readonly long[] _proofDays = Enumerable.Repeat(-1L, 7).ToArray();

    private bool OwnsItem(int id) => id >= 0 && id < W.Items.Length && (W.Items[id].Flags & 4) != 0;
    private bool Played(int ev) => _bs.Session.PlayedEvents.Contains(ev);

    private void UpdateProofs()
    {
        if (_inTitle) return;
        for (int k = 0; k < 7; k++)
            if (_proofDays[k] < 0 && OwnsItem(148 + k))
            {
                _proofDays[k] = _bs.ElapsedDays;
                _log.Add($"[PROOF] d{_bs.ElapsedDays} #{148 + k} ({_proofDays.Count(d => d >= 0)}/7)");
            }
    }

    private bool EndingReached() => !_inTitle && Played(56);

    // ───────────────────────── title and opening ─────────────────────────

    private void StepTitleOrOpening(PendingInput p)
    {
        if (p.Kind == PendingKind.EventDialog) { _ui.Do(new AdvanceDialog(), "title dialog"); return; }
        if (p.Kind == PendingKind.YesNo) { _bs.TryAnswer(true); return; }
        if (p.Kind == PendingKind.Menu)
        {
            switch (p.Screen)
            {
                case ScreenId.TitleView:
                    _ui.ChooseByText(p, "新遊戲", "開始");
                    return;
                case ScreenId.ScenarioSelectView:
                    _ui.Do(new ChooseMenuItem(3), "hero 3");
                    return;
                case ScreenId.PlayerStatusView:
                    _ui.Do(new ChooseMenuItem(0), "confirm hero");
                    return;
                case ScreenId.SkillMenu:
                    var opts = p.MenuOptions ?? Array.Empty<MenuChoice>();
                    var picked = _bs.Session.Screen.Title?.PickedSkills ?? (IReadOnlyList<int>)Array.Empty<int>();
                    string[] prefer = { "會計", "交涉", "測量", "航海", "砲術" };
                    MenuChoice? c = prefer.Select(t => opts.FirstOrDefault(o => o.Enabled && !picked.Contains(o.Index) && o.Text.Contains(t)))
                        .FirstOrDefault(o => o != null)
                        ?? opts.FirstOrDefault(o => o.Enabled && !picked.Contains(o.Index));
                    if (c != null) _ui.Do(new ChooseMenuItem(c.Index), $"skill {c.Text.Trim()}");
                    else _ui.Escape();
                    return;
                default:
                    var first = p.MenuOptions?.FirstOrDefault(o => o.Enabled);
                    if (first != null) _ui.Do(UiDriver.MenuAction(p.Screen, first.Index), "opening menu");
                    else _ui.Escape();
                    return;
            }
        }
        _ui.HandleDefault(p);
    }

    // ───────────────────────── gameplay dispatch ─────────────────────────

    private void StepGameplay(PendingInput p)
    {
        switch (p.Kind)
        {
            case PendingKind.EventDialog:
                _ui.Do(new AdvanceDialog(), "dialog");
                return;
            case PendingKind.YesNo:
                _ui.AnswerYesNo(p, this);
                return;
            case PendingKind.Menu:
                if (p.Screen is ScreenId.EventChoiceMenu or ScreenId.SeaChoiceMenu && ChooseEventOption(p)) return; // SeaChoiceMenu: the shark "飼養／殺"
                if (p.Screen == ScreenId.VillageMenu)
                {
                    _nav.OnVillageMenu();
                    if (_cfg.Stage == "route" && RouteVillageMenu(p)) return;
                    if (_bs.PlayerFleet.Fatigue >= 60 && _ui.ChooseByText(p, "住宿")) return;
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
                    _inBattle = false;
                    if (_wasAtSea) { _wasAtSea = false; _port.OnDeparted(); _combat.Clear(); OnArrived(); }
                    if (_port.VisitSerial != _bs.ArrivalSerial || !_port.HasOrders)
                    {
                        if (_port.VisitSerial != _bs.ArrivalSerial) _docks++;
                        var orders = new List<PortOrder>();
                        PlanPort(_bs.CurrentTown, orders);
                        if (Environment.GetEnvironmentVariable("HM_ORDER_LOG") == "1") Note($"[ORDERS] d{_bs.ElapsedDays} {_bs.TownName(_bs.CurrentTown)} " + string.Join(" | ", orders.Select(x => $"{x.Kind}:{x.Why}")));
                        _port.BeginVisit(orders);
                    }
                    if (!_port.HandleTown(p)) _ui.HandleDefault(p);
                    return;
                }
                if (p.Screen == ScreenId.OceanSceneView)
                {
                    if (_inBattle && _cfg.Stage == "hunt") OnHuntBattleEnd();
                    _inBattle = false;
                    if (!_wasAtSea) { _wasAtSea = true; _departedNow = true; _port.OnDeparted(); }
                    StepOcean();
                    return;
                }
                if (p.Screen == ScreenId.NavalBattleView)
                {
                    if (!_inBattle) { _inBattle = true; _battle.OnBattleStart(); }
                    _ui.Do(_battle.NextAction(_bs.Session.Screen.NavalBattle), "battle");
                    return;
                }
                if (p.Screen == ScreenId.TradingView) { _port.HandleTrade(p); return; }
                if (p.Screen is ScreenId.DeckPersonnelView or ScreenId.CabinRecommendView || p.Panel is DeckPanel or RecommendPanel or PersonSelectPanel or PersonStatusPanel or EquipListPanel or ItemDetailPanel)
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

    /// <summary>Story questions: first option unless a route stage says otherwise (kept small on purpose).</summary>
    private bool ChooseEventOption(PendingInput p) => _cfg.Stage == "route" ? ChooseRouteOption(p) : _ui.ChooseFirst(p);

    public bool? Decide(YesNoAsk ask)
    {
        // never start a siege (checked first: a stale port order must not answer the navigator's "attack the port?")
        if (_cfg.Stage != "hunt" && ask.BaseScreen == ScreenId.OceanSceneView && (ask.MsgId is >= 2028 and <= 2035 || ask.Has("攻打") || ask.Has("砲擊城市")))
            return false;
        if (_port.DecideYesNo(ask) is bool p) return p;
        // never start a siege or declare war unless a stage asks for it
        if (_cfg.Stage == "hunt" && _combat.HuntFleet >= 0 && ask.BaseScreen == ScreenId.OceanSceneView && (ask.Has("攻打") || ask.Has("進攻") || ask.Has("開戰") || ask.Has("宣戰")))
            return true;
        if (ask.BaseScreen == ScreenId.OceanSceneView && (ask.MsgId is >= 2028 and <= 2035 || ask.Has("攻打") || ask.Has("進攻") || ask.Has("砲擊城市")))
            return false;
        if (ask.BaseScreen == ScreenId.OceanSceneView && (ask.MsgId is >= 70 and <= 76 || ask.Has("停靠")) && MatchTown(ask.Text) == null)
            return _nav.ShouldDock(null, true);
        if (ask.BaseScreen == ScreenId.OceanSceneView && ask.Has("入港"))
        {
            if (_nav.Destination?.TownId is int dt && dt >= 0 && dt < W.TownStatics.Length && ask.Text.Contains(_bs.TownName(dt), StringComparison.Ordinal))
                return true;
            return _nav.SailableDays() < 8 || _bs.PlayerFleet.Fatigue >= 50;
        }
        return null;
    }

    private void OnArrived() { }

    // ── claude line: branch noise for snapshot-free beam search (TAS delay trick) ──
    // HM_BRANCH="d0:s0;d1:s1;..."  from day d_i on, departures idle k = rng_i.Next(0, HM_IDLE_MAX+1) ticks at anchor.
    // Unset = Duet behaviour unchanged. Only normal player actions (anchor, wait); never touches dice or memory.
    private List<(long Day, Random Rng)>? _branches;
    private int _pendingIdle;
    private int IdleFor(long day)
    {
        if (_branches == null)
        {
            _branches = new();
            foreach (var part in (Environment.GetEnvironmentVariable("HM_BRANCH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split(':');
                _branches.Add((long.Parse(kv[0]), new Random(int.Parse(kv[1]))));
            }
        }
        int max = int.TryParse(Environment.GetEnvironmentVariable("HM_IDLE_MAX"), out int m) ? m : 6;
        Random? r = null;
        foreach (var b in _branches) if (day >= b.Day) r = b.Rng;
        return r == null ? 0 : r.Next(0, max + 1);
    }

    private void StepOcean()
    {
        if (_departedNow)
        {
            _departedNow = false;
            int k = IdleFor(_bs.ElapsedDays);
            if (k > 0 && !_nav.IsAutoSailingNow) { _pendingIdle = k; _ui.Do(new ToggleAnchor(true), $"branch idle {k}"); return; }
        }
        if (ExploreTest > 0 && _exploreDone < ExploreTest && !_nav.IsAutoSailingNow) { ExploreTestStep(); return; }
        if (_cfg.Stage == "hunt" && StepHuntOcean()) return;
        if (_pendingIdle > 0) { int k = _pendingIdle; _pendingIdle = 0; _ui.Do(new SailStep(k), "branch idle"); return; }
        if (_cfg.Stage == "route") { StepRouteOcean(); return; }
        _ui.Do(_nav.NextAction(), "sail");
    }

    // HM_EXPLORE_TEST=N (experiment B): explore N times in a row at sea, log time, fatigue, exp, scheming and crew every 100, then stop.
    private static readonly int ExploreTest = EnvInt("HM_EXPLORE_TEST", 0);
    private int _exploreDone;
    private void ExploreTestStep()
    {
        int hero = (int)W.ProtagonistId;
        if (_exploreDone % 100 == 0 || _exploreDone == ExploreTest - 1)
        {
            var h = W.GetPerson(hero);
            Note($"[EXPLORE] n {_exploreDone} d{_bs.ElapsedDays} tick {W.WorldTick} fat {_bs.PlayerFleet.Fatigue} seaExp {h.SeaExp} tradeExp {h.TradeExp} lv {Uw4.Core.Rules.AbilityRules.CompositeLevel(h)} scheme {R.Ability.GetPersonStat(hero, 8, 19, 0)} eloq {R.Ability.GetPersonStat(hero, 7, 6, 0)} stats [{string.Join(",", h.Stats.ToArray())}] all10 [{string.Join(",", Enumerable.Range(0, 10).Select(k => R.Ability.BasePersonStat(hero, k)))}] crew {_bs.PlayerShips.Sum(x => (int)x.SailorCount)} seaCrew [{string.Join(",", _bs.PlayerFleet.MobileShipIds.Where(m => m < W.MobileShips.Length && W.MobileShips[m].ShipSlot != 208).Select(m => (int)W.MobileShips[m].SailorCount))}] w {_bs.PlayerShips.Sum(x => (int)x.Water)}");
        }
        _exploreDone++;
        if (_exploreDone >= ExploreTest && Environment.GetEnvironmentVariable("HM_EXPLORE_CONTINUE") != "1") _stopAt = $"explore test {_exploreDone} day {_bs.ElapsedDays}";
        _ui.Do(new OpenExplore(), "explore test");
    }

    // ───────────────────────── helpers ─────────────────────────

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

    private void Note(string s) { if (_log.Count < 20000) _log.Add(s); }
}
