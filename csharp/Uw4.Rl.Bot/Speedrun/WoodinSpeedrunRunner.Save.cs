using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// Saving period (UW4SR_SAVE_GOLD / UW4SR_SAVE_MAXDAYS): money at P8 start is the main P8 lever (2.5M finishes 20/25 segment
/// snapshots vs 10/25), so before the Atlantic crossing the fleet runs one fixed North Sea trade loop through ports where we
/// already hold shares, until the treasury reaches the target or the day cap. docs/claude_line/N_存錢期.md.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private long _saveStartDay = -1, _saveStartGold;
    private bool _saveDone;
    private int[] _saveLoop = Array.Empty<int>();

    /// <summary>Queues one visit of the saving loop (trade for the next loop port, sail there); false when not saving.</summary>
    private bool PlanSaveVisit(int town, List<PortOrder> orders)
    {
        if (SpeedrunFlags.SaveGold == 0 || _saveDone) return false;
        // P8 starting outside the North Sea (seed 12 at Lisbon): the trip back north is against the wind and longer than
        // the fleet's stores (900 days of turn-backs), so no saving there
        if (_saveStartDay < 0 && Array.IndexOf(NorthSeaTowns, town) < 0)
        {
            _saveDone = true;
            _log.Add($"[SAVE] d{_bs.ElapsedDays} P8 starts at {_bs.TownName(town)}, outside the North Sea: no saving");
            return false;
        }
        if (_saveStartDay < 0)
        {
            _saveStartDay = _bs.ElapsedDays;
            _saveStartGold = _bs.Gold;
            _saveLoop = BestSaveLoop(out double rate);
            _log.Add($"[SAVE] d{_bs.ElapsedDays} start gold={_bs.Gold:N0} target={SpeedrunFlags.SaveGold:N0} loop={string.Join("->", _saveLoop.Select(_bs.TownName))} est={rate:F0}/day");
        }
        long days = _bs.ElapsedDays - _saveStartDay;
        if (_bs.Gold >= SpeedrunFlags.SaveGold || days >= SpeedrunFlags.SaveMaxDays || _saveLoop.Length < 2)
        {
            _saveDone = true;
            _log.Add($"[SAVE] d{_bs.ElapsedDays} end after {days} days: gold {_saveStartGold:N0} -> {_bs.Gold:N0} ({(_bs.Gold - _saveStartGold) / (double)Math.Max(1, days):F0}/day)");
            return false;
        }
        int i = Array.IndexOf(_saveLoop, town);
        int next = i >= 0 ? _saveLoop[(i + 1) % _saveLoop.Length] : _saveLoop.OrderBy(t => _planner.Days(town, t)).First();
        if (_planner.Share(town) > 0)
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"save trade -> {_bs.TownName(next)}", destinationTownId: next, reserveGold: 15000));
        orders.Add(NewOrder(town, OrderKind.Depart, $"save -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: true));
        LogPort(town, "SAVE", next, orders, $"day {days}");
        return true;
    }

    /// <summary>Best 2- or 3-port loop over the North Sea ports we hold shares in, by <see cref="SaveLoopRate"/>.</summary>
    private int[] BestSaveLoop(out double bestRate)
    {
        int[] pool = NorthSeaTowns.Where(t => TownQueries.IsActive(W, t) && _planner.Share(t) > 0 && !IsHostileExclusiveTown(t) && (W.Towns[t].TownFlags & 4) == 0).ToArray();
        var loops = pool.SelectMany(a => pool.Where(b => b > a).Select(b => new[] { a, b }))
            .Concat(pool.SelectMany(a => pool.Where(b => b > a).SelectMany(b => pool.Where(c => c > a && c != b).Select(c => new[] { a, b, c }))));
        var ranked = loops.Select(l => (Loop: l, Rate: SaveLoopRate(l))).OrderByDescending(x => x.Rate).ToList();
        _log.Add($"[SAVE] loops: {string.Join(", ", ranked.Take(4).Select(x => $"{string.Join("-", x.Loop)} {x.Rate:F0}"))}");
        bestRate = ranked.Count > 0 ? ranked[0].Rate : 0;
        return ranked.Count > 0 && bestRate > 0 ? ranked[0].Loop : Array.Empty<int>();
    }

    private static readonly int[] MonthStartDay = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334 };

    /// <summary>Simulated net trade gold per day of running a loop for SaveMaxDays, each port selling what the previous one
    /// bought and buying for the next (as TradeSingleVisit does). Expected-value model of tools/claude_line/trade_opt.py
    /// (M_貿易最佳化.md §1): quota = share x monthly supply - bought (TradeCartRules.cs:102-108,481-485); every settlement
    /// pushes the category index by clamp(value / category average, 1, 13) (SettlementRules.cs:181-212,
    /// MarketImpactRules.cs:23-61), so a short loop wears out its own prices; month start drifts indices back by (|d|+9)/10
    /// and restocks by category (TownEconomyRules.cs:54-57,474-491,621-642). Prices are Core's current ones scaled by the
    /// simulated index.</summary>
    private double SaveLoopRate(int[] loop)
    {
        var idx = loop.ToDictionary(t => t, t => W.Towns[t].CategoryPriceIndex.Select(v => (double)v).ToArray());
        var stock = loop.ToDictionary(t => t, t => W.Towns[t].SpecialtySlots.Select(s => (int)s.Stock).ToArray());
        var bought = loop.ToDictionary(t => t, t => W.Towns[t].SpecialtySlots.Select(s => (int)s.MonthlyBought).ToArray());
        double Scale(int t, int cat) => idx[t][cat] / Math.Max(1, (int)W.Towns[t].CategoryPriceIndex[cat]);
        int Cat(int cid) => W.Commodities[cid].CategoryId;
        int Full(int t, int slot) => W.TownStatics[t].SpecialtySlots[slot].BaseSupply * (W.Towns[t].EconomyDev / 50 + 100) / 100;
        double CatAvg(int t, int cat, bool sell) => Enumerable.Range(0, W.Commodities.Length)
            .Where(c => Cat(c) == cat && (W.Commodities[c].TradeFlags & 1) != 0)
            .Average(c => (double)(sell ? R.Prices.GetSellPriceByArea(t, c, 4) : R.Prices.GetBuyPrice(t, c, 4)));
        int MonthAt(double d) => Array.FindLastIndex(MonthStartDay, s => s <= (int)d % 365);
        double NextMonth(double d) => (int)d / 365 * 365 + (MonthAt(d) == 11 ? 365 : MonthStartDay[MonthAt(d) + 1]);

        double start = W.WorldTick / 48, day = start, gold = 0;
        var cargo = new List<(int Cid, int Grade, double Cost)>();
        for (int i = 0; day < start + SpeedrunFlags.SaveMaxDays; i++)
        {
            int a = loop[i % loop.Length], b = loop[(i + 1) % loop.Length];
            var sold = new Dictionary<int, double>();
            var paid = new Dictionary<int, double>();
            foreach (var (cid, grade, _) in cargo)
            {
                double p = _planner.SellPrice(a, cid, grade);
                gold += p * Scale(a, Cat(cid));
                sold[Cat(cid)] = sold.GetValueOrDefault(Cat(cid)) + p;
            }
            cargo.Clear();
            int room = _planner.CargoCapacity();
            var offers = Enumerable.Range(0, 5)
                .Select(s => (Slot: s, Grade: R.Specialty.GetSpecialtyGrade(a, s), Cid: R.Specialty.GetSpecialtyCommodity(a, s, true)))
                .Where(o => o.Grade < Uw4Constants.NO_SLOT && o.Cid != Uw4Constants.NO_COMMODITY)
                .Select(o => (o.Slot, o.Grade, o.Cid, Buy: R.Prices.GetBuyPrice(a, o.Cid, o.Grade) * Scale(a, Cat(o.Cid)),
                    Sell: _planner.SellPrice(b, o.Cid, o.Grade) * Scale(b, Cat(o.Cid))))
                .Where(o => o.Sell > o.Buy * 1.08 + 20)
                .OrderByDescending(o => o.Sell - o.Buy);
            foreach (var o in offers)
            {
                int units = Math.Min(room, Math.Max(0, Math.Min(stock[a][o.Slot], _planner.Share(a) * Full(a, o.Slot) / 100 - bought[a][o.Slot])));
                if (units == 0) continue;
                room -= units;
                stock[a][o.Slot] -= units;
                bought[a][o.Slot] += units;
                gold -= units * o.Buy;
                cargo.AddRange(Enumerable.Repeat((o.Cid, o.Grade, o.Buy), units));
                paid[Cat(o.Cid)] = paid.GetValueOrDefault(Cat(o.Cid)) + units * (double)R.Prices.GetBuyPrice(a, o.Cid, o.Grade);
            }
            foreach (var (cat, v) in paid) idx[a][cat] = Math.Min(500, idx[a][cat] + Math.Clamp((int)(v / CatAvg(a, cat, false)), 1, 13));
            foreach (var (cat, v) in sold) idx[a][cat] = Math.Max(25, idx[a][cat] - Math.Clamp((int)(v / CatAvg(a, cat, true)), 1, 13));

            double next = day + _planner.Days(a, b); // sailing + the settlement day
            for (double m = NextMonth(day); m <= next; m = NextMonth(m))
            {
                int mm = MonthAt(m) + 1;
                foreach (int t in loop)
                {
                    double[] row = idx[t];
                    for (int c = 0; c < row.Length; c++)
                        row[c] = row[c] < 100 ? Math.Min(100, row[c] + Math.Floor((100 - row[c] + 9) / 10) + 0.5)
                            : row[c] > 100 ? Math.Max(100, row[c] - Math.Floor((row[c] - 100 + 9) / 10) - 0.5) : 100;
                    for (int s = 0; s < 5; s++)
                    {
                        int cid = R.Specialty.GetSpecialtyCommodity(t, s, true);
                        if (cid == Uw4Constants.NO_COMMODITY) continue;
                        int cat = Cat(cid);
                        bool restock = cat is 0 or 1 or 5 or 8 or 17 || (mm % 2 == 1 ? cat is 2 or 3 or 4 or 11 or 14 : cat is 7 or 9 or 12 or 15 or 16 or 18)
                            || (mm % 3 == 0 && cat is 6 or 10 or 13);
                        if (restock) { stock[t][s] = Full(t, s) & 255; bought[t][s] = 0; }
                    }
                }
            }
            day = next;
        }
        return (gold + cargo.Sum(c => c.Cost)) / (day - start);
    }
}
