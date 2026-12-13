using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Nav;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;
using Uw4.Core.Text;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// One route step: what counts as done, where to go next, what to do in a port, or a point at sea (search / village).
/// The route is a plain ordered list (stage "route"); every action still goes through the port executor and navigator.
/// </summary>
public sealed record RouteStep(
    string Name,
    Func<bool> Done,
    Func<int, int> Dest,
    Action<int, List<PortOrder>>? AtPort = null,
    Func<(int X, int Y)?>? SeaPoint = null,
    int Village = -1,
    int SearchItem = -1,
    Func<long>? NeedGold = null,
    Func<bool>? Ready = null,
    bool Live = false,
    bool Econ = false);

public sealed partial class HuameiRunner
{
    // facility indices
    private const int FPlaza = 0, FTrade = 1, FYard = 2, FDock = 3, FTavern = 4, FGuild = 5, FGov = 7, FInn = 8, FRuin = 9, FGate = 11;

    private List<RouteStep> _route = new();
    private string? _stopAt;
    private int _stepIdx = -1;
    private int _replans;
    private long _replanDayB = -1;
    private RouteStep? _replanStep;
    private static readonly int MaxReplans = EnvInt("HM_MAX_REPLANS", 4);
    private int _replanSerial = -1;
    private int _searchTries;
    private readonly Dictionary<string, long> _stepStart = new();

    private RouteStep? Cur => _stepIdx >= 0 && _stepIdx < _route.Count ? _route[_stepIdx] : null;

    private bool Flag(int f) => f is >= 0 and < 256 && ((W.EventFlags[f / 32] >> (f % 32)) & 1) != 0;
    private int TalkMark(int pid) => W.GetPerson(pid).TalkMark;
    private string DiplomatInfo()
    {
        int d = R.Crew.FindFlagshipRolePerson(1);
        if (d == Uw4Constants.NO_PERSON) d = R.Crew.ResolveRoleSpeaker(1);
        int hero = (int)W.ProtagonistId;
        return $"actor {d} eloq {R.Ability.GetPersonStat(d, 7, 6, 0)}; hero {hero} eloq {R.Ability.GetPersonStat(hero, 7, 6, 0)}";
    }

    private int Friendship(int force)
    {
        return Uw4.Core.Rules.SchemeRules.Friendship(W, PF, force);
    }

    private bool AtWar(int force)
    {
        int me = PF, lo = Math.Min(me, force), hi = Math.Max(me, force);
        return lo != hi && hi < W.Forces[lo].DiplomaticStates.Length && W.Forces[lo].DiplomaticStates[hi] == 2;
    }

    /// <summary>Sea area #1 by Core's rule: forces 0..23 with a capital; ties go to the lower force id.</summary>
    private bool IsFirst(int sea, int margin = 0)
    {
        int mine = Influence(sea);
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
        {
            if (f == PF || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN) continue;
            int v = W.Forces[f].SeaAreaInfluence[sea];
            if (v > mine - margin || (v == mine - margin && f < PF && margin == 0)) return false;
        }
        return true;
    }

    private int BestRival(int sea, out int force)
    {
        force = -1;
        int best = 0;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
        {
            if (f == PF || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN) continue;
            int v = W.Forces[f].SeaAreaInfluence[sea];
            if (v > best) { best = v; force = f; }
        }
        return best;
    }

    private int Nearest(int from, params int[] towns)
        => towns.Where(t => TownQueries.IsActive(W, t)).OrderBy(t => _planner.Days(from, t)).DefaultIfEmpty(towns[0]).First();

    private static readonly double HopDays = EnvInt("HM_HOP_DAYS", 16);

