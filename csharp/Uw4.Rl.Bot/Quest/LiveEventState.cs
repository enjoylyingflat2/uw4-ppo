using System.Collections;
using System.Reflection;
using Uw4.Bot.Graph;
using Uw4.Core.Events;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Quest;

/// <summary>一筆觸發記錄此刻在 Core 裡的狀態。</summary>
public readonly record struct LiveRecord(bool Locked, bool Completed, bool EdgeMark, int CurrentEventNumber);

/// <summary>
/// 即時事件狀態：直接讀「這一局 GameSession 裡那一個 EventEngine」的記錄狀態、觸發檢查與條件求值。
/// 為什麼用反射：Core 的 EventEngine 是 internal、InternalsVisibleTo 只開給測試，而本任務不得改 Core；
/// 僅把已移除條件池的靜態記錄交給 Core 地點／前置檢查；條件池另用不擲骰的觀測計算。
/// 策略層不讀、複製、還原或推演主局亂數。隨機條件只提供名義機率。
/// </summary>
public sealed class LiveEventState
{
    private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly GameSession _session;
    private readonly RuleContext _ruleContext;
    private readonly object _engine;
    private readonly FieldInfo _states;
    private readonly FieldInfo _baseWords;
    private readonly IList _records;
    private readonly MethodInfo _check;
    private readonly object _cond;
    private readonly MethodInfo _evaluate;
    private readonly PropertyInfo _ending;
    private readonly PropertyInfo _stopped;
    private readonly FieldInfo _curEvent;
    private readonly FieldInfo _curIndex;
    private readonly HeroEventData? _hero;
    private readonly IReadOnlyList<RawTrigger> _triggers;
    private readonly Dictionary<int, object> _dryRecords = new();
    private readonly Dictionary<int, bool> _supported = new();
    private static readonly MethodInfo ShallowClone = typeof(object).GetMethod("MemberwiseClone", Inst)!;
    private static readonly MethodInfo ScriptSupport = typeof(EventLibrary).Assembly
        .GetType("Uw4.Core.Events.EventSupport", true)!
        .GetMethod("WhyUnsupported", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            null, new[] { typeof(EventScript) }, null)!;

    public LiveEventState(GameSession session)
    {
        _session = session;
        object flow = typeof(GameSession).GetField("_flowContext", Inst)?.GetValue(session) ?? throw new MissingFieldException("GameSession._flowContext");
        _engine = flow.GetType().GetProperty("Events", Inst)?.GetValue(flow) ?? throw new MissingMemberException("FlowContext.Events");
        Type t = _engine.GetType();
        _ruleContext = (RuleContext)t.GetField("_ctx", Inst)!.GetValue(_engine)!;
        _states = t.GetField("_states", Inst) ?? throw new MissingFieldException("EventEngine._states");
        _baseWords = t.GetField("_baseWords", Inst) ?? throw new MissingFieldException("EventEngine._baseWords");
        _check = t.GetMethod("Check", Inst) ?? throw new MissingMethodException("EventEngine.Check");
        _cond = t.GetField("_cond", Inst)?.GetValue(_engine) ?? throw new MissingFieldException("EventEngine._cond");
        _evaluate = _cond.GetType().GetMethod("Evaluate", Inst, new[] { typeof(uint) }) ?? throw new MissingMethodException("EventConditions.Evaluate");
        _ending = t.GetProperty("EndingRequested", Inst) ?? throw new MissingMemberException("EventEngine.EndingRequested");
        _stopped = t.GetProperty("Stopped", Inst) ?? throw new MissingMemberException("EventEngine.Stopped");
        _curEvent = t.GetField("_curEvent", Inst) ?? throw new MissingFieldException("EventEngine._curEvent");
        _curIndex = t.GetField("_curIndex", Inst) ?? throw new MissingFieldException("EventEngine._curIndex");
        _hero = (HeroEventData?)t.GetField("_hero", Inst)!.GetValue(_engine);
        _triggers = _hero == null ? Array.Empty<RawTrigger>() : CoreBridge.Records(_hero);
        _records = (IList)(t.GetProperty("Records", Inst)?.GetValue(_engine) ?? throw new MissingMemberException("EventEngine.Records"));
    }

