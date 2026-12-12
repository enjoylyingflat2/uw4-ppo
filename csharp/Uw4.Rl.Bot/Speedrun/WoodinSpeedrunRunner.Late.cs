using System;
using System.Linq;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_LATE_FIX=1 (P8/P9 only). docs/claude_line/AA_後段修正.md has the runs behind each rule.
///   P8: an incoming truce offer (Core SchemeRules.Settle.cs SettleTruceAsync, msg 382) used to be answered yes by default, so
///       #18/#19 stopped the war mid-campaign and the fleet sailed back to Havana / Veracruz (the only New World guilds) to declare
///       again. The campaign now refuses it while it wants the war.
///   P8 war: at a guild a letter to every foe at once; elsewhere a fleet of any foe within reach is attacked (war on contact)
///       before a letter trip.
///   P8: no supply-village detours. P8/P9: every leg committed (turn back for supply only near empty).
///   P9: when every African port ahead is held 100% by a force at war with us (normal s3: Luanda -> Mozambique all closed), dock
///       at the nearest one ahead anyway: Core lets any port be docked (OceanFlow.DockCheckAsync), only the bot refused.
///   P9 India: homeward to Basra in long legs; the coastal chain is ordered by sailing route, not straight line.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private int _lateDockTown = -1;

    /// <summary>P8: never a truce with #18/#19 (the owner never takes one); other forces' offers keep the default.</summary>
    private bool? LateTruceAnswer(YesNoAsk ask)
    {
        if (!SpeedrunFlags.LateFix || ask.MsgId != 382 || _phase != 8) return null;
        int sender = -1;
        bool? answer = PortManager.IncomingTrucePolicy(_bs, ask, f =>
        {
            sender = f;
            return Array.IndexOf(NewWorldEnemies, f) >= 0 && ForceAlive(f);
        });
        if (_log.Count < 8000) _log.Add($"[LATE] d{_bs.ElapsedDays} truce offer from #{sender} -> {(answer == false ? "refused (keep the war)" : "default")}");
        return answer;
    }

    /// <summary>P9 homeward in Africa: the safe step (RouteAfricaStep) turns back when every port ahead is an enemy's at war.
    /// Then sail to the farthest port ahead within a leg (any owner) and dock there.</summary>
    private int LateAfricaHomeStep(int town, int goal)
    {
        int hop = RouteAfricaStep(town, goal);
        if (!SpeedrunFlags.LateFix && !SpeedrunFlags.LoopFix) return hop;
        int[] spine = { 37, 75, 36, 74, 34, 35, 33, 73, 29, 72, 32 };
        int iCur = Array.IndexOf(spine, town), iGoal = Array.IndexOf(spine, goal), iHop = Array.IndexOf(spine, hop);
        if (iCur < 0 || iGoal < 0) return hop;
        bool ahead = iHop >= 0 && Math.Abs(iHop - iGoal) < Math.Abs(iCur - iGoal);
        // A friendly port beyond Sofala can be closer to the goal but unreachable from Luanda without a Cape stop.
        if (P2MoneyLate && _phase == 5 && iCur > 5 && iHop < 5) ahead = false;
        if (ahead) return hop;
        int dir = iGoal > iCur ? 1 : -1;
        int best = -1;
        for (int k = iCur + dir; dir > 0 ? k <= iGoal : k >= iGoal; k += dir)
        {
            int h = spine[k];
            bool crossCape = (iCur < 5 && k > 5) || (iCur > 5 && k < 5);
            double maxLeg = (town == 33 && h == 35) || (town == 35 && h == 33) ? 2900 : 2050;
            double d = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[h].MapX, W.TownStatics[h].MapY);
            if (!crossCape && d <= maxLeg) best = h;
        }
        if (best < 0) best = spine[iCur + dir]; // no port within a leg: the next one ahead (Cape Town -> Sofala is 2,105px)
        _lateDockTown = best;
        if (_log.Count < 8000) _log.Add($"[LATE] d{_bs.ElapsedDays} {_bs.TownName(town)}: no open port ahead (safe step {_bs.TownName(hop)}) -> dock at enemy-held {_bs.TownName(best)}({best})");
        return best;
    }

    /// <summary>Declaring war on forces (besides those at war already) still leaves a Caribbean port we can dock at: a share of
    /// ours, free room, or no share of a force at war. Rich s11 held no share anywhere: both letters at Havana closed every port
    /// and the fleet bounced off Cayenne for 6,000 days; a victory at sea (the old hunt) opens 2% everywhere instead.</summary>
    private bool LateOpenAfterWar(int[] forces) => CaribbeanTowns.Any(t => TownQueries.IsActive(W, t)
        && (_planner.Share(t) > 0 || UnoccupiedShare(t) > 0 || W.Towns[t].ForceShares.All(s => s.ForceId == Uw4Constants.NO_FORCE
            || s.ForceId == W.PlayerForceId || s.SharePercent <= 0 || !AtWar(s.ForceId) && Array.IndexOf(forces, (int)s.ForceId) < 0)));

    /// <summary>P8 at a guild: a letter to every foe at peace that keeps a port open, in this one visit.</summary>
    private bool LateQueueLetters(int town, System.Collections.Generic.List<PortOrder> orders, int[] atPeace)
    {
        var declared = new System.Collections.Generic.List<int>();
        foreach (int f in atPeace)
            if (LateOpenAfterWar(declared.Append(f).ToArray()) && TryQueueGuildDeclareWar(town, orders, f)) declared.Add(f);
        return declared.Count > 0;
    }

    private int _lateIndiaFrom = -1;
    private readonly System.Collections.Generic.HashSet<int> _lateIndiaNo = new();

    /// <summary>P9 India, homeward to Basra only: one long leg instead of the coastal chain once the endgame supply refit is
    /// done (rich s31: Masulipatam -> Basra in 5 hops took 73 days). Outbound legs keep the chain: against the wind a long leg
    /// turned back to Muscat 10 times (70 days). A long leg that brought us back to where it started is not tried from there
    /// again. The hop is the port within reach of the sailing route nearest Basra.</summary>
    private int LateIndiaStep(int cur, int goal)
    {
        const double reach = 4200;
        if (!SpeedrunFlags.LateFix || _phase != 9 || !_p9SupplyRefitDone || cur == goal || goal != 38) return -1;
        if (cur == _lateIndiaFrom) _lateIndiaNo.Add(cur);
        _lateIndiaFrom = -1;
        if (_lateIndiaNo.Contains(cur)) return -1;
        int best = -1;
        double bestRem = V2Route(cur, goal);
        foreach (int h in IndiaTowns.Append(goal).Distinct())
        {
            if (h == cur || !Uw4.Core.Rules.TownQueries.IsActive(W, h) || IsHostileExclusiveTown(h)) continue;
            if (V2Route(cur, h) > reach) continue;
            double rem = h == goal ? 0 : V2Route(h, goal);
            if (rem < bestRem - 1) { bestRem = rem; best = h; }
        }
        if (best >= 0) _lateIndiaFrom = cur;
        return best;
    }
}