    /// <summary>Long legs go port to port: the farthest-forward town within one supply budget.</summary>
    private int Hop(int from, int dest)
    {
        if (Cur?.Name.StartsWith("休達往返") == true) return dest; // the 30-day clock runs: no supply stops
        double direct = _planner.Days(from, dest);
        if (direct <= HopDays) return dest;
        int best = dest;
        double bestLeft = direct;
        for (int t = 0; t < Math.Min(W.Towns.Length, Uw4Constants.TOWN_COUNT); t++)
        {
            if (t == from || t == dest || !TownQueries.IsActive(W, t)) continue;
            double leg = _planner.Days(from, t);
            if (leg > HopDays) continue;
            double left = _planner.Days(t, dest);
            if (left < bestLeft - 2) { bestLeft = left; best = t; }
        }
        if (best == dest)
        {
            // speed estimate too low for any hop inside the budget: take the shortest leg that still gets closer
            double bestLeg = double.MaxValue;
            for (int t = 0; t < Math.Min(W.Towns.Length, Uw4Constants.TOWN_COUNT); t++)
            {
                if (t == from || t == dest || !TownQueries.IsActive(W, t)) continue;
                double leg = _planner.Days(from, t), left = _planner.Days(t, dest);
                if (left < direct * 0.85 && leg < bestLeg) { bestLeg = leg; best = t; bestLeft = left; }
            }
        }
        if (best != dest) Note($"[HOP] d{_bs.ElapsedDays} {_bs.TownName(from)} → {_bs.TownName(best)} (then {bestLeft:F0}d to {_bs.TownName(dest)}; direct {direct:F0}d)");
        return best;
    }

    private Action<int, List<PortOrder>> Enter(int town, params int[] facs) => (here, o) =>
    {
        if (here != town) return;
        foreach (int f in facs) o.Add(NewOrder(here, OrderKind.EnterFacility, $"{Cur?.Name}: facility {f}", facilityId: f));
    };

    /// <summary>A guild's first kind-7 request at a town keeps that item off its shelf (InnGuildRules.ShelfItems).</summary>
    private bool ShelfReserved(int item, int town)
    {
        var slots = Uw4.Core.Persistence.WorldRequests.Slots(W);
        for (int i = 0; i < Uw4.Core.Persistence.WorldRequests.PoolCount; i++)
            if (slots[i].IssuerTownId == town && slots[i].Kind == 7) return slots[i].ItemId == item;
        return false;
    }

    private int _evSeen;
    private int _truceSent;
    private bool _waitHere;
    private long _lastTruceDay = -99;
    private static readonly bool TruceLate = EnvInt("HM_TRUCE_LATE", 0) == 1;
    private int _goodwillSent;
    private static readonly int TruceEarly = EnvInt("HM_TRUCE_EARLY", 8);
    private static readonly bool TruceFirst = EnvInt("HM_TRUCE_FIRST", 1) == 1;

    /// <summary>
    /// Kurushima turns its posture on us (and a truce letter loses ~100 points) once we share a port with it while at war,
    /// so before the truce we stay out of ports where it holds a share.
    /// </summary>
    private bool HoldContract(int town) => TruceFirst && _cfg.Stage == "route" && (AtWar(17) || Friendship(17) < FriendSafe)
        && W.Towns[town].ForceShares.Any(x => x.ForceId == 17 && x.SharePercent > 0);

    /// <summary>Kurushima declares war each month on any force it shares a port with while friendship is below 20.</summary>
    private static readonly int FriendSafe = EnvInt("HM_FRIEND_SAFE", 24);

    private static readonly int MaxTruce = EnvInt("HM_MAX_TRUCE", 60);
    private static readonly int TrucePerVisit = EnvInt("HM_TRUCE_PER_VISIT", 3);
    private static readonly int MaxShips = EnvInt("HM_MAX_SHIPS", 4);
    private readonly Dictionary<int, long> _villageDocked = new();

    /// <summary>Village menu during the route: note which village, rest when tired (the Korf leg is long).</summary>
    private bool RouteVillageMenu(PendingInput p)
    {
        (int fx, int fy) = _nav.FleetPos();
        var v = _bs.Data.Texts.SupplyVillages.OrderBy(x => PassMap.PixelDistance(fx, fy, x.X + 16, x.Y + 16)).First();
        if (!_villageDocked.ContainsKey(v.Id) || _villageDocked[v.Id] != _bs.ElapsedDays)
        {
            _villageDocked[v.Id] = _bs.ElapsedDays;
            _villageSerial++;
            _villageLast = v.Id;
            Note($"[VILLAGE] d{_bs.ElapsedDays} {v.Name}(#{v.Id}) fat={_bs.PlayerFleet.Fatigue} sail={_nav.SailableDays()}");
        }
        if (_bs.PlayerFleet.Fatigue >= 20 && _ui.ChooseByText(p, "住宿")) return true;
        return false;
    }
    private int _villageSerial, _villageLast = -1;

