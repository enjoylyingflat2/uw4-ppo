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
    private bool _p9SupplyRefitDone;
    private int _nwHuntFailTown = -1;
    private int _nwHuntFails;
    private int _nwLastHuntEngaged = -1;
    private int _nwTradeOrigin = -1;
    private int _nwTradeHop = -1;
    private int _nwTradeReturns;
    private int _nwFastTf = -1;
    private bool _nwFastOn;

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
                    held.Add($"{t}:{sh.ForceId}={sh.SharePercent}%/me{_planner.Share(t)}/m{W.Towns[t].MilitaryDev}/e{W.Towns[t].EconomyDev}");
        }
        return $"rapid={CountRapidGunShips()}/{_bs.ShipCount} inf6={NwInfluence()} [{string.Join(" ", parts)}] shares{{{string.Join(" ", held)}}} tr18={W.Forces[18].TreasuryGold} tr19={W.Forces[19].TreasuryGold} cap18={W.Forces[18].CapitalTownId} cap19={W.Forces[19].CapitalTownId}";
    }

    private bool ForceAlive(int f) => f >= 0 && f < W.Forces.Length && W.Forces[f].CapitalTownId != 98;

    private void UpdatePhaseGate4()
    {
        if (_phase == 7 && OwnsItem(192) && CountRapidGunShips() >= (NormSaveOn ? 3 : 4))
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

    /// <summary>NAVAL_V2: the flagship has an empty gun room, or idle officers could be seated for escort captaincy.</summary>
    private bool NeedsCombatDeck(bool escortsNeedCaptain)
    {
        int flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP || flagId >= W.Ships.Length) return false;
        byte[] rooms = W.Ships[flagId].RoomTypes;
        var gunRooms = Enumerable.Range(0, Math.Min(rooms.Length, W.FlagshipCabinPersonIds.Length)).Where(k => rooms[k] == 8).ToList();
        bool noGunner = gunRooms.Count > 0 && gunRooms.All(k => W.FlagshipCabinPersonIds[k] == Uw4Constants.NO_PERSON);
        var cands = R.Deck.RankCandidates(8).Where(pid => pid != W.ProtagonistId).ToList();
        return noGunner && cands.Count > 0 || escortsNeedCaptain && cands.Any(pid => Array.IndexOf(W.FlagshipCabinPersonIds, (byte)pid) < 0);
    }

    private void PlanOrdersForGate4()
    {
        int town = _bs.CurrentTown;
        var orders = new List<PortOrder>();
        _battle.MinRapidKiteShips = 3;
        _battle.PureRapidKite = _phase >= 8;
        if (_phase >= 8) { _battle.KiteOrbitDist = 74; _battle.KiteThreatDist = 60; }
        _battle.WipeFleetMode = false;
        _battle.CaptureFlagshipMode = false;
        bool nwCombat = _phase == 8 && Array.IndexOf(CaribbeanTowns, town) >= 0 && NewWorldEnemies.Any(ForceAlive);

        bool wantDeAnger = (W.Towns[town].TownFlags & 4) != 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town);
        if (wantDeAnger && _bs.Gold >= 45000)
        {
            if (_planner.Share(town) <= 0 && AvailableShareRoom(town) > 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, "palace de-anger contract", maxBags: 1, reserveGold: 35000));
            orders.Add(NewOrder(town, OrderKind.InvestMil, "palace de-anger", maxBags: RichDeAngerBags(40), reserveGold: 35000));
        }

        if (_bs.PlayerFleet.Fatigue >= 28 && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0 && _bs.Gold >= 500)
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

        // NAVAL_V2 fleet setup: the combat deck fills every flagship gun room (the first one is the flagship's gunner: range 86 -> 99,
        // reload 112 -> ~97 frames) and seats idle officers; then each rapid-fire escort gets an officer captain from a spare cabin.
        var needCaptain = SpeedrunFlags.NavalV2 && nwCombat
            ? _bs.PlayerFleet.ShipInstanceIds.Skip(1).Where(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length
                && W.Ships[id].CannonId == 5 && !_port.HasOfficerCaptain(id)).Select(id => (int)id).ToList()
            : new List<int>();
        if (NeedsDeckUpdate() || (SpeedrunFlags.NavalV2 && nwCombat && NeedsCombatDeck(needCaptain.Count > 0)))
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, "deck", deckMode: nwCombat ? DeckTemplate.Combat : DeckTemplate.SailTrade));
        if ((W.Towns[town].FacilityBitmask & (1u << 2)) != 0)
            foreach (int id in needCaptain) orders.Add(NewOrder(town, OrderKind.AppointCaptain, "NAVAL_V2 escort captain", targetShipId: id));

        bool econRules = (SpeedrunFlags.NewWorldEcon || SpeedrunFlags.NewWorldV2) && _phase == 8;
        _port.FullResupply = econRules;
        _battle.MaxKiteEnemyRatio = econRules ? SpeedrunFlags.P8HuntRatio + 0.2 : double.MaxValue;
        if (_phase == 8)
        {
            if (SpeedrunFlags.NewWorldV2) V2CheckHop(town);
            PlanPhase8NewWorld(town, orders);
            if (SpeedrunFlags.NewWorldV2) V2RecordHop(orders);
        }
        else PlanPhase9IndiaEnd(town, orders);
        _port.BeginVisit(orders);
    }

    // ───────────────────────── P8: New World #198 ─────────────────────────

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

        // V2 rich: chasing #18/#19 ports outside the New World (PlanPhase8Rich sent us here)
        if (SpeedrunFlags.NewWorldV2 && !inNw && _v2Tf >= 0 && V2Rich && V2OutsidePort(V2Foes().Where(AtWar).ToArray(), out int outsideForce) is int outside and >= 0)
        {
            PlanEscapedForcePursuit(town, orders, outsideForce, outside, inNw: false);
            return;
        }

        if (!inNw)
        {
            if (NormSaveOn) { NormTruce(town, orders); NormRefit(town, orders); }
            if (PlanSaveVisit(town, orders)) return;
            if (NormSaveOn && NormRefitTrip(town, orders)) return;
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
                if (maxDays < 23.5)
                {
                    _p8SupplyRefitCount++;
                    int needRooms = (int)Math.Ceiling((25.0 * reqCrew / 10.0 * 2.0 - supCap) / 100.0);
                    needRooms = Math.Clamp(needRooms, 2, 8);
                    int totalCargo = _bs.PlayerShips.Sum(s => s.RoomTypes.Count(r => r == 10));
                    int cargoFloor = SpeedrunFlags.NewWorldRecovery && maxDays < 20 ? 4 : 12;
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
        bool econ = SpeedrunFlags.NewWorldEcon || SpeedrunFlags.NewWorldV2;

        // 0. #187 side chain (needed by E263 = #180 + #187 -> #198 map). Run once #18 has no New World shares left
        //    (so #18 doesn't retake ports while we run 6 tavern hops) and while Veracruz #65 is peaceful (before #19 war) or after #19 dies.
        //    ECON: once the #19 war is on, finish #19 first (the chain's 6 hops would leave the swept ports to in-port buy-back).
        //    V2 rich: only after #19 falls (a truce mid-campaign sent seed 24 into a 1,900-day loop short of Veracruz).
        int chainTown = Chain187Town(out string chainWhy);
        if (chainTown >= 0 && (!f18 || nwTotal18 == 0) && !IsHostileExclusiveTown(chainTown) && !(chainTown == 65 && AtWar(19) && _planner.Share(65) <= 0)
            && !(econ && f19 && AtWar(19)) && !(SpeedrunFlags.NewWorldV2 && f19 && V2Rich))
        {
            if (town == chainTown)
            {
                if (chainWhy.StartsWith("tavern")) orders.Add(NewOrder(town, OrderKind.EnterFacility, $"#187 chain {chainWhy}", facilityId: 4));
                if (SpeedrunFlags.KnifeSheath && chainWhy == "tavern E187")
                    orders.Add(NewOrder(town, OrderKind.EnterFacility, "#187 chain Veracruz gate ruin 20 (E187 #173)", facilityId: 11));
                else if (chainWhy.StartsWith("gate")) orders.Add(NewOrder(town, OrderKind.EnterFacility, "#187 chain Veracruz gate ruin 20", facilityId: 11));
                // "enter" steps (E97 / E121) need a fresh town entry: leave and come back
            }
            // both forces gone before the chain ends (V2 rich runs it after #19 falls): entering Portobelo plays E88; once E89
            // has played, its pier replays E160 (back to the street) until the gate E161 (seed 24 sat there for 270k steps)
            if (town == 67 && Played(88) && !Played(161))
            {
                orders.Insert(0, NewOrder(67, OrderKind.EnterFacility, "Portobelo gate E161", facilityId: 11));
                if (!Played(159)) orders.Insert(0, NewOrder(67, OrderKind.EnterFacility, "Portobelo inn E159", facilityId: 8));
            }
            int hop = town == chainTown ? NearestOwnedOrAnyTown(CaribbeanTowns.Where(t => t != town && !IsHostileExclusiveTown(t)).DefaultIfEmpty(town).ToArray()) : chainTown;
            if (town == chainTown && !chainWhy.StartsWith("enter") && !(SpeedrunFlags.KnifeSheath && chainWhy == "tavern E187"))
                hop = Chain187NextTownAfter(chainWhy, hop);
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
        // P8W rich: a repair trip only under 60% (any yard visit repairs from 90% anyway); at 85% the hop on the way to the
        // last capital turned back every time (seed 2: Havana -> Merida -> back to Havana five times, 165 days)
        double repairBelow = P8wOn && SpeedrunFlags.NewWorldV2 && V2Rich ? P8wRepairHull : 0.85;
        if (town is not (69 or 71) && (W.Towns[town].FacilityBitmask & (1u << 2)) == 0 && _nav.MinHullRatio() < repairBelow)
        {
            int[] yards = CaribbeanTowns.Where(t => t != town && !IsHostileExclusiveTown(t) && (W.Towns[t].FacilityBitmask & (1u << 2)) != 0).ToArray();
            // ECON: nearest by sailing route, skipping angry ports (their shipyard is shut after a siege)
            int repYard = econ
                ? yards.Where(t => (W.Towns[t].TownFlags & 4) == 0).OrderBy(t => RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, town, t)).DefaultIfEmpty(-1).First()
                : yards.Length > 0 ? NearestOwnedOrAnyTown(yards) : -1; // NearestOwnedOrAnyTown throws on an empty list (most likely the NAVAL_V2-alone Colab crash: non-econ path, no open yard)
            if (repYard >= 0 && repYard != town)
            {
                // P8W: squeeze this port before the repair trip (seed 18 left Merida for the yard 6 times without touching it)
                if (P8wOn && SpeedrunFlags.NewWorldV2 && V2Rich) { PlanPhase8Rich(town, orders, repYard); return; }
                int repHop = RouteNewWorldStep(town, repYard);
                orders.Add(NewOrder(town, OrderKind.Depart, $"P8 repair -> {_bs.TownName(repYard)}", destinationTownId: repHop, allowAutoSail: true));
                LogPort(town, "P8", repHop, orders, $"REPAIR_SEEK hull={_nav.MinHullRatio():F2} -> {_bs.TownName(repYard)}");
                return;
            }
        }

        if (SpeedrunFlags.NewWorldV2) { PlanPhase8V2(town, orders); return; }

        int rapid = CountRapidGunShips();
        bool healthy = rapid >= 3 && _nav.MinHullRatio() >= 0.80 && _bs.PlayerFleet.Fatigue < 40;
        // One force at a time: #18 first if it still has New World shares, else #19 (if #18 escaped to North Sea, don't stall!)
        int tf = (f18 && nwTotal18 > 0) ? 18 : (f19 ? 19 : 18);

        // Before declaring war on #19, finish #187 chain while Veracruz #65 is still peaceful!
        bool need187BeforeWar19 = tf == 19 && !AtWar(19) && !OwnsItem(187) && !Played(121) && !Played(263);
        // ECON: below 1,000 New World influence the chain can't start; squeezing #19 earns that influence, and the chain also runs
        // after #19 falls, so go to war instead of buying influence (seed 23 sat here 2,600 days on Caribbean trade income).
        if (econ && NwInfluence() < 1000) need187BeforeWar19 = false;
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
        long warChestGoal = tf == 18 ? Math.Min(550_000L, squeezeCost + 60_000L) : Math.Min(2_400_000L, squeezeCost + 200_000L);

        // P8_FAST keep levels: the capital can only be squeezed to its fleet floor (TownShareRules.cs:273-277), every other
        // port is left at an even keep >= that floor, so ceil(keep/2) victories (NavalBattleRules.Loot.cs:367, no floor) clear
        // all ports in the same battle and CheckLostTown (NpcFleetRules.AutoSiege.cs:404) dissolves the force.
        // ECON: the strike flag is per force too; #18's carried over would declare war on #19 at once with #18-sized money,
        // and at war #19 buys our Caribbean shares back while we save (seeds 11/14 lost 2,000+ days this way)
        if (SpeedrunFlags.NewWorldFast && tf != _nwFastTf) { _nwFastTf = tf; _nwFastOn = false; if (econ) _nwStrike = false; }
        int fastKeep = SpeedrunFlags.NewWorldFastKeep;
        int fastCapTarget = Math.Max(Math.Min(1, fastKeep), CountActiveForceFleets(tf));
        int FastExcess(int t) => Math.Max(0, ShareOf(t, tf) - (t == tfCap ? fastCapTarget : fastKeep));
        // (Military bags, M/2, squeeze the same way, but the pool raises the town's military and with it the siege gate
        // (seed 11 Jamaica 8,546 vs gate 7,692 after a cheaper-bag test), so the squeeze stays commercial.)
        long SqueezeStep(int t) => Math.Max(1, W.Towns[t].EconomyDev / 2);
        long FastCost(int t) => (long)FastExcess(t) * SqueezeStep(t);
        // ECON: #18 is swept pay-as-you-go but keeps a trade float once we hold two Caribbean ports to trade between (an empty
        // purse earns nothing; without two ports there is no trade at all, so squeeze with what we have: squeezed % is our quota)
        long fastReserve = econ && tf == 18 && CaribbeanTowns.Count(t => _planner.Share(t) > 0) >= 2 ? 100_000L : 20_000L;
        // ECON: a 100% port another (peaceful) force shares can't be sieged without that force's -50 friendship (TownCaptured,
        // NpcFleetRules.AutoSiege.cs:283) -> it declares war (Jamaica #64 = #18 + #19). Leave it to the victory that opens 2% room.
        bool SharedLock(int t) => econ && IsHostileExclusiveTown(t) && W.Towns[t].ForceShares.Any(s =>
            s.ForceId != Uw4Constants.NO_FORCE && s.ForceId != W.PlayerForceId && s.SharePercent > 0 && !AtWar(s.ForceId));
        int[] fastPorts = CaribbeanTowns.Where(t => TownQueries.IsActive(W, t) && FastExcess(t) > 2).ToArray();
        long fastCost = CaribbeanTowns.Where(t => TownQueries.IsActive(W, t)).Sum(FastCost);
        // commit to the fast plan for this force only with twice the keep-level squeeze in hand (buy-backs and re-sieges during the
        // sweep roughly double the bill; an underfunded fast sweep is slower than the old P8), until then the old P8 runs.
        // ECON: #18 is not in the in-port buy-back list (NpcFleetRules.Tick.cs:676) and only buys back on its own trade visits
        // (PortTrade.cs:277-291), so it is swept pay-as-you-go; #19 rests in port and buys back daily, so it waits for 1.2x + 200k.
        long fastNeed = !econ ? 2 * fastCost + 200_000L : tf == 18 ? 0 : fastCost * 6 / 5 + 200_000L;
        if (SpeedrunFlags.NewWorldFast && !_nwFastOn && _bs.Gold >= fastNeed) { _nwFastOn = true; _nwStrike = true; }
        bool fast = _nwFastOn;
        bool fastFinish = fast && AtWar(tf) && fastPorts.All(t => SharedLock(t) || (econ && _nav.AngryBlocked(t)));

        // 1. Dynamic war chest: compute exact cost to sweep all of tf's ports in ONE clean pass.
        if (!fast)
        {
            if (!_nwStrike && (_bs.Gold >= warChestGoal || (tfTotal <= 50 && _bs.Gold >= squeezeCost + 25_000L))) _nwStrike = true;
            if (_nwStrike && tf == 19 && _bs.Gold < Math.Min(220_000L, squeezeCost) && tfTotal > 35) _nwStrike = false;
            if (_nwStrike && tf == 18 && _bs.Gold < 35_000 && tfTotal > 15) _nwStrike = false;
        }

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
        bool deferCapital = town == tfCap && caribNonCapReachable;
        long invReserve = town is 69 or 71 ? 15_000 : (ownedCarib < 2 ? 45_000 : (_nwStrike ? 25_000 : 40_000));
        long portHereCost = (long)enemyHere * Math.Max(1, W.Towns[town].EconomyDev / 2);
        bool canFinishPort = tf == 18 || _bs.Gold >= Math.Min(portHereCost + invReserve, 380_000L) || enemyHere <= 10;
        if (fast)
        {
            // squeeze this port down to its keep level in one stay (20 bags/day), any port order, capital included
            int ex = FastExcess(town);
            long step = SqueezeStep(town);
            if (AtWar(tf) && _nwStrike && ex > 0 && room > 0 && _bs.Gold >= fastReserve + Math.Min(ex, 20) * step)
            {
                if (_planner.Share(town) <= 0)
                    orders.Add(NewOrder(town, OrderKind.ContractTown, $"contract {_bs.TownName(town)}", maxBags: 20, reserveGold: 15_000));
                int fill = _planner.Share(town) > 0 ? UnoccupiedShare(town) : 0;
                // a sieged port is angry: exchange closed, so squeeze with palace military investment (also rolls the anger off)
                bool angry = (W.Towns[town].TownFlags & 4) != 0;
                orders.Add(NewOrder(town, angry ? OrderKind.InvestMil : OrderKind.InvestEco,
                    $"fast squeeze #{tf} {_bs.TownName(town)} ({enemyHere}% -> keep {enemyHere - ex}%)", maxBags: ex + fill, reserveGold: fastReserve));
            }
        }
        else if (squeezeOk && canFinishPort && !deferCapital && enemyHere > 0 && room > 0 && _bs.Gold >= invReserve + 10_000)
        {
            if (_planner.Share(town) <= 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"contract {_bs.TownName(town)}", maxBags: 20, reserveGold: Math.Min(invReserve, 15_000)));
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"squeeze #{tf} {_bs.TownName(town)} ({enemyHere}%)", maxBags: 400, reserveGold: invReserve));
        }
        // ECON: while saving for #19 (peace), take the room #18 left behind before #19 buys it at peace (seed 23: #19 went
        // 4 -> 9 towns and its bill 1.3M -> 1.5M while we saved). Same E/2 per % we would pay to squeeze it back later, and
        // it is trade quota and New World influence now.
        if (econ && tf == 19 && !AtWar(19) && Array.IndexOf(CaribbeanTowns, town) >= 0 && UnoccupiedShare(town) > 0
            && !orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.ContractTown) && _bs.Gold >= 60_000 + Math.Max(1, W.Towns[town].EconomyDev / 2))
        {
            int vacant = UnoccupiedShare(town);
            if (_planner.Share(town) <= 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"claim vacant {_bs.TownName(town)}", maxBags: Math.Min(20, vacant), reserveGold: 50_000));
            else
                orders.Add(NewOrder(town, OrderKind.InvestEco, $"claim vacant {_bs.TownName(town)} ({vacant}%)", maxBags: vacant, reserveGold: 50_000));
        }
        bool willInvest = orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.ContractTown);
        long estGold = willInvest ? invReserve : _bs.Gold;

        // P8_FAST sweep: nearest port above its keep level; a 100% tf port is sieged first (TownCaptured: tf -12, we +10,
        // NavalBattleRules.Siege.cs:128 -> NpcFleetRules.AutoSiege.cs:283), the rest are entered and squeezed. Once every
        // port sits at its keep level, the hunt below (fastFinish) collects the finishing victories.
        if (fast && AtWar(tf) && _nwStrike && town is not (69 or 71) && fastPorts.Length > 0)
        {
            bool fastHealthy = CountRapidGunShips() >= 3 && _nav.MinHullRatio() >= 0.80 && _bs.PlayerFleet.Fatigue < 40;
            double Dist(int t) => PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            int goal = fastPorts.Where(t => t != town && (fastHealthy || !IsHostileExclusiveTown(t)) && !SharedLock(t) && !(econ && _nav.AngryBlocked(t))
                    && estGold >= fastReserve + Math.Min(FastExcess(t), 20) * SqueezeStep(t))
                .OrderBy(Dist).DefaultIfEmpty(-1).First();
            if (goal >= 0)
            {
                if (IsHostileExclusiveTown(goal) && Dist(goal) <= 1500 && !willInvest)
                {
                    bool attackable = false;
                    try { attackable = R.NavalBattle.ClassifyTownTarget(goal) == TownTargetVerdict.Attackable; } catch { }
                    if (attackable)
                    {
                        TownStatic gst = W.TownStatics[goal];
                        _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, goal) ?? (gst.SeaEntryX, gst.SeaEntryY);
                        _activeSiegeTown = goal;
                        _chaseStartDay = _bs.ElapsedDays;
                        _combat.BeginSiege(goal, $"P8 fast siege {_bs.TownName(goal)}");
                        orders.Add(NewOrder(town, OrderKind.Depart, $"fast siege {_bs.TownName(goal)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                        LogPort(town, "P8", -1, orders, $"FAST_SIEGE#{goal} keep={fastKeep}/{fastCapTarget} {NwStatus()}");
                        return;
                    }
                }
                int fastHop = RouteNewWorldStep(town, goal);
                if (fastHop != town)
                {
                    if (_planner.Share(town) > 0 && (_planner.Share(fastHop) > 0 || _planner.HeldCargo().Count > 0))
                        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P8 trade -> {_bs.TownName(fastHop)}", destinationTownId: fastHop, reserveGold: willInvest ? 0 : Math.Min(15000, _bs.Gold / 4)));
                    orders.Add(NewOrder(town, OrderKind.Depart, $"P8 fast sweep -> {_bs.TownName(fastHop)}", destinationTownId: fastHop, allowAutoSail: true));
                    LogPort(town, "P8", fastHop, orders, $"FAST_SWEEP goal={_bs.TownName(goal)} tf={tf} keep={fastKeep}/{fastCapTarget} cost={fastCost} left={fastPorts.Length} {NwStatus()}");
                    return;
                }
            }
        }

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
        bool needBattleToOpen = caribLocked && !caribReachable && warChest;
        bool needBattleToDeclare = !AtWar(tf) && warChest && !declaredWarHere;
        int target = healthy ? FindNewWorldEnemyFleet(maxDist: (finishCap || needBattleToOpen || fastFinish) ? 2600 : 1800, onlyForce: tf) : -1;
        // Track whether our last HUNT from this same port actually fought a battle; after 2 dry hunts, reposition closer or siege!
        if (_nwLastHuntEngaged >= 0)
        {
            if (_battle.Engaged > _nwLastHuntEngaged) { _nwHuntFails = 0; _nwHuntFailTown = -1; }
            else if (_nwHuntFailTown == town) _nwHuntFails++;
            else { _nwHuntFailTown = town; _nwHuntFails = 1; }
            _nwLastHuntEngaged = -1;
        }
        bool huntDryHere = _nwHuntFailTown == town && _nwHuntFails >= 2;
        bool wantHunt = target >= 0 && !huntDryHere && !need187BeforeWar19 && !willInvest && (needBattleToDeclare || finishCap || needBattleToOpen || tfTotal <= 6 || fastFinish);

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
            LogPort(town, "P8", -1, orders, $"HUNT f{tf}#{target} cap={finishCap} open={needBattleToOpen} fast={fastFinish} keep={fastKeep}/{fastCapTarget} towns={tfTowns} total={tfTotal} cost={squeezeCost} {NwStatus()}");
            return;
        }

        // 6. Siege fallback ONLY if all Caribbean ports of tf are locked AND no enemy fleet was nearby to battle-open (-2%)
        if (healthy && needBattleToOpen && !willInvest)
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

        // 7. Next port:
        //    - If < 2 Caribbean ports & low gold, visit an open Caribbean port to contract a 2nd base;
        //    - Else pick next squeezable port of tf (Caribbean non-capital first, then Caribbean capital, then 71/69 mop-up ONLY once Caribbean is done!);
        //    - Else if waiting to intercept fleet (needBattleToOpen / finishCap / !AtWar), sail to tf's core neighborhood;
        //    - Else best Caribbean trade hop to build war chest fast!
        int next = -1;
        if (ownedCarib < 2 && _bs.Gold < 60_000)
            next = CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && _planner.Share(t) <= 0 && AvailableShareRoom(t) > 0).DefaultIfEmpty(-1).First();
        // ECON fast: the sweep above already picks the next affordable port above keep; this picker would also pick ports at keep
        if (next < 0 && squeezeOk && (willInvest || estGold >= 35_000) && !(econ && fast && caribReachable))
            next = PickNewWorldSqueezePort(town, tf, tfTowns, allowOutposts: !caribReachable && !caribLocked);
        if (next < 0 && ((!AtWar(tf) && warChest) || needBattleToOpen || finishCap || fastFinish))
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
        LogPort(town, "P8", next, orders, $"tf={tf} strike={_nwStrike} cost={squeezeCost} fast={fastCost}/{fastPorts.Length}/keep{fastKeep} towns={tfTowns} total={tfTotal} rapid={rapid} {NwStatus()}");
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
                nextEx = NearestOwnedOrAnyTown(regionPool.Where(t => t != town && !IsHostileExclusiveTown(t)).DefaultIfEmpty(town).ToArray());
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
                if (SpeedrunFlags.NewWorldV2 && h != goal && V2Avoided(h)) continue;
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
    private int PickNewWorldShipyard(int here = -1)
    {
        int best = -1, bestScore = int.MinValue;
        foreach (int t in CaribbeanTowns)
        {
            // P8Y_FIX (docs/claude_line/AQ item 5): a yard we failed to reach twice is avoided for 60 days (V2CheckHop); s408 still
            // picked it four times from Maracaibo (d3834-3928) and lost 109 days. Use it only once there.
            if (SpeedrunFlags.P8yFix && t != here && V2Avoided(t)) continue;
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
        P8Settle(town);
        int rapid = CountRapidGunShips();
        int ships = _bs.ShipCount;
        bool need = rapid < 3 || ships < SpeedrunFlags.P8RebuildShips;
        if (!need || P8Banned("refit", 0)) return false;
        int yard = PickNewWorldShipyard(town);
        if (yard < 0) return false;
        bool ready = W.Towns[yard].MilitaryDev >= 7000;
        if (!ready && SpeedrunGuards.MilitaryDevNextMonth(W, yard) >= 7000) return false; // paid for: 7,000 at the month start
        long needGold = rapid < 3 ? (ready ? 140000 : 190000) : (ready ? 160000 : 260000);
        // LOOP_FIX: at a ready yard the visit buys only from 160k (fleet < 5) and refits only from 190k (canDo below); with less the
        // fleet sailed yard <-> hop without trading (claude-sail normal s3: Portobelo <-> Maracaibo at 148k, to day 8,000)
        if (SpeedrunFlags.LoopFix && ready) needGold = Math.Max(needGold, ships < 5 ? 160000 : 190000);
        if (_bs.Gold < needGold) return false;
        // P8 rich fights on with two working rapid-fire ships in a fleet of 4+ (P8Rich healthy): no detour to the yard then, only a
        // refit when the campaign docks there anyway, and the campaign goes on from it (the rebuild used to pre-empt it at rapid=2 and
        // send us yard -> hop). Two rapid ships in a fleet of 3 is too thin: seed 1 fought that way 440 days (hull down to 16%) where
        // the rebuild (now one visit, see below) ended P8 311 days sooner (921 vs 1,232).
        bool richFight = SpeedrunFlags.NewWorldV2 && V2Rich && rapid >= SpeedrunFlags.P8RichRapid && ships >= SpeedrunFlags.P8RebuildShips;
        if (richFight && town != yard) return false;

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
            if (richFight) return false;
            int hop = RebuildHop(town);
            orders.Add(NewOrder(town, OrderKind.Depart, $"rebuild hop -> {_bs.TownName(hop)}", destinationTownId: RouteNewWorldStep(town, hop), allowAutoSail: true));
            LogPort(town, "P8", hop, orders, $"REBUILD invest mil={W.Towns[town].MilitaryDev} gold={_bs.Gold}");
            return true;
        }

        long est = _bs.Gold;
        // a cargo room still holding goods cannot be changed (RemodelSession.CycleRoom; seed 28 kept 2 of 3 guns as cargo rooms)
        if (_planner.HeldCargo().Count > 0)
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "sell before refit", destinationTownId: town, reserveGold: 0, sellOnly: true));
        // buy first and stop: the empty queue replans in this same visit (Gate4 port loop), so the new ship is refit now and not
        // on the next visit (seed 28 sailed yard -> Merida -> yard, 20 days, to refit the ship it had just bought)
        if (ships < 5 && est >= 160000 && _rebuildBuyVisit != _bs.ArrivalSerial)
        {
            _rebuildBuyVisit = _bs.ArrivalSerial;
            orders.Add(NewOrder(town, OrderKind.BuyNewShip, "NW buy #6 large Spanish", targetShipId: 6, reserveGold: 100000));
            LogPort(town, "P8", town, orders, $"REFIT buy rapid={rapid} ships={ships} gold={_bs.Gold}");
            return true;
        }
        int canDo = (int)Math.Clamp((est - 40000) / 150000, 0, 3);
        if (canDo > 0) EnqueueRapidFireUpgrade(orders, maxNew: Math.Min(5 - rapid, canDo), townId: town);
        if (canDo > 0) P8Begin("refit", 0, town);
        orders.Add(NewOrder(town, OrderKind.RepairAll, "repair after refit"));
        orders.Add(NewOrder(town, OrderKind.RecruitSailors, "crew after refit", allowTreatAll: true, crewFactor: 1.25));
        orders.Add(NewOrder(town, OrderKind.CrewAlloc, "crew alloc after refit", crewFactor: 1.25));
        orders.Add(NewOrder(town, OrderKind.ApplyDeck, "deck after refit", deckMode: DeckTemplate.SailTrade));
        if (richFight)
        {
            LogPort(town, "P8", -1, orders, $"REFIT rapid={rapid} ships={ships} canDo={canDo} gold={_bs.Gold} (campaign goes on)");
            return false;
        }
        int hop2 = RebuildHop(town);
        orders.Add(NewOrder(town, OrderKind.Depart, $"refit done -> {_bs.TownName(hop2)}", destinationTownId: RouteNewWorldStep(town, hop2), allowAutoSail: true));
        LogPort(town, "P8", hop2, orders, $"REFIT rapid={rapid} ships={ships} canDo={canDo} gold={_bs.Gold}");
        return true;
    }

    // all other New World ports can be 100% hostile (seed 548 crashed on the empty list): then stay
    private int RebuildHop(int town)
    {
        int[] pool = NewWorldTowns.Where(t => t != town && t != 69 && t != 71 && !IsHostileExclusiveTown(t)).ToArray();
        return pool.Length > 0 ? NearestOwnedOrAnyTown(pool) : town;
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
        _lateDockTown = -1;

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
            // P9_AUTO2: the ending leg back to Basra by auto-move too (s11: #195 d3138 -> E114 d3163 by hand, 25 days)
            int dest = inIndia ? (SpeedrunFlags.P9Auto2 ? P9AutoGoal(town, 38) : null) ?? RouteIndiaStep(town, 38) : EastHomeStep(town);
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 ending -> {_bs.TownName(dest)}", destinationTownId: dest, allowAutoSail: SpeedrunFlags.P9Auto2));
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
            // P9_SEARCH78 (docs/claude_line/AS item 1): Madras (#78) is also within search range of #195; when Masulipatam has no
            // auto-move route, go by auto-move to Madras instead of the Karachi -> Calicut -> Ceylon hops (24-56 days in 7 runs)
            int? via78 = null;
            if (SpeedrunFlags.P9Search78 && town != 78)
            {
                Item i195 = W.Items[195];
                if (PassMap.PixelDistance(W.TownStatics[78].MapX, W.TownStatics[78].MapY, i195.PosX, i195.PosY) <= 700) via78 = P9AutoGoal(town, 78);
            }
            int hop195 = P9AutoGoal(town, 79) ?? via78 ?? RouteIndiaStep(town, 79);
            orders.Add(NewOrder(town, OrderKind.Depart, $"P9 -> {_bs.TownName(hop195)} (to #195)", destinationTownId: hop195, allowAutoSail: SpeedrunFlags.P9Auto));
            LogPort(town, "P9", hop195, orders, "to #195");
            return;
        }

        int goalInd = !Played(224) ? 42 : !Played(225) ? 38 : !Played(226) ? 42 : 38;
        int next = P9AutoGoal(town, goalInd) ?? RouteIndiaStep(town, goalInd);
        if (next == town) next = town == 38 ? 40 : 38;
        orders.Add(NewOrder(town, OrderKind.Depart, $"P9 -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: SpeedrunFlags.P9Auto));
        LogPort(town, "P9", next, orders, $"E224={Played(224)} E225={Played(225)} E226={Played(226)} E228={Played(228)} E258={Played(258)} f11={(W.Towns[38].FacilityBitmask & (1u << 11)) != 0} fl={W.Towns[38].TownFlags} sh38={_planner.Share(38)}");
    }

    /// <summary>P9_AUTO (docs/claude_line/AR item 1): India legs by Core auto-move when both ends hold our share and we have a
    /// surveyor. Auto-move makes 4 px/tick at least whatever the wind; by hand against the monsoon s11 made 66 px/day (Calicut ->
    /// Basra 27 days with a water bail-out at Muscat, Muscat -> Karachi -> Calicut 28 days, 8 days the other season).
    /// Sails straight to the goal when an auto-move route exists; else the hop chain (each hop may still go by auto-move).</summary>
    private int? P9AutoGoal(int town, int goal)
    {
        if (!(SpeedrunFlags.P9Auto || SpeedrunFlags.P9Auto2) || town == goal || _planner.Share(town) <= 0 || _planner.Share(goal) <= 0 || IsHostileExclusiveTown(goal)) return null;
        _nav.ManualFaster(town, goal, out double autoDays, out double manualDays);
        if (autoDays <= 0 || autoDays > 30) return null;
        if (_log.Count < 8000) _log.Add($"[P9_AUTO] d{_bs.ElapsedDays} {_bs.TownName(town)} -> {_bs.TownName(goal)} auto {autoDays:F1} manual {manualDays:F1}");
        return goal;
    }

    /// <summary>Coastal hop chain in India (every leg <= 1,400px: avoids 3,746px Basra->Calicut water aborts).</summary>
    private static readonly int[] IndiaHopChain = { 38, 40, 77, 42, 44, 79 };

    private int RouteIndiaStep(int cur, int goal)
    {
        if (cur == goal) return goal;
        if (LateIndiaStep(cur, goal) is int late and >= 0) return late;
        // LATE_FIX: sailing-route length, not the straight line across India (Karachi -> Masulipatam is 1,351px straight but
        // 3,057px round the cape: rich s31 turned back twice on it)
        double D(int a, int b) => SpeedrunFlags.LateFix && _phase == 9 ? V2Route(a, b)
            : PassMap.PixelDistance(W.TownStatics[a].SeaEntryX, W.TownStatics[a].SeaEntryY, W.TownStatics[b].SeaEntryX, W.TownStatics[b].SeaEntryY);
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
            return LateAfricaHomeStep(town, 37);
        }
        if (town is 76 or 39) return !IsHostileExclusiveTown(40) ? 40 : 38;
        if (town is 11 or 12 or 13 or 30 or 31) return 32;
        if (Array.IndexOf(IndiaTowns, town) >= 0) return RouteIndiaStep(town, 38);
        return 32;
    }
}
