namespace Uw4.Bot.Graph;

/// <summary>一個需求的來源狀態。</summary>
public enum NeedStatus
{
    /// <summary>開局就成立（不需要任何事件）。</summary>
    Initial,

    /// <summary>有 Core 會跑到的事件效果產生。</summary>
    Produced,

    /// <summary>沒有事件產生，但有可用的遊戲機制。</summary>
    MechanicOnly,

    /// <summary>前置事件（記錄已完成）：來源就是那個事件本身。</summary>
    Prerequisite,

    /// <summary>數值類需求（金錢、日期、佔有率…）：只列誰改過，不判定。</summary>
    Numeric,

    /// <summary>結果集合與條件字可能值沒有交集：永不成立。</summary>
    Impossible,

    /// <summary>找不到任何來源（開局不成立、沒有事件、沒有機制）。</summary>
    NoSource,
}

/// <summary>一個需求的解析：要的值、狀態、產生它的事件效果（Core 跑得到／跑不到）、遊戲機制。</summary>
public sealed record NeedResolution(
    FactNeed Need,
    int? Required,
    NeedStatus Status,
    IReadOnlyList<Producer> Live,
    IReadOnlyList<Producer> Dead,
    IReadOnlyList<Mechanic> Mechanics,
    EventNode? RecordNode)
{
    /// <summary>可走的來源數（Core 跑得到的事件效果＋可用機制）。</summary>
    public int SourceCount => Live.Count + Mechanics.Count(m => m.Available);
}

/// <summary>
/// 反向追溯（Backward Reachability／Dependency Closure）：從目標事件（與它的關鍵指令）出發，
/// 沿「需求 → 產生它的事件效果／遊戲機制 → 那個事件自己的觸發需求與腳本必經分支」一路往回展開。
/// All＝可能參與的全部事件；Must＝每一條路都繞不開的事件（只沿「唯一來源」與「前置表」傳遞）。
/// </summary>
public sealed class DependencyClosure
{
    private readonly EventGraph _g;
    private readonly Dictionary<int, int> _depth = new();
    private readonly HashSet<int> _must = new();
    private readonly List<(EventNode Node, NeedResolution Need)> _unresolved = new();
    private readonly List<(EventNode Node, NeedResolution Need)> _mustNeeds = new();
    private readonly HashSet<string> _seenNeedKeys = new();
    private readonly IReadOnlySet<int>? _excluded;
    private readonly HashSet<(FactKey, int)> _needed = new();

    private DependencyClosure(EventGraph g, EventNode target, int? criticalPc, IReadOnlySet<int>? excluded)
    {
        _g = g;
        _excluded = excluded;
        Target = target;
        CriticalPc = criticalPc;
        TargetRequirements = Requirements(target, criticalPc);
        ExpandAll();
        MustNode(target, TargetRequirements);
    }

    public EventNode Target { get; }
    public int? CriticalPc { get; }

    /// <summary>目標事件的需求（觸發＋走到關鍵指令的必經分支）。</summary>
    public IReadOnlyList<Requirement> TargetRequirements { get; }

    /// <summary>閉包內的事件（記錄序號 → 距目標的層數）。</summary>
    public IReadOnlyDictionary<int, int> All => _depth;

    /// <summary>必經事件（記錄序號）。</summary>
    public IReadOnlySet<int> Must => _must;

    /// <summary>必經的事實需求（依展開順序，去重）。</summary>
    public IReadOnlyList<(EventNode Node, NeedResolution Need)> MustNeeds => _mustNeeds;

    /// <summary>閉包內找不到來源或永不成立的需求。</summary>
    public IReadOnlyList<(EventNode Node, NeedResolution Need)> Unresolved => _unresolved;

    /// <summary>
    /// 計算閉包。excluded＝視為永遠不會發生的事件（例：靜態死事件、被關閉招牌鎖死的事件）：它們不能當前置、不能當來源，
    /// 於是「本來有兩條路、一條被鎖」時，剩下那條會正確變成必經。
    /// </summary>
    public static DependencyClosure Compute(EventGraph g, EventNode target, int? criticalPc = null, IReadOnlySet<int>? excluded = null) => new(g, target, criticalPc, excluded);

