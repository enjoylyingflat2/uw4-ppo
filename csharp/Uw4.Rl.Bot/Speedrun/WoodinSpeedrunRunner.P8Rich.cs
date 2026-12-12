using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// P8 V2 with ample money (UW4SR_P8_V2=1 and 1M+ in hand), the way a human with money plays it. War on #18 and #19 at once;
/// every non-capital port of either is squeezed to 0% and filled to 100% in one visit (no share and no free room = no buyback,
/// NpcFleetRules.Tick.cs:671-688); a 100% port is opened by siege (we get 10%, TownCaptured via NavalBattleRules.Siege.cs:128);
/// ports they take outside the New World are chased there; each capital, squeezed to its fleet floor, falls to victories over
/// anything at war (-2% at every port of every warring force within 3,333px, NavalBattleRules.Loot.cs:367). The #187 chain
/// runs once #19 is gone (Gate4 holds it while we are at war with #19).
/// docs/claude_line/O_新大陸有錢版.md has the stall modes this replaces and the single-run results.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private bool _v2RichOn;
    private int _rebuildBuyVisit = -1;

    // ───────── bounded fallback ─────────
    // A siege, hunt, war-letter trip or refit is judged at the next P8 planning call (after the visit it was set on) by what it was
    // for: a siege by their share at that port, a battle won or a force gone; a hunt by a battle won or a force gone; a letter trip by
    // a new war or getting closer to the letter port; a refit by one more ship or rapid-fire ship. Two misses in a row on the same
    // target ban it for 60 days, so the planner picks another target or action (seed 554 sieged Veracruz 4 times; seed 18 turned
    // back to Cayenne 10 times sailing for a letter at Havana; seed 1 rebuilt at rapid=2 for 110 days).
    private (string Kind, int Target, int Town, int Visit, int Won, int Alive, int War, int Ships, int Rapid, int Share)? _p8Pending;
    private readonly Dictionary<(string, int), int> _p8Misses = new();
    private readonly Dictionary<(string, int), long> _p8Ban = new();

    private bool P8Banned(string kind, int target) => _p8Ban.TryGetValue((kind, target), out long until) && _bs.ElapsedDays < until;

    private int FoeShareAt(int t) => NewWorldEnemies.Sum(f => ShareOf(t, f));

    private void P8Begin(string kind, int target, int town)
        => _p8Pending = (kind, target, town, _bs.ArrivalSerial, _battleStats.Total.Won, NewWorldEnemies.Count(ForceAlive), NewWorldEnemies.Count(AtWar),
            _bs.ShipCount, CountRapidGunShips(), kind == "siege" ? FoeShareAt(target) : 0);

    private void P8Settle(int town)
    {
        if (_p8Pending is not { } p) return;
        if (_bs.ArrivalSerial == p.Visit) return;
        _p8Pending = null;
        int won = _battleStats.Total.Won, alive = NewWorldEnemies.Count(ForceAlive);
        bool progress = p.Kind switch
        {
            "refit" => _bs.ShipCount > p.Ships || CountRapidGunShips() > p.Rapid,
            "letter" => NewWorldEnemies.Count(AtWar) > p.War || V2Route(town, p.Target) < V2Route(p.Town, p.Target),
            "siege" => FoeShareAt(p.Target) < p.Share || won > p.Won || alive < p.Alive,
            _ => won > p.Won || alive < p.Alive || NewWorldEnemies.Count(AtWar) > p.War, // hunt (a declaring hunt starts a war)
        };
        var key = (p.Kind, p.Target);
        int misses = progress ? 0 : _p8Misses.GetValueOrDefault(key) + 1;
        _p8Misses[key] = misses;
        if (misses < SpeedrunFlags.P8FbMisses) return;
        _p8Misses[key] = 0;
        _p8Ban[key] = _bs.ElapsedDays + SpeedrunFlags.P8FbBan;
        if (_log.Count < 8000) _log.Add($"[P8 fallback] d{_bs.ElapsedDays} {p.Kind} {p.Target} no progress twice -> other target for 60 days");
    }

    /// <summary>Rich mode from 1M in hand, kept down to 300k (a campaign costs 1-2M; dropping out midway would truce #19).</summary>
    private bool V2Rich => _v2RichOn = _bs.Gold >= (_v2RichOn ? SpeedrunFlags.P8RichOff : SpeedrunFlags.P8RichOn);

    private int[] V2Foes() => NewWorldEnemies.Where(f => ForceAlive(f)
        && Enumerable.Range(0, W.Towns.Length).Any(t => TownQueries.IsActive(W, t) && ShareOf(t, f) > 0)).ToArray();

    /// <summary>Nearest port outside the New World where one of forces holds a share; -1 when none.</summary>
    private int V2OutsidePort(int[] forces, out int force)
    {
        (int fx, int fy) = _nav.FleetPos();
        force = -1;
        int best = -1;
        double bestD = double.MaxValue;
        for (int t = 0; t < W.Towns.Length; t++)
        {
            if (!TownQueries.IsActive(W, t) || Array.IndexOf(NewWorldTowns, t) >= 0) continue;
            int f = forces.FirstOrDefault(f => ShareOf(t, f) > 0, -1);
            double d = PassMap.PixelDistance(fx, fy, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            if (f >= 0 && d < bestD) { bestD = d; best = t; force = f; }
        }
        return best;
    }

    /// <summary>repairTo (P8W): squeeze this port and send this visit's letters, then sail for that yard.</summary>
    private void PlanPhase8Rich(int town, List<PortOrder> orders, int repairTo = -1)
    {
        int[] foes = V2Foes();
        int[] atWar = foes.Where(AtWar).ToArray();
        int[] atPeace = foes.Where(f => !AtWar(f)).ToArray();
        _v2Tf = atWar.Contains(19) || atPeace.Contains(19) ? 19 : 18;
        bool IsCap(int t) => foes.Any(f => W.Forces[f].CapitalTownId == t);
        // the capital cannot be squeezed below its fleet floor (TownShareRules.cs:270-277); everything else goes to 0%
        int Keep(int t, int f) => W.Forces[f].CapitalTownId == t ? CountActiveForceFleets(f) : 0;
        int Excess(int t) => atWar.Sum(f => Math.Max(0, ShareOf(t, f) - Keep(t, f)));
        int[] ports = NewWorldTowns.Where(t => TownQueries.IsActive(W, t) && foes.Any(f => ShareOf(t, f) > 0)).ToArray();
        // two rapid-fire ships are enough: a third that will not refit (seed 28: REFIT left rapid=2 three times) must not stop
        // every siege and hunt for 1,600 days while money piles up
        // P8S: fatigue holds nothing back (read before this visit's inn rest; the owner ignores it)
        bool healthy = CountRapidGunShips() >= SpeedrunFlags.P8RichRapid && _nav.MinHullRatio() >= SpeedrunFlags.P8HealthyHull && (_bs.PlayerFleet.Fatigue < 40 || P8sOn);
        if (_v2HuntEngaged >= 0) { _v2DryHunts = _battle.Engaged > _v2HuntEngaged ? 0 : _v2DryHunts + 1; _v2HuntEngaged = -1; }
        if (town != _v2HuntTown) _v2DryHunts = 0;
        bool canHunt = healthy && _v2DryHunts < SpeedrunFlags.P8DryHunts;
        _v2MaxRatio = SpeedrunFlags.P8HuntRatio;
        // where their fleets are (internal info): a fleet resting in a port where we hold less than 100% buys it back, 10 rounds a
        // day once its force is down to 2 ports (NpcFleetRules.Tick.cs:671-688, Trade.cs:127-151); a 100% port of ours is closed to it
        Fleet[] foeFleets = W.Fleets.Where(f => IsNpcFleetAlive(f) && atWar.Contains(_nav.War.FleetForceOf(f))).ToArray();
        double Threat(int t)
        {
            TownStatic st = W.TownStatics[t];
            double d = double.MaxValue;
            foreach (Fleet f in foeFleets)
            {
                (int x, int y) = IsNpcFleetAtSea(f) ? (f.PosX, f.PosY)
                    : f.CurrentTownId < W.TownStatics.Length ? (W.TownStatics[f.CurrentTownId].MapX, W.TownStatics[f.CurrentTownId].MapY) : (-1, -1);
                if (x >= 0) d = Math.Min(d, PassMap.PixelDistance(x, y, st.MapX, st.MapY));
            }
            return d;
        }
        bool Guarded(int t) => Threat(t) < SpeedrunFlags.P8GuardDist;
        string Status() => $"rich war={string.Join("/", atWar)} peace={string.Join("/", atPeace)} dry={_v2DryHunts} guarded={string.Join("/", ports.Where(Guarded))} {NwStatus()}";

        // 1. squeeze this port: every foe at war down to its keep, then fill to 100% in the same visit (contract first at 0%: it only
        //    takes free room). Left short of 100% (seed 554 left 3% free at every first visit) a resting fleet buys it back. A capital
        //    keeps its fleet floor and is never closed: while other ports are still open to us it is squeezed only when no fleet of
        //    theirs is near (seed 554 put 2M into Portobelo with all three #19 fleets resting there); once it is the last one left,
        //    always (seed 1 waited 1,000 days for the fleets to leave Veracruz).
        bool Siegeable(int t) => IsHostileExclusiveTown(t) && W.Towns[t].ForceShares.All(s => s.ForceId == Uw4Constants.NO_FORCE || s.SharePercent <= 0 || AtWar(s.ForceId));
        bool Open(int t) => !IsHostileExclusiveTown(t) && !_nav.AngryBlocked(t);
        bool Workable(int t) => Excess(t) > 0 && !V2Avoided(t) && (Open(t) || healthy && Siegeable(t) && !P8Banned("siege", t)) && !(IsCap(t) && Excess(t) <= 4);
        bool othersLeft = ports.Any(t => t != town && !IsCap(t) && Workable(t));
        int ex = Excess(town);
        if (ex > 0 && AvailableShareRoom(town) > 0 && !(IsCap(town) && Guarded(town) && othersLeft))
        {
            int fill = UnoccupiedShare(town);
            if (_planner.Share(town) <= 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"rich contract {_bs.TownName(town)}", maxBags: 20, reserveGold: 25_000));
            orders.Add(NewOrder(town, V2Bag(town), $"rich squeeze {_bs.TownName(town)} -{ex}% +{fill}%", maxBags: ex + fill, reserveGold: 25_000));
        }

        // 2. war on every foe still at peace (also after #19 accepts a truce mid-campaign, seed 1 sat 870 days at peace):
        //    guild letter here, else on meeting one of its fleets, else sail to the nearest port that can send the letter
        //    LATE_FIX: at a guild, one letter per foe in the same visit (Havana and Veracruz are the only New World guilds; a second
        //    trip took 40-80 days), only while a Caribbean port stays open to us (LateOpenAfterWar: rich s11 closed every port).
        //    Elsewhere war at sea on a fleet of any foe at peace (the owner attacks on sight) before a letter trip.
        bool lettered = SpeedrunFlags.LateFix ? LateQueueLetters(town, orders, atPeace)
            : atPeace.Length > 0 && TryQueueGuildDeclareWar(town, orders, atPeace);
        if (repairTo >= 0)
        {
            V2Depart(town, orders, RouteNewWorldStep(town, repairTo), $"repair -> {_bs.TownName(repairTo)} hull={_nav.MinHullRatio():F2}", Status(), trade: false);
            return;
        }
        if (atPeace.Length > 0 && !lettered)
        {
            bool letterOk = !SpeedrunFlags.LateFix || atPeace.Any(f => LateOpenAfterWar(new[] { f }));
            double declareDist = P8sOn ? SpeedrunFlags.P8sDeclareDist : SpeedrunFlags.P8DeclareDist;
            if (canHunt && (SpeedrunFlags.LateFix ? atPeace.Any(f => V2Hunt(town, orders, f, declareDist, "declare"))
                    : V2Hunt(town, orders, atPeace[0], declareDist, "declare"))) return;
            int letter = !letterOk ? -1 : NewWorldTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && !V2Avoided(t)
                && !P8Banned("letter", t) && TryQueueGuildDeclareWar(t, new List<PortOrder>(), atPeace)).OrderBy(t => V2Route(town, t)).DefaultIfEmpty(-1).First();
            if (letter >= 0)
            {
                P8Begin("letter", letter, town);
                V2Depart(town, orders, RouteNewWorldStep(town, letter), $"declare letter -> {_bs.TownName(letter)}", Status());
                return;
            }
        }

        // 3. sweep, keeping away from their fleets: nearest port above its keep level, ports with no fleet of theirs near first, open
        //    ports before sieges (a 100% port of forces all at war with us), the capitals last; a guarded port only when nothing else
        //    is left (a siege there fights the resting fleets too, NavalBattleRules.Siege.cs RollTownDefenders; seed 28 sat 3,000
        //    days when guarded sieges were ruled out); a few % bought back at a capital are left to the finishing victories.
        int[] sweep = ports.Where(t => t != town && Workable(t))
            .OrderBy(t => IsCap(t) ? 1 : 0).ThenBy(t => Guarded(t) ? 1 : 0).ThenBy(t => Open(t) ? 0 : 1).ThenBy(t => V2Route(town, t)).ToArray();
        int goal = sweep.DefaultIfEmpty(-1).First();
        if (_dl != null) _dlAlts += $"sweep[{string.Join(" ", sweep.Select(t => $"{t}{(IsCap(t) ? "c" : "")}{(Guarded(t) ? "g" : "")}{(Open(t) ? "" : "s")}:x{Excess(t)}/d{V2Route(town, t):F0}"))}] ";

        // landfall ports: Pernambuco -> Cayenne -> the Caribbean hub with the shortest sailing route
        if (town is 69 or 71 && !(goal is 69 or 71))
        {
            int hub = town == 69 && !IsHostileExclusiveTown(71) ? 71
                : new[] { 68, 62, 63, 64, 67 }.Where(t => !IsHostileExclusiveTown(t) && !V2Avoided(t)).OrderBy(t => V2Route(town, t)).DefaultIfEmpty(68).First();
            V2Depart(town, orders, hub, "landfall", Status(), trade: false);
            return;
        }

        // their ports outside the New World (#19 takes West African ports or moves its capital there) are chased before the
        // capitals' finishing victories (seed 2 waited 1,500 days in Havana while #19 held Cape Verde and Sao Jorge)
        int outsideForce = -1;
        int outside = goal < 0 || IsCap(goal) ? V2OutsidePort(atWar, out outsideForce) : -1;
        if (outside >= 0)
        {
            PlanEscapedForcePursuit(town, orders, outsideForce, outside, inNw: true);
            return;
        }
        if (goal >= 0)
        {
            if (Open(goal)) V2Depart(town, orders, RouteNewWorldStep(town, goal), $"sweep -> {_bs.TownName(goal)}", Status());
            else V2Siege(town, orders, goal, Status());
            return;
        }

        // 4. finish: every port at its keep level (or blocked), so a victory over anything at war is worth a harder fight
        _v2MaxRatio = SpeedrunFlags.P8FinishRatio;
        _battle.MaxKiteEnemyRatio = SpeedrunFlags.P8FinishRatio + 0.2;
        if (canHunt && atWar.Length > 0 && V2Hunt(town, orders, atWar[0], SpeedrunFlags.P8FinishDist, "finish")) return;
        int stage = CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && Open(t) && !V2Avoided(t))
            .OrderBy(t => ports.Select(p => V2Route(t, p)).DefaultIfEmpty(0).Min()).DefaultIfEmpty(-1).First();
        if (stage < 0) stage = NearestOwnedOrAnyTown(CaribbeanTowns.Where(t => t != town).ToArray());
        V2Depart(town, orders, RouteNewWorldStep(town, stage), "stage", Status());
    }

    /// <summary>Siege a 100% port from up to 1,500px away (farther: one hop closer first). The siege loop in Gate1B docks there
    /// once it opens.</summary>
    private void V2Siege(int town, List<PortOrder> orders, int goal, string status)
    {
        TownStatic gst = W.TownStatics[goal];
        int hop = RouteNewWorldStep(town, goal);
        if (PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, gst.MapX, gst.MapY) > 1500 && hop != town && hop != goal)
        {
            V2Depart(town, orders, hop, $"siege approach -> {_bs.TownName(goal)}", status);
            return;
        }
        _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, goal) ?? (gst.SeaEntryX, gst.SeaEntryY);
        _activeSiegeTown = goal;
        P8Begin("siege", goal, town);
        _chaseStartDay = _bs.ElapsedDays;
        _combat.BeginSiege(goal, $"rich siege {_bs.TownName(goal)}");
        orders.Add(NewOrder(town, OrderKind.Depart, $"rich siege {_bs.TownName(goal)}", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
        LogPort(town, "P8V2", -1, orders, $"SIEGE {_bs.TownName(goal)}({goal}) {status}");
    }
}
