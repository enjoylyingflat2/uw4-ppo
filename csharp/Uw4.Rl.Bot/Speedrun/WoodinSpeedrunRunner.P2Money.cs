using Uw4.Bot.Player;

namespace Uw4.Bot.Speedrun;

public sealed partial class WoodinSpeedrunRunner
{
    private bool P2MoneyOn => SpeedrunFlags.P2MoneyFix && !SpeedrunFlags.Rich && _phase == 2;
    private bool P2MoneyLate => SpeedrunFlags.P2MoneyLateFix && !SpeedrunFlags.Rich;

    private bool HangzhouNeedsMilitary => W.Towns[54].MilitaryDev < 7000
        && (!P2MoneyOn || SpeedrunGuards.MilitaryDevNextMonth(W, 54) < 7000);

    private int PickP2CashPort(int town, bool yard = false)
    {
        int[] markets = EaTowns.Where(t => _planner.Share(t) > 0 && !_planner.Avoided(t) && !IsHostileExclusiveTown(t)).ToArray();
        var cargo = _planner.HeldCargo();
        int capacity = _planner.CargoCapacity();
        long reserve = Math.Min(15000, _bs.Gold / 4);
        long CashAt(int t) => cargo.Sum(c => (long)_planner.SellPrice(t, c.Cid, c.Grade));
        bool canTrade = _planner.Share(town) > 0;
        long sales = canTrade ? CashAt(town) : 0;
        long budget = _bs.Gold + sales - reserve;
        double range = _planner.MaxTripDays();

        // 同時計入下一港的可買配額和後續航程，避免只為距離短而去已賣空的港。
        int best = town == 54 ? 56 : 54;
        double bestRate = double.NegativeInfinity;
        foreach (int next in markets)
        {
            double days = _planner.Days(town, next);
            if (next == town || days > range) continue;
            double first = canTrade ? _planner.BuyValue(town, next, capacity, budget).Profit : CashAt(next);
            foreach (int after in markets)
            {
                double onwardDays = _planner.Days(next, after);
                if (after == next || onwardDays > range) continue;
                double second = _planner.BuyValue(next, after, capacity, budget + (long)first).Profit;
                double rate = (first + second) / (days + onwardDays);
                // 改造錢夠時，回杭州可少跑一趟，容許每天少賺 4,000。
                if (yard && next == 54 && _bs.Gold + sales + first >= 165000) rate += 4000;
                if (rate <= bestRate) continue;
                bestRate = rate;
                best = next;
            }
        }
        return best;
    }
}