    private void AdvanceRoute()
    {
        var pl = _bs.Session.PlayedEvents;
        for (; _evSeen < pl.Count; _evSeen++) Note($"[EV] d{_bs.ElapsedDays} E{pl[_evSeen]} at {(_bs.CurrentTown != Uw4Constants.NO_TOWN ? _bs.TownName(_bs.CurrentTown) : "sea")}");
        int idx = _route.Count;
        for (int i = 0; i < _route.Count; i++)
        {
            if (_sticky.Contains(i)) continue;
            RouteStep st = _route[i];
            if (st.Done())
            {
                if (!st.Live)
                {
                    _sticky.Add(i);
                    Note($"[ROUTE] d{_bs.ElapsedDays} done: {st.Name} (gold {_bs.Gold:N0})");
                    if (Environment.GetEnvironmentVariable("HM_STOP_AT") is { Length: > 0 } sa && st.Name.StartsWith(sa)) _stopAt = $"stop-at {st.Name} day {_bs.ElapsedDays}";
                }
                continue;
            }
            if (st.Ready != null && !st.Ready()) continue;
            idx = i;
            break;
        }
        if (idx != _stepIdx)
        {
            // Live steps never log "done": count leaving a finished step as done for HM_STOP_AT
            if (_stopAt == null && _stepIdx >= 0 && _stepIdx < _route.Count && _route[_stepIdx].Live && _route[_stepIdx].Done()
                && Environment.GetEnvironmentVariable("HM_STOP_AT") is { Length: > 0 } sl && _route[_stepIdx].Name.StartsWith(sl))
                _stopAt = $"stop-at {_route[_stepIdx].Name} day {_bs.ElapsedDays}";
            _stepIdx = idx;
            _searchTries = 0;
            if (Cur is RouteStep n)
            {
                Note($"[ROUTE] d{_bs.ElapsedDays} now: {n.Name} (gold {_bs.Gold:N0})");
                MaybeDump(n.Name);
                if (EnvInt("HM_INFLOG", 0) == 1)
                    Note("[INF] " + string.Join(" ", Enumerable.Range(0, 7).Select(sea => { int r = BestRival(sea, out int rf); return $"s{sea}:me{Influence(sea)}/#{rf}:{r}"; })));
                if (_rec != null) _rec.Goal = n.Name;
            }
        }
    }

    private readonly HashSet<int> _sticky = new();

    // ───────────────────────── port planning ─────────────────────────

