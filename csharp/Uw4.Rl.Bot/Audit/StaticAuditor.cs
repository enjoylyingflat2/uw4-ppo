using System.Text;
using System.Text.Json;
using Uw4.Bot.Graph;
using Uw4.Core.Events;

namespace Uw4.Bot.Audit;

/// <summary>
/// Phase 0 靜態審計：建出七位主角的事件依賴圖，回答五件事（結局依賴、P0-1 勢力滅亡、P0-2 保護港設施、P2-1 6.1 極性、其他雷區），
/// 產出 Markdown 報告。所有數字都由程式從資料與 Core 的語意算出；人寫的只有說明文字與「Core 原始碼位置」引用。
/// </summary>
public sealed partial class StaticAuditor
{
    private readonly GameKnowledge _k;
    private readonly EventGraph[] _graphs = new EventGraph[7];
    private readonly DependencyClosure[] _endings = new DependencyClosure[7];
    private readonly DependencyClosure[] _endingsRaw = new DependencyClosure[7];
    private readonly HashSet<int>[] _dead = new HashSet<int>[7];
    private readonly int[] _endingEvents;
    private readonly uint[] _staticFacilityBits;

    public StaticAuditor(GameKnowledge k)
    {
        _k = k;
        _endingEvents = CoreBridge.HegemonyEndings();
        for (int h = 0; h < 7; h++)
        {
            _graphs[h] = EventGraphBuilder.Build(k, h);
            EventNode end = _graphs[h].ByEvent[_endingEvents[h]];
            // 先算靜態死事件（第 5.6 節），再把它們排除後算結局閉包：被鎖死的備選路線不能再當來源，剩下的路線才會正確成為必經。
            _dead[h] = ComputeDead(_graphs[h]);
            _endingsRaw[h] = DependencyClosure.Compute(_graphs[h], end, EndingPc(end, h));
            _endings[h] = DependencyClosure.Compute(_graphs[h], end, EndingPc(end, h), _dead[h]);
        }
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(k.DataDir, "town_statics.json")));
        _staticFacilityBits = doc.RootElement.EnumerateArray().Select(e => e.GetProperty("facility_bitmask").GetUInt32()).ToArray();
    }

    /// <summary>主控台摘要（audit 指令印出）。</summary>
    public List<string> Summary { get; } = new();

    /// <summary>結局事件裡讓 EndingRequested 成立的 6.5（arg 0，或 arg 1 且就是正式結局事件；EventEngine.Play case "6.5"）中第一個 Core 走得到的。</summary>
    private int? EndingPc(EventNode end, int hero)
        => end.Controls.Where(c => c.Code == "6.5" && c.ReachableInCore && ((c.Arg & 0xFF) == 0 || ((c.Arg & 0xFF) == 1 && end.EventNumber == _endingEvents[hero])))
            .Select(c => (int?)c.Pc).FirstOrDefault();

    /// <summary>事件在第 h 位主角結局閉包裡的身分：必經／相關／無關。</summary>
    private string ChainRole(int h, EventNode n)
        => _endings[h].Must.Contains(n.Seq) ? "**主線必經**"
            : _endings[h].All.ContainsKey(n.Seq) ? "主線相關"
            : _endingsRaw[h].All.ContainsKey(n.Seq) ? "主線備選（靜態已死）"
            : "支線";

    /// <summary>在結局閉包裡（含排除前的備選路線）。</summary>
    private bool InChain(int h, EventNode n) => _endingsRaw[h].All.ContainsKey(n.Seq);

    public string Run()
    {
        var md = new StringBuilder();
        md.AppendLine("# Phase 0 靜態事件依賴圖審計報告（七位主角主線卡點）");
        md.AppendLine();
        md.AppendLine($"> 由 `dotnet run --project src/Uw4.Bot -- audit` 產生（{DateTime.Now:yyyy-MM-dd HH:mm}）。本檔所有數字、事件編號、清單都是程式從 `data/event_all_*`、`saves/newgame_N.json`、`data/town_statics.json` 與 `Uw4.Core` 的事件語意算出來的；改資料或改 Core 後重跑即可更新。");
        md.AppendLine();
        AppendMethod(md);
        var body = new StringBuilder();
        AppendEndings(body);
        AppendForceAudit(body);
        AppendFacilityAudit(body);
        AppendMiniGameAudit(body);
        AppendHygiene(body);
        md.AppendLine("## 0. 結論摘要");
        md.AppendLine();
        foreach (string line in _conclusions) md.AppendLine(line);
        md.AppendLine();
        md.Append(body);
        Summary.AddRange(_conclusions);
        return md.ToString();
    }

    private readonly List<string> _conclusions = new();

    private void Conclude(string line) => _conclusions.Add(line);

    private void AppendMethod(StringBuilder md)
    {
        md.AppendLine("<details><summary>分析方法與語意來源（展開）</summary>");
        md.AppendLine();
        md.AppendLine("- **觸發記錄**：用 `EventLibrary.Load(data)` 讀事件庫，經反射取 Core 內部已解碼的 `EventTriggerRecord`／`TriggerSpec`（`CoreBridge`）；不另寫解碼器，所以與 Core 的掃描檢查（`EventEngine.Check`）同一份欄位：地點、前置／禁止表、日期、遭遇結果、城鎮集合、旗標集合、條件池 c0..c5 與 OR 子句。");
        md.AppendLine("- **條件字／效果字**：`ConditionDecoder`、`EffectDecoder` 逐類別照 `EventConditions*.cs`、`EventWorldEffects*.cs` 拆欄位；每個條件字算出 Core `Evaluate` 可能回的值（固定回 1 的字＝{1}），需求的「必須值」＝可能值 ∩ 條件池組別允許集合。");
        md.AppendLine("- **腳本控制流**：`ScriptFlow` 以（指令序號, SkipValue）為狀態，照 `EventEngine.Play` 的跳轉語意（開頭 SkipValue＝0；0.2／0.3／0.4 在 0／1／2 時跳；4.0、4.1、1.x、6.1 產生新值；0.0、6.5 結束）。分 Core 模型（6.1 固定回 1）與原版模型（6.1 回 0／1）。用交集資料流算「走到某指令必經的分支決定」。");
        md.AppendLine("- **Core 做不做得動**：直接呼叫 `EventCoverage.Compute`（和遊戲執行期 `EventSupport.WhyUnsupported` 同一份規則）。效果字支援表經反射呼叫 `EventWorldEffects.Supports`。");
        md.AppendLine("- **開局初值**：`WorldStore.Load(saves/newgame_N.json)`（遊戲開新局、測試、Playtest 用的同一份世界）。布林事實（旗標、寶物位元、人物勢力、勢力存在、設施位元、遺跡…）的初值照 Core 條件函式的寫法算。");
        md.AppendLine("- **遊戲機制來源**：只列在 Core 原始碼查得到寫入點的途徑——海上探索取寶（`SeaSearchRules.ClaimTreasure`，要情報位元＋座標）、公會購買（`InnGuildRules.GuildBuyItem`）、酒館傳聞設情報位元（`TavernCargoRules`）、遺跡探索、勢力解散（`NpcFleetRules.HandleFleetWiped`／`LoseTownCheck` → `DissolveForce`）。旗標、人物入隊、設施位元在 Core 裡**只有事件腳本會寫**（另：寶物 0..19 取得時設旗標 29）。");
        md.AppendLine("- **反向追溯**：`DependencyClosure` 從目標事件（與它讓 `EndingRequested` 成立的 6.5 指令）出發，沿「需求 → 產生該值的事件效果（含該效果在腳本內的必經分支）／遊戲機制 → 該事件的觸發需求」展開。**必經**只沿前置表與「唯一來源」傳遞，所以是保守的下界；**相關**是所有可能參與的事件。數值條件（金錢、日期、佔有率…）只列不追，暫存槽例外。");
        md.AppendLine("- **靜態死事件排除**：先用不動點算出「永遠不會觸發」的事件（Core 不播、或某條 AND 需求所有選項都沒有來源，含遞移；第 5.6 節），算結局閉包時把它們排除，不能當前置也不能當來源。這樣「兩條路有一條被鎖死」時，另一條會正確變成必經（第 1.2 節同時列出排除前後的必經數）。");
        md.AppendLine("- **主線身分**：本報告的「主線必經／主線相關／支線」一律指「在該主角正式結局事件的反向閉包（已排除靜態死事件）裡是必經／相關／不在裡面」。");
        md.AppendLine();
        md.AppendLine("</details>");
        md.AppendLine();
    }

    // ───────────────────────── 共用小工具 ─────────────────────────

    /// <summary>一個分支決定（4.0／6.1 在 pc 產生 value）之後各值走到的指令集合，與只有那一支會做的效果。</summary>
    private sealed record Branch(int Value, HashSet<int> Pcs, List<ScriptEffect> Exclusive, bool Retires, bool Ends65, string FirstLine, string Jump);

    private List<Branch> Branches(EventNode n, int pc, IReadOnlyList<int> values)
    {
        ScriptFlow flow = n.OriginalFlow!;
        var sets = values.ToDictionary(v => v, v => flow.ReachableFrom(pc + 1, v));
        var list = new List<Branch>();
        foreach (int v in values)
        {
            var others = new HashSet<int>(values.Where(o => o != v).SelectMany(o => sets[o]));
            var mine = sets[v];
            var exclusive = n.Effects.Where(e => mine.Contains(e.Pc) && !others.Contains(e.Pc)).ToList();
            bool retires = n.Controls.Any(c => c.Code == "0.0" && c.Arg == 0 && mine.Contains(c.Pc) && !others.Contains(c.Pc));
            bool ends = n.Controls.Any(c => c.Code == "6.5" && mine.Contains(c.Pc) && !others.Contains(c.Pc));
            string first = "";
            foreach (int p in mine.Where(p => !others.Contains(p)).OrderBy(p => p))
            {
                var ins = n.Script!.Instructions[p];
                if (ins.Code != "2.0") continue;
                first = Short(_k.Hero(n.Hero).Text(ins.Str("text") ?? ""), 30);
                break;
            }
            list.Add(new Branch(v, mine, exclusive, retires, ends, first, JumpTarget(n, pc, v)));
        }
        return list;
    }

    /// <summary>決定之後緊接的 0.x 跳轉：值 v 會去哪一條指令。</summary>
    private static string JumpTarget(EventNode n, int pc, int v)
    {
        var code = n.Script!.Instructions;
        for (int i = pc + 1; i < code.Count; i++)
        {
            string c = code[i].Code;
            if (c is "0.2" or "0.3" or "0.4")
            {
                int want = c == "0.2" ? 0 : c == "0.3" ? 1 : 2;
                if (want == v) return $"{c}→#{code[i].Int("to_index")}";
                continue;
            }
            if (c == "0.1") return $"0.1→#{code[i].Int("to_index")}";
            return $"往下 #{i}";
        }
        return "離開事件";
    }

    /// <summary>決定之後緊接的條件跳轉序列（文字）。</summary>
    private static string FollowingJumps(EventNode n, int pc)
    {
        var code = n.Script!.Instructions;
        var parts = new List<string>();
        for (int i = pc + 1; i < code.Count && i <= pc + 4; i++)
        {
            string c = code[i].Code;
            if (c is "0.1" or "0.2" or "0.3" or "0.4") parts.Add($"{c}→#{code[i].Int("to_index")}");
            else break;
        }
        return parts.Count == 0 ? "（無，直接往下）" : string.Join(" ", parts);
    }

    /// <summary>效果是不是「推進」：設旗標、給寶物／情報、入隊、開設施。</summary>
    private static bool Positive(ScriptEffect e) => e.Effect.Writes.Any(w => w.Value == 1 && w.Fact.Kind is FactKind.Flag or FactKind.ItemHeld or FactKind.ItemInfo or FactKind.PersonInForce or FactKind.FacilityOpen or FactKind.PersonEquip);

    private static string Short(string s, int n)
    {
        s = s.Replace("\r", "").Replace("\n", " ").Replace("|", "／").Trim();
        return s.Length > n ? s[..n] + "…" : s;
    }

    private static string Effects(IEnumerable<ScriptEffect> list, int max = 6)
    {
        var l = list.ToList();
        if (l.Count == 0) return "—";
        string s = string.Join("；", l.Take(max).Select(e => $"#{e.Pc} {e.Effect.Summary}"));
        return l.Count > max ? s + $"；…共 {l.Count} 條" : s;
    }

    private string Hero(int h) => $"{h} {GameKnowledge.HeroName(h)}";

    private static string Yes(bool b) => b ? "是" : "否";
}
