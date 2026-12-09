using Uw4.Core.Events;

namespace Uw4.Bot.Graph;

/// <summary>6.1 小遊戲的回傳值模型。</summary>
public enum MiniGameModel
{
    /// <summary>Core 現況：EventEngine.Play 的 case "6.1" 一律 SkipValue = 1。</summary>
    CoreAlwaysOne,

    /// <summary>原版：玩家贏回 1、輸回 0（event_engine.md 11.3）。</summary>
    Original,
}

/// <summary>腳本裡的一個分支決定：在指令 Pc（4.0／4.1／1.1／1.2／6.1）得到值 Value。</summary>
public readonly record struct Decision(int Pc, int Value)
{
    public override string ToString() => $"#{Pc}={Value}";
}

/// <summary>
/// 一個事件腳本的控制流靜態分析。狀態＝（指令序號, 最近一次條件值 SkipValue）；轉移規則逐條照 Core 的 EventEngine.Play：
/// 開頭 SkipValue＝0；0.0／6.5 結束；0.1 必跳；0.2／0.3／0.4 在 SkipValue＝0／1／2 時跳；4.0 取條件字可能值；4.1 取 0／1；
/// 1.1／1.2 取 0..選項數−1；6.1 依 <see cref="MiniGameModel"/>；其他指令順序往下；序號 ≥ 段長＝離開。
/// 另算「必經決定」：走到某條指令的每一條路都一定經過的（決定指令, 值）——用交集資料流（類似支配者）。
/// </summary>
public sealed class ScriptFlow
{
    private readonly IReadOnlyList<EventInstruction> _code;
    private readonly Func<uint, IReadOnlyList<int>> _conditionValues;
    private readonly MiniGameModel _model;
    private readonly Dictionary<(int Pc, int V), HashSet<Decision>?> _must = new();
    private readonly HashSet<int> _reachable = new();

    public ScriptFlow(EventScript script, Func<uint, IReadOnlyList<int>> conditionValues, MiniGameModel model)
    {
        _code = script.Instructions;
        _conditionValues = conditionValues;
        _model = model;
        Analyze();
    }

    /// <summary>指令數。</summary>
    public int Count => _code.Count;

    /// <summary>這條指令有沒有可能被執行到。</summary>
    public bool Reachable(int pc) => _reachable.Contains(pc);

    /// <summary>走到 pc 時一定已經做過的決定（pc 不可達時回空集合）。</summary>
    public IReadOnlyCollection<Decision> NecessaryDecisions(int pc)
    {
        HashSet<Decision>? acc = null;
        foreach (var kv in _must)
        {
            if (kv.Key.Pc != pc || kv.Value == null) continue;
            if (acc == null) acc = new HashSet<Decision>(kv.Value);
            else acc.IntersectWith(kv.Value);
        }
        return (IReadOnlyCollection<Decision>?)acc ?? Array.Empty<Decision>();
    }

    private readonly Dictionary<int, IReadOnlyList<(int Pc, int[] Values)>> _valueSets = new();

    /// <summary>
    /// Phase 3.6：走到 pc 必經的「值集合」決定——每一條路都一定經過決定指令 d（d 支配 pc），而且只有 d 取某些值時才走得到 pc。
    /// <see cref="NecessaryDecisions"/> 只收「單一值」的決定（交集），像 E321 的 #11「阿爾在不在隊上」取 1 或 2 都通往給寶物的分支、
    /// 取 0 才走失敗分支——兩個值的交集是空的，於是這條必經條件被漏掉，雷達以為 E321 就緒、進城門 7,622 次只播失敗分支。
    /// 回傳 (決定指令, 允許值)；允許值等於全部可能值的不列。
    /// </summary>
    public IReadOnlyList<(int Pc, int[] Values)> NecessaryValueSets(int pc)
    {
        if (_valueSets.TryGetValue(pc, out var cached)) return cached;
        var list = new List<(int, int[])>();
        if (_reachable.Contains(pc))
        {
            // 先一次反向走出「走得到 pc 的狀態」集合，只對「有值走不到 pc」的決定再做支配檢查（避免每條決定都全圖搜尋）。
            HashSet<(int, int)> toTarget = StatesReaching(pc);
            for (int d = 0; d < _code.Count; d++)
            {
                if (d == pc || !_reachable.Contains(d)) continue;
                IReadOnlyList<int> values = DecisionValues(d);
                if (values.Count < 2) continue;
                int[] ok = values.Where(v => toTarget.Contains((d + 1, v))).ToArray();
                if (ok.Length == 0 || ok.Length == values.Count) continue;
                if (ReachesAvoiding(pc, d)) continue; // 有不經過 d 的路：d 不是必經
                list.Add((d, ok));
            }
        }
        _valueSets[pc] = list;
        return list;
    }

    private Dictionary<(int, int), List<(int, int)>>? _preds;

    /// <summary>可達狀態中，能走到指令 pc 的（含 pc 本身的狀態）。</summary>
    private HashSet<(int, int)> StatesReaching(int pc)
    {
        if (_preds == null)
        {
            _preds = new();
            var seen = new HashSet<(int, int)>();
            var st = new Stack<(int, int)>();
            st.Push((0, 0));
            while (st.Count > 0)
            {
                var s = st.Pop();
                if (!seen.Add(s)) continue;
                foreach (var (next, _) in Successors(s.Item1, s.Item2))
                {
                    if (!_preds.TryGetValue(next, out var l)) _preds[next] = l = new();
                    l.Add(s);
                    st.Push(next);
                }
            }
        }
        var result = new HashSet<(int, int)>();
        var stack = new Stack<(int, int)>();
        foreach (var k in _preds.Keys.Where(k => k.Item1 == pc)) stack.Push(k);
        if (pc == 0) stack.Push((0, 0));
        while (stack.Count > 0)
        {
            var s = stack.Pop();
            if (!result.Add(s)) continue;
            if (_preds.TryGetValue(s, out var l)) foreach (var p in l) stack.Push(p);
        }
        return result;
    }

