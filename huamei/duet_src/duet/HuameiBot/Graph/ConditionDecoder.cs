namespace Uw4.Bot.Graph;

/// <summary>
/// 一個條件字（4.0 或觸發條件池的字）的靜態解讀。
/// PossibleValues＝Core 的 EventConditions.Evaluate 可能回的值（只依字本身算；固定回 1 的字就是 {1}）。
/// Unverified 非 null＝規則書標「未逐值驗證」的語意（event_engine.md 11.1、11.7）。
/// </summary>
public sealed record ConditionInfo(uint Word, int Class, int Kind, FactKey Fact, IReadOnlyList<int> PossibleValues, string Summary, string? Unverified)
{
    public bool IsBoolean => PossibleValues.All(v => v is 0 or 1) && PossibleValues.Count == 2;
    public bool IsConstant => PossibleValues.Count == 1;
}

/// <summary>
/// 條件字解碼。每一類的欄位拆法與回傳值範圍逐行對照 Uw4.Core/Events/EventConditions*.cs（Evaluate 與各類別函式），
/// 不加自己的推測；描述用的名稱來自 <see cref="GameKnowledge"/>。
/// </summary>
public static class ConditionDecoder
{
    private static readonly int[] Bool = { 0, 1 };
    private static readonly int[] Cmp = { 0, 1, 2 };
    private static readonly int[] One = { 1 };
    private static readonly int[] Zero = { 0 };

    private const int ItemLimit = 208;
    private const int PersonLimit = 235;