    private World W => _session.World;

    /// <summary>Core 已要求正式結局（EventEngine.EndingRequested）。</summary>
    public bool EndingRequested => (bool)_ending.GetValue(_engine)!;

    /// <summary>事件系統被 6.5 停掉（之後不再掃描）。</summary>
    public bool Stopped => (bool)_stopped.GetValue(_engine)!;

    /// <summary>記錄筆數（＝劇本觸發記錄數；沒啟用事件時 0）。</summary>
    public int RecordCount => ((Array)_states.GetValue(_engine)!).Length;

    /// <summary>記錄全域序號 seq（＝圖的 EventNode.Seq）此刻的狀態；序號超出回 null。</summary>
    public LiveRecord? Record(int seq)
    {
        var states = (EventRecordState[])_states.GetValue(_engine)!;
        var words = (uint[])_baseWords.GetValue(_engine)!;
        if (seq < 0 || seq >= states.Length) return null;
        EventRecordState s = states[seq];
        return new LiveRecord(s.Locked, s.Completed, s.EdgeMark, (int)((words[seq] >> 16) & 0x3FFF));
    }

    public bool Completed(int seq) => Record(seq)?.Completed == true;

    // Only static decoded rule data is cloned. Never clone a World or engine.
    private object DryRecord(int seq)
    {
        if (_dryRecords.TryGetValue(seq, out object? cached)) return cached;
        object original = _records[seq]!;
        object record = ShallowClone.Invoke(original, null)!;
        var specProp = original.GetType().GetProperty("Spec", Inst)!;
        object spec = ShallowClone.Invoke(specProp.GetValue(original), null)!;
        var pool = spec.GetType().GetProperty("PoolTerms", Inst)!;
        var or = spec.GetType().GetProperty("OrClauses", Inst)!;
        pool.SetValue(spec, Array.Empty<(int, int)>());
        or.SetValue(spec, Array.CreateInstance(or.PropertyType.GetGenericArguments()[0], 0));
        specProp.SetValue(record, spec);
        // Fail closed if the runtime cannot substitute the two empty lists.
        if (((IEnumerable)pool.GetValue(spec)!).GetEnumerator().MoveNext()
            || ((IEnumerable)or.GetValue(spec)!).GetEnumerator().MoveNext()
            || !ReferenceEquals(specProp.GetValue(record), spec))
            throw new InvalidOperationException("Non-random trigger preflight could not remove condition pool.");
        return _dryRecords[seq] = record;
    }

    /// <summary>Pass (certain), Possible (nominal, not an observed roll), Fail or Blocked.</summary>
    public string Check(int seq, ScanKey key)
    {
        if (_hero == null || seq < 0 || seq >= _triggers.Count || seq >= _records.Count) return "Fail";
        object?[] args = { DryRecord(seq), key, null, true };
        string verdict = _check.Invoke(_engine, args)!.ToString()!;
        if (verdict != "Pass") return verdict;

        RawTrigger rule = _triggers[seq];
        int port = !Uw4.Bot.Player.Phase41Flags.NoRadarFix && key.Kind is 4 or 5 or 6 or 7
            && key.W1 is >= 0 and < Uw4Constants.TOWN_COUNT && W.PlayerFleetId < W.Fleets.Length ? (int)key.W1 : -1;
        bool uncertain = false, blocked = false;
        foreach (var term in rule.PoolTerms)
        {
            int? pass = Term(term, port);
            if (pass == 0) return "Fail";
            if (pass == null) blocked = true;
            else if (pass != 1000) uncertain = true;
        }
        foreach (var clause in rule.OrClauses)
        {
            bool certain = false, possible = false, unknown = false;
            foreach (var term in clause)
            {
                int? pass = Term(term, port);
                if (pass == 1000) { certain = true; break; }
                if (pass == null) unknown = true;
                else if (pass > 0) possible = true;
            }
            if (certain) continue;
            if (!possible && !unknown) return "Fail";
            if (unknown) blocked = true;
            else uncertain = true;
        }
        return blocked ? "Blocked" : uncertain ? "Possible" : "Pass";
    }

