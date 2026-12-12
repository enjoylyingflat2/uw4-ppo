using Uw4.Core.Events;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Graph;

/// <summary>
/// 從 Core 的事件庫建出一位主角的事件依賴圖：觸發記錄（CoreBridge 取 Core 已解碼的 TriggerSpec）、
/// 腳本控制流（ScriptFlow）、條件與效果（ConditionDecoder／EffectDecoder）、Core 做不做得動（EventCoverage.Compute）。
/// </summary>
public static class EventGraphBuilder
{
    public static EventGraph Build(GameKnowledge k, int hero)
    {
        HeroEventData data = k.Hero(hero);
        IReadOnlyList<RawTrigger> raws = CoreBridge.Records(data);
        IReadOnlyList<EventCoverage.EventStatus> coverage = EventCoverage.Compute(k.Library, hero);
        if (coverage.Count != raws.Count) throw new InvalidOperationException("EventCoverage 與觸發記錄筆數不同");

        var condCache = new Dictionary<uint, ConditionInfo>();
        ConditionInfo Cond(uint w)
        {
            if (!condCache.TryGetValue(w, out ConditionInfo? c)) condCache[w] = c = ConditionDecoder.Decode(w, k);
            return c;
        }

        World world = k.NewGame(hero);
        var nodes = new List<EventNode>();
        for (int i = 0; i < raws.Count; i++)
        {
            RawTrigger raw = raws[i];
            if (coverage[i].EventNumber != raw.EventNumber) throw new InvalidOperationException($"EventCoverage 第 {i} 筆事件編號不同");
            EventScript? script = raw.EventNumber == 0 ? null : data.Script(raw.EventNumber);
            ScriptFlow? core = script == null ? null : new ScriptFlow(script, w => Cond(w).PossibleValues, MiniGameModel.CoreAlwaysOne);
            ScriptFlow? orig = script == null ? null : new ScriptFlow(script, w => Cond(w).PossibleValues, MiniGameModel.Original);

            var effects = new List<ScriptEffect>();
            var conditions = new List<ScriptCondition>();
            var controls = new List<ScriptControl>();
            string label = "";
            if (script != null)
            {
                foreach (EventInstruction ins in script.Instructions)
                {
                    int pc = ins.Index;
                    bool rc = core!.Reachable(pc);
                    switch (ins.Code)
                    {
                        case "5.0":
                            effects.Add(new ScriptEffect(pc, EffectDecoder.Decode((uint)ins.Long("word"), hero, k), rc, orig!.Reachable(pc), core.NecessaryDecisions(pc)));
                            break;
                        case "4.0":
                            conditions.Add(new ScriptCondition(pc, ins.Code, Cond((uint)ins.Long("word")), null, rc));
                            break;
                        case "4.1":
                            conditions.Add(new ScriptCondition(pc, ins.Code, null, ins.Int("flag_id"), rc));
                            break;
                        case "6.1":
                            controls.Add(new ScriptControl(pc, ins.Code, ins.Int("which"), rc, $"6.1 小遊戲 which={ins.Int("which")}"));
                            break;
                        case "6.2" or "6.3" or "6.4" or "6.5" or "6.6":
                            controls.Add(new ScriptControl(pc, ins.Code, ins.Int("arg"), rc, ControlText(ins, k)));
                            break;
                        case "0.0" when ins.Str("op") == "jump":
                            controls.Add(new ScriptControl(pc, "0.0", ins.Int("to_index") & 0x7FFF, rc, $"0.0 結束並改寫記錄事件編號為 {ins.Int("to_index") & 0x7FFF}（0＝退役鎖定）"));
                            break;
                        case "2.0" when label.Length == 0:
                            label = Shorten(data.Text(ins.Str("text") ?? ""));
                            break;
                    }
                }
            }

            nodes.Add(new EventNode
            {
                Hero = hero,
                Trigger = raw,
                Script = script,
                CoreFlow = core,
                OriginalFlow = orig,
                TriggerRequirements = TriggerRequirements(raw, data.Pool, Cond, raws, world, k),
                Effects = effects,
                Conditions = conditions,
                Controls = controls,
                CoreBlockers = coverage[i].AllBlockers,
                PlaceText = PlaceText(raw, world, k),
                Label = label,
            });
        }
        return new EventGraph(k, hero, nodes, Cond);
    }

    private static string Shorten(string s)
    {
        s = s.Replace("\r", "").Replace("\n", " ").Replace("|", "／").Trim();
        return s.Length > 22 ? s[..22] + "…" : s;
    }

