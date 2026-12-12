namespace Uw4.Bot.Graph;

/// <summary>效果字的特殊標記（審計用）。</summary>
[Flags]
public enum EffectTag
{
    None = 0,

    /// <summary>9 子 0：勢力滅亡（DestroyForce）。</summary>
    DestroyForce = 1,

    /// <summary>8 子 0／1：解散某人物（或勢力首領）的艦隊；首領艦隊重建失敗時會滅亡該勢力。</summary>
    DisbandFleet = 2,

    /// <summary>10 子 2 值 1：開設施位元。</summary>
    OpenFacility = 4,

    /// <summary>10 子 2 值 0：關設施位元。</summary>
    CloseFacility = 8,

    /// <summary>8 子 8／9：替換艦隊船（ReplaceFleetShip；有「在港」閘門，11.13.8）。</summary>
    ReplaceFleetShip = 16,

    /// <summary>7 子 4：修船（RepairFleet；「加 amt%」或「只夾上限」原版分不出，11.13 與 QUESTIONS.md）。</summary>
    RepairFleet = 32,

    /// <summary>6 kind 6..9：人物體力／持有寶物（規則書標未逐字驗證，10.6）。</summary>
    PersonAttrUnverified = 64,

    /// <summary>11：計謀入列（欄位含意【不知道】）。</summary>
    Scheme = 128,

    /// <summary>Core 的 EventWorldEffects.Supports 不支援（整段事件會被跳過）。</summary>
    Unsupported = 256,

    /// <summary>給寶物（3、低位元組 ≠ 0）。</summary>
    GiveItem = 512,

    /// <summary>收回寶物（3、低位元組 ＝ 0）。</summary>
    TakeItem = 1024,
}

/// <summary>效果對一個事實的寫入：布林事實寫 0／1；數值類寫 -1（＝有改動，不推值）。</summary>
public readonly record struct FactWrite(FactKey Fact, int Value);

/// <summary>一個 5.0 效果字的靜態解讀。</summary>
public sealed record EffectInfo(uint Word, int Class, int Sub, IReadOnlyList<FactWrite> Writes, string Summary, EffectTag Tags)
{
    public bool Has(EffectTag tag) => (Tags & tag) != 0;
}

/// <summary>
/// 效果字解碼：欄位拆法逐行對照 Uw4.Core/Events/EventWorldEffects*.cs 的 Apply 與各子函式，
/// 寫入哪些事實只寫 Core 真的會改的那幾個（不寫推測的連帶效果；首領艦隊解散的「可能滅亡」另以 <see cref="EffectTag.DisbandFleet"/> 標記）。
/// </summary>
public static class EffectDecoder
{
    private const int ItemCount = 208;

