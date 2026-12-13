using Uw4.Core.Flow;
using Uw4.Bot.Nav;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

// claude line: house-removal experiment. Core (NpcFleetRules.Wipe): a wiped leader fleet rebuilds from the
// treasury (ship price + 1000 < treasury), else absorbs the force's other active fleets, else the force
// dissolves. So: sink the other fleets, then sink the leader fleet until the treasury runs dry.
// --stage hunt, HM_HUNT_FORCE (default 17 Kurushima).
public sealed partial class HuameiRunner
{
    private static readonly int HuntForce = EnvInt("HM_HUNT_FORCE", 17);
    private static readonly bool HuntLeader = Environment.GetEnvironmentVariable("HM_HUNT_LEADER") == "1";
    // HM_HUNT_REFIT=1: before hunting, at a shipyard: fleet = three type 29 (flagship kept), each escort 4 gun rooms, best cannon
    // the yard's military development allows, every ship crewed to its requirement (Core: cannons fire only from gun rooms).
    private static readonly bool HuntRefit = Environment.GetEnvironmentVariable("HM_HUNT_REFIT") == "1";
    private bool _refitDone;
    private int _refitSteps;
    private readonly HashSet<int> _refitAsked = new();
    private bool WarRefit(int town, List<PortOrder> orders)
    {
        if (++_refitSteps > 40) { _refitDone = true; Note($"[REFIT] d{_bs.ElapsedDays} give up"); return false; }
        if (!HasFacility(town, FYard))
        {
            (int x0, int y0) = (W.TownStatics[town].MapX, W.TownStatics[town].MapY);
            int yard = Enumerable.Range(0, 97).Where(t => TownQueries.IsActive(W, t) && HasFacility(t, FYard))
                .OrderBy(t => PassMap.PixelDistance(x0, y0, W.TownStatics[t].MapX, W.TownStatics[t].MapY)).DefaultIfEmpty(-1).First();
            if (yard < 0) { _refitDone = true; return false; }
            Note($"[REFIT] d{_bs.ElapsedDays} go to yard {_bs.TownName(yard)}");
            orders.Add(NewOrder(town, OrderKind.Depart, "refit at a yard", destinationTownId: yard, allowAutoSail: false));
            return true;
        }
        int flag = FlagshipId();
        var escorts = ShipIds().Where(i => i != flag).ToList();
        int? sell = escorts.Where(i => W.Ships[i].ShipTypeId != 29).Select(i => (int?)i).FirstOrDefault();
        if (sell is int sv) { Note($"[REFIT] sell #{sv} t{W.Ships[sv].ShipTypeId}"); orders.Add(NewOrder(town, OrderKind.SellShip, $"refit sell #{sv}", targetShipId: sv)); return true; }
        if (escorts.Count < 2 && _bs.ShipCount < 5) { Note("[REFIT] buy t29"); orders.Add(NewOrder(town, OrderKind.BuyNewShip, "refit buy t29", targetShipId: 29, reserveGold: 50_000)); return true; }
        int mil = W.Towns[town].MilitaryDev, best = mil >= 7000 ? 5 : mil >= 5000 ? 4 : mil >= 3500 ? 3 : mil >= 2000 ? 2 : 1;
        foreach (int sid in ShipIds())
        {
            var sh = W.Ships[sid];
            byte[] rooms = (byte[])sh.RoomTypes.Clone();
            if (sid != flag)
                for (int k = 0, n = rooms.Count(r => r == 8); k < rooms.Length && n < 4; k++)
                    if (rooms[k] == 9 || rooms[k] == 10) { rooms[k] = 8; n++; }
            bool cab = !rooms.SequenceEqual(sh.RoomTypes), gun = sh.CannonId < best;
            if ((cab || gun) && _refitAsked.Add(sid * 10 + (cab ? 1 : 0) + (gun ? 2 : 0)))
            {
                Note($"[REFIT] d{_bs.ElapsedDays} #{sid} t{sh.ShipTypeId} rooms [{string.Join(",", sh.RoomTypes)}] -> [{string.Join(",", rooms)}] cannon {sh.CannonId} -> {(gun ? best : sh.CannonId)} (mil {mil})");
                orders.Add(NewOrder(town, OrderKind.RemodelShip, $"refit guns #{sid}", targetShipId: sid, desiredCabins: cab ? rooms : null, desiredCannonId: gun ? best : null));
                return true;
            }
        }
        // escort guns use the ship captain's gunnery (no captain -> a low-skill clerk: range base-12, slow reload; NavalBattleRules.cs:169-192)
        foreach (int sid in ShipIds().Where(i => i != flag && W.Ships[i].RoomTypes.Contains((byte)8)))
            if (!_port.HasOfficerCaptain(sid) && _refitAsked.Add(1000 + sid))
            { Note($"[REFIT] d{_bs.ElapsedDays} appoint captain #{sid}"); orders.Add(NewOrder(town, OrderKind.AppointCaptain, $"refit captain #{sid}", targetShipId: sid)); return true; }
        if (ShipIds().Any(i => W.Ships[i].SailorCount < R.Ships.RequiredCrew(W.Ships[i])) && HasFacility(town, FTavern) && _refitAsked.Add(-1 - _refitSteps))
        { orders.Add(NewOrder(town, OrderKind.RecruitSailors, "refit crew", allowTreatAll: true)); return true; }
        _refitDone = true;
        Note($"[REFIT] d{_bs.ElapsedDays} done ships [{string.Join(" ", ShipIds().Select(i => $"#{i}:t{W.Ships[i].ShipTypeId} c{W.Ships[i].CannonId} g{W.Ships[i].RoomTypes.Count(r => r == 8)} crew {W.Ships[i].SailorCount}/{R.Ships.RequiredCrew(W.Ships[i])} cap {W.Ships[i].CaptainPersonId} gun {(W.Ships[i].CaptainPersonId < 235 ? R.Ability.GetPersonStat(W.Ships[i].CaptainPersonId, 6, 24, 0) : -1)}"))}] cabins [{string.Join(",", W.FlagshipCabinPersonIds)}]");
        return false;
    }
    private int _huntFleet = -1;
    private long _chaseDay;
    private int _chaseFiredStep = -999, _chaseUpdStep = -999;
    private int _battlesSeen;

    private static bool FleetAlive(Fleet f) => (f.NavigationFlags & 1) == 0 && f.CommanderPersonId != Uw4Constants.NO_PERSON;
    private static bool FleetAtSea(Fleet f) => FleetAlive(f) && (f.NavigationFlags & 8) != 0 && f.PosX > 0 && f.PosY > 0;
    private int ForceOfFleet(Fleet f) => f.CommanderPersonId == Uw4Constants.NO_PERSON ? -1
        : f.CommanderPersonId == (int)W.ProtagonistId ? PF : W.Persons[f.CommanderPersonId].ForceId;

    private IEnumerable<int> HouseFleets(int force) => Enumerable.Range(0, W.Fleets.Length)
        .Where(i => i != W.PlayerFleetId && W.Fleets[i].ShipInstanceIds[0] != Uw4Constants.NO_SHIP && FleetAlive(W.Fleets[i]) && ForceOfFleet(W.Fleets[i]) == force);

    private string HouseState(int force)
    {
        var fo = W.Forces[force];
        var fl = HouseFleets(force).Select(i => $"#{i}{(W.Fleets[i].CommanderPersonId == fo.LeaderPersonId ? "L" : "")}:{W.Fleets[i].ShipInstanceIds.Count(c => c != Uw4Constants.NO_SHIP)}{(FleetAtSea(W.Fleets[i]) ? "s" : "p")}");
        int shares = W.Towns.Sum(t => t.ForceShares.Where(x => x.ForceId == force).Sum(x => (int)x.SharePercent));
        var held = Enumerable.Range(0, W.Towns.Length).Where(t => W.Towns[t].ForceShares.Any(x => x.ForceId == force && x.SharePercent > 0))
            .Select(t => $"{t}:{W.Towns[t].ForceShares.Where(x => x.ForceId == force).Sum(x => (int)x.SharePercent)}");
        int sea = fo.CapitalTownId < W.TownStatics.Length ? W.SeaAreaPrices[W.TownStatics[fo.CapitalTownId].SeaAreaId].RegionIndex : 0;
        return $"F{force} treasury {fo.TreasuryGold:N0} fleets [{string.Join(" ", fl)}] war={AtWar(force)} shares {shares} [{string.Join(" ", held)}] inf r{sea} them {fo.SeaAreaInfluence[sea]} me {W.Forces[PF].SeaAreaInfluence[sea]}";
    }

    private void PlanHuntPort(int town, List<PortOrder> orders)
    {
        Note($"[HUNT] d{_bs.ElapsedDays} port {_bs.TownName(town)} gold {_bs.Gold:N0} ships {_bs.ShipCount} hull {_nav.MinHullRatio():F2} | {HouseState(HuntForce)}");
        if (HuntRefit && !_refitDone && WarRefit(town, orders)) return;
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) && HasFacility(town, FTavern))
            orders.Add(NewOrder(town, OrderKind.RecruitSailors, "crew", allowTreatAll: true));
        if (_nav.MinHullRatio() < 0.9) orders.Add(NewOrder(town, OrderKind.RepairAll, "repair"));
        var (px, py) = (W.TownStatics[town].MapX, W.TownStatics[town].MapY);
        // HM_HUNT_LEADER=1: always go for the leader fleet, parked or not (a parked fleet can be engaged from 96..191 px, Loop.cs:143-157)
        int leaderFleet = HuntLeader ? HouseFleets(HuntForce).Where(i => W.Fleets[i].CommanderPersonId == W.Forces[HuntForce].LeaderPersonId).DefaultIfEmpty(-1).First() : -1;
        int target = leaderFleet >= 0 ? leaderFleet : HouseFleets(HuntForce).Where(i => FleetAtSea(W.Fleets[i]))
            .OrderBy(i => PassMap.PixelDistance(px, py, W.Fleets[i].PosX, W.Fleets[i].PosY)).DefaultIfEmpty(-1).First();
        if (target < 0) { PlanEconPort(town, orders); return; }
        _huntFleet = target; _chaseDay = _bs.ElapsedDays;
        _combat.BeginHunt(target, declare: !AtWar(HuntForce), $"hunt F{HuntForce} fleet #{target}");
        var f = W.Fleets[target];
        orders.Add(NewOrder(town, OrderKind.Depart, $"hunt fleet #{target}", destX: f.PosX, destY: f.PosY, allowAutoSail: false));
    }

    /// <summary>At sea while hunting. Returns true when it acted.</summary>
    private bool StepHuntOcean()
    {
        if (_huntFleet < 0) return false;
        Fleet cf = W.Fleets[_huntFleet];
        if ((!FleetAtSea(cf) && !(HuntLeader && FleetAlive(cf))) || _bs.ElapsedDays - _chaseDay > 40 || _nav.MinHullRatio() < 0.5 || _nav.SailableDays() < 6)
        {
            Note($"[HUNT] d{_bs.ElapsedDays} stop chase #{_huntFleet} (atSea={FleetAtSea(cf)} hull {_nav.MinHullRatio():F2} sail {_nav.SailableDays()}) | {HouseState(HuntForce)}");
            _huntFleet = -1; _combat.Clear();
            (int x0, int y0) = _nav.FleetPos();
            int port = Enumerable.Range(0, W.TownStatics.Length).Where(t => t < 97)
                .OrderBy(t => PassMap.PixelDistance(x0, y0, W.TownStatics[t].MapX, W.TownStatics[t].MapY)).First();
            _nav.SetDestination(SeaDestination.Town(W, port, "hunt over, nearest port"));
            return false;
        }
        (int fx, int fy) = _nav.FleetPos();
        double dist = PassMap.PixelDistance(fx, fy, cf.PosX, cf.PosY);
        if (dist <= (HuntLeader ? 185 : 95) && _bs.Steps - _chaseFiredStep > 35)
        {
            for (int s = 1; s < W.BattleParticipantSlots.Length; s++)
                if (W.BattleParticipantSlots[s].FleetId == _huntFleet)
                {
                    _chaseFiredStep = _bs.Steps;
                    _combat.BeginHunt(_huntFleet, declare: !AtWar(HuntForce), $"engage #{_huntFleet}");
                    Note($"[HUNT] d{_bs.ElapsedDays} engage #{_huntFleet} dist {dist:F0} | {HouseState(HuntForce)}");
                    _ui.Do(new SelectBattleTarget("npc_fleet", _huntFleet), "engage hunt target");
                    return true;
                }
        }
        if (HuntLeader && !FleetAtSea(cf) && dist <= 185)
        {
            if (_bs.Steps - _chaseUpdStep >= 200) { _chaseUpdStep = _bs.Steps; Note($"[HUNT] d{_bs.ElapsedDays} wait near parked #{_huntFleet} dist {dist:F0} mode {cf.ActionOrderMode} | {HouseState(HuntForce)}"); }
            if (dist < 110)
            {
                // too close to pick it (needs 96..191 px): back off to ~150 px on the far side from the port
                double ux = (fx - cf.PosX) / Math.Max(1.0, dist), uy = (fy - cf.PosY) / Math.Max(1.0, dist);
                if (_bs.Steps - _chaseUpdStep >= 25) { _chaseUpdStep = _bs.Steps; _nav.SetDestination(new SeaDestination(null, cf.PosX + (int)(ux * 150), cf.PosY + (int)(uy * 150), "back off from parked leader")); }
                return false;
            }
            _ui.Do(new SailStep(4), "wait near parked leader"); return true;
        }
        if (_bs.Steps - _chaseUpdStep >= 25)
        {
            _chaseUpdStep = _bs.Steps;
            _nav.SetDestination(new SeaDestination(null, cf.PosX, cf.PosY, $"chase #{_huntFleet}"));
        }
        return false;
    }

    private void OnHuntBattleEnd()
    {
        _battlesSeen++;
        Note($"[HUNT] d{_bs.ElapsedDays} battle {_battlesSeen} won={_combat.LastWon} '{_combat.LastOutcome}' ships {_bs.ShipCount} hull {_nav.MinHullRatio():F2} gold {_bs.Gold:N0} | {HouseState(HuntForce)}");
    }
}
