using System.Text;

namespace Uw4.Bot.Graph;

/// <summary>把依賴閉包印成 Markdown（報告與 deps 指令共用）。</summary>
public static class DependencyPrinter
{
    public static string Status(NeedStatus s) => s switch
    {
        NeedStatus.Initial => "開局即成立",
        NeedStatus.Produced => "有事件產生",
        NeedStatus.MechanicOnly => "只靠遊戲機制",
        NeedStatus.Prerequisite => "前置事件",
        NeedStatus.Numeric => "數值條件",
        NeedStatus.Impossible => "**永不成立**",
        _ => "**找不到來源**",
    };

    /// <summary>一個需求解析的一行說明。</summary>
    public static string Line(EventGraph g, NeedResolution r, int maxSources = 6)
    {
        var sb = new StringBuilder();
        sb.Append(r.Need.Text).Append(" ⇒ ").Append(Status(r.Status));
        if (r.RecordNode is EventNode rec && r.Required == 1)
        {
            sb.Append($"（{g.Ev(rec)} @ {rec.PlaceText}{(rec.PlayableInCore ? "" : "；**Core 不會播**")}）");
        }
        if (r.Live.Count > 0)
        {
            var parts = r.Live.Take(maxSources).Select(p => $"{g.Ev(p.Node)}#{p.Effect.Pc}{Guard(g, p)}");
            sb.Append("；事件來源：").Append(string.Join("、", parts));
            if (r.Live.Count > maxSources) sb.Append($" 等 {r.Live.Count} 處");
        }
        if (r.Dead.Count > 0) sb.Append($"；另有 {r.Dead.Count} 處 Core 跑不到的效果（{string.Join("、", r.Dead.Take(3).Select(p => $"{g.Ev(p.Node)}#{p.Effect.Pc}"))}）");
        var mech = r.Mechanics.ToList();
        if (mech.Count > 0) sb.Append("；機制：").Append(string.Join("／", mech.Select(m => (m.Available ? "" : "✗") + m.Text)));
        return sb.ToString();
    }

    private static string Guard(EventGraph g, Producer p) => g.GuardRequirementsAt(p.Node, p.Effect.Pc) is { Count: > 0 } rs ? $"（分支：{string.Join("；", rs.Select(r => r.Text))}）" : "";

    public static string Print(EventGraph g, DependencyClosure c)
    {
        var sb = new StringBuilder();
        EventNode t = c.Target;
        sb.AppendLine($"### 劇本 {g.Hero}（{GameKnowledge.HeroName(g.Hero)}）{g.Ev(t)} 反向依賴");
        sb.AppendLine();
        sb.AppendLine($"- 觸發：{t.PlaceText}；鎖定 {(t.Trigger.LockAfterRun ? "是" : "否")}；Core 會播：{(t.PlayableInCore ? "是" : "否（" + string.Join("、", t.CoreBlockers) + "）")}");
        if (c.CriticalPc is int pc) sb.AppendLine($"- 關鍵指令：#{pc}（{t.Script?.Instructions[pc].Code}）");
        sb.AppendLine($"- 閉包：可能參與 {c.All.Count} 個事件；必經 {c.Must.Count} 個事件；無來源／不可能需求 {c.Unresolved.Count} 筆");
        sb.AppendLine();
        sb.AppendLine("**目標事件的需求**");
        sb.AppendLine();
        foreach (Requirement r in c.TargetRequirements)
        {
            if (r.Alternatives.Count == 0)
            {
                sb.AppendLine($"- {r.Text}");
                continue;
            }
            if (r.Alternatives.Count == 1)
            {
                sb.AppendLine($"- {Line(g, c.Resolve(r.Alternatives[0]))}");
                continue;
            }
            sb.AppendLine($"- {r.Text}（任一）");
            foreach (FactNeed a in r.Alternatives.Take(8)) sb.AppendLine($"  - {Line(g, c.Resolve(a), 3)}");
            if (r.Alternatives.Count > 8) sb.AppendLine($"  - …共 {r.Alternatives.Count} 個選項");
        }
        sb.AppendLine();
        sb.AppendLine("**必經事件（依距離；只沿前置表與唯一來源傳遞）**");
        sb.AppendLine();
        sb.AppendLine("| 層 | 事件 | 觸發 | Core 會播 |");
        sb.AppendLine("|---:|---|---|---|");
        foreach (int seq in c.Must.OrderBy(s => c.All.TryGetValue(s, out int d) ? d : 99).ThenBy(s => s))
        {
            EventNode n = g.BySeq[seq];
            sb.AppendLine($"| {(c.All.TryGetValue(seq, out int d) ? d : -1)} | {g.Ev(n)} | {n.PlaceText} | {(n.PlayableInCore ? "是" : "**否**")} |");
        }
        sb.AppendLine();
        sb.AppendLine("**必經的事實需求**");
        sb.AppendLine();
        foreach (var (node, res) in c.MustNeeds) sb.AppendLine($"- [{g.Ev(node)}] {Line(g, res)}");
        if (c.Unresolved.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**閉包內找不到來源／永不成立的需求**");
            sb.AppendLine();
            foreach (var (node, res) in c.Unresolved.DistinctBy(u => (u.Node.Seq, u.Need.Need.Text))) sb.AppendLine($"- [{g.Ev(node)}] {Line(g, res)}");
        }
        sb.AppendLine();
        sb.AppendLine($"可能參與的事件（{c.All.Count}）：{Compact(c.All.Keys.Select(s => g.BySeq[s].EventNumber))}");
        return sb.ToString();
    }

    public static string Compact(IEnumerable<int> numbers)
    {
        var list = numbers.Distinct().OrderBy(n => n).ToList();
        if (list.Count == 0) return "（無）";
        var parts = new List<string>();
        int i = 0;
        while (i < list.Count)
        {
            int j = i;
            while (j + 1 < list.Count && list[j + 1] == list[j] + 1) j++;
            parts.Add(j > i + 1 ? $"{list[i]}–{list[j]}" : string.Join("、", list.Skip(i).Take(j - i + 1)));
            i = j + 1;
        }
        return string.Join("、", parts);
    }
}
