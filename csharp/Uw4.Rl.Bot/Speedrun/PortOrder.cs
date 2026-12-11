namespace Uw4.Bot.Speedrun;

/// <summary>顯式港內指令種類（徹底繞開 PortManager.NewVisit 的隱性排程）。</summary>
public enum OrderKind
{
    RemodelShip,
    BuyCustomShip,
    BuyNewShip,
    RepairAll,
    ContractTown,
    InvestEco,
    InvestMil,
    TradeSingleVisit,
    RecruitSailors,
    CrewAlloc,
    ApplyDeck,
    GuildBuyItem,
    SendDeclareWar,
    SendTruce,
    RestAtInn,
    EnterFacility,
    Depart,
    TreatAll,
    GuildSellItem,
}

/// <summary>Indian Ocean equipment-treasure intel chain (TavernCargoRules.Rumors.cs TryTreatEquipmentRumor):
/// region-3 items of category 2..4, heard one at a time in ascending BonusValue (newgame_5: 43,23,29,37,45,58,63,65,70;
/// #36 starts already heard). Hearing needs hero SeaExp+TradeExp >= Bonus*250.</summary>
public static class TreasureChain
{
    public static readonly int[] Items = { 36, 53, 28, 60, 110, 71, 77, 126, 85 };
}

public enum DeckTemplate
{
    SailTrade,
    Combat,
}

/// <summary>
/// 單筆顯式港內指令：明確規範對象、預算、上限天數與完成原因，杜絕舊框架暗中插隊。
/// </summary>
public sealed record PortOrder(
    int OrderId,
    int TownId,
    OrderKind Kind,
    string Why,
    int TargetShipId = -1,
    byte[]? DesiredCabins = null,
    byte[]? DesiredSails = null,
    int? DesiredHullFlags = null,
    int? DesiredCannonId = null,
    int FacilityId = -1,
    int TargetItemId = -1,
    int MaxBags = 20,
    long MaxGold = 0,
    long ReserveGold = 12000,
    bool AllowTreatAll = true,
    int DestinationTownId = -1,
    DeckTemplate DeckMode = DeckTemplate.SailTrade,
    int MaxDays = 15,
    bool AllowAutoSail = true,
    int DestX = -1,
    int DestY = -1,
    double CrewFactor = 1.08,
    bool SellOnly = false);

public sealed record OrderReceipt(
    int OrderId,
    OrderKind Kind,
    bool Completed,
    long DaysElapsed,
    long GoldDelta,
    string Note);

/// <summary>全路線統一硬規則護欄（覆蓋所有投資、解怒與未來的 RL 動作）。</summary>
public static class SpeedrunGuards
{
    /// <summary>主人與 GPT 審查單一硬規則：亞丁 (#39) 與索哥德拉 (#76) 全程嚴格禁止軍事投資。</summary>
    public static bool IsMilitaryInvestForbidden(int townId) => townId is 39 or 76;

    /// <summary>必留主隊核心人物：伍丁 #5、哈希姆 #35、查理 #21、謝爾 #37、米哈易爾 #88（絕不外派地方艦隊）。</summary>
    public static bool IsProtectedCompanion(int personId) => personId is 5 or 35 or 21 or 37 or 88;
}
