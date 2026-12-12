using System;
using System.Linq;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_P8W_FIX=1 (P8 only). docs/claude_line/AF_新大陸戰爭.md has the benchmark behind each rule.
///   Crossing: no supply-village detour right after #192 (the phase turns 8 mid-step, after LATE_FIX's suppression was set).
///       Sailing straight to San Juan was tried and dropped: 23-26 sailable days against 28-37 needed westbound.
///   Repair (rich): a yard trip only when a ship is under 60% hull, not 85% (any yard visit still repairs from 90%); seed 2 sailed
///       Havana -> Merida -> back to Havana five times on the way to Veracruz. A port with squeeze work is worked before the
///       trip (seed 18 left Merida for the yard 6 times without squeezing it, while #19 bought it back).
///   Hunts: a fleet is chased at the point where it can be met before it reaches the port it is sailing to (its destination
///       is on the fleet info window); a fleet that docks first is not picked (it only leaves a dry hunt).
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private static bool P8wOn => SpeedrunFlags.P8wFix;

    /// <summary>Rich P8W: sail to a yard for repairs only when a ship is under this hull ratio (UW4SR_P8W_REPAIR, default 0.6).</summary>
    private static readonly double P8wRepairHull = double.TryParse(Environment.GetEnvironmentVariable("UW4SR_P8W_REPAIR"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0.6;

    /// <summary>Where to meet fleet f: the first point on its way to its destination port that we reach no later than it does
    /// (straight lines, same speed). Null when it docks before we can get there; its own position when it has no destination.</summary>
    private (int X, int Y)? P8wMeetPoint(Fleet f)
    {
        if (f.ActionTargetTownId >= W.TownStatics.Length) return (f.PosX, f.PosY);
        TownStatic ts = W.TownStatics[f.ActionTargetTownId];
        (int ux, int uy) = _nav.FleetPos();
        double run = PassMap.PixelDistance(f.PosX, f.PosY, ts.SeaEntryX, ts.SeaEntryY);
        int dx = PassMap.WrapDx(ts.SeaEntryX - f.PosX), dy = ts.SeaEntryY - f.PosY;
        for (int k = 0; k <= 20; k++)
        {
            double t = k / 20.0;
            int px = ((f.PosX + (int)(dx * t)) % Uw4Constants.WORLD_PIXEL_WIDTH + Uw4Constants.WORLD_PIXEL_WIDTH) % Uw4Constants.WORLD_PIXEL_WIDTH, py = f.PosY + (int)(dy * t);
            if (PassMap.PixelDistance(ux, uy, px, py) <= t * run + 60) return (px, py);
        }
        return null;
    }
}
