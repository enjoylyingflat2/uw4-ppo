using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// Saving period (UW4SR_SAVE_GOLD / UW4SR_SAVE_MAXDAYS): money at P8 start is the main P8 lever (2.5M finishes 20/25 segment
/// snapshots vs 10/25), so before the Atlantic crossing the fleet runs one fixed North Sea trade loop (2-8 ports) through
/// ports where we already hold shares, until the treasury reaches the target or the day cap. Each visit buys for the best
/// port ahead in the loop and sells where no port ahead pays more. Other seas (East Asia ~7,000/day offline) lose on the
/// ~170-day detour at the 1.5M target. docs/claude_line/N_存錢期.md.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private long _saveStartDay = -1, _saveStartGold;
    private bool _saveDone;
    private int[] _saveLoop = Array.Empty<int>();

    /// <summary>Queues one visit of the saving loop (trade for the ports ahead, sail to the next); false when not saving.</summary>
    private bool PlanSaveVisit(int town, List<PortOrder> orders)
    {
        _port.DestOnAutoSailFail = false;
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
            if (_saveLoop.Length >= 2)
                _log.Add($"[SAVE] fleet ships={_bs.ShipCount} cargo={_planner.CargoCapacity()} est+2={SaveLoopRate(_saveLoop, _planner.CargoCapacity() + 2):F0} est+5={SaveLoopRate(_saveLoop, _planner.CargoCapacity() + 5):F0} est+10={SaveLoopRate(_saveLoop, _planner.CargoCapacity() + 10):F0} est@25={SaveLoopRate(_saveLoop, 25):F0}/day rooms: {string.Join(" ", _bs.PlayerShips.Select(s => $"t{s.ShipTypeId}[{string.Join(",", s.RoomTypes)}]"))}");
        }
        long days = _bs.ElapsedDays - _saveStartDay;
        int i = Array.IndexOf(_saveLoop, town);
        int next = _saveLoop.Length == 0 ? -1 : i >= 0 ? _saveLoop[(i + 1) % _saveLoop.Length] : _saveLoop.OrderBy(t => _planner.Days(town, t)).First();
        bool yardHere = (W.Towns[town].FacilityBitmask & (1u << 2)) != 0 && !IsHostileExclusiveTown(town);
        if ((_bs.Gold >= SpeedrunFlags.SaveGold || days >= SpeedrunFlags.SaveMaxDays || _saveLoop.Length < 2)
            && !(_saveCargoOrig.Count > 0 && !yardHere && next >= 0 && days < SpeedrunFlags.SaveMaxDays + 60)) // trade on to a yard to restore
        {
            _saveDone = true;
            _log.Add($"[SAVE] d{_bs.ElapsedDays} end after {days} days: gold {_saveStartGold:N0} -> {_bs.Gold:N0} ({(_bs.Gold - _saveStartGold) / (double)Math.Max(1, days):F0}/day)");
            if (_saveCargoOrig.Count == 0 || !yardHere || next < 0) return false;
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "save cargo: sell before restore", destinationTownId: next, reserveGold: 15000, sellOnly: true));
            RestoreSaveCargo(town, orders);
            orders.Add(NewOrder(town, OrderKind.Depart, $"save restored -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: true));
            LogPort(town, "SAVE", next, orders, "cargo rooms restored");
            return true;
        }
        int[] ahead = Enumerable.Range(0, _saveLoop.Length - (i >= 0 ? 1 : 0)).Select(k => _saveLoop[(Array.IndexOf(_saveLoop, next) + k) % _saveLoop.Length]).ToArray();
        PlanSaveCargo(town, orders);
        if (_planner.Share(town) > 0)
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"save trade -> {_bs.TownName(next)}", destinationTownId: next, reserveGold: 15000) with { LoopAhead = ahead });
        orders.Add(NewOrder(town, OrderKind.Depart, $"save -> {_bs.TownName(next)}", destinationTownId: next, allowAutoSail: true));
        _port.DestOnAutoSailFail = true;
        LogPort(town, "SAVE", next, orders, $"day {days}");
        return true;
    }

    private int _saveCargoVisits;
    private readonly Dictionary<int, byte[]> _saveCargoOrig = new(); // ship id -> layout before the first save cargo refit

    /// <summary>After the saving: rooms the save cargo refit turned into cargo go back to what they were (supply, extra), so P8
    /// keeps its range (level 1 without this: saving -48 days median, P8 after the saving +49). Rooms changed since (a rapid
    /// refit) are left as they are.</summary>
    private void RestoreSaveCargo(int town, List<PortOrder> orders)
    {
        foreach (var (sid, orig) in _saveCargoOrig)
        {
            if (sid >= W.Ships.Length || !_bs.PlayerFleet.ShipInstanceIds.Contains((byte)sid)) continue;
            byte[] cabins = (byte[])W.Ships[sid].RoomTypes.Clone();
            int changed = 0;
            for (int k = 0; k < cabins.Length && k < orig.Length; k++)
                if (cabins[k] == Uw4Constants.CARGO_ROOM_TYPE && orig[k] != Uw4Constants.CARGO_ROOM_TYPE) { cabins[k] = orig[k]; changed++; }
            if (changed > 0)
                orders.Add(NewOrder(town, OrderKind.RemodelShip, $"save cargo restore -{changed} #{sid}", targetShipId: sid, desiredCabins: cabins,
                    desiredSails: null, desiredCannonId: null, maxDays: 12));
        }
        _saveCargoOrig.Clear();
    }

    /// <summary>UW4SR_SAVE_CARGO: the saving loop is cargo-bound (fleets enter it with 9-22 of 25 rooms; the loop model gives
    /// +10-80%/day for +5 rooms), so at a yard: buy a type-7 North Sea carrack (21k, 4 cargo) when under 5 ships (level 2), and
    /// turn extra rooms (21/22) and supply rooms above 2 per ship into cargo up to 5 per ship (the North Sea legs are 2-6 days;
    /// the Atlantic supply refit turns cargo back into supply before the crossing). Gun and crew rooms are left alone.
    /// At most 3 yard visits.</summary>
    private void PlanSaveCargo(int town, List<PortOrder> orders)
    {
        if (SpeedrunFlags.SaveCargo == 0 || _saveCargoVisits >= 3 || (W.Towns[town].FacilityBitmask & (1u << 2)) == 0 || IsHostileExclusiveTown(town)) return;
        bool queued = false;
        if ((SpeedrunFlags.SaveCargo & 2) != 0 && _bs.ShipCount < 5 && _bs.Gold >= 120_000 && W.Towns[town].MilitaryDev >= 600)
        {
            orders.Add(NewOrder(town, OrderKind.BuyNewShip, "save cargo ship (type=7)", targetShipId: 7, reserveGold: 60_000));
            orders.Add(NewOrder(town, OrderKind.RecruitSailors, "save cargo ship crew", allowTreatAll: true, crewFactor: 1.10));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, "save cargo ship crew alloc", crewFactor: 1.10));
            queued = true;
        }
        foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
        {
            if (sid == Uw4Constants.NO_SHIP || sid >= W.Ships.Length) continue;
            if ((SpeedrunFlags.SaveCargo & 1) == 0) break;
            byte[] cabins = (byte[])W.Ships[sid].RoomTypes.Clone();
            int cargo = cabins.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE), supply = cabins.Count(r => r == 9), changed = 0;
            for (int i = 0; i < cabins.Length && cargo < 5; i++)
                if (cabins[i] is 21 or 22) { cabins[i] = Uw4Constants.CARGO_ROOM_TYPE; cargo++; changed++; }
            for (int i = cabins.Length - 1; i >= 0 && cargo < 5 && supply > 2; i--)
                if (cabins[i] == 9) { cabins[i] = Uw4Constants.CARGO_ROOM_TYPE; cargo++; supply--; changed++; }
            if (changed == 0) continue;
            if ((SpeedrunFlags.SaveCargo & 4) != 0) _saveCargoOrig.TryAdd(sid, (byte[])W.Ships[sid].RoomTypes.Clone());
            orders.Add(NewOrder(town, OrderKind.RemodelShip, $"save cargo +{changed} #{sid}", targetShipId: sid, desiredCabins: cabins,
                desiredSails: null, desiredCannonId: null, maxDays: 12));
            queued = true;
        }
        if (!queued) return;
        _saveCargoVisits++;
        _log.Add($"[SAVE] d{_bs.ElapsedDays} cargo refit at {_bs.TownName(town)}: ships={_bs.ShipCount} cargo={_planner.CargoCapacity()} gold={_bs.Gold:N0}");
    }

    /// <summary>Best loop of up to 8 North Sea ports we hold shares in, by <see cref="SaveLoopRate"/>: every 2- and 3-port loop,
    /// then local search from the best two (insert / remove / replace a port, reverse a stretch) while the rate improves.
    /// Bigger loops spread buying and selling over more ports and categories (less index wear) but sail further.</summary>
    private int[] BestSaveLoop(out double bestRate)
    {
        int[] pool = NorthSeaTowns.Where(t => TownQueries.IsActive(W, t) && _planner.Share(t) > 0 && !IsHostileExclusiveTown(t) && (W.Towns[t].TownFlags & 4) == 0).ToArray();
        var rate = new Dictionary<string, double>();
        double Rate(int[] l)
        {
            int k = Array.IndexOf(l, l.Min());
            string key = string.Join("-", l[k..].Concat(l[..k]));
            if (!rate.TryGetValue(key, out double r)) rate[key] = r = SaveLoopRate(l);
            return r;
        }
        var small = pool.SelectMany(a => pool.Where(b => b > a).Select(b => new[] { a, b }))
            .Concat(pool.SelectMany(a => pool.Where(b => b > a).SelectMany(b => pool.Where(c => c > a && c != b).Select(c => new[] { a, b, c }))))
            .OrderByDescending(Rate).Take(2).ToList();
        var found = new List<(int[] Loop, double Rate)>();
        foreach (int[] start in small)
        {
            int[] loop = start;
            for (bool better = true; better;)
            {
                better = false;
                foreach (int[] cand in LoopMoves(loop, pool))
                    if (Rate(cand) > Rate(loop) + 1) { loop = cand; better = true; break; }
            }
            found.Add((loop, Rate(loop)));
        }
        var ranked = rate.OrderByDescending(x => x.Value).Take(4);
        _log.Add($"[SAVE] loops: {string.Join(", ", ranked.Select(x => $"{x.Key} {x.Value:F0}"))} ({rate.Count} simulated)");
        var best = found.OrderByDescending(x => x.Rate).FirstOrDefault();
        bestRate = best.Rate;
        return best.Loop is { } bl && bestRate > 0 ? bl : Array.Empty<int>();
    }

    private static IEnumerable<int[]> LoopMoves(int[] l, int[] pool)
    {
        int n = l.Length;
        if (n > 2) for (int i = 0; i < n; i++) yield return l.Where((_, k) => k != i).ToArray();
        foreach (int t in pool.Where(t => !l.Contains(t)))
        {
            if (n < 8) for (int i = 1; i <= n; i++) yield return l[..i].Append(t).Concat(l[i..]).ToArray();
            for (int i = 0; i < n; i++) yield return l.Select((x, k) => k == i ? t : x).ToArray();
        }
        for (int i = 0; i < n; i++)
            for (int j = i + 2; j <= n; j++) yield return l[..i].Concat(l[i..j].Reverse()).Concat(l[j..]).ToArray();
    }

    private static readonly int[] MonthStartDay = { 0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334 };

    /// <summary>Simulated net trade gold per day of running a loop for min(SaveMaxDays, 365) days the way the saving visit trades
    /// (TradeSingleVisit with LoopAhead): each offer is bought for the port ahead with the best margin per day held and sold
    /// there. Expected-value model of tools/claude_line/trade_opt.py (M_貿易最佳化.md §1): quota = share x monthly supply -
    /// bought (TradeCartRules.cs:102-108,481-485), so a port's supply runs out until its category restocks (TownEconomyRules.cs:
    /// 54-57,621-642: monthly, odd/even months, quarter end); every settlement pushes the category index by clamp(value /
    /// category average, 1, 13) (SettlementRules.cs:181-212, MarketImpactRules.cs:23-61) and month start drifts it back by
    /// (|d|+9)/10 (TownEconomyRules.cs:474-491). Prices are Core's current ones scaled by the simulated index.</summary>
    private double SaveLoopRate(int[] loop, int cap = -1)
    {
        int n = loop.Length;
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
        double[] leg = Enumerable.Range(0, n).Select(k => _planner.Days(loop[k], loop[(k + 1) % n])).ToArray(); // sailing + settlement day

        double start = W.WorldTick / 48, day = start, gold = 0;
        var cargo = new List<(int Cid, int Grade, double Cost, int Dest)>();
        for (int i = 0; day < start + Math.Min(SpeedrunFlags.SaveMaxDays, 365); i++)
        {
            int a = loop[i % n];
            var sold = new Dictionary<int, double>();
            var paid = new Dictionary<int, double>();
            foreach (var c in cargo.Where(c => c.Dest == a))
            {
                double p = _planner.SellPrice(a, c.Cid, c.Grade);
                gold += p * Scale(a, Cat(c.Cid));
                sold[Cat(c.Cid)] = sold.GetValueOrDefault(Cat(c.Cid)) + p;
            }
            cargo.RemoveAll(c => c.Dest == a);
            int room = (cap >= 0 ? cap : _planner.CargoCapacity()) - cargo.Count;
            var offers = Enumerable.Range(0, 5)
                .Select(s => (Slot: s, Grade: R.Specialty.GetSpecialtyGrade(a, s), Cid: R.Specialty.GetSpecialtyCommodity(a, s, true)))
                .Where(o => o.Grade < Uw4Constants.NO_SLOT && o.Cid != Uw4Constants.NO_COMMODITY)
                .Select(o =>
                {
                    double buy = R.Prices.GetBuyPrice(a, o.Cid, o.Grade) * Scale(a, Cat(o.Cid)), held = 0, best = double.MinValue, sell = 0;
                    int dest = -1;
                    for (int k = 1; k < n; k++)
                    {
                        int b = loop[(i + k) % n];
                        held += leg[(i + k - 1) % n];
                        double s = _planner.SellPrice(b, o.Cid, o.Grade) * Scale(b, Cat(o.Cid));
                        if ((s - buy) / held > best) { best = (s - buy) / held; sell = s; dest = b; }
                    }
                    return (o.Slot, o.Grade, o.Cid, Buy: buy, Sell: sell, Dest: dest, PerDay: best);
                })
                .Where(o => o.Sell > o.Buy * 1.08 + 20)
                .OrderByDescending(o => o.PerDay);
            foreach (var o in offers)
            {
                int units = Math.Min(room, Math.Max(0, Math.Min(stock[a][o.Slot], _planner.Share(a) * Full(a, o.Slot) / 100 - bought[a][o.Slot])));
                if (units <= 0) continue;
                room -= units;
                stock[a][o.Slot] -= units;
                bought[a][o.Slot] += units;
                gold -= units * o.Buy;
                cargo.AddRange(Enumerable.Repeat((o.Cid, o.Grade, o.Buy, o.Dest), units));
                paid[Cat(o.Cid)] = paid.GetValueOrDefault(Cat(o.Cid)) + units * (double)R.Prices.GetBuyPrice(a, o.Cid, o.Grade);
            }
            foreach (var (cat, v) in paid) idx[a][cat] = Math.Min(500, idx[a][cat] + Math.Clamp((int)(v / CatAvg(a, cat, false)), 1, 13));
            foreach (var (cat, v) in sold) idx[a][cat] = Math.Max(25, idx[a][cat] - Math.Clamp((int)(v / CatAvg(a, cat, true)), 1, 13));

            double next = day + leg[i % n];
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
