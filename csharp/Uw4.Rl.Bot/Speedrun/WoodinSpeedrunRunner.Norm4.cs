using System;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Core.Rules;

namespace Uw4.Bot.Speedrun;

public sealed partial class WoodinSpeedrunRunner
{
    private bool Norm4On => SpeedrunFlags.Norm4Fix && !Rich;

    private int Norm4TradePort(int town, bool includeIberia = false)
    {
        var pool = includeIberia ? NorthSeaTowns.Concat(new[] { 11, 13, 12 }) : NorthSeaTowns.AsEnumerable();
        int[] markets = pool.Where(t => TownQueries.IsActive(W, t) && _planner.Share(t) > 0
            && !IsHostileExclusiveTown(t) && (W.Towns[t].TownFlags & 4) == 0).ToArray();
        var held = _planner.HeldCargo();
        int capacity = _planner.CargoCapacity();
        bool canSellHere = markets.Contains(town);
        long budget = Math.Max(0, _bs.Gold - 15_000);
        if (canSellHere) budget += held.Sum(h => (long)_planner.SellPrice(town, h.Cid, h.Grade));
        double range = _planner.MaxTripDays();

        // Price both legs so an exhausted market earns a visit only if it sells cargo or leads to fresh stock.
        int best = -1;
        double bestRate = 0;
        foreach (int dest in markets)
        {
            if (dest == town) continue;
            double days = _planner.Days(town, dest);
            if (days > range) continue;
            double delivery = held.Sum(h => (double)_planner.SellPrice(dest, h.Cid, h.Grade)
                - (canSellHere ? _planner.SellPrice(town, h.Cid, h.Grade) : h.Cost));
            double first = canSellHere ? _planner.BuyValue(town, dest, capacity, budget).Profit : delivery;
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