    public static ConditionInfo Decode(uint word, GameKnowledge k)
    {
        int cls = (int)(word >> 28);
        var w = k.NewGame(0);
        int forceCount = w.Forces.Length;
        int ruinCount = w.RuinStates.Length;
        int fixedSlots = w.FixedShipModelCodes.Length;
        switch (cls)
        {
            case 0:
                {
                    int p = (int)(word & 0x3FF);
                    return new(word, cls, 0, new FactKey(FactKind.Other, 0, OtherFact.Random), Cmp, $"機率（擲 0..999 與 {p} 比；<{p}→0、＝→1、>→2）", null);
                }
            case 1:
                {
                    int f = (int)(word & 0xFF);
                    return new(word, cls, 0, new FactKey(FactKind.Flag, f), Bool, $"旗標 {f} 已設", null);
                }
            case 2:
                {
                    int id = (int)(word & 0xFF);
                    if (id >= ItemLimit) return Const(word, cls, $"寶物狀態位元（編號 {id} ≥ 208 固定 1）");
                    return new(word, cls, 0, new FactKey(FactKind.ItemInfo, id), Bool, $"{k.ItemName(id)} 的情報位元（Flags bit0）已設", null);
                }
            case 3:
                {
                    int person = (int)(word & 0xFF), b = (int)((word >> 8) & 0xFF);
                    if (b <= 16)
                    {
                        int role = b > 15 ? 17 : b;
                        if (person < PersonLimit) return new(word, cls, b, new FactKey(FactKind.PersonRole, person, role), Bool, $"{k.PersonName(person)} 目前職務＝{role}", null);
                        return new(word, cls, b, new FactKey(FactKind.Other, role, OtherFact.RoleOccupied), Bool, $"旗艦職務 {role} 有人", null);
                    }
                    if (b is 254 or 255)
                    {
                        if (person >= PersonLimit) return new(word, cls, b, new FactKey(FactKind.Other, person, OtherFact.Always), Zero, $"人物 {person} ≥ 235（固定 0）", null);
                        string extra = b == 254 ? "，且沒被派去帶別支本勢力艦隊" : "";
                        return new(word, cls, b, new FactKey(FactKind.PersonInForce, person), Bool, $"{k.PersonName(person)} 屬玩家勢力{extra}", null);
                    }
                    return new(word, cls, b, new FactKey(FactKind.Other, person, OtherFact.Always), Zero, $"人物條件乙＝{b}（固定 0）", null);
                }
            case 4:
                {
                    int id = (int)((word >> 16) & 0xFF);
                    if (id >= ItemLimit) return Const(word, cls, $"寶物所在（編號 {id} ≥ 208 固定 1）");
                    return new(word, cls, 0, new FactKey(FactKind.ItemHeld, id), Bool, $"已取得 {k.ItemName(id)}", null);
                }
            case 5:
                {
                    int slot = (int)((word >> 16) & 0xFF), model = (int)(word & 0xFF) + 100;
                    string? unv = slot >= 12 ? "類別 5 槽 ≥ 12 行為【不知道】（11.7 第 2 項）" : null;
                    if (slot >= fixedSlots) return new(word, cls, 0, new FactKey(FactKind.FixedShip, slot, model), Zero, $"固定船槽 {slot}（≥ {fixedSlots}，Core 固定 0）", unv);
                    return new(word, cls, 0, new FactKey(FactKind.FixedShip, slot, model), Bool, $"固定船槽 {slot} 的船型＝{model}", unv);
                }
            case 6:
                return new(word, cls, 0, new FactKey(FactKind.Other, 0, OtherFact.Date), Cmp, $"日期比較（字 0x{word:X8}）", null);
            case 7:
                return PersonAttribute(word, k);
            case 8:
                {
                    int kind = (int)((word >> 24) & 15), commodity = (int)((word >> 16) & 0xFF), value = (int)(word & 0xFFF);
                    var fact = new FactKey(FactKind.Other, kind, OtherFact.FleetCargo);
                    return kind switch
                    {
                        0 when commodity >= 105 => new(word, cls, kind, fact, One, $"玩家艦隊貨艙（商品 {commodity} ≥ 105 固定 1）", null),
                        0 => new(word, cls, kind, fact, Cmp, $"玩家艦隊放商品 {commodity} 的貨艙格數 與 {value} 比", null),
                        1 => new(word, cls, kind, fact, Cmp, $"玩家艦隊淡水總量 與 {value} 比", null),
                        2 => new(word, cls, kind, fact, Cmp, $"玩家艦隊糧食總量 與 {value} 比", null),
                        3 => new(word, cls, kind, fact, Cmp, $"玩家艦隊水手總數 與 {value} 比", null),
                        4 => new(word, cls, kind, fact, One, $"玩家艦隊種類 4（水手百分比，值 {value}）：Core 走預設固定 1", "條件類別 8 種類 4（水手相關百分比）原版未逐值驗證（11.1、11.7 第 1 項）"),
                        _ => new(word, cls, kind, fact, One, $"玩家艦隊種類 {kind}：固定 1", null),
                    };
                }
            case 9:
                {
                    bool byForce = ((word >> 24) & 1) != 0;
                    int id = (int)((word >> 16) & 0xFF), kind = (int)((word >> 25) & 7), b = (int)((word >> 8) & 0xFF), v = (int)(word & 0xFF);
                    string who = byForce ? $"{k.ForceName(id)} 首領的艦隊" : $"{k.PersonName(id)} 的艦隊";
                    var fact = new FactKey(FactKind.Other, byForce ? 1000 + id : id, OtherFact.FleetState);
                    return kind switch
                    {
                        0 => new(word, cls, kind, fact, Bool, $"{who} 在行動（未停用）", null),
                        1 => new(word, cls, kind, fact, Bool, $"{who} 在港且所在地（乙&3＝{b & 3}）＝{v}", null),
                        2 => new(word, cls, kind, fact, Cmp, $"{who} 疲勞度 與 {v} 比", null),
                        3 => new(word, cls, kind, fact, Bool, $"{who} 行動指令＝{b}", null),
                        4 => new(word, cls, kind, fact, Bool, $"{who} 航行旗標第 {v & 7} 位元", null),
                        _ => new(word, cls, kind, fact, Bool, $"{who} 種類 {kind}（找到艦隊固定 1）", null),
                    };
                }
            case 10:
                return Force(word, k, forceCount);
            case 11:
                {
                    int kind = (int)((word >> 24) & 15), town = (int)((word >> 16) & 255), b = (int)((word >> 8) & 255), value = (int)(word & 255);
                    if (town >= 97 || kind > 2) return Const(word, cls, $"城鎮條件（城鎮 {town}、種類 {kind}：固定 1）", kind);
                    var share = new FactKey(FactKind.Other, town, OtherFact.TownShare);
                    var trend = new FactKey(FactKind.Other, town, OtherFact.TownTrend);
                    var market = new FactKey(FactKind.Other, town, OtherFact.TownMarket);
                    return kind switch
                    {
                        0 when b >= 25 => new(word, cls, kind, share, One, $"{k.TownName(town)} 佔有率（勢力 {b} ≥ 25 固定 1）", null),
                        0 => new(word, cls, kind, share, Cmp, $"{k.ForceName(b)} 在 {k.TownName(town)} 的佔有率 與 {value} 比", null),
                        1 when b is 255 => new(word, cls, kind, trend, Bool, $"{k.TownName(town)} 流行商品數 < 2", null),
                        1 when b is 254 => new(word, cls, kind, trend, Bool, $"{k.TownName(town)} 流行商品數 > 0", null),
                        1 when b < 105 => new(word, cls, kind, trend, Cmp, $"{k.TownName(town)} 商品 {b} 流行熱度 與 {value} 比", null),
                        1 => new(word, cls, kind, trend, One, $"{k.TownName(town)} 流行（乙 {b}：固定 1）", null),
                        _ when (b & 15) >= 13 => new(word, cls, kind, market, One, $"{k.TownName(town)} 景氣（{b & 15} ≥ 13 固定 1）", null),
                        _ => new(word, cls, kind, market, Bool, $"{k.TownName(town)} 景氣代號＝{b & 15}", null),
                    };
                }
            case 12:
                {
                    int kind = (int)((word >> 24) & 0xF), a = (int)((word >> 19) & 31), b = (int)((word >> 14) & 31);
                    var fact = new FactKey(FactKind.Other, kind, OtherFact.Scheme);
                    if (a >= 25 || b >= 25 || kind >= 11) return new(word, cls, kind, fact, One, $"計謀清單（種類 {kind}、A {a}、B {b}：固定 1）", null);
                    string? unv = kind != 10 ? $"條件類別 12 種類 {kind}（計謀比對）資料外未驗（11.7 第 1 項）" : null;
                    return new(word, cls, kind, fact, Bool, kind == 10 ? "計謀清單還有空位" : $"計謀清單有種類 {kind}、A {a}、B {b} 的項目", unv);
                }
            case 13:
                {
                    int slot = (int)((word >> 24) & 3);
                    bool since = (word & (1u << 16)) != 0;
                    return new(word, cls, 0, new FactKey(FactKind.Variable, slot), Cmp, since ? $"暫存槽 {slot} 記下的日子到今天已過天數 與 {word & 0xFFFF} 比" : $"暫存槽 {slot} 與 {word & 0xFFFF} 比", null);
                }
            case 14:
                {
                    int n = (int)(word & 31);
                    if (n >= ruinCount) return Const(word, cls, $"遺跡 {n}（≥ {ruinCount} 固定 1）");
                    return new(word, cls, 0, new FactKey(FactKind.Ruin, n), Bool, $"遺跡 {n} 已探索", null);
                }
            default:
                return Const(word, cls, $"類別 {cls}：固定 1");
        }
    }

