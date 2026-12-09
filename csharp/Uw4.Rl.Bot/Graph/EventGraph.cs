using Uw4.Data;

namespace Uw4.Bot.Graph;

/// <summary>某事件的某條效果把事實寫成某值。</summary>
public sealed record Producer(EventNode Node, ScriptEffect Effect, int Value)
{
    /// <summary>Core 實際會產生：事件做得動、這條效果在 Core 控制流可達。</summary>
    public bool Live => Node.PlayableInCore && Effect.ReachableInCore;
}

/// <summary>某事件在觸發或腳本裡讀這個事實。</summary>
public sealed record Consumer(EventNode Node, FactNeed Need, int? ScriptPc);

/// <summary>
/// 不經事件腳本、由遊戲機制（Core 規則）改變事實的途徑。Available＝Core 現在真的會做；Needs＝走這條路還要先成立的事實。
/// </summary>
public sealed record Mechanic(string Text, bool Available, IReadOnlyList<FactNeed> Needs);

/// <summary>
/// 一位主角的事件依賴圖（AI 玩家 L2 劇情知識庫的核心）：節點＝事件，邊＝「事件 A 的觸發／腳本條件需要的事實」由「事件 B 的效果」產生。
/// 也提供開局初值（saves/newgame_N.json）與遊戲機制途徑，讓反向追溯能判斷「這個需求有沒有來源」。
/// </summary>
public sealed class EventGraph
{
    private readonly Dictionary<FactKey, List<Producer>> _producers = new();
    private readonly Dictionary<FactKey, List<Consumer>> _consumers = new();
    private readonly Func<uint, ConditionInfo> _cond;

    public EventGraph(GameKnowledge k, int hero, IReadOnlyList<EventNode> nodes, Func<uint, ConditionInfo> cond)
    {
        Knowledge = k;
        Hero = hero;
        Nodes = nodes;
        _cond = cond;
        World = k.NewGame(hero);
        BySeq = nodes.ToDictionary(n => n.Seq);
        ByEvent = nodes.GroupBy(n => n.EventNumber).ToDictionary(g => g.Key, g => g.First());
        foreach (EventNode n in nodes)
        {
            foreach (ScriptEffect e in n.Effects)
            {
                foreach (FactWrite wr in e.Effect.Writes) Add(_producers, wr.Fact, new Producer(n, e, wr.Value));
            }
            foreach (Requirement r in n.TriggerRequirements)
            {
                foreach (FactNeed need in r.Alternatives) Add(_consumers, need.Fact, new Consumer(n, need, null));
            }
            foreach (ScriptCondition c in n.Conditions)
            {
                if (c.Condition != null) Add(_consumers, c.Condition.Fact, new Consumer(n, new FactNeed(c.Condition.Fact, c.Condition.PossibleValues, c.Condition, c.Condition.Summary), c.Pc));
                else if (c.RecordSeq is int seq) Add(_consumers, new FactKey(FactKind.RecordDone, seq), new Consumer(n, new FactNeed(new FactKey(FactKind.RecordDone, seq), new[] { 0, 1 }, null, $"4.1 記錄 {seq}"), c.Pc));
            }
        }
    }

    public GameKnowledge Knowledge { get; }
    public int Hero { get; }
    public World World { get; }
    public IReadOnlyList<EventNode> Nodes { get; }
    public IReadOnlyDictionary<int, EventNode> BySeq { get; }
    public IReadOnlyDictionary<int, EventNode> ByEvent { get; }

    public ConditionInfo Condition(uint word) => _cond(word);

    public IReadOnlyList<Producer> Producers(FactKey f) => _producers.TryGetValue(f, out var l) ? l : (IReadOnlyList<Producer>)Array.Empty<Producer>();

    public IReadOnlyList<Consumer> Consumers(FactKey f) => _consumers.TryGetValue(f, out var l) ? l : (IReadOnlyList<Consumer>)Array.Empty<Consumer>();

    public IEnumerable<FactKey> ProducedFacts => _producers.Keys;
    public IEnumerable<FactKey> ConsumedFacts => _consumers.Keys;