    private static string ControlText(EventInstruction ins, GameKnowledge k)
    {
        int arg = ins.Int("arg");
        return ins.Code switch
        {
            "6.2" => (arg & 0x80) != 0 ? $"6.2 切到設施 {GameKnowledge.FacilityName(arg & 0x7F)}" : "6.2 場景切換",
            "6.3" => $"6.3 傳送 {k.PersonName(arg & 0xFF)} 的艦隊",
            "6.4" => $"6.4 與 {k.PersonName(arg & 0xFF)} 的艦隊開戰",
            "6.5" => (arg & 0xFF) switch { 0 => "6.5 狀態 4（離場／結局）", 1 => "6.5 狀態 3（停掃描）", _ => $"6.5 狀態 0（arg {arg}）" },
            "6.6" => $"6.6 特殊敵艦隊 種類 {arg & 0x7F}",
            _ => ins.Code,
        };
    }

    /// <summary>觸發的候選城鎮（種類 4..7；null＝任一城鎮）。</summary>
    public static IReadOnlyList<int>? CandidateTowns(RawTrigger t, World w)
    {
        if (t.Group is < 4 or > 7) return Array.Empty<int>();
        int n = Math.Min(97, w.TownStatics.Length);
        return t.SubCondType switch
        {
            0 when t.TriggerParam == 255 => null,
            0 => new[] { t.TriggerParam },
            1 => Enumerable.Range(0, n).Where(x => w.TownStatics[x].SeaAreaId == t.TriggerParam).ToArray(),
            2 => Enumerable.Range(0, n).Where(x => TownQueries.RegionOf(w, x) == t.TriggerParam).ToArray(),
            _ => Enumerable.Range(0, Math.Min(128, n)).Where(x => t.TownSet != null && (t.TownSet[3 - x / 32] & (1u << (x % 32))) != 0).ToArray(),
        };
    }

    private static string PlaceText(RawTrigger t, World w, GameKnowledge k)
    {
        string towns()
        {
            IReadOnlyList<int>? c = CandidateTowns(t, w);
            if (c == null) return "任一城鎮";
            string kind = t.SubCondType switch { 1 => $"海域 {t.TriggerParam} 的城鎮", 2 => $"大海域 {t.TriggerParam} 的城鎮", 3 => "城鎮集合", _ => "" };
            string list = c.Count <= 4 ? string.Join("、", c.Select(k.TownName)) : $"{c.Count} 城";
            return kind.Length > 0 ? $"{kind}（{list}）" : list;
        }
        string who() => t.SubCondType switch
        {
            0 => $"指揮官 {k.PersonName(t.TriggerParam)}",
            1 => $"勢力 {k.ForceName(t.TriggerParam)}",
            2 => $"船型鍵 {t.TriggerParam}",
            _ => "任一艦隊",
        };
        return t.Group switch
        {
            0 => $"[0 搜尋寶物] {k.ItemName(t.TriggerParam)}",
            1 => $"[1 進入遭遇] {who()}",
            2 => $"[2 離開遭遇] {who()}",
            3 => $"[3 初見艦隊] {who()}",
            4 => $"[4 入港] {towns()}",
            5 => $"[5 城鎮] {towns()}",
            6 => $"[6 出港] {towns()}",
            7 => $"[7 設施 {GameKnowledge.FacilityName(t.FacilityCode)}] {towns()}",
            8 => $"[8 補給村] 村 {t.TriggerParam}",
            _ => $"[種類 {t.Group}]",
        };
    }

    private static IReadOnlyList<int> Allowed(int group) => group switch
    {
        0 => new[] { 0 },
        1 => new[] { 1 },
        2 => new[] { 2 },
        3 => new[] { 0, 1 },
        4 => new[] { 0, 2 },
        5 => new[] { 1, 2 },
        _ => Array.Empty<int>(),
    };