    /// <summary>從入口出發、不經過指令 avoid，走得到 target 嗎。</summary>
    private bool ReachesAvoiding(int target, int avoid)
    {
        var seen = new HashSet<(int, int)>();
        var stack = new Stack<(int, int)>();
        stack.Push((0, 0));
        while (stack.Count > 0)
        {
            var s = stack.Pop();
            if (s.Item1 == avoid || !seen.Add(s)) continue;
            if (s.Item1 == target) return true;
            foreach (var (next, _) in Successors(s.Item1, s.Item2)) stack.Push(next);
        }
        return false;
    }

    /// <summary>從 (pc, v) 出發（照同一套模型）可能執行到的指令序號。</summary>
    public HashSet<int> ReachableFrom(int pc, int v)
    {
        var seen = new HashSet<(int, int)>();
        var pcs = new HashSet<int>();
        var stack = new Stack<(int, int)>();
        stack.Push((pc, v));
        while (stack.Count > 0)
        {
            var s = stack.Pop();
            if (!seen.Add(s)) continue;
            if (s.Item1 < _code.Count) pcs.Add(s.Item1);
            foreach (var (next, _) in Successors(s.Item1, s.Item2)) stack.Push(next);
        }
        return pcs;
    }

    /// <summary>一條決定指令可能產生的值（不是決定指令回空）。</summary>
    public IReadOnlyList<int> DecisionValues(int pc)
    {
        if (pc < 0 || pc >= _code.Count) return Array.Empty<int>();
        EventInstruction ins = _code[pc];
        return ins.Code switch
        {
            "4.0" => _conditionValues((uint)ins.Long("word")),
            "4.1" => new[] { 0, 1 },
            "1.1" or "1.2" => Enumerable.Range(0, Math.Max(1, ins.Strings("options").Count)).ToArray(),
            "6.1" => _model == MiniGameModel.CoreAlwaysOne ? new[] { 1 } : new[] { 0, 1 },
            _ => Array.Empty<int>(),
        };
    }

    /// <summary>(pc, v) 的後繼狀態與該邊的決定標記。</summary>
    private IEnumerable<((int Pc, int V) Next, Decision? Label)> Successors(int pc, int v)
    {
        if (pc < 0 || pc >= _code.Count) yield break;
        EventInstruction ins = _code[pc];
        switch (ins.Code)
        {
            case "0.0":
            case "6.5":
                yield break;
            case "0.1":
                yield return ((ins.Int("to_index"), v), null);
                yield break;
            case "0.2":
                yield return (v == 0 ? (ins.Int("to_index"), v) : (pc + 1, v), null);
                yield break;
            case "0.3":
                yield return (v == 1 ? (ins.Int("to_index"), v) : (pc + 1, v), null);
                yield break;
            case "0.4":
                yield return (v == 2 ? (ins.Int("to_index"), v) : (pc + 1, v), null);
                yield break;
            case "4.0":
            case "4.1":
            case "1.1":
            case "1.2":
            case "6.1":
                foreach (int value in DecisionValues(pc)) yield return ((pc + 1, value), new Decision(pc, value));
                yield break;
            default:
                yield return ((pc + 1, v), null);
                yield break;
        }
    }

    private void Analyze()
    {
        // 1. 可達狀態與邊
        var edges = new List<((int, int) From, (int, int) To, Decision? Label)>();
        var states = new HashSet<(int, int)>();
        var stack = new Stack<(int, int)>();
        stack.Push((0, 0));
        while (stack.Count > 0)
        {
            var s = stack.Pop();
            if (!states.Add(s)) continue;
            if (s.Item1 < _code.Count) _reachable.Add(s.Item1);
            foreach (var (next, label) in Successors(s.Item1, s.Item2))
            {
                edges.Add((s, next, label));
                stack.Push(next);
            }
        }

        // 2. 必經決定：Must(入口)＝∅；Must(n)＝∩ over 入邊 (Must(前驅) ∪ 邊標記)。null＝尚未算到（⊤）。
        foreach (var s in states) _must[s] = null;
        _must[(0, 0)] = new HashSet<Decision>();
        var incoming = edges.GroupBy(e => e.To).ToDictionary(g => g.Key, g => g.ToList());
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var s in states)
            {
                if (s == (0, 0) || !incoming.TryGetValue(s, out var ins)) continue;
                HashSet<Decision>? acc = null;
                foreach (var e in ins)
                {
                    HashSet<Decision>? from = _must[e.From];
                    if (from == null) continue;
                    var cand = new HashSet<Decision>(from);
                    if (e.Label is Decision d) cand.Add(d);
                    if (acc == null) acc = cand;
                    else acc.IntersectWith(cand);
                }
                if (acc == null) continue;
                HashSet<Decision>? old = _must[s];
                if (old == null || !old.SetEquals(acc))
                {
                    _must[s] = acc;
                    changed = true;
                }
            }
        }
    }
}