    /// <summary>閉包裡出現過的布林需求（事實, 必須值）。</summary>
    public IReadOnlySet<(FactKey Fact, int Value)> NeededFacts => _needed;

    /// <summary>排除的事件。</summary>
    public IReadOnlySet<int>? Excluded => _excluded;

    /// <summary>事件的需求＝觸發需求＋（給了必經決定時）腳本必經分支。</summary>
    public IReadOnlyList<Requirement> Requirements(EventNode n, int? pc)
    {
        var list = new List<Requirement>(n.TriggerRequirements);
        if (pc is int at) list.AddRange(_g.GuardRequirementsAt(n, at));
        return list;
    }

    /// <summary>解析一個需求。</summary>
    public NeedResolution Resolve(FactNeed need) => ResolveIn(_g, need, _excluded);

    /// <summary>在圖 g 裡解析一個需求（不需要閉包）；excluded 裡的事件不算來源。</summary>
    public static NeedResolution ResolveIn(EventGraph _g, FactNeed need, IReadOnlySet<int>? excluded = null)
    {
        int? rv = need.RequiredBool;
        if (rv == -1) return new(need, rv, NeedStatus.Impossible, Array.Empty<Producer>(), Array.Empty<Producer>(), Array.Empty<Mechanic>(), null);
        if (need.Fact.Kind == FactKind.RecordDone)
        {
            _g.BySeq.TryGetValue(need.Fact.A, out EventNode? rec);
            if (rv == 0) return new(need, 0, NeedStatus.Initial, Array.Empty<Producer>(), Array.Empty<Producer>(), Array.Empty<Mechanic>(), rec);
            if (rv == 1) return new(need, 1, rec != null && rec.PlayableInCore && excluded?.Contains(rec.Seq) != true ? NeedStatus.Prerequisite : NeedStatus.NoSource, Array.Empty<Producer>(), Array.Empty<Producer>(), Array.Empty<Mechanic>(), rec);
        }
        if (rv == null)
        {
            var writers = _g.Producers(need.Fact);
            return new(need, null, NeedStatus.Numeric, writers.Where(p => p.Live).ToList(), writers.Where(p => !p.Live).ToList(), Array.Empty<Mechanic>(), null);
        }
        var prods = _g.Producers(need.Fact).Where(p => p.Value == rv).ToList();
        var live = prods.Where(p => p.Live && excluded?.Contains(p.Node.Seq) != true).ToList();
        var dead = prods.Where(p => !live.Contains(p)).ToList();
        var mech = _g.Mechanics(need.Fact, rv.Value)
            .Select(m => m.Available && m.Needs.Any(n => n.Fact.Kind == FactKind.RecordDone && excluded?.Contains(n.Fact.A) == true) ? m with { Available = false } : m).ToList();
        NeedStatus status = _g.InitialValue(need.Fact) == rv ? NeedStatus.Initial
            : live.Count > 0 ? NeedStatus.Produced
            : mech.Any(m => m.Available) ? NeedStatus.MechanicOnly
            : NeedStatus.NoSource;
        return new(need, rv, status, live, dead, mech, null);
    }

    // ───────────────────────── 全部（可能參與的事件） ─────────────────────────

