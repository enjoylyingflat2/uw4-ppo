using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// Gate 4 (P8 New World #198 + P9 India #195 + ending E113/E114). Chain taken from the old champion run
/// (macro-teacher seed 2 variant 0, 6,543 days 7/7), see docs/study/09_Gate4規格_總機.md:
///   P8: destroy force #18 and #19 (capital -> 98) -> Portobelo #67 entry E88 -> inn E159 -> gate E161 -> sea search #198.
///       Squeezing shares to 0 does not destroy a force (TownShareRules.cs:378); a force dies when its fleets are wiped
///       in battle and it cannot regroup, so squeeze its ports first and then sink its fleets.
///   P9: Basra gate E225 -> Calicut gate E226 (needs Sher #37) -> Basra gate E228 + dock E258 -> sea search #195
///       off Masulipatam -> any port E113 -> Basra entry E114 (ending).
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private static readonly int[] NewWorldTowns = { 61, 62, 63, 64, 65, 66, 67, 68, 70, 71, 69 };
    private static readonly int[] NewWorldEnemies = { 18, 19 };
    private long _proof198Day = -1;
    private long _proof195Day = -1;

    private bool EndingReached()
    {
        if (Played(114)) return true;
        try { return new Uw4.Bot.Quest.LiveEventState(_bs.Session).EndingRequested; } catch { return false; }
    }

    private bool ForceAlive(int f) => f >= 0 && f < W.Forces.Length && W.Forces[f].CapitalTownId != 98;

    private void UpdatePhaseGate4()
    {
        if (_phase == 7 && OwnsItem(192) && CountRapidGunShips() >= 4)
        {
            _phase = 8;
            if (_log.Count < 4000) _log.Add($"[phase] d{_bs.ElapsedDays} #192 + {CountRapidGunShips()} rapid ships -> P8 New World");
        }
        if (_phase == 8 && OwnsItem(198))
        {
            _phase = 9;
            if (_log.Count < 4000) _log.Add($"[phase] d{_bs.ElapsedDays} #198 -> P9 India endgame");
        }
        if (_proof198Day < 0 && OwnsItem(198)) _proof198Day = _bs.ElapsedDays;
        if (_proof195Day < 0 && OwnsItem(195)) _proof195Day = _bs.ElapsedDays;
    }

    private void PlanOrdersForGate4()
    {
        int town = _bs.CurrentTown;
        var orders = new List<PortOrder>();
        _battle.MinRapidKiteShips = 3;

        bool wantDeAnger = (W.Towns[town].TownFlags & 4) != 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _planner.Share(town) > 0;
        if (wantDeAnger && _bs.Gold >= 45000)
            orders.Add(NewOrder(town, OrderKind.InvestMil, "palace de-anger", maxBags: 40, reserveGold: 35000));

        if (_bs.PlayerFleet.Fatigue >= 28 && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0 && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"fatigue {_bs.PlayerFleet.Fatigue} inn"));

        if ((W.Towns[town].FacilityBitmask & (1u << 2)) != 0
            && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.90))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "repair"));

        bool nwCombat = _phase == 8 && Array.IndexOf(NewWorldTowns, town) >= 0 && NewWorldEnemies.Any(ForceAlive);
        double wantCrewFactor = nwCombat ? 1.25 : 1.05;
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int wantSailors = Math.Min(cap, (int)(req * wantCrewFactor) + 2);
        bool overCrewed = !nwCombat && sailors > req * 1.15 + 8;
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) || (nwCombat && sailors < wantSailors - 15) || overCrewed)
        {
            if (sailors < wantSailors && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0)
                orders.Add(NewOrder(town, OrderKind.RecruitSailors, nwCombat ? "NW combat crew" : "required crew", allowTreatAll: true, crewFactor: wantCrewFactor));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, overCrewed ? "trim crew" : "allocate crew", crewFactor: wantCrewFactor));
        }

        if (NeedsDeckUpdate())
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, "deck", deckMode: nwCombat ? DeckTemplate.Combat : DeckTemplate.SailTrade));

        if (_phase == 8) PlanPhase8NewWorld(town, orders);
        else PlanPhase9IndiaEnd(town, orders);
        _port.BeginVisit(orders);
    }

    // ───────────────────────── P8: New World #198 ─────────────────────────

    private void PlanPhase8NewWorld(int town, List<PortOrder> orders)
    {
        bool inNw = Array.IndexOf(NewWorldTowns, town) >= 0;
        if (!inNw)
        {
            int hop = AtlanticWestStep(town);
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "clear cargo before Atlantic", destinationTownId: hop, reserveGold: 15000, sellOnly: true));
            orders.Add(NewOrder(town, OrderKind.Depart, $"P8 west -> {_bs.TownName(hop)}", destinationTownId: hop, allowAutoSail: true));
            LogPort(town, "P8", hop, orders, $"atlantic rapid={CountRapidGunShips()}");
            return;
        }

        bool f18 = ForceAlive(18), f19 = ForceAlive(19);
        if (!f18 && !f19)
        {
            // E88 (Portobelo entry) -> E159 (inn) -> E161 (gate) -> search #198
            if (town == 67)
            {
                if (Played(88) && !Played(159))
                    orders.Add(NewOrder(67, OrderKind.EnterFacility, "Portobelo inn E159", facilityId: 8));
                if (!Played(161))
                    orders.Add(NewOrder(67, OrderKind.EnterFacility, "Portobelo gate E161", facilityId: 11));
            }
            if (Played(161) || (town == 67 && Played(159)))
            {
                Item it = W.Items[198];
                int launch = NearestOwnedOrAnyTownToPos(it.PosX, it.PosY, NewWorldTowns);
                double dHere = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, it.PosX, it.PosY);
                if (town == launch || dHere <= 1300 || town == 67)
                {
                    _activeSearchItem = 198;
                    _searchTries = 0;
                    orders.Add(NewOrder(town, OrderKind.Depart, "search #198", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
                    LogPort(town, "P8", -1, orders, $"SEARCH#198 d={dHere:F0}");
                    return;
                }
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 -> launch {_bs.TownName(launch)}", destinationTownId: launch, allowAutoSail: true));
                LogPort(town, "P8", launch, orders, "to #198 launch port");
                return;
            }
            orders.Add(NewOrder(town, OrderKind.Depart, "P8 -> Portobelo E88", destinationTownId: 67, allowAutoSail: true));
            LogPort(town, "P8", 67, orders, "both forces destroyed -> E88");
            return;
        }

        int rapid = CountRapidGunShips();
        bool healthy = rapid >= 3 && _nav.MinHullRatio() >= 0.80 && _bs.PlayerFleet.Fatigue < 40 && _nav.SailableDays() >= 18;

        // 1. squeeze enemy shares here (military invest is cheaper; contract first if we hold nothing)
        bool enemyHere = NewWorldEnemies.Any(f => ForceAlive(f) && W.Towns[town].ForceShares.Any(s => s.ForceId == f && s.SharePercent > 0));
        int room = AvailableShareRoom(town);
        if (enemyHere && _bs.Gold >= 70000)
        {
            if (_planner.Share(town) <= 0 && room > 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"contract {_bs.TownName(town)}", maxBags: 20, reserveGold: 50000));
            if (_planner.Share(town) > 0 || room > 0)
                orders.Add(NewOrder(town, OrderKind.InvestMil, $"squeeze {_bs.TownName(town)}", maxBags: 100, reserveGold: 60000));
        }

        // 2. hunt a nearby enemy fleet (this is what actually destroys a force)
        if (healthy)
        {
            int target = FindNewWorldEnemyFleet(maxDist: 1000);
            if (target >= 0)
            {
                Fleet rf = W.Fleets[target];
                int rForce = _nav.War.FleetForceOf(rf);
                if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                    orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "clear cargo before hunt", destinationTownId: town, reserveGold: 15000, sellOnly: true));
                _activeHuntFleet = target;
                _huntStartEngaged = _battle.Engaged;
                _chaseStartDay = _bs.ElapsedDays;
                _lastChaseUpdateStep = _bs.Steps;
                _combat.BeginHunt(target, declare: !AtWar(rForce), $"NW hunt f#{rForce} fleet#{target}");
                orders.Add(NewOrder(town, OrderKind.Depart, $"hunt force #{rForce}", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
                LogPort(town, "P8", -1, orders, $"HUNT f{rForce}#{target} f18={f18} f19={f19}");
                return;
            }

            // 3. siege an enemy-exclusive port (opening the gate gives us shares and removes their last refuge)
            int siege = PickNewWorldSiegeTarget(town, maxMil: 6500);
            if (siege >= 0 && _bs.Gold >= 80000 && _nav.SailableDays() >= 20)
            {
                TownStatic tst = W.TownStatics[siege];
                _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, siege) ?? (tst.SeaEntryX, tst.SeaEntryY);
                _activeSiegeTown = siege;
                _chaseStartDay = _bs.ElapsedDays;
                _combat.BeginSiege(siege, $"NW siege {_bs.TownName(siege)}");
                orders.Add(NewOrder(town, OrderKind.Depart, $"siege {_bs.TownName(siege)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                LogPort(town, "P8", -1, orders, $"SIEGE#{siege}({_bs.TownName(siege)},mil={W.Towns[siege].MilitaryDev})");
                return;
            }
        }

        // 4. next port: most enemy share we can still squeeze, else nearest owned for money/supply
        int next = PickNewWorldSqueezePort(town);
        if (_planner.Share(town) > 0 && next >= 0 && (_planner.Share(next) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P8 trade -> {_bs.TownName(next)}", destinationTownId: next, reserveGold: Math.Min(60000, _bs.Gold / 3)));
        orders.Add(NewOrder(town, OrderKind.Depart, $"P8 -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: true));
        LogPort(town, "P8", next, orders, $"f18={f18} f19={f19} rapid={rapid} gold={_bs.Gold:N0}");
    }

    private int AtlanticWestStep(int town)
    {
        if (Array.IndexOf(NorthSeaTowns, town) >= 0) return !IsHostileExclusiveTown(11) ? 11 : 13;
        if (town is 11 or 12 or 13 or 30) return !IsHostileExclusiveTown(31) ? 31 : 30;
        // from the Canaries / Cape Verde straight across to San Juan or Santo Domingo
        foreach (int t in new[] { 63, 62, 64, 68 })
            if (!IsHostileExclusiveTown(t)) return t;
        return 71;
    }

    private int FindNewWorldEnemyFleet(double maxDist)
    {
        (int fx, int fy) = _nav.FleetPos();
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if (!IsNpcFleetAtSea(f)) continue;
            int rf = _nav.War.FleetForceOf(f);
            if (Array.IndexOf(NewWorldEnemies, rf) < 0 || !ForceAlive(rf)) continue;
            double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
            if (d > maxDist) continue;
            int ships = f.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length);
            double sc = d + ships * 150.0;
            if (sc < bestScore) { bestScore = sc; best = i; }
        }
        return best;
    }

    private int PickNewWorldSiegeTarget(int curTown, int maxMil)
    {
        TownStatic cur = W.TownStatics[curTown];
        int best = -1;
        double bestScore = double.MaxValue;
        foreach (int t in NewWorldTowns)
        {
            if (t == curTown || !TownQueries.IsActive(W, t)) continue;
            if (!NewWorldEnemies.Any(f => ForceAlive(f) && HoldsExclusive(t, f))) continue;
            if (W.Towns[t].MilitaryDev > maxMil) continue;
            try { if (R.NavalBattle.ClassifyTownTarget(t) != TownTargetVerdict.Attackable) continue; } catch { continue; }
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            if (d > 1500) continue;
            double sc = W.Towns[t].MilitaryDev + d * 1.5;
            if (sc < bestScore) { bestScore = sc; best = t; }
        }
        return best;
    }

    private int PickNewWorldSqueezePort(int curTown)
    {
        TownStatic cur = W.TownStatics[curTown];
        int best = -1;
        double bestScore = double.MinValue;
        foreach (int t in NewWorldTowns)
        {
            if (t == curTown || !TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t)) continue;
            int enemy = W.Towns[t].ForceShares.Where(s => Array.IndexOf(NewWorldEnemies, (int)s.ForceId) >= 0 && ForceAlive(s.ForceId)).Sum(s => (int)s.SharePercent);
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            double score = (_bs.Gold >= 70000 ? enemy * 40.0 : 0.0) + (_planner.Share(t) > 0 ? 300.0 : 0.0) - d * 1.2;
            if (score > bestScore) { bestScore = score; best = t; }
        }
        return best >= 0 ? best : NearestOwnedOrAnyTown(NewWorldTowns);
    }

    // ───────────────────────── P9: India #195 + ending ─────────────────────────

    private void PlanPhase9IndiaEnd(int town, List<PortOrder> orders)
    {
        // E113 fires on any port entry once all 7 proofs are held; E114 on Basra entry.
        bool allProofs = Enumerable.Range(192, 7).All(OwnsItem);
        bool inIndia = Array.IndexOf(IndiaTowns, town) >= 0;

        if (allProofs)
        {
            if (town == 38 && !Played(114))
                orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra gate (ending fallback)", facilityId: 11));
            int dest = inIndia ? 38 : EastHomeStep(town);
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 ending -> {_bs.TownName(dest)}", destinationTownId: dest, allowAutoSail: true));
            LogPort(town, "P9", dest, orders, $"E113={Played(113)} E114={Played(114)}");
            return;
        }

        if (!inIndia)
        {
            int hop = EastHomeStep(town);
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "clear cargo homeward", destinationTownId: hop, reserveGold: 15000, sellOnly: true));
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 home -> {_bs.TownName(hop)}", destinationTownId: hop, allowAutoSail: true));
            LogPort(town, "P9", hop, orders, "homeward");
            return;
        }

        if (town == 38)
        {
            if (!Played(225)) orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra gate E225", facilityId: 11));
            if (Played(226) && !Played(228)) orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra gate E228", facilityId: 11));
            if (Played(228) && !Played(258)) orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra dock E258", facilityId: 3));
        }
        if (town == 42 && Played(225) && !Played(226))
            orders.Add(NewOrder(42, OrderKind.EnterFacility, "Calicut gate E226", facilityId: 11));

        if (Played(258) && !OwnsItem(195))
        {
            Item it = W.Items[195];
            double dHere = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, it.PosX, it.PosY);
            if (town == 79 || dHere <= 700)
            {
                _activeSearchItem = 195;
                _searchTries = 0;
                orders.Add(NewOrder(town, OrderKind.Depart, "search #195", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
                LogPort(town, "P9", -1, orders, $"SEARCH#195 d={dHere:F0}");
                return;
            }
            orders.Add(NewOrder(town, OrderKind.Depart, "P9 -> Masulipatam", destinationTownId: 79, allowAutoSail: true));
            LogPort(town, "P9", 79, orders, "to #195");
            return;
        }

        int next = !Played(225) ? 38 : !Played(226) ? 42 : 38;
        if (next == town) next = town == 38 ? 40 : 38;
        orders.Add(NewOrder(town, OrderKind.Depart, $"P9 -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: true));
        LogPort(town, "P9", next, orders, $"E225={Played(225)} E226={Played(226)} E228={Played(228)} E258={Played(258)}");
    }

    /// <summary>New World -> Cape Verde -> around Africa (RouteAfricaStep) -> Socotra/Aden -> Basra.</summary>
    private int EastHomeStep(int town)
    {
        if (Array.IndexOf(NewWorldTowns, town) >= 0) return !IsHostileExclusiveTown(32) ? 32 : 72;
        if (Array.IndexOf(AfricaTowns, town) >= 0)
        {
            if (town == 37) return !IsHostileExclusiveTown(76) ? 76 : 39;
            return RouteAfricaStep(town, 37);
        }
        if (town is 76 or 39) return 38;
        if (town is 11 or 12 or 13 or 30 or 31) return 32;
        if (Array.IndexOf(IndiaTowns, town) >= 0) return 38;
        return 32;
    }
}
