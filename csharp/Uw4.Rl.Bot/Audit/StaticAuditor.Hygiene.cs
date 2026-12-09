using System.Text;
using Uw4.Bot.Graph;

namespace Uw4.Bot.Audit;

/// <summary>第 5 節：其他潛在主線雷區——未驗證語意、特殊效果、孤兒旗標、無來源寶物、衝突條件、死事件。</summary>
public sealed partial class StaticAuditor
{
    private void AppendHygiene(StringBuilder md)
    {
        md.AppendLine("## 5. 其他潛在主線雷區");
        md.AppendLine();
        AppendUnverifiedConditions(md);
        AppendSpecialEffects(md);
        AppendOrphanFlags(md);
        AppendSourceless(md);
        AppendConflicts(md);
        AppendDeadEvents(md);
    }

    // 5.1
    private void AppendUnverifiedConditions(StringBuilder md)
    {
        md.AppendLine("### 5.1 未逐值驗證的條件語意出現在哪裡");
        md.AppendLine();
        md.AppendLine("對象：類別 7 屬性 19..28、類別 8 種類 4、類別 10 種類 5 子 0、類別 12 種類 ≠ 10、類別 5 槽 ≥ 12（event_engine.md 11.1、11.7）。");
        md.AppendLine();
        var rows = new List<(int H, EventNode N, string Where, ConditionInfo C)>();
        for (int h = 0; h < 7; h++)
        {
            foreach (EventNode n in _graphs[h].Nodes)
            {
                foreach (FactNeed a in n.TriggerRequirements.SelectMany(r => r.Alternatives).Where(a => a.Condition?.Unverified != null))
                    rows.Add((h, n, "觸發", a.Condition!));
                foreach (ScriptCondition c in n.Conditions.Where(c => c.Condition?.Unverified != null))
                    rows.Add((h, n, $"腳本#{c.Pc}{(c.ReachableInCore ? "" : "（走不到）")}", c.Condition!));
            }
        }
        if (rows.Count == 0) md.AppendLine("（七個劇本都沒有用到。）");
        else
        {
            md.AppendLine("| 主角 | 事件 | 位置 | 條件 | 未驗證項 | 主線身分 |");
            md.AppendLine("|---|---|---|---|---|---|");
            foreach (var r in rows) md.AppendLine($"| {r.H} | {_graphs[r.H].Ev(r.N)} | {r.Where} | {r.C.Summary} | {r.C.Unverified} | {ChainRole(r.H, r.N)} |");
        }
        md.AppendLine();
        var onChain = rows.Where(r => InChain(r.H, r.N)).ToList();
        Conclude($"- **未驗證條件**：七劇本共 {rows.Count} 處（{string.Join("、", rows.GroupBy(r => r.C.Unverified!.Split('（')[0]).Select(g => $"{g.Key} {g.Count()}"))}）；在主線閉包內 {onChain.Count} 處" +
            (onChain.Count > 0 ? $"：{string.Join("；", onChain.Select(r => $"{Hero(r.H)} {_graphs[r.H].Ev(r.N)} {r.Where} {r.C.Summary}（{ChainRole(r.H, r.N).Trim('*')}）").Distinct())}。" : "。"));
    }