    private static List<Requirement> TriggerRequirements(RawTrigger t, IReadOnlyList<uint> pool, Func<uint, ConditionInfo> cond, IReadOnlyList<RawTrigger> all, World w, GameKnowledge k)
    {
        var list = new List<Requirement>();
        if (t.Problem != null) list.Add(new Requirement(RequirementSource.Place, $"觸發記錄解不出來：{t.Problem}（永不成立）", Array.Empty<FactNeed>()));

        // 地點：種類 7 的設施要開著（單一城鎮或城鎮清單時列成 OR；任一城鎮不列）。
        if (t.Group == 7)
        {
            IReadOnlyList<int>? towns = CandidateTowns(t, w);
            if (towns != null && towns.Count > 0)
            {
                var alts = towns.Select(x => new FactNeed(new FactKey(FactKind.FacilityOpen, x, t.FacilityCode), new[] { 1 }, null,
                    $"{k.TownName(x)} 的 {GameKnowledge.FacilityName(t.FacilityCode)} 開著")).ToList();
                list.Add(new Requirement(RequirementSource.Place, $"設施招牌開著（{GameKnowledge.FacilityName(t.FacilityCode)}）", alts));
            }
        }

        foreach (int seq in t.Required)
        {
            string ev = seq < all.Count ? $"E{all[seq].EventNumber}" : $"序號 {seq}（不存在，永不成立）";
            list.Add(new Requirement(RequirementSource.Prerequisite, $"前置：{ev} 已完成",
                new[] { new FactNeed(new FactKey(FactKind.RecordDone, seq), new[] { 1 }, null, $"{ev} 已完成") }));
        }
        foreach (int seq in t.Forbidden)
        {
            string ev = seq < all.Count ? $"E{all[seq].EventNumber}" : $"序號 {seq}";
            list.Add(new Requirement(RequirementSource.Forbidden, $"禁止：{ev} 未完成",
                new[] { new FactNeed(new FactKey(FactKind.RecordDone, seq), new[] { 0 }, null, $"{ev} 未完成") }));
        }
        if (t.DateMode != 0)
        {
            string[] mode = { "", "＝", "現在 ≤", "現在 ≥" };
            list.Add(new Requirement(RequirementSource.Date, $"日期 {mode[t.DateMode]} [年 {t.DateWord >> 24 & 0xFF}, 月 {t.DateWord >> 16 & 0xFF}, 日 {t.DateWord >> 8 & 0xFF}, 時 {t.DateWord & 0xFF}]（0xFF 萬用）", Array.Empty<FactNeed>()));
        }
        if (t.ResultWord is uint rw && (rw >> 28) != 0)
        {
            var results = Enumerable.Range(0, 4).Where(r => (rw & (1u << (31 - r))) != 0);
            list.Add(new Requirement(RequirementSource.EncounterResult, $"遭遇結果 ∈ {{{string.Join(",", results)}}}（0 勝、2 我方脫離、3 敵方駛離）", Array.Empty<FactNeed>()));
        }
        foreach ((int bit, uint word) in t.FlagSets)
        {
            var flags = new List<int>();
            for (int b = 0; b < 4; b++)
            {
                int f = (int)((word >> (8 * b)) & 0xFF);
                if (f != 0xFF && !flags.Contains(f)) flags.Add(f);
            }
            FactNeed Need(int f, int v) => new(new FactKey(FactKind.Flag, f), new[] { v }, null, v == 1 ? $"旗標 {f} 已設" : $"旗標 {f} 未設");
            switch (bit)
            {
                case 29:
                    foreach (int f in flags) list.Add(new Requirement(RequirementSource.FlagSet, $"旗標 {f} 已設", new[] { Need(f, 1) }));
                    break;
                case 27:
                    foreach (int f in flags) list.Add(new Requirement(RequirementSource.FlagSet, $"旗標 {f} 未設", new[] { Need(f, 0) }));
                    break;
                case 28:
                    list.Add(new Requirement(RequirementSource.FlagSet, $"旗標 {{{string.Join(",", flags)}}} 至少一個已設", flags.Select(f => Need(f, 1)).ToList()));
                    break;
                default:
                    list.Add(new Requirement(RequirementSource.FlagSet, $"旗標 {{{string.Join(",", flags)}}} 不是全部都設", flags.Select(f => Need(f, 0)).ToList()));
                    break;
            }
        }
        foreach ((int group, int index) in t.PoolTerms)
        {
            ConditionInfo c = cond(pool[index]);
            var need = new FactNeed(c.Fact, Allowed(group), c, ConditionDecoder.Describe(c, Allowed(group)));
            list.Add(new Requirement(RequirementSource.Pool, need.Text, new[] { need }));
        }
        foreach (var clause in t.OrClauses)
        {
            var alts = clause.Select(term =>
            {
                ConditionInfo c = cond(pool[term.PoolIndex]);
                return new FactNeed(c.Fact, Allowed(term.Group), c, ConditionDecoder.Describe(c, Allowed(term.Group)));
            }).ToList();
            list.Add(new Requirement(RequirementSource.OrClause, "任一：" + string.Join("｜", alts.Select(a => a.Text)), alts));
        }
        return list;
    }
}
