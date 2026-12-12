using System.Text;
using Uw4.Bot.Graph;

namespace Uw4.Bot.Audit;

/// <summary>第 2 節：P0-1 勢力存活／滅亡條件審計（TownShareRules.cs:378）。</summary>
public sealed partial class StaticAuditor
{
    private sealed record ForceUse(int Hero, EventNode Node, int? Pc, ConditionInfo Cond, int? Required, List<Branch>? Branches, Requirement? Req = null)
    {
        /// <summary>觸發條件是 AND 項，或 OR 子句裡全是「某勢力已滅亡」（滅哪一個都行，但總得滅一個）。腳本 4.0 一律算硬性。</summary>
        public bool Hard => Req == null || Req.Alternatives.Count == 1
            || Req.Alternatives.All(a => a.Fact.Kind == FactKind.ForceAlive && a.RequiredBool == 0);
    }

    private void AppendForceAudit(StringBuilder md)
    {
        md.AppendLine("## 2. P0-1 審計：勢力存活／滅亡條件（`TownShareRules.cs:378`）");
        md.AppendLine();
        md.AppendLine("`TownShareRules.cs:378`：本據地這一港失去全部佔有率、而全世界都沒有佔有率時「規則書【不知道】，不動」——玩家用投資把某勢力市佔擠到 0，`CapitalTownId` 不會變 98，條件類別 10 種類 0（`EventConditions.ForceCondition`：`CapitalTownId != 98`）永遠回 1。玩家海戰勝利扣市佔（`NavalBattleFlow.cs:724` → `ApplyVictorySeaInfluence`）也沒傳 `onShareLost`，同樣不滅。Core 裡會讓勢力滅亡的只有：事件效果 9 子 0（`DestroyForce`）、事件效果 8 子 0／1 解散首領艦隊且重建失敗、海戰全滅總司令艦隊且重組失敗（`HandleFleetWiped`）、電腦勢力互打失去最後一港（`LoseTownCheck`）。");
        md.AppendLine();

        var uses = new List<ForceUse>();
        for (int h = 0; h < 7; h++)
        {
            foreach (EventNode n in _graphs[h].Nodes)
            {
                foreach (Requirement r in n.TriggerRequirements)
                {
                    foreach (FactNeed a in r.Alternatives.Where(a => a.Condition?.Class == 10)) uses.Add(new ForceUse(h, n, null, a.Condition!, a.RequiredBool, null, r));
                }
                foreach (ScriptCondition sc in n.Conditions.Where(c => c.Condition?.Class == 10))
                {
                    var br = sc.Condition!.Kind == 0 && sc.Condition.IsBoolean ? Branches(n, sc.Pc, new[] { 0, 1 }) : null;
                    uses.Add(new ForceUse(h, n, sc.Pc, sc.Condition, null, br));
                }
            }
        }

        // 2.1 全部類別 10 用量
        md.AppendLine("### 2.1 條件類別 10（勢力）在七個劇本的全部用量");
        md.AppendLine();
        md.AppendLine("| 主角 | 種類 0 存在 | 1 國庫 | 2 宗主 | 3 外交 | 4 友好度 | 5 影響力 | 6／7 態勢 | 其中種類 0 在主線閉包 |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        for (int h = 0; h < 7; h++)
        {
            var hu = uses.Where(u => u.Hero == h).ToList();
            int K(int k) => hu.Count(u => u.Cond.Kind == k);
            int onChain = hu.Count(u => u.Cond.Kind == 0 && _endings[h].All.ContainsKey(u.Node.Seq));
            md.AppendLine($"| {Hero(h)} | {K(0)} | {K(1)} | {K(2)} | {K(3)} | {K(4)} | {K(5)} | {K(6) + K(7)} | {onChain} |");
        }
        md.AppendLine();

        // 2.2 種類 0 逐筆
        var exist = uses.Where(u => u.Cond.Kind == 0 && u.Cond.Fact.Kind == FactKind.ForceAlive).ToList();
        md.AppendLine($"### 2.2 種類 0（勢力存在）的用法（共 {exist.Count} 筆：觸發 {exist.Count(u => u.Pc == null)}、腳本 4.0 {exist.Count(u => u.Pc != null)}）");
        md.AppendLine();
        var destroyed = exist.Where(u => u.Pc == null && u.Required == 0).ToList();
        md.AppendLine($"**2.2a 觸發條件要求「已滅亡」（{destroyed.Count} 筆）**——「硬性」＝AND 項，或 OR 子句裡全是滅亡選項；「OR」＝同子句另有非滅亡選項。");
        md.AppendLine();
        md.AppendLine("| 主角 | 事件 | 觸發 | 勢力 | 硬性／OR（同子句其他選項） | 主線身分 |");
        md.AppendLine("|---|---|---|---|---|---|");
        foreach (ForceUse u in destroyed.OrderBy(u => u.Hero).ThenBy(u => u.Node.EventNumber))
        {
            string kind = u.Hard ? "硬性" : $"OR（{string.Join("｜", u.Req!.Alternatives.Where(a => a.Condition != u.Cond).Select(a => a.Text))}）";
            md.AppendLine($"| {u.Hero} | {_graphs[u.Hero].Ev(u.Node)} | {u.Node.PlaceText} | {_k.ForceName(u.Cond.Fact.A)} | {kind} | {ChainRole(u.Hero, u.Node)} |");
        }
        md.AppendLine();

        var scripts = exist.Where(u => u.Pc != null && u.Branches != null).ToList();
        var differing = scripts.Where(u => u.Branches!.Any(b => b.Exclusive.Count > 0 || b.Retires || b.Ends65)).ToList();
        md.AppendLine($"**2.2b 腳本 4.0 判斷勢力存在（{scripts.Count} 筆；兩支效果相同、只差台詞的 {scripts.Count - differing.Count} 筆不列）**——值 0＝已滅亡、值 1＝存在；「主線需要」＝滅亡支獨有效果寫到該主角結局閉包需要的事實。");
        md.AppendLine();
        md.AppendLine("| 主角 | 事件 | 位置 | 勢力 | 滅亡支（值 0）獨有 | 存在支（值 1）獨有 | 滅亡支主線需要？ | 主線身分 |");
        md.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (ForceUse u in differing.OrderBy(u => u.Hero).ThenBy(u => u.Node.EventNumber).ThenBy(u => u.Pc))
        {
            Branch b0 = u.Branches![0], b1 = u.Branches[1];
            string D(Branch b) => $"{b.Jump}；{Effects(b.Exclusive, 3)}{(b.Retires ? "；退役記錄" : "")}{(b.Ends65 ? "；6.5" : "")}";
            md.AppendLine($"| {u.Hero} | {_graphs[u.Hero].Ev(u.Node)} | #{u.Pc} | {_k.ForceName(u.Cond.Fact.A)} | {D(b0)} | {D(b1)} | {(NeedsDestroy(u) ? "**是**" : NeedsDestroy(u, ignoreChain: true) ? "否（獎勵）" : "否")} | {ChainRole(u.Hero, u.Node)} |");
        }
        md.AppendLine();

        var alive = exist.Where(u => u.Pc == null && u.Required == 1).ToList();
        md.AppendLine($"**2.2c 觸發條件要求「存在」（{alive.Count} 筆）——反向風險**：這些勢力若被玩家海戰打掉或被電腦勢力滅掉，事件就永遠不觸發。下表只列在主線閉包裡、而且是硬性 AND 的。");
        md.AppendLine();
        md.AppendLine("| 主角 | 要求存在的筆數 | 主線閉包內硬性 | 主線閉包內的事件（勢力） |");
        md.AppendLine("|---|---:|---:|---|");
        for (int h = 0; h < 7; h++)
        {
            var ha = alive.Where(u => u.Hero == h).ToList();
            var chain = ha.Where(u => u.Hard && _endings[h].All.ContainsKey(u.Node.Seq)).ToList();
            md.AppendLine($"| {Hero(h)} | {ha.Count} | {chain.Count} | {Join(chain.Select(u => $"E{u.Node.EventNumber}{(_endings[h].Must.Contains(u.Node.Seq) ? "★" : "")}（{_k.ForceName(u.Cond.Fact.A)}）"))} |");
        }
        md.AppendLine();
        md.AppendLine("★＝主線必經。");
        md.AppendLine();

        // 2.3 需要滅亡的勢力：誰能滅
        md.AppendLine("### 2.3 「需要某勢力滅亡」才能推進的地方：有沒有事件幫忙滅？");
        md.AppendLine();
        md.AppendLine("「需要滅亡」＝觸發條件要求已滅亡，或腳本 4.0 的滅亡分支獨有的效果寫到該主角結局閉包需要的事實（只給主線用不到的獎勵不算）。「硬性」＝AND 項或腳本判斷；「OR」＝只是 OR 子句裡的選項之一（同子句另有選項，例如「該海域影響力第一」）。");
        md.AppendLine();
        md.AppendLine("| 主角 | 勢力 | 需要它滅亡的事件（硬性／OR） | 主線身分 | 事件腳本 DestroyForce（9 子 0） | 解散首領艦隊（8 子 0／1） | 遊戲機制 | 結論 |");
        md.AppendLine("|---|---|---|---|---|---|---|---|");
        var blockedLines = new List<string>();
        var blockedMust = new List<string>();
        foreach (var grp in exist.Where(u => NeedsDestroy(u)).GroupBy(u => (u.Hero, u.Cond.Fact.A)).OrderBy(x => x.Key.Hero).ThenBy(x => x.Key.A))
        {
            int h = grp.Key.Hero, f = grp.Key.A;
            EventGraph g = _graphs[h];
            var destroy = g.Producers(new FactKey(FactKind.ForceAlive, f)).Where(p => p.Value == 0).ToList();
            int leader = g.World.Forces[f].LeaderPersonId != 236 ? g.World.Forces[f].LeaderPersonId : _k.Texts.ForceLeaderPersonIds.TryGetValue(f, out int l) ? l : 236;
            var disband = g.Nodes.SelectMany(n => n.Effects.Where(e => e.Effect.Has(EffectTag.DisbandFleet)
                && (((e.Effect.Sub & 1) == 1 && ((e.Effect.Word >> 16) & 0xFF) == f) || ((e.Effect.Sub & 1) == 0 && ((e.Effect.Word >> 16) & 0xFF) == leader)))
                .Select(e => (n, e))).ToList();
            var mech = g.Mechanics(new FactKey(FactKind.ForceAlive, f), 0);
            string users = string.Join("、", grp.Select(u => $"{g.Ev(u.Node)}{(u.Pc is int p ? $"#{p}" : "(觸發)")}{(u.Hard ? "［硬性］" : "［OR］")}").Distinct());
            string roles = string.Join("、", grp.Select(u => ChainRole(h, u.Node)).Distinct());
            bool scripted = destroy.Any(p => p.Live) || disband.Any(x => x.n.PlayableInCore && x.e.ReachableInCore);
            bool mustChain = grp.Any(u => u.Hard && _endings[h].Must.Contains(u.Node.Seq));
            bool related = grp.Any(u => u.Hard && _endings[h].All.ContainsKey(u.Node.Seq));
            bool orOnly = !grp.Any(u => u.Hard);
            bool battle = mech.Any(m => m.Available && m.Text.StartsWith("海戰"));
            string verdict = scripted ? "事件腳本可滅，不受 378 影響"
                : orOnly ? "OR 選項：同子句另有非滅亡選項（見 2.2a），不一定要滅它"
                : battle ? "**沒有事件幫忙**：只能海戰全滅其總司令艦隊（且重組失敗）或等電腦勢力把它打掉；投資擠市佔這條路被 378 擋死"
                : "**沒有任何 Core 途徑**";
            md.AppendLine($"| {h} | {_k.ForceName(f)} | {users} | {roles} | {Join(destroy.Select(p => $"{g.Ev(p.Node)}#{p.Effect.Pc}{(p.Live ? "" : "✗")}({ChainRole(h, p.Node)})"))} | {Join(disband.Select(x => $"E{x.n.EventNumber}#{x.e.Pc}{(x.n.PlayableInCore && x.e.ReachableInCore ? "" : "✗")}"))} | {MechShort(g, f)} | {verdict} |");
            if (!scripted && mustChain)
            {
                var hits = grp.Where(u => u.Hard && _endings[h].Must.Contains(u.Node.Seq)).Select(u => u.Node).DistinctBy(n => n.Seq).ToList();
                string why = hits.Any(n => !_endingsRaw[h].Must.Contains(n.Seq)) ? "；原本只是備選路線，因另一條路線的事件靜態已死（第 3 節招牌鎖死）被排除後才變成必經" : "";
                blockedMust.Add($"{Hero(h)}：{_k.ForceName(f)}（{string.Join("、", hits.Select(n => g.Ev(n)))}{why}）");
            }
            else if (!scripted && related) blockedLines.Add($"{Hero(h)}：{_k.ForceName(f)}（{string.Join("、", grp.Where(u => u.Hard && _endings[h].All.ContainsKey(u.Node.Seq)).Select(u => $"E{u.Node.EventNumber}").Distinct())}）");
        }
        md.AppendLine();
        if (blockedMust.Count == 0 && blockedLines.Count == 0)
            Conclude("- **P0-1**：七位主角的正式結局閉包裡，沒有任何「硬性需要某勢力滅亡、但沒有事件腳本幫忙滅」的條件；`TownShareRules.cs:378` 不會擋死任何主角的主線（詳見第 2.3 節，支線另列）。");
        else
        {
            Conclude($"- **P0-1**：結局**必經**鏈上硬性需要勢力滅亡、且沒有事件腳本幫忙滅的有 {blockedMust.Count} 處：{(blockedMust.Count > 0 ? string.Join("；", blockedMust) : "無")}。這些在 Core 只能靠「海戰全滅該勢力總司令艦隊且重組失敗」或電腦勢力互打；玩家用投資把市佔擠到 0 的路被 `TownShareRules.cs:378` 擋死。");
            Conclude($"  - 結局閉包內「相關但非必經」（同一需求還有別的來源事件）的同類硬性需求 {blockedLines.Count} 處：{(blockedLines.Count > 0 ? string.Join("；", blockedLines) : "無")}。");
        }
        var allNeeds = exist.Where(u => NeedsDestroy(u)).ToList();
        int sideNeeds = allNeeds.Count(u => !InChain(u.Hero, u.Node));
        int rewards = exist.Count(u => u.Pc != null && NeedsDestroy(u, ignoreChain: true) && !NeedsDestroy(u));
        Conclude($"  - 全部「需要滅亡」的條件 {allNeeds.Count} 處（觸發 {allNeeds.Count(u => u.Pc == null)}、腳本 {allNeeds.Count(u => u.Pc != null)}），其中不在任何主線閉包的支線 {sideNeeds} 處；另有 {rewards} 處腳本判斷的滅亡支只給主線用不到的東西（獎勵／台詞），不算需求（見 2.2、2.3）。");
    }

    /// <summary>
    /// 這個條件是不是「需要該勢力滅亡」：觸發要求已滅亡；或腳本 4.0 的滅亡支獨有效果寫到該主角結局閉包需要的事實（或就是結局的 6.5）。
    /// ignoreChain＝只看滅亡支有沒有推進，不管主線用不用得到（用來數「只是獎勵」的分支）。
    /// </summary>
    private bool NeedsDestroy(ForceUse u, bool ignoreChain = false)
    {
        if (u.Pc == null) return u.Required == 0;
        if (u.Branches == null) return false;
        Branch b0 = u.Branches[0];
        if (ignoreChain) return b0.Exclusive.Any(Positive) || b0.Retires || b0.Ends65;
        var needed = _endings[u.Hero].NeededFacts;
        return b0.Exclusive.Any(e => e.Effect.Writes.Any(w => needed.Contains((w.Fact, w.Value))))
            || (b0.Ends65 && u.Node.EventNumber == _endingEvents[u.Hero]);
    }

    /// <summary>遊戲機制欄的短寫：海戰擊滅總司令艦隊／電腦互打／✗投資（全文見本節開頭）。</summary>
    private string MechShort(EventGraph g, int f)
    {
        var w = g.World;
        int leader = w.Forces[f].LeaderPersonId != 236 ? w.Forces[f].LeaderPersonId : _k.Texts.ForceLeaderPersonIds.TryGetValue(f, out int l) ? l : 236;
        int fleet = Array.FindIndex(w.Fleets, x => x.CommanderPersonId == leader && leader != 236);
        string battle = fleet >= 0 ? $"海戰全滅總司令 {_k.PersonName(leader)} 的艦隊 {fleet}（且重組失敗）" : "✗海戰（開局找不到總司令艦隊）";
        return $"{battle}／電腦互打／✗投資擠市佔（378）";
    }
}
