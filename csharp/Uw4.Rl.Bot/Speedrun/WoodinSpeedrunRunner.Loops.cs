using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_LOOP_FIX=1 loop guard (docs/claude_line/AE_迴圈修正.md). The phase planners are rule lists; when the rule that fires
/// cannot make progress (a quest port it will not enter, a truce that is never signed, a refit it cannot pay), the fleet
/// docks in the same 2-3 ports for thousands of days. The specific causes are fixed where they are; this is the safety net:
/// after LoopDays of docking in at most 3 ports with no progress, this visit's departure goes to the nearest other port
/// of the phase's region (and drops a hunt or siege planned from here), and the clock restarts.
/// Progress: a phase change, a new played event, an item gained or lost, a war declared or ended, a force destroyed, or our
/// influence in the port's sea area above its best so far. Not during the saving loop (a trade loop by design).
/// Normal money: logged only. Its slow stretches are mostly trade and investment grinds the blind detour broke (normal s3
/// 4,672 -> 7,299 days with 6 detours, normal s1 back to the title), so only rich play (no money to earn) is redirected.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private const int LoopDays = 120;
    private readonly List<(long Day, int Town)> _loopDocks = new();
    private (int Phase, int Events, int Items, int Wars) _loopSig;
    private long _loopSince = -1;
    private readonly Dictionary<int, int> _loopInfBest = new();
    private int _loopSerial = -1;

    /// <summary>Called after the port plan of each dock (P2+).</summary>
    private void LoopGuardAfterPlan()
    {
        if (!SpeedrunFlags.LoopFix || _phase < 2 || _bs.ArrivalSerial == _loopSerial) return; // P8 replans within a visit
        _loopSerial = _bs.ArrivalSerial;
        long day = _bs.ElapsedDays;
        int town = _bs.CurrentTown;
        var sig = (_phase, _bs.Session.PlayedEvents.Count, W.Items.Count(it => (it.Flags & 4) != 0), WarState());
        // influence of this port's sea area only: the sum over all seas crept up every few days (owned ports grow) and the guard
        // never fired in rich s31
        int reg = TownQueries.RegionOf(W, town);
        var infs = W.Forces[W.PlayerForceId].SeaAreaInfluence;
        int inf = reg >= 0 && reg < infs.Length ? infs[reg] : 0;
        bool infUp = inf > _loopInfBest.GetValueOrDefault(reg);
        bool saving = _saveStartDay >= 0 && !_saveDone;
        if (_loopSince < 0 || sig != _loopSig || infUp || saving)
        {
            _loopSig = sig;
            if (infUp) _loopInfBest[reg] = inf;
            _loopSince = day;
            _loopDocks.Clear();
        }
        _loopDocks.Add((day, town));
        _loopDocks.RemoveAll(d => d.Day < day - LoopDays);
        var ports = _loopDocks.Select(d => d.Town).Distinct().ToList();
        if (day - _loopSince < LoopDays || ports.Count > 3 || _loopDocks.Count < 4) return;

        int alt = !Rich ? -1 : ActiveRegionFallbackTowns()
            .Where(t => !ports.Contains(t) && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t))
            .OrderBy(t => PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY))
            .DefaultIfEmpty(-1).First();
        _ms.Add($"{day}\tloop\tP{_phase} {string.Join("/", ports.Select(_bs.TownName))} since d{_loopSince} -> {(alt >= 0 ? _bs.TownName(alt) : "(log only)")}");
        if (_log.Count < 20000)
            _log.Add($"[LOOP] d{day} P{_phase} no progress since d{_loopSince}, docks in {string.Join("/", ports.Select(_bs.TownName))} -> depart to {(alt >= 0 ? _bs.TownName(alt) : "(log only)")}");
        _loopSince = day;
        _loopDocks.Clear();
        if (alt < 0) return;

        var orders = _port.Queued.Select(o => o.Kind == OrderKind.Depart
            ? o with { DestinationTownId = alt, DestX = -1, DestY = -1, AllowAutoSail = true, Why = $"loop guard -> {_bs.TownName(alt)}" }
            : o).ToList();
        if (!orders.Any(o => o.Kind == OrderKind.Depart))
            orders.Add(NewOrder(town, OrderKind.Depart, $"loop guard -> {_bs.TownName(alt)}", destinationTownId: alt, allowAutoSail: true));
        _combat.Clear();
        _activeHuntFleet = -1;
        _activeSearchItem = -1;
        _activeSiegeTown = -1;
        _siegeSpot = null;
        _port.BeginVisit(orders);
    }

    /// <summary>Wars and destroyed forces, as one number: a declaration, a truce or a force wiped out changes it. (The shares of
    /// forces at war were tried first: AI investment anywhere moved them every few days and the guard never fired.)</summary>
    private int WarState()
    {
        int n = 0;
        for (int f = 0; f < W.Forces.Length; f++)
            n += (AtWar(f) ? 1 : 0) + (ForceAlive(f) ? 0 : 1000);
        return n;
    }
}