    private static ConditionInfo Const(uint word, int cls, string text, int kind = 0)
        => new(word, cls, kind, new FactKey(FactKind.Other, cls, OtherFact.Always), One, text, null);

    private static ConditionInfo PersonAttribute(uint word, GameKnowledge k)
    {
        int person = (int)((word >> 16) & 0x1FF);
        int attr = (int)((word >> 8) & 0xFF), v = (int)(word & 0xFF);
        if (person > 234) return new(word, 7, attr, new FactKey(FactKind.Other, person, OtherFact.Always), One, $"人物 {person} > 234（固定 1）", null);
        string who = k.PersonName(person);
        var stat = new FactKey(FactKind.Other, person, OtherFact.PersonStat);
        return attr switch
        {
            <= 5 => new(word, 7, attr, stat, Cmp, $"{who} 能力 {attr} 與 {v} 比", null),
            6 => new(word, 7, attr, stat, Cmp, $"{who} 目前體力 與 {v} 比", null),
            7 or 8 or 9 when v >= ItemLimit => new(word, 7, attr, stat, One, $"{who} 裝備（寶物 {v} ≥ 208 固定 1）", null),
            7 or 8 or 9 => new(word, 7, attr, new FactKey(FactKind.PersonEquip, person, v), Bool, $"{who} 身上裝備 {k.ItemName(v)}", null),
            10 => new(word, 7, attr, stat, Bool, $"{who} 狀態＝{v}", null),
            11 => new(word, 7, attr, stat, Bool, $"{who} 人物類型＝{v}", null),
            12 => new(word, 7, attr, stat, Bool, $"{who} 說服標記＝{v}", null),
            13 => new(word, 7, attr, stat, Cmp, $"{who} 航海＋作戰等級 與 {v} 比", null),
            14 => new(word, 7, attr, stat, Cmp, $"{who} 航海等級 與 {v} 比", null),
            15 => new(word, 7, attr, stat, Cmp, $"{who} 作戰等級 與 {v} 比", null),
            16 => new(word, 7, attr, stat, Cmp, $"{who} 兩種經驗和 與 {v} 比", null),
            17 => new(word, 7, attr, stat, Cmp, $"{who} 航海經驗 與 {v} 比", null),
            18 => new(word, 7, attr, stat, Cmp, $"{who} 作戰經驗 與 {v} 比", null),
            >= 19 and <= 28 => new(word, 7, attr, stat, Cmp, $"{who} 複合能力 {attr - 19} 與 {v}×5 比",
                "條件類別 7 屬性 19..28（十項能力含裝備與健康折減）未逐值驗證（11.1、11.7 第 1 項）"),
            29 => new(word, 7, attr, new FactKey(FactKind.Other, person, OtherFact.PersonForceId), Bool, $"{who} 勢力＝{k.ForceName(v)}", null),
            _ => new(word, 7, attr, stat, One, $"{who} 屬性 {attr}（> 29 固定 1）", null),
        };
    }

