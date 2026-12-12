using System;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

public sealed partial class WoodinSpeedrunRunner
{
    private bool P35On => SpeedrunFlags.P35Fix && !SpeedrunFlags.Rich;

    // Spend the same purse on shares that yield the most immediate influence per sailing day.
    private int P35SeaSharePort(int town)
    {
        long budget = _bs.Gold - 35_000;
        if (budget <= 0) return -1;
        return SeaTowns.Where(t => t != town && !IsHostileExclusiveTown(t) && !_planner.Avoided(t))
            .Select(t =>
            {
                int room = AvailableShareRoom(t);
                int contract = _planner.Share(t) > 0 ? 0
                    : (int)Math.Min(Math.Min(20, room), budget / _planner.ContractFee(t));
                long left = budget - contract * (long)_planner.ContractFee(t);
                long shares = contract + Math.Min(room - contract, left / _planner.InvestStep(t));
                Town port = W.Towns[t];
                double gain = shares * (port.EconomyDev + port.MilitaryDev + 1000) / 2000.0;
                return (Town: t, Gain: gain, Score: gain / (5 + _planner.Days(town, t)));
            })
            .Where(p => p.Gain >= 60)
            .OrderByDescending(p => p.Score)
            .Select(p => p.Town)
            .FirstOrDefault(-1);
    }

}

