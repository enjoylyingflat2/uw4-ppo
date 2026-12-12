using System;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_P8S_FIX=1 (P8, normal money only: no effect while Rich). docs/claude_line/AK_正常資金新大陸.md has the runs.
///   The first war came 50-69 days after Cayenne: hunts to declare on were only looked for in port (within 1,800px, and only
///   when fatigue was under 40 before the inn rest), so the fleet sailed past #18/#19 fleets on the way to the Havana letter.
///   War on sight (the owner's play): sailing inside the New World with #18/#19 at peace, a fleet of theirs we can beat
///   (power ratio up to P8HuntRatio, not heading home, P8W: one we can meet before it docks) within P8Sight px is hunted at
///   once and war is declared on contact. In port the declaring hunt looks across the New World. Fatigue holds back no P8 hunt.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private bool P8sOn => SpeedrunFlags.P8sFix && !Rich && _phase == 8;

    /// <summary>At sea: start a declaring hunt on the nearest beatable fleet of a New World foe at peace in sight.</summary>
    private void P8sSeaContact()
    {
        if (!P8sOn || !_v2RichOn || _combat.Active || _activeHuntFleet >= 0 || _activeSiegeTown >= 0 || _activeSearchItem >= 0) return;
        if (Array.IndexOf(NewWorldTowns, (int)W.PlayerFleetDepartureTownId) < 0) return;
        if (CountRapidGunShips() < SpeedrunFlags.P8RichRapid || _nav.MinHullRatio() < SpeedrunFlags.P8HealthyHull || _nav.SailableDays() < 8) return;
        (int fx, int fy) = _nav.FleetPos();
        double my = Math.Max(1, _nav.MyPower());
        int target = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if (!IsNpcFleetAtSea(f) || f.ActionOrderMode == 6) continue;
            double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
            if (d > SpeedrunFlags.P8Sight) continue;
            int rf = _nav.War.FleetForceOf(f);
            if (Array.IndexOf(NewWorldEnemies, rf) < 0 || AtWar(rf) || !ForceAlive(rf) || P8Banned("hunt", i)) continue;
            double ratio = _nav.FleetPower(f) / my;
            if (ratio > SpeedrunFlags.P8HuntRatio || P8wOn && P8wMeetPoint(f) == null) continue;
            double sc = d + ratio * 500;
            if (sc < bestScore) { bestScore = sc; target = i; }
        }
        if (target < 0) return;
        Fleet tf = W.Fleets[target];
        int force = _nav.War.FleetForceOf(tf);
        _activeHuntFleet = target;
        _huntStartEngaged = _battle.Engaged;
        _chaseStartDay = _bs.ElapsedDays;
        _lastChaseUpdateStep = _bs.Steps;
        _combat.BeginHunt(target, declare: true, $"P8S sea hunt f#{force} fleet#{target}");
        (int X, int Y) aim = P8wOn && P8wMeetPoint(tf) is { } mp ? mp : (tf.PosX, tf.PosY);
        _nav.SetDestination(new SeaDestination(null, aim.X, aim.Y, $"P8S 海上見敵 #{force} 艦隊#{target}"));
        if (_log.Count < 8000)
            _log.Add($"[P8S] d{_bs.ElapsedDays} ({fx},{fy}) sighted #{force} fleet#{target} d={PassMap.PixelDistance(fx, fy, tf.PosX, tf.PosY):F0} ratio={_nav.FleetPower(tf) / my:F1} -> hunt, declare on contact");
    }
}
