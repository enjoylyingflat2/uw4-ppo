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

    /// <summary>Rich de-anger: each palace military investment clears the angry flag when bags >= roll(0..99), at most 20 bags a
    /// transaction (PalaceRules.cs:15, :164-170), one day each; the executor stops as soon as the flag is gone. One 20-bag try per
    /// visit made Hamburg (guild closed, E179 #162) cost six London-Hamburg round trips (s11 rich d1545-d1645).</summary>
    private int RichDeAngerBags(int normal) => Rich ? 400 : normal;

    /// <summary>Rich, P0: still looping the Persian Gulf until Basra's rapid-fire refit is done (gives up on day 100).</summary>
    private bool RichWaitsBasraRapid => Rich && _phase == 0 && CountRapidGunShips() < RapidGoal && _bs.ElapsedDays < 100;

    /// <summary>Rich, P0 at Basra: the rapid-fire cannon (#5) needs a shipyard town with military 7000
    /// (data/cannons.json remodel_required_military_dev, ShipyardRules.AvailableCannonTypesCount). Basra (shipyard + palace, mil 3600)
    /// is where we start and the Gulf loop comes back to it, so pour military into it on day 0 (pool converts on the 1st, day 31,
    /// TownEconomyRules.cs:124-131) and refit all five ships there. The Saeki hunt then needs no Hangzhou detour
    /// (s11 before: Hangzhou mil 3800 -> 9999 and refits took d237-d285, then free-share pumping to Osaka/Nagasaki until d421).</summary>
    private void RichBasraRapid(List<PortOrder> orders)
    {
        if (!Rich || CountRapidGunShips() >= RapidGoal) return;
        if (W.Towns[38].MilitaryDev >= 7000)
        {
            EnqueueRapidFireUpgrade(orders, RapidGoal - CountRapidGunShips(), townId: 38);
            // EARLY_FIX: leave Basra with the x2 Saeki crew. Manila's tavern (the P2 combat recruit) gave the flagship 144-224
            // sailors after 14 days in port; Basra recruits it during the cannon swaps (3 seeds: P2 ends 399 vs 453 days on average).
            double crew = SpeedrunFlags.EarlyFix ? RichCombatCrew : 1.05;
            orders.Add(NewOrder(38, OrderKind.RecruitSailors, "rich rapid refit crew", allowTreatAll: true, crewFactor: crew));
            orders.Add(NewOrder(38, OrderKind.CrewAlloc, "rich rapid refit crew alloc", crewFactor: crew));
            return;
        }
        if (SpeedrunGuards.MilitaryDevNextMonth(W, 38) >= 7000) return;
        if (_planner.Share(38) <= 0 && AvailableShareRoom(38) > 0)
            orders.Add(NewOrder(38, OrderKind.ContractTown, "rich Basra contract", maxBags: 20, reserveGold: 1_000_000));
        orders.Add(NewOrder(38, OrderKind.InvestMil, "rich shipyard mil 7000 (Basra)", maxBags: 400, reserveGold: 1_000_000));
    }

    /// <summary>Rich and the rapid-fire fleet is already built (Basra): Hangzhou's military 7000 is no longer needed.</summary>
    private bool RichRapidReady => Rich && CountRapidGunShips() >= RapidGoal;

    /// <summary>Saeki towns: E154 plays at the pier of Brunei 48 / Manila 49 / Manado 93 (data/event_all_triggers_5.json trg[153], flag4).</summary>
    private static readonly int[] SaekiPierTowns = { 48, 49, 93 };

    /// <summary>Rich P1 leaving Jiadin: with the fleet ready, Saeki first (Manila pier E154, he is usually docked there), else East Asia.</summary>
    private int RichNextAfterJiadin()
        => RichRapidReady && !OwnsItem(188) && !Played(154) ? 49 : 56;

    /// <summary>Rich P2: with the rapid-fire fleet ready, #188 (Saeki) comes before any East Asia share or influence work:
    /// E125 needs East Asia influence 2000 only after #188, and Saeki gets stronger every year (E154). -1 = no opinion.</summary>
    private int RichSaekiFirst(int town)
    {
        if (!RichRapidReady || OwnsItem(188) || 4 >= W.Fleets.Length) return -1;
        if (!Played(154)) return Array.IndexOf(SaekiPierTowns, town) >= 0 ? 56 : 49;
        int docked = W.Fleets[4].CurrentTownId;
        if (docked >= Uw4Constants.TOWN_COUNT) return -1;
        return docked == town ? 56 : docked;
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
        (int eco, int mil) = SpeedrunFlags.EarlyFix ? RichPumpDays(town, expected, deficit) : (days, days);
        // no day worth RichPumpMinRate here: still the old small pump (s31 P3 sat at 1,963/2,000 for 900 days with nothing queued)
        if (eco + mil == 0) (eco, mil) = (days, days);
        if (W.Towns[town].EconomyDev < 9900 && eco > 0)
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"rich 衝發展 eco({_bs.TownName(town)},缺{deficit})", maxBags: eco * 20, reserveGold: 1_000_000));
        if (W.Towns[town].MilitaryDev < 9900 && !SpeedrunGuards.IsMilitaryInvestForbidden(town) && mil > 0)
            orders.Add(NewOrder(town, OrderKind.InvestMil, $"rich pump mil({_bs.TownName(town)},缺{deficit})", maxBags: mil * 20, reserveGold: 1_000_000));
    }

    /// <summary>EARLY_FIX: invest days (20 bags each, one day per transaction) to cover the influence deficit at the next month
    /// start from this one port, at most RichPumpMaxDays. The fixed 4+4 days per visit (about 130-260 a month) made the bot
    /// sail between two ports for months: West Africa 480 -> 1256 took d808-d917 (s31), East Asia 2000 three ticks after Saeki.
    /// Each day goes to the pool (commercial or military) with the larger development gain: a bag is dev/2 gold, a point costs
    /// band x step (10 for a sole owner, 20 otherwise), and the top shareholders get share x gain / 2000 (ConvertTownInvestAccum).</summary>
    private (int Eco, int Mil) RichPumpDays(int town, int share, int deficit)
    {
        Town tw = W.Towns[town];
        int step = share >= 100 ? 10 : 20;
        long eBag = 20L * Math.Max(1, tw.EconomyDev / 2), mBag = 20L * Math.Max(1, R.Palace.MilitaryStep(town));
        bool ecoOk = tw.EconomyDev < 9900, milOk = tw.MilitaryDev < 9900 && !SpeedrunGuards.IsMilitaryInvestForbidden(town);
        int Gain(int dev, uint pool, long bag, int d) => ConvertPoolSim(dev, (uint)Math.Min(uint.MaxValue, pool + d * bag), step) - dev;
        int e = 0, m = 0;
        while (e + m < RichPumpMaxDays)
        {
            int ge = ecoOk ? Gain(tw.EconomyDev, tw.EconomyInvestAccum, eBag, e + 1) - Gain(tw.EconomyDev, tw.EconomyInvestAccum, eBag, e) : 0;
            int gm = milOk ? Gain(tw.MilitaryDev, tw.MilitaryInvestAccum, mBag, m + 1) - Gain(tw.MilitaryDev, tw.MilitaryInvestAccum, mBag, m) : 0;
            // a day must still be worth RichPumpMinRate influence: a bag is dev/2 gold, so a low-development port converts a day
            // into far fewer points (s31 with a 30-day cap: 30 days at Madagascar and 30 at Luanda gave about +600)
            if (share * Math.Max(ge, gm) / 2000 < RichPumpMinRate) break;
            if (ge >= gm) e++; else m++;
            int got = share * (Gain(tw.EconomyDev, tw.EconomyInvestAccum, eBag, e) - Gain(tw.EconomyDev, tw.EconomyInvestAccum, eBag, 0)
                + Gain(tw.MilitaryDev, tw.MilitaryInvestAccum, mBag, m) - Gain(tw.MilitaryDev, tw.MilitaryInvestAccum, mBag, 0)) / 2000;
            if (got >= deficit + RichPumpMargin) break;
        }
        return (e, m);
    }

    /// <summary>EARLY_FIX (P0-P7): inn rest only from fatigue 50. Sailors are lost only at 100 (FleetDailyRules), each port day
    /// takes 2-6 off anyway, and a rest costs a day; the old limits (20-35) rested at almost every port.</summary>
    private int InnFatigue(int normal) => SpeedrunFlags.EarlyFix && _phase <= 7 ? Math.Max(normal, 50) : normal;

    /// <summary>Most invest days one RichPump visit queues.</summary>
    private const int RichPumpMaxDays = 30;

    /// <summary>Influence RichPumpDays aims above the deficit: shares and other forces' growth move the conversion, and an exact
    /// aim left s11 P3 at 1,938-1,960 of 2,000 for 1,500 days (the next ports it picked had no 80% share to pump).</summary>
    private const int RichPumpMargin = 150;

    /// <summary>Least influence a pump day must add (a sole owner at development 9,000 gets about 45, at 1,000 about 25; an 88% share
    /// converts at double price: West Africa's Cape Verde about 15, so there the war on #11 has to close the gap).</summary>
    private const int RichPumpMinRate = 10;
}
