using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

public sealed partial class HuameiRunner
{
    // East Asia ports (Hangzhou, Quanzhou, Macau, Osaka, Nagasaki, Naha, Yizhou, Hanseong, Tamsui).
    private static readonly int[] EaTowns = { 54, 55, 56, 59, 58, 60, 85, 57, 89 };
    private readonly List<string> _visits = new();
    public IReadOnlyList<string> Visits => _visits;

    private bool HasFacility(int town, int fac) => (W.Towns[town].FacilityBitmask & (1u << fac)) != 0;

    private readonly Dictionary<string, int> _waitedAt = new();
    private static int? WaitKnob(string step)
    {
        string? v = Environment.GetEnvironmentVariable("HM_WAIT_AT");
        if (string.IsNullOrEmpty(v)) return null;
        foreach (string part in v.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = part.LastIndexOf(':');
            if (c > 0 && step.StartsWith(part[..c]) && int.TryParse(part[(c + 1)..], out int k)) return k;
        }
        return null;
    }
    private long _autoTestStart = -1;
    private int _autoHop;
    private readonly HashSet<int> _autoSigned = new();
    private bool _autoTestDeck, _autoTestHull;
    private int _autoFleetSteps, _autoCrewSteps, _autoRedo;
    private readonly System.Collections.Generic.HashSet<int> _autoRigged = new();
    private void PlanPort(int town, List<PortOrder> orders)
    {
        // HM_DUMP_ROUTES=path (experiment): write the autosail route graph and town names once, then stop
        if (Environment.GetEnvironmentVariable("HM_DUMP_ROUTES") is { Length: > 0 } rp)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var r in R.Sailing.Routes.Routes) sb.AppendLine($"R\t{r.Id}\t{r.Length}\t{r.StartTownId}\t{r.EndTownId}\t{r.Waypoints.Count}");
            for (int t = 0; t < W.Towns.Length; t++) sb.AppendLine($"T\t{t}\t{_bs.TownName(t)}\t{W.TownStatics[t].SeaAreaId}\tgov{(HasFacility(t, FGov) ? 1 : 0)}palace{(HasFacility(t, 6) ? 1 : 0)}eco{W.Towns[t].EconomyDev}mil{W.Towns[t].MilitaryDev}\t{W.TownStatics[t].MapX}\t{W.TownStatics[t].MapY}\t{string.Join(",", W.Towns[t].ForceShares.Select(f => $"{f.ForceId}:{f.SharePercent}"))}");
            File.WriteAllText(rp, sb.ToString());
            _stopAt = "routes dumped"; return;
        }
        // HM_AUTOTEST="a:b:c..." (experiment): after any HM_EXPLORE_TEST training, sail a->b->c (autosail allowed), log each leg, stop at the end.
        // HM_AUTOTEST_SOLO=1 sells every ship but the flagship first; HM_AUTOTEST_DECK=1 re-seats the deck (HM_DECK_SEATS) first.
        if (Environment.GetEnvironmentVariable("HM_AUTOTEST") is { Length: > 0 } at && _exploreDone >= ExploreTest)
        {
            var hops = at.Split(':').Select(int.Parse).ToArray();
            // an event can send the fleet back to the port it just left (E40 at Socotra): redo that leg instead of dropping into the route logic
            if (_autoHop > 0 && _autoHop < hops.Length && town == hops[_autoHop - 1] && town != hops[_autoHop] && _autoRedo < 6)
            {
                _autoRedo++; _autoHop--; _autoTestStart = -1;
                Note($"[AUTOTEST] redo leg {town}->{hops[_autoHop + 1]} (back at the departure port)");
            }
            if (_autoHop < hops.Length - 1 && town == hops[_autoHop])
            {
                if (_autoTestStart >= 0) { Note($"[AUTOTEST] arrive {town} ticks {W.WorldTick - _autoTestStart} d{_bs.ElapsedDays} crew [{CrewList()}]"); }
                if (Environment.GetEnvironmentVariable("HM_AUTOTEST_SOLO") == "1" && _bs.ShipCount > 1 && HasFacility(town, 2))
                {
                    int sell = ShipIds().First(id => id != FlagshipId());
                    orders.Add(NewOrder(town, OrderKind.SellShip, $"autotest solo sell #{sell}", targetShipId: sell)); return;
                }
                if (Environment.GetEnvironmentVariable("HM_AUTOTEST_SIGN") == "1" && _planner.Share(town) <= 0 && HasFacility(town, FGov) | HasFacility(town, 6) && _autoSigned.Add(town))
                { orders.Add(NewOrder(town, OrderKind.ContractTown, $"autotest open {_bs.TownName(town)}", maxBags: 1, reserveGold: 8_000)); return; }
                if (Environment.GetEnvironmentVariable("HM_AUTOTEST_DECK") == "1" && !_autoTestDeck) { _autoTestDeck = true; orders.Add(NewOrder(town, OrderKind.ApplyDeck, "autotest deck")); return; }
                // HM_AUTOTEST_START_DAY=N: before the first leg, rest at the inn until day N (season experiments).
                if (_autoHop == 0 && EnvInt("HM_AUTOTEST_START_DAY", 0) is int sd && sd > 0 && _bs.ElapsedDays < sd)
                { orders.Add(NewOrder(town, OrderKind.RestAtInn, $"wait (autotest) to day {sd}")); return; }
                // HM_AUTOTEST_FLEET="29,29,29": at a shipyard, sell escorts whose type is not wanted and buy the missing types (flagship kept).
                if (Environment.GetEnvironmentVariable("HM_AUTOTEST_FLEET") is { Length: > 0 } ft && HasFacility(town, 2) && _autoFleetSteps < 12)
                {
                    var want = ft.Split(',').Select(int.Parse).ToList();
                    var have = ShipIds().ToList();
                    var left = new List<int>(want);
                    left.Remove(W.Ships[FlagshipId()].ShipTypeId);
                    int? sell = null;
                    foreach (int sid in have.Where(i => i != FlagshipId()))
                        if (!left.Remove(W.Ships[sid].ShipTypeId)) { sell = sid; break; }
                    if (sell is int sv) { _autoFleetSteps++; Note($"[AUTOTEST] fleet sell #{sv} t{W.Ships[sv].ShipTypeId}"); orders.Add(NewOrder(town, OrderKind.SellShip, $"autotest fleet sell #{sv}", targetShipId: sv)); return; }
                    if (left.Count > 0 && _bs.ShipCount < 5) { _autoFleetSteps++; Note($"[AUTOTEST] fleet buy t{left[0]}"); orders.Add(NewOrder(town, OrderKind.BuyNewShip, $"autotest fleet buy t{left[0]}", targetShipId: left[0], reserveGold: 50_000)); return; }
                }
                // HM_AUTOTEST_RIGALL=1: give every ship the fast rig (existing masts -> 13, bow sail on mid/large, stern sail on large); autosail uses the fleet average.
                if (Environment.GetEnvironmentVariable("HM_AUTOTEST_RIGALL") == "1" && HasFacility(town, 2))
                {
                    foreach (int sid in ShipIds())
                    {
                        var sh = W.Ships[sid];
                        int size = R.Ships.SizeClass(sh);
                        byte[] want = sh.SailConfig.Take(3).Select(b => (byte)((b & 1) != 0 ? 13 : 0)).ToArray();
                        int hull = (sh.EquipmentFlags & ~((1 << 0) | (1 << 6) | (1 << 8) | (1 << 1) | (1 << 7))) | (size >= 1 ? 1 : 0) | (size == 2 ? 2 : 0);
                        if ((sh.SailConfig.Take(3).SequenceEqual(want) && sh.EquipmentFlags == hull) || !_autoRigged.Add(sid)) continue;
                        Note($"[AUTOTEST] rig #{sid} t{sh.ShipTypeId} [{string.Join(",", sh.SailConfig)}]/{sh.EquipmentFlags} -> [{string.Join(",", want)}]/{hull}");
                        orders.Add(NewOrder(town, OrderKind.RemodelShip, $"autotest rig #{sid}", targetShipId: sid, desiredSails: want, desiredHullFlags: hull));
                        return;
                    }
                }
                // with HM_AUTOTEST_FLEET: top the crews up (autosail is cut when the fleet is short of its required sailors)
                if (Environment.GetEnvironmentVariable("HM_AUTOTEST_FLEET") is { Length: > 0 } && _autoCrewSteps < 4
                    && (ShipIds().Sum(i => (int)W.Ships[i].SailorCount) < ShipIds().Sum(i => R.Ships.RequiredCrew(W.Ships[i])) * 1.1
                        || ShipIds().Any(i => W.Ships[i].SailorCount < R.Ships.RequiredCrew(W.Ships[i]))))
                { _autoCrewSteps++; orders.Add(NewOrder(town, OrderKind.RecruitSailors, "autotest crew", allowTreatAll: true)); return; }
                // HM_AUTOTEST_HULL=bits: remodel the flagship's bow/stern slot first (1 = bow sail, 2 = stern sail, 3 = both).
                if (Environment.GetEnvironmentVariable("HM_AUTOTEST_HULL") is { Length: > 0 } hb && !_autoTestHull && HasFacility(town, 2))
                {
                    _autoTestHull = true;
                    int fid = FlagshipId(), cur = W.Ships[fid].EquipmentFlags;
                    int want = (cur & ~((1 << 0) | (1 << 6) | (1 << 8) | (1 << 1) | (1 << 7))) | int.Parse(hb);
                    Note($"[AUTOTEST] hull #{fid} {cur} -> {want}");
                    if (want != cur) { orders.Add(NewOrder(town, OrderKind.RemodelShip, "autotest hull", targetShipId: fid, desiredHullFlags: want)); return; }
                }
                _autoTestStart = W.WorldTick;
                Note($"[AUTOTEST] depart {town}->{hops[_autoHop + 1]} tick {W.WorldTick} d{_bs.ElapsedDays} crew [{CrewList()}] budget16 [{string.Join(",", Enumerable.Range(0, 16).Select(h => R.Sailing.AutoSailBudget(h * 16, W.TownStatics[town].SeaEntryX, W.TownStatics[town].SeaEntryY)))}] ships [{string.Join(" ", ShipIds().Select(i => { var sp = R.Ships.SailPower(W.Ships[i]); return $"t{W.Ships[i].ShipTypeId}:{sp.Front}/{sp.Main}/{sp.Mizzen}/{sp.Lateen}"; }))}]");
                orders.Add(NewOrder(town, OrderKind.Depart, "autotest", destinationTownId: hops[_autoHop + 1], allowAutoSail: Environment.GetEnvironmentVariable("HM_AUTOTEST_MANUAL") != "1"));
                _autoHop++;
                return;
            }
            if (_autoHop == hops.Length - 1 && town == hops[_autoHop]) { Note($"[AUTOTEST] arrive {town} ticks {W.WorldTick - _autoTestStart} d{_bs.ElapsedDays} crew [{CrewList()}]"); _stopAt = $"autotest done day {_bs.ElapsedDays}"; return; }
        }
        if (_cfg.Stage == "route")
        {
            // HM_WAIT_AT="prefix:k": rest k days at the first port of that step (branch search knob: new weather and dice after)
            if (Cur is RouteStep ws && WaitKnob(ws.Name) is int k && _waitedAt.GetValueOrDefault(ws.Name) < k && HasFacility(town, FInn))
            {
                _waitedAt[ws.Name] = _waitedAt.GetValueOrDefault(ws.Name) + 1;
                orders.Add(NewOrder(town, OrderKind.RestAtInn, $"wait (branch) {_waitedAt[ws.Name]}/{k} at {ws.Name}"));
                return;
            }
            PlanRoutePort(town, orders);
            return;
        }
        if (_cfg.Stage == "hunt") { PlanHuntPort(town, orders); return; }
        PlanEconPort(town, orders);
    }

    /// <summary>The econ stage's port plan: cargo junks, up to five ships, open East Asia markets, greedy trade leg.</summary>
    private void PlanEconPort(int town, List<PortOrder> orders)
    {
        _visits.Add($"d{_bs.ElapsedDays} {_bs.TownName(town)} gold={_bs.Gold} cap={_planner.CargoCapacity()} eaInf={Influence(5)}");

        if (_docks == 1) Probe();
        if (_bs.PlayerFleet.Fatigue >= 35 && HasFacility(town, 8) && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"fatigue {_bs.PlayerFleet.Fatigue}"));
        if (HasFacility(town, 2) && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.88))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "repair"));

        // Fleet: junks to max cargo, then copy the template until five ships.
        bool yard = HasFacility(town, 2);
        if (yard)
        {
            foreach (int sid in ShipIds())
            {
                var sh = W.Ships[sid];
                byte[] want = CargoCabins(sh.RoomTypes);
                if (Abacus && sid == ShipIds().FirstOrDefault(-1) && !want.Contains((byte)20))
                {
                    // 主計室 20 是唯一艙：只能從已有的唯一艙格（12..19）輪替過去。先犧牲單人房 12。
                    int e = -1;
                    foreach (byte u in new byte[] { 12, 16, 17, 19, 18, 13, 15, 14 })
                        if ((e = Array.IndexOf(want, u)) >= 0) break;
                    if (e >= 0) want[e] = 20;
                }
                if (!want.SequenceEqual(sh.RoomTypes) && _bs.Gold >= 20_000)
                    orders.Add(NewOrder(town, OrderKind.RemodelShip, $"cargo refit #{sid}", targetShipId: sid, desiredCabins: want));
            }
            // Manual sailing uses the flagship's sails only: all-lateen [13,13,x] is about 1.7x the stock junk rig [3,1,0].
            if (FastSails && ShipIds().FirstOrDefault(-1) is int flag && flag >= 0 && _bs.Gold >= 15_000)
            {
                var fs = W.Ships[flag];
                byte[] wantSails = fs.SailConfig.Select((b, i) => i < 2 && b != 0 ? (byte)13 : b).ToArray();
                if (!wantSails.SequenceEqual(fs.SailConfig))
                    orders.Add(NewOrder(town, OrderKind.RemodelShip, $"fast sails #{flag}", targetShipId: flag, desiredSails: wantSails));
            }
            int tmpl = ShipIds().First();
            if (_bs.ShipCount < (FastCap ? 4 : 5) && _bs.Gold >= BuyShipGold)
                orders.Add(NewOrder(town, OrderKind.BuyCustomShip, $"copy junk #{tmpl}", targetShipId: tmpl, reserveGold: BuyShipReserve));
        }

        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) || yard)
        {
            if (sailors < req * 1.08 || yard && _bs.ShipCount < 5) orders.Add(NewOrder(town, OrderKind.RecruitSailors, "crew", allowTreatAll: true));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, "crew alloc"));
        }

        // Open trade in every East Asia port once, so the market list (and buy quotas) grows.
        bool contracting = false;
        if (EaTowns.Contains(town) && _planner.Contractable(town) && _bs.Gold >= 10_000 && !HoldContract(town))
        {
            contracting = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"open {_bs.TownName(town)}", maxBags: ContractBags, reserveGold: 8_000));
        }

        var markets = EaTowns.Where(t => TownQueries.IsActive(W, t) && (_planner.Share(t) > 0 || t == town && contracting)).ToList();
        int? dest = null;
        // While few markets are open, go open the nearest unopened active port (cheap detour, more quota).
        if (markets.Count < OpenTarget)
        {
            int open = EaTowns.Where(t => t != town && TownQueries.IsActive(W, t) && _planner.Contractable(t) && !HoldContract(t))
                .OrderBy(t => _planner.Days(town, t)).DefaultIfEmpty(-1).First();
            if (open >= 0) dest = open;
        }
        dest ??= TradePort(town, markets);
        int d = dest ?? (town == 54 ? 55 : 54);
        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"trade -> {_bs.TownName(d)}", destinationTownId: d, reserveGold: 8_000));
        // Reinvest part of the surplus into loop ports: more eco means bigger restocks and more share means bigger quotas,
        // and the points count toward the East Asia #1 anyway.
        if (EconInvKeep > 0 && EaTowns.Contains(town) && _planner.Share(town) > 0 && _bs.Gold > EconInvKeep + 20_000)
        {
            var pl = InvestPlan(town, (long)((_bs.Gold - EconInvKeep) * EconInvFrac / 100));
            if (pl.Eco > 0)
            {
                Note($"[EINV] d{_bs.ElapsedDays} {_bs.TownName(town)} eco {pl.Eco} share {_planner.Share(town)} gold {_bs.Gold:N0}");
                orders.Add(NewOrder(town, OrderKind.InvestEco, "東亞勢力 eco (econ)", maxBags: pl.Eco, reserveGold: EconInvKeep));
            }
        }
        orders.Add(NewOrder(town, OrderKind.Depart, $"to {_bs.TownName(d)}", destinationTownId: d, allowAutoSail: true));
    }
    private static readonly int EconInvKeep = EnvInt("HM_ECON_INV_KEEP", 0);
    private static readonly int EconInvFrac = EnvInt("HM_ECON_INV_FRAC", 50);

    private static int EnvInt(string k, int def) => int.TryParse(Environment.GetEnvironmentVariable(k), out int v) ? v : def;
    private static readonly bool Abacus = EnvInt("HM_ABACUS", 0) == 1;
    private static readonly bool FastSails = EnvInt("HM_FAST_SAILS", 1) == 1;
    private static readonly int BuyShipGold = EnvInt("HM_BUY_GOLD", 60_000);
    private static readonly int BuyShipReserve = EnvInt("HM_BUY_RESERVE", 25_000);
    private static readonly int ContractBags = EnvInt("HM_CONTRACT_BAGS", 1);
    private static readonly int OpenTarget = EnvInt("HM_OPEN_TARGET", 5);
    private static readonly int KeepSupply = EnvInt("HM_KEEP_SUPPLY", 3);

    private IEnumerable<int> ShipIds() => _bs.PlayerFleet.ShipInstanceIds.Select(i => (int)i).Where(i => i != Uw4Constants.NO_SHIP && i < W.Ships.Length);

    /// <summary>Troop (7), gun (8) and spare (21, 22) rooms become cargo; supply rooms above KeepSupply too.</summary>
    private static byte[] CargoCabins(byte[] cur)
    {
        byte[] res = (byte[])cur.Clone();
        for (int i = 0; i < res.Length; i++) if (res[i] is 7 or 8 or 21 or 22) res[i] = 10;
        int supply = res.Count(r => r == 9);
        for (int i = res.Length - 1; i >= 0 && supply > KeepSupply; i--) if (res[i] == 9) { res[i] = 10; supply--; }
        return res;
    }

    private void Probe()
    {
        foreach (int sid in _bs.PlayerFleet.ShipInstanceIds.Where(i => i != Uw4Constants.NO_SHIP))
        {
            var sh = W.Ships[sid];
            Note($"[PROBE] ship #{sid} type={sh.ShipTypeId} rooms=[{string.Join(",", sh.RoomTypes)}] eq={sh.EquipmentFlags} sails=[{string.Join(",", sh.SailConfig)}] dur={sh.Durability}/{sh.MaxDurability} sail={sh.SailorCount} req={R.Ships.RequiredCrew(sh)}");
        }
        foreach (int t in EaTowns.Concat(new[] { 47, 49, 50, 81, 84 }))
            Note($"[PROBE] town {t} {_bs.TownName(t)} share={_planner.Share(t)} contractable={_planner.Contractable(t)} fee={_planner.ContractFee(t)} shares=[{string.Join(",", W.Towns[t].ForceShares.Select(f => $"{f.ForceId}:{f.SharePercent}"))}] days={_planner.Days(54, t):F1}");
    }

    /// <summary>Norm4-style: best profit per day over the next leg or the next two legs, commit to the first.</summary>
    private int? TradePort(int town, IReadOnlyList<int> markets)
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
            double first = canSellHere
                ? _planner.BuyValue(town, dest, capacity, budget).Profit
                : held.Sum(h => (double)_planner.SellPrice(dest, h.Cid, h.Grade) - h.Cost);
            double rate = first / days;
            foreach (int onward in markets)
            {
                if (onward == dest) continue;
                double more = _planner.Days(dest, onward);
                if (more > range) continue;
                rate = Math.Max(rate, (first + _planner.BuyValue(dest, onward, capacity, budget).Profit) / (days + more));
            }
            if (rate > bestRate) { bestRate = rate; best = dest; }
        }
        return best;
    }
    private string CrewList() => string.Join(" ", ShipIds().Select(i => $"{W.Ships[i].SailorCount}/{R.Ships.RequiredCrew(W.Ships[i])}"));
}
