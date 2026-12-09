using Uw4.Bot.Harness;
using Uw4.Bot.Nav;

namespace Uw4.Bot.Player;

/// <summary>戰術目標的種類（Phase 3 的 HTN 會把高階任務拆成這些）。</summary>
public enum GoalKind
{
    /// <summary>去某港（可指定要進的設施，例如去酒館觸發劇情）。</summary>
    GoToTown,

    /// <summary>去某海面座標（找遺跡、補給村、劇情海域）。</summary>
    GoToSeaCoord,

    /// <summary>跑商賺錢、順便成長（Phase 2 的預設）。</summary>
    TradeAndGrow,

    /// <summary>探索附近還沒發現的港。</summary>
    ExploreNearbyPorts,

    /// <summary>升級艦隊（買船、補水手）。</summary>
    UpgradeFleet,

    /// <summary>為勢力作戰或投資（Phase 3 以後）。</summary>
    FightOrInvestForce,
}

/// <summary>
/// 目標的決定：下一段要去哪、為什麼、分數（多個目標同時想做事時取分數最高者）。
/// FacilityId 有值＝到港後先進這個設施（劇情事件常掛在酒館、王宮）。
/// </summary>
public sealed record GoalDecision(GoalKind Kind, SeaDestination? Destination, double Score, string Reason)
{
    public int? FacilityId { get; init; }

    /// <summary>出港前要在本港買的商品（TradeAndGrow 才有；商品編號 → 目的港的預估賣價）。</summary>
    public IReadOnlyDictionary<int, uint>? BuyHere { get; init; }

    /// <summary>目標已完成（例如已到目的港）。</summary>
    public bool Done { get; init; }
}

/// <summary>
/// 戰術目標介面：每次在港（或海上沒有目的地）時被詢問一次。
/// Phase 3 的 L3 HTN 會產生 GoToTown／GoToSeaCoord 等實作並插進 BasePlayer.Goals 的最前面（分數給高），
/// 就能覆蓋預設的跑商行為，而不必改 PortManager／SeaNavigator。
/// </summary>
public interface ITacticalGoal
{
    string Name { get; }

    /// <summary>評估這個目標此刻想做什麼；不想做事回 null。</summary>
    GoalDecision? Evaluate(PlayerContext ctx);
}

/// <summary>目標評估時拿得到的東西（唯讀）：殼、導航、規劃器、目前所在港。</summary>
public sealed record PlayerContext(BotSession Session, SeaNavigator Navigator, TradePlanner Planner, int CurrentTown);

/// <summary>去指定港（可指定設施）。到港即完成。</summary>
public sealed class GoToTownGoal(int townId, int? facilityId = null, double score = 1e9) : ITacticalGoal
{
    public string Name => $"GoToTown({townId})";

    public GoalDecision? Evaluate(PlayerContext ctx)
    {
        if (ctx.CurrentTown == townId)
            return new GoalDecision(GoalKind.GoToTown, null, score, "已到達") { Done = true, FacilityId = facilityId };
        return new GoalDecision(GoalKind.GoToTown, SeaDestination.Town(ctx.Session.World, townId, Name), score, Name) { FacilityId = facilityId };
    }
}

/// <summary>去指定海面座標。</summary>
public sealed class GoToSeaCoordGoal(int x, int y, double score = 1e9) : ITacticalGoal
{
    public string Name => $"GoToSeaCoord({x},{y})";

    public GoalDecision? Evaluate(PlayerContext ctx)
        => new(GoalKind.GoToSeaCoord, new SeaDestination(null, x, y, Name), score, Name);
}

/// <summary>跑商賺錢（交給 TradePlanner 挑路線）。</summary>
public sealed class TradeAndGrowGoal : ITacticalGoal
{
    public string Name => "TradeAndGrow";

    public GoalDecision? Evaluate(PlayerContext ctx) => ctx.Planner.PlanTrade(ctx.CurrentTown);
}

/// <summary>探索附近的未知港：已知港太少時分數高，讓開局只認識少數港的主角自然開圖。</summary>
public sealed class ExploreNearbyPortsGoal : ITacticalGoal
{
    public string Name => "ExploreNearbyPorts";

    public GoalDecision? Evaluate(PlayerContext ctx) => ctx.Planner.PlanExplore(ctx.CurrentTown);
}

/// <summary>擴張佔有率：去可簽合約的港（佔有率 0 的港不能交易，這是跑商能做大的前提）。</summary>
public sealed class ExpandShareGoal : ITacticalGoal
{
    public string Name => "ExpandShare";

    public GoalDecision? Evaluate(PlayerContext ctx) => ctx.Planner.PlanExpand(ctx.CurrentTown);
}

/// <summary>升級艦隊：想買船而本港沒有造船廠時，去最近有造船廠的港。</summary>
public sealed class UpgradeFleetGoal : ITacticalGoal
{
    public string Name => "UpgradeFleet";

    public GoalDecision? Evaluate(PlayerContext ctx) => ctx.Planner.PlanUpgradeFleet(ctx.CurrentTown);
}

/// <summary>修船：船傷了而本港沒有造船廠 → 去最近有造船廠的港（分數高於主線）。</summary>
public sealed class RepairGoal : ITacticalGoal
{
    public string Name => "Repair";

    public GoalDecision? Evaluate(PlayerContext ctx) => ctx.Planner.PlanRepair(ctx.CurrentTown);
}
