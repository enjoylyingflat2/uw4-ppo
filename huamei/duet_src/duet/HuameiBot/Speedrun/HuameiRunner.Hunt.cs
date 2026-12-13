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
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) && HasFacility(town, FTavern))
            orders.Add(NewOrder(town, OrderKind.RecruitSailors, "crew", allowTreatAll: true));
        if (_nav.MinHullRatio() < 0.9) orders.Add(NewOrder(town, OrderKind.RepairAll, "repair"));
        var (px, py) = (W.TownStatics[town].MapX, W.TownStatics[town].MapY);
        int target = HouseFleets(HuntForce).Where(i => FleetAtSea(W.Fleets[i]))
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
        if (!FleetAtSea(cf) || _bs.ElapsedDays - _chaseDay > 40 || _nav.MinHullRatio() < 0.5 || _nav.SailableDays() < 6)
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
        if (dist <= 95 && _bs.Steps - _chaseFiredStep > 35)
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
