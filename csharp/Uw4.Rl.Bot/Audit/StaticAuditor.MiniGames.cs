using System.Text;
using Uw4.Bot.Graph;

namespace Uw4.Bot.Audit;

/// <summary>第 4 節：P2-1 全部 6.1 小遊戲指令的極性檢查。</summary>
public sealed partial class StaticAuditor
{
    private void AppendMiniGameAudit(StringBuilder md)
    {
        md.AppendLine("## 4. P2-1 審計：`6.1` 小遊戲極性（Core 固定 `SkipValue = 1`）");
        md.AppendLine();
        md.AppendLine("`EventEngine.Play` 的 `case \"6.1\": SkipValue = 1;`。下面用原版模型（6.1 可回 0／1）分別從兩個值往下走，比對各分支**獨有**的效果、記錄退役（0.0 改寫成 0＝這筆觸發永久退役）與第一句台詞。極性判定先比**實質推進**（取得寶物／情報、入隊、開設施、裝備、退役記錄、結局 6.5）：值 1 支有、值 0 支沒有 → 正確；反過來 → **反轉**。旗標只當次要證據——失敗支常設「失敗記號」旗標（例：57、74）後 6.2 離開、事件下次重來，表中列出這些旗標被誰讀。");
        md.AppendLine();
        md.AppendLine("| 主角 | 事件 | which | 指令 | 緊接跳轉 | 值 1（Core 走這支） | 值 0（原版輸） | 判定 | 主線身分 |");
        md.AppendLine("|---|---|---:|---|---|---|---|---|---|");
        int count = 0, correct = 0, reversed = 0, neutral = 0;
        var reversedList = new List<string>();
        var neutralList = new List<string>();
        for (int h = 0; h < 7; h++)
        {
            EventGraph g = _graphs[h];
            foreach (EventNode n in g.Nodes)
            {
                foreach (ScriptControl c in n.Controls.Where(c => c.Code == "6.1"))
                {
                    count++;
                    var br = Branches(n, c.Pc, new[] { 0, 1 });
                    Branch b0 = br[0], b1 = br[1];
                    // 實質推進：取得寶物／情報、入隊、開設施、裝備、退役記錄、結局 6.5。旗標只當次要證據（失敗支常設「失敗記號」旗標後 6.2 離開、事件可重來）。
                    int m1 = Substantial(b1), m0 = Substantial(b0);
                    var f1 = FlagsSet(b1);
                    var f0 = FlagsSet(b0);
                    string verdict;
                    if (m1 > 0 && m0 == 0) { verdict = $"正確（1＝實質推進 {m1} 項；0 支沒有）"; correct++; }
                    else if (m0 > 0 && m1 == 0) { verdict = $"**反轉**（0 支實質推進 {m0} 項、1 支沒有）"; reversed++; reversedList.Add($"{Hero(h)} {g.Ev(n)}#{c.Pc}"); }
                    else if (m0 == 0 && m1 == 0 && f0.Count == 0 && f1.Count == 0) { verdict = "兩支都沒有實質推進與旗標（只差台詞／經驗值）"; neutral++; neutralList.Add($"{Hero(h)} {g.Ev(n)}#{c.Pc}（which {c.Arg}）：兩支都沒有實質推進"); }
                    else
                    {
                        verdict = $"兩支都有推進（實質 {m1}:{m0}；旗標 1 支 {{{string.Join(",", f1)}}}、0 支 {{{string.Join(",", f0)}}}），需看台詞";
                        neutral++;
                        neutralList.Add($"{Hero(h)} {g.Ev(n)}#{c.Pc}：{verdict}");
                    }
                    string flagNote = FlagReaders(g, f0.Except(f1)) is { Length: > 0 } fr ? $"；0 支旗標被讀：{fr}" : "";
                    string Desc(Branch b) => $"{b.Jump}；獨有效果 {Effects(b.Exclusive, 4)}{(b.Retires ? "；**退役記錄**" : "")}{(b.Ends65 ? "；6.5" : "")}{(b.FirstLine.Length > 0 ? $"；「{b.FirstLine}」" : "")}";
                    md.AppendLine($"| {h} | {g.Ev(n)} | {c.Arg} | #{c.Pc}{(c.ReachableInCore ? "" : "（Core 走不到）")} | {FollowingJumps(n, c.Pc)} | {Desc(b1)} | {Desc(b0)}{flagNote} | {verdict} | {ChainRole(h, n)} |");
                }
            }
        }
        md.AppendLine();
        md.AppendLine($"合計 {count} 條 6.1：正確 {correct}、反轉 {reversed}、其他 {neutral}（兩支都沒有實質推進，或兩支都有推進須看台詞）。");
        md.AppendLine();
        Conclude($"- **6.1 極性**：資料裡共 {count} 條 6.1；判定 1＝實質推進的 {correct} 條、反轉 {reversed} 條" + (reversed > 0 ? $"（{string.Join("、", reversedList)}）" : "") +
            (neutral > 0 ? $"、其他 {neutral} 條（{string.Join("；", neutralList)}）。" : "。"));
    }

    /// <summary>分支獨有的實質推進項數（每個事實只算一次）＋退役記錄＋結局 6.5。</summary>
    private static int Substantial(Branch b)
        => b.Exclusive.SelectMany(e => e.Effect.Writes).Where(w => w.Value == 1 && w.Fact.Kind is FactKind.ItemHeld or FactKind.ItemInfo or FactKind.PersonInForce or FactKind.FacilityOpen or FactKind.PersonEquip)
            .Select(w => w.Fact).Distinct().Count() + (b.Retires ? 1 : 0) + (b.Ends65 ? 1 : 0);

    /// <summary>分支獨有設起的旗標。</summary>
    private static List<int> FlagsSet(Branch b)
        => b.Exclusive.SelectMany(e => e.Effect.Writes).Where(w => w.Value == 1 && w.Fact.Kind == FactKind.Flag).Select(w => w.Fact.A).Distinct().OrderBy(x => x).ToList();

    /// <summary>這些旗標被哪些事件讀（觸發要求已設／腳本判斷）。</summary>
    private static string FlagReaders(EventGraph g, IEnumerable<int> flags)
        => string.Join("；", flags.Select(f => (f, readers: g.Consumers(new FactKey(FactKind.Flag, f)).Select(c => $"E{c.Node.EventNumber}{(c.ScriptPc is int p ? $"#{p}" : c.Need.RequiredBool == 1 ? "(觸發要已設)" : c.Need.RequiredBool == 0 ? "(觸發要未設)" : "")}").Distinct().ToList()))
            .Where(x => x.readers.Count > 0).Select(x => $"旗標 {x.f}→{string.Join("、", x.readers.Take(5))}"));
}