    // 5.2
    private void AppendSpecialEffects(StringBuilder md)
    {
        md.AppendLine("### 5.2 特殊效果出現在哪裡");
        md.AppendLine();
        md.AppendLine("ReplaceFleetShip（8 子 8／9；Core 有「`World.CurrentFacilityId == 0` 就不做」的閘門，11.13.8）、RepairFleet（7 子 4）、人物屬性 kind 6..9、計謀（11）、DestroyForce（9 子 0）、解散艦隊（8 子 0／1）、Core 不支援的效果字。");
        md.AppendLine();
        (EffectTag Tag, string Name)[] tags =
        {
            (EffectTag.ReplaceFleetShip, "ReplaceFleetShip"), (EffectTag.RepairFleet, "RepairFleet"), (EffectTag.PersonAttrUnverified, "人物屬性 kind 6..9"),
            (EffectTag.Scheme, "計謀"), (EffectTag.DestroyForce, "DestroyForce"), (EffectTag.DisbandFleet, "解散艦隊"), (EffectTag.Unsupported, "Core 不支援"),
        };
        md.AppendLine("| 效果 | 七劇本總數 | Core 走得到 | 主線閉包內且 Core 走得到（必經事件／全部） | 位置 |");
        md.AppendLine("|---|---:|---:|---|---|");
        var chainNotes = new List<string>();
        foreach (var (tag, name) in tags)
        {
            var all = new List<(int H, EventNode N, ScriptEffect E)>();
            for (int h = 0; h < 7; h++) all.AddRange(_graphs[h].Nodes.SelectMany(n => n.Effects.Where(e => e.Effect.Has(tag)).Select(e => (h, n, e))));
            var chain = all.Where(x => InChain(x.H, x.N) && x.E.ReachableInCore).ToList();
            int must = chain.Count(x => _endings[x.H].Must.Contains(x.N.Seq));
            string where = string.Join("；", chain.Take(12).Select(x => $"{x.H}:{_graphs[x.H].Ev(x.N.EventNumber).Split('「')[0]}#{x.E.Pc}{TriggerKindNote(tag, x.N)}{(_endings[x.H].Must.Contains(x.N.Seq) ? "(必經)" : "")} {Short(x.E.Effect.Summary, 26)}"));
            if (chain.Count > 12) where += $"；…共 {chain.Count} 處";
            md.AppendLine($"| {name} | {all.Count} | {all.Count(x => x.E.ReachableInCore && x.N.PlayableInCore)} | {must}／{chain.Count} | {(where.Length > 0 ? where : "—")} |");
            if (chain.Count > 0 && tag is EffectTag.ReplaceFleetShip or EffectTag.RepairFleet or EffectTag.PersonAttrUnverified or EffectTag.Unsupported)
                chainNotes.Add($"{name} {chain.Count} 處（必經 {must}）");
        }
        md.AppendLine();
        Conclude("- **特殊效果**：在主線閉包內的未驗證效果：" + (chainNotes.Count > 0 ? string.Join("、", chainNotes) + "（見 5.2；ReplaceFleetShip 若掛在海上觸發的事件，Core 閘門會讓它不做事）。" : "無。"));
    }

    private static string TriggerKindNote(EffectTag tag, EventNode n)
        => tag == EffectTag.ReplaceFleetShip ? $"[種類{n.Trigger.Group}{(n.Trigger.Group is 0 or 1 or 2 or 3 or 6 or 8 ? "・海上" : "・城鎮")}]" : "";