    /// <summary>事件編號 → 名稱標籤（E168「…」）。</summary>
    public string Ev(int eventNumber) => ByEvent.TryGetValue(eventNumber, out EventNode? n) && n.Label.Length > 0 ? $"E{eventNumber}「{n.Label}」" : $"E{eventNumber}";

    public string Ev(EventNode n) => Ev(n.EventNumber);

    private static void Add<T>(Dictionary<FactKey, List<T>> d, FactKey k, T v)
    {
        if (!d.TryGetValue(k, out var l)) d[k] = l = new List<T>();
        l.Add(v);
    }

    // ───────────────────────── 開局初值 ─────────────────────────

    /// <summary>布林事實在開局世界的值（0／1）；不是布林或無從得知回 null。邏輯對照 Core 的 EventConditions。</summary>
    public int? InitialValue(FactKey f)
    {
        World w = World;
        switch (f.Kind)
        {
            case FactKind.Flag: return (int)((w.EventFlags[f.A / 32] >> (f.A % 32)) & 1);
            case FactKind.ItemInfo: return f.A < w.Items.Length ? w.Items[f.A].Flags & 1 : 1;
            case FactKind.ItemHeld: return ItemHeldNow(f.A);
            case FactKind.PersonInForce: return f.A < 235 && w.GetPerson(f.A).ForceId == w.PlayerForceId ? 1 : 0;
            case FactKind.PersonRole: return CurrentRole(f.A) == f.B ? 1 : 0;
            case FactKind.ForceAlive: return f.A >= 25 ? 1 : f.A < w.Forces.Length && w.Forces[f.A].CapitalTownId != 98 ? 1 : 0;
            case FactKind.RecordDone: return 0;
            case FactKind.FixedShip: return f.A < w.FixedShipModelCodes.Length && w.FixedShipModelCodes[f.A] == f.B ? 1 : 0;
            case FactKind.Ruin: return f.A < w.RuinStates.Length ? w.RuinStates[f.A] & 1 : 1;
            case FactKind.FacilityOpen: return f.A < w.Towns.Length && (w.Towns[f.A].FacilityBitmask & (1u << f.B)) != 0 ? 1 : 0;
            case FactKind.PersonEquip: return f.A < 235 && w.GetPerson(f.A).EquippedItems.Contains((byte)f.B) ? 1 : 0;
            default: return null;
        }
    }

    /// <summary>條件類別 4（EventConditions.ItemWhere）在開局世界的值。</summary>
    private int ItemHeldNow(int id)
    {
        World w = World;
        if (id >= 208) return 1;
        Item item = w.Items[id];
        if ((item.Flags & 4) != 0) return 1;
        if ((item.Flags & 16) != 0) return 0;
        if (item.HomeTownId != 98) return 0;
        (int from, int to) = item.CategoryId switch { 2 => (0, 0), 3 => (1, 1), 4 => (2, 4), _ => (1, 0) };
        for (int p = 0; p < 235; p++)
        {
            Person person = w.GetPerson(p);
            for (int slot = from; slot <= to && slot < person.EquippedItems.Length; slot++)
            {
                if (person.EquippedItems[slot] == id) return person.ForceId == w.PlayerForceId ? 1 : 0;
            }
        }
        return 0;
    }

    private int CurrentRole(int person)
    {
        World w = World;
        byte shipId = w.Fleets[w.PlayerFleetId].ShipInstanceIds[0];
        if (shipId >= w.Ships.Length) return 17;
        Ship flagship = w.Ships[shipId];
        for (int i = 0; i < flagship.RoomTypes.Length && i < w.FlagshipCabinPersonIds.Length; i++)
        {
            if (w.FlagshipCabinPersonIds[i] != person) continue;
            for (int r = 0; r <= 15; r++)
            {
                if (Knowledge.Library.RoomTypeOfRole(r) == flagship.RoomTypes[i]) return r;
            }
            return 17;
        }
        return 17;
    }

    // ───────────────────────── 遊戲機制途徑 ─────────────────────────

