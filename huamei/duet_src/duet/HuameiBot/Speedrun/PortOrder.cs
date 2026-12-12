namespace Uw4.Bot.Speedrun;

/// <summary>顯式港內指令種類（徹底繞開 PortManager.NewVisit 的隱性排程）。</summary>
public enum OrderKind
{
    RemodelShip,
    BuyCustomShip,
    BuyNewShip,
    /// <summary>Shipyard: sell ship TargetShipId (claude line: swap weak hulls for warships).</summary>
    SellShip,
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
    /// <summary>Shipyard dock: give escort TargetShipId an officer captain (picked at the person list, see SpeedrunPortExecutor.PickCaptain).</summary>
    AppointCaptain,
    /// <summary>duet: tavern "喝一杯" once, say yes to the barmaid's second cup (TalkMark 0→1; gift TargetItemId when ≥0).</summary>
    Drink,
    /// <summary>duet: guild letter of goodwill (親善) to force TargetItemId.</summary>
    SendGoodwill,
    /// <summary>duet: deck → person info roster → equip item TargetItemId on person FacilityId.</summary>
    EquipItem,
    /// <summary>claude line: guild menu 3, accept the highest-reward request among kinds listed in Why ("req:0,2,7").</summary>
    AcceptRequest,
    /// <summary>claude line (B money engine): talk to a plaza shop until the 1/10000 "stored item" gift fires (PlazaRules.ShopTalk; no day passes).</summary>
    PlazaFarm,
    /// <summary>claude line: guild menu 1, sell the item TargetItemId (guild price base/10*8; item returns to this town's shelf).</summary>
    GuildSellItem,
    /// <summary>claude line (B influence engine): tavern "treat all" again and again (no day passes; rand(30)==0 gives +1 region
    /// influence) until this region's influence reaches MaxGold (used as the target), keeping ReserveGold.</summary>
    TreatFarm,
    /// <summary>claude line: plaza shop talks (free, no time) until the treat roll lines up (see TreatOffset), then leave.</summary>
    PlazaBurn,
    /// <summary>claude line: tavern plan "壞話" (slander) against force TargetItemId at town DestinationTownId (staff in the flagship's room 19).</summary>
    Slander,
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
    bool SellOnly = false,
    int[]? LoopAhead = null, // trade loop: the next ports in visiting order (buy for the best of them, sell where none ahead pays more)
    bool LiquidateCargo = false);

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

    /// <summary>Military development after the next month start: investment only piles up in MilitaryInvestAccum and is converted
    /// then (TownEconomyRules.ConvertTownInvestAccum / ConvertPool, 10 per band step for a 100% owner, else 20). Investing "to 7,000"
    /// by watching MilitaryDev keeps paying until the month turns (seed 554 put 1M into Havana in one month).</summary>
    public static int MilitaryDevNextMonth(Uw4.Data.World w, int townId)
    {
        Uw4.Data.Town town = w.Towns[townId];
        Uw4.Data.TownForceShare first = town.ForceShares[0];
        int step = first.ForceId != Uw4.Data.Uw4Constants.NO_FORCE && first.SharePercent == 100 ? 10 : 20;
        int value = town.MilitaryDev;
        long amount = town.MilitaryInvestAccum;
        while (amount > 0)
        {
            int band = value / 1000 + 1;
            long unit = (long)band * step;
            long take = System.Math.Min(System.Math.Max(1, amount / unit), (long)band * 1000 - value);
            value += (int)take;
            amount -= take * unit;
        }
        return System.Math.Min(9999, value);
    }
}
