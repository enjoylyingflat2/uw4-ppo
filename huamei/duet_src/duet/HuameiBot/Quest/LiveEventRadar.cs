using Uw4.Bot.Graph;
using Uw4.Bot.Harness;
using Uw4.Core.Events;
using Uw4.Core.Rules;
using Uw4.Core.Text;
using Uw4.Data;

namespace Uw4.Bot.Quest;

/// <summary>一次雷達掃描的結果。</summary>
public sealed class RadarResult
{
    /// <summary>可執行的葉子子目標（去重；依距結局層數由深到淺）。</summary>
    public List<QuestLeaf> Leaves { get; } = new();

    /// <summary>逐一評估過的未完成閉包事件（診斷用）。</summary>
    public List<PendingEvent> Pending { get; } = new();

    /// <summary>雷達判定「這條路已死」（禁止表事件已完成、記錄已退役）的事件。</summary>
    public List<string> DeadPaths { get; } = new();

    public bool EndingDone { get; set; }

    /// <summary>Phase 3.6：待解事件（觸發或必經分支）要玩家艦隊裝著的商品（商品編號 → 格數）；已裝著也列，跑商時不要賣掉。</summary>
    public Dictionary<int, int> KeepCargo { get; } = new();
}

/// <summary>
/// L2 即時劇情雷達：靜態的事件依賴圖（<see cref="EventGraph"/>＋結局反向閉包 <see cref="DependencyClosure"/>）
/// ＋這一局 Core 的即時事件狀態（<see cref="LiveEventState"/>：記錄完成／鎖定、Core 自己的觸發檢查與條件求值）。
/// 從結局事件出發往回走：已完成的略過；成立的事件產生「去觸發」的葉子；不成立的沿未滿足需求往下追到最底層可執行的需求
/// （海上探索、公會買寶物、遺跡、保護港發展、勢力滅亡、佔有率、金錢、日期、遭遇艦隊）。七位主角共用，不寫死任何劇本。
/// </summary>
public sealed class LiveEventRadar
{
    private readonly BotSession _bs;
    private readonly int _hero;
    private LiveEventState? _live;

    // 一次掃描的暫存
    private Dictionary<string, bool> _memo = new();
    private HashSet<string> _visiting = new();
    private RadarResult _r = new();
    private Dictionary<string, QuestLeaf> _leafMap = new();
    private HashSet<int> _pendingSeen = new();
    private int _scanRegion = -1;
    private readonly HashSet<int> _multiProofRecapture = new();

    public LiveEventRadar(GameKnowledge k, BotSession bs, int hero)
    {
        _bs = bs;
        _hero = hero;
        Graph = EventGraphBuilder.Build(k, hero);
        EndingEvent = CoreBridge.HegemonyEndings()[hero];
        Ending = Graph.ByEvent[EndingEvent];
        int? pc = Ending.Controls.Where(c => c.Code == "6.5" && c.ReachableInCore && ((c.Arg & 0xFF) == 0 || (c.Arg & 0xFF) == 1))
            .Select(c => (int?)c.Pc).FirstOrDefault();
        Closure = DependencyClosure.Compute(Graph, Ending, pc);
        // 霸者之證：主角 0..3 用 148..154、主角 4..6 用 192..198（原版 0x4bc410；original_vassalage_oracle.md §3.1），依大海域 0..6 排。
        Proofs = Enumerable.Range(ProofBase(hero), 7).Where(i => i < bs.World.Items.Length).ToList();
        // Phase 4.2b（七主角通用）：同一事件內同時寫入 ≥2 個不同霸者之證的 ItemInfo=1 或 ItemHeld=1 者，必為「被搶後奪回事件」
        // （例：麗璐 E70／E124 一次歸還 7 證的情報與持有位元、杏太郎 E17／E77／E78 一次歸還 5 證），未挖出／未被搶前絕不能混進單區前緣與子樹。
        var proofWriters = new Dictionary<int, HashSet<int>>();
        foreach (int item in Proofs)
        {
            foreach (FactKey fk in new[] { new FactKey(FactKind.ItemHeld, item), new FactKey(FactKind.ItemInfo, item) })
                foreach (Producer p in Graph.Producers(fk).Where(p => p.Value == 1 && p.Live))
                {
                    if (!proofWriters.TryGetValue(p.Node.Seq, out var s)) proofWriters[p.Node.Seq] = s = new();
                    s.Add(item);
                }
        }
        foreach (var (seq, items) in proofWriters) if (items.Count >= 2) _multiProofRecapture.Add(seq);
        // Phase 4.3（七主角通用）：從事件圖自動收集所有「讓非主角人物加入我方勢力（PersonInForce=1）」的單步港內／進城／靠港事件，
        // 供港內順手免費招募與缺地方艦隊提督時就近招募（不寫死任何人物或事件編號）。
        var seenRecruit = new HashSet<int>();
        for (int pid = 0; pid < Math.Min(Uw4Constants.NO_PERSON, bs.World.Persons.Length); pid++)
        {
            if (pid == hero) continue;
            foreach (Producer p in Graph.Producers(new FactKey(FactKind.PersonInForce, pid)).Where(p => p.Value == 1 && p.Live))
            {
                if (p.Node.Trigger.Group is not (4 or 5 or 7)) continue;
                if (seenRecruit.Add(p.Node.Seq))
                {
                    _recruitNodes.Add((p.Node, pid));
                    RecruitEventNumbers[p.Node.EventNumber] = pid;
                }
            }
        }
    }

    private readonly List<(EventNode Node, int PersonId)> _recruitNodes = new();

    /// <summary>Phase 4.3：所有會讓同伴加入我方勢力的事件編號 → 同伴 PersonId（由事件圖自動推導）。</summary>
    public Dictionary<int, int> RecruitEventNumbers { get; } = new();

    private int ProofIndex(int item)
    {
        for (int i = 0; i < Proofs.Count; i++) if (Proofs[i] == item) return i;
        return -1;
    }

    /// <summary>Phase 4.2b：該事件是否為同時歸還多個霸者之證的「奪回事件」（由事件圖結構自動判定，不寫死編號）。</summary>
    public bool IsMultiProofRecapture(EventNode n) => _multiProofRecapture.Contains(n.Seq);

    public EventGraph Graph { get; }
    public DependencyClosure Closure { get; }
    public EventNode Ending { get; }
    public int EndingEvent { get; }

    /// <summary>霸者之證（大海域 0..6 依序；主角 0..3 為 148..154、主角 4..6 為 192..198）。</summary>
    public IReadOnlyList<int> Proofs { get; }