    public static EffectInfo Decode(uint word, int hero, GameKnowledge k)
    {
        int cls = (int)(word >> 28);
        int sub = (int)((word >> 24) & 0xF);
        int b2 = (int)((word >> 16) & 0xFF);
        int low = (int)(word & 0xFFFF);
        var writes = new List<FactWrite>();
        EffectTag tags = CoreBridge.EffectSupported(word) ? EffectTag.None : EffectTag.Unsupported;
        string text;
        int player = k.PlayerForce(hero);
        switch (cls)
        {
            case 0:
                {
                    int flag = low & 0xFF, v = (int)((word >> 16) & 1);
                    writes.Add(new(new FactKey(FactKind.Flag, flag), v));
                    text = v == 1 ? $"設旗標 {flag}" : $"清旗標 {flag}";
                    break;
                }
            case 1:
                {
                    int id = low & 0xFF, v = (int)((word >> 16) & 1);
                    if (id < ItemCount) writes.Add(new(new FactKey(FactKind.ItemInfo, id), v));
                    text = $"{k.ItemName(id)} 情報位元 ← {v}";
                    break;
                }
            case 2:
                {
                    int person = (int)(word & 0xFF);
                    bool join = ((word >> 16) & 1) != 0;
                    int role = (int)((word >> 8) & 0x1F);
                    if (role >= 16) role = 17;
                    writes.Add(new(new FactKey(FactKind.PersonInForce, person), join ? 1 : 0));
                    if (join && role <= 15) writes.Add(new(new FactKey(FactKind.PersonRole, person, role), 1));
                    text = join ? $"{k.PersonName(person)} 入隊（職務 {role}）" : $"{k.PersonName(person)} 離開";
                    break;
                }
            case 3:
                {
                    int id = b2;
                    if (id >= ItemCount)
                    {
                        text = $"給寶物 {id}（≥ 208 不做）";
                        break;
                    }
                    if ((low & 0xFF) != 0)
                    {
                        writes.Add(new(new FactKey(FactKind.ItemHeld, id), 1));
                        if (id < 20) writes.Add(new(new FactKey(FactKind.Flag, 29), 1));
                        tags |= EffectTag.GiveItem;
                        text = $"給 {k.ItemName(id)}";
                    }
                    else
                    {
                        writes.Add(new(new FactKey(FactKind.ItemHeld, id), 0));
                        writes.Add(new(new FactKey(FactKind.ItemInfo, id), 0));
                        tags |= EffectTag.TakeItem;
                        text = $"收回 {k.ItemName(id)}";
                    }
                    break;
                }
            case 4:
                {
                    int slot = (int)((word >> 16) & 7), m = (int)((word >> 8) & 0xFF), town = (int)(word & 0xFF);
                    writes.Add(new(new FactKey(FactKind.FixedShip, slot, 100 + m), 1));
                    text = $"固定船入隊：槽 {slot} ← 船型 {100 + m}（停 {k.TownName(town)}）";
                    break;
                }
            case 5:
                writes.Add(new(new FactKey(FactKind.Other, 0, OtherFact.Date), -1));
                text = $"過 {word & 0xFFFF} 天";
                break;
            case 6:
                {
                    int person = b2, kind = low >> 8, v = low & 0xFF;
                    if (kind is >= 6 and <= 9) tags |= EffectTag.PersonAttrUnverified;
                    if (person >= 235)
                    {
                        text = $"人物屬性（人物 {person} ≥ 235 不做）";
                        break;
                    }
                    switch (kind)
                    {
                        case 7 or 8 or 9 when v < ItemCount:
                            writes.Add(new(new FactKey(FactKind.PersonEquip, person, v), 1));
                            text = $"{k.PersonName(person)} 持有 {k.ItemName(v)}（裝備格 {kind - 7}）";
                            break;
                        case 15 when v == 24:
                            writes.Add(new(new FactKey(FactKind.PersonInForce, person), 0));
                            text = $"{k.PersonName(person)} 離開勢力";
                            break;
                        case 15 when v < 25:
                            writes.Add(new(new FactKey(FactKind.PersonInForce, person), v == player ? 1 : 0));
                            writes.Add(new(new FactKey(FactKind.Other, person, OtherFact.PersonForceId), -1));
                            text = $"{k.PersonName(person)} 勢力 ← {k.ForceName(v)}";
                            break;
                        default:
                            writes.Add(new(new FactKey(FactKind.Other, person, OtherFact.PersonStat), -1));
                            text = $"{k.PersonName(person)} 屬性 kind {kind} 值 {v}";
                            break;
                    }
                    break;
                }
            case 7:
                writes.Add(new(new FactKey(FactKind.Other, sub, OtherFact.ProtagonistFleet), -1));
                if (sub == 4) tags |= EffectTag.RepairFleet;
                text = sub switch
                {
                    0 => $"主角艦隊裝卸貨（商品 {b2}、數量 {(short)low}）",
                    1 or 2 => "主角艦隊補給補滿",
                    3 => $"主角艦隊水手 {(short)low}%",
                    4 => $"主角艦隊修船 {(short)low}%（7 子 4）",
                    _ => $"主角艦隊 子 {sub}",
                };
                break;
            case 8:
                {
                    string target = (sub & 1) == 1 ? $"{k.ForceName(b2)} 首領" : k.PersonName(b2);
                    writes.Add(new(new FactKey(FactKind.Other, (sub & 1) == 1 ? 1000 + b2 : b2, OtherFact.FleetState), -1));
                    switch (sub)
                    {
                        case 0 or 1:
                            tags |= EffectTag.DisbandFleet;
                            text = $"解散 {target} 的艦隊（首領艦隊重建失敗時該勢力滅亡）";
                            break;
                        case 8 or 9:
                            tags |= EffectTag.ReplaceFleetShip;
                            text = $"替換 {target} 艦隊槽 {(low >> 8) & 7} 的船為船型 {100 + (low & 0xFF)}（8 子 {sub}）";
                            break;
                        default:
                            text = $"{target} 的艦隊 子 {sub}（值 {low}）";
                            break;
                    }
                    break;
                }
            case 9:
                {
                    int force = b2;
                    switch (sub)
                    {
                        case 0:
                            writes.Add(new(new FactKey(FactKind.ForceAlive, force), 0));
                            tags |= EffectTag.DestroyForce;
                            text = $"勢力滅亡：{k.ForceName(force)}（DestroyForce）";
                            break;
                        case 1:
                            writes.Add(new(new FactKey(FactKind.Other, force, OtherFact.ForceGold), -1));
                            text = $"{k.ForceName(force)} 國庫增減";
                            break;
                        case 2:
                            writes.Add(new(new FactKey(FactKind.Other, force, OtherFact.ForceOverlord), -1));
                            text = $"{k.ForceName(force)} 宗主 ← {((low >> 8) == 0xFF ? "無" : k.ForceName(low >> 8))}";
                            break;
                        case 3:
                            writes.Add(new(new FactKey(FactKind.Other, force, OtherFact.ForceDiplomacy), -1));
                            writes.Add(new(new FactKey(FactKind.Other, low >> 8, OtherFact.ForceDiplomacy), -1));
                            text = $"{k.ForceName(force)} 與 {k.ForceName(low >> 8)} 外交狀態 ← {(low & 0xFF) >> 5}";
                            break;
                        case 4:
                            writes.Add(new(new FactKey(FactKind.Other, force, OtherFact.ForceFriendship), -1));
                            text = $"{k.ForceName(force)} 對 {k.ForceName(low >> 8)} 友好度 {(sbyte)(low & 0xFF):+#;-#;0}";
                            break;
                        case 5 or 6:
                            writes.Add(new(new FactKey(FactKind.Other, force, OtherFact.ForcePosture), -1));
                            text = $"{k.ForceName(force)} 戰略態勢[{sub - 5}] ← {low >> 8}";
                            break;
                        case 7:
                            writes.Add(new(new FactKey(FactKind.Other, force, OtherFact.ForceInfluence), -1));
                            text = $"{k.ForceName(force)} 海域 {(low >> 13) & 7} 影響力 ← {(low & 0x1FFF) * 10}";
                            break;
                        default:
                            text = $"勢力 子 {sub}";
                            break;
                    }
                    break;
                }
            case 10:
                {
                    int town = b2;
                    switch (sub)
                    {
                        case 0:
                            writes.Add(new(new FactKey(FactKind.Other, town, OtherFact.TownShare), -1));
                            text = $"{k.TownName(town)} 佔有率：{k.ForceName(low >> 8)} {(sbyte)(low & 0xFF):+#;-#;0}";
                            break;
                        case 1:
                            writes.Add(new(new FactKey(FactKind.Other, town, OtherFact.TownTrend), -1));
                            text = $"{k.TownName(town)} 流行商品 {low >> 8}";
                            break;
                        case 2:
                            {
                                int bit = (low >> 8) & 0xF, v = low & 1;
                                writes.Add(new(new FactKey(FactKind.FacilityOpen, town, bit), v));
                                tags |= v == 1 ? EffectTag.OpenFacility : EffectTag.CloseFacility;
                                text = $"{k.TownName(town)} 設施 {GameKnowledge.FacilityName(bit)} {(v == 1 ? "開" : "關")}";
                                break;
                            }
                        case 3:
                            writes.Add(new(new FactKey(FactKind.ItemHeld, low), 0));
                            text = $"{k.ItemName(low)} 放進 {k.TownName(town)}（公會陳列）";
                            break;
                        case 4:
                            writes.Add(new(new FactKey(FactKind.Other, town, OtherFact.TownFlags), -1));
                            text = $"{k.TownName(town)} 城鎮旗標 |= {low & 0xFF}";
                            break;
                        case 5:
                            writes.Add(new(new FactKey(FactKind.Other, town, OtherFact.TownMarket), -1));
                            text = $"市況事件（選取 {town}）";
                            break;
                        default:
                            text = $"城鎮 子 {sub}";
                            break;
                    }
                    break;
                }
            case 11:
                writes.Add(new(new FactKey(FactKind.Other, sub, OtherFact.Scheme), -1));
                tags |= EffectTag.Scheme;
                text = $"計謀入列（種類 {sub}）";
                break;
            case 12:
                writes.Add(new(new FactKey(FactKind.Variable, (int)((word >> 24) & 3)), -1));
                text = $"暫存槽 {(word >> 24) & 3} 寫入";
                break;
            default:
                text = $"效果類別 {cls}";
                break;
        }
        return new EffectInfo(word, cls, sub, writes, text, tags);
    }
}