    private void PlanRoutePort(int town, List<PortOrder> orders)
    {
        if (_replanSerial != _bs.ArrivalSerial) { _replanSerial = _bs.ArrivalSerial; _replans = 0; _waitHere = false; }
        else if (RouteB && _bs.ElapsedDays != _replanDayB && _replans > 2) _replans = 2; // B: a day passed in port (waiting) → fresh re-plans
        _replanDayB = _bs.ElapsedDays;
        bool waited = _waitHere;
        _waitHere = false;
        _replans++;
        AdvanceRoute();
        RouteStep? s = Cur;
        if (!ReferenceEquals(s, _replanStep)) { _replanStep = s; if (_replans > 1) _replans = 2; } // a new step gets its own few re-plans
        if (_replans == 1)
        {
            Note($"[PORT] d{_bs.ElapsedDays} {_bs.TownName(town)}({town}) gold={_bs.Gold:N0} sail={_nav.SailableDays()} fat={_bs.PlayerFleet.Fatigue} step={s?.Name} flagcrew={(_bs.PlayerFleet.ShipInstanceIds[0] is byte fq && fq != Uw4Constants.NO_SHIP ? $"{W.Ships[fq].SailorCount}/{R.Ships.RequiredCrew(W.Ships[fq])}" : "-")} crew={_bs.PlayerShips.Sum(x => (int)x.SailorCount)}/{_bs.PlayerShips.Sum(x => R.Ships.RequiredCrew(x))} w={_bs.PlayerShips.Sum(x => (int)x.Water)} f={_bs.PlayerShips.Sum(x => (int)x.Food)} sup={_bs.PlayerShips.Sum(x => x.RoomTypes.Count(r => r == 9))} arms={_port.CratesOf(93)}/{_port.CratesOf(90)}/{_port.CratesOf(91)} eaInf={Influence(5)} war17={AtWar(17)} ships={_bs.ShipCount} dip={R.Crew.FindFlagshipRolePerson(1)}");
            Housekeeping(town, orders);
            ReqHousekeeping(town, orders);
            if (RouteB) { TrimCrewB(town, orders); SideGoods(town, orders); }
        }
        if (s is { Econ: true })
        {
            if (_replans == 1) { s.AtPort?.Invoke(town, orders); PlanEconPort(town, orders); }
            else orders.Add(NewOrder(town, OrderKind.Depart, "econ leg", destinationTownId: town == 54 ? 55 : 54));
            return;
        }
        if (s == null && RouteB) { Note($"[ROUTE] d{_bs.ElapsedDays} no step ready at {_bs.TownName(town)} → wait a day {DebugB()}"); orders.Add(NewOrder(town, OrderKind.RestAtInn, "wait (route B: no step ready)")); return; }
        if (s == null) { orders.Add(NewOrder(town, OrderKind.Depart, "route finished", destinationTownId: town == 54 ? 55 : 54)); return; }

        long need = s.NeedGold?.Invoke() ?? 0;
        if (s.AtPort != null && (_replans <= MaxReplans || _replans <= 40 && waited) && _bs.Gold >= need)
        {
            int before = orders.Count;
            s.AtPort(town, orders);
            if (orders.Count > before) return; // come back to the street and re-plan after these
        }
        if (_bs.Gold < need)
        {
            Note($"[ROUTE] d{_bs.ElapsedDays} {s.Name}: need {need:N0}, have {_bs.Gold:N0} → trade");
            PlanEconLeg(town, orders);
            return;
        }
        if (s.SeaPoint?.Invoke() is (int, int) pt0 && RouteB && s.Village < 0)
        {
            // a far sea point: first sail to the port nearest to it (supply relay), then out to the point
            int near = Enumerable.Range(0, Math.Min(97, W.Towns.Length)).Where(t => TownQueries.IsActive(W, t))
                .OrderBy(t => _nav.EstimateDays(pt0.X, pt0.Y, t)).First();
            if (near != town && _nav.EstimateDays(pt0.X, pt0.Y, town) > 12 && _nav.EstimateDays(pt0.X, pt0.Y, near) + 3 < _nav.EstimateDays(pt0.X, pt0.Y, town))
            {
                Note($"[ROUTE] d{_bs.ElapsedDays} {s.Name}: point far from {_bs.TownName(town)} → relay via {_bs.TownName(near)}");
                orders.Add(NewOrder(town, OrderKind.Depart, s.Name + " (relay)", destinationTownId: Hop(town, near)));
                return;
            }
        }
        if (s.SeaPoint?.Invoke() is (int X, int Y) pt)
        {
            orders.Add(NewOrder(town, OrderKind.Depart, s.Name, destX: pt.X, destY: pt.Y, allowAutoSail: false));
            return;
        }
        int dest = s.Dest(town);
        if (dest >= 0 && dest != town) dest = Hop(town, dest);
        if ((dest < 0 || dest == town) && RouteB)
        {
            // B: never sail an econ leg (it can cross the world); wait a day here instead
            Note($"[ROUTE] d{_bs.ElapsedDays} {s.Name}: nothing to do at {_bs.TownName(town)} → wait a day");
            orders.Add(NewOrder(town, OrderKind.RestAtInn, "wait (route B idle)"));
            return;
        }
        if (dest < 0 || dest == town)
        {
            // nothing to do here and nowhere to go: trade a leg rather than loop in port
            PlanEconLeg(town, orders);
            return;
        }
        if (_planner.Share(town) > 0)
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"trade -> {_bs.TownName(dest)}", destinationTownId: dest, reserveGold: Math.Max(8_000, need)));
        orders.Add(NewOrder(town, OrderKind.Depart, s.Name, destinationTownId: dest, allowAutoSail: true));
    }

    private void Housekeeping(int town, List<PortOrder> orders)
    {
        if (_docks == 1) Probe();
        if (_bs.PlayerFleet.Fatigue >= 35 && HasFacility(town, FInn) && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"fatigue {_bs.PlayerFleet.Fatigue}"));
        if (HasFacility(town, FYard) && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.88))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "repair"));
        // Kurushima (#17) is at war with Li from the start; its fleets around Japan sink a two-junk fleet.
        // A truce letter: success if rand(200) (+100 when posture targets differ) < eloquence/5 + 20*ourInf/theirInf + friendship.
        if (AtWar(17) && HasFacility(town, FGuild) && _bs.Gold >= 12_000 && _truceSent < MaxTruce && (!TruceLate || IsFirst(5) || Cur?.Name == "來島停戰"))
        {
            int per = W.Forces[17].StrategicPosture[1] == PF ? TrucePerVisit : TruceEarly;
            for (int k = 0; k < per && _truceSent < MaxTruce; k++)
            {
                _truceSent++;
                orders.Add(NewOrder(town, OrderKind.SendTruce, $"truce to Kurushima #{_truceSent}", targetItemId: 17));
            }
            if (R.Crew.FindFlagshipRolePerson(1) != (int)W.ProtagonistId)
            {
                _port.HeroRoomType = 6;
                orders.Insert(0, NewOrder(town, OrderKind.ApplyDeck, "Huamei to the aide's cabin (letters)"));
            }
            Note($"[TRUCE] d{_bs.ElapsedDays} letters to #{_truceSent} at {_bs.TownName(town)}; inf {W.Forces[PF].SeaAreaInfluence.Sum(x => (int)x)} vs {W.Forces[17].SeaAreaInfluence.Sum(x => (int)x)}; posture {W.Forces[PF].StrategicPosture[1]} vs {W.Forces[17].StrategicPosture[1]}; friend {Friendship(17)}; eloq {R.Schemes.Eloquence()}; {DiplomatInfo()}");
        }
        // After the truce, goodwill letters lift friendship past 20 so a shared port does not restart the war.
        if (TruceFirst && !AtWar(17) && Friendship(17) < FriendSafe && HasFacility(town, FGuild) && _bs.Gold >= 12_000 && _goodwillSent < 30)
        {
            for (int k = 0; k < 3; k++)
            {
                _goodwillSent++;
                orders.Add(NewOrder(town, OrderKind.SendGoodwill, $"goodwill to Kurushima #{_goodwillSent}", targetItemId: 17));
            }
            if (R.Crew.FindFlagshipRolePerson(1) != (int)W.ProtagonistId)
            {
                _port.HeroRoomType = 6;
                orders.Insert(0, NewOrder(town, OrderKind.ApplyDeck, "Huamei to the aide's cabin (letters)"));
            }
            Note($"[GOODWILL] d{_bs.ElapsedDays} letters to #{_goodwillSent} at {_bs.TownName(town)}; friend {Friendship(17)}");
        }
        if (Abacus && _port.Wears(13, 112) && ShipIds().FirstOrDefault(-1) is int fl && fl >= 0 && W.Ships[fl].RoomTypes.Contains((byte)20)
            && R.Crew.FindFlagshipRolePerson(3) != 13)
        {
            orders.Insert(0, NewOrder(town, OrderKind.ApplyDeck, "#13 to the purser's cabin (overbuy)"));
            Note($"[PURSER] d{_bs.ElapsedDays} deck #13 acc={R.Ability.CalcAccountingCap(13)}");
        }
        // More junks while trading for East Asia first place: income scales with cargo rooms.
        if (Cur?.Name.StartsWith("跑商存錢") == true && HasFacility(town, FYard) && _bs.ShipCount < MaxShips && _bs.Gold >= BuyShipGold)
            orders.Add(NewOrder(town, OrderKind.BuyCustomShip, $"copy junk #{ShipIds().First()}", targetShipId: ShipIds().First(), reserveGold: BuyShipReserve));
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) && HasFacility(town, FTavern))
        {
            orders.Add(NewOrder(town, OrderKind.RecruitSailors, "crew", allowTreatAll: false));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, "crew alloc"));
        }
    }

    /// <summary>One trade leg in the current sea area (the econ stage's choice).</summary>
    private void PlanEconLeg(int town, List<PortOrder> orders)
    {
        bool contracting = false;
        if (EaTowns.Contains(town) && _planner.Contractable(town) && _bs.Gold >= 10_000)
        {
            contracting = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"open {_bs.TownName(town)}", maxBags: ContractBags, reserveGold: 8_000));
        }
        var markets = EaTowns.Where(t => TownQueries.IsActive(W, t) && (_planner.Share(t) > 0 || t == town && contracting)).ToList();
        int d = TradePort(town, markets) ?? (town == 54 ? 55 : 54);
        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"trade -> {_bs.TownName(d)}", destinationTownId: d, reserveGold: 8_000));
        orders.Add(NewOrder(town, OrderKind.Depart, $"trade leg to {_bs.TownName(d)}", destinationTownId: d, allowAutoSail: true));
    }

    // ───────────────────────── at sea ─────────────────────────

    private void StepRouteOcean()
    {
        AdvanceRoute();
        RouteStep? s = Cur;
        (int fx, int fy) = _nav.FleetPos();
        if (s != null && s.SearchItem >= 0 && !OwnsItem(s.SearchItem))
        {
            Item it = W.Items[s.SearchItem];
            double d = PassMap.PixelDistance(fx, fy, it.PosX, it.PosY);
            if (d <= Math.Max(20, R.SeaSearch.Radius() - 2) && _searchTries < 5)
            {
                _searchTries++;
                Note($"[SEARCH] d{_bs.ElapsedDays} ({fx},{fy}) #{s.SearchItem} dist {d:F0} radius {R.SeaSearch.Radius()}");
                _ui.Do(new OpenExplore(), $"search #{s.SearchItem}");
                return;
            }
        }
        // keep the navigator pointed at the current step's goal (a finished sea goal hands over to the next step's port)
        if (s != null)
        {
            if (s.SeaPoint?.Invoke() is (int X, int Y) pt)
            {
                if (_nav.Destination == null || _nav.Destination.TownId != null || _nav.Destination.X != pt.X || _nav.Destination.Y != pt.Y)
                    if (!(_nav.Destination?.Why.StartsWith("緊急") ?? false) && !_nav.VillageDetourActive)
                        _nav.SetDestination(new SeaDestination(null, pt.X, pt.Y, s.Name));
            }
            else if (_nav.Destination == null || _nav.Destination.TownId == null && !_nav.VillageDetourActive)
            {
                int dest = s.Dest(_nav.NearestKnownTown(fx, fy));
                if (dest >= 0) _nav.SetDestination(SeaDestination.Town(W, dest, s.Name));
            }
        }
        _ui.Do(_nav.NextAction(), "sail");
    }

    private bool WantVillage()
    {
        if (Cur is not RouteStep s || s.Village < 0) return false;
        SupplyVillage? v = _bs.Data.Texts.SupplyVillages.FirstOrDefault(x => x.Id == s.Village);
        if (v == null) return false;
        (int fx, int fy) = _nav.FleetPos();
        return PassMap.PixelDistance(fx, fy, v.X, v.Y) < 200;
    }

    private (int X, int Y)? VillagePoint(int id)
    {
        SupplyVillage? v = _bs.Data.Texts.SupplyVillages.FirstOrDefault(x => x.Id == id);
        return v == null ? null : (v.X, v.Y);
    }

    /// <summary>Story choices that the route cares about (by option text); otherwise the first option.</summary>
    private static readonly string[] PreferredChoices = { "依靠磁石", "飼養" };

    private bool ChooseRouteOption(PendingInput p)
    {
        var opts = p.MenuOptions ?? Array.Empty<MenuChoice>();
        foreach (string want in PreferredChoices)
            if (opts.FirstOrDefault(o => o.Enabled && o.Text.Contains(want, StringComparison.Ordinal)) is MenuChoice c)
            {
                Note($"[CHOICE] d{_bs.ElapsedDays} {c.Text.Trim()} of [{string.Join(" | ", opts.Select(o => o.Text.Trim()))}]");
                return _ui.Do(new ChooseMenuItem(c.Index), $"choice {c.Text.Trim()}");
            }
        Note($"[CHOICE] d{_bs.ElapsedDays} first of [{string.Join(" | ", opts.Select(o => o.Text.Trim()))}]");
        return _ui.ChooseFirst(p);
    }

    private int? MatchTown(string text)
    {
        int? best = null;
        int len = 0;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < W.TownStatics.Length; t++)
        {
            string name = W.TownStatics[t].Name;
            if (name.Length > len && text.Contains(name, StringComparison.Ordinal)) { best = t; len = name.Length; }
        }
        return best;
    }
}
