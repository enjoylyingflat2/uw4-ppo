using System.Text;
using Uw4.Bot.Graph;
using Uw4.Data;

namespace Uw4.Bot.Audit;

/// <summary>第 3 節：P0-2 保護港／新興港 86～96 設施解鎖審計（TownEconomyRules.cs:551）。</summary>
public sealed partial class StaticAuditor
{
    private const int FirstProtected = 86;
    private const int LastProtected = 96;

    private void AppendFacilityAudit(StringBuilder md)
    {
        md.AppendLine("## 3. P0-2 審計：保護港／新興港 86～96 的設施招牌（`TownEconomyRules.cs:551`）");
        md.AppendLine();
        md.AppendLine("`TownEconomyRules.cs:551`：「劇本保護港的設施解鎖（FacilityBitmask）第 2 批…不做」——Core 裡 `Towns[t].FacilityBitmask` 只有事件效果 10 子 2（`EventWorldEffects.TownEffect`）會改。進設施掃描（種類 7）必須先點得到招牌（`TownFlow` 只接受該港 `FacilityBitmask` 有開的設施；`GameSession.EventsBehindClosedSigns` 就是在抓這種事件）。");
        md.AppendLine();
        md.AppendLine("### 3.1 86～96 號港的初始設施位元");
        md.AppendLine();
        md.AppendLine("`town_statics.json` 的 `facility_bitmask` 與各主角實際開局世界（`saves/newgame_N.json`，遊戲開新局用這份）對照；設施位元：" + string.Join("、", Enumerable.Range(0, 12).Select(GameKnowledge.FacilityName)) + "。");
        md.AppendLine();
        md.AppendLine("| 港 | town_statics | " + string.Join(" | ", Enumerable.Range(0, 7).Select(h => $"開局 {h}")) + " |");
        md.AppendLine("|---|---|" + string.Concat(Enumerable.Repeat("---|", 7)));
        for (int t = FirstProtected; t <= LastProtected; t++)
        {
            uint st = _staticFacilityBits[t];
            var cells = Enumerable.Range(0, 7).Select(h =>
            {
                uint b = _graphs[h].World.Towns[t].FacilityBitmask;
                return b == st ? $"{b}" : $"**{b}**（{Bits(b)}）";
            });
            md.AppendLine($"| {_k.TownName(t)} | {st}（{Bits(st)}） | {string.Join(" | ", cells)} |");
        }
        md.AppendLine();
        var diffs = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            var towns = Enumerable.Range(0, Math.Min(97, _staticFacilityBits.Length)).Where(t => _graphs[h].World.Towns[t].FacilityBitmask != _staticFacilityBits[t]).ToList();
            if (towns.Count > 0) diffs.Add($"主角 {h}：{towns.Count} 港（含 86～96 的 {string.Join("、", towns.Where(t => t >= FirstProtected).Select(t => t.ToString()))}）");
        }
        md.AppendLine(diffs.Count == 0 ? "七位主角的開局設施位元都和 town_statics.json 相同。" : "開局世界與 town_statics.json 不同的主角：" + string.Join("；", diffs) + "。以下判定一律用**該主角的開局世界**。");
        md.AppendLine();