    // 5.3
    private void AppendOrphanFlags(StringBuilder md)
    {
        md.AppendLine("### 5.3 旗標：孤兒（要求已設卻沒人設）、只寫不讀、要求未設卻開局已設");
        md.AppendLine();
        md.AppendLine("Core 規則自己會讀的旗標：2（塞拉劇情，DeckRules）、4（旅館夜間情報，InnGuildRules）、29（取得寶物 0..19，SeaSearchRules／效果 3 會設）、30（追加裝甲，ShipyardRules）。");
        md.AppendLine();
        md.AppendLine("| 主角 | 孤兒旗標（觸發要求已設，但 Core 裡沒人會設） | 腳本判斷、但 Core 裡沒人會設（「已設」分支在 Core 是死碼；常見原因：唯一設它的地方在 6.1 失敗支） | 要求未設但開局已設且沒人清 | 只寫不讀的旗標 |");
        md.AppendLine("|---|---|---|---|---|");
        int orphanMain = 0;
        var orphanList = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            var flagFacts = g.ConsumedFacts.Concat(g.ProducedFacts).Where(f => f.Kind == FactKind.Flag).Distinct().OrderBy(f => f.A).ToList();
            var orphan = new List<string>();
            var scriptDead = new List<string>();
            var stuck = new List<string>();
            var writeOnly = new List<int>();
            foreach (FactKey f in flagFacts)
            {
                var cons = g.Consumers(f);
                var prods = g.Producers(f);
                bool set1 = prods.Any(p => p.Value == 1 && p.Live) || g.Mechanics(f, 1).Any(m => m.Available) || g.InitialValue(f) == 1;
                bool set0 = prods.Any(p => p.Value == 0 && p.Live) || g.InitialValue(f) == 0;
                var trigNeed1 = cons.Where(c => c.ScriptPc == null && c.Need.RequiredBool == 1).ToList();
                var trigNeed0 = cons.Where(c => c.ScriptPc == null && c.Need.RequiredBool == 0).ToList();
                var scriptReads = cons.Where(c => c.ScriptPc != null).ToList();
                if (!set1 && trigNeed1.Count > 0)
                {
                    orphan.Add($"{f.A}（{string.Join("、", trigNeed1.Select(c => $"E{c.Node.EventNumber}{(ChainRole(h, c.Node) != "支線" ? "★" : "")}").Distinct())}）");
                    if (trigNeed1.Any(c => InChain(h, c.Node))) { orphanMain++; orphanList.Add($"{Hero(h)} 旗標 {f.A}"); }
                }
                if (!set1 && scriptReads.Count > 0) scriptDead.Add($"{f.A}（{string.Join("、", scriptReads.Select(c => $"E{c.Node.EventNumber}#{c.ScriptPc}").Distinct().Take(4))}）");
                if (!set0 && trigNeed0.Count > 0) stuck.Add($"{f.A}（{string.Join("、", trigNeed0.Select(c => $"E{c.Node.EventNumber}").Distinct().Take(4))}）");
                if (cons.Count == 0 && prods.Count > 0) writeOnly.Add(f.A);
            }
            md.AppendLine($"| {Hero(h)} | {(orphan.Count > 0 ? string.Join("；", orphan) : "—")} | {(scriptDead.Count > 0 ? string.Join("；", scriptDead) : "—")} | {(stuck.Count > 0 ? string.Join("；", stuck) : "—")} | {(writeOnly.Count > 0 ? string.Join("、", writeOnly) : "—")} |");
        }
        md.AppendLine();
        md.AppendLine("★＝讀取事件在該主角主線閉包內。");
        md.AppendLine();
        Conclude(orphanMain == 0 ? "- **孤兒旗標**：主線閉包裡沒有「要求已設但沒有任何事件會設」的旗標（支線見 5.3）。" : $"- **孤兒旗標**：主線閉包裡有 {orphanMain} 個：{string.Join("、", orphanList)}。");
    }

