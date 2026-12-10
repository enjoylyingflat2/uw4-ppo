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
    private bool _nwStrike;
    private int _landfallTries;
    private long _proof195Day = -1;

    private bool EndingReached()
    {
        if (Played(114)) return true;
        try { return new Uw4.Bot.Quest.LiveEventState(_bs.Session).EndingRequested; } catch { return false; }
    }

    private int NwInfluence() => W.Forces[W.PlayerForceId].SeaAreaInfluence[6];

    /// <summary>Next town of the #187 chain and what to do there; -1 when done or waiting on influence.</summary>
    private int Chain187Town(out string why)
    {
        why = "";
        if (OwnsItem(187) || OwnsItem(198) || Played(263) || Played(121)) return -1;
        if (R.Ruins.IsDiscovered(65)) { why = "enter E121"; return 65; }
        if (OwnsItem(173) || Played(188)) { why = "gate ruin20"; return 65; }
        if (Played(187)) { why = "tavern E188"; return 67; }
        if (Played(185)) { why = "tavern E187"; return 65; }
        if (Played(183)) { why = "tavern E185"; return 63; }
        if (Played(181)) { why = "tavern E183"; return 67; }
        if (Played(97)) { why = "tavern E181"; return 65; }
        if (NwInfluence() >= 1000) { why = "enter E97"; return 65; }
        return -1;
    }

    // after a tavern/gate step, sail straight to the next chain town (the step's event plays during this visit)
    private static int Chain187NextTownAfter(string why, int fallback) => why switch
    {
        "tavern E181" => 67, "tavern E183" => 63, "tavern E185" => 65, "tavern E187" => 67, "tavern E188" => 65,
        _ => fallback,
    };

    private string NwStatus()
    {
        static int Ships(Fleet f) => f.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP);
        var parts = new List<string>();
        foreach (int fid in new[] { 22, 41, 23, 38, 40 })
        {
            if (fid >= W.Fleets.Length) continue;
            Fleet f = W.Fleets[fid];
            parts.Add($"#{fid}:{Ships(f)}{((f.NavigationFlags & 1) != 0 ? "z" : "")}@{f.CurrentTownId}");
        }
        var held = new List<string>();
        for (int t = 0; t < W.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            foreach (var sh in W.Towns[t].ForceShares)
                if ((sh.ForceId == 18 || sh.ForceId == 19) && sh.SharePercent > 0)
                    held.Add($"{t}:{sh.ForceId}={sh.SharePercent}%/me{_planner.Share(t)}/m{W.Towns[t].MilitaryDev}");
        }
        return $"inf6={NwInfluence()} [{string.Join(" ", parts)}] shares{{{string.Join(" ", held)}}} tr18={W.Forces[18].TreasuryGold} tr19={W.Forces[19].TreasuryGold} cap18={W.Forces[18].CapitalTownId} cap19={W.Forces[19].CapitalTownId}";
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
        _battle.WipeFleetMode = _phase == 8;

        bool wantDeAnger = (W.Towns[town].TownFlags & 4) != 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _planner.Share(town) > 0;
        if (wantDeAnger && _bs.Gold >= 45000)
            orders.Add(NewOrder(town, OrderKind.InvestMil, "palace de-anger", maxBags: 40, reserveGold: 35000));

        if (_bs.PlayerFleet.Fatigue >= 28 && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0 && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"fatigue {_bs.PlayerFleet.Fatigue} inn"));

        if ((W.Towns[town].FacilityBitmask & (1u << 2)) != 0
            && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.90))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "repair"));

        bool nwCombat = _phase == 8 && Array.IndexOf(NewWorldTowns, town) >= 0 && town is not (69 or 71) && NewWorldEnemies.Any(ForceAlive);
        // long upwind legs (Pernambuco -> Cayenne ~21 days) need every day of water: minimum crew outside the Caribbean
        double wantCrewFactor = nwCombat ? 1.25 : (town is 69 or 71 or 32 or 31 ? 1.0 : 1.05);
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int wantSailors = Math.Min(cap, (int)(req * wantCrewFactor) + 2);
        bool overCrewed = !nwCombat && sailors > req * (wantCrewFactor + 0.1) + 8;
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

        // DEBUG ONLY (never set in experiments): UW4_DEBUG_KILL_NW_DAY=N dissolves #18/#19 once P8 reaches day N, so the
        // downstream chain (E88 -> #198 -> P9 -> ending) can be tested without the long force-destruction campaign.
        if (int.TryParse(Environment.GetEnvironmentVariable("UW4_DEBUG_KILL_NW_DAY"), out int dbgDay) && _bs.ElapsedDays >= dbgDay)
        {
            var m = typeof(Uw4.Core.Rules.NpcFleetRules).GetMethod("DissolveForce", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            foreach (int f in NewWorldEnemies)
                if (ForceAlive(f)) { m?.Invoke(R.NpcFleets, new object[] { f }); Console.WriteLine($"[DEBUG] d{_bs.ElapsedDays} dissolved force #{f} (UW4_DEBUG_KILL_NW_DAY)"); }
        }
        bool f18 = ForceAlive(18), f19 = ForceAlive(19);

        // 0. #187 side chain (needed by E263 = #180 + #187 -> #198 map). The Veracruz gate (#19's capital) plays E216 "no map,
        //    can't go on" unless we hold #173. #173 comes from the elder chain: E97 (enter Veracruz, our New World influence
        //    >= 1000) -> E181 tavern 65 -> E183 tavern 67 -> E185 tavern 63 -> E187 tavern 65 -> E188 tavern 67 (gives #173)
        //    -> Veracruz gate discovers ruin 20 -> next Veracruz entry plays E121 (gives #187).
        //    Influence comes from share gains (k*delta/2000 per point), so the squeeze below raises it on the way.
        int chainTown = Chain187Town(out string chainWhy);
        if (chainTown >= 0 && !IsHostileExclusiveTown(chainTown) && !(chainTown == 65 && AtWar(19) && _planner.Share(65) <= 0))
        {
            if (town == chainTown)
            {
                if (chainWhy.StartsWith("tavern")) orders.Add(NewOrder(town, OrderKind.EnterFacility, $"#187 chain {chainWhy}", facilityId: 4));
                else if (chainWhy.StartsWith("gate")) orders.Add(NewOrder(town, OrderKind.EnterFacility, "#187 chain Veracruz gate ruin 20", facilityId: 11));
                // "enter" steps (E97 / E121) need a fresh town entry: leave and come back
            }
            int hop = town == chainTown ? NearestOwnedOrAnyTown(NewWorldTowns.Where(t => t != town && t != 69 && t != 71 && !IsHostileExclusiveTown(t)).ToArray()) : chainTown;
            if (town == chainTown && !chainWhy.StartsWith("enter")) hop = Chain187NextTownAfter(chainWhy, hop);
            hop = RouteNewWorldStep(town, hop);
            if (_planner.Share(town) > 0 && (_planner.Share(hop) > 0 || _planner.HeldCargo().Count > 0))
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P8 trade -> {_bs.TownName(hop)}", destinationTownId: hop, reserveGold: Math.Min(15000, _bs.Gold / 4)));
            orders.Add(NewOrder(town, OrderKind.Depart, $"#187 chain -> {_bs.TownName(hop)}", destinationTownId: hop, allowAutoSail: true));
            LogPort(town, "P8", hop, orders, $"#187 chain {chainWhy}@{_bs.TownName(chainTown)} inf6={NwInfluence()} #173={OwnsItem(173)} r20={R.Ruins.IsDiscovered(65)}");
            return;
        }

        if (!f18 && !f19)
        {
            // E88 (Portobelo entry) -> E159 (Portobelo inn) -> E89 (any town entry) -> E161 (Portobelo gate, #180)
            // -> E263 (any New World dock, #180 + #187 -> map) -> sea search #198
            if (town == 67 && Played(88) && !Played(159))
                orders.Add(NewOrder(67, OrderKind.EnterFacility, "Portobelo inn E159", facilityId: 8));
            if (town == 67 && Played(89) && !Played(161))
                orders.Add(NewOrder(67, OrderKind.EnterFacility, "Portobelo gate E161", facilityId: 11));
            if (Played(161) && !Played(263) && (OwnsItem(180) || Played(161)))
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "dock E263 (#180+#187)", facilityId: 3));
            if (Played(263) || OwnsItem(161))
            {
                Item it = W.Items[198];
                // launch from the port nearest #198 (Havana/Veracruz side); long searches from the east keep aborting on water
                int launch = NearestOwnedOrAnyTownToPos(it.PosX, it.PosY, NewWorldTowns.Where(t => !IsHostileExclusiveTown(t)).ToArray());
                double dHere = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, it.PosX, it.PosY);
                if (town != launch && dHere > 1200 && launch >= 0)
                {
                    if (Played(161) && !Played(263) && !orders.Any(o => o.Kind == OrderKind.EnterFacility && o.FacilityId == 3))
                        orders.Add(NewOrder(town, OrderKind.EnterFacility, "dock E263 (#180+#187)", facilityId: 3));
                    int hopL = RouteNewWorldStep(town, launch);
                    orders.Add(NewOrder(town, OrderKind.Depart, $"P8 -> #198 launch {_bs.TownName(launch)}", destinationTownId: hopL, allowAutoSail: true));
                    LogPort(town, "P8", hopL, orders, $"to #198 launch d={dHere:F0}");
                    return;
                }
                _activeSearchItem = 198;
                _searchTries = 0;
                orders.Add(NewOrder(town, OrderKind.Depart, "search #198", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
                LogPort(town, "P8", -1, orders, "SEARCH#198");
                return;
            }
            // E89 needs one more town entry after E159: hop to a neighbour and come back
            int dest = town == 67 && Played(159) && !Played(89) ? (!IsHostileExclusiveTown(68) ? 68 : 70) : 67;
            if (dest == town) dest = 68;
            dest = RouteNewWorldStep(town, dest);
            orders.Add(NewOrder(town, OrderKind.Depart, $"P8 end chain -> {_bs.TownName(dest)}", destinationTownId: dest, allowAutoSail: true));
            LogPort(town, "P8", dest, orders, $"E88={Played(88)} E159={Played(159)} E89={Played(89)} E161={Played(161)} E263={Played(263)}");
            return;
        }

        if (PlanNewWorldRebuild(town, orders)) return;

        int rapid = CountRapidGunShips();
        bool healthy = rapid >= 3 && _nav.MinHullRatio() >= 0.80 && _bs.PlayerFleet.Fatigue < 40;
        // one force at a time: #18 first (smaller treasury, four ports), #19 after
        int tf = f18 ? 18 : 19;
        int tfTowns = Enumerable.Range(0, W.Towns.Length).Count(t => TownQueries.IsActive(W, t) && W.Towns[t].ForceShares.Any(x => x.ForceId == tf && x.SharePercent > 0));
        int tfTotal = Enumerable.Range(0, W.Towns.Length).Where(t => TownQueries.IsActive(W, t)).Sum(t => ShareOf(t, tf));

        // 1. war on the target force only. The first war starts with a hunt (BeginHunt declare): its won battle takes -2%
        //    from every at-war port within 3,333px, which opens the 100% ports. Later wars can be declared at the guild.
        // Save-then-strike: small squeezes are undone by the enemy's docking fleets (2-10 invest rounds per docking, 8M treasury),
        // so trade until we hold a war chest, then open the 100% ports with one won battle and sweep them with 20-point
        // commercial investments (step = eco/2 gold per point) in one go.
        if (!_nwStrike && _bs.Gold >= 420000) _nwStrike = true;
        if (_nwStrike && _bs.Gold < 60000) _nwStrike = false;
        bool squeezeOk = tf == 18 || _nwStrike || tfTotal <= 40;
        bool warChest = tf == 18 || _nwStrike || _bs.Gold >= 300000;
        bool haveCaribbeanBase = NewWorldTowns.Any(t => t is not (69 or 71) && _planner.Share(t) > 0);
        if (!AtWar(tf) && warChest && haveCaribbeanBase && town is not (69 or 71) && _planner.Share(town) > 0)
            TryQueueGuildDeclareWar(town, orders, tf);

        // 2. a force down to < 3 ports defends hard: each of its fleets docking re-invests up to 10 rounds until our share there
        //    is 0 (NpcFleetRules.Trade). So once it is that small, sink its fleets first (wipe mode), then finish the squeeze.
        bool desperate = tfTowns < 3;
        int target = healthy ? FindNewWorldEnemyFleet(maxDist: desperate ? 2600 : 1800, onlyForce: tf) : -1;
        bool locked = NewWorldTowns.Any(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0 && (IsHostileExclusiveTown(t) || AvailableShareRoom(t) <= 0));
        bool reachable = NewWorldTowns.Any(t => t != 69 && TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0 && !IsHostileExclusiveTown(t) && AvailableShareRoom(t) > 0);
        bool wantHunt = target >= 0 && ((!AtWar(tf) && warChest) || desperate || (locked && !reachable && warChest) || tfTotal <= 6);

        // 3. squeeze here (contract into free room, then commercial investment pushes at-war shares down)
        int enemyHere = ShareOf(town, tf);
        int room = AvailableShareRoom(town);
        if (!wantHunt && squeezeOk && enemyHere > 0 && room > 0 && _bs.Gold >= 25000)
        {
            if (_planner.Share(town) <= 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"contract {_bs.TownName(town)}", maxBags: 20, reserveGold: 15000));
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"squeeze #{tf} {_bs.TownName(town)} ({enemyHere}%)", maxBags: 400, reserveGold: _nwStrike ? 40000 : 15000));
        }

        if (wantHunt)
        {
            Fleet rf = W.Fleets[target];
            _activeHuntFleet = target;
            _huntStartEngaged = _battle.Engaged;
            _chaseStartDay = _bs.ElapsedDays;
            _lastChaseUpdateStep = _bs.Steps;
            _combat.BeginHunt(target, declare: !AtWar(tf), $"NW hunt f#{tf} fleet#{target}");
            orders.Add(NewOrder(town, OrderKind.Depart, $"hunt force #{tf}", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
            LogPort(town, "P8", -1, orders, $"HUNT f{tf}#{target} towns={tfTowns} total={tfTotal} {NwStatus()}");
            return;
        }

        // 4. landfall ports: push into the Caribbean
        if (town is 69 or 71)
        {
            // Cayenne -> Caribbean legs (~2,000-2,300px) are sometimes too slow for our water (32 seeds: 71 -> 68 at ~55px/day,
            // 40 days needed vs 16 sailable, stuck for 1,000+ days). Rotate the target every failed attempt.
            int[] hubs = new[] { 63, 68, 62 }.Where(t => !IsHostileExclusiveTown(t)).ToArray();
            if (hubs.Length == 0) hubs = new[] { 64, 67 }.Where(t => !IsHostileExclusiveTown(t)).DefaultIfEmpty(71).ToArray();
            int hub = hubs[_landfallTries++ % hubs.Length];
            orders.Add(NewOrder(town, OrderKind.Depart, $"P8 -> Caribbean {_bs.TownName(hub)}", destinationTownId: hub, allowAutoSail: true));
            LogPort(town, "P8", hub, orders, $"to Caribbean {NwStatus()}");
            return;
        }

        // 5. siege a locked port of the target force if nothing else opens it
        if (healthy && locked && !reachable && warChest)
        {
            int siege = PickNewWorldSiegeTarget(town, maxMil: 6500, onlyForce: tf);
            if (siege >= 0)
            {
                TownStatic tst = W.TownStatics[siege];
                _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, siege) ?? (tst.SeaEntryX, tst.SeaEntryY);
                _activeSiegeTown = siege;
                _chaseStartDay = _bs.ElapsedDays;
                _combat.BeginSiege(siege, $"NW siege {_bs.TownName(siege)}");
                orders.Add(NewOrder(town, OrderKind.Depart, $"siege {_bs.TownName(siege)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                LogPort(town, "P8", -1, orders, $"SIEGE#{siege}({_bs.TownName(siege)},mil={W.Towns[siege].MilitaryDev}) {NwStatus()}");
                return;
            }
        }

        // 6. next port: reachable share of the target force if we can pay, else the best trade hop among our New World ports
        bool willInvest = orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.ContractTown);
        long estGold = willInvest ? 15000 : _bs.Gold;
        int next = squeezeOk && (willInvest || estGold >= 40000) ? PickNewWorldSqueezePort(town, tf) : -1;
        if (next < 0) next = PickNorthSeaTradePort(town, NewWorldTowns.Where(t => t != 69).ToArray());
        if (next < 0 || next == town || next == 69) next = NearestOwnedOrAnyTown(NewWorldTowns.Where(t => t != town && t != 69 && t != 71).ToArray());
        next = RouteNewWorldStep(town, next);
        if (_planner.Share(town) > 0 && (_planner.Share(next) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P8 trade -> {_bs.TownName(next)}", destinationTownId: next, reserveGold: willInvest ? 0 : Math.Min(15000, _bs.Gold / 4)));
        orders.Add(NewOrder(town, OrderKind.Depart, $"P8 -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: true));
        LogPort(town, "P8", next, orders, $"tf={tf} strike={_nwStrike} towns={tfTowns} total={tfTotal} rapid={rapid} {NwStatus()}");
    }

    private int ShareOf(int t, int force)
        => ForceAlive(force) ? W.Towns[t].ForceShares.Where(s => s.ForceId == force).Sum(s => (int)s.SharePercent) : 0;

    private int EnemyShareAt(int t)
        => W.Towns[t].ForceShares.Where(s => (s.ForceId == 18 || s.ForceId == 19) && ForceAlive(s.ForceId)).Sum(s => (int)s.SharePercent);

    private int RouteNewWorldStep(int cur, int goal)
    {
        if (cur == goal) return goal;
        // Our battleship fleet only carries ~16 days of water, so legs over ~1,700px fail the water check (Maracaibo -> Veracruz
        // is 2,900px). Hop through the port that makes the most progress within one safe leg.
        double D(int a, int b) => PassMap.PixelDistance(W.TownStatics[a].MapX, W.TownStatics[a].MapY, W.TownStatics[b].MapX, W.TownStatics[b].MapY);
        double direct = D(cur, goal);
        // straight-line distance understates island detours (Santo Domingo -> Havana is 1,528px straight but fails), so hop in
        // <= 1,000px legs when possible; the last resort picks the shortest leg that still makes progress.
        if (direct <= 1000) return IsHostileExclusiveTown(goal) ? cur : goal;
        foreach (double leg in new[] { 1000.0, 1700.0, 2400.0 })
        {
            int best = -1;
            double bestKey = double.MaxValue;
            foreach (int h in NewWorldTowns.Append(goal))
            {
                if (h == cur || h == 69 || !TownQueries.IsActive(W, h) || IsHostileExclusiveTown(h)) continue;
                double l = D(cur, h);
                if (l > leg) continue;
                double remain = h == goal ? 0 : D(h, goal);
                if (remain > direct - 250) continue;
                double key = leg < 2400 ? remain : l;
                if (key < bestKey) { bestKey = key; best = h; }
            }
            if (best >= 0) return best;
        }
        return IsHostileExclusiveTown(goal) ? cur : goal;
    }

    private int AtlanticWestStep(int town)
    {
        if (Array.IndexOf(NorthSeaTowns, town) >= 0) return !IsHostileExclusiveTown(11) ? 11 : 13;
        if (town is 11 or 12 or 13 or 30) return !IsHostileExclusiveTown(31) ? 31 : 32;
        if (town == 31) return !IsHostileExclusiveTown(32) ? 32 : 72;
        // Cape Verde -> Cayenne rides the trade wind (~4,100px). Pernambuco -> Cayenne is upwind (~110px/day, 22+ days)
        // and kept failing the water check; a straight Canaries -> San Juan leg ran out of water too.
        return !IsHostileExclusiveTown(71) ? 71 : 69;
    }

    // ───────── New World fleet rebuild ─────────
    // Rapid-fire cannon #5 needs a shipyard town with military >= 7,000; no New World port starts above 2,500, so pull one of
    // our own shipyard ports up with military investment, then buy #6 (large Spanish square-rigger, the biggest New World
    // build) and refit to 3 gun decks + #5.
    private int PickNewWorldShipyard()
    {
        int best = -1, bestScore = int.MinValue;
        foreach (int t in NewWorldTowns)
        {
            if (t is 69 or 71 || !TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t) || (W.Towns[t].FacilityBitmask & (1u << 2)) == 0) continue;
            bool ready = W.Towns[t].MilitaryDev >= 7000;
            if (!ready && (_planner.Share(t) <= 0 || SpeedrunGuards.IsMilitaryInvestForbidden(t))) continue;
            int sc = (ready ? 100000 : 0) + W.Towns[t].MilitaryDev + _planner.Share(t) * 20;
            if (sc > bestScore) { bestScore = sc; best = t; }
        }
        return best;
    }

    private bool PlanNewWorldRebuild(int town, List<PortOrder> orders)
    {
        int rapid = CountRapidGunShips();
        int ships = _bs.ShipCount;
        bool need = rapid < 3 || ships < 4 || (rapid < 5 && _bs.Gold >= 400000);
        if (!need) return false;
        int yard = PickNewWorldShipyard();
        if (yard < 0) return false;
        bool ready = W.Towns[yard].MilitaryDev >= 7000;
        long needGold = ready ? 160000 : 260000;
        if (_bs.Gold < needGold) return false;

        if (town != yard)
        {
            int hop = RouteNewWorldStep(town, yard);
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "sell before rebuild", destinationTownId: hop, reserveGold: 0, sellOnly: true));
            orders.Add(NewOrder(town, OrderKind.Depart, $"rebuild -> {_bs.TownName(yard)}", destinationTownId: hop, allowAutoSail: true));
            LogPort(town, "P8", hop, orders, $"REBUILD yard={_bs.TownName(yard)} mil={W.Towns[yard].MilitaryDev} rapid={rapid} ships={ships}");
            return true;
        }

        if (!ready)
        {
            orders.Add(NewOrder(town, OrderKind.InvestMil, $"NW shipyard to 7000 ({_bs.TownName(town)}, now {W.Towns[town].MilitaryDev})", maxBags: 100, reserveGold: 60000));
            int hop = NearestOwnedOrAnyTown(NewWorldTowns.Where(t => t != town && t != 69 && t != 71 && !IsHostileExclusiveTown(t)).ToArray());
            orders.Add(NewOrder(town, OrderKind.Depart, $"rebuild hop -> {_bs.TownName(hop)}", destinationTownId: RouteNewWorldStep(town, hop), allowAutoSail: true));
            LogPort(town, "P8", hop, orders, $"REBUILD invest mil={W.Towns[town].MilitaryDev} gold={_bs.Gold}");
            return true;
        }

        long est = _bs.Gold;
        if (ships < 5 && est >= 160000)
        {
            orders.Add(NewOrder(town, OrderKind.BuyNewShip, "NW buy #6 large Spanish", targetShipId: 6, reserveGold: 100000));
            est -= 60000;
        }
        int canDo = (int)Math.Clamp((est - 40000) / 150000, 0, 3);
        if (canDo > 0) EnqueueRapidFireUpgrade(orders, maxNew: Math.Min(5 - rapid, canDo), townId: town);
        orders.Add(NewOrder(town, OrderKind.RepairAll, "repair after refit"));
        orders.Add(NewOrder(town, OrderKind.RecruitSailors, "crew after refit", allowTreatAll: true, crewFactor: 1.25));
        orders.Add(NewOrder(town, OrderKind.CrewAlloc, "crew alloc after refit", crewFactor: 1.25));
        orders.Add(NewOrder(town, OrderKind.ApplyDeck, "deck after refit", deckMode: DeckTemplate.SailTrade));
        int hop2 = NearestOwnedOrAnyTown(NewWorldTowns.Where(t => t != town && t != 69 && t != 71 && !IsHostileExclusiveTown(t)).ToArray());
        orders.Add(NewOrder(town, OrderKind.Depart, $"refit done -> {_bs.TownName(hop2)}", destinationTownId: RouteNewWorldStep(town, hop2), allowAutoSail: true));
        LogPort(town, "P8", hop2, orders, $"REFIT rapid={rapid} ships={ships} canDo={canDo} gold={_bs.Gold}");
        return true;
    }

    private int FindNewWorldEnemyFleet(double maxDist, int onlyForce = -1)
    {
        (int fx, int fy) = _nav.FleetPos();
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if (!IsNpcFleetAtSea(f)) continue;
            int rf = _nav.War.FleetForceOf(f);
            if (Array.IndexOf(NewWorldEnemies, rf) < 0 || !ForceAlive(rf) || (onlyForce >= 0 && rf != onlyForce)) continue;
            double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
            if (d > maxDist) continue;
            int ships = f.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length);
            int rapidNow = CountRapidGunShips();
            if (ships > (rapidNow >= 4 ? 5 : rapidNow >= 3 ? 3 : 2)) continue;
            double sc = d + ships * 150.0;
            if (sc < bestScore) { bestScore = sc; best = i; }
        }
        return best;
    }

    private int PickNewWorldSiegeTarget(int curTown, int maxMil, int onlyForce = -1)
    {
        TownStatic cur = W.TownStatics[curTown];
        int best = -1;
        double bestScore = double.MaxValue;
        foreach (int t in NewWorldTowns)
        {
            if (t == curTown || !TownQueries.IsActive(W, t)) continue;
            if (!NewWorldEnemies.Any(f => ForceAlive(f) && (onlyForce < 0 || f == onlyForce) && HoldsExclusive(t, f))) continue;
            if (W.Towns[t].MilitaryDev > maxMil) continue;
            try { if (R.NavalBattle.ClassifyTownTarget(t) != TownTargetVerdict.Attackable) continue; } catch { continue; }
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            if (d > 1500) continue;
            double sc = W.Towns[t].MilitaryDev + d * 1.5;
            if (sc < bestScore) { bestScore = sc; best = t; }
        }
        return best;
    }

    private int PickNewWorldSqueezePort(int curTown, int onlyForce = -1)
    {
        TownStatic cur = W.TownStatics[curTown];
        int best = -1;
        double bestScore = double.MinValue;
        foreach (int t in NewWorldTowns)
        {
            if (t == curTown || t == 69 || !TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t)) continue;
            int enemy = onlyForce >= 0 ? ShareOf(t, onlyForce) : EnemyShareAt(t);
            int room = AvailableShareRoom(t);
            if (enemy <= 0 || room <= 0) continue;
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            double step = Math.Max(1, W.Towns[t].EconomyDev / 2);
            double score = Math.Min(enemy, room) * 1000.0 / step - d / 120.0 * 3.0;
            if (score > bestScore) { bestScore = score; best = t; }
        }
        return best;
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
        if (town == 69) return !IsHostileExclusiveTown(32) ? 32 : 72;
        if (Array.IndexOf(NewWorldTowns, town) >= 0) return town == 71 || IsHostileExclusiveTown(71) ? 69 : 71;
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