    public static bool CouldPass(string verdict) => verdict is "Pass" or "Possible";

    // We expose counts of nominal outcomes, not samples or independence assumptions.
    public static int NominalHits(uint word, int mask)
    {
        if ((word >> 28) != 0) throw new ArgumentException("Not a random condition.", nameof(word));
        int p = (int)(word & 0x3ff);
        int below = Math.Min(1000, p), equal = p < 1000 ? 1 : 0;
        return ((mask & 1) != 0 ? below : 0) + ((mask & 2) != 0 ? equal : 0)
            + ((mask & 4) != 0 ? 1000 - below - equal : 0);
    }

    private int? Term((int Group, int PoolIndex) term, int port)
    {
        uint word = _hero!.Pool[term.PoolIndex];
        int mask = term.Group switch { 0 => 1, 1 => 2, 2 => 4, 3 => 3, 4 => 5, 5 => 6, _ => 0 };
        if ((word >> 28) == 0) return NominalHits(word, mask);
        int? value = port >= 0 && (word >> 28) == 9 ? ProjectFleet(word, port) : Evaluate(word);
        return value == null ? null : (mask & (1 << value.Value)) != 0 ? 1000 : 0;
    }

    // Project only the deterministic dock fields used by fleet predicates, without modifying even a shadow World.
    private int? ProjectFleet(uint word, int port)
    {
        int kind = (int)((word >> 25) & 7), b = (int)((word >> 8) & 255), v = (int)(word & 255);
        if (kind != 1 && (kind != 4 || (v & 7) != 3)) return Evaluate(word);
        bool byForce = ((word >> 24) & 1) != 0;
        int id = (int)((word >> 16) & 255), person = id;
        if (byForce)
        {
            if (id < W.Forces.Length && W.Forces[id].LeaderPersonId != 236) person = W.Forces[id].LeaderPersonId;
            else if (!_ruleContext.Texts.ForceLeaderPersonIds.TryGetValue(id, out person)) return 0;
        }
        int max = Math.Min(69, W.Fleets.Length), index = -1;
        if (person >= 235) return 0;
        for (int i = 0; i < max; ++i)
            if (W.Fleets[i].CommanderPersonId == person) { index = i; break; }
        if (index < 0) return 0;
        if (kind == 4) return index == W.PlayerFleetId ? 0 : Evaluate(word);

        bool InPort(int i)
        {
            Fleet fleet = W.Fleets[i];
            if (i != W.PlayerFleetId && (fleet.NavigationFlags & 8) != 0) return false;
            int town = i == W.PlayerFleetId ? port : fleet.CurrentTownId;
            return (b & 3) switch
            {
                0 => town == v,
                1 => town < W.TownStatics.Length && W.TownStatics[town].SeaAreaId == v,
                2 => town < W.TownStatics.Length && W.SeaAreaPrices[W.TownStatics[town].SeaAreaId].RegionIndex == v,
                _ => true,
            };
        }
        if (!byForce) return InPort(index) ? 1 : 0;
        for (int i = 0; i < max; ++i)
        {
            Fleet fleet = W.Fleets[i];
            int commander = fleet.CommanderPersonId;
            if (commander < 235 && (fleet.NavigationFlags & 1) == 0 && W.GetPerson(commander).ForceId == id && InPort(i))
                return 1;
        }
        return 0;
    }

    public int? Evaluate(uint word)
        => (word >> 28) == 0 ? null : (int?)_evaluate.Invoke(_cond, new object[] { word });

