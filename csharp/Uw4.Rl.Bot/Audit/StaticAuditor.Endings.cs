using System.Text;
using Uw4.Bot.Graph;
using Uw4.Data;

namespace Uw4.Bot.Audit;

/// <summary>第 1 節：七位主角結局事件核對與霸者之證依賴全景。</summary>
public sealed partial class StaticAuditor
{
    private void AppendEndings(StringBuilder md)
    {
        md.AppendLine("## 1. 七位主角結局與霸者之證依賴全景");
        md.AppendLine();
        md.AppendLine("### 1.1 結局事件編號核對（EventEngine.HegemonyEndings × 資料）");
        md.AppendLine();
        md.AppendLine("`EventEngine.cs` 的 `HegemonyEndings` 以反射讀出；資料欄由事件腳本確認：結局事件要有 Core 走得到、會讓 `EndingRequested` 成立的 `6.5`（arg 0，或 arg 1 且是該主角的正式結局事件）。");
        md.AppendLine();
        md.AppendLine("| 主角 | HegemonyEndings | 觸發 | 前置 | 讓 EndingRequested 成立的 6.5 | Core 會播 | 劇本內全部 6.5 事件（arg） |");
        md.AppendLine("|---|---:|---|---|---|---|---|");
        int ok = 0;
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            EventNode end = g.ByEvent[_endingEvents[h]];
            int? pc = _endings[h].CriticalPc;
            var all65 = g.Nodes.SelectMany(n => n.Controls.Where(c => c.Code == "6.5").Select(c => (n, c))).ToList();
            string list65 = string.Join("、", all65.GroupBy(x => x.n.EventNumber).Select(gr => $"E{gr.Key}({string.Join("/", gr.Select(x => x.c.Arg & 0xFF).Distinct())})"));
            string pre = string.Join("、", end.Trigger.Required.Select(s => g.BySeq.TryGetValue(s, out EventNode? r) ? $"E{r.EventNumber}" : $"序號{s}"));
            bool good = pc != null && end.PlayableInCore;
            if (good) ok++;
            md.AppendLine($"| {Hero(h)} | {_endingEvents[h]} | {end.PlaceText} | {(pre.Length > 0 ? pre : "—")} | {(pc is int p ? $"#{p} arg {end.Script!.Instructions[p].Int("arg") & 0xFF}" : "**沒有**")} | {Yes(end.PlayableInCore)} | {list65} |");
        }
        md.AppendLine();
        Conclude($"- **結局編號**：`HegemonyEndings` = [{string.Join(", ", _endingEvents)}]，7 位中 {ok} 位的結局事件在資料裡有 Core 走得到、會觸發 `EndingRequested` 的 6.5，且 Core 判定整段做得動。");

        md.AppendLine("### 1.2 各主角結局反向依賴（必經事件、必經需求、無來源需求）");
        md.AppendLine();
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            DependencyClosure c = _endings[h];
            md.AppendLine(DependencyPrinter.Print(g, c));
            var newlyMust = c.Must.Except(_endingsRaw[h].Must).Select(s => g.BySeq[s]).ToList();
            md.AppendLine($"排除靜態死事件前：相關 {_endingsRaw[h].All.Count}、必經 {_endingsRaw[h].Must.Count}；排除的死事件中原本在閉包裡的：{Join(_endingsRaw[h].All.Keys.Where(_dead[h].Contains).Select(s => g.Ev(g.BySeq[s])))}；因排除而**新變成必經**的：{Join(newlyMust.Select(g.Ev))}。");
            md.AppendLine();
            AppendProofTable(md, h);
            int unresolved = c.Unresolved.Select(u => u.Need.Need.Text).Distinct().Count();
            Conclude($"- **{Hero(h)}** 結局 E{_endingEvents[h]}：相關事件 {c.All.Count}、必經事件 {c.Must.Count}、必經需求 {c.MustNeeds.Count} 筆；閉包內無來源／永不成立的需求 {unresolved} 筆" +
                (unresolved > 0 ? $"（{string.Join("；", c.Unresolved.Select(u => $"{g.Ev(u.Node)}：{u.Need.Need.Text}").Distinct().Take(4))}{(unresolved > 4 ? "…" : "")}）。" : "。"));
        }
    }

    /// <summary>霸者之證表：每件證的取得途徑（探索座標＋情報來源事件、直接給的事件）、地圖與原物。</summary>
    private void AppendProofTable(StringBuilder md, int h)
    {
        EventGraph g = _graphs[h];
        DependencyClosure c = _endings[h];
        World w = g.World;
        var proofs = c.All.Keys.Select(s => g.BySeq[s])
            .SelectMany(n => n.TriggerRequirements.SelectMany(r => r.Alternatives))
            .Concat(c.TargetRequirements.SelectMany(r => r.Alternatives))
            .Where(a => a.Fact.Kind == FactKind.ItemHeld && _k.ItemCategory(a.Fact.A) == 8 && a.RequiredBool == 1)
            .Select(a => a.Fact.A).Distinct().OrderBy(x => x).ToList();
        md.AppendLine($"**霸者之證（結局閉包裡要求持有的類別 8 寶物，共 {proofs.Count} 件）**");
        md.AppendLine();
        md.AppendLine("✗＝Core 走不到的效果；✗死＝該事件是靜態死事件（第 5.6 節）。");
        md.AppendLine();
        md.AppendLine("| 證 | 探索座標（開局） | 情報位元來源事件 | 該事件給的地圖／消耗的原物 | 原物來源 | 直接給證的事件 | 探索後種類 0 事件 | 判定 |");
        md.AppendLine("|---|---|---|---|---|---|---|---|");
        int bad = 0;
        foreach (int p in proofs)
        {
            Item it = w.Items[p];
            bool coords = it.PosX >= 0 && it.PosY >= 0 && (it.Flags & 2) == 0;
            var info = g.Producers(new FactKey(FactKind.ItemInfo, p)).Where(x => x.Value == 1).ToList();
            var give = g.Producers(new FactKey(FactKind.ItemHeld, p)).Where(x => x.Value == 1).ToList();
            var maps = new List<string>();
            var originals = new List<int>();
            foreach (Producer x in info)
            {
                maps.AddRange(x.Node.Effects.Where(e => e.Effect.Has(EffectTag.GiveItem) && _k.ItemCategory((int)((e.Effect.Word >> 16) & 0xFF)) == 9).Select(e => _k.ItemName((int)((e.Effect.Word >> 16) & 0xFF))));
                originals.AddRange(x.Node.TriggerRequirements.SelectMany(r => r.Alternatives)
                    .Where(a => a.Fact.Kind == FactKind.ItemHeld && a.RequiredBool == 1 && _k.ItemCategory(a.Fact.A) != 8).Select(a => a.Fact.A));
            }
            originals = originals.Distinct().ToList();
            string origSrc = string.Join("；", originals.Select(o =>
            {
                var src = g.Producers(new FactKey(FactKind.ItemHeld, o)).Where(x => x.Value == 1 && x.Live).Select(x => $"E{x.Node.EventNumber}{(_dead[h].Contains(x.Node.Seq) ? "✗死" : "")}").Distinct().ToList();
                var mech = g.Mechanics(new FactKey(FactKind.ItemHeld, o), 1).Where(m => m.Available).ToList();
                return $"{_k.ItemName(o)}←{(src.Count > 0 ? string.Join("/", src) : mech.Count > 0 ? "機制" : "**無**")}";
            }));
            var after = g.Nodes.Where(n => n.Trigger.Group == 0 && n.Trigger.TriggerParam == p).Select(n => $"E{n.EventNumber}").ToList();
            bool viaSearch = coords && info.Any(x => x.Live && !_dead[h].Contains(x.Node.Seq));
            bool viaGive = give.Any(x => x.Live && !_dead[h].Contains(x.Node.Seq));
            bool good = viaSearch || viaGive;
            if (!good) bad++;
            string verdict = good ? (viaSearch ? "可（探索）" : "可（事件直接給）") : "**無來源**";
            md.AppendLine($"| {_k.ItemName(p)} | {(coords ? $"({it.PosX},{it.PosY}) 大海域 {it.RegionIndex}" : "**無座標／已取走**")} | {Join(info.Select(x => $"{g.Ev(x.Node)}#{x.Effect.Pc}{(x.Live ? "" : "✗")}{(_dead[h].Contains(x.Node.Seq) ? "✗死" : "")}"))} | {(maps.Count > 0 ? "給 " + string.Join("、", maps.Distinct()) : "—")}{(originals.Count > 0 ? "；需 " + string.Join("＋", originals.Select(_k.ItemName)) : "")} | {(origSrc.Length > 0 ? origSrc : "—")} | {Join(give.Select(x => $"E{x.Node.EventNumber}#{x.Effect.Pc}{(x.Live ? "" : "✗")}"))} | {Join(after)} | {verdict} |");
        }
        md.AppendLine();
        if (bad > 0) Conclude($"  - ⚠ {Hero(h)}：{bad} 件霸者之證找不到 Core 走得到的取得途徑。");
    }

    private static string Join(IEnumerable<string> items)
    {
        var l = items.Distinct().ToList();
        return l.Count == 0 ? "—" : string.Join("、", l);
    }
}