        md.AppendLine("### 3.2 觸發地點落在 86～96 號港的事件（全部掃描種類）");
        md.AppendLine();
        md.AppendLine("種類 4／5／6（入港、城鎮、出港）不經招牌（只計數）；下表只列種類 7（進設施）而且 86～96 的候選港裡至少有一港招牌開局關著的。候選城鎮含 86～96 以外的港時，只要任一候選港開著就不算鎖死。「開啟該設施的事件」本身能不能觸發，見它在第 1.2 節或 deps 指令的依賴。");
        md.AppendLine();
        md.AppendLine("| 主角 | 事件 | 觸發 | 設施 | 86～96 候選港開局狀態 | 開啟該設施的事件（10 子 2） | 判定 | 主線身分 |");
        md.AppendLine("|---|---|---|---|---|---|---|---|");
        int total = 0, closedFix = 0, locked = 0;
        var noSign = new int[7];
        var openSign = new int[7];
        var lockedMain = new List<string>();
        var lockedSide = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            foreach (EventNode n in g.Nodes)
            {
                IReadOnlyList<int>? cands = EventGraphBuilder.CandidateTowns(n.Trigger, g.World);
                if (cands == null || !cands.Any(t => t is >= FirstProtected and <= LastProtected)) continue;
                total++;
                if (n.Trigger.Group != 7)
                {
                    noSign[h]++;
                    continue;
                }
                int fac = n.Trigger.FacilityCode;
                var states = new List<string>();
                var openers = new List<string>();
                bool anyOpen = false, anyOpenable = false, anyOpenableOnlyDead = false;
                foreach (int t in cands)
                {
                    var key = new FactKey(FactKind.FacilityOpen, t, fac);
                    bool open = g.InitialValue(key) == 1;
                    var prods = g.Producers(key).Where(p => p.Value == 1).ToList();
                    if (open) anyOpen = true;
                    else if (prods.Any(p => p.Live)) anyOpenable = true;
                    else if (prods.Count > 0) anyOpenableOnlyDead = true;
                    if (t is >= FirstProtected and <= LastProtected)
                    {
                        states.Add($"{_k.TownName(t)}：{(open ? "開" : "**關**")}");
                        openers.AddRange(prods.Select(p => $"{g.Ev(p.Node)}#{p.Effect.Pc}{(p.Live ? "" : "✗")}（{ChainRole(h, p.Node)}）"));
                    }
                }
                if (!cands.Any(t => t is >= FirstProtected and <= LastProtected && g.InitialValue(new FactKey(FactKind.FacilityOpen, t, fac)) != 1))
                {
                    openSign[h]++;
                    continue;
                }
                string outside = cands.Count(t => t is < FirstProtected or > LastProtected) is int o && o > 0 ? $"；另有 {o} 個 86～96 以外的候選港{(cands.Any(t => t is < FirstProtected or > LastProtected && g.InitialValue(new FactKey(FactKind.FacilityOpen, t, fac)) == 1) ? "（有開著的）" : "")}" : "";
                string verdict;
                if (anyOpen) verdict = "86～96 外的候選港開著，可在那裡觸發";
                else if (anyOpenable)
                {
                    verdict = "初始關閉，劇本有事件先開";
                    closedFix++;
                }
                else
                {
                    verdict = anyOpenableOnlyDead ? "**永遠鎖住**（開啟效果 Core 跑不到）" : "**永遠鎖住**（沒有任何事件開這個設施）";
                    locked++;
                    string item = $"{Hero(h)} {g.Ev(n)}（{n.PlaceText}）";
                    if (InChain(h, n)) lockedMain.Add(item + $"［{ChainRole(h, n)}］");
                    else lockedSide.Add(item);
                }
                md.AppendLine($"| {h} | {g.Ev(n)} | {n.PlaceText} | {GameKnowledge.FacilityName(fac)} | {string.Join("、", states)}{outside} | {Join(openers)} | {verdict} | {ChainRole(h, n)} |");
            }
        }
        md.AppendLine();
        md.AppendLine($"合計：觸發地點含 86～96 的事件 {total} 筆（其中不經招牌的種類 4／5／6：{string.Join("、", Enumerable.Range(0, 7).Select(h => $"主角 {h} {noSign[h]}"))}，不受影響、上表不列；種類 7 而 86～96 的候選港招牌開局都開著的：{string.Join("、", Enumerable.Range(0, 7).Select(h => $"主角 {h} {openSign[h]}"))}，上表不列）；種類 7 初始關閉但劇本會先開的 {closedFix} 筆、永遠鎖住的 {locked} 筆。");
        md.AppendLine();
        Conclude(lockedMain.Count == 0
            ? $"- **P0-2**：86～96 號港的事件 {total} 筆；初始招牌關著的都有劇本事件先開（{closedFix} 筆），主線閉包裡沒有永遠鎖在關閉招牌後的事件。" + (lockedSide.Count > 0 ? $"支線永遠鎖住 {lockedSide.Count} 筆：{string.Join("；", lockedSide)}。" : "")
            : $"- **P0-2**：結局閉包（含備選路線）裡有 {lockedMain.Count} 筆事件永遠鎖在關閉招牌後：{string.Join("；", lockedMain)}；支線 {lockedSide.Count} 筆。排除這些死事件後：{AfterPruning()}");

        AppendAllClosedSigns(md);
    }

    /// <summary>3.3：全部 97 港的種類 7 事件中，所有候選港招牌開局都關、而且沒有任何事件會開的（P0-2 的全圖版）。</summary>
    private void AppendAllClosedSigns(StringBuilder md)
    {
        md.AppendLine("### 3.3 全圖補充：任何港口的種類 7 事件被開局關閉的招牌擋住");
        md.AppendLine();
        md.AppendLine("不限 86～96：候選港的招牌開局全關。列出劇本有沒有事件先開。");
        md.AppendLine();
        md.AppendLine("| 主角 | 事件 | 觸發 | 開啟該設施的事件 | 判定 | 主線身分 |");
        md.AppendLine("|---|---|---|---|---|---|");
        int locked = 0;
        var lockedMain = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            foreach (EventNode n in g.Nodes.Where(n => n.Trigger.Group == 7))
            {
                IReadOnlyList<int>? cands = EventGraphBuilder.CandidateTowns(n.Trigger, g.World);
                if (cands == null || cands.Count == 0) continue;
                int fac = n.Trigger.FacilityCode;
                if (cands.Any(t => g.InitialValue(new FactKey(FactKind.FacilityOpen, t, fac)) == 1)) continue;
                var prods = cands.SelectMany(t => g.Producers(new FactKey(FactKind.FacilityOpen, t, fac)).Where(p => p.Value == 1)).ToList();
                bool fixable = prods.Any(p => p.Live);
                if (!fixable)
                {
                    locked++;
                    if (InChain(h, n)) lockedMain.Add($"{Hero(h)} {g.Ev(n)}");
                }
                md.AppendLine($"| {h} | {g.Ev(n)} | {n.PlaceText} | {Join(prods.Select(p => $"{g.Ev(p.Node)}#{p.Effect.Pc}{(p.Live ? "" : "✗")}（{ChainRole(h, p.Node)}）"))} | {(fixable ? "劇本會先開" : "**永遠鎖住**")} | {ChainRole(h, n)} |");
            }
        }
        md.AppendLine();
        Conclude($"  - 全圖：種類 7 事件的候選港招牌開局全關、且沒有事件會開的共 {locked} 筆" + (lockedMain.Count > 0 ? $"，其中在主線閉包：{string.Join("、", lockedMain)}。" : "，都不在主線閉包。"));
    }

    private static string Bits(uint mask)
    {
        var names = Enumerable.Range(0, 12).Where(b => (mask & (1u << b)) != 0).Select(b => Uw4.Core.Flow.GameSession.FacilityName(b));
        return string.Join("＋", names);
    }

    /// <summary>各主角排除靜態死事件後：還有沒有無來源需求、哪些事件新變成必經。</summary>
    private string AfterPruning()
    {
        var parts = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            var newly = _endings[h].Must.Except(_endingsRaw[h].Must).Select(s => _graphs[h].BySeq[s]).ToList();
            bool hadDead = _endingsRaw[h].All.Keys.Any(_dead[h].Contains);
            if (!hadDead) continue;
            int unresolved = _endings[h].Unresolved.Count;
            parts.Add($"{Hero(h)} {(unresolved == 0 ? "仍有路走（閉包內無來源需求 0）" : $"**有 {unresolved} 筆需求無來源**")}，新變成必經：{Join(newly.Select(n => _graphs[h].Ev(n)))}");
        }
        return parts.Count == 0 ? "沒有主角受影響。" : string.Join("；", parts) + "。";
    }
}
