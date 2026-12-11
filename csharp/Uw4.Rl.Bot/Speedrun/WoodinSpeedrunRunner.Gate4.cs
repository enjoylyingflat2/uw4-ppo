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
    private static readonly int[] CaribbeanTowns = { 61, 62, 63, 64, 65, 66, 67, 68, 70 };
    private static readonly int[] NewWorldEnemies = { 18, 19 };
    private long _proof198Day = -1;
    private bool _nwStrike;
    private int _landfallTries;
    private long _proof195Day = -1;
    private int _p8SupplyRefitCount;
    private long _p8EarnStart = -1; private bool _p8EarnDone; private bool _p8FinishCap;
    private bool _p9SupplyRefitDone;
    private int _nwHuntFailTown = -1;
    private int _nwHuntFails;
    private int _nwLastHuntEngaged = -1;
    private int _nwTradeOrigin = -1;
    private int _nwTradeHop = -1;
    private int _nwTradeReturns;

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
        _battle.PureRapidKite = _phase >= 8;
        if (_phase >= 8) { _battle.KiteOrbitDist = 74; _battle.KiteThreatDist = 60; }
        _battle.WipeFleetMode = _phase == 8 && (SpeedrunFlags.P8Wipe == 1 || (SpeedrunFlags.P8Wipe == 2 && _p8FinishCap));
        _battle.CaptureFlagshipMode = false;
        bool nwCombat = _phase == 8 && Array.IndexOf(CaribbeanTowns, town) >= 0 && NewWorldEnemies.Any(ForceAlive);

        bool wantDeAnger = (W.Towns[town].TownFlags & 4) != 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town);
        if (wantDeAnger && _bs.Gold >= 45000)
        {
            if (_planner.Share(town) <= 0 && AvailableShareRoom(town) > 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, "palace de-anger contract", maxBags: 1, reserveGold: 35000));
            orders.Add(NewOrder(town, OrderKind.InvestMil, "palace de-anger", maxBags: 40, reserveGold: 35000));
        }

        if (_bs.PlayerFleet.Fatigue >= Uw4.Bot.Player.Tun.I("G4_FAT_REST", 28) && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0 && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"fatigue {_bs.PlayerFleet.Fatigue} inn"));

        if ((W.Towns[town].FacilityBitmask & (1u << 2)) != 0
            && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.90))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "repair"));

        // long ocean / Cayenne legs need every day of water: strict minimum crew at Atlantic staging & landfall ports.
        // Inside the Caribbean, lean 1.15x crew keeps 21+ sailable days while pure rapid-fire kiting avoids melee losses!
        bool oceanStaging = town is 11 or 31 or 32 or 69 or 71 || (_phase >= 9 && town == 33);
        double wantCrewFactor = oceanStaging ? 1.0 : (nwCombat ? 1.15 : 1.05);
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int wantSailors = Math.Min(cap, (int)(req * wantCrewFactor) + (oceanStaging ? 0 : 2));
        bool overCrewed = oceanStaging ? sailors > req + 4 : (!nwCombat && sailors > req * (wantCrewFactor + 0.1) + 8);
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) || (nwCombat && sailors < wantSailors - 12) || overCrewed)
        {
            if (sailors < wantSailors && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0)
                orders.Add(NewOrder(town, OrderKind.RecruitSailors, nwCombat ? "NW combat crew" : "required crew", allowTreatAll: true, crewFactor: wantCrewFactor));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, overCrewed ? "trim crew" : "allocate crew", crewFactor: wantCrewFactor));
        }

        if (NeedsDeckUpdate())
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, "deck", deckMode: nwCombat ? DeckTemplate.Combat : DeckTemplate.SailTrade));

        if (_phase == 8) PlanPhase8NewWorld(town, orders);
        else if (SpeedrunFlags.Defer194 && !OwnsItem(194) && Array.IndexOf(AfricaTowns, town) >= 0) PlanPhase5Africa(town, orders);
        else PlanPhase9IndiaEnd(town, orders);
        EnqueueFleetDoctrine(town, orders);
        _port.BeginVisit(orders);
    }

    // ───────────────────────── P8: New World #198 ─────────────────────────

    // R32: normal money cannot fund the #19 squeeze from Caribbean trade (~400 gold/day measured), so fill the war chest
    // first on the best North Sea loop (London-Bruges ~6k/day modelled), then cross once.
    private bool PlanP8Earn(int town, List<PortOrder> orders)
    {
        if (SpeedrunFlags.P8Earn <= 0 || _p8EarnDone) return false;
        if (_p8EarnStart < 0) _p8EarnStart = _bs.ElapsedDays;
        if (_bs.Gold >= SpeedrunFlags.P8Earn || _bs.ElapsedDays - _p8EarnStart > SpeedrunFlags.P8EarnMaxDays)
        {
            _p8EarnDone = true;
            if (_log.Count < 4000) _log.Add($"[P8EARN] d{_bs.ElapsedDays} done gold={_bs.Gold} days={_bs.ElapsedDays - _p8EarnStart}");
            return false;
        }
        int[][] pairs = { new[] { 0, 3 }, new[] { 6, 9 }, new[] { 2, 5 } };
        int[]? pair = pairs.FirstOrDefault(p => p.All(t => TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t)
            && (_planner.Share(t) > 0 || AvailableShareRoom(t) > 0)));
        if (pair == null) { _p8EarnDone = true; return false; }
        int other = town == pair[0] ? pair[1] : town == pair[1] ? pair[0] : -1;
        if (other < 0)
        {
            int go = NearestOwnedOrAnyTown(pair);
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "P8 earn: clear cargo", destinationTownId: go, reserveGold: 15000, sellOnly: true));
            orders.Add(NewOrder(town, OrderKind.Depart, $"P8 earn -> {_bs.TownName(go)}", destinationTownId: go, allowAutoSail: true));
            LogPort(town, "P8", go, orders, $"P8EARN go gold={_bs.Gold}");
            return true;
        }
        if (_planner.Share(town) <= 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= 3000)
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"P8 earn contract {_bs.TownName(town)}", maxBags: 1, reserveGold: 1000));
        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P8 earn trade -> {_bs.TownName(other)}", destinationTownId: other, reserveGold: Math.Min(15000, _bs.Gold / 4)));
        orders.Add(NewOrder(town, OrderKind.Depart, $"P8 earn -> {_bs.TownName(other)}", destinationTownId: other, allowAutoSail: true));
        LogPort(town, "P8", other, orders, $"P8EARN loop gold={_bs.Gold}");
        return true;
    }

    private void PlanPhase8NewWorld(int town, List<PortOrder> orders)
    {
        bool inNw = Array.IndexOf(NewWorldTowns, town) >= 0;
        bool f18Pre = ForceAlive(18), f19Pre = ForceAlive(19);
        int nwTotal18Pre = f18Pre ? NewWorldTowns.Where(t => TownQueries.IsActive(W, t)).Sum(t => ShareOf(t, 18)) : 0;
        int nwTotal19Pre = f19Pre ? NewWorldTowns.Where(t => TownQueries.IsActive(W, t)).Sum(t => ShareOf(t, 19)) : 0;
        // Check if both NW enemies have 0 New World shares left, yet one still survives in Europe/Africa (e.g. #18 relocated capital to London #0 / Amsterdam #2!)
        int escapedForce = (f18Pre || f19Pre) && nwTotal18Pre == 0 && nwTotal19Pre == 0 ? (f18Pre ? 18 : 19) : -1;
        int escapedTown = escapedForce >= 0
            ? Enumerable.Range(0, W.Towns.Length).FirstOrDefault(t => TownQueries.IsActive(W, t) && Array.IndexOf(NewWorldTowns, t) < 0 && ShareOf(t, escapedForce) > 0, -1)
            : -1;

        if (escapedForce >= 0 && escapedTown >= 0)
        {
            PlanEscapedForcePursuit(town, orders, escapedForce, escapedTown, inNw);
            return;
        }

        if (!inNw && PlanP8Earn(town, orders)) return;
        if (SpeedrunFlags.P8Fix && !inNw && AvailableShareRoom(town) > 0)
        {
            int fHere = new[] { 19, 18 }.FirstOrDefault(f => ForceAlive(f) && ShareOf(town, f) > 0, -1);
            if (fHere >= 0) { PlanEscapedForcePursuit(town, orders, fHere, town, inNw: false); return; }
        }
        if (!inNw)
        {
            int hop = AtlanticWestStep(town);
            bool clearedCargo = false;
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
            {
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "clear cargo before Atlantic", destinationTownId: hop, reserveGold: 15000, sellOnly: true));
                clearedCargo = true;
            }
            // Before crossing the Atlantic, ensure fleet supply capacity gives >= 24 sailable days at minimum crew
            // while preserving cargo rooms for Caribbean trade.
            if (_p8SupplyRefitCount < 1 && (W.Towns[town].FacilityBitmask & (1u << 2)) != 0 && _bs.Gold >= 15000
                && (clearedCargo || _planner.HeldCargo().Count == 0))
            {
                int reqCrew = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
                int supCap = R.Pier.SupplyCapacity();
                double maxDays = reqCrew > 0 ? (supCap / 2.0) * 10.0 / reqCrew : 30.0;
                // R30: the Cape Verde -> Caribbean legs really take 31-42 days, so 25 days of water bounces the fleet back to
                // Cape Verde (13-18 days lost per try). UW4SR_ATL_DAYS sets the water target for the crossing.
                bool atlDays = SpeedrunFlags.AtlanticDays > 0;
                double atlTarget = atlDays ? SpeedrunFlags.AtlanticDays : 25.0;
                if (maxDays < atlTarget - 1.5)
                {
                    _p8SupplyRefitCount++;
                    int needRooms = (int)Math.Ceiling((atlTarget * reqCrew / 10.0 * 2.0 - supCap) / 100.0);
                    needRooms = Math.Clamp(needRooms, 2, atlDays ? 24 : 8);
                    int totalCargo = _bs.PlayerShips.Sum(s => s.RoomTypes.Count(r => r == 10));
                    int cargoFloor = atlDays ? 2 : SpeedrunFlags.NewWorldRecovery && maxDays < 20 ? 4 : 12;
                    int added = 0;
                    foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
                    {
                        if (added >= needRooms || sid == Uw4Constants.NO_SHIP || sid >= W.Ships.Length) continue;
                        Ship sh = W.Ships[sid];
                        byte[] cabins = (byte[])sh.RoomTypes.Clone();
                        int changed = 0;
                        // Prefer converting 21/22 misc rooms first, then tail cargo rooms (10).
                        for (int i = 0; i < cabins.Length && added < needRooms; i++)
                        {
                            if (cabins[i] is 21 or 22)
                            {
                                cabins[i] = 9;
                                changed++;
                                added++;
                            }
                        }
                        for (int i = cabins.Length - 1; i >= 0 && added < needRooms && totalCargo > cargoFloor; i--)
                        {
                            if (cabins[i] == 10)
                            {
                                cabins[i] = 9;
                                changed++;
                                added++;
                                totalCargo--;
                            }
                        }
                        if (changed > 0)
                            orders.Add(NewOrder(town, OrderKind.RemodelShip, $"Atlantic supply refit +{changed} rooms #{sid}",
                                targetShipId: sid, desiredCabins: cabins, desiredSails: null, desiredCannonId: null, maxDays: 12));
                    }
                }
            }
            orders.Add(NewOrder(town, OrderKind.Depart, $"P8 west -> {_bs.TownName(hop)}", destinationTownId: hop, allowAutoSail: true));
            LogPort(town, "P8", hop, orders, $"atlantic rapid={CountRapidGunShips()} supCap={R.Pier.SupplyCapacity()}");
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
        int nwTotal18 = f18 ? NewWorldTowns.Where(t => TownQueries.IsActive(W, t)).Sum(t => ShareOf(t, 18)) : 0;

        // 0. #187 side chain (needed by E263 = #180 + #187 -> #198 map). Run once #18 has no New World shares left
        //    (so #18 doesn't retake ports while we run 6 tavern hops) and while Veracruz #65 is peaceful (before #19 war) or after #19 dies.
        int chainTown = Chain187Town(out string chainWhy);
        // UW4SR_CHAIN_ANGRY：鏈上那個港城市怒氣（TownFlags 4：酒館、遺跡門、交易所都不開）時先不跑支線，
        // 否則在委拉克路斯↔美利達來回幾千天（rS s29：「設施 11 未開」到 8,000 天）。
        bool chainAngry = SpeedrunFlags.ChainAngry && chainTown >= 0 && chainTown < W.Towns.Length && (W.Towns[chainTown].TownFlags & 4) != 0;
        if (chainTown >= 0 && !chainAngry && (!f18 || nwTotal18 == 0) && !IsHostileExclusiveTown(chainTown) && !(chainTown == 65 && AtWar(19) && _planner.Share(65) <= 0))
        {
            // When both forces died (19-first runs) or a siege moved Portobelo shares (R30), its E88 entry holds the fleet until the inn
            // (E159) / gate (E161) step is taken, so take those steps here instead of looping on a rejected departure.
            if (town == 67 && Played(88) && !Played(159))
                orders.Add(NewOrder(67, OrderKind.EnterFacility, "Portobelo inn E159", facilityId: 8));
            if (town == 67 && Played(89) && !Played(161))
                orders.Add(NewOrder(67, OrderKind.EnterFacility, "Portobelo gate E161", facilityId: 11));
            if (town == chainTown)
            {
                if (chainWhy.StartsWith("tavern")) orders.Add(NewOrder(town, OrderKind.EnterFacility, $"#187 chain {chainWhy}", facilityId: 4));
                else if (chainWhy.StartsWith("gate")) orders.Add(NewOrder(town, OrderKind.EnterFacility, "#187 chain Veracruz gate ruin 20", facilityId: 11));
                // "enter" steps (E97 / E121) need a fresh town entry: leave and come back
            }
            int hop = town == chainTown ? NearestOwnedOrAnyTown(CaribbeanTowns.Where(t => t != town && !IsHostileExclusiveTown(t)).ToArray()) : chainTown;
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
            // If both forces died before New World influence reached 1,000, raise influence first so E97 -> #187 can trigger!
            if (!OwnsItem(187) && !Played(121) && !Played(263) && NwInfluence() < 1000)
            {
                if (town is not (69 or 71) && _bs.Gold >= 20000)
                {
                    if (_planner.Share(town) <= 0 && AvailableShareRoom(town) > 0)
                        orders.Add(NewOrder(town, OrderKind.ContractTown, $"#187 inf contract {_bs.TownName(town)}", maxBags: 20, reserveGold: 10000));
                    if (AvailableShareRoom(town) > 0)
                        orders.Add(NewOrder(town, OrderKind.InvestEco, $"#187 inf eco {_bs.TownName(town)}", maxBags: 100, reserveGold: 15000));
                    else if (_planner.Share(town) > 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town))
                        orders.Add(NewOrder(town, OrderKind.InvestMil, $"#187 inf mil {_bs.TownName(town)}", maxBags: 100, reserveGold: 15000));
                }
                int infNext = NewWorldTowns.FirstOrDefault(t => t != town && t is not (69 or 71) && TownQueries.IsActive(W, t) && AvailableShareRoom(t) > 0);
                if (infNext == 0) infNext = town == 65 ? 67 : 65;
                infNext = RouteNewWorldStep(town, infNext);
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 #187 inf -> {_bs.TownName(infNext)}", destinationTownId: infNext, allowAutoSail: true));
                LogPort(town, "P8", infNext, orders, $"#187 inf boost inf6={NwInfluence()}");
                return;
            }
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

        // If any ship needs repair (<85% hull) and this Caribbean port has no shipyard, go straight to the nearest shipyard!
        if (town is not (69 or 71) && (W.Towns[town].FacilityBitmask & (1u << 2)) == 0 && _nav.MinHullRatio() < 0.85)
        {
            int repYard = NearestOwnedOrAnyTown(CaribbeanTowns.Where(t => t != town && !IsHostileExclusiveTown(t) && (W.Towns[t].FacilityBitmask & (1u << 2)) != 0).ToArray());
            if (repYard >= 0 && repYard != town)
            {
                int repHop = RouteNewWorldStep(town, repYard);
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 repair -> {_bs.TownName(repYard)}", destinationTownId: repHop, allowAutoSail: true));
                LogPort(town, "P8", repHop, orders, $"REPAIR_SEEK hull={_nav.MinHullRatio():F2} -> {_bs.TownName(repYard)}");
                return;
            }
        }

        int rapid = CountRapidGunShips();
        bool healthy = rapid >= 3 && _nav.MinHullRatio() >= 0.80 && _bs.PlayerFleet.Fatigue < 40;
        // One force at a time: #18 first if it still has New World shares, else #19 (if #18 escaped to North Sea, don't stall!)
        int tf = (f18 && nwTotal18 > 0) ? 18 : (f19 ? 19 : 18);
        if (SpeedrunFlags.NewWorld19First)
        {
            int nwTotal19 = f19 ? NewWorldTowns.Where(t => TownQueries.IsActive(W, t)).Sum(t => ShareOf(t, 19)) : 0;
            tf = (f19 && nwTotal19 > 0) ? 19 : (f18 ? 18 : 19);
        }

        // Before declaring war on #19, finish #187 chain while Veracruz #65 is still peaceful!
        bool need187BeforeWar19 = !SpeedrunFlags.NewWorld19First && tf == 19 && !AtWar(19) && !OwnsItem(187) && !Played(121) && !Played(263);
        if (need187BeforeWar19 && NwInfluence() < 1000 && town is not (69 or 71))
        {
            int ownedInf = CaribbeanTowns.Count(t => _planner.Share(t) > 0);
            if (_planner.Share(town) <= 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= 3000)
            {
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"pre-19 contract {_bs.TownName(town)}", maxBags: ownedInf < 2 ? 1 : 20, reserveGold: 2000));
                ownedInf++;
            }
            if (_planner.Share(town) > 0 && _bs.Gold >= 80_000)
            {
                if (AvailableShareRoom(town) > 0)
                    orders.Add(NewOrder(town, OrderKind.InvestEco, $"pre-19 #187 inf eco {_bs.TownName(town)}", maxBags: 100, reserveGold: 50_000));
                else if (!SpeedrunGuards.IsMilitaryInvestForbidden(town))
                    orders.Add(NewOrder(town, OrderKind.InvestMil, $"pre-19 #187 inf mil {_bs.TownName(town)}", maxBags: 100, reserveGold: 50_000));
            }
            int nextInf = -1;
            if (ownedInf < 2)
                nextInf = CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && _planner.Share(t) <= 0 && AvailableShareRoom(t) > 0).DefaultIfEmpty(-1).First();
            if (nextInf < 0) nextInf = PickNorthSeaTradePort(town, CaribbeanTowns);
            if (nextInf < 0 || nextInf == town) nextInf = NearestOwnedOrAnyTown(CaribbeanTowns.Where(t => t != town && _planner.Share(t) > 0).DefaultIfEmpty(town).ToArray());
            if (nextInf < 0 || nextInf == town) nextInf = NearestOwnedOrAnyTown(CaribbeanTowns.Where(t => t != town && !IsHostileExclusiveTown(t)).DefaultIfEmpty(town).ToArray());
            nextInf = RouteNewWorldStep(town, nextInf);
            if (_planner.Share(town) > 0 && (_planner.Share(nextInf) > 0 || _planner.HeldCargo().Count > 0))
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"pre-19 trade -> {_bs.TownName(nextInf)}", destinationTownId: nextInf, reserveGold: Math.Min(15000, _bs.Gold / 4)));
            orders.Add(NewOrder(town, OrderKind.Depart, $"pre-19 #187 inf -> {_bs.TownName(nextInf)}", destinationTownId: nextInf, allowAutoSail: true));
            LogPort(town, "P8", nextInf, orders, $"pre-19 inf boost inf6={NwInfluence()}");
            return;
        }

        int tfTowns = Enumerable.Range(0, W.Towns.Length).Count(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0);
        int tfTotal = Enumerable.Range(0, W.Towns.Length).Where(t => TownQueries.IsActive(W, t)).Sum(t => ShareOf(t, tf));
        int tfCap = W.Forces[tf].CapitalTownId;
        long squeezeCost = SqueezeCostOf(tf);
        long warChestGoal = tf == 18 ? Math.Min(Uw4.Bot.Player.Tun.L("G4_WC18_CAP", 550_000L), squeezeCost + Uw4.Bot.Player.Tun.L("G4_WC18_MARGIN", 60_000L)) : Math.Min(Uw4.Bot.Player.Tun.L("G4_WC19_CAP", 2_400_000L), squeezeCost + Uw4.Bot.Player.Tun.L("G4_WC19_MARGIN", 200_000L));

        // 1. Dynamic war chest: compute exact cost to sweep all of tf's ports in ONE clean pass.
        if (!_nwStrike && (_bs.Gold >= warChestGoal || (tfTotal <= 50 && _bs.Gold >= squeezeCost + 25_000L))) _nwStrike = true;
        // R31: strike #19 in stages once a smaller chest is saved; each burst finishes whole ports (canFinishPort below).
        if (!_nwStrike && tf == 19 && SpeedrunFlags.P8Stage > 0 && _bs.Gold >= SpeedrunFlags.P8Stage) _nwStrike = true;
        if (_nwStrike && tf == 19 && _bs.Gold < Math.Min(Uw4.Bot.Player.Tun.L("G4_STRIKE_ABORT", 220_000L), squeezeCost) && tfTotal > 35) _nwStrike = false;
        if (_nwStrike && tf == 18 && _bs.Gold < 35_000 && tfTotal > 15) _nwStrike = false;

        int ownedCarib = CaribbeanTowns.Count(t => _planner.Share(t) > 0);
        // Anti-bankruptcy 2-port rule: always get a 2nd Caribbean port (1 bag) so we can trade if gold runs low!
        if (ownedCarib < 2 && town is not (69 or 71) && _planner.Share(town) <= 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= 3000)
        {
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"2nd Carib base {_bs.TownName(town)}", maxBags: 1, reserveGold: 1000));
            ownedCarib++;
        }

        bool squeezeOk = tf == 18 || _nwStrike || tfTotal <= 40;
        bool warChest = !need187BeforeWar19 && (tf == 18 || _nwStrike);
        bool haveCaribbeanBase = ownedCarib > 0;
        bool declaredWarHere = false;
        if (!AtWar(tf) && warChest && haveCaribbeanBase && town is not (69 or 71) && _planner.Share(town) > 0)
            declaredWarHere = TryQueueGuildDeclareWar(town, orders, tf);

        // 2. Analyze Caribbean vs outer-South-America (71/69) state of tf separately so 71/69 never masks locked Caribbean ports!
        bool caribLocked = CaribbeanTowns.Any(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0 && (IsHostileExclusiveTown(t) || AvailableShareRoom(t) <= 0));
        bool caribReachable = CaribbeanTowns.Any(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0 && !IsHostileExclusiveTown(t) && AvailableShareRoom(t) > 0);
        bool caribNonCapReachable = CaribbeanTowns.Any(t => t != tfCap && TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0 && !IsHostileExclusiveTown(t) && AvailableShareRoom(t) > 0);
        bool outpostLocked = (TownQueries.IsActive(W, 71) && ShareOf(71, tf) > 0 && (IsHostileExclusiveTown(71) || AvailableShareRoom(71) <= 0))
            || (TownQueries.IsActive(W, 69) && ShareOf(69, tf) > 0 && (IsHostileExclusiveTown(69) || AvailableShareRoom(69) <= 0));
        bool outpostReachable = (TownQueries.IsActive(W, 71) && ShareOf(71, tf) > 0 && !IsHostileExclusiveTown(71) && AvailableShareRoom(71) > 0)
            || (TownQueries.IsActive(W, 69) && ShareOf(69, tf) > 0 && !IsHostileExclusiveTown(69) && AvailableShareRoom(69) > 0);

        // If ALL Caribbean ports of tf are 0% and tf only has locked 71/69 + outside (Africa/Europe) ports (e.g. s23 with 6.6M gold!),
        // immediately pursue tf in Africa/Europe (or siege/open 71/69 if no outside ports exist)!
        if (!caribLocked && !caribReachable && outpostLocked && !outpostReachable && !need187BeforeWar19)
        {
            int exOut = Enumerable.Range(0, W.Towns.Length).FirstOrDefault(t => TownQueries.IsActive(W, t) && Array.IndexOf(NewWorldTowns, t) < 0 && ShareOf(t, tf) > 0, -1);
            if (exOut >= 0)
            {
                PlanEscapedForcePursuit(town, orders, tf, exOut, inNw: true);
                return;
            }
            // Only locked 71/69 left: ONLY siege if it is actually a hostile exclusive port (never siege our own 93% shared port!).
            int lockOut = (IsHostileExclusiveTown(71) && ShareOf(71, tf) > 0) ? 71
                : (IsHostileExclusiveTown(69) && ShareOf(69, tf) > 0 ? 69 : -1);
            if (lockOut >= 0)
            {
                double dOut = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[lockOut].MapX, W.TownStatics[lockOut].MapY);
                if (healthy && dOut <= 2200)
                {
                    try
                    {
                        if (R.NavalBattle.ClassifyTownTarget(lockOut) == TownTargetVerdict.Attackable)
                        {
                            TownStatic tst = W.TownStatics[lockOut];
                            _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, lockOut) ?? (tst.SeaEntryX, tst.SeaEntryY);
                            _activeSiegeTown = lockOut;
                            _chaseStartDay = _bs.ElapsedDays;
                            _combat.BeginSiege(lockOut, $"NW outpost siege {_bs.TownName(lockOut)}");
                            orders.Add(NewOrder(town, OrderKind.Depart, $"siege {_bs.TownName(lockOut)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                            LogPort(town, "P8", -1, orders, $"OUTPOST_SIEGE#{lockOut} {NwStatus()}");
                            return;
                        }
                    }
                    catch { }
                }
                int stageOut = lockOut == 71 ? (town == 68 ? 63 : 68) : (town == 71 ? 68 : 71);
                stageOut = RouteNewWorldStep(town, stageOut);
                orders.Add(NewOrder(town, OrderKind.Depart, $"stage outpost -> {_bs.TownName(stageOut)}", destinationTownId: stageOut, allowAutoSail: true));
                LogPort(town, "P8", stageOut, orders, $"OUTPOST_STAGE lock={lockOut} {NwStatus()}");
                return;
            }
        }

        // 3. ALWAYS squeeze THIS port first if squeezable (never let nearby enemy fleets block squeezing!).
        //    Save capital for LAST while non-capital Caribbean ports are still squeezable so we sweep all outposts in one pass!
        //    For #19, require enough gold to finish this port in ONE visit (or >= 350k chunk) so we don't waste 40k nibbles that #19 heals!
        int enemyHere = ShareOf(town, tf);
        int room = AvailableShareRoom(town);
        // R30: a foothold won by siege in a shared/locked capital is eaten by the other owners within weeks, so squeeze it at once.
        bool deferCapital = town == tfCap && caribNonCapReachable && !(SpeedrunFlags.NewWorldSiegeOpen && _planner.Share(town) > 0);
        long invReserve = town is 69 or 71 ? 15_000 : (ownedCarib < 2 ? 45_000 : (_nwStrike ? 25_000 : 40_000));
        long portHereCost = (long)enemyHere * Math.Max(1, W.Towns[town].EconomyDev / 2);
        bool canFinishPort = tf == 18 || _bs.Gold >= Math.Min(portHereCost + invReserve, Uw4.Bot.Player.Tun.L("G4_FINISH_CAP", 380_000L)) || enemyHere <= 10;
        if (squeezeOk && canFinishPort && !deferCapital && enemyHere > 0 && room > 0 && _bs.Gold >= invReserve + 10_000)
        {
            if (_planner.Share(town) <= 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"contract {_bs.TownName(town)}", maxBags: 20, reserveGold: Math.Min(invReserve, 15_000)));
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"squeeze #{tf} {_bs.TownName(town)} ({enemyHere}%)", maxBags: 400, reserveGold: invReserve));
        }
        bool willInvest = orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.ContractTown);
        long estGold = willInvest ? invReserve : _bs.Gold;

        // 4. Landfall / South-America outpost ports (69 / 71):
        //    From Pernambuco (69), ALWAYS hop to Cayenne (71) first (~1,800px); 69 -> Caribbean directly (~4,000px) always aborts!
        if (town is 69 or 71)
        {
            if (town == 71 && squeezeOk && !caribReachable && ShareOf(69, tf) > 0 && !IsHostileExclusiveTown(69) && AvailableShareRoom(69) > 0 && estGold >= 35_000)
            {
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 mop-up -> {_bs.TownName(69)}", destinationTownId: 69, allowAutoSail: true));
                LogPort(town, "P8", 69, orders, $"MOPUP_69 tf={tf} {NwStatus()}");
                return;
            }
            // If Caribbean has 0 shares of tf left and we just cleared 71 (or are at 69) while tf escaped to Africa/Europe, head east immediately!
            bool hasOutsideShare = Enumerable.Range(0, W.Towns.Length).Any(t => TownQueries.IsActive(W, t) && Array.IndexOf(NewWorldTowns, t) < 0 && ShareOf(t, tf) > 0);
            if (!caribReachable && !caribLocked && hasOutsideShare && (town == 69 || willInvest || ShareOf(71, tf) == 0))
            {
                int eastHop = town == 69
                    ? (!IsHostileExclusiveTown(32) ? 32 : (!IsHostileExclusiveTown(72) ? 72 : (!IsHostileExclusiveTown(31) ? 31 : 33)))
                    : 69;
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 pursue east -> {_bs.TownName(eastHop)}", destinationTownId: eastHop, allowAutoSail: true));
                LogPort(town, "P8", eastHop, orders, $"PURSUE_EAST tf={tf} {NwStatus()}");
                return;
            }
            if (town == 69 && !IsHostileExclusiveTown(71))
            {
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 69 -> {_bs.TownName(71)}", destinationTownId: 71, allowAutoSail: true));
                LogPort(town, "P8", 71, orders, $"69->71 {NwStatus()}");
                return;
            }
            int[] hubs = new[] { 63, 68, 62 }.Where(t => !IsHostileExclusiveTown(t)).ToArray();
            if (hubs.Length == 0) hubs = new[] { 64, 67 }.Where(t => !IsHostileExclusiveTown(t)).DefaultIfEmpty(71).ToArray();
            int hub = hubs[_landfallTries++ % hubs.Length];
            orders.Add(NewOrder(town, OrderKind.Depart, $"P8 -> Caribbean {_bs.TownName(hub)}", destinationTownId: hub, allowAutoSail: true));
            LogPort(town, "P8", hub, orders, $"to Caribbean {NwStatus()}");
            return;
        }

        // 5. Hunting (fast 3-day rapid-fire flagship snipe = -2% to ALL warring ports within 3,333px, NO capital floor!):
        //    Only hunt when: (a) need battle to declare war, (b) finishing lone capital at/near floor (<=6% or 0 room),
        //    (c) ALL remaining Caribbean ports of tf are 100% locked (1 quick battle opens ALL of them to 98% at once!),
        //    or (d) total <= 6%. NEVER hunt instead of squeezing open ports!
        bool finishCap = tfTowns == 1 && tfCap < W.Towns.Length && (ShareOf(tfCap, tf) <= 6 || AvailableShareRoom(tfCap) <= 0);
        _p8FinishCap = finishCap || tfTotal <= 12;
        bool needBattleToOpen = caribLocked && !caribReachable && warChest;
        bool needBattleToDeclare = !AtWar(tf) && warChest && !declaredWarHere;
        int target = healthy ? FindNewWorldEnemyFleet(maxDist: (finishCap || needBattleToOpen) ? Uw4.Bot.Player.Tun.I("G4_FLEET_DIST_HI", 2600) : Uw4.Bot.Player.Tun.I("G4_FLEET_DIST_LO", 1800), onlyForce: tf) : -1;
        // Track whether our last HUNT from this same port actually fought a battle; after 2 dry hunts, reposition closer or siege!
        if (_nwLastHuntEngaged >= 0)
        {
            if (_battle.Engaged > _nwLastHuntEngaged) { _nwHuntFails = 0; _nwHuntFailTown = -1; }
            else if (_nwHuntFailTown == town) _nwHuntFails++;
            else { _nwHuntFailTown = town; _nwHuntFails = 1; }
            _nwLastHuntEngaged = -1;
        }
        bool huntDryHere = _nwHuntFailTown == town && _nwHuntFails >= 2;
        bool wantHunt = target >= 0 && !huntDryHere && !need187BeforeWar19 && !willInvest && (needBattleToDeclare || finishCap || needBattleToOpen || tfTotal <= 6 || SpeedrunFlags.P8HuntAggr);

        if (SpeedrunFlags.NewWorldSiegeOpen && healthy && (needBattleToOpen || (SpeedrunFlags.P8SiegeEager && caribLocked && warChest)) && !willInvest && !need187BeforeWar19)
        {
            int siegeO = PickNewWorldSiegeTarget(town, maxMil: 9000, onlyForce: tf, allowShared: true);
            if (siegeO >= 0)
            {
                TownStatic tsO = W.TownStatics[siegeO];
                _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, siegeO) ?? (tsO.SeaEntryX, tsO.SeaEntryY);
                _activeSiegeTown = siegeO;
                _chaseStartDay = _bs.ElapsedDays;
                _combat.BeginSiege(siegeO, $"NW open siege {_bs.TownName(siegeO)}");
                orders.Add(NewOrder(town, OrderKind.Depart, $"open siege {_bs.TownName(siegeO)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                LogPort(town, "P8", -1, orders, $"OPEN_SIEGE#{siegeO}({_bs.TownName(siegeO)},mil={W.Towns[siegeO].MilitaryDev}) {NwStatus()}");
                return;
            }
        }

        if (wantHunt)
        {
            Fleet rf = W.Fleets[target];
            double dCur = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, rf.PosX, rf.PosY);
            // If target fleet is > 900px away (e.g. near Veracruz 65/Merida 66 while we sit at Jamaica 64), reposition to a much closer open Caribbean port first!
            int closerPort = dCur > 900
                ? CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t)
                        && PassMap.PixelDistance(W.TownStatics[t].MapX, W.TownStatics[t].MapY, rf.PosX, rf.PosY) < dCur - 300)
                    .OrderBy(t => PassMap.PixelDistance(W.TownStatics[t].MapX, W.TownStatics[t].MapY, rf.PosX, rf.PosY))
                    .DefaultIfEmpty(-1).First()
                : -1;
            if (closerPort >= 0)
            {
                int repHop = RouteNewWorldStep(town, closerPort);
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 stage hunt -> {_bs.TownName(repHop)}", destinationTownId: repHop, allowAutoSail: true));
                LogPort(town, "P8", repHop, orders, $"STAGE_HUNT f{tf}#{target} d={dCur:F0} -> {_bs.TownName(closerPort)}");
                return;
            }
            _activeHuntFleet = target;
            _huntStartEngaged = _battle.Engaged;
            _nwLastHuntEngaged = _battle.Engaged;
            _nwHuntFailTown = town;
            _chaseStartDay = _bs.ElapsedDays;
            _lastChaseUpdateStep = _bs.Steps;
            _combat.BeginHunt(target, declare: !AtWar(tf), $"NW hunt f#{tf} fleet#{target}");
            orders.Add(NewOrder(town, OrderKind.Depart, $"hunt force #{tf}", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
            LogPort(town, "P8", -1, orders, $"HUNT f{tf}#{target} cap={finishCap} open={needBattleToOpen} towns={tfTowns} total={tfTotal} cost={squeezeCost} {NwStatus()}");
            return;
        }

        // 6. Siege fallback ONLY if all Caribbean ports of tf are locked AND no enemy fleet was nearby to battle-open (-2%)
        if (healthy && needBattleToOpen && !willInvest)
        {
            int siege = PickNewWorldSiegeTarget(town, maxMil: Uw4.Bot.Player.Tun.I("G4_SIEGE_MAXMIL", 6500), onlyForce: tf);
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

        // 7. Next port:
        //    - If < 2 Caribbean ports & low gold, visit an open Caribbean port to contract a 2nd base;
        //    - Else pick next squeezable port of tf (Caribbean non-capital first, then Caribbean capital, then 71/69 mop-up ONLY once Caribbean is done!);
        //    - Else if waiting to intercept fleet (needBattleToOpen / finishCap / !AtWar), sail to tf's core neighborhood;
        //    - Else best Caribbean trade hop to build war chest fast!
        int next = -1;
        if (ownedCarib < 2 && _bs.Gold < 60_000)
            next = CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && _planner.Share(t) <= 0 && AvailableShareRoom(t) > 0).DefaultIfEmpty(-1).First();
        if (next < 0 && squeezeOk && (willInvest || estGold >= 35_000))
            next = PickNewWorldSqueezePort(town, tf, tfTowns, allowOutposts: !caribReachable && !caribLocked);
        if (next < 0 && ((!AtWar(tf) && warChest) || needBattleToOpen || finishCap))
        {
            // Sail to the open Caribbean port closest to tf's remaining Caribbean ports (so we intercept fleets right outside 65/66 or 61/62!)
            int[] tfCarib = CaribbeanTowns.Where(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0).ToArray();
            if (tfCarib.Length > 0)
            {
                next = CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t))
                    .OrderBy(t => tfCarib.Min(et => PassMap.PixelDistance(W.TownStatics[t].MapX, W.TownStatics[t].MapY, W.TownStatics[et].MapX, W.TownStatics[et].MapY)))
                    .DefaultIfEmpty(-1).First();
            }
            if (next < 0)
            {
                int[] staging = tf == 18 ? new[] { 64, 63, 62, 61, 67 } : new[] { 61, 70, 64, 67, 68 };
                next = staging.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t)).DefaultIfEmpty(-1).First();
            }
        }
        bool tradeFallback = next < 0;
        if (tradeFallback) next = PickNorthSeaTradePort(town, CaribbeanTowns);
        if (next < 0 || next == town) next = NearestOwnedOrAnyTown(CaribbeanTowns.Where(t => t != town && !IsHostileExclusiveTown(t)).DefaultIfEmpty(town).ToArray());
        next = RouteNewWorldStep(town, next);
        bool autoSail = true;
        if (SpeedrunFlags.NewWorldTradeBounce && tf == 19 && tradeFallback)
        {
            _nwTradeReturns = town == _nwTradeOrigin && next == _nwTradeHop ? _nwTradeReturns + 1 : 0;
            _nwTradeOrigin = town;
            _nwTradeHop = next;
            autoSail = _nwTradeReturns == 0;
            if (_nwTradeReturns >= 2)
            {
                int[] options = CaribbeanTowns.Where(t => t != town && t != next && !_nav.AngryBlocked(t)
                    && RouteNewWorldStep(town, t) == t).ToArray();
                int alt = PickNorthSeaTradePort(town, options);
                if (alt >= 0) next = alt;
            }
        }
        else _nwTradeOrigin = -1;
        if (_planner.Share(town) > 0 && (_planner.Share(next) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P8 trade -> {_bs.TownName(next)}", destinationTownId: next, reserveGold: willInvest ? 0 : Math.Min(15000, _bs.Gold / 4)));
        orders.Add(NewOrder(town, OrderKind.Depart, $"P8 -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: autoSail));
        LogPort(town, "P8", next, orders, $"tf={tf} strike={_nwStrike} cost={squeezeCost} towns={tfTowns} total={tfTotal} rapid={rapid} {NwStatus()}");
    }

    /// <summary>Handles the case where #18/#19 has 0 New World shares left but still survives in Africa/Europe (e.g. #18 in London/Amsterdam or #19 in West Africa 32/72/29/33).</summary>
    private void PlanEscapedForcePursuit(int town, List<PortOrder> orders, int tf, int exTown, bool inNw)
    {
        bool inNs = Array.IndexOf(NorthSeaTowns, town) >= 0;
        bool exInNs = Array.IndexOf(NorthSeaTowns, exTown) >= 0;
        bool inAf = Array.IndexOf(AfricaTowns, town) >= 0;
        bool exInAf = Array.IndexOf(AfricaTowns, exTown) >= 0;
        int tfTowns = Enumerable.Range(0, W.Towns.Length).Count(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0);
        int tfCap = W.Forces[tf].CapitalTownId;

        // If we are already in the escaped force's region (North Sea, West Africa, or within 1800px), squeeze / hunt / siege it to death!
        if ((exInNs && inNs) || (exInAf && inAf) || (!exInNs && !exInAf && !inNw && PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[exTown].MapX, W.TownStatics[exTown].MapY) <= 1800))
        {
            if (!AtWar(tf) && _planner.Share(town) > 0)
                TryQueueGuildDeclareWar(town, orders, tf);

            int enemyHere = ShareOf(town, tf);
            int room = AvailableShareRoom(town);
            if (enemyHere > 0 && room > 0 && _bs.Gold >= 25_000)
            {
                if (_planner.Share(town) <= 0)
                    orders.Add(NewOrder(town, OrderKind.ContractTown, $"escaped contract {_bs.TownName(town)}", maxBags: 20, reserveGold: 15_000));
                orders.Add(NewOrder(town, OrderKind.InvestEco, $"escaped squeeze #{tf} {_bs.TownName(town)} ({enemyHere}%)", maxBags: 400, reserveGold: 20_000));
            }
            bool willInvestEx = orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.ContractTown);

            int rapid = CountRapidGunShips();
            bool healthy = rapid >= 3 && _nav.MinHullRatio() >= 0.80 && _bs.PlayerFleet.Fatigue < 40;
            bool finishCap = tfTowns == 1 && tfCap < W.Towns.Length && (ShareOf(tfCap, tf) <= 6 || AvailableShareRoom(tfCap) <= 0);
            int target = healthy ? FindNewWorldEnemyFleet(maxDist: 2400, onlyForce: tf) : -1;
            bool locked = Enumerable.Range(0, W.Towns.Length).Any(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0 && (IsHostileExclusiveTown(t) || AvailableShareRoom(t) <= 0));
            bool reachable = Enumerable.Range(0, W.Towns.Length).Any(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0 && !IsHostileExclusiveTown(t) && AvailableShareRoom(t) > 0);

            if (target >= 0 && !willInvestEx && (!AtWar(tf) || finishCap || (locked && !reachable)))
            {
                Fleet rf = W.Fleets[target];
                _activeHuntFleet = target;
                _huntStartEngaged = _battle.Engaged;
                _chaseStartDay = _bs.ElapsedDays;
                _lastChaseUpdateStep = _bs.Steps;
                _combat.BeginHunt(target, declare: !AtWar(tf), $"escaped hunt f#{tf}#{target}");
                orders.Add(NewOrder(town, OrderKind.Depart, $"hunt escaped #{tf}", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
                LogPort(town, "P8", -1, orders, $"ESCAPED_HUNT f{tf}#{target} ex={_bs.TownName(exTown)} {NwStatus()}");
                return;
            }
            if (healthy && locked && !reachable && !willInvestEx)
            {
                int siegeEx = Enumerable.Range(0, W.Towns.Length)
                    .Where(t => t != town && TownQueries.IsActive(W, t) && HoldsExclusive(t, tf) && W.Towns[t].MilitaryDev <= 6500
                        && PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY) <= 1800)
                    .OrderBy(t => W.Towns[t].MilitaryDev).DefaultIfEmpty(-1).First();
                if (siegeEx >= 0)
                {
                    try
                    {
                        if (R.NavalBattle.ClassifyTownTarget(siegeEx) == TownTargetVerdict.Attackable)
                        {
                            TownStatic tst = W.TownStatics[siegeEx];
                            _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, siegeEx) ?? (tst.SeaEntryX, tst.SeaEntryY);
                            _activeSiegeTown = siegeEx;
                            _chaseStartDay = _bs.ElapsedDays;
                            _combat.BeginSiege(siegeEx, $"escaped siege {_bs.TownName(siegeEx)}");
                            orders.Add(NewOrder(town, OrderKind.Depart, $"siege escaped {_bs.TownName(siegeEx)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                            LogPort(town, "P8", -1, orders, $"ESCAPED_SIEGE#{siegeEx} {NwStatus()}");
                            return;
                        }
                    }
                    catch { }
                }
            }
            // Pick best reachable non-NW port of tf (non-capital first), else region staging port
            int nextEx = Enumerable.Range(0, W.Towns.Length)
                .Where(t => t != town && TownQueries.IsActive(W, t) && Array.IndexOf(NewWorldTowns, t) < 0 && ShareOf(t, tf) > 0 && !IsHostileExclusiveTown(t) && AvailableShareRoom(t) > 0)
                .OrderBy(t => t == tfCap ? 1 : 0)
                .ThenBy(t => PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY))
                .DefaultIfEmpty(-1).First();
            if (nextEx < 0)
            {
                int[] regionPool = exInNs ? NorthSeaTowns : (exInAf ? AfricaTowns : NorthSeaTowns);
                nextEx = NearestOwnedOrAnyTown(regionPool.Where(t => t != town && !IsHostileExclusiveTown(t)).ToArray());
            }
            if (inNs && exInNs) nextEx = RouteNorthSeaStep(town, nextEx);
            else if (inAf && exInAf) nextEx = RouteAfricaStep(town, nextEx);
            if (_planner.Share(town) > 0 && (_planner.Share(nextEx) > 0 || _planner.HeldCargo().Count > 0))
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"escaped trade -> {_bs.TownName(nextEx)}", destinationTownId: nextEx, reserveGold: willInvestEx ? 0 : Math.Min(15000, _bs.Gold / 4)));
            orders.Add(NewOrder(town, OrderKind.Depart, $"escaped -> {_bs.TownName(nextEx)}", destinationTownId: nextEx, allowAutoSail: true));
            LogPort(town, "P8", nextEx, orders, $"ESCAPED_PURSUIT f{tf} ex={_bs.TownName(exTown)} {NwStatus()}");
            return;
        }

        // Cross east across Atlantic: Caribbean -> 71 -> 69 -> West Africa (32/72/31/33) -> Las Palmas (31) -> Lisbon (11) -> North Sea
        int hop;
        if (town == 69) hop = !IsHostileExclusiveTown(32) ? 32 : (!IsHostileExclusiveTown(72) ? 72 : (!IsHostileExclusiveTown(31) ? 31 : 33));
        else if (inNw) hop = (town == 71 || IsHostileExclusiveTown(71)) ? 69 : 71;
        else if (town == 32 || town == 72) hop = exInAf ? RouteAfricaStep(town, exTown) : (!IsHostileExclusiveTown(31) ? 31 : 11);
        else if (town == 31) hop = exInAf ? (!IsHostileExclusiveTown(32) ? 32 : (!IsHostileExclusiveTown(72) ? 72 : 33)) : (!IsHostileExclusiveTown(11) ? 11 : 13);
        else if (town is 11 or 12 or 13) hop = exInAf ? 31 : (!IsHostileExclusiveTown(4) ? 4 : (!IsHostileExclusiveTown(3) ? 3 : 5));
        else hop = exInAf && inAf ? RouteAfricaStep(town, exTown) : exTown;
        orders.Add(NewOrder(town, OrderKind.Depart, $"escaped transit -> {_bs.TownName(hop)}", destinationTownId: hop, allowAutoSail: true));
        LogPort(town, "P8", hop, orders, $"ESCAPED_TRANSIT f{tf} ex={_bs.TownName(exTown)}");
    }

    private long SqueezeCostOf(int forceId)
    {
        long sum = 0;
        foreach (int t in NewWorldTowns)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            int sh = ShareOf(t, forceId);
            if (sh <= 0) continue;
            sum += (long)sh * Math.Max(1, W.Towns[t].EconomyDev / 2);
        }
        return sum;
    }

    private int ShareOf(int t, int force)
        => ForceAlive(force) ? W.Towns[t].ForceShares.Where(s => s.ForceId == force).Sum(s => (int)s.SharePercent) : 0;

    private int EnemyShareAt(int t)
        => W.Towns[t].ForceShares.Where(s => (s.ForceId == 18 || s.ForceId == 19) && ForceAlive(s.ForceId)).Sum(s => (int)s.SharePercent);

    private int RouteNewWorldStep(int cur, int goal)
    {
        if (cur == goal) return goal;
        if (cur == 69 && goal != 71 && !IsHostileExclusiveTown(71)) return 71;
        // Our battleship fleet only carries ~16 days of water, so legs over ~1,700px fail the water check (Maracaibo -> Veracruz
        // is 2,900px). Hop through the port that makes the most progress within one safe leg.
        double D(int a, int b) => PassMap.PixelDistance(W.TownStatics[a].MapX, W.TownStatics[a].MapY, W.TownStatics[b].MapX, W.TownStatics[b].MapY);
        double direct = D(cur, goal);
        // straight-line distance understates island detours (Santo Domingo -> Havana is 1,528px straight but fails), so hop in
        // <= 1,000px legs when possible; the last resort picks the shortest leg that still makes progress.
        if (direct <= 1000) return IsHostileExclusiveTown(goal) ? cur : goal;
        int[] pool = (goal is 69 or 71) ? NewWorldTowns : CaribbeanTowns;
        foreach (double leg in new[] { 1000.0, 1700.0, 2400.0 })
        {
            int best = -1;
            double bestKey = double.MaxValue;
            foreach (int h in pool.Append(goal))
            {
                if (h == cur || (goal != 69 && h == 69) || !TownQueries.IsActive(W, h) || IsHostileExclusiveTown(h)) continue;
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
        if (SpeedrunFlags.AtlanticDirect)
        {
            int sailors = Math.Max(1, _bs.PlayerShips.Sum(s => (int)s.SailorCount));
            double maxDays = R.Pier.SupplyCapacity() / 2.0 * 10.0 / sailors;
            TownStatic ts = W.TownStatics[town];
            foreach (int goal in new[] { 63, 62, 61 })
            {
                if (IsHostileExclusiveTown(goal)) continue;
                double est = _nav.EstimateDays(ts.MapX, ts.MapY, goal);
                if (maxDays >= est * 1.3 + 4)
                {
                    _log.Add($"[R30大西洋] d{_bs.ElapsedDays} {_bs.TownName(town)} 直航 {_bs.TownName(goal)} 估 {est:F1} 天 可撐 {maxDays:F1} 天");
                    return goal;
                }
            }
        }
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
        foreach (int t in CaribbeanTowns)
        {
            if (!TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t) || (W.Towns[t].FacilityBitmask & (1u << 2)) == 0) continue;
            bool ready = W.Towns[t].MilitaryDev >= 7000;
            bool canInvest = !SpeedrunGuards.IsMilitaryInvestForbidden(t) && (_planner.Share(t) > 0 || AvailableShareRoom(t) > 0);
            if (!ready && !canInvest) continue;
            int sc = (ready ? 100000 : 0) + (_planner.Share(t) > 0 ? 5000 : 0) + W.Towns[t].MilitaryDev + _planner.Share(t) * 20;
            if (sc > bestScore) { bestScore = sc; best = t; }
        }
        return best;
    }

    private bool PlanNewWorldRebuild(int town, List<PortOrder> orders)
    {
        int rapid = CountRapidGunShips();
        int ships = _bs.ShipCount;
        bool need = rapid < 3 || ships < 4;
        if (!need) return false;
        int yard = PickNewWorldShipyard();
        if (yard < 0) return false;
        bool ready = W.Towns[yard].MilitaryDev >= 7000;
        long needGold = rapid < 3 ? (ready ? 140000 : 190000) : (ready ? 160000 : 260000);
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
            if (_planner.Share(town) <= 0 && AvailableShareRoom(town) > 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"contract NW shipyard {_bs.TownName(town)}", maxBags: 5, reserveGold: 60000));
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

    private int FindNewWorldEnemyFleet(double maxDist, int onlyForce = -1, bool preferMain = false)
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
            bool isMain = (rf == 19 && i == 23) || (rf == 18 && i == 22);
            double sc = d + ships * 150.0 - (preferMain && isMain ? 900.0 : 0.0);
            if (sc < bestScore) { bestScore = sc; best = i; }
        }
        return best;
    }

    private int PickNewWorldSiegeTarget(int curTown, int maxMil, int onlyForce = -1, bool allowShared = false)
    {
        TownStatic cur = W.TownStatics[curTown];
        int best = -1;
        double bestScore = double.MaxValue;
        foreach (int t in NewWorldTowns)
        {
            if (t == curTown || !TownQueries.IsActive(W, t)) continue;
            if (!NewWorldEnemies.Any(f => ForceAlive(f) && (onlyForce < 0 || f == onlyForce)
                && (allowShared ? ShareOf(t, f) > 0 && _planner.Share(t) <= 0 && AvailableShareRoom(t) <= 0 : HoldsExclusive(t, f)))) continue;
            if (W.Towns[t].MilitaryDev > maxMil) continue;
            try { if (R.NavalBattle.ClassifyTownTarget(t) != TownTargetVerdict.Attackable) continue; } catch { continue; }
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            if (d > (allowShared ? 2600 : 1500)) continue;
            double sc = W.Towns[t].MilitaryDev + d * 1.5;
            if (sc < bestScore) { bestScore = sc; best = t; }
        }
        return best;
    }

    private int PickNewWorldSqueezePort(int curTown, int onlyForce = -1, int tfTowns = 2, bool allowOutposts = false)
    {
        TownStatic cur = W.TownStatics[curTown];
        int cap = onlyForce >= 0 && onlyForce < W.Forces.Length ? W.Forces[onlyForce].CapitalTownId : -1;
        int best = -1;
        double bestScore = double.MinValue;
        int[] pool = allowOutposts ? NewWorldTowns : CaribbeanTowns;
        foreach (int t in pool)
        {
            if (t == curTown || !TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t)) continue;
            int enemy = onlyForce >= 0 ? ShareOf(t, onlyForce) : EnemyShareAt(t);
            int room = AvailableShareRoom(t);
            if (enemy <= 0 || room <= 0) continue;
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            double step = Math.Max(1, W.Towns[t].EconomyDev / 2);
            double score = Math.Min(enemy, room) * 1000.0 / step - d / 120.0 * 3.0;
            if (tfTowns > 1 && t == cap) score -= 5000.0;
            if (t is 71 or 69) score -= 3000.0;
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

        // P9 endgame speedrun refit: no more trading needed! Convert spare cargo/misc rooms to supply rooms (type 9)
        // at the first shipyard on the way home so sailable days jumps to 40+d -> zero Luanda<->Cape Town / Atlantic bounces!
        if (!_p9SupplyRefitDone && !inIndia && (W.Towns[town].FacilityBitmask & (1u << 2)) != 0 && _bs.Gold >= 20000)
        {
            bool clearedP9 = false;
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
            {
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "P9 clear cargo for supply refit", destinationTownId: town, reserveGold: 0, sellOnly: true));
                clearedP9 = true;
            }
            if (clearedP9 || _planner.HeldCargo().Count == 0)
            {
                int reqCrew = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
                int supCap = R.Pier.SupplyCapacity();
                double maxDays = reqCrew > 0 ? (supCap / 2.0) * 10.0 / reqCrew : 45.0;
                if (maxDays < 26.5)
                {
                    _p9SupplyRefitDone = true;
                    int needRooms = (int)Math.Ceiling((36.0 * reqCrew / 10.0 * 2.0 - supCap) / 100.0);
                    needRooms = Math.Clamp(needRooms, 4, 10);
                    int added = 0;
                    foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
                    {
                        if (added >= needRooms || sid == Uw4Constants.NO_SHIP || sid >= W.Ships.Length) continue;
                        Ship sh = W.Ships[sid];
                        byte[] cabins = (byte[])sh.RoomTypes.Clone();
                        int changed = 0;
                        for (int i = cabins.Length - 1; i >= 0 && added < needRooms; i--)
                        {
                            if (cabins[i] is 10 or 21 or 22)
                            {
                                cabins[i] = 9;
                                changed++;
                                added++;
                            }
                        }
                        if (changed > 0)
                            orders.Add(NewOrder(town, OrderKind.RemodelShip, $"P9 endgame supply refit +{changed} #{sid}",
                                targetShipId: sid, desiredCabins: cabins, desiredSails: null, desiredCannonId: null, maxDays: 12));
                    }
                }
                else
                {
                    _p9SupplyRefitDone = true;
                }
            }
        }

        // If a required P9 quest/ending port (Basra 38 or Calicut 42) became a 100% hostile monopoly (e.g. #14 Nagapoul took Basra while we were in P7/P8),
        // win 1 quick battle against its owner (-2% opens it!) or siege it so we can enter and trigger E224/E225/E226/E228/E114!
        int reqIndiaPort = allProofs ? 38 : (Played(258) && !OwnsItem(195) ? -1 : (!Played(224) ? 42 : !Played(225) ? 38 : !Played(226) ? 42 : 38));
        if (inIndia && reqIndiaPort >= 0 && IsHostileExclusiveTown(reqIndiaPort))
        {
            int blocker = W.Towns[reqIndiaPort].ForceShares
                .Where(s => s.ForceId != Uw4Constants.NO_FORCE && s.SharePercent > 0)
                .OrderByDescending(s => s.SharePercent).Select(s => (int)s.ForceId).DefaultIfEmpty(-1).First();
            (int fx, int fy) = _nav.FleetPos();
            int bFleet = -1;
            double bestD = 2200;
            if (blocker >= 0 && CountRapidGunShips() >= 3 && _nav.MinHullRatio() >= 0.75)
            {
                for (int i = 0; i < W.Fleets.Length; i++)
                {
                    Fleet f = W.Fleets[i];
                    if (!IsNpcFleetAtSea(f) || _nav.War.FleetForceOf(f) != blocker) continue;
                    double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
                    if (d < bestD) { bestD = d; bFleet = i; }
                }
            }
            if (bFleet >= 0)
            {
                Fleet rf = W.Fleets[bFleet];
                _activeHuntFleet = bFleet;
                _huntStartEngaged = _battle.Engaged;
                _chaseStartDay = _bs.ElapsedDays;
                _lastChaseUpdateStep = _bs.Steps;
                _combat.BeginHunt(bFleet, declare: false, $"P9 open {_bs.TownName(reqIndiaPort)} hunt f#{blocker}");
                orders.Add(NewOrder(town, OrderKind.Depart, $"P9 open {_bs.TownName(reqIndiaPort)}", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
                LogPort(town, "P9", -1, orders, $"OPEN_HUNT port={reqIndiaPort} f#{blocker}#{bFleet} d={bestD:F0}");
                return;
            }
            double dPort = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[reqIndiaPort].MapX, W.TownStatics[reqIndiaPort].MapY);
            if (CountRapidGunShips() >= 3 && _nav.MinHullRatio() >= 0.75 && dPort <= 1500)
            {
                try
                {
                    if (R.NavalBattle.ClassifyTownTarget(reqIndiaPort) == TownTargetVerdict.Attackable)
                    {
                        TownStatic tst = W.TownStatics[reqIndiaPort];
                        _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, reqIndiaPort) ?? (tst.SeaEntryX, tst.SeaEntryY);
                        _activeSiegeTown = reqIndiaPort;
                        _chaseStartDay = _bs.ElapsedDays;
                        _combat.BeginSiege(reqIndiaPort, $"P9 siege {_bs.TownName(reqIndiaPort)}");
                        orders.Add(NewOrder(town, OrderKind.Depart, $"P9 siege {_bs.TownName(reqIndiaPort)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                        LogPort(town, "P9", -1, orders, $"OPEN_SIEGE port={reqIndiaPort} mil={W.Towns[reqIndiaPort].MilitaryDev}");
                        return;
                    }
                }
                catch { }
            }
            int stageInd = reqIndiaPort == 38 ? (town == 41 ? 40 : 41) : (town == 43 ? 44 : 43);
            if (IsHostileExclusiveTown(stageInd)) stageInd = IndiaHopChain.FirstOrDefault(t => t != town && !IsHostileExclusiveTown(t), 40);
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 stage open -> {_bs.TownName(stageInd)}", destinationTownId: stageInd, allowAutoSail: true));
            LogPort(town, "P9", stageInd, orders, $"OPEN_STAGE port={reqIndiaPort} blocker=f#{blocker}");
            return;
        }

        // E210 blocks Basra gate (#38 fac 11) before E225 unless we own #166 (Basra ruin map, at W.Items[166].HomeTownId!).
        if (!allProofs && !Played(225) && !OwnsItem(166) && !R.Ruins.IsDiscovered(38))
        {
            int map166Town = W.Items[166].HomeTownId;
            if (map166Town >= 0 && map166Town < Uw4Constants.TOWN_COUNT && map166Town < W.Towns.Length && !IsHostileExclusiveTown(map166Town))
            {
                if (town == map166Town && _bs.Gold >= 2500)
                {
                    orders.Add(NewOrder(town, OrderKind.GuildBuyItem, "buy #166 Basra ruin map", targetItemId: 166, reserveGold: 500));
                }
                else
                {
                    bool mapInIndia = Array.IndexOf(IndiaTowns, map166Town) >= 0;
                    bool mapInAfrica = Array.IndexOf(AfricaTowns, map166Town) >= 0;
                    bool inAfrica = Array.IndexOf(AfricaTowns, town) >= 0;
                    if (inIndia && mapInIndia)
                    {
                        int hop166 = RouteIndiaStep(town, map166Town);
                        orders.Add(NewOrder(town, OrderKind.Depart, $"P9 fetch #166 -> {_bs.TownName(hop166)}", destinationTownId: hop166, allowAutoSail: false));
                        LogPort(town, "P9", hop166, orders, $"FETCH#166 mapTown={map166Town}");
                        return;
                    }
                    if (mapInAfrica && (inIndia || inAfrica))
                    {
                        int hop166 = inAfrica ? RouteAfricaStep(town, map166Town)
                            : (town is 76 or 39 ? 37 : (town == 40 ? (!IsHostileExclusiveTown(76) ? 76 : 39) : RouteIndiaStep(town, 40)));
                        orders.Add(NewOrder(town, OrderKind.Depart, $"P9 fetch #166 -> {_bs.TownName(hop166)}", destinationTownId: hop166, allowAutoSail: false));
                        LogPort(town, "P9", hop166, orders, $"FETCH#166 mapTown={map166Town}");
                        return;
                    }
                }
            }
        }

        if (allProofs)
        {
            if (town == 38 && !Played(114))
                orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra gate (ending fallback)", facilityId: 11));
            int dest = inIndia ? RouteIndiaStep(town, 38) : EastHomeStep(town);
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 ending -> {_bs.TownName(dest)}", destinationTownId: dest, allowAutoSail: false));
            LogPort(town, "P9", dest, orders, $"E113={Played(113)} E114={Played(114)}");
            return;
        }

        if (!inIndia)
        {
            int hop = EastHomeStep(town);
            if (SpeedrunFlags.P9Truce && Array.IndexOf(AfricaTowns, town) >= 0)
            {
                var blockers = new[] { 34, 74, 36, 75, 37, 76, 39 }.Where(IsHostileExclusiveTown)
                    .SelectMany(t => W.Towns[t].ForceShares.Where(sh => sh.ForceId != Uw4Constants.NO_FORCE && sh.SharePercent > 0 && AtWar(sh.ForceId)).Select(sh => (int)sh.ForceId))
                    .Distinct().ToList();
                foreach (int bf in blockers) TryQueueGuildTruce(town, orders, bf);
                int[] spineA = { 37, 75, 36, 74, 34, 35, 33, 73, 29, 72, 32 };
                if (Array.IndexOf(spineA, hop) > Array.IndexOf(spineA, town))
                {
                    int sailors = Math.Max(1, _bs.PlayerShips.Sum(sh => (int)sh.SailorCount));
                    double maxDays = R.Pier.SupplyCapacity() / 2.0 * 10.0 / sailors;
                    TownStatic tsH = W.TownStatics[town];
                    foreach (int g in new[] { 76, 40, 38 })
                    {
                        if (IsHostileExclusiveTown(g)) continue;
                        double est = _nav.EstimateDays(tsH.MapX, tsH.MapY, g);
                        if (maxDays >= est * 1.3 + 4) { _log.Add($"[R30回程] d{_bs.ElapsedDays} {_bs.TownName(town)} 東非全敵港 直航 {_bs.TownName(g)} 估 {est:F1} 天 可撐 {maxDays:F1} 天 truce={string.Join(",", blockers)}"); hop = g; break; }
                    }
                }
            }
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "clear cargo homeward", destinationTownId: hop, reserveGold: 15000, sellOnly: true));
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 home -> {_bs.TownName(hop)}", destinationTownId: hop, allowAutoSail: true));
            LogPort(town, "P9", hop, orders, "homeward");
            return;
        }

        if (town == 38)
        {
            if (Played(224) && !Played(225)) orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra gate E225", facilityId: 11));
            if (Played(226) && !Played(228)) orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra gate E228", facilityId: 11));
            if (Played(228) && !Played(258)) orders.Add(NewOrder(38, OrderKind.EnterFacility, "Basra dock E258", facilityId: 3));
        }
        if (town == 42)
        {
            if (!Played(224)) orders.Add(NewOrder(42, OrderKind.EnterFacility, "Calicut gate E224", facilityId: 11));
            if (Played(225) && !Played(226)) orders.Add(NewOrder(42, OrderKind.EnterFacility, "Calicut gate E226", facilityId: 11));
        }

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
            int hop195 = RouteIndiaStep(town, 79);
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 -> {_bs.TownName(hop195)} (to #195)", destinationTownId: hop195, allowAutoSail: false));
            LogPort(town, "P9", hop195, orders, "to #195");
            return;
        }

        int goalInd = !Played(224) ? 42 : !Played(225) ? 38 : !Played(226) ? 42 : 38;
        int next = RouteIndiaStep(town, goalInd);
        if (next == town) next = town == 38 ? 40 : 38;
        orders.Add(NewOrder(town, OrderKind.Depart, $"P9 -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: false));
        LogPort(town, "P9", next, orders, $"E224={Played(224)} E225={Played(225)} E226={Played(226)} E228={Played(228)} E258={Played(258)} f11={(W.Towns[38].FacilityBitmask & (1u << 11)) != 0} fl={W.Towns[38].TownFlags} sh38={_planner.Share(38)}");
    }

    /// <summary>Coastal hop chain in India (every leg <= 1,400px: avoids 3,746px Basra->Calicut water aborts).</summary>
    private static readonly int[] IndiaHopChain = { 38, 40, 77, 42, 44, 79 };

    private int RouteIndiaStep(int cur, int goal)
    {
        if (cur == goal) return goal;
        double D(int a, int b) => PassMap.PixelDistance(W.TownStatics[a].SeaEntryX, W.TownStatics[a].SeaEntryY, W.TownStatics[b].SeaEntryX, W.TownStatics[b].SeaEntryY);
        if (D(cur, goal) <= 1450 && !IsHostileExclusiveTown(goal)) return goal;
        int iCur = Array.IndexOf(IndiaHopChain, cur);
        int iGoal = Array.IndexOf(IndiaHopChain, goal);
        if (iCur >= 0 && iGoal >= 0 && iCur != iGoal)
        {
            int dir = iGoal > iCur ? 1 : -1;
            for (int k = iCur + dir; dir > 0 ? k <= iGoal : k >= iGoal; k += dir)
            {
                int cand = IndiaHopChain[k];
                if (TownQueries.IsActive(W, cand) && !IsHostileExclusiveTown(cand)) return cand;
            }
        }
        // Not on chain (e.g. Aden 39 / Socotra 76 / Hormuz 41 / Goa 43): step to closest chain node making progress
        int best = goal;
        double bestKey = double.MaxValue;
        double direct = D(cur, goal);
        foreach (int cand in IndiaHopChain)
        {
            if (cand == cur || !TownQueries.IsActive(W, cand) || IsHostileExclusiveTown(cand)) continue;
            double l = D(cur, cand), rem = D(cand, goal);
            if (l <= 1500 && rem < direct - 150 && rem < bestKey) { bestKey = rem; best = cand; }
        }
        return best;
    }

    /// <summary>New World -> Cape Verde -> around Africa (RouteAfricaStep) -> Socotra/Aden -> Muscat -> Basra.</summary>
    private int EastHomeStep(int town)
    {
        if (town == 69) return !IsHostileExclusiveTown(32) ? 32 : 72;
        if (Array.IndexOf(NewWorldTowns, town) >= 0) return town == 71 || IsHostileExclusiveTown(71) ? 69 : 71;
        if (Array.IndexOf(AfricaTowns, town) >= 0)
        {
            if (town == 37) return !IsHostileExclusiveTown(76) ? 76 : 39;
            return RouteAfricaStep(town, 37);
        }
        if (town is 76 or 39) return !IsHostileExclusiveTown(40) ? 40 : 38;
        if (town is 11 or 12 or 13 or 30 or 31) return 32;
        if (Array.IndexOf(IndiaTowns, town) >= 0) return RouteIndiaStep(town, 38);
        return 32;
    }
}