    private static ConditionInfo Force(uint word, GameKnowledge k, int forceCount)
    {
        int force = (int)((word >> 16) & 0x1F), kind = (int)((word >> 24) & 0xF), b = (int)((word >> 8) & 0x1F);
        if (force >= 25) return Const(word, 10, $"勢力條件（勢力 {force} ≥ 25 固定 1）", kind);
        if (force >= forceCount) return new(word, 10, kind, new FactKey(FactKind.ForceAlive, force), Zero, $"勢力 {force}（世界沒有這個勢力，固定 0）", null);
        string f = k.ForceName(force);
        switch (kind)
        {
            case 0: return new(word, 10, kind, new FactKey(FactKind.ForceAlive, force), Bool, $"{f} 存在（CapitalTownId ≠ 98）", null);
            case 1: return new(word, 10, kind, new FactKey(FactKind.Other, force, OtherFact.ForceGold), Cmp, $"{f} 國庫 與 {((word >> 3) & 0x1FFF)}×10^{word & 7} 比", null);
            case 2: return new(word, 10, kind, new FactKey(FactKind.Other, force, OtherFact.ForceOverlord), Bool, b < 25 ? $"{f} 的宗主＝{k.ForceName(b)}" : $"{f} 有宗主", null);
            case 3:
                {
                    int s = (int)((word >> 5) & 7);
                    if (b >= 25) return Const(word, 10, $"{f} 外交（對象 {b} ≥ 25 固定 1）", kind);
                    return new(word, 10, kind, new FactKey(FactKind.Other, force, OtherFact.ForceDiplomacy), Bool, $"{f} 與 {k.ForceName(b)} 外交狀態＝{s}", null);
                }
            case 4:
                if (b >= forceCount && b != force) return Const(word, 10, $"{f} 友好度（對象 {b} 不存在固定 1）", kind);
                return new(word, 10, kind, new FactKey(FactKind.Other, force, OtherFact.ForceFriendship), Cmp, $"{f} 對 {k.ForceName(b)} 友好度 與 {word & 0x7F} 比", null);
            case 5:
                {
                    int sub = (int)((word >> 22) & 3), s = (int)((word >> 13) & 7);
                    var fact = new FactKey(FactKind.Other, force, OtherFact.ForceInfluence);
                    return sub switch
                    {
                        1 when s >= 7 => new(word, 10, kind, fact, Zero, $"{f} 海域 {s} 影響力第一（海域 ≥ 7 固定 0）", null),
                        1 => new(word, 10, kind, fact, Bool, $"{f} 是海域 {s} 影響力第一名", null),
                        2 when s >= 7 => new(word, 10, kind, fact, Zero, $"{f} 海域 {s} 影響力（固定 0）", null),
                        2 => new(word, 10, kind, fact, Cmp, $"{f} 海域 {s} 影響力 與 {(word & 0x1FFF) * 10} 比", null),
                        3 => new(word, 10, kind, fact, Cmp, $"{f} 七海域影響力總和 與 {(word & 0x1FFF) * 10} 比", null),
                        _ => new(word, 10, kind, fact, One, $"{f} 文化圈主導（Core 固定 1）", "條件類別 10 種類 5 子 0（文化圈主導）未驗（11.1、11.7 第 1 項）"),
                    };
                }
            case 6: return new(word, 10, kind, new FactKey(FactKind.Other, force, OtherFact.ForcePosture), Bool, $"{f} 戰略態勢[0]＝{(word >> 8) & 0xFF}", null);
            case 7: return new(word, 10, kind, new FactKey(FactKind.Other, force, OtherFact.ForcePosture), Bool, $"{f} 戰略態勢[1]＝{b}", null);
            default: return Const(word, 10, $"{f} 種類 {kind}（固定 1）", kind);
        }
    }