    /// <summary>霸者之證的道具編號基底（原版 0x4bc410：主角 &lt; 4 ? 148 : 192）。</summary>
    public static int ProofBase(int hero) => hero < 4 ? 148 : 192;

    /// <summary>Core 的即時事件狀態（GameSession 換世界時同一個 EventEngine，不必重建）。</summary>
    public LiveEventState Live => _live ??= new LiveEventState(_bs.Session);

    private World W => _bs.World;

    private RuleBook R => _bs.Queries.For(W);

    // ───────────────────────── 進度統計 ─────────────────────────

    public IReadOnlyList<int> ProofsHeld() => Proofs.Where(Live.ItemHeld).ToList();

    /// <summary>必經事件已完成數／總數。</summary>
    public (int Done, int Total) MustProgress() => (Closure.Must.Count(Live.Completed), Closure.Must.Count);

    /// <summary>相關（閉包內全部）事件已完成數／總數。</summary>
    public (int Done, int Total) AllProgress() => (Closure.All.Keys.Count(Live.Completed), Closure.All.Count);

    public bool InClosure(int seq) => Closure.All.ContainsKey(seq);

    // ───────────────────────── 掃描 ─────────────────────────

    public RadarResult Scan()
    {
        _memo = new();
        _visiting = new();
        _r = new RadarResult();
        _leafMap = new();
        _pendingSeen = new();
        _scanRegion = -1;
        if (Live.EndingRequested || Live.Completed(Ending.Seq))
        {
            _r.EndingDone = true;
            return _r;
        }
        EventWith(Ending, Closure.TargetRequirements, 0);
        _r.Leaves.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        return _r;
    }

    /// <summary>
    /// Phase 4.3（七主角通用）：掃描目前「Core 觸發檢查＝Pass」且同伴尚未加入的免費港內／進城招募事件，
    /// 讓拉斐爾／華梅／麗璐／赫德拉姆／杏太郎／蒂雅在缺地方艦隊提督時能像人類玩家一樣就近招募夥伴（零硬編碼）。
    /// </summary>
    public IReadOnlyList<QuestLeaf> ScanRecruits()
    {
        var list = new List<(QuestLeaf Leaf, int Lead)>();
        foreach (var (n, pid) in _recruitNodes)
        {
            if (pid >= W.Persons.Length || W.Persons[pid].ForceId == W.PlayerForceId) continue;
            if (Live.Completed(n.Seq) || Live.Record(n.Seq) is { Locked: true }) continue;
            RawTrigger t = n.Trigger;
            IReadOnlyList<int>? cands = EventGraphBuilder.CandidateTowns(t, W);
            if (cands == null || cands.Count == 0 || cands.Count > 12) continue;
            var ok = new List<int>();
            foreach (int town in cands)
            {
                if (town >= Uw4Constants.TOWN_COUNT || town >= W.Towns.Length || !TownQueries.IsActive(W, town)) continue;
                if ((W.Towns[town].TownFlags & 4) != 0) continue;
                if (t.Group == 7 && (W.Towns[town].FacilityBitmask & (1u << t.FacilityCode)) == 0) continue;
                ScanKey key = t.Group switch
                {
                    4 => ScanKey.Dock(town),
                    5 => ScanKey.Town(town),
                    _ => ScanKey.Facility(town, t.FacilityCode),
                };
                if (LiveEventState.CouldPass(Live.Check(n.Seq, key))) ok.Add(town);
            }
            if (ok.Count == 0) continue;
            int lead = 0;
            try { lead = R.Proxy.Leadership(pid); } catch { }
            string pName = _bs.Data.Texts.FindPerson(pid)?.FirstName ?? $"#{pid}";
            string kind = t.Group switch { 4 => "靠港", 5 => "進城", _ => $"進 {GameKnowledge.FacilityName(t.FacilityCode)}" };
            var leaf = new QuestLeaf(LeafKind.TriggerEvent, $"（招募 {pName} 統率 {lead}）{kind}觸發 {Graph.Ev(n)}（候選 {string.Join("、", ok.Take(3).Select(_bs.TownName))}）")
            { Towns = ok, Town = ok[0], Facility = t.Group == 7 ? t.FacilityCode : null, Person = pid, Seq = n.Seq, Group = t.Group, For = n, Recruit = true, Depth = 0 };
            list.Add((leaf, lead));
        }
        return list.OrderByDescending(x => x.Lead).Select(x => x.Leaf).ToList();
    }

    /// <summary>Phase 4.3（七主角通用）：未完成結局閉包事件中，單次要求玩家艦隊貨艙裝載的最多格數（至少 2 格）。</summary>
    public int MaxNeededCargoSlots()
    {
        int max = 2;
        try
        {
            foreach (int seq in Closure.All.Keys)
            {
                if (Live.Completed(seq) || Live.Record(seq) is { Locked: true }) continue;
                EventNode n = Graph.BySeq[seq];
                max = Math.Max(max, RequiredCargo(n.TriggerRequirements));
                foreach (ScriptEffect effect in n.Effects.Where(e => e.ReachableInCore))
                {
                    // 只合計同一路徑上同時需要的商品，不把互斥劇情分支相加。
                    max = Math.Max(max, RequiredCargo(n.TriggerRequirements.Concat(Graph.GuardRequirementsAt(n, effect.Pc))));
                }
            }
        }
        catch { }
        return max;

        static int RequiredCargo(IEnumerable<Requirement> conjunction)
        {
            var mandatory = new Dictionary<int, int>();
            int largestAlternative = 0;
            foreach (Requirement requirement in conjunction)
            {
                if (requirement.Source == RequirementSource.Forbidden) continue;
                foreach (FactNeed alternative in requirement.Alternatives)
                {
                    if (CargoNeed(alternative) is not (int commodity, int slots)) continue;
                    if (requirement.Alternatives.Count == 1)
                        mandatory[commodity] = Math.Max(mandatory.GetValueOrDefault(commodity), slots);
                    else
                        largestAlternative = Math.Max(largestAlternative, slots);
                }
            }
            return Math.Min(10, Math.Max(mandatory.Values.Sum(), largestAlternative));
        }
    }