    /// <summary>Facilities known to pass without any unresolved random condition.</summary>
    public IReadOnlyList<int> EventsAtFacility(int town, int facility)
    {
        var result = new List<int>();
        if (_hero == null || Stopped || EndingRequested) return result;
        ScanKey key = ScanKey.Facility(town, facility);
        foreach (RawTrigger trigger in _triggers)
        {
            if (trigger.Group != key.Kind || trigger.FacilityCode != facility ||
                Record(trigger.Seq) is not { Locked: false, EdgeMark: false, CurrentEventNumber: > 0 } state) continue;
            int id = state.CurrentEventNumber;
            if (!_supported.TryGetValue(id, out bool supported))
                _supported[id] = supported = _hero.Script(id) is { } script && ScriptSupport.Invoke(null, new object[] { script }) == null;
            if (supported && Check(trigger.Seq, key) == "Pass") result.Add(id);
        }
        return result;
    }

    /// <summary>正在播放的事件編號與指令序號（沒在播時事件編號是上一個事件的）。</summary>
    public (int Event, int Pc) Playing => ((int)_curEvent.GetValue(_engine)!, (int)_curIndex.GetValue(_engine)!);

    /// <summary>寶物已取得（條件類別 4，交給 Core 的 ItemWhere）。</summary>
    public bool ItemHeld(int id) => Evaluate((4u << 28) | ((uint)(id & 0xFF) << 16)) == 1;

    /// <summary>全域事件旗標 f 已設。</summary>
    public bool Flag(int f) => f is >= 0 and < 256 && ((W.EventFlags[f / 32] >> (f % 32)) & 1) != 0;

    /// <summary>
    /// 一個布林事實此刻的值（0／1；不知道回 null）。有條件字的需求一律交給 Core 的 Evaluate；
    /// 沒有條件字的（前置表、旗標集合、設施位元）照 Core 的同一套欄位直接讀。
    /// </summary>
    public int? FactValue(FactNeed need)
    {
        if (need.Condition is ConditionInfo c)
        {
            int? v = Evaluate(c.Word);
            if (v == null) return null;
            // 條件字回的是「結果碼」：布林事實 1＝成立；比大小的回 0/1/2，交給呼叫端用 Allowed 判斷。
            return v;
        }
        FactKey f = need.Fact;
        switch (f.Kind)
        {
            case FactKind.RecordDone: return Completed(f.A) ? 1 : 0;
            case FactKind.Flag: return Flag(f.A) ? 1 : 0;
            case FactKind.FacilityOpen: return f.A < W.Towns.Length && (W.Towns[f.A].FacilityBitmask & (1u << f.B)) != 0 ? 1 : 0;
            case FactKind.ItemInfo: return f.A < W.Items.Length ? W.Items[f.A].Flags & 1 : 1;
            case FactKind.Ruin: return f.A < W.RuinStates.Length ? W.RuinStates[f.A] & 1 : 1;
            case FactKind.ForceAlive: return f.A >= 25 ? 1 : f.A < W.Forces.Length && W.Forces[f.A].CapitalTownId != 98 ? 1 : 0;
            case FactKind.PersonInForce: return f.A < 235 && W.GetPerson(f.A).ForceId == W.PlayerForceId ? 1 : 0;
            case FactKind.ItemHeld: return ItemHeld(f.A) ? 1 : 0;
            default: return null;
        }
    }

    /// <summary>需求此刻成立嗎（null＝無從判斷，當作成立，不擋路）。</summary>
    public bool? Satisfied(FactNeed need)
    {
        if (need.Condition is ConditionInfo random && (random.Word >> 28) == 0)
        {
            int mask = need.Allowed.Aggregate(0, (m, v) => m | (1 << v));
            return NominalHits(random.Word, mask) switch { 0 => false, 1000 => true, _ => null };
        }
        int? v = FactValue(need);
        if (v == null) return null;
        if (need.Condition != null) return need.Allowed.Contains(v.Value);
        // 沒有條件字：Allowed 就是事實必須的值集合
        return need.Allowed.Contains(v.Value);
    }
}
