using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_NORM_FIX=1, normal money only (docs/claude_line/AG_正常資金.md).
///   P7 -> P8 with 3 rapid ships when the saving loop runs (UW4SR_SAVE_GOLD): P7 traded 120-990 days for the 4th refit
///       (normal s11 173, s14 140, s3 990) at 3-4k/day, the saving loop earns 5-6k/day and passes a yard anyway, so the 4th
///       ship is refitted there out of the savings (NormRefit), or after the saving at the nearest 7,000 yard (NormRefitTrip).
///   #192 pickup heads back into the North Sea (Gate1B), so the saving always runs (s6 sailed for Pernambuco, docked at
///       Lisbon, skipped the saving and spent 2,444 days of P8 on 44k gold).
///   P7: the 4th-ship purchase no longer books refit money for ships the fleet does not have (s3: 2 rapid ships, 480k gold,
///       queued three refits for nobody and never bought a hull for 990 days).
///   Saving right after #192: a truce letter to every force still at war (NormTruce).
///   P5: E124 done and Sofala held by #12 at war: dock there anyway as rich play does (Gate2; s1 sent 50 truce letters from
///       Sao Jorge over 370 days).
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private bool NormOn => SpeedrunFlags.NormFix && !Rich;
    private bool NormSaveOn => NormOn && SpeedrunFlags.SaveGold > 0;
    private long _normTripStart = -1;

    private bool UsableNsYard(int t) => Array.IndexOf(NorthSeaTowns, t) >= 0 && (W.Towns[t].FacilityBitmask & (1u << 2)) != 0
        && W.Towns[t].MilitaryDev >= 7000 && !IsHostileExclusiveTown(t);

    /// <summary>P8 in the North Sea with under 4 rapid ships: refit (or buy) at a 7,000 yard once 300k is in hand; at the chosen yard
    /// below 7,000, raise it. True when a refit or purchase was queued.</summary>
    private bool NormRefit(int town, List<PortOrder> orders)
    {
        int rapid = CountRapidGunShips();
        if (rapid >= 4 || _bs.Gold < 300_000) return false;
        if (!UsableNsYard(town))
        {
            if (town == PickNorthSeaShipyard() && Array.IndexOf(NorthSeaTowns, town) >= 0 && _planner.Share(town) > 0
                && W.Towns[town].MilitaryDev < 7000 && !SpeedrunGuards.IsMilitaryInvestForbidden(town))
            {
                int bags = 100;
                if (Norm4On)
                {
                    int bagCost = R.Palace.MilitaryStep(town);
                    bags = (int)Math.Min(bags, (Norm3RaiseCost(town) + bagCost - 1) / bagCost);
                }
                if (bags > 0)
                    orders.Add(NewOrder(town, OrderKind.InvestMil, $"NORM yard to 7000 ({_bs.TownName(town)}, now {W.Towns[town].MilitaryDev})", maxBags: bags, reserveGold: 200_000));
            }
            return false;
        }
        bool upgradable = _bs.PlayerShips.Any(s => !(s.CannonId >= 5 && s.RoomTypes.Count(r => r == 8) >= 3));
        if (upgradable)
        {
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "NORM sell before refit", destinationTownId: town, reserveGold: 0, sellOnly: true));
            EnqueueRapidFireUpgrade(orders, maxNew: 4 - rapid, townId: town);
            orders.Add(NewOrder(town, OrderKind.RecruitSailors, "NORM refit crew", allowTreatAll: true, crewFactor: 1.10));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, "NORM refit crew alloc", crewFactor: 1.10));
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, "NORM refit deck", deckMode: DeckTemplate.SailTrade));
        }
        else if (_bs.ShipCount < 5)
        {
            // a #15 ship of the line has 3 gun rooms (the next visit only swaps in the rapid-fire gun, ~70k)
            int type = W.Towns[town].MilitaryDev >= 2500 ? 15 : 8;
            orders.Add(NewOrder(town, OrderKind.BuyNewShip, $"NORM buy warship (type={type})", targetShipId: type, reserveGold: 100_000));
            orders.Add(NewOrder(town, OrderKind.RecruitSailors, "NORM new ship crew", allowTreatAll: true, crewFactor: 1.10));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, "NORM new ship crew alloc", crewFactor: 1.10));
        }
        else return false;
        if (_log.Count < 4000) _log.Add($"[NORM] d{_bs.ElapsedDays} refit at {_bs.TownName(town)} rapid={rapid} gold={_bs.Gold:N0}");
        return true;
    }

    /// <summary>Saving in the North Sea right after #192: P7's wars are still on (the truce letters P7 sent are pending or were
    /// never sent), so every leg met a fleet (v1 s11: 16 battles, 2,693/day against 5,024 when P8 started at peace). One truce
    /// letter per guild visit until no force is at war (#18/#19 are not at war yet).</summary>
    private void NormTruce(int town, List<PortOrder> orders)
    {
        if (Array.IndexOf(NorthSeaTowns, town) < 0) return;
        for (int f = 0; f < W.Forces.Length; f++)
            if (f is not (18 or 19) && AtWar(f) && TryQueueGuildTruce(town, orders, f)) return;
    }

    /// <summary>After the saving, still under 4 rapid ships: sail to the yard (and between it and a neighbour while it reaches
    /// 7,000 at a month start), for at most 150 days; then cross anyway.</summary>
    private bool NormRefitTrip(int town, List<PortOrder> orders)
    {
        if (CountRapidGunShips() >= 4 || Array.IndexOf(NorthSeaTowns, town) < 0) return false;
        if (orders.Any(o => o.Kind is OrderKind.RemodelShip or OrderKind.BuyNewShip)) return false; // refit queued here: cross after it
        if (_normTripStart < 0) _normTripStart = _bs.ElapsedDays;
        if (_bs.ElapsedDays - _normTripStart > 150) return false;
        int yard = NorthSeaTowns.Where(UsableNsYard).OrderBy(t => _planner.Days(town, t)).DefaultIfEmpty(PickNorthSeaShipyard()).First();
        int dest = yard != town ? yard
            : NorthSeaTowns.Where(t => t != town && _planner.Share(t) > 0 && !IsHostileExclusiveTown(t)).OrderBy(t => _planner.Days(town, t)).DefaultIfEmpty(-1).First();
        if (dest < 0) return false;
        if (_planner.Share(town) > 0 && (_planner.Share(dest) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"NORM trade -> {_bs.TownName(dest)}", destinationTownId: dest, reserveGold: 15000));
        orders.Add(NewOrder(town, OrderKind.Depart, $"NORM refit trip -> {_bs.TownName(dest)}", destinationTownId: dest, allowAutoSail: true));
        LogPort(town, "P8", dest, orders, $"NORM refit trip rapid={CountRapidGunShips()} yard={_bs.TownName(yard)} mil={W.Towns[yard].MilitaryDev}");
        return true;
    }
}
