using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_NORM3_FIX=1 on top of NORM_FIX, normal money only (docs/claude_line/AI_正常資金3.md).
///   P7 with fewer than 3 rapid-fire ships and 4+ ships: save for the ship instead of investing influence, then sail to the yard
///       and refit there. No North Sea yard has military 7,000 when P7 starts (they sit at 2,700-4,800), so the yard is the one
///       cheapest to bring to 7,000; its military is raised first. Normal s1: P7 sat 2,247 days with 2 rapid ships, every 80k going
///       into influence; claude-norm2 only stopped the investing and s11 never sailed to a yard.
///   (A P2 Saeki "fight only when ready" part was tried and dropped: no gain, more fights; see the doc.)
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private bool Norm3On => SpeedrunFlags.Norm3Fix && NormOn;
    private bool _norm3Saving;

    /// <summary>P7 yard pool: the North Sea and Seville (on the way north).</summary>
    private static readonly int[] Norm3YardPool = { 4, 1, 0, 3, 2, 5, 6, 9, 8, 7, 10, 13 };

    private bool IsRapid(Ship s) => s.CannonId >= 5 && s.RoomTypes.Count(r => r == 8) >= 3;

    /// <summary>Gold the military pool still needs to put the yard at 7,000 next month start (same bands as Core
    /// TownEconomyRules.ConvertTownInvestAccum: a point costs band x 20, band x 10 in a 100% held port).</summary>
    private long Norm3RaiseCost(int t)
    {
        int v = SpeedrunGuards.MilitaryDevNextMonth(W, t);
        TownForceShare f = W.Towns[t].ForceShares[0];
        int step = f.ForceId != Uw4Constants.NO_FORCE && f.SharePercent == 100 ? 10 : 20;
        long c = 0;
        while (v < 7000)
        {
            int band = v / 1000 + 1, to = Math.Min(7000, band * 1000);
            c += (long)(to - v) * band * step;
            v = to;
        }
        return c;
    }

    /// <summary>Gold for one more rapid ship at a 7,000 yard: the cannon swap on a 3-gun hull (~70k), a full refit (~150k),
    /// or a #15 ship of the line (~130k) and its swap.</summary>
    private long Norm3ShipCost()
    {
        var plain = _bs.PlayerShips.Where(s => !IsRapid(s)).ToList();
        if (plain.Any(s => s.RoomTypes.Count(r => r == 8) >= 3)) return 85_000;
        if (plain.Count > 0) return 155_000;
        return 215_000;
    }

    /// <summary>The yard for the P7 rebuild: the nearest one at 7,000, else the one cheapest to raise (gold plus 4,000 a sailing day)
    /// among yards we hold or can contract a share of. -1 if none.</summary>
    private int Norm3Yard(int town)
    {
        bool Usable(int t) => TownQueries.IsActive(W, t) && (W.Towns[t].FacilityBitmask & (1u << 2)) != 0 && !IsHostileExclusiveTown(t);
        int ready = Norm3YardPool.Where(t => Usable(t) && W.Towns[t].MilitaryDev >= 7000)
            .OrderBy(t => _planner.Days(town, t)).DefaultIfEmpty(-1).First();
        if (ready >= 0) return ready;
        return Norm3YardPool.Where(t => Usable(t) && !SpeedrunGuards.IsMilitaryInvestForbidden(t) && (_planner.Share(t) > 0 || AvailableShareRoom(t) > 0))
            .OrderBy(t => Norm3RaiseCost(t) + _planner.Days(town, t) * 4000).DefaultIfEmpty(-1).First();
    }

    /// <summary>Gold kept for the next rapid ship while P7 is short of one (free-share contracts may spend the rest).</summary>
    private long Norm3Keep => _norm3Saving ? Norm3ShipCost() + 20_000 : 0;

    /// <summary>P7, under 3 rapid ships: true while the rebuild owns the money (the caller then skips development and yard
    /// investing elsewhere, and keeps Norm3Keep in free-share contracts). At the yard: everything above the ship money raises its
    /// military (influence too), and at 7,000 the refit/buy. Sails for the yard (nextDest) once there is work for that money.</summary>
    private bool Norm3P7Rebuild(int town, List<PortOrder> orders, out int nextDest)
    {
        nextDest = -1;
        // 3 ships or fewer: the old rebuild (Gate3 section 3) buys hulls first; saving with a small fleet earns nothing and loses
        // the rest to pirates (normal s3: 4 ships down to the flagship while saving, captured, game over)
        if (!Norm3On || CountRapidGunShips() >= 3 || _bs.ShipCount <= 3) return false;
        int yard = Norm3Yard(town);
        if (yard < 0) return false;
        long shipCost = Norm3ShipCost();
        long raise = W.Towns[yard].MilitaryDev >= 7000 ? 0 : Norm3RaiseCost(yard);
        long spare = _bs.Gold - shipCost - 20_000;
        long need = raise + shipCost + 20_000;
        if (town == yard)
        {
            if (W.Towns[yard].MilitaryDev >= 7000)
            {
                if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                    orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "NORM3 sell before refit", destinationTownId: town, reserveGold: 0, sellOnly: true));
                bool plain = _bs.PlayerShips.Any(s => !IsRapid(s));
                if (plain && _bs.Gold >= shipCost)
                    EnqueueRapidFireUpgrade(orders, maxNew: 3 - CountRapidGunShips(), townId: town);
                else if (!plain && _bs.ShipCount < 5 && _bs.Gold >= 130_000)
                    orders.Add(NewOrder(town, OrderKind.BuyNewShip, "NORM3 buy #15", targetShipId: 15, reserveGold: 20_000));
                orders.Add(NewOrder(town, OrderKind.RecruitSailors, "NORM3 refit crew", allowTreatAll: true, crewFactor: 1.10));
                orders.Add(NewOrder(town, OrderKind.CrewAlloc, "NORM3 refit crew alloc", crewFactor: 1.10));
                // a hull bought this visit is refitted next visit: dock here again
                if (!plain) nextDest = town;
            }
            else if (raise > 0 && spare >= 30_000)
            {
                if (_planner.Share(town) <= 0)
                    orders.Add(NewOrder(town, OrderKind.ContractTown, "NORM3 yard contract", maxBags: 1, reserveGold: 15_000));
                orders.Add(NewOrder(town, OrderKind.InvestMil, $"NORM3 yard 7000 ({_bs.TownName(town)}, now {W.Towns[town].MilitaryDev})",
                    maxBags: 400, reserveGold: shipCost + 20_000));
            }
        }
        else if (raise == 0 ? spare >= 0 : spare >= Math.Min(raise, 100_000)) nextDest = yard;
        if (_log.Count < 4000)
            _log.Add($"[NORM3] d{_bs.ElapsedDays} P7 rapid={CountRapidGunShips()} at {_bs.TownName(town)} yard={_bs.TownName(yard)} mil={W.Towns[yard].MilitaryDev}"
                + $"->{SpeedrunGuards.MilitaryDevNextMonth(W, yard)} gold={_bs.Gold:N0} need={need:N0} -> {(nextDest >= 0 ? _bs.TownName(nextDest) : "trade")}");
        return true;
    }
}