    /// <summary>
    /// 不經事件、由 Core 規則把事實改成 value 的途徑（只列 Core 原始碼裡查得到的寫入點；查不到的種類回空清單）。
    /// </summary>
    public IReadOnlyList<Mechanic> Mechanics(FactKey f, int value)
    {
        var list = new List<Mechanic>();
        World w = World;
        GameKnowledge k = Knowledge;
        switch (f.Kind)
        {
            case FactKind.ItemHeld when value == 1 && f.A < w.Items.Length:
                {
                    Item it = w.Items[f.A];
                    if (it.PosX >= 0 && it.PosY >= 0 && (it.Flags & 2) == 0)
                    {
                        list.Add(new Mechanic($"海上探索取得（SeaSearchRules.FindTreasure／ClaimTreasure；座標 ({it.PosX},{it.PosY})、大海域 {it.RegionIndex}；需情報位元）", true,
                            new[] { new FactNeed(new FactKey(FactKind.ItemInfo, f.A), new[] { 1 }, null, $"{k.ItemName(f.A)} 情報位元已設") }));
                    }
                    if (it.HomeTownId < 97 && (it.Flags & 4) == 0)
                    {
                        list.Add(new Mechanic($"同業公會購買（InnGuildRules.GuildBuyItem；開局陳列於 {k.TownName(it.HomeTownId)}）", true,
                            new[] { new FactNeed(new FactKey(FactKind.FacilityOpen, it.HomeTownId, 5), new[] { 1 }, null, $"{k.TownName(it.HomeTownId)} 的同業公會開著") }));
                    }
                    foreach (EventNode n in Nodes)
                    {
                        foreach (ScriptEffect e in n.Effects.Where(e => e.Effect.Class == 10 && e.Effect.Sub == 3 && (e.Effect.Word & 0xFFFF) == f.A))
                        {
                            int town = (int)((e.Effect.Word >> 16) & 0xFF);
                            list.Add(new Mechanic($"{Ev(n)} 把它放進 {k.TownName(town)} 後在同業公會購買", n.PlayableInCore && e.ReachableInCore, new[]
                            {
                                new FactNeed(new FactKey(FactKind.RecordDone, n.Seq), new[] { 1 }, null, $"{Ev(n)} 已完成"),
                                new FactNeed(new FactKey(FactKind.FacilityOpen, town, 5), new[] { 1 }, null, $"{k.TownName(town)} 的同業公會開著"),
                            }));
                        }
                    }
                    break;
                }
            case FactKind.ItemInfo when value == 1 && f.A < w.Items.Length:
                {
                    Item it = w.Items[f.A];
                    // TavernCargoRules.TreasureRumor：同大海域、BonusValue＝0、Flags 位元 0／1／3 都是 0 的道具裡定價最低者。
                    if (it.BonusValue == 0 && (it.Flags & 0x0B) == 0 && it.RegionIndex < 7)
                        list.Add(new Mechanic($"酒館珍品線索（TavernCargoRules.TreasureRumor；大海域 {it.RegionIndex} 符合資格者中定價最低才會被說出）", true, Array.Empty<FactNeed>()));
                    // TavernCargoRules.Rumors 請客傳聞：類別 2／3／4、Flags 位元 0／1／3 都是 0。
                    if (it.CategoryId is 2 or 3 or 4 && (it.Flags & 0x0B) == 0)
                        list.Add(new Mechanic("酒館請客傳聞（TavernCargoRules.Rumors；武器／防具／裝備品）", true, Array.Empty<FactNeed>()));
                    break;
                }
            case FactKind.ForceAlive when value == 0 && f.A < w.Forces.Length:
                {
                    int leader = w.Forces[f.A].LeaderPersonId != 236 ? w.Forces[f.A].LeaderPersonId : k.Texts.ForceLeaderPersonIds.TryGetValue(f.A, out int l) ? l : 236;
                    int fleet = Array.FindIndex(w.Fleets, x => x.CommanderPersonId == leader && leader != 236);
                    list.Add(new Mechanic(fleet >= 0
                            ? $"海戰全滅總司令 {k.PersonName(leader)} 的艦隊 {fleet} 且重組失敗（NavalBattleFlow.Victory.SettleWipedFleets → NpcFleetRules.HandleFleetWiped → DissolveForce；重組需本據地≠98 且國庫 > 船價＋1000）"
                            : $"海戰全滅總司令艦隊（開局找不到總司令 {leader} 的艦隊，此路不通）",
                        fleet >= 0, Array.Empty<FactNeed>()));
                    list.Add(new Mechanic("電腦勢力互打／自動攻港使其失去最後一港（NpcFleetRules.AutoSiege.LoseTownCheck → DissolveForce；玩家不能直接操控）", true, Array.Empty<FactNeed>()));
                    list.Add(new Mechanic("玩家投資或海戰勝利把它的市佔擠到 0：Core 不判滅亡（TownShareRules.cs:378「全世界都沒有佔有率時（滅亡）…不動」；NavalBattleFlow.cs:724 的 ApplyVictorySeaInfluence 未傳 onShareLost）", false, Array.Empty<FactNeed>()));
                    break;
                }
            case FactKind.ForceAlive when value == 1 && f.A < w.Forces.Length:
                {
                    // TownShareRules.ApplySideEffects：還沒有本據地（98）的勢力，佔有率增加後有佔有率的港就成為本據地。
                    if (f.A == w.PlayerForceId)
                        list.Add(new Mechanic("玩家投資取得任一港佔有率（InvestmentRules → TownShareRules.ApplySideEffects 設本據地）", true, Array.Empty<FactNeed>()));
                    int fleets = w.Fleets.Count(x => x.CommanderPersonId < 235 && (x.NavigationFlags & 1) == 0 && w.GetPerson(x.CommanderPersonId).ForceId == f.A);
                    list.Add(new Mechanic($"電腦艦隊進港買佔有率（NpcFleetRules → TownShareRules.WriteEnteringForceShare；開局該勢力有效艦隊 {fleets} 支；電腦行為不保證）", fleets > 0 && f.A != w.PlayerForceId, Array.Empty<FactNeed>()));
                    foreach (EventNode n in Nodes)
                    {
                        foreach (ScriptEffect e in n.Effects.Where(e => e.Effect.Class == 10 && e.Effect.Sub == 0 && ((e.Effect.Word >> 8) & 0xFF) == f.A && (sbyte)(e.Effect.Word & 0xFF) > 0))
                        {
                            list.Add(new Mechanic($"{Ev(n)}#{e.Pc} 增加它在 {k.TownName((int)((e.Effect.Word >> 16) & 0xFF))} 的佔有率（無本據地時設為本據地）", n.PlayableInCore && e.ReachableInCore,
                                new[] { new FactNeed(new FactKey(FactKind.RecordDone, n.Seq), new[] { 1 }, null, $"{Ev(n)} 已完成") }));
                        }
                    }
                    break;
                }
            case FactKind.Other when f.B == OtherFact.ForceOverlord && value == 1 && f.A < 24:
                // original_vassalage_oracle.md §5.1：原版除劇情外唯一會把宗主設成玩家的機制。
                list.Add(new Mechanic("同業公會交涉文書「威壓」（SchemeRules 種類 5，結算 SchemeRules.Settle.cs:151 寫 OverlordForceId；需該大海域霸者之證＋外交官說明力 ≥200＋對方首領已照面且無宗主）", true, Array.Empty<FactNeed>()));
                break;
            case FactKind.Ruin when value == 1:
                list.Add(new Mechanic("遺跡探索（RuinFacilityRules）", true, Array.Empty<FactNeed>()));
                break;
            case FactKind.Flag when value == 1 && f.A == 29:
                list.Add(new Mechanic("海上探索取得寶物 0..19（SeaSearchRules.ClaimTreasure 設旗標 29）", true, Array.Empty<FactNeed>()));
                break;
        }
        return list;
    }