    private void ExpandAll()
    {
        var queue = new Queue<(EventNode Node, IReadOnlyList<Requirement> Reqs, int Depth)>();
        _depth[Target.Seq] = 0;
        queue.Enqueue((Target, TargetRequirements, 0));
        var expandedNeeds = new HashSet<string>();
        var expandedEffects = new HashSet<(int, int)>();
        while (queue.Count > 0)
        {
            var (node, reqs, depth) = queue.Dequeue();
            var needs = new Queue<NeedResolution>();
            foreach (Requirement r in reqs)
            {
                var results = r.Alternatives.Select(Resolve).ToList();
                // OR 需求：只要有一個選項有來源就不算缺；全部選項都沒有來源才記成缺。
                if (results.Count > 0 && !results.Any(x => Sourced(_g, x, _excluded))) _unresolved.AddRange(results.Select(x => (node, x)));
                foreach (NeedResolution x in results)
                {
                    if (x.Required is 0 or 1) _needed.Add((x.Need.Fact, x.Required.Value));
                }
                foreach (NeedResolution x in results) needs.Enqueue(x);
            }
            while (needs.Count > 0)
            {
                NeedResolution res = needs.Dequeue();
                FactNeed need = res.Need;
                if (res.Status == NeedStatus.Initial) continue;
                if (res.RecordNode is EventNode rec && res.Required == 1 && _excluded?.Contains(rec.Seq) != true) Visit(rec, null, depth + 1);
                // 數值需求只沿暫存槽展開（計時器類劇情）；其他數值不追，免得閉包爆開。
                if (res.Status == NeedStatus.Numeric && need.Fact.Kind != FactKind.Variable) continue;
                foreach (Producer p in res.Live) Visit(p.Node, p.Effect, depth + 1);
                foreach (Mechanic m in res.Mechanics.Where(m => m.Available))
                {
                    foreach (FactNeed mn in m.Needs)
                    {
                        if (!expandedNeeds.Add($"{node.Seq}|{mn.Fact}|{string.Join(",", mn.Allowed)}")) continue;
                        needs.Enqueue(Resolve(mn));
                    }
                }
            }
        }

        // 同一個事件可能因為不同效果被需要：觸發需求只展開一次，每條效果的腳本必經分支各展開一次。
        void Visit(EventNode n, ScriptEffect? effect, int depth)
        {
            bool first = !_depth.ContainsKey(n.Seq);
            if (first) _depth[n.Seq] = depth;
            var reqs = new List<Requirement>();
            if (first) reqs.AddRange(n.TriggerRequirements);
            if (effect != null && expandedEffects.Add((n.Seq, effect.Pc))) reqs.AddRange(_g.GuardRequirementsAt(n, effect.Pc));
            if (reqs.Count > 0) queue.Enqueue((n, reqs, _depth[n.Seq]));
        }
    }

    /// <summary>需求有來源（或開局成立、或只是數值條件）。</summary>
    public static bool Ok(NeedResolution r) => r.Status is not (NeedStatus.NoSource or NeedStatus.Impossible);

    /// <summary>需求真的有路可走：有來源；只靠機制時，至少一條可用機制的前提（例：探索要情報位元、公會要招牌開）也都有來源。</summary>
    public static bool Sourced(EventGraph g, NeedResolution r, IReadOnlySet<int>? excluded = null)
        => Ok(r) && (r.Status != NeedStatus.MechanicOnly || r.Mechanics.Any(m => m.Available && m.Needs.All(n => Ok(ResolveIn(g, n, excluded)))));

    // ───────────────────────── 必經 ─────────────────────────

    private void MustNode(EventNode n, IReadOnlyList<Requirement> reqs)
    {
        if (!_must.Add(n.Seq) && n != Target) return;
        foreach (Requirement r in reqs)
        {
            if (r.Alternatives.Count != 1) continue;
            MustNeed(n, r.Alternatives[0]);
        }
    }

    private void MustNeed(EventNode owner, FactNeed need)
    {
        string key = $"{need.Fact}|{string.Join(",", need.Allowed)}";
        if (!_seenNeedKeys.Add(key)) return;
        NeedResolution res = Resolve(need);
        if (res.Status is NeedStatus.Initial or NeedStatus.Numeric) return;
        _mustNeeds.Add((owner, res));
        if (res.Status == NeedStatus.Prerequisite && res.RecordNode is EventNode rec)
        {
            if (!_must.Contains(rec.Seq)) MustNode(rec, Requirements(rec, null));
            return;
        }
        if (res.SourceCount != 1) return;
        if (res.Live.Count == 1)
        {
            Producer p = res.Live[0];
            if (!_must.Contains(p.Node.Seq)) MustNode(p.Node, Requirements(p.Node, p.Effect.Pc));
            else foreach (Requirement r in _g.GuardRequirementsAt(p.Node, p.Effect.Pc).Where(r => r.Alternatives.Count == 1)) MustNeed(p.Node, r.Alternatives[0]);
            return;
        }
        Mechanic m = res.Mechanics.First(x => x.Available);
        foreach (FactNeed mn in m.Needs) MustNeed(owner, mn);
    }
}
