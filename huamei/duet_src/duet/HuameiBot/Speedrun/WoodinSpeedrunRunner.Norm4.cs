using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;

namespace Uw4.Bot.Speedrun;

public sealed partial class WoodinSpeedrunRunner
{
    private bool Norm4On => SpeedrunFlags.Norm4Fix && !Rich;

    // Score the next leg and the best two-leg trip. Only commit to the first port:
    // the next visit may have different quotas, prices or cargo space after a refit.
    private int? Norm4TradePort(int town, IReadOnlyList<int> markets)
    {
        var held = _planner.HeldCargo();
        int capacity = _planner.CargoCapacity();
        bool canSellHere = markets.Contains(town);
        long budget = Math.Max(0, _bs.Gold - 15_000);
        if (canSellHere) budget += held.Sum(h => (long)_planner.SellPrice(town, h.Cid, h.Grade));
        double range = _planner.MaxTripDays();

        int? best = null;
        double bestRate = 0;
        foreach (int dest in markets)
        {
            if (dest == town) continue;
            double days = _planner.Days(town, dest);
            if (days > range) continue;
            // At a trading port the current cargo is sold before buying. At a stop
            // without trading rights the first leg can only deliver existing cargo.
            double first = canSellHere
                ? _planner.BuyValue(town, dest, capacity, budget).Profit
                : held.Sum(h => (double)_planner.SellPrice(dest, h.Cid, h.Grade) - h.Cost);
            double rate = first / days;
            foreach (int onward in markets)
            {
                if (onward == dest) continue;
                double moreDays = _planner.Days(dest, onward);
                if (moreDays > range) continue;
                double onwardProfit = _planner.BuyValue(dest, onward, capacity, budget).Profit;
                rate = Math.Max(rate, (first + onwardProfit) / (days + moreDays));
            }
            if (rate > bestRate)
            {
                best = dest;
                bestRate = rate;
            }
        }
        return best;
    }
}