    /// <summary>
    /// Phase 4.2e（P0-2 實戰，七主角通用）：對尚未啟用或尚無交易所／王宮／總督府的自家保護港（TownShareRules.IsProtectedHomePort），
    /// 從事件圖自動追 TownFlags 啟用事件與 FacilityOpen 開設施事件，回傳非破壞性的前置葉子（進城／進設施／買貨），讓 Bot 在資金充裕且順路時自然建城解鎖設施。
    /// </summary>
    public (IReadOnlyList<QuestLeaf> Leaves, Dictionary<int, int> KeepCargo) ScanProtectedPort()
    {
        _memo = new();
        _visiting = new();
        _r = new RadarResult();
        _leafMap = new();
        _pendingSeen = new();
        _scanRegion = -1;
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownShareRules.IsProtectedHomePort(W, t)) continue;
            if (!TownQueries.IsActive(W, t))
            {
                foreach (Producer p in Graph.Producers(new FactKey(FactKind.Other, t, OtherFact.TownFlags)).Where(p => p.Live))
                    Event(p.Node, p.Effect, 0);
            }
            else if ((W.Towns[t].FacilityBitmask & ((1u << 1) | (1u << 6) | (1u << 7))) == 0)
            {
                foreach (int fac in new[] { 1, 7, 6 })
                    foreach (Producer p in Graph.Producers(new FactKey(FactKind.FacilityOpen, t, fac)).Where(p => p.Value == 1 && p.Live))
                        Event(p.Node, p.Effect, 0);
            }
        }
        var leaves = _r.Leaves
            .Where(l => l.Kind is LeafKind.TriggerEvent or LeafKind.BuyCommodity)
            .Select(l => l with { ProtectedBootstrap = true })
            .ToList();
        return (leaves, _r.KeepCargo);
    }

    /// <summary>為了某條效果（guards＝走到該效果必經的腳本分支）去推一個事件。回傳 false＝這條路走不通（死路）。</summary>
    private bool Event(EventNode n, ScriptEffect? effect, int depth)
    {
        var reqs = new List<Requirement>(n.TriggerRequirements);
        // Phase 3.6：效果所在分支的全部必經條件（含值集合型），沒滿足就不發「去觸發」、改追條件本身。
        if (effect != null) reqs.AddRange(Graph.GuardRequirementsAt(n, effect.Pc));
        return EventWith(n, reqs, depth);
    }

    private bool EventWith(EventNode n, IReadOnlyList<Requirement> reqs, int depth)
    {
        // Phase 4.2：原上限 14 截斷了麗璐與杏太郎 15+ 層的主線事件鏈；已有 _memo 與 _visiting 環偵測，放寬至 40 安全且線性。
        if (depth > (Uw4.Bot.Player.Phase42Flags.NoRadar42 ? 14 : 40)) return true;
        string key = $"{_scanRegion}|{n.Seq}|{string.Join(",", reqs.Where(r => r.Source == RequirementSource.ScriptGuard).Select(r => r.Text))}";
        if (_memo.TryGetValue(key, out bool known)) return known;
        if (!_visiting.Add(key)) return true; // 循環：當作還在路上
        bool ok = EventCore(n, reqs, depth);
        _visiting.Remove(key);
        _memo[key] = ok;
        return ok;
    }

    private bool EventCore(EventNode n, IReadOnlyList<Requirement> reqs, int depth)
    {
        if (!n.PlayableInCore) return Dead(n, "Core 不播這個事件");
        LiveRecord? rec = Live.Record(n.Seq);
        if (rec is { Locked: true }) return Dead(n, rec.Value.Completed ? "已完成並鎖定（這條效果已給不出來）" : "記錄已鎖定／退役");
        if (rec is { CurrentEventNumber: 0 }) return Dead(n, "記錄事件編號被改寫成 0");

        var unmet = new List<(Requirement Req, List<FactNeed> Alts)>();
        bool placeOk = true;
        foreach (Requirement r in reqs)
        {
            if (r.Alternatives.Count == 1 && CargoNeed(r.Alternatives[0]) is (int cid, int slots))
                _r.KeepCargo[cid] = Math.Max(_r.KeepCargo.GetValueOrDefault(cid), slots);
            if (r.Alternatives.Count == 0) continue; // 純描述（日期、遭遇結果、玩家選項）：交給 Core 的 Check 與選項策略
            if (r.Source == RequirementSource.Forbidden)
            {
                if (r.Alternatives.All(a => Live.Satisfied(a) == false)) return Dead(n, $"禁止表：{r.Text}（已成立）");
                continue;
            }
            var bad = r.Alternatives.Where(a => Live.Satisfied(a) == false).ToList();
            if (bad.Count < r.Alternatives.Count) continue; // 有任一選項成立（或無從判斷）
            // Phase 4.1b：進港／城鎮／出港／設施事件的「玩家艦隊在港且所在地＝某城／海域／大海域」（條件類別 9 種類 1，如伍丁北海 E170）
            // 不是需要別的事件改寫的前置事實，而是觸發地點篩選——略過此處阻擋，讓 EmitTrigger 用模擬停港的 Live.Check 自動篩出合法港。
            if (!Uw4.Bot.Player.Phase41Flags.NoRadarFix && n.Trigger.Group is 4 or 5 or 6 or 7 && bad.Any(IsPlayerInPortLocation)) continue;
            if (r.Source == RequirementSource.Place) placeOk = false;
            unmet.Add((r, bad));
        }

        string place = n.PlaceText;
        if (unmet.Count == 0)
        {
            // 全部需求（事實層）成立：用 Core 的觸發檢查確認哪些地點現在真的會成立。
            bool ready = EmitTrigger(n, depth);
            Note(n, ready, ready ? Array.Empty<string>() : new[] { "事實需求都成立，但 Core 觸發檢查不過（日期、數值條件或地點）" }, depth);
            if (!ready)
            {
                AddLeaf(new QuestLeaf(LeafKind.Wait, $"等待 {Graph.Ev(n)}（Core 觸發檢查不過：日期或數值條件）") { Seq = n.Seq, For = n, Depth = depth });
            }
            return true;
        }

        Note(n, false, unmet.Select(u => u.Req.Text).ToList(), depth);
        bool alive = true;
        foreach (var (req, alts) in unmet)
        {
            bool any = false;
            foreach (FactNeed a in alts) any |= Need(a, n, depth + 1);
            if (!any) alive = false;
        }
        _ = placeOk;
        return alive || true;
    }

    private bool Dead(EventNode n, string why)
    {
        if (_r.DeadPaths.Count < 200) _r.DeadPaths.Add($"{Graph.Ev(n)}：{why}");
        return false;
    }

    private void Note(EventNode n, bool ready, IReadOnlyList<string> unmet, int depth)
    {
        if (!_pendingSeen.Add(n.Seq)) return;
        _r.Pending.Add(new PendingEvent(n, ready, unmet, depth, n.PlaceText));
    }

    // ───────────────────────── 需求 → 葉子 ─────────────────────────

    /// <summary>追一個未滿足的需求。回傳是否找得到任何來源。</summary>
    private bool Need(FactNeed need, EventNode owner, int depth)
    {
        if (Live.Satisfied(need) != false) return true;
        FactKey f = need.Fact;
        int? rv = need.RequiredBool;
        if (f.Kind == FactKind.RecordDone)
        {
            if (rv != 1 || !Graph.BySeq.TryGetValue(f.A, out EventNode? pre)) return false;
            return Event(pre, null, depth);
        }
        if (rv == null || rv == -1) return Numeric(need, owner, depth);

        int prevReg = _scanRegion;
        int proofIdx = (f.Kind is FactKind.ItemHeld or FactKind.ItemInfo) && rv == 1 ? ProofIndex(f.A) : -1;
        if (!Uw4.Bot.Player.Phase42Flags.NoRadar42 && _scanRegion < 0 && proofIdx >= 0) _scanRegion = proofIdx;
        try
        {
            bool any = false;
            // Phase 4.2b：仍在海底尚未挖出（Flags 位元 1 == 0）的霸者之證，跳過同時寫多證的奪回事件（如麗璐 E70／E124 同寫 ItemInfo 與 ItemHeld、
            // 杏太郎 E17／E77／E78），讓雷達直接走單區情報事件 → 海上探索；一旦真的被搶走（Flags 位元 1 != 0），自動切回追奪回事件。
            bool undugProof = !Uw4.Bot.Player.Phase42Flags.NoRadar42
                && proofIdx >= 0 && f.A < W.Items.Length && (W.Items[f.A].Flags & 2) == 0;
            bool hasSingleInfoProd = undugProof && Graph.Producers(new FactKey(FactKind.ItemInfo, f.A))
                .Any(p => p.Value == 1 && p.Live && !IsMultiProofRecapture(p.Node));
            bool skipProofHeld = undugProof && f.Kind == FactKind.ItemHeld
                && W.Items[f.A].PosX >= 0 && W.Items[f.A].PosY >= 0 && hasSingleInfoProd;
            if (!skipProofHeld)
            {
                var prods = Graph.Producers(f).Where(p => p.Value == rv && p.Live).ToList();
                if (undugProof && prods.Any(p => !IsMultiProofRecapture(p.Node)))
                    prods = prods.Where(p => !IsMultiProofRecapture(p.Node)).ToList();
                foreach (Producer p in prods)
                {
                    any |= Event(p.Node, p.Effect, depth);
                }
            }
            switch (f.Kind)
            {
                case FactKind.ItemHeld when rv == 1 && f.A < W.Items.Length:
                    any |= ItemMechanics(f.A, owner, depth);
                    break;
                case FactKind.Ruin when rv == 1:
                    any |= RuinMechanics(f.A, owner, depth);
                    break;
                case FactKind.FacilityOpen when rv == 1 && TownShareRules.IsProtectedHomePort(W, f.A):
                    any |= ProtectedPort(f.A, f.B, owner, depth);
                    break;
                case FactKind.ForceAlive when rv == 0 && f.A < W.Forces.Length:
                    AddLeaf(new QuestLeaf(LeafKind.DestroyForce, $"消滅 {_bs.Data.Texts.ForceName(f.A)}#{f.A}（為了 {Graph.Ev(owner)}）") { ForceId = f.A, For = owner, Depth = depth });
                    any = true;
                    break;
                case FactKind.Other when f.B == OtherFact.ForceOverlord && rv == 1 && need.Condition is ConditionInfo oc:
                    any |= SubjugateLeaf(f.A, oc, owner, depth);
                    break;
                case FactKind.ItemInfo when rv == 1 && !any:
                    AddLeaf(new QuestLeaf(LeafKind.Unknown, $"{_bs.Data.Texts.ItemName(f.A)}#{f.A} 的情報位元沒有事件可給（只能靠酒館傳聞；為了 {Graph.Ev(owner)}）") { ItemId = f.A, For = owner, Depth = depth });
                    break;
            }
            if (!any)
                AddLeaf(new QuestLeaf(LeafKind.Unknown, $"{need.Text}：找不到可走的來源（為了 {Graph.Ev(owner)}）") { For = owner, Depth = depth });
            return any;
        }
        finally
        {
            _scanRegion = prevReg;
        }
    }

    /// <summary>條件類別 9 種類 1「玩家艦隊在港且所在地＝某城／海域／大海域」（不論要求＝1 或非＝0，都是靠港地點篩選）。</summary>
    private bool IsPlayerInPortLocation(FactNeed need)
    {
        if (need.Condition is not ConditionInfo c || c.Class != 9 || c.Kind != 1 || need.Allowed.Count == 0) return false;
        bool byForce = ((c.Word >> 24) & 1) != 0;
        int id = (int)((c.Word >> 16) & 0xFF);
        return byForce ? id == W.PlayerForceId : id == (int)W.ProtagonistId;
    }

    /// <summary>寶物取得的遊戲機制：海上探索（要情報位元）、同業公會購買（要招牌開、要錢）。</summary>
    private bool ItemMechanics(int id, EventNode owner, int depth)
    {
        Item it = W.Items[id];
        bool any = false;
        string name = $"{_bs.Data.Texts.ItemName(id)}#{id}";
        if (it.PosX >= 0 && it.PosY >= 0 && (it.Flags & 2) == 0)
        {
            if ((it.Flags & 1) != 0)
            {
                AddLeaf(new QuestLeaf(LeafKind.SeaSearch, $"到 ({it.PosX},{it.PosY}) 海上探索 {name}（為了 {Graph.Ev(owner)}）")
                { X = it.PosX, Y = it.PosY, ItemId = id, Region = it.RegionIndex, For = owner, Depth = depth });
                any = true;
            }
            else
            {
                any |= Need(new FactNeed(new FactKey(FactKind.ItemInfo, id), new[] { 1 }, null, $"{name} 情報位元已設"), owner, depth);
            }
        }
        if (it.HomeTownId < 97 && (it.Flags & 4) == 0)
        {
            int town = it.HomeTownId;
            if ((W.Towns[town].FacilityBitmask & (1u << 5)) == 0)
            {
                // Phase 4.1：公會關著、而且圖上沒有任何 Core 跑得到的事件會打開它、也不是能靠發展打開的自家保護港（例：蒂雅劇本的雷利史塔特 #88、
                // 伍丁劇本的布利斯特）→ 這條「公會購買」分支是死路，直接略過，不再發「找不到可走的來源」的 Unknown 葉子混進前緣。
                if (Uw4.Bot.Player.Phase41Flags.NoRadarFix || FacilityOpenable(town, 5))
                    any |= Need(new FactNeed(new FactKey(FactKind.FacilityOpen, town, 5), new[] { 1 }, null, $"{_bs.TownName(town)} 的同業公會開著"), owner, depth);
                else if (_r.DeadPaths.Count < 200) _r.DeadPaths.Add($"{name}：{_bs.TownName(town)} 的同業公會關著、沒有任何來源能打開（略過公會購買分支）");
            }
            else
            {
                int price = R.Guild.BasePrice(id);
                AddLeaf(new QuestLeaf(LeafKind.BuyGuildItem, $"到 {_bs.TownName(town)} 同業公會買 {name}（{price} 金；為了 {Graph.Ev(owner)}）")
                { Town = town, Facility = 5, ItemId = id, Gold = price, For = owner, Depth = depth });
                any = true;
            }
        }
        return any;
    }

    /// <summary>Phase 4.1：某港某設施（關著）有沒有任何來源能打開——圖上有 Core 跑得到、還沒鎖定的事件會寫「設施開著」，或它是能靠發展打開的保護港。</summary>
    private bool FacilityOpenable(int town, int fac)
    {
        if (TownShareRules.IsProtectedHomePort(W, town)) return true;
        return Graph.Producers(new FactKey(FactKind.FacilityOpen, town, fac)).Any(p => p.Value == 1 && p.Live && !(Live.Record(p.Node.Seq) is { Locked: true }));
    }

    /// <summary>遺跡 ruin 的首次發現：找遺跡所在港（RuinFacilityRules.RuinOf 反查），招牌要開著。</summary>
    private bool RuinMechanics(int ruin, EventNode owner, int depth)
    {
        bool any = false;
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (RuinFacilityRules.RuinOf(t) != ruin) continue;
            int fac = RuinFacilityRules.FacilityOf(t);
            if (fac < 0) continue;
            if ((W.Towns[t].FacilityBitmask & (1u << fac)) == 0)
            {
                if (Uw4.Bot.Player.Phase41Flags.NoRadarFix || FacilityOpenable(t, fac))
                    any |= Need(new FactNeed(new FactKey(FactKind.FacilityOpen, t, fac), new[] { 1 }, null, $"{_bs.TownName(t)} 的 {GameKnowledge.FacilityName(fac)} 開著"), owner, depth);
                continue;
            }
            if (Gatekeepers(t, fac, owner, depth) is bool gated)
            {
                any |= gated;
                continue;
            }
            AddLeaf(new QuestLeaf(LeafKind.ExploreRuin, $"到 {_bs.TownName(t)} 的 {GameKnowledge.FacilityName(fac)} 發現遺跡 {ruin}（為了 {Graph.Ev(owner)}）")
            { Town = t, Facility = fac, For = owner, Depth = depth });
            any = true;
        }
        return any;
    }

    /// <summary>
    /// 守門事件：進這個設施時會先播、而且「走到 6.2 場景切換（把人請出去）」有必經條件分支的事件（例：伍丁 E211「沒有 #167 就請回」）。
    /// 它擋在設施自己的流程（遺跡首次發現）前面：把那些必經條件反過來當成需求往下追。沒有守門或都已解開回 null。
    /// </summary>
    private bool? Gatekeepers(int town, int fac, EventNode owner, int depth, int beforeSeq = int.MaxValue)
    {
        bool? result = null;
        foreach (EventNode g in Graph.Nodes)
        {
            RawTrigger tr = g.Trigger;
            if (tr.Group != 7 || tr.FacilityCode != fac || !g.PlayableInCore || g.CoreFlow == null) continue;
            // Phase 4.1：用在一般設施事件時，只有表序在它前面的記錄會先播（Core ScanAsync 依表序、6.2 場景切換就停止這次掃描）。
            if (g.Seq >= beforeSeq || g.Seq == owner.Seq) continue;
            if (EventGraphBuilder.CandidateTowns(tr, W) is IReadOnlyList<int> c && !c.Contains(town)) continue;
            if (Live.Record(g.Seq) is { Locked: true }) continue;
            if (!LiveEventState.CouldPass(Live.Check(g.Seq, ScanKey.Facility(town, fac)))) continue;
            foreach (ScriptControl sc in g.Controls.Where(c => c.Code == "6.2" && c.ReachableInCore))
            {
                // Phase 4.2d：6.2 參數最高位元 1 是「切進指定設施」而非「趕回街道」；
                // 且只有在該 6.2 的所有必經分支條件目前全部成立時，這次進門才會真的走到這條 6.2 被請出去
                // （修拉斐爾 E308 死碼重檢：已持有去岩窟村莊的地圖 #164 時 pc=17 需同時成立與不成立，舊版把前半反轉成「必須丟掉 #164」永久鎖死遺跡 8）。
                if (!Uw4.Bot.Player.Phase42Flags.NoRadar42 && (sc.Arg & 0x80) != 0) continue;
                IReadOnlyList<Requirement> guards = Graph.GuardRequirementsAt(g, sc.Pc);
                if (!Uw4.Bot.Player.Phase42Flags.NoRadar42
                    && guards.Any(gr => gr.Alternatives.Count > 0 && gr.Alternatives.All(a => Live.Satisfied(a) == false))) continue;
                foreach (Requirement r in guards)
                {
                    if (r.Alternatives.Count != 1 || r.Alternatives[0].Condition is not ConditionInfo ci) continue;
                    FactNeed blocking = r.Alternatives[0];
                    var other = ci.PossibleValues.Where(v => !blocking.Allowed.Contains(v)).ToList();
                    if (other.Count == 0) continue;
                    var pass = new FactNeed(blocking.Fact, other, ci, $"非（{blocking.Text}）［{Graph.Ev(g)} 守門］");
                    if (Live.Satisfied(pass) != false) continue;
                    result = (result ?? false) | Need(pass, owner, depth);
                    if (_r.DeadPaths.Count < 200) _r.DeadPaths.Add($"{_bs.TownName(town)} 的 {GameKnowledge.FacilityName(fac)} 被 {Graph.Ev(g)} 守門：要 {pass.Text}");
                }
            }
        }
        return result;
    }

    /// <summary>保護港門檻表（TownEconomyRules.ProtectedPortUnlockTable 的原版數字；Core 是 private，這裡照抄同一份做規劃）。</summary>
    internal static readonly (int Eco, int Mil, int Bit)[][] UnlockTable =
    {
        new[] { (1500, 0, 7), (2500, 500, 0), (4000, 1000, 8), (4500, 2000, 4), (5000, 5000, 2), (9999, 9999, 5) },
        new[] { (0, 500, 1), (1000, 1000, 0), (2000, 2000, 8), (2500, 3000, 4), (4000, 6000, 2), (9999, 9999, 5) },
        new[] { (0, 500, 1), (1000, 1000, 0), (2000, 1500, 4), (3500, 2000, 8), (6000, 4000, 2), (9999, 9999, 5) },
        new[] { (1000, 0, 7), (2000, 2000, 0), (3000, 3000, 8), (4000, 4000, 4), (6000, 6000, 2), (9999, 9999, 5) },
    };

    /// <summary>保護港要的設施還沒開：若保護港還沒啟用（TownFlags bit0=0），先追啟用事件（OtherFact.TownFlags）；
    /// 若已啟用但交易所與王宮／總督府都還沒開，先追開設施事件；皆備則產生發展葉子（月結換算後由 Core P0-2 解鎖）。</summary>
    private bool ProtectedPort(int town, int bit, EventNode owner, int depth)
    {
        if (!Uw4.Bot.Player.Phase42Flags.NoEscape42)
        {
            if (!TownQueries.IsActive(W, town))
            {
                bool act = false;
                foreach (Producer p in Graph.Producers(new FactKey(FactKind.Other, town, OtherFact.TownFlags)).Where(p => p.Live))
                    act |= Event(p.Node, p.Effect, depth + 1);
                if (act) return true;
            }
            else if ((W.Towns[town].FacilityBitmask & ((1u << 1) | (1u << 6) | (1u << 7))) == 0)
            {
                bool open = false;
                foreach (int f in new[] { 1, 7, 6 })
                    foreach (Producer p in Graph.Producers(new FactKey(FactKind.FacilityOpen, town, f)).Where(p => p.Value == 1 && p.Live))
                        open |= Event(p.Node, p.Effect, depth + 1);
                if (open) return true;
            }
        }
        int g = W.ProtagonistId > 3 ? 2 : (int)W.ProtagonistId;
        int eco = 0, mil = 0;
        bool found = false;
        foreach ((int e, int m, int b) in UnlockTable[g])
        {
            eco = Math.Max(eco, e);
            mil = Math.Max(mil, m);
            if (b == bit)
            {
                found = true;
                break;
            }
        }
        if (!found) return false;
        Town t = W.Towns[town];
        AddLeaf(new QuestLeaf(LeafKind.DevelopProtectedPort,
            $"發展保護港 {_bs.TownName(town)} 到 商業 {eco}／武裝 {mil}（目前 {t.EconomyDev}／{t.MilitaryDev}），開 {GameKnowledge.FacilityName(bit)}（為了 {Graph.Ev(owner)}）")
        { Town = town, Facility = bit, TargetEco = eco, TargetMil = mil, For = owner, Depth = depth });
        return true;
    }

    /// <summary>數值條件（國庫、佔有率、海域勢力值、日期、能力…）：轉成存錢、佔有率、等待等葉子。</summary>
    private bool Numeric(FactNeed need, EventNode owner, int depth)
    {
        if (need.Condition is not ConditionInfo c)
        {
            AddLeaf(new QuestLeaf(LeafKind.Unknown, $"{need.Text}（無法判斷；為了 {Graph.Ev(owner)}）") { For = owner, Depth = depth });
            return true;
        }
        FactKey f = c.Fact;
        switch (f.Kind == FactKind.Other ? f.B : -1)
        {
            case OtherFact.ForceGold when f.A == W.PlayerForceId:
                {
                    long gold = ((c.Word >> 3) & 0x1FFF) * (long)Math.Pow(10, c.Word & 7);
                    AddLeaf(new QuestLeaf(LeafKind.EarnGold, $"國庫要到 {gold:N0}（{need.Text}；為了 {Graph.Ev(owner)}）") { Gold = gold + 1, For = owner, Depth = depth });
                    return true;
                }
            case OtherFact.TownShare:
                {
                    int force = (int)((c.Word >> 8) & 0xFF);
                    if (force == W.PlayerForceId)
                        AddLeaf(new QuestLeaf(LeafKind.GainShare, $"{_bs.TownName(f.A)} 的玩家佔有率要提高（{need.Text}；為了 {Graph.Ev(owner)}）") { Town = f.A, For = owner, Depth = depth });
                    else
                        AddLeaf(new QuestLeaf(LeafKind.Unknown, $"{need.Text}（他勢力佔有率；為了 {Graph.Ev(owner)}）") { Town = f.A, For = owner, Depth = depth });
                    return true;
                }
            case OtherFact.ForceInfluence when f.A == W.PlayerForceId:
                {
                    int region = (int)((c.Word >> 13) & 7);
                    int sub = (int)((c.Word >> 22) & 3);
                    int target = sub == 2 ? (int)((c.Word & 0x1FFF) * 10) : 0;
                    AddLeaf(new QuestLeaf(LeafKind.GainShare, $"大海域 {region} 的勢力值要提高（{need.Text}；為了 {Graph.Ev(owner)}）")
                    { Region = region < 7 ? region : null, TargetInfluence = target, FirstPlace = sub == 1, For = owner, Depth = depth });
                    return true;
                }
            case OtherFact.FleetCargo when CargoNeed(need) is (int cid, int slots):
                AddLeaf(new QuestLeaf(LeafKind.BuyCommodity, $"貨艙裝 商品#{cid} ≥ {slots} 格（{need.Text}；為了 {Graph.Ev(owner)}）")
                { Commodity = cid, Slots = slots, For = owner, Depth = depth });
                return true;
            case OtherFact.Date or OtherFact.DaysPassed or OtherFact.Random:
                AddLeaf(new QuestLeaf(LeafKind.Wait, $"等待：{need.Text}（為了 {Graph.Ev(owner)}）") { For = owner, Depth = depth });
                return true;
        }
        // Phase 4.0：「X 有宗主／X 的宗主＝玩家」被解成數值條件（FactKind.Other 不是布林）時，3.9 一律當成「圖上沒有事件會改寫它」——
        // 改成和布林路徑一樣產生威壓葉子（拉斐爾 E80「消滅巴魯迪斯軍 或 巴魯迪斯軍有宗主」的後一條路）。
        if (!Uw4.Bot.Player.Phase40Flags.NoSubjugate && f.Kind == FactKind.Other && f.B == OtherFact.ForceOverlord && need.Allowed.Contains(1) && SubjugateLeaf(f.A, c, owner, depth)) return true;
        if (f.Kind == FactKind.Variable)
        {
            AddLeaf(new QuestLeaf(LeafKind.Wait, $"等待暫存槽計時：{need.Text}（為了 {Graph.Ev(owner)}）") { For = owner, Depth = depth });
            return true;
        }
        // 酒館女侍的說服標記（條件類別 7 屬性 12）：Core 的 TavernCargoRules.DrinkOne／BarmaidGift 會改（事件圖裡沒有）。
        if (c.Class == 7 && c.Kind == 12 && Barmaid(c, need, owner, depth) is bool bm) return bm;
        // 數值事實（人物說服標記、能力、計謀…）：圖上有 Core 跑得到、會改寫同一個事實的事件 → 往那些事件追（值不推算，交給 Core 的觸發檢查確認）。
        var writers = Graph.Producers(f).Where(p => p.Live && !(Live.Record(p.Node.Seq) is { Locked: true })).Take(6).ToList();
        bool viaEvents = false;
        foreach (Producer p in writers) viaEvents |= Event(p.Node, p.Effect, depth);
        if (viaEvents) return true;
        AddLeaf(new QuestLeaf(LeafKind.Unknown, $"數值條件未滿足：{need.Text}（{(writers.Count == 0 ? "圖上沒有事件會改寫它" : "會改寫它的事件都走不通")}；為了 {Graph.Ev(owner)}）") { For = owner, Depth = depth });
        return true;
    }

    /// <summary>女侍說服：0→1 喝一杯答應再喝；1→2 帶心願禮物再喝並送禮。不是女侍回 null（交給一般數值處理）。</summary>
    private bool? Barmaid(ConditionInfo c, FactNeed need, EventNode owner, int depth)
    {
        int person = (int)((c.Word >> 16) & 0x1FF), v = (int)(c.Word & 0xFF);
        BarmaidSpec? maid = _bs.Data.Texts.Facilities.Barmaids.FirstOrDefault(b => b.PersonId == person);
        if (maid == null || person >= 235) return null;
        bool wantEqual = need.Allowed.Contains(1);
        int target = wantEqual ? v : (v == 0 ? 1 : v == 1 ? 2 : 1);
        int cur = W.GetPerson(person).TalkMark;
        if (cur > target && wantEqual)
        {
            if (_r.DeadPaths.Count < 200) _r.DeadPaths.Add($"{maid.Name}#{person} 說服標記已是 {cur}，回不到 {target}（{Graph.Ev(owner)}）");
            return false;
        }
        if (cur >= target) return true;
        if (cur >= 1 && target >= 2 && !Live.ItemHeld(maid.DesiredGiftItemId))
        {
            int gift = maid.DesiredGiftItemId;
            // 未聽過的海上心願禮物，女侍喝酒分支會提供傳聞；不等不存在的事件。
            if (gift < W.Items.Length && W.Items[gift] is { CategoryId: 7, PosX: >= 0, PosY: >= 0, HomeTownId: 98 } item &&
                (item.Flags & 3) == 0)
            {
                AddLeaf(new QuestLeaf(LeafKind.Barmaid, $"到 {_bs.TownName(maid.TownId)} 酒館問 {maid.Name} 關於 {maid.DesiredGiftName} 的傳聞")
                { Town = maid.TownId, Facility = 4, Person = person, ItemId = gift, GiftRumor = true, For = owner, Depth = depth });
                return true;
            }
            // 先取得心願禮物（公會、海上探索、事件…），拿到後再去喝。
            return Need(new FactNeed(new FactKey(FactKind.ItemHeld, maid.DesiredGiftItemId), new[] { 1 }, null, $"持有 {maid.DesiredGiftName}#{maid.DesiredGiftItemId}（{maid.Name} 的心願禮物）"), owner, depth);
        }
        string step = cur == 0 ? "喝一杯並答應再喝（認識女侍）" : $"帶著 {maid.DesiredGiftName} 喝一杯並送禮";
        AddLeaf(new QuestLeaf(LeafKind.Barmaid, $"到 {_bs.TownName(maid.TownId)} 酒館{step}：{maid.Name}#{person} 說服標記 {cur}→{target}（為了 {Graph.Ev(owner)}）")
        { Town = maid.TownId, Facility = 4, Person = person, Mark = Math.Min(target, cur + 1), ItemId = maid.DesiredGiftItemId, For = owner, Depth = depth });
        return true;
    }

    /// <summary>條件類別 8 種類 0「玩家艦隊放商品 c 的貨艙格數 與 v 比」要求「較多或相等」時：(商品, 至少幾格)；其他回 null。</summary>
    public static (int Commodity, int Slots)? CargoNeed(FactNeed need)
    {
        if (need.Condition is not ConditionInfo c || c.Class != 8 || c.Fact.Kind != FactKind.Other || c.Fact.B != OtherFact.FleetCargo || c.Fact.A != 0) return null;
        int commodity = (int)((c.Word >> 16) & 0xFF), value = (int)(c.Word & 0xFFF);
        if (commodity >= 105 || need.Allowed.Contains(0) || need.Allowed.Count == 0) return null;
        return (commodity, Math.Max(1, need.Allowed.Contains(1) ? value : value + 1));
    }

    /// <summary>
    /// 「X 的宗主＝玩家」（或「X 有宗主」）：原版唯一的正規機制是同業公會「交涉文書 → 威壓」（SchemeRules 種類 5；
    /// original_vassalage_oracle.md §5.1）。前提：持有該大海域的霸者之證、外交官說明力 ≥200、X 首領已照面、X 在該海域有份額且沒有宗主。
    /// 前提由 QuestPlayer／PortManager 用 Core 的 LetterMenu／LetterTargets 預檢；這裡只產生葉子，並把「要哪一區的證」往下追。
    /// </summary>
    private bool SubjugateLeaf(int force, ConditionInfo c, EventNode owner, int depth)
    {
        int b = (int)((c.Word >> 8) & 0x1F);
        if (b < 25 && b != W.PlayerForceId) return false; // 要它當別人的附庸：玩家做不到
        if (force >= 24 || force >= W.Forces.Length || W.Forces[force].CapitalTownId == Uw4Constants.NO_TOWN) return false;
        // 它有份額的大海域裡，玩家已持有霸者之證的；都沒有就把「拿到該區的證」當子需求（證本身是主線事件給的，另有葉子在追）。
        var regions = new SortedSet<int>();
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            if (W.Towns[t].ForceShares.Any(s => s.ForceId == force && s.SharePercent > 0)) regions.Add(TownQueries.RegionOf(W, t));
        }
        var withProof = regions.Where(r => r < Proofs.Count && Live.ItemHeld(Proofs[r])).ToList();
        string name = $"{_bs.Data.Texts.ForceName(force)}#{force}";
        AddLeaf(new QuestLeaf(LeafKind.Subjugate, withProof.Count > 0
                ? $"威壓 {name} 使其臣服（可寄信的大海域 {string.Join("、", withProof)}；為了 {Graph.Ev(owner)}）"
                : $"威壓 {name}：要先持有它有份額的大海域（{string.Join("、", regions)}）的霸者之證（為了 {Graph.Ev(owner)}）")
        { ForceId = force, For = owner, Depth = depth });
        return true;
    }

    // ───────────────────────── 就緒事件 → 觸發地點 ─────────────────────────

    /// <summary>依觸發種類找「現在 Core 檢查會過」的地點並產生葉子；沒有地點會過回 false。</summary>
    private bool EmitTrigger(EventNode n, int depth)
    {
        RawTrigger t = n.Trigger;
        string ev = Graph.Ev(n);
        switch (t.Group)
        {
            case 0:
                // 搜尋寶物種類：撿到該寶物那一刻掃描（鑰匙＝寶物編號）→ 等於要先撿到它。
                if (t.TriggerParam < W.Items.Length && !Live.ItemHeld(t.TriggerParam))
                    return ItemMechanics(t.TriggerParam, n, depth);
                return false;
            case 1 or 2 or 3:
                {
                    int? commander = t.SubCondType == 0 ? t.TriggerParam : null;
                    int? force = t.SubCondType == 1 ? t.TriggerParam : null;
                    AddLeaf(new QuestLeaf(LeafKind.ChaseFleet, $"遭遇 {(commander is int c ? _bs.Data.Texts.FindPerson(c)?.FullName + $"#{c}" : force is int f ? _bs.Data.Texts.ForceName(f) + $"#{f}" : $"船型 {t.TriggerParam}")} 的艦隊觸發 {ev}")
                    { Commander = commander, ForceId = force, Seq = n.Seq, Group = t.Group, For = n, Depth = depth });
                    return true;
                }
            case 8:
                {
                    if (!LiveEventState.CouldPass(Live.Check(n.Seq, new ScanKey(8, t.TriggerParam)))) return false;
                    SupplyVillage? v = _bs.Data.Texts.SupplyVillages.FirstOrDefault(x => x.Id == t.TriggerParam);
                    if (v == null) return false;
                    AddLeaf(new QuestLeaf(LeafKind.TriggerEvent, $"停靠補給村 {v.Name}({v.Id}) 觸發 {ev}")
                    { Village = v.Id, X = v.X + 16, Y = v.Y + 16, Seq = n.Seq, Group = 8, For = n, Depth = depth });
                    return true;
                }
            case 4 or 5 or 6 or 7:
                {
                    IReadOnlyList<int> cands = EventGraphBuilder.CandidateTowns(t, W)
                        ?? Enumerable.Range(0, Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length)).Where(x => TownQueries.IsActive(W, x) && (W.Towns[x].TownFlags & 2) != 0).ToList();
                    var ok = new List<int>();
                    foreach (int town in cands)
                    {
                        if (town >= Uw4Constants.TOWN_COUNT || town >= W.Towns.Length || !TownQueries.IsActive(W, town)) continue;
                        ScanKey key = t.Group switch
                        {
                            4 => ScanKey.Dock(town),
                            5 => ScanKey.Town(town),
                            6 => ScanKey.Sea(town),
                            _ => ScanKey.Facility(town, t.FacilityCode),
                        };
                        if (t.Group == 7 && (W.Towns[town].FacilityBitmask & (1u << t.FacilityCode)) == 0) continue;
                        if (!LiveEventState.CouldPass(Live.Check(n.Seq, key))) continue;
                        // Phase 4.1：同一設施表序在前、會先播並用 6.2 把人請出去的守門事件（伍丁巴斯拉城門 E210「沒有地圖會迷路」擋在 E225 前面，
                        // 4.0 到了 2 次都「Core 觸發檢查＝Pass 卻沒觸發」、硬冷卻到第 7401 天）：改追守門條件（持有地圖），這個港先不當觸發地點。
                        if (t.Group == 7 && !Uw4.Bot.Player.Phase41Flags.NoRadarFix && Gatekeepers(town, t.FacilityCode, n, depth + 1, n.Seq) is bool gated)
                        {
                            _ = gated;
                            continue;
                        }
                        ok.Add(town);
                    }
                    if (ok.Count == 0) return false;
                    string kind = t.Group switch { 4 => "靠港", 5 => "進城", 6 => "出港", _ => $"進 {GameKnowledge.FacilityName(t.FacilityCode)}" };
                    AddLeaf(new QuestLeaf(LeafKind.TriggerEvent, $"{kind}觸發 {ev}（候選 {string.Join("、", ok.Take(4).Select(_bs.TownName))}{(ok.Count > 4 ? $" 等 {ok.Count} 港" : "")}）")
                    { Towns = ok, Town = ok[0], Facility = t.Group == 7 ? t.FacilityCode : null, Seq = n.Seq, Group = t.Group, For = n, Depth = depth });
                    return true;
                }
        }
        return false;
    }

    private void AddLeaf(QuestLeaf leaf)
    {
        if (_leafMap.TryGetValue(leaf.Key, out QuestLeaf? existing))
        {
            if (_scanRegion >= 0) existing.ProofRegions.Add(_scanRegion);
            return;
        }
        if (_scanRegion >= 0) leaf.ProofRegions.Add(_scanRegion);
        _leafMap[leaf.Key] = leaf;
        _r.Leaves.Add(leaf);
    }

    // ───────────────────────── 診斷 ─────────────────────────

    /// <summary>某事件現在為什麼不成立（逐條需求的即時判定），給卡關報告用。</summary>
    public List<string> ExplainUnmet(EventNode n)
    {
        var list = new List<string>();
        foreach (Requirement r in n.TriggerRequirements)
        {
            if (r.Alternatives.Count == 0)
            {
                list.Add($"（描述）{r.Text}");
                continue;
            }
            bool forbidden = r.Source == RequirementSource.Forbidden;
            var vals = r.Alternatives.Select(a => Live.Satisfied(a)).ToList();
            bool ok = forbidden ? vals.Any(v => v != false) : vals.Any(v => v != false);
            if (!ok) list.Add($"✗ {r.Text}");
        }
        return list;
    }
}