    /// <summary>需求的人話：布林條件寫成「X」或「非（X）」；比大小寫出允許的結果（0 實際較小、1 相等、2 實際較大）。</summary>
    public static string Describe(ConditionInfo c, IReadOnlyCollection<int> allowed)
    {
        var possible = c.PossibleValues.Where(allowed.Contains).ToList();
        if (possible.Count == 0) return $"{c.Summary}（要求結果 {{{string.Join(",", allowed)}}}：永不成立）";
        if (possible.Count == c.PossibleValues.Count) return $"{c.Summary}（不限）";
        if (c.PossibleValues.All(v => v is 0 or 1)) return possible[0] == 1 ? c.Summary : $"非（{c.Summary}）";
        string Word(int v) => v switch { 0 => "較小", 1 => "相等", _ => "較大" };
        return $"{c.Summary}：{string.Join("或", possible.Select(Word))}";
    }

    /// <summary>布林事實在「允許結果集合」下必須是什麼值：1／0；不限制回 null；不可能成立回 -1。</summary>
    public static int? RequiredBool(ConditionInfo c, IReadOnlyCollection<int> allowed)
    {
        var possible = c.PossibleValues.Where(allowed.Contains).ToList();
        if (possible.Count == 0) return -1;
        if (!c.Fact.IsBoolean) return null;
        if (possible.Count == c.PossibleValues.Count) return null;
        return possible.Count == 1 ? possible[0] : null;
    }
}
