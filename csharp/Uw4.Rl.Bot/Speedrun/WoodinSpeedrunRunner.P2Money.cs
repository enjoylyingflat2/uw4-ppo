using Uw4.Bot.Player;

namespace Uw4.Bot.Speedrun;

public sealed partial class WoodinSpeedrunRunner
{
    private int PickP2CashPort(int town, bool yard = false)
    {
        int[] markets = EaTowns.Where(t => _planner.Share(t) > 0 && !_planner.Avoided(t) && !IsHostileExclusiveTown(t)).ToArray();
        var cargo = _planner.HeldCargo();
        int capacity = _planner.CargoCapacity();
        long reserve = Math.Min(15000, _bs.Gold / 4);
        long CashAt(int t) => cargo.Sum(c => (long)_planner.SellPrice(t, c.Cid, c.Grade));
        long sales = _planner.Share(town) > 0 ? CashAt(town) : 0;
        int room = sales > 0 ? capacity : capacity - cargo.Count;
        long budget = _bs.Gold + sales - reserve;
        double range = _planner.MaxTripDays();

        // Score both legs so a port with no goods left this month does not win just on distance.
        int best = town == 54 ? 56 : 54;
        double bestRate = double.NegativeInfinity;
        foreach (int next in markets)
        {
            if (next == town || _planner.Days(town, next) > range) continue;
            double first = _planner.Share(town) > 0 ? _planner.BuyValue(town, next, room, budget).Profit : CashAt(next);
            double days = _planner.Days(town, next);
            foreach (int after in markets)
            {
                if (after == next || _planner.Days(next, after) > range) continue;
                double second = _planner.BuyValue(next, after, capacity, budget + (long)first).Profit;
                double rate = (first + second) / (days + _planner.Days(next, after));
                if (yard && next == 54 && _bs.Gold + sales + first >= 165000) rate += 4000;
                if (rate <= bestRate) continue;
                bestRate = rate;
                best = next;
            }
        }
        return best;
    }
}
