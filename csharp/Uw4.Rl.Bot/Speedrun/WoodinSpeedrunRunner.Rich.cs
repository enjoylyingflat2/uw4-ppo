using System;
using System.Collections.Generic;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_RICH=1 (only with a huge treasury, e.g. UW4SR_START_GOLD=99990000): play like a rich human.
/// - no trading at all (every TradeSingleVisit costs a day);
/// - sea-area influence is bought, not waited for: at every port we (will) hold at least 80% of, pour development into the
///   investment pools (commercial + military, 20 bags a day). The pools turn into development on the 1st of the month and the
///   top shareholders get share x gain / 2000 influence (TownEconomyRules.ConvertTownInvestAccum), so a fully owned port gives
///   about 30-45 influence per invest day instead of sailing around for free share;
/// - no war on Espinosa #12 in Africa (his blockade of Sofala/Cape Town cost s11 370 days);
/// - Saeki hunt with five rapid-fire warships (4 gun rooms, no cargo) and x2 crew.
/// Notes and before/after: docs/claude_line/P_有錢版對照主人.md.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private bool Rich => SpeedrunFlags.Rich && _bs.Gold >= 5_000_000;

    /// <summary>Rapid-fire warships wanted before the Saeki hunt: rich refits all five at Hangzhou (more guns, shorter fights).</summary>
    private int RapidGoal => Rich ? 5 : 3;

    /// <summary>Rich, Africa: stay out of every port Espinosa #12 holds while at peace with him. An NPC declares war on any force
    /// sharing one of its ports when friendship is below 20 (ForceMonthlyAiRules.SectionC); #12's war then shuts Sofala/Cape Town,
    /// and Sofala is where E221 (#183) plays. s11 rich v1: war d1039, truce only on d1668.</summary>
    private bool RichAvoidsTown(int town)
        => Rich && _phase == 5 && !AtWar(12) && _planner.Share(town) <= 0
        && Array.Exists(W.Towns[town].ForceShares, s => s.ForceId == 12 && s.SharePercent > 0);

    /// <summary>Rich combat crew for the Saeki hunt: required x 2, capped at capacity (5 x base + required, ShipRules.MaxCrewCapacity).
    /// Fleet power is (hull + 2 x sailors) x fire factor (WarPower). No crew rooms: sailors never leave, and every extra sailor
    /// eats water and food for the rest of the game (s11: crew rooms + x2 crew left 9-15 days of range, Luanda -> Cape bounced 500 days).</summary>
    private const double RichCombatCrew = 2.0;

    /// <summary>Rich warship: 4 gun rooms (rapid-fire kite needs 3+); every other refittable room (crew/gun/supply/cargo/extra)
    /// a supply room: no trade, so no cargo. Slots 24+ never take guns (RemodelSession.CycleRoom forbids guns in the medium/large
    /// extra slots 24/30).</summary>
    private static byte[] RichWarshipCabins(byte[] cur)
    {
        byte[] res = (byte[])cur.Clone();
        int guns = 0;
        for (int i = 0; i < res.Length; i++)
        {
            if (res[i] is not (7 or 8 or 9 or 10 or 21 or 22)) continue;
            if (guns < 4 && i < 24) { res[i] = 8; guns++; }
            else res[i] = 9;
        }
        return res;
    }

    /// <summary>Influence the player gets in this sea area at the next month start from the towns' current investment pools.</summary>
    private int PendingInfluence(int region)
    {
        int sum = 0;
        for (int t = 0; t < W.Towns.Length && t < Uw4Constants.TOWN_COUNT; t++)
        {
            if (!TownQueries.IsActive(W, t) || TownQueries.RegionOf(W, t) != region) continue;
            Town tw = W.Towns[t];
            int share = _planner.Share(t);
            if (share <= 0 || (tw.EconomyInvestAccum == 0 && tw.MilitaryInvestAccum == 0)) continue;
            int step = tw.ForceShares[0].ForceId != Uw4Constants.NO_FORCE && tw.ForceShares[0].SharePercent == 100 ? 10 : 20;
            int gain = ConvertPoolSim(tw.EconomyDev, tw.EconomyInvestAccum, step) - tw.EconomyDev
                + ConvertPoolSim(tw.MilitaryDev, tw.MilitaryInvestAccum, step) - tw.MilitaryDev;
            sum += share * gain / 2000;
        }
        return sum;
    }

    /// <summary>Same as TownEconomyRules.ConvertPool (each 1000 points a band, a point costs band x step).</summary>
    private static int ConvertPoolSim(int value, uint pool, int step)
    {
        long amount = pool;
        while (amount > 0)
        {
            int band = value / 1000 + 1;
            long unit = (long)band * step;
            long take = Math.Min(Math.Max(1, amount / unit), (long)band * 1000 - value);
            value += (int)take;
            amount -= take * unit;
        }
        return Math.Min(9999, value);
    }

    /// <summary>Rich: pour development into this port while the sea area's influence (now + next month) is below target.
    /// The executor only lifts the share cap for "衝發展" commercial bags at 80%+ share, so queue it after the share buy.</summary>
    private void RichPump(int town, int region, int target, List<PortOrder> orders, bool contractedHere)
    {
        if (!Rich) return;
        int share = _planner.Share(town);
        int expected = Math.Min(100, share + AvailableShareRoom(town));
        if ((share <= 0 && !contractedHere) || expected < 80) return;
        int deficit = target - W.Forces[W.PlayerForceId].SeaAreaInfluence[region] - PendingInfluence(region);
        if (deficit <= 0) return;
        int days = Math.Clamp(deficit / 60, 1, 4);
        if (W.Towns[town].EconomyDev < 9900)
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"rich 衝發展 eco({_bs.TownName(town)},缺{deficit})", maxBags: days * 20, reserveGold: 1_000_000));
        if (W.Towns[town].MilitaryDev < 9900 && !SpeedrunGuards.IsMilitaryInvestForbidden(town))
            orders.Add(NewOrder(town, OrderKind.InvestMil, $"rich pump mil({_bs.TownName(town)},缺{deficit})", maxBags: days * 20, reserveGold: 1_000_000));
    }
}