    // 5.4
    private void AppendSourceless(StringBuilder md)
    {
        md.AppendLine("### 5.4 無來源的寶物／情報／人物／前置（觸發要求成立，但開局不成立、沒有事件、沒有機制）");
        md.AppendLine();
        md.AppendLine("| 主角 | 需求 | 要求它的事件 | 主線身分 |");
        md.AppendLine("|---|---|---|---|");
        int main = 0, rows = 0;
        var mainList = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            var seen = new HashSet<string>();
            foreach (EventNode n in g.Nodes)
            {
                foreach (Requirement r in n.TriggerRequirements.Where(r => r.Alternatives.Count == 1))
                {
                    FactNeed a = r.Alternatives[0];
                    if (a.Fact.Kind is not (FactKind.ItemHeld or FactKind.ItemInfo or FactKind.PersonInForce or FactKind.PersonRole or FactKind.PersonEquip or FactKind.RecordDone or FactKind.FixedShip or FactKind.Variable)) continue;
                    NeedResolution res = DependencyClosure.ResolveIn(g, a);
                    if (DependencyClosure.Sourced(g, res)) continue;
                    string key = $"{n.Seq}|{a.Text}";
                    if (!seen.Add(key)) continue;
                    rows++;
                    string role = ChainRole(h, n);
                    if (role != "支線") { main++; mainList.Add($"{Hero(h)} {g.Ev(n)}：{a.Text}"); }
                    md.AppendLine($"| {h} | {a.Text}（{DependencyPrinter.Status(res.Status)}{(res.Dead.Count > 0 ? $"；Core 跑不到的來源 {string.Join("、", res.Dead.Select(p => $"E{p.Node.EventNumber}#{p.Effect.Pc}"))}" : "")}） | {g.Ev(n)} | {role} |");
                }
            }
        }
        if (rows == 0) md.AppendLine("| — | （沒有） | — | — |");
        md.AppendLine();
        Conclude(main == 0 ? $"- **無來源寶物／人物／前置**：七劇本共 {rows} 筆，全部在支線，主線閉包內 0 筆。" : $"- **無來源寶物／人物／前置**：七劇本共 {rows} 筆，主線閉包內 {main} 筆：{string.Join("；", mainList.Take(8))}{(main > 8 ? "…" : "")}。");
    }

    // 5.5
    private void AppendConflicts(StringBuilder md)
    {
        md.AppendLine("### 5.5 互相衝突／永不成立的觸發條件");
        md.AppendLine();
        md.AppendLine("同一筆觸發裡同一個布林事實同時要求 0 與 1、條件字可能值與條件池組別沒有交集、前置與禁止同一筆記錄、前置指向不存在或自己的記錄、前置事件 Core 不會播。");
        md.AppendLine();
        md.AppendLine("| 主角 | 事件 | 問題 | 主線身分 |");
        md.AppendLine("|---|---|---|---|");
        int rows = 0, main = 0;
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            foreach (EventNode n in g.Nodes)
            {
                var problems = new List<string>();
                var singles = n.TriggerRequirements.Where(r => r.Alternatives.Count == 1).Select(r => r.Alternatives[0]).ToList();
                // 同一個條件字（或同一個旗標／記錄）同時要求 0 與 1 才算衝突；254／255 這類同一事實不同語意的字不算。
                foreach (var grp in singles.Where(a => a.Fact.IsBoolean && a.RequiredBool is 0 or 1).GroupBy(a => (a.Fact, a.Condition?.Word ?? 0u)))
                {
                    if (grp.Select(a => a.RequiredBool).Distinct().Count() > 1) problems.Add($"同時要求「{grp.First().Condition?.Summary ?? grp.First().Text}」成立與不成立");
                }
                foreach (FactNeed a in n.TriggerRequirements.SelectMany(r => r.Alternatives).Where(a => a.RequiredBool == -1)) problems.Add($"永不成立：{a.Text}");
                foreach (int s in n.Trigger.Required.Intersect(n.Trigger.Forbidden)) problems.Add(g.BySeq.TryGetValue(s, out EventNode? x) ? $"前置與禁止同一筆 E{x.EventNumber}" : $"前置與禁止同一個序號 {s}（不存在；Core 視為未完成）");
                foreach (int s in n.Trigger.Required)
                {
                    if (s == n.Seq) problems.Add("前置是自己");
                    else if (!g.BySeq.TryGetValue(s, out EventNode? pre)) problems.Add($"前置序號 {s} 不存在（`EventEngine.CompletedRecord` 視為未完成 → 永不成立）");
                    else if (!pre.PlayableInCore) problems.Add($"前置 E{pre.EventNumber} Core 不會播");
                }
                if (n.Trigger.Problem != null) problems.Add($"觸發記錄解不出來：{n.Trigger.Problem}");
                if (problems.Count == 0) continue;
                rows++;
                string role = ChainRole(h, n);
                if (role != "支線") main++;
                md.AppendLine($"| {h} | {g.Ev(n)} | {string.Join("；", problems.Distinct())} | {role} |");
            }
        }
        if (rows == 0) md.AppendLine("| — | — | （沒有） | — |");
        md.AppendLine();
        Conclude($"- **衝突條件**：七劇本共 {rows} 筆觸發有衝突／永不成立的條件，其中主線閉包內 {main} 筆（見 5.5）。");
    }

    // 5.6
    private void AppendDeadEvents(StringBuilder md)
    {
        md.AppendLine("### 5.6 靜態可達性：永遠不會觸發的事件（含遞移）");
        md.AppendLine();
        md.AppendLine("事件「死」＝Core 不會播，或某條 AND 需求的所有選項都沒有來源（前置事件已死、唯一來源事件已死、沒有初值或機制）。反覆傳遞到不動點。數值條件（金錢、日期…）一律當可滿足。");
        md.AppendLine();
        md.AppendLine("| 主角 | 事件數 | Core 做不動 | 靜態死事件 | 死事件中的主線閉包成員 | 死事件清單 |");
        md.AppendLine("|---|---:|---:|---:|---|---|");
        var mainDead = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            HashSet<int> dead = _dead[h];
            var deadMain = dead.Where(s => _endingsRaw[h].All.ContainsKey(s)).Select(s => g.BySeq[s]).ToList();
            mainDead.AddRange(deadMain.Select(n => $"{Hero(h)} {g.Ev(n)}（{ChainRole(h, n).Trim('*')}）"));
            md.AppendLine($"| {Hero(h)} | {g.Nodes.Count} | {g.Nodes.Count(n => !n.PlayableInCore)} | {dead.Count} | {(deadMain.Count > 0 ? string.Join("、", deadMain.Select(n => $"E{n.EventNumber}")) : "—")} | {DependencyPrinter.Compact(dead.Select(s => g.BySeq[s].EventNumber))} |");
        }
        md.AppendLine();
        Conclude(mainDead.Count == 0 ? "- **靜態死事件**：七位主角的結局閉包裡沒有靜態死事件；Core 做不動的事件數見 5.6。" : $"- **靜態死事件**：結局閉包（排除前）裡有 {mainDead.Count} 個靜態死事件，都是某需求的備選來源（排除後仍有其他來源，否則第 1.2 節會列為無來源）：{string.Join("、", mainDead)}。");
    }

    /// <summary>靜態死事件：Core 不會播，或某條 AND 需求的所有選項都沒有來源（反覆傳遞到不動點）。</summary>
    private static HashSet<int> ComputeDead(EventGraph g)
    {
        var dead = new HashSet<int>(g.Nodes.Where(n => !n.PlayableInCore).Select(n => n.Seq));
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (EventNode n in g.Nodes)
            {
                if (dead.Contains(n.Seq)) continue;
                if (n.TriggerRequirements.Any(r => r.Alternatives.Count > 0 && !r.Alternatives.Any(a => Satisfiable(g, a, dead, 0))))
                {
                    dead.Add(n.Seq);
                    changed = true;
                }
            }
        }
        return dead;
    }

    /// <summary>一個需求選項在「dead 集合以外的事件」下有沒有可能成立。</summary>
    private static bool Satisfiable(EventGraph g, FactNeed a, HashSet<int> dead, int depth)
    {
        int? rv = a.RequiredBool;
        if (rv == -1) return false;
        if (a.Fact.Kind == FactKind.RecordDone)
        {
            if (rv != 1) return true;
            return g.BySeq.TryGetValue(a.Fact.A, out EventNode? rec) && rec.PlayableInCore && !dead.Contains(rec.Seq);
        }
        if (rv == null) return true;
        if (g.InitialValue(a.Fact) == rv) return true;
        if (g.Producers(a.Fact).Any(p => p.Value == rv && p.Live && !dead.Contains(p.Node.Seq))) return true;
        if (depth > 2) return false;
        return g.Mechanics(a.Fact, rv.Value).Any(m => m.Available && m.Needs.All(n => Satisfiable(g, n, dead, depth + 1)));
    }
}
