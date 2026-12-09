namespace Uw4.Bot.Graph;

/// <summary>
/// 劇情「事實」的種類：條件字讀、效果字寫的最小世界狀態單位（依 Core 的 EventConditions／EventWorldEffects 對應）。
/// 布林事實的值是 0／1；數值類（金錢、市佔、日期…）一律歸 <see cref="Other"/>，只記「誰改過」不推值。
/// </summary>
public enum FactKind
{
    /// <summary>全域事件旗標 A（0..255）。讀：條件類別 1、觸發旗標集合；寫：效果類別 0、給寶物 0..19 時旗標 29。</summary>
    Flag,

    /// <summary>寶物 A 的 Flags 位元 0（情報／探索目標）。讀：條件類別 2；寫：效果類別 1、效果類別 3 收回時清掉。</summary>
    ItemInfo,

    /// <summary>寶物 A「已取得」（條件類別 4 的結果）。寫：效果類別 3（給／收）、6 kind 7..9（交給人物持有）、10 子 3（放進城鎮）。</summary>
    ItemHeld,

    /// <summary>人物 A 屬玩家勢力（條件類別 3 乙＝254／255）。寫：效果類別 2（入隊／離開）、6 kind 15（改勢力）。</summary>
    PersonInForce,

    /// <summary>人物 A 擔任職務 B（條件類別 3 乙 ≤ 16）。寫：效果類別 2 帶職務入隊。</summary>
    PersonRole,

    /// <summary>勢力 A 存在（CapitalTownId ≠ 98；條件類別 10 種類 0）。寫 0：效果 9 子 0；效果 8 子 0／1 解散首領艦隊且重建失敗。</summary>
    ForceAlive,

    /// <summary>記錄全域序號 A 已完成（前置表、禁止表、4.1）。寫：那筆記錄自己成立。</summary>
    RecordDone,

    /// <summary>事件暫存槽 A（條件類別 13；效果類別 12）。</summary>
    Variable,

    /// <summary>固定船槽 A ＝ 船型 B（條件類別 5；效果類別 4）。</summary>
    FixedShip,

    /// <summary>遺跡 A 已探索（條件類別 14；只有遊戲機制寫）。</summary>
    Ruin,

    /// <summary>城鎮 A 的設施位元 B 開著（效果 10 子 2 寫；進設施掃描種類 7 的前提）。</summary>
    FacilityOpen,

    /// <summary>人物 A 身上裝備寶物 B（條件類別 7 屬性 7..9；效果類別 6 kind 7..9）。</summary>
    PersonEquip,

    /// <summary>其他數值或場景狀態（日期、金錢、佔有率、影響力、人物屬性、艦隊狀態、外交、計謀…）：B 是子分類代號。</summary>
    Other,
}

/// <summary>事實鍵：種類＋兩個參數（意義依種類）。</summary>
public readonly record struct FactKey(FactKind Kind, int A, int B = 0)
{
    public bool IsBoolean => Kind != FactKind.Other && Kind != FactKind.Variable;

    public override string ToString() => $"{Kind}({A},{B})";
}

/// <summary>Other 事實的子分類（FactKey.B）。A 是主體編號（人物、勢力、城鎮…；沒有主體時 0）。</summary>
public static class OtherFact
{
    public const int Random = 1;
    public const int Date = 2;
    public const int PersonStat = 3;
    public const int RoleOccupied = 4;
    public const int FleetCargo = 5;
    public const int FleetState = 6;
    public const int ForceGold = 7;
    public const int ForceOverlord = 8;
    public const int ForceDiplomacy = 9;
    public const int ForceFriendship = 10;
    public const int ForceInfluence = 11;
    public const int ForcePosture = 12;
    public const int TownShare = 13;
    public const int TownTrend = 14;
    public const int TownMarket = 15;
    public const int Scheme = 16;
    public const int Always = 17;
    public const int PersonForceId = 18;
    public const int DaysPassed = 19;
    public const int TownFlags = 20;
    public const int ProtagonistFleet = 21;
}
