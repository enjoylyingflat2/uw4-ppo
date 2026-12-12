using Uw4.Bot.Player;
using Uw4.Core;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// Sea campaigns: buy a region's #1 (and an influence floor) by spreading investment over the ports that give the most
/// influence per gold. Influence per share point is (eco+mil+1000)/2000 and a point costs dev/2, so small undeveloped
/// ports pay 3-5x more per gold than the big ones; each port caps at its share room.
/// </summary>
public sealed partial class HuameiRunner
{
    private static readonly int CampKeep = EnvInt("HM_CAMP_KEEP", 25_000);
    private static readonly int CampMargin = EnvInt("HM_CAMP_MARGIN", 30);
    private int _campSerial = -1, _campHereAsked;
    private static readonly int CampAnchorW = EnvInt("HM_CAMP_ANCHOR", 50);
    private readonly HashSet<int> _campTried = new();

    private IEnumerable<int> RegionTowns(int region)
        => Enumerable.Range(0, Uw4Constants.TOWN_COUNT).Where(t => TownQueries.IsActive(W, t) && TownQueries.RegionOf(W, t) == region);

    private bool CampaignDone(int region, int floor) => Influence(region) >= floor && IsFirst(region, CampMargin);

    /// <summary>Influence the next visit to <paramref name="t"/> would buy, per day of travel and menu time.</summary>
    private double CampaignRate(int here, int t, long budget, int anchor)
    {
        if (budget <= 0 || _campTried.Contains(t)) return 0;
        double gain;
        int pts;
        if (_planner.Share(t) > 0)
        {
            var pl = InvestPlan(t, budget);
            gain = pl.Gain; pts = pl.Points;
        }
        else if (_planner.Contractable(t))
        {
            var town = W.Towns[t];
            int occ = town.ForceShares.Where(x => x.ForceId != Uw4Constants.NO_FORCE).Sum(x => (int)x.SharePercent);
            pts = (int)Math.Min(Math.Max(5, 100 - occ), (budget - _planner.ContractFee(t)) / Math.Max(1, _planner.InvestStep(t)));
            gain = pts <= 0 ? 0 : (town.EconomyDev + town.MilitaryDev + 1000) / 2000.0 * pts;
        }
        else return 0;
        if (gain <= 0) return 0;
        double days = t == here ? 0 : _planner.Days(here, t);
        // Every port visited has to be sailed back from: weigh the distance to where the step ends.
        double back = anchor >= 0 && anchor != t ? _planner.Days(t, anchor) * CampAnchorW / 100.0 : 0;
        return gain / (days + 1 + pts / 20.0 + back);
    }

    private RouteStep Campaign(string name, int region, int floor, int anchor = -1) => new(name,
        () => CampaignDone(region, floor),
        here =>
        {
            if (_campSerial != _bs.ArrivalSerial) { _campSerial = _bs.ArrivalSerial; _campTried.Remove(here); _campHereAsked = 0; }
            long budget = Math.Max(0, (long)_bs.Gold - CampKeep);
            // Dest is asked only once this port's own orders are done (or its menu turns have run out): never stay.
            _campTried.Add(here);
            int best = -1;
            double bestRate = 0;
            foreach (int t in RegionTowns(region))
            {
                double r = CampaignRate(here, t, budget, anchor);
                if (r > bestRate) { bestRate = r; best = t; }
            }
            if (best < 0) Note($"[CAMP] d{_bs.ElapsedDays} no port left in r{region} (gold {_bs.Gold:N0}, me {Influence(region)})");
            return best;
        },
        (here, o) =>
        {
            if (TownQueries.RegionOf(W, here) != region || _campTried.Contains(here)) return;
            if (_planner.Share(here) <= 0)
            {
                if (!_planner.Contractable(here) || _bs.Gold < CampKeep + _planner.ContractFee(here) + 5_000) { _campTried.Add(here); return; }
                Note($"[CAMP] d{_bs.ElapsedDays} contract {_bs.TownName(here)} fee {_planner.ContractFee(here)} r{region} me {Influence(region)} rival {BestRival(region, out _)}");
                o.Add(NewOrder(here, OrderKind.ContractTown, $"camp open {_bs.TownName(here)}", maxBags: ContractBags, reserveGold: CampKeep));
                return;
            }
            _campTried.Add(here);
            var pl = InvestPlan(here, Math.Max(0, (long)_bs.Gold - CampKeep));
            Note($"[CAMP] d{_bs.ElapsedDays} {_bs.TownName(here)} r{region} me {Influence(region)} rival {BestRival(region, out int rf)}(#{rf}) eco {pl.Eco} mil {pl.Mil} gain {pl.Gain:F0} gold {_bs.Gold:N0}");
            if (pl.Eco > 0) o.Add(NewOrder(here, OrderKind.InvestEco, $"海域投資 camp r{region}", maxBags: pl.Eco, reserveGold: CampKeep));
            if (pl.Mil > 0) o.Add(NewOrder(here, OrderKind.InvestMil, $"海域投資 camp r{region}", maxBags: pl.Mil, reserveGold: CampKeep));
        },
        NeedGold: () => CampKeep + 30_000);
}