    // ───────────────────────── 腳本必經決定 → 需求 ─────────────────────────

    /// <summary>
    /// Phase 3.6：走到腳本指令 pc 的全部必經分支條件（含「值集合」型：例 #11 人物狀態取 1 或 2 才走得到）。
    /// 4.0 → 條件事實（允許值集合）；4.1 → 記錄完成；1.x、6.1 → 純描述（交給選項策略、Core 小遊戲一律過關）。
    /// </summary>
    public IReadOnlyList<Requirement> GuardRequirementsAt(EventNode node, int pc)
    {
        if (node.Script == null || node.CoreFlow == null) return Array.Empty<Requirement>();
        var list = new List<Requirement>();
        foreach ((int d, int[] values) in node.CoreFlow.NecessaryValueSets(pc))
        {
            var ins = node.Script.Instructions[d];
            switch (ins.Code)
            {
                case "4.0":
                    {
                        ConditionInfo c = _cond((uint)ins.Long("word"));
                        var need = new FactNeed(c.Fact, values, c, $"#{d} {ConditionDecoder.Describe(c, values)}");
                        list.Add(new Requirement(RequirementSource.ScriptGuard, need.Text, new[] { need }));
                        break;
                    }
                case "4.1":
                    {
                        if (values.Length != 1) break;
                        int seq = ins.Int("flag_id");
                        string ev = BySeq.TryGetValue(seq, out EventNode? e) ? $"E{e.EventNumber}" : $"序號 {seq}";
                        var need = new FactNeed(new FactKey(FactKind.RecordDone, seq), values, null, $"#{d} 4.1 {ev} 已完成 → {values[0]}");
                        list.Add(new Requirement(RequirementSource.ScriptGuard, need.Text, new[] { need }));
                        break;
                    }
                case "6.1":
                    list.Add(new Requirement(RequirementSource.ScriptGuard, $"#{d} 6.1 小遊戲回 {string.Join("/", values)}", Array.Empty<FactNeed>()));
                    break;
                default:
                    list.Add(new Requirement(RequirementSource.ScriptGuard, $"#{d} 玩家選第 {string.Join("/", values)} 項", Array.Empty<FactNeed>()));
                    break;
            }
        }
        return list;
    }

    /// <summary>在 node 的腳本走到 pc 必經的決定，轉成需求（4.0 → 條件事實；4.1 → 記錄完成；1.x、6.1 → 純描述）。</summary>
    public IReadOnlyList<Requirement> GuardRequirements(EventNode node, IReadOnlyCollection<Decision> guards)
    {
        var list = new List<Requirement>();
        if (node.Script == null) return list;
        foreach (Decision d in guards.OrderBy(d => d.Pc))
        {
            var ins = node.Script.Instructions[d.Pc];
            switch (ins.Code)
            {
                case "4.0":
                    {
                        ConditionInfo c = _cond((uint)ins.Long("word"));
                        var need = new FactNeed(c.Fact, new[] { d.Value }, c, $"#{d.Pc} {ConditionDecoder.Describe(c, new[] { d.Value })}");
                        list.Add(new Requirement(RequirementSource.ScriptGuard, need.Text, new[] { need }));
                        break;
                    }
                case "4.1":
                    {
                        int seq = ins.Int("flag_id");
                        string ev = BySeq.TryGetValue(seq, out EventNode? e) ? $"E{e.EventNumber}" : $"序號 {seq}";
                        var need = new FactNeed(new FactKey(FactKind.RecordDone, seq), new[] { d.Value }, null, $"#{d.Pc} 4.1 {ev} 已完成 → {d.Value}");
                        list.Add(new Requirement(RequirementSource.ScriptGuard, need.Text, new[] { need }));
                        break;
                    }
                case "6.1":
                    list.Add(new Requirement(RequirementSource.ScriptGuard, $"#{d.Pc} 6.1 小遊戲回 {d.Value}", Array.Empty<FactNeed>()));
                    break;
                default:
                    list.Add(new Requirement(RequirementSource.ScriptGuard, $"#{d.Pc} 玩家選第 {d.Value} 項", Array.Empty<FactNeed>()));
                    break;
            }
        }
        return list;
    }
}
