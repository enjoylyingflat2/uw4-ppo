using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// claude line, B (TAS) full route: money from the Hangzhou plaza engine and influence from dice-aligned treats cost no
/// game days, so the route is ordered purely by geography: East Asia front half, then west round India, Africa, the
/// Mediterranean, the North Sea and the New World, back through Basra and South-East Asia, and the East Asia tail
/// (Osaka gate, Korf, #153) last before the Hangzhou ending. Steps that are not ready are skipped (see AdvanceRoute).
/// </summary>
public sealed partial class HuameiRunner
{
    private static readonly bool RouteB = EnvInt("HM_ROUTE_B", 0) == 1;
    private static readonly int RouteBStop = EnvInt("HM_ROUTE_B_STOP", 99);   // build only segments < this (testing)

    private const int Kyoto = 57, Basra = 38, Manila = 49;
    private const int Lisbon = 11, Ceuta = 12, Seville = 13, Genoa = 15, Athens = 19, Istanbul = 22, Alexandria = 25;
    private const int StGeorge = 29, Sofala = 34, London = 0, Amsterdam = 2, Havana = 61, Veracruz = 65, Malacca = 47, Jakarta = 50, SanJuan = 63;
    private bool LeaderMet(int f) => W.Forces[f].LeaderPersonId < 235 && W.GetPerson(W.Forces[f].LeaderPersonId).TalkMark >= 1;

    private long _truceDayB = -1;
    private int _ceutaWaited;
    private static readonly int CeutaWait = EnvInt("HM_CEUTA_WAIT", 0);
    private int PlayCount(int ev) => _bs.Session.PlayedEvents.Count(e => e == ev);
    private static readonly bool NoGate = EnvInt("HM_NO_GATE", 0) == 1;
    private bool WestDone() => NoGate || new[] { 148, 149 }.All(OwnsItem); // #154 (ghost ship chain) may come later
    private bool AfricaIndiaDone() => NoGate || new[] { 150, 151 }.All(OwnsItem);
    private bool SeaDone() => NoGate || OwnsItem(152);
    private bool Mine(int pid) => W.GetPerson(pid).ForceId == PF;

    private RouteStep EvStep(string name, int ev, int town, int fac, Func<bool>? ready = null)
        => new(name, () => Played(ev), _ => town, Enter(town, fac), Ready: ready);

    private RouteStep BuyStep(string name, int item, int town, Func<bool>? skip = null)
        => new(name, () => OwnsItem(item) || (skip?.Invoke() ?? false), _ => town,
            (here, o) => { if (here == town) o.Add(NewOrder(here, OrderKind.GuildBuyItem, $"buy #{item}", targetItemId: item, maxGold: 400_000, reserveGold: 20_000)); });

    private RouteStep MeetStep(string name, int pid, int town, Func<bool>? skip = null)
        => new(name, () => TalkMark(pid) >= 1 || (skip?.Invoke() ?? false), _ => town,
            (here, o) => { if (here == town) o.Add(NewOrder(here, OrderKind.Drink, $"drink, meet #{pid}", targetItemId: -1)); });

    private RouteStep GiftStep(string name, int pid, int item, int town, Func<bool>? skip = null)
        => new(name, () => TalkMark(pid) >= 2 || (skip?.Invoke() ?? false), _ => town,
            (here, o) => { if (here == town) o.Add(NewOrder(here, OrderKind.Drink, $"gift #{item} to #{pid}", targetItemId: item)); },
            Ready: () => OwnsItem(item) && TalkMark(pid) >= 1);

    /// <summary>Region influence at least minAbs and first by a margin, bought with dice-aligned treats at one town.</summary>
    private RouteStep TreatFirstStep(string name, int region, int minAbs, int town, Func<bool>? skip = null)
    {
        int Target() => Math.Max(minAbs, BestRival(region, out _) + 60);
        bool reached = false;
        // with all seven proofs the regional firsts are no longer needed (a lost India first pulled the fleet back 60 days before the ending)
        return new(name, () => (skip?.Invoke() ?? false) || AllProofs() || (reached |= Influence(region) >= Target() && IsFirst(region))
                && (IsFirst(region) || _bs.CurrentTown == Uw4Constants.NO_TOWN || TownQueries.RegionOf(W, _bs.CurrentTown) != region), _ => town,
            (here, o) =>
            {
                if (here != town) return;
                int target = Target();
                Note($"[TREAT] d{_bs.ElapsedDays} {_bs.TownName(here)} region {region} inf {Influence(region)} -> {target} gold {_bs.Gold:N0} treats {_port.TreatCount} hits {_port.TreatHits}");
                _port.TreatOffset = TreatOffsetEnv;
                bool plaza = FacilityOpenAt(here, FPlaza);
                for (int k = 0; k < Math.Max(1, target - Influence(region) + 2); k++)
                {
                    if (plaza) o.Add(NewOrder(here, OrderKind.PlazaBurn, "plaza: line up the treat roll"));
                    o.Add(NewOrder(here, OrderKind.TreatFarm, $"treat to {target}", maxGold: target, reserveGold: 20_000));
                }
            }, Live: true); // re-checked until its events are played: a rival can overtake us meanwhile
    }

    private bool FacilityOpenAt(int town, int f)
        => town < W.Towns.Length && (W.Towns[town].FacilityBitmask & (1u << f)) != 0 && ((W.Towns[town].TownFlags & 4) == 0 || f is 3 or 6 or 7);

    private List<RouteStep> BuildRouteB()
    {
        foreach (int k in new[] { 93, 90, 91, 21 }) _port.KeepCids.Add(k); // armour, muskets, cannons, shark fin (story deliveries)
        var r = new List<RouteStep>();
        // ── segment 0: Hangzhou, day 0 ──
        r.Add(FarmStep());
        if (EnvInt("HM_TEST_GOODS", 0) == 1) r.Add(GoodsStep("泉州買茶 2（測試）", 32, 2, new[] { 55 }));
        r.Add(TreatFirstStep("請全場到東亞第一", 5, TreatEa > 0 ? TreatEa : 1500, Hangzhou, () => OwnsItem(186) || OwnsItem(153)));
        r.Add(new("寄停戰信給來島", () => !AtWar(17) || OwnsItem(186) || _truceDayB >= 0 && _bs.ElapsedDays - _truceDayB < 16, _ => Hangzhou,
            (here, o) =>
            {
                if (here != Hangzhou) return;
                _truceDayB = _bs.ElapsedDays;
                if (R.Crew.FindFlagshipRolePerson(1) != (int)W.ProtagonistId)
                {
                    _port.HeroRoomType = 6;
                    o.Add(NewOrder(here, OrderKind.ApplyDeck, "Huamei to the aide's cabin (letters)"));
                }
                Note($"[TRUCE-B] d{_bs.ElapsedDays} EA {Influence(5)} vs #17 {W.Forces[17].SeaAreaInfluence.Sum(x => (int)x)}");
                o.Add(NewOrder(here, OrderKind.SendTruce, "truce to Kurushima", targetItemId: 17));
            }));
        r.Add(FastShipStep());
        r.Add(BuyStep("京城公會買黑琉璃碗 #142", 142, Kyoto, () => TalkMark(226) >= 2));
        r.Add(new("E108 杭州公會拿 #186", () => OwnsItem(186) || OwnsItem(160) || OwnsItem(153), _ => Hangzhou, Enter(Hangzhou, FGuild), Ready: () => !AtWar(17)));
        // ── segment 1: East Asia front half ──
        if (RouteBStop > 1)
        {
            r.Add(new("E141 南洋廣場", () => Played(141), here => Nearest(here, 81, 49, 47, 48),
                (here, o) => { if (here is 81 or 49 or 47 or 48) o.Add(NewOrder(here, OrderKind.EnterFacility, "E141 plaza", facilityId: FPlaza)); }));
            // early house removal (advisor BB): Kuhn is met at Manila (E36); his ports still have free share and his treasury is ~100k
            if (EarlyHouses.Contains(16)) r.AddRange(HouseBlock(16, Malacca, 4, slander: false));
            r.Add(MeetStep("大阪酒館認識櫻子", 231, Osaka, () => Played(278)));
            r.Add(EvStep("E278 大阪酒館", 278, Osaka, FTavern, () => Played(141)));
            r.Add(EvStep("E279 澳門酒館", 279, Macau, FTavern));
            r.Add(EvStep("E280 澳門碼頭", 280, Macau, FDock));
            r.Add(EvStep("E281 澳門總督府", 281, Macau, FGov));
            r.Add(EvStep("E282 大阪酒館", 282, Osaka, FTavern, () => Played(281)));
        }
        // ── segment 2: India (Calicut, Basra) ──
        if (RouteBStop > 2)
        {
            r.Add(BuyStep("卡利亥特公會買遺跡地圖 #171", 171, Calicut, () => Played(277) || Flag(34)));
            if (EnvInt("HM_CALICUT_26", 1) == 1) r.Add(FastShipStepAt(Calicut, 26, () => ShipIds().Any(i => W.Ships[i].ShipTypeId == 26 && W.Ships[i].SailorCount >= R.Ships.RequiredCrew(W.Ships[i]))));
            r.Add(EvStep("E134 卡利亥特廣場收塞維", 134, Calicut, FPlaza));
            r.Add(MeetStep("卡利亥特酒館認識委奈治爾", 226, Calicut, () => OwnsItem(177)));
            r.Add(GiftStep("卡利亥特酒館送黑琉璃碗", 226, 142, Calicut, () => OwnsItem(177)));
            r.Add(TreatFirstStep("請全場到印度第一", 3, 1100, Calicut, () => Played(274) && OwnsItem(177)));
            r.Add(EvStep("E116 卡利亥特酒館拿 #177", 116, Calicut, FTavern, () => TalkMark(226) >= 2 && IsFirst(3)));
            r.Add(EvStep("E129 巴斯拉酒館收阿爾", 129, Basra, FTavern));
            r.Add(EvStep("E274 巴斯拉造船廠", 274, Basra, FYard, () => Influence(3) >= 1000));
        }
        if (RouteBStop > 3) r.AddRange(SegWest());
        if (RouteBStop > 4) r.AddRange(SegReturn());
        return r;
    }

    private readonly Dictionary<int, long> _warSentDay = new();
    private bool WarPending(int force) => _warSentDay.TryGetValue(force, out long d) && _bs.ElapsedDays - d < 16;
    /// <summary>Send the declaration from the first guild of the region; it settles 8-12 days later, the route goes on meanwhile.</summary>
    private RouteStep WarStep(int force, int town) => new($"對 #{force} 宣戰", () => AtWar(force) || Gone(force) || WarPending(force) || _houseSqueezed.Contains(force),
        here => FacilityOpenAt(here, FGuild) && TownQueries.RegionOf(W, here) == TownQueries.RegionOf(W, town) ? here
            : Nearest(here, RegionTownsB(TownQueries.RegionOf(W, town)).Where(t => FacilityOpenAt(t, FGuild)).DefaultIfEmpty(town).ToArray()),
        (here, o) =>
        {
            if (!FacilityOpenAt(here, FGuild) || TownQueries.RegionOf(W, here) != TownQueries.RegionOf(W, town)) return;
            _warSentDay[force] = _bs.ElapsedDays;
            if (R.Crew.FindFlagshipRolePerson(1) != (int)W.ProtagonistId)
            {
                _port.HeroRoomType = 6;
                o.Add(NewOrder(here, OrderKind.ApplyDeck, "Huamei to the aide's cabin (letters)"));
            }
            o.Add(NewOrder(here, OrderKind.SendDeclareWar, $"declare war on #{force}", targetItemId: force));
        }, Ready: () => !OpenBlocked(force) && (FootholdsOk(force) || !CanSlander()));

    private int Unoccupied(int t) => 100 - W.Towns[t].ForceShares.Where(x => x.ForceId != Uw4Constants.NO_FORCE).Sum(x => (int)x.SharePercent);
    private readonly Dictionary<int, int[]> _houseTowns = new();
    private int[] HouseTownsB(int force)
    {
        var now = ForceTowns(force);
        if (!_houseTowns.TryGetValue(force, out var seen)) seen = Array.Empty<int>();
        return _houseTowns[force] = seen.Union(now).ToArray();
    }
    /// <summary>A port of the house is finished when the house is at its floor there and no free share is left for it to buy back.</summary>
    private bool HousePortDone(int force, int t, bool capital = true) => !capital && W.Forces[force].CapitalTownId == t || ShareOf(t, force) <= SqueezeFloor(force, t) && (Unoccupied(t) <= 0 || ShareOf(t, force) == 0 && R.Town.GetPlayerShare(t) <= 0 && Unoccupied(t) <= 0);

    /// <summary>B: war-squeeze every port of a house to its floor and fill the freed room ourselves, so it cannot buy back.</summary>
    private RouteStep SqueezeB(int force, bool capital = true) => new($"擠股清除 #{force}{(capital ? "" : "（外港）")}", () => Gone(force) || HouseTownsB(force).All(t => HousePortDone(force, t, capital)),
        here =>
        {
            if (!AtWar(force))
            {
                // wait for the war at the thinnest foothold: it is squeezed first, before the house buys it back
                var weak = HouseTownsB(force).Where(t => R.Town.GetPlayerShare(t) is > 0 and < 15 && ShareOf(t, force) > 30).ToArray();
                if (weak.Length > 0) return weak.Contains(here) ? here : weak.OrderBy(t => _planner.Days(here, t)).First();
                if (!HouseTownsB(force).Contains(here)) return Nearest(here, HouseTownsB(force).Where(t => FacilityOpenAt(t, FGuild)).DefaultIfEmpty(Sofala).ToArray());
                return here;
            }
            var todo = HouseTownsB(force).Where(t => !HousePortDone(force, t, capital) && !FullyHeld(t)).ToArray();
            if (todo.Length == 0)
            {
                // only fully held ports left: slander them from the nearest tavern of the region
                var held = HouseTownsB(force).Where(t => !HousePortDone(force, t, capital)).ToArray();
                if (held.Length == 0 || !CanSlander()) return -1;
                return held.Contains(here) ? here : held.OrderBy(t => _planner.Days(here, t)).First();
            }
            // biggest remaining work first (20 points a day in port), small leftovers in one sweep at the end
            int Work(int t) => Math.Max(0, ShareOf(t, force) - SqueezeFloor(force, t)) + Unoccupied(t);
            // at war the house buys back a few points a month: a foothold under 15% can vanish, and a 100% house port then fires on us
            var thin = todo.Where(t => R.Town.GetPlayerShare(t) is > 0 and < 15 && ShareOf(t, force) > 30).ToArray();
            if (AtWar(force) && thin.Length > 0) return thin.OrderBy(t => t == here ? 0 : _planner.Days(here, t)).First();
            var pool = todo.Any(t => Work(t) > 12) ? todo.Where(t => Work(t) > 12).ToArray() : todo;
            return pool.OrderByDescending(t => Work(t) - 10 * (t == here ? 0 : _planner.Days(here, t))).First();
        },
        (here, o) =>
        {
            _port.KeepWar ??= f => f is 4 or 12 or 16 or 19 && !Gone(f) && !_houseSqueezed.Contains(f);
            var thinB = HouseTownsB(force).Where(t => R.Town.GetPlayerShare(t) is > 0 and < 15 && ShareOf(t, force) > 30).ToArray();
            if (thinB.Length > 0 && !thinB.Contains(here) && !HousePortWorkHere(force, here)) return; // sail to the thin foothold first
            if (CrewShort(here, o)) return; // recruiting passes days: do it while the war letter settles
            if (!AtWar(force))
            {
                o.Add(NewOrder(here, OrderKind.RestAtInn, $"wait for the war on #{force}"));
                return;
            }
            // slander targets: 100% ports elsewhere, and (advisor BB) the capital once it sits at its floor (= active fleets): a letter
            // landing then takes it under the floor, and with every other port at 0 the house dissolves
            var heldElse = HouseTownsB(force).Where(t => t != here && ShareOf(t, force) > 0 && TownQueries.RegionOf(W, t) == TownQueries.RegionOf(W, here)
                && (FullyHeld(t) || t == CapitalOf(force) && ShareOf(t, force) <= SqueezeFloor(force, t) + 2)).ToArray();
            bool sideLetter = heldElse.Length > 0 && CanSlander() && R.Crew.FindFlagshipRolePerson(2) == (int)W.ProtagonistId && SlanderAct(force, here, heldElse, o, noWait: true);
            if (!HouseTownsB(force).Contains(here) || HousePortDone(force, here, capital)) return;
            if (sideLetter && FullyHeld(here)) return;
            Note($"[SQZB] d{_bs.ElapsedDays} {_bs.TownName(here)} | {SqueezeState(force)} free {Unoccupied(here)}");
            if (FullyHeld(here))
            {
                // no room to contract: slander from the tavern to open a gap first
                var blocked = HouseTownsB(force).Where(t => FullyHeld(t) && ShareOf(t, force) > 0 && TownQueries.RegionOf(W, t) == TownQueries.RegionOf(W, here)).OrderBy(t => t == here ? 0 : 1).ToArray();
                if (CanSlander()) SlanderAct(force, here, blocked, o);
                return;
            }
            if (R.Town.GetPlayerShare(here) <= 0)
            {
                o.Add(NewOrder(here, OrderKind.ContractTown, $"squeeze open {_bs.TownName(here)}", maxBags: 100, reserveGold: 50_000));
                return;
            }
            int need = Math.Max(0, ShareOf(here, force) - SqueezeFloor(force, here)) + Unoccupied(here);
            // commercial investment only: it stops when no share room is left. A military investment always runs its 5 rounds
            // (5 days) even at 100% share — that was ~10 wasted days per port.
            o.Add(NewOrder(here, OrderKind.InvestEco, $"squeeze F{force}", maxBags: Math.Max(20, need + 20), reserveGold: 50_000));
        }, Live: true);

    private readonly Dictionary<int, long> _houseTruceDay = new();
    private readonly Dictionary<int, List<long>> _goodwillDays = new();
    private int FriendTo(int force) => Uw4.Core.Rules.SchemeRules.Friendship(W, force, PF);
    private static readonly int GoodwillTarget = EnvInt("HM_GOODWILL", 45);
    /// <summary>After the truce: a frozen house loses friendship with us every month (it can buy nothing) and declares war under 20,
    /// then buys its shares back. Goodwill letters (+2..4 each, settle in 8-12 days) from a guild of its region lift it first.</summary>
    private RouteStep GoodwillStep(int force, int town) => new($"親善信給 #{force}（防它再宣戰）",
        () => Gone(force) || AtWar(force) || FriendTo(force) + 3 * PendingGoodwill(force) >= GoodwillTarget,
        here => FacilityOpenAt(here, FGuild) && TownQueries.RegionOf(W, here) == TownQueries.RegionOf(W, town) ? here
            : Nearest(here, RegionTownsB(TownQueries.RegionOf(W, town)).Where(t => FacilityOpenAt(t, FGuild)).DefaultIfEmpty(town).ToArray()),
        (here, o) =>
        {
            if (!FacilityOpenAt(here, FGuild) || TownQueries.RegionOf(W, here) != TownQueries.RegionOf(W, town)) return;
            int need = (GoodwillTarget - FriendTo(force) - 3 * PendingGoodwill(force) + 2) / 3;
            Note($"[GOODWILL] d{_bs.ElapsedDays} #{force} friendship {FriendTo(force)} pending {PendingGoodwill(force)} send {Math.Clamp(need, 1, 5)}");
            if (!_goodwillDays.ContainsKey(force)) _goodwillDays[force] = new();
            for (int k = 0; k < Math.Clamp(need, 1, 5); k++)
            {
                _goodwillDays[force].Add(_bs.ElapsedDays);
                o.Add(NewOrder(here, OrderKind.SendGoodwill, $"goodwill to #{force} ({k + 1})", targetItemId: force));
            }
        }, Ready: () => !Gone(force) && !AtWar(force) && _houseSqueezed.Contains(force));
    private int PendingGoodwill(int force) => _goodwillDays.TryGetValue(force, out var l) ? l.Count(d => _bs.ElapsedDays - d <= 12) : 0;
    private readonly Dictionary<int, int> _houseTruceN = new();
    /// <summary>After the squeeze: truce at once, so the house cannot squeeze our shares back.</summary>
    private RouteStep HouseTruceStep(int force, int town) => new($"寄停戰信給 #{force}（等生效）", () => !AtWar(force) || Gone(force),
        // the nearest guild of the house's region (a fixed town cost 17 days from Manado)
        here => FacilityOpenAt(here, FGuild) && TownQueries.RegionOf(W, here) == TownQueries.RegionOf(W, town) ? here
            : Nearest(here, RegionTownsB(TownQueries.RegionOf(W, town)).Where(t => FacilityOpenAt(t, FGuild)).DefaultIfEmpty(town).ToArray()),
        (here, o) =>
        {
            if (!FacilityOpenAt(here, FGuild)) return;
            // a letter settles 8-12 days later and may fail: send one a day (up to 6) instead of one per 14 days
            if (_houseTruceDay.TryGetValue(force, out long d0) && (_bs.ElapsedDays - d0 < 1 || _houseTruceN.GetValueOrDefault(force) >= 6 && _bs.ElapsedDays - d0 < 14))
            {
                o.Add(NewOrder(here, OrderKind.RestAtInn, $"wait for the truce with #{force}"));
                return;
            }
            if (_houseTruceDay.TryGetValue(force, out long d1) && _bs.ElapsedDays - d1 >= 14) _houseTruceN[force] = 0;
            _houseTruceN[force] = _houseTruceN.GetValueOrDefault(force) + 3;
            _houseTruceDay[force] = _bs.ElapsedDays;
            if (R.Crew.FindFlagshipRolePerson(1) != (int)W.ProtagonistId)
            {
                _port.HeroRoomType = 6;
                o.Add(NewOrder(here, OrderKind.ApplyDeck, "Huamei to the aide's cabin (letters)"));
            }
            Note($"[TRUCE-H] d{_bs.ElapsedDays} #{force} me {W.Forces[W.PlayerForceId].SeaAreaInfluence.Sum(x => (int)x)} vs {W.Forces[force].SeaAreaInfluence.Sum(x => (int)x)}");
            for (int k = 0; k < 3; k++) o.Add(NewOrder(here, OrderKind.SendTruce, $"truce to #{force} ({k + 1})", targetItemId: force));
        }, Ready: () => !Gone(force) && AtWar(force) && _houseSqueezed.Contains(force));

    /// <summary>The whole house-removal block: war, squeeze to the floor, truce; slander the capital remnant later.</summary>
    private static readonly HashSet<int> EarlyHouses = (Environment.GetEnvironmentVariable("HM_EARLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
    private static readonly bool SkipHouse = EnvInt("HM_SKIP_HOUSE", 0) == 1; // test switch: measure the rest of the route
    private IEnumerable<RouteStep> HouseBlock(int force, int town, int region, bool slander = true)
    {
        if (SkipHouse) yield break;
        yield return new($"probe #{force}", () =>
        {
            Note($"[HPROBE] d{_bs.ElapsedDays} #{force} gone {Gone(force)} war {AtWar(force)} hann {HasHannibal()} own {OwnsItem(111)} wear {_port.Wears((int)W.ProtagonistId, 111)} t26 {ShipIds().Any(i => W.Ships[i].ShipTypeId == 26)} ships [{string.Join(",", ShipIds().Select(i => W.Ships[i].ShipTypeId))}] full [{string.Join(",", HouseTownsB(force).Select(t => $"T{t}:{ShareOf(t, force)}/{FullyHeld(t)}"))}] sq {_houseSqueezed.Contains(force)} i111 flags {W.Items[111].Flags} home {W.Items[111].HomeTownId} heroEq [{string.Join(",", W.Persons[(int)W.ProtagonistId].EquippedItems)}] pid {W.ProtagonistId}");
            return true;
        }, _ => -1);
        yield return FlagTypeStep(26, () => !Gone(force) && !_houseSqueezed.Contains(force) && HasHannibal() && HouseTownsB(force).Any(FullyHeld)) with { Name = $"旗艦換 26 型（壞話開缺口 #{force}）" };
        yield return OpenStep(force);
        yield return WarStep(force, town);
        var sq = SqueezeB(force) with { Ready = () => WarPending(force) || AtWar(force) && HouseTownsB(force).Any(t => !HousePortDone(force, t) && (!FullyHeld(t) || CanSlander())), Done = () => Gone(force) || _houseSqueezed.Contains(force) || (HouseTownsB(force).All(t => HousePortDone(force, t)) || Frozen(force)) && _houseSqueezed.Add(force) };
        yield return sq;
        // a squeeze that can go no further (no staff room, the rest held by others) must not leave the war running behind us
        // Done only after the squeeze: checked ahead of time (earlier steps not ready) "not at war" would mark them done for good
        yield return HouseTruceStep(force, town) with { Done = () => Gone(force) || !AtWar(force) && _houseSqueezed.Contains(force), Ready = () => !Gone(force) && AtWar(force) && (_houseSqueezed.Contains(force) || !sq.Done() && !sq.Ready!() && Note2($"[SQZ-STUCK] d{_bs.ElapsedDays} #{force}") && _houseSqueezed.Add(force)) };
        var gw = GoodwillStep(force, town);
        yield return gw with { Done = () => Gone(force) || _houseSqueezed.Contains(force) && gw.Done() };
        if (!slander) yield break;
        yield return FlagTypeStep(26, () => !Gone(force) && _houseSqueezed.Contains(force) && HasHannibal());
        yield return SlanderStep(force, region);
    }
    private readonly HashSet<int> _houseSqueezed = new();
    /// <summary>Crippled enough to freeze with a truce: no free share left anywhere (at peace it can only buy free share), small
    /// leftovers, low treasury. The last few points go later with a slander or a won battle nearby.</summary>
    private bool Frozen(int force) => AtWar(force) && (!CanSlander() || EnvInt("HM_FREEZE_ALL", 0) == 1)
        && HouseTownsB(force).All(t => Unoccupied(t) <= 3 && (ShareOf(t, force) <= (t == CapitalOf(force) ? Math.Max(SqueezeFloor(force, t), 8) : 20)
            // HM_FREEZE_ALL: an outer port we hold nothing in and with no free share cannot be squeezed; a later slander takes it
            || EnvInt("HM_FREEZE_ALL", 0) == 1 && t != CapitalOf(force) && R.Town.GetPlayerShare(t) <= 0 && Unoccupied(t) <= 0))
        && Note2($"[FROZEN] d{_bs.ElapsedDays} #{force} treasury {W.Forces[force].TreasuryGold:N0} " + string.Join(" ", HouseTownsB(force).Select(t => $"T{t}:{ShareOf(t, force)}")));
    private bool Note2(string s) { Note(s); return true; }

    /// <summary>Fleet speed is the flagship's: for long search legs lead with the best-sailed ship (the staff ship is slow).</summary>
    private int SailSum(int sid) { var p = R.Ships.SailPower(W.Ships[sid]); return p.Front + p.Main + p.Mizzen + p.Lateen; }
    private int FastestShip() => ShipIds().OrderByDescending(SailSum).FirstOrDefault(-1);
    private readonly HashSet<string> _fastFlagDone = new();
    /// <summary>Best cannon on every ship at the nearest yard whose military development allows it (heavy cannon 5000, rapid 7000):
    /// the E105 shark (hull 500) got away at 119 after 2,800 steps with the stock guns.</summary>
    private RouteStep CannonStep(string name, Func<bool> ready) => new(name,
        () => _cannonGiveUp,
        here => FacilityOpenAt(here, FYard) ? here : Enumerable.Range(0, 97).Where(t => TownQueries.IsActive(W, t) && FacilityOpenAt(t, FYard))
            .OrderBy(t => _planner.Days(here, t)).DefaultIfEmpty(-1).First(),
        (here, o) =>
        {
            if (!FacilityOpenAt(here, FYard)) return;
            if (++_cannonTries > 2) { _cannonGiveUp = true; return; }
            int mil = W.Towns[here].MilitaryDev, best = mil >= 7000 ? 5 : mil >= 5000 ? 4 : mil >= 3500 ? 3 : mil >= 2000 ? 2 : 1;
            Note($"[CANNON] d{_bs.ElapsedDays} {_bs.TownName(here)} mil {mil} -> #{best} ships [{string.Join(",", ShipIds().Select(i => $"{i}:t{W.Ships[i].ShipTypeId}c{W.Ships[i].CannonId}g{W.Ships[i].RoomTypes.Count(r => r == 8)}"))}]");
            foreach (int sid in ShipIds())
            {
                byte[] rooms = (byte[])W.Ships[sid].RoomTypes.Clone();
                // the warships turn 6 supply rooms into gun rooms (cannons fire only from gun rooms)
                if (W.Ships[sid].ShipTypeId == WarType)
                    for (int k = 0, n = 0; k < rooms.Length && n < 6; k++) if (rooms[k] == 9) { rooms[k] = 8; n++; }
                bool cab = !rooms.SequenceEqual(W.Ships[sid].RoomTypes), gun = W.Ships[sid].CannonId < best;
                if (cab || gun) o.Add(NewOrder(here, OrderKind.RemodelShip, $"guns for the shark #{sid}", targetShipId: sid,
                    desiredCabins: cab ? rooms : null, desiredCannonId: gun ? best : null));
            }
            // the monster battle ends when it gets away from our flagship: a gunned warship leads (the type-26 staff ship hung back at ~190 px)
            int lead = ShipIds().Where(i => W.Ships[i].ShipTypeId == WarType).OrderByDescending(i => W.Ships[i].RoomTypes.Count(r => r == 8)).DefaultIfEmpty(-1).First();
            if (lead >= 0 && lead != FlagshipId()) o.Add(NewOrder(here, OrderKind.AppointCaptain, $"flagship (shark) #{lead}", targetShipId: lead));

            _cannonGiveUp = true;
        }, Ready: ready);
    /// <summary>The baby shark needs Sevy (25) and Al (20) in the fleet (a captain, or in a flagship cabin): a flagship swap remaps the
    /// cabins and can leave one ashore (beam run: Al off the fleet, ten E105 wins without the cub). Make the missing ones captains.</summary>
    private readonly HashSet<int> _sharkDeckTries = new();
    private void SharkCrew(int here, List<PortOrder> o)
    {
        if (Played(105)) return;
        _port.MustBeAboard = new[] { 25, 20 };
        if (new[] { 25, 20 }.All(R.Crew.IsPlayerFleetMember) || !_sharkDeckTries.Add((int)_bs.ElapsedDays)) return;
        Note($"[SHARKCREW] d{_bs.ElapsedDays} aboard {R.Crew.IsPlayerFleetMember(25)}/{R.Crew.IsPlayerFleetMember(20)} -> deck");
        o.Add(NewOrder(here, OrderKind.ApplyDeck, "Sevy and Al aboard (shark)"));
    }
    private bool AllProofs() => new[] { 148, 149, 150, 151, 152, 153, 154 }.All(OwnsItem);
    private int _osakaRefitTries;
    private bool _cannonGiveUp;
    private int _cannonTries;

    private RouteStep FastFlagStep(string tag, Func<bool> ready) => new($"旗艦換最快船（{tag}）",
        () => _fastFlagDone.Contains(tag) || FlagshipId() is int f && f >= 0 && SailSum(f) >= SailSum(FastestShip()) * 0.95,
        here => FacilityOpenAt(here, FYard) ? here : Enumerable.Range(0, 97).Where(t => TownQueries.IsActive(W, t) && FacilityOpenAt(t, FYard) && _planner.Days(here, t) <= 8)
            .OrderBy(t => _planner.Days(here, t)).DefaultIfEmpty(-1).First(),
        (here, o) =>
        {
            int id = FastestShip();
            Note($"[FASTFLAG] d{_bs.ElapsedDays} {tag} at {_bs.TownName(here)} flag #{FlagshipId()} sail {SailSum(FlagshipId())} -> #{id} sail {(id >= 0 ? SailSum(id) : 0)}");
            if (!FacilityOpenAt(here, FYard) || id < 0) { _fastFlagDone.Add(tag); return; }
            if (!_fastFlagTries.Add((tag, (int)_bs.ElapsedDays))) { _fastFlagDone.Add(tag); return; }
            o.Add(NewOrder(here, OrderKind.AppointCaptain, $"flagship (fastest) #{id}", targetShipId: id));
        }, Ready: ready);
    private readonly HashSet<(string, int)> _fastFlagTries = new();

    private int FlagshipId() => _bs.PlayerFleet.ShipInstanceIds[0] is byte f && f != Uw4Constants.NO_SHIP ? f : -1;
    private bool FlagHasStaffRoom() => FlagshipId() is int f && f >= 0 && W.Ships[f].RoomTypes.Contains((byte)19);
    private int HeroScheme() => R.Ability.GetPersonStat((int)W.ProtagonistId, 8, 19, 0);

    /// <summary>Make the ship of this type the flagship (appoint Huamei its captain at a shipyard).</summary>
    private RouteStep FlagTypeStep(int type, Func<bool>? ready = null) => new($"旗艦換成 {type} 型", () => FlagshipId() is int f && f >= 0 && W.Ships[f].ShipTypeId == type,
        here => FacilityOpenAt(here, FYard) ? here : Nearest(here, Enumerable.Range(0, 97).Where(t => TownQueries.IsActive(W, t) && FacilityOpenAt(t, FYard)).ToArray()),
        (here, o) =>
        {
            int id = ShipIds().FirstOrDefault(i => W.Ships[i].ShipTypeId == type, -1);
            if (id >= 0 && FacilityOpenAt(here, FYard)) o.Add(NewOrder(here, OrderKind.AppointCaptain, $"flagship #{id} (type {type})", targetShipId: id));
        }, Ready: () => (ready?.Invoke() ?? true) && ShipIds().Any(i => W.Ships[i].ShipTypeId == type));

    private readonly List<long> _slanderDays = new();
    private int _slanderSeen, _slanderNoMenuSeen;

    /// <summary>Slander letters from a tavern in the house's region until it has no share left anywhere (it dissolves).</summary>
    private RouteStep SlanderStep(int force, int region) => new($"壞話清除 #{force}", () => Gone(force),
        here =>
        {
            // sit at the house's biggest port: what a slander frees there is bought by us at once, or the house buys it back
            int top = SlanderTop(force);
            if (top >= 0) return top;
            if (TownQueries.RegionOf(W, here) == region && FacilityOpenAt(here, FTavern)) return here;
            int cap = W.Forces[force].CapitalTownId;
            return cap < 97 && FacilityOpenAt(cap, FTavern) ? cap : Nearest(here, RegionTownsB(region).Where(t => FacilityOpenAt(t, FTavern)).ToArray());
        },
        (here, o) =>
        {
            int top = SlanderTop(force);
            if (top >= 0 && top != here && ShareOf(here, force) == 0) return; // sail there first
            if (ShareOf(here, force) > 0 && (AtWar(force) || Unoccupied(here) > 0))
            {
                bool have = R.Town.GetPlayerShare(here) > 0; // at war an investment takes share from the house itself
                Note($"[FILL] d{_bs.ElapsedDays} {_bs.TownName(here)} #{force} {ShareOf(here, force)} free {Unoccupied(here)} me {R.Town.GetPlayerShare(here)}");
                o.Add(NewOrder(here, have ? OrderKind.InvestEco : OrderKind.ContractTown, $"fill freed share {_bs.TownName(here)}", maxBags: 100, reserveGold: 50_000));
            }
            if (TownQueries.RegionOf(W, here) != region || !FacilityOpenAt(here, FTavern)) return;
            var mine = ForceTowns(force).Where(t => TownQueries.RegionOf(W, t) == region).OrderByDescending(t => ShareOf(t, force)).ToArray();
            SlanderAct(force, here, mine, o);
        }, Ready: () => !Gone(force) && CanSlander(), Live: true);

    /// <summary>The house port to sit at while clearing it: at war its biggest share (investing takes from the house), at peace its biggest share + free room.</summary>
    private bool HousePortWorkHere(int force, int here) => false;
    private int SlanderTop(int force) => ForceTowns(force).Where(t => ShareOf(t, force) > 0 && (AtWar(force) || Unoccupied(t) > 0 || FacilityOpenAt(t, FTavern)))
        .OrderByDescending(t => ShareOf(t, force) + (AtWar(force) ? 0 : Unoccupied(t))).DefaultIfEmpty(-1).First();
    private int _crewDay = -1;
    private bool _houseWarSeen;
    /// <summary>Out of the house wars: dismiss sailors beyond 1.15x required, or the supply range collapses.</summary>
    private void TrimCrewB(int here, List<PortOrder> o)
    {
        // keep a war crew only while a house step is running; houses re-declare war on their own, and a war crew on 12 supply
        // rooms cannot cross open water (Cape Verde loop, 12 turn-backs)
        string cur = Cur?.Name ?? "";
        bool war = (cur.Contains("擠股") || cur.Contains("宣戰") || cur.Contains("壞話") || cur.Contains("戰艦")) && new[] { 4, 12, 16, 19 }.Any(f => !Gone(f) && (AtWar(f) || WarPending(f)));
        if (war || !_houseWarSeen) return; // only after a house war filled the ships
        _ui.FullCrew = false;
        int have = _bs.PlayerShips.Sum(x => (int)x.SailorCount), req = _bs.PlayerShips.Sum(x => R.Ships.RequiredCrew(x));
        if (have * 100 <= req * 130) return;
        Note($"[TRIM] d{_bs.ElapsedDays} {_bs.TownName(here)} sailors {have} req {req} → trim");
        o.Add(NewOrder(here, OrderKind.CrewAlloc, "trim crew (peace)"));
    }
    /// <summary>House wars: fill every ship to its crew capacity (recruiting costs gold, not days).</summary>
    private bool CrewShort(int here, List<PortOrder> o)
    {
        int have = _bs.PlayerShips.Sum(x => (int)x.SailorCount), cap = _bs.PlayerShips.Sum(x => R.Ships.MaxCrewCapacity(x));
        _ui.FullCrew = true; // keep every recruit (the alloc window otherwise trims to 1.15x required)
        _houseWarSeen = true;
        // a war crew must still sail 18 days on full supply rooms (758 sailors on 12 rooms starved on every leg of the #12 squeeze)
        int req = Math.Max(1, _bs.PlayerShips.Sum(x => R.Ships.RequiredCrew(x)));
        int target = Math.Max(req * 115 / 100, Math.Min(cap * 95 / 100, R.Pier.SupplyCapacity() * 5 / 18));
        if (_crewDay == (int)_bs.ElapsedDays) return false;
        if (have > target * 120 / 100)
        {
            _crewDay = (int)_bs.ElapsedDays;
            Note($"[CREW] d{_bs.ElapsedDays} {_bs.TownName(here)} sailors {have} > supply target {target} (req {req}) → trim");
            o.Add(NewOrder(here, OrderKind.CrewAlloc, "trim war crew to the supply range", crewFactor: Math.Max(1.13, (double)target / req)));
            return false;
        }
        if (have * 100 >= target * 95 || !FacilityOpenAt(here, FTavern)) return false;
        _crewDay = (int)_bs.ElapsedDays;
        Note($"[CREW] d{_bs.ElapsedDays} {_bs.TownName(here)} sailors {have}/{target} (req {req} cap {cap}) power {_nav.War.MyPower():F0}");
        o.Add(NewOrder(here, OrderKind.RecruitSailors, "fill crew (house war)", allowTreatAll: true, crewFactor: Math.Max(1.13, (double)target / req)));
        return true;
    }

    /// <summary>Before the war: slander every port the house holds 100% until there is a gap, then contract it (no war needed).</summary>
    private RouteStep OpenStep(int force) => new($"壞話開缺口＋簽約 #{force}", () => Gone(force) || _houseSqueezed.Contains(force) || AtWar(force) || WarPending(force) ||
        FootholdsOk(force) && !OpenBlocked(force) && HouseTownsB(force).Where(t => !FullyHeld(t)).All(t => ShareOf(t, force) == 0 || R.Town.GetPlayerShare(t) > 0) && HouseTownsB(force).Any(t => R.Town.GetPlayerShare(t) > 0) || FootholdsOk(force) && (!_openNeeded.Contains(force) && !HouseTownsB(force).Any(FullyHeld) || HouseTownsB(force).All(t => ShareOf(t, force) == 0 || R.Town.GetPlayerShare(t) > 0)),
        here =>
        {
            int reg = TownQueries.RegionOf(W, W.Forces[force].CapitalTownId);
            _openNeeded.Add(force);
            var open = HouseTownsB(force).Where(t => ShareOf(t, force) > 0 && R.Town.GetPlayerShare(t) <= 0 && !FullyHeld(t)).ToArray();
            if (open.Length > 0) return Nearest(here, open);
            if (TownQueries.RegionOf(W, here) == reg && FacilityOpenAt(here, FTavern)) return here;
            return Nearest(here, RegionTownsB(reg).Where(t => FacilityOpenAt(t, FTavern)).ToArray());
        },
        (here, o) =>
        {
            if (ShareOf(here, force) > 0 && R.Town.GetPlayerShare(here) <= 0 && !FullyHeld(here))
            {
                o.Add(NewOrder(here, OrderKind.ContractTown, $"contract the gap {_bs.TownName(here)}", maxBags: 100, reserveGold: 50_000));
                return;
            }
            if (HouseTownsB(force).Any(t => t != here && ShareOf(t, force) > 0 && R.Town.GetPlayerShare(t) <= 0 && !FullyHeld(t))) return; // a gap elsewhere: sail and contract it
            if (ShareOf(here, force) > 0 && R.Town.GetPlayerShare(here) > 0 && Unoccupied(here) > 0)
            {
                o.Add(NewOrder(here, OrderKind.InvestEco, $"take the freed share {_bs.TownName(here)}", maxBags: 100, reserveGold: 50_000));
                return;
            }
            OpenDays(force);
            // thin footholds (< 10%) too: a war buys them back within days, and a 100% house port fires on us
            var blocked = HouseTownsB(force).Where(t => FullyHeld(t) && Unoccupied(t) <= 0 && ShareOf(t, force) > 0).Concat(ThinFootholds(force))
                .Distinct().OrderBy(t => t == here ? 0 : 1).ToArray();
            SlanderAct(force, here, blocked, o);
        }, Ready: () => !Gone(force) && CanSlander() && (_openNeeded.Contains(force) || HouseTownsB(force).Any(FullyHeld) || ThinFootholds(force).Any()), Live: true);

    private readonly HashSet<int> _openNeeded = new();
    private readonly Dictionary<int, long> _openStart = new();
    private long OpenDays(int force) { if (!_openStart.ContainsKey(force)) _openStart[force] = _bs.ElapsedDays; return _bs.ElapsedDays - _openStart[force]; }
    private static readonly int OpenLimit = EnvInt("HM_OPEN_DAYS", 45);
    /// <summary>A fully held outer port blocks the war (it would fire on us) until the opening phase has run OpenLimit days.</summary>
    private bool OpenBlocked(int force) => HouseTownsB(force).Any(t => FullyHeld(t) && t != CapitalOf(force))
        && !(_openStart.TryGetValue(force, out long st0) && _bs.ElapsedDays - st0 > OpenLimit);
    private bool FootholdsOk(int force) => !ThinFootholds(force).Any() || _openStart.TryGetValue(force, out long st) && _bs.ElapsedDays - st > OpenLimit;
    private IEnumerable<int> ThinFootholds(int force) => HouseTownsB(force).Where(t => ShareOf(t, force) > 30 && R.Town.GetPlayerShare(t) is > 0 and < 10);
    private readonly List<(long Day, int Town)> _slanderTo = new();
    private bool HouseOpened(int force) => HouseTownsB(force).All(t => ShareOf(t, force) == 0 || R.Town.GetPlayerShare(t) > 0);
    private bool HasHannibal() => OwnsItem(111) || W.GetPerson((int)W.ProtagonistId).EquippedItems.Contains((byte)111);
    private string DebugB() => $"staff {FlagHasStaffRoom()} hann {HasHannibal()} flag {FlagshipId()} t{(FlagshipId() >= 0 ? W.Ships[FlagshipId()].ShipTypeId : -1)} rooms {(FlagshipId() >= 0 ? string.Join(",", W.Ships[FlagshipId()].RoomTypes) : "")} cs {CanSlander()} rdy {_route.Where(r => r.Name.Contains("開缺口＋簽約 #12")).Select(r => $"{r.Ready?.Invoke()}/{r.Done()}").FirstOrDefault()} cap12 {CapitalOf(12)} gone12 {Gone(12)} open {_openNeeded.Contains(12)} fh {string.Join(",", HouseTownsB(12).Select(t => $"{t}:{FullyHeld(t)}"))} todo {string.Join(" | ", _route.Select((r, i) => (r, i)).Where(x => !_sticky.Contains(x.i) && !x.r.Done()).Take(6).Select(x => $"{x.r.Name}:{x.r.Ready?.Invoke()}"))}";
    private bool CanSlander() => FlagHasStaffRoom() && HasHannibal();
    /// <summary>One slander from this tavern at targets[0] (or wait a day when the plan menu is closed / enough letters are pending).</summary>
    private bool SlanderAct(int force, int here, int[] targets, List<PortOrder> o, bool noWait = false)
    {
        if (!FacilityOpenAt(here, FTavern) || targets.Length == 0) return false;
        for (; _slanderSeen < _port.SlanderSent; _slanderSeen++) _slanderDays.Add(_bs.ElapsedDays);
        bool noMenu = _port.SlanderNoMenu > _slanderNoMenuSeen;
        _slanderNoMenuSeen = _port.SlanderNoMenu;
        if (R.Crew.FindFlagshipRolePerson(2) != (int)W.ProtagonistId)
        {
            _port.HeroRoomType = 19;
            o.Add(NewOrder(here, OrderKind.ApplyDeck, "Huamei to the staff room (plans)"));
            return true;
        }
        int left = targets.Sum(t => ShareOf(t, force));
        int pending = _slanderDays.Count(d => _bs.ElapsedDays - d <= 13);
        Note($"[SLANDER] d{_bs.ElapsedDays} {_bs.TownName(here)} #{force} left {left} at [{string.Join(",", targets.Select(t => $"T{t}:{ShareOf(t, force)}"))}] pending {pending} sent {_port.SlanderSent} nomenu {_port.SlanderNoMenu} scheme {HeroScheme()} st {W.GetPerson((int)W.ProtagonistId).State} type {W.GetPerson((int)W.ProtagonistId).PersonType} hp {W.GetPerson((int)W.ProtagonistId).CurrentHp} eq [{string.Join(",", W.GetPerson((int)W.ProtagonistId).EquippedItems)}]");
        if (noMenu || pending >= Math.Min(10, left / 3 + 2))
        {
            if (noWait) return false;
            o.Add(NewOrder(here, OrderKind.RestAtInn, "wait (plan menu / letters settling)"));
            return true;
        }
        int pick = targets.OrderBy(t => _slanderTo.Count(x => x.Town == t && _bs.ElapsedDays - x.Day <= 13)).ThenBy(t => Array.IndexOf(targets, t)).First();
        _slanderTo.Add((_bs.ElapsedDays, pick));
        // scheme >= 200: a bribe moves 1..5 points straight to us (opens a fully held port, no contract needed)
        bool bribe = HeroScheme() >= 200 && R.Town.GetPlayerShare(pick) < 10;
        o.Add(NewOrder(here, OrderKind.Slander, $"{(bribe ? "bribe" : "slander")} #{force} at T{pick}", targetItemId: force, destinationTownId: pick));
        return true;
    }
    private bool FullyHeld(int t) => R.Town.GetPlayerShare(t) <= 0 && (Unoccupied(t) <= 0 || !W.Towns[t].ForceShares.Any(x => x.ForceId == Uw4Constants.NO_FORCE));

    private int CargoRooms() => ShipIds().Sum(i => W.Ships[i].RoomTypes.Count(r => r == 10));
    private int CratesOn(int sid) => W.Ships[sid].CargoSlots.Count(c => c.CommodityId != 106);
    private int CratesAboard() => ShipIds().Sum(CratesOn);
    /// <summary>Before an ocean crossing: every cargo room beyond (crates aboard + spare) becomes a supply room.</summary>
    private RouteStep OceanRefitStep(string name, int town, int spare, Func<bool>? ready = null) => new(name, () => CargoRooms() <= CratesAboard() + spare,
        here => FacilityOpenAt(here, FYard) ? here : town >= 0 ? town
            : Nearest(here, Enumerable.Range(0, 97).Where(t => TownQueries.IsActive(W, t) && FacilityOpenAt(t, FYard)).ToArray()),
        (here, o) =>
        {
            if (!FacilityOpenAt(here, FYard)) return;
            int extra = CargoRooms() - CratesAboard() - spare;
            Note($"[OCEAN] d{_bs.ElapsedDays} {_bs.TownName(here)} cargo rooms {CargoRooms()} crates {CratesAboard()} → convert {extra}");
            foreach (int sid in ShipIds())
            {
                if (extra <= 0) break;
                byte[] cur = W.Ships[sid].RoomTypes, want = (byte[])cur.Clone();
                int emptyHere = W.Ships[sid].RoomTypes.Count(r => r == 10) - CratesOn(sid);
                for (int k = want.Length - 1; k >= 0 && extra > 0 && emptyHere > 0; k--)
                    if (want[k] == 10) { want[k] = 9; extra--; emptyHere--; }
                if (!want.SequenceEqual(cur)) o.Add(NewOrder(here, OrderKind.RemodelShip, $"ocean supply refit #{sid}", targetShipId: sid, desiredCabins: want));
            }
        }, Ready: ready);

    private static readonly int WarShips = EnvInt("HM_WAR_SHIPS", 2), WarType = EnvInt("HM_WAR_TYPE", 6);
    /// <summary>House wars: swap empty weak hulls for warships (fleet speed follows the flagship only).</summary>
    private RouteStep WarFleetStep(int town, int force) => new($"{_bs.TownName(town)}換戰艦（{WarShips} 艘 {WarType} 型，#{force} 戰前）",
        () => Gone(force) || (ShipIds().Count(i => W.Ships[i].ShipTypeId == WarType) >= WarShips || _warFleetGiveUp.Contains(force)) && ShipIds().All(i => W.Ships[i].SailorCount >= R.Ships.RequiredCrew(W.Ships[i])), _ => town,
        (here, o) =>
        {
            if (here != town || !FacilityOpenAt(here, FYard)) return;
            int f = FlagshipId();
            if (_bs.ShipCount >= 5 && ShipIds().Count(i => W.Ships[i].ShipTypeId == WarType) < WarShips && !_warFleetGiveUp.Contains(force))
            {
                int sell = ShipIds().Where(i => i != f && W.Ships[i].ShipTypeId != WarType && CratesOn(i) == 0 && !W.Ships[i].RoomTypes.Contains((byte)19))
                    .OrderBy(i => R.Ships.MaxDurability(W.Ships[i])).DefaultIfEmpty(-1).First();
                Note($"[WARFLEET] d{_bs.ElapsedDays} ships [{string.Join(",", ShipIds().Select(i => $"{i}:t{W.Ships[i].ShipTypeId}/c{CratesOn(i)}"))}] sell #{sell} power {_nav.War.MyPower():F0}");
                if (sell < 0) _warFleetGiveUp.Add(force); // keep what we have, but still crew it below
                else
                {
                    o.Add(NewOrder(here, OrderKind.SellShip, $"sell #{sell} for a warship", targetShipId: sell));
                    return;
                }
            }
            if (ShipIds().Count(i => W.Ships[i].ShipTypeId == WarType) < WarShips && _bs.ShipCount < 5)
            {
                o.Add(NewOrder(here, OrderKind.BuyNewShip, $"buy type {WarType} (escort)", targetShipId: WarType, reserveGold: 200_000));
                return;
            }
            if (FacilityOpenAt(here, FTavern)) o.Add(NewOrder(here, OrderKind.RecruitSailors, "crew the warships", allowTreatAll: true));
        });
    private readonly HashSet<int> _warFleetGiveUp = new();
    /// <summary>After a house war: sell the warships (their crew eats the supply range on long legs).</summary>
    private RouteStep SellWarFleetStep(string name, int[] towns, Func<bool> ready, Func<bool> over) => new(name,
        () => over() || !ShipIds().Any(i => W.Ships[i].ShipTypeId == WarType && i != FlagshipId() && CratesOn(i) == 0),
        here => towns.Contains(here) && FacilityOpenAt(here, FYard) ? here : Nearest(here, towns.Where(t => FacilityOpenAt(t, FYard)).ToArray()),
        (here, o) =>
        {
            if (!FacilityOpenAt(here, FYard)) return;
            int sell = ShipIds().Where(i => W.Ships[i].ShipTypeId == WarType && i != FlagshipId() && CratesOn(i) == 0).DefaultIfEmpty(-1).First();
            if (sell >= 0) o.Add(NewOrder(here, OrderKind.SellShip, $"sell warship #{sell}", targetShipId: sell));
        }, Ready: ready);

    private readonly Dictionary<string, long> _sinceDay = new();
    /// <summary>The day a condition was first seen true (sticky).</summary>
    private long Since(string key, bool cond)
    {
        if (_sinceDay.TryGetValue(key, out long d)) return d;
        if (cond) _sinceDay[key] = _bs.ElapsedDays;
        return cond ? _bs.ElapsedDays : long.MaxValue;
    }
    /// <summary>A supply-village hop on a long leg: done once docked there after the leg started (or the leg is over).</summary>
    private RouteStep RelayStep(string name, int village, Func<bool> start, Func<bool> over) => new(name,
        () => over() || _villageDocked.TryGetValue(village, out long d) && d >= Since(name, start()), _ => -1,
        SeaPoint: () => VillagePoint(village), Village: village, Ready: () => start() && Since(name, true) >= 0);

    /// <summary>Long peaceful leg: crew rooms (7) and cannon rooms (8) become supply rooms too (cannon rooms also need 20 sailors each).</summary>
    private RouteStep LongLegRefitStep(string name, int[] towns, Func<bool> ready, Func<bool> over) => new(name,
        () => over() || ShipIds().All(i => !W.Ships[i].RoomTypes.Any(r => r is 7 or 8)) || _longRefitTried >= 3,
        here => towns.Contains(here) && FacilityOpenAt(here, FYard) ? here : Nearest(here, towns.Where(t => FacilityOpenAt(t, FYard)).ToArray()),
        (here, o) =>
        {
            if (!FacilityOpenAt(here, FYard)) return;
            _longRefitTried++;
            foreach (int sid in ShipIds())
            {
                byte[] cur = W.Ships[sid].RoomTypes, want = (byte[])cur.Clone();
                for (int k = 0; k < want.Length; k++) if (want[k] is 7 or 8) want[k] = 9;
                if (!want.SequenceEqual(cur)) o.Add(NewOrder(here, OrderKind.RemodelShip, $"long-leg supply refit #{sid}", targetShipId: sid, desiredCabins: want));
            }
            Note($"[LONGREFIT] d{_bs.ElapsedDays} {_bs.TownName(here)} orders {o.Count}");
        }, Ready: ready);
    private int _longRefitTried, _ghostTries;

    private int CapitalOf(int force) => (int)W.Forces[force].CapitalTownId;

    // a squeezed capital can drop to NO_TOWN for a while and come back: gone only when no share is left anywhere
    private bool Gone(int force) => W.Forces[force].CapitalTownId == Uw4Constants.NO_TOWN && ForceTowns(force).Length == 0 || W.Forces[force].OverlordForceId == PF;

    private readonly HashSet<(int Cid, int Town)> _goodsBan = new();
    private readonly HashSet<(int Cid, int Day)> _goodsRefit = new();
    private readonly Dictionary<(int Cid, int Town), int> _goodsTries = new();
    private readonly Dictionary<(int Cid, int Town), long> _goodsPause = new();
    /// <summary>On any port visit: top up the St George delivery crates where the market is known to list them and we hold a share.</summary>
    private void SideGoods(int town, List<PortOrder> o)
    {
        if (Played(269) && !Flag(33)) return;
        foreach (var (cid, n, ev) in new[] { (93, 5, 291), (90, 5, 292), (91, 2, 293) })
            if (!Played(ev) && _port.CratesOf(cid) < n && _port.SeenSells.Contains((cid, town)) && R.Town.GetPlayerShare(town) > 0 && CargoRooms() > CratesAboard())
                o.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"goods:{cid}x{n}", targetItemId: cid, maxBags: n, reserveGold: 20_000));
    }

    private bool GoodsTownOk(int cid, int t)
        => !_goodsBan.Contains((cid, t)) && !(_goodsPause.TryGetValue((cid, t), out long pu) && _bs.ElapsedDays < pu) && TownQueries.IsActive(W, t) && (R.Town.GetPlayerShare(t) > 0 || _port.AvailableShareRoom(t) > 0);

    /// <summary>Buy crates of one commodity at the nearest candidate town where Li holds or can contract a share.</summary>
    /// <summary>The listed towns; when none can sell any more (no share room left), any western town (bans prune non-sellers).</summary>
    private int[] GoodsTowns(int cid, int[] towns)
    {
        var ok = towns.Where(t => GoodsTownOk(cid, t)).ToArray();
        return ok.Length > 0 ? ok : _port.SeenSells.Where(x => x.Cid == cid).Select(x => x.Town).Where(t => GoodsTownOk(cid, t)).ToArray();
    }
    private RouteStep GoodsStep(string name, int cid, int crates, int[] towns, Func<bool>? skip = null)
        => new(name, () => (skip?.Invoke() ?? false) || _port.CratesOf(cid) >= crates,
            here => GoodsTowns(cid, towns).DefaultIfEmpty(-1).OrderBy(t => t < 0 ? 1e9 : t == here ? 0 : _planner.Days(here, t)).First(),
            (here, o) =>
            {
                if (!GoodsTowns(cid, towns).Contains(here)) return;
                int need = crates - _port.CratesOf(cid), free = CargoRooms() - CratesAboard();
                if (need > free && FacilityOpenAt(here, FYard) && _goodsRefit.Add((cid, (int)_bs.ElapsedDays)))
                {
                    // holds were turned into supply rooms for the ocean legs: turn some back into cargo rooms
                    int left = need - free;
                    foreach (int sid in ShipIds())
                    {
                        if (left <= 0) break;
                        byte[] want = (byte[])W.Ships[sid].RoomTypes.Clone();
                        for (int k2 = 0; k2 < want.Length && left > 0; k2++) if (want[k2] == 9 && W.Ships[sid].RoomTypes.Count(r => r == 9) - (want.Length - want.Count(r => r != 9)) >= 0) { want[k2] = 10; left--; }
                        if (!want.SequenceEqual(W.Ships[sid].RoomTypes)) o.Add(NewOrder(here, OrderKind.RemodelShip, $"cargo room for {cid} #{sid}", targetShipId: sid, desiredCabins: want));
                    }
                    if (o.Count > 0) return;
                }
                int sh = R.Town.GetPlayerShare(here);
                int tries = _goodsTries.TryGetValue((cid, here), out int k) ? k + 1 : 1;
                _goodsTries[(cid, here)] = tries;
                bool sells = _port.SeenSells.Contains((cid, here));
                if (tries > 3 && !sells) { _goodsBan.Add((cid, here)); Note($"[GOODS-BAN] {cid} at {_bs.TownName(here)}"); return; }
                // the market lists it but is sold out: rest a day for the restock (no inn: SideGoods tops it up when passing by)
                if (sells && tries > 1 && tries % 2 == 0)
                {
                    if (HasFacility(here, FInn) && tries < 14) { o.Add(NewOrder(here, OrderKind.RestAtInn, $"wait (restock {cid})")); return; }
                    _goodsPause[(cid, here)] = _bs.ElapsedDays + 120; _goodsTries[(cid, here)] = 0; Note($"[GOODS-PAUSE] {cid} at {_bs.TownName(here)}"); return;
                }
                Note($"[GOODS-STEP] d{_bs.ElapsedDays} {_bs.TownName(here)} cid {cid} have {_port.CratesOf(cid)}/{crates} share {sh} room {_port.AvailableShareRoom(here)}");
                if (sh <= 0) o.Add(NewOrder(here, OrderKind.ContractTown, $"contract for {cid}", maxBags: 30, reserveGold: 20_000));
                o.Add(NewOrder(here, OrderKind.TradeSingleVisit, $"goods:{cid}x{crates}", targetItemId: cid, maxBags: crates, reserveGold: 20_000));
            }, Ready: () => !(Played(269) && !Flag(33)) && GoodsTowns(cid, towns).Length > 0); // never break the timed Ceuta leg

    private RouteStep SearchStep(string name, int item, Func<bool>? ready = null)
        => new(name, () => OwnsItem(item), _ => -1, SeaPoint: () => (W.Items[item].PosX, W.Items[item].PosY), SearchItem: item, Ready: ready);

    private RouteStep DockStep(string name, int ev, int[] towns, Func<bool>? ready = null)
        => new(name, () => Played(ev), here => Nearest(here, towns),
            (here, o) => { if (towns.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, $"E{ev} dock", facilityId: FDock)); }, Ready: ready);

    private int[] RegionTownsB(int region) => Enumerable.Range(0, Math.Min(97, W.Towns.Length))
        .Where(t => TownQueries.IsActive(W, t) && TownQueries.RegionOf(W, t) == region).ToArray();

    /// <summary>West: Africa east, St George, Mediterranean, North Sea, New World.</summary>
    private List<RouteStep> SegWest()
    {
        int[] afr = RegionTownsB(2), med = RegionTownsB(1), ns = RegionTownsB(0), nw = RegionTownsB(6);
        var list = new List<RouteStep>
        {
            // Africa (first visit; E47 plays on any Africa town and starts the war with #12)
            TreatFirstStep("請全場到非洲第一", 2, 1100, Sofala, () => Played(290) && Played(49)),
        };
        // early (advisor BB): E47 opens the war with #12 on the first Africa visit; squeeze it now while its treasury is ~60k
        if (EarlyHouses.Contains(12)) list.AddRange(HouseBlock(12, Sofala, 2, slander: false));
        else list.Add(HouseTruceStep(12, Sofala) with { Name = "先跟 #12 停戰（E47 開的戰）", Ready = () => !Gone(12) && AtWar(12) && !_houseSqueezed.Contains(12) && !Played(290) });
        list.AddRange(new RouteStep[] {
            EvStep("E290 聖喬治公會", 290, StGeorge, FGuild, () => Influence(2) >= 1000),
            EvStep("E140 聖喬治碼頭收曼努埃爾", 140, StGeorge, FDock),
            BuyStep("聖喬治公會買 #165", 165, StGeorge, () => Played(288)),
            // Mediterranean
            BuyStep("塞維亞公會買漢尼拔戰記 #111", 111, Seville) with { Done = HasHannibal },
            new("華梅裝上 #111（謀略）", () => W.GetPerson((int)W.ProtagonistId).EquippedItems.Contains((byte)111), here => here,
                (here, o) => o.Add(NewOrder(here, OrderKind.EquipItem, "equip #111 on Huamei", targetItemId: 111, facilityId: (int)W.ProtagonistId)),
                Ready: () => OwnsItem(111)),
        });
        // early #19 (12/13 probe: treasury ~300k at d550, ports 21..73%, vs 1.45M and full ports at d1300+): cross from Seville
        // once Hannibal is on (slander opens the full ports). Its leader is met by E51 on the first San Juan visit (q96 d915).
        if (EarlyHouses.Contains(19))
        {
            // after the Med proof (HM_EARLY19_AFTER_MED=1): Ceuta runs at ~d600 before the Med pirates multiply (Ceuta after d1000 failed 10+ times)
            bool afterMed = EnvInt("HM_EARLY19_AFTER_MED", 1) == 1;
            Func<bool> armed = () => W.GetPerson((int)W.ProtagonistId).EquippedItems.Contains((byte)111) && (!afterMed || OwnsItem(149));
            list.Add(OceanRefitStep("橫渡大西洋前改補給艙（早除 #19）", -1, 0, () => armed() && !LeaderMet(19)));
            list.Add(new("聖約翰見 #19 首領（E51）", () => LeaderMet(19) || Gone(19), _ => SanJuan, (h, o) => { }, Ready: armed));
            list.AddRange(HouseBlock(19, Havana, 6, slander: false).Select(st => st with { Ready = st.Ready is { } r ? () => LeaderMet(19) && armed() && r() : () => LeaderMet(19) && armed() }));
        }
        list.AddRange(new RouteStep[] {
            FastShipStepAt(Seville, EnvInt("HM_MED_SHIP", 5), () => EnvInt("HM_MED_SHIP", 5) < 0 || Flag(33)),
            GoodsStep("買甲冑 5", 93, 5, new[] { Seville, Genoa, 8 }, () => Played(291)),
            GoodsStep("買洋槍 5", 90, 5, new[] { Seville, Lisbon, London, 3 }, () => Played(292)),
            BuyStep("熱那亞公會買 #136", 136, Genoa, () => TalkMark(223) >= 2),
            BuyStep("雅典公會買 #164", 164, Athens, () => Played(267)),
            TreatFirstStep("請全場到地中海第一", 1, 1100, Istanbul, () => Played(268) && Played(120)),
            new("E268 地中海酒館", () => Played(268), here => med.Contains(here) && FacilityOpenAt(here, FTavern) ? here : Istanbul,
                (here, o) => { if (med.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E268 tavern", facilityId: FTavern)); }, Ready: () => Influence(1) >= 1000),
            EvStep("E269 伊斯坦堡公會", 269, Istanbul, FGuild, () => Played(268)),
            // the 30-day leg must not stop for supplies: holds beyond the story crates become supply rooms
            OceanRefitStep("休達往返前改補給艙", -1, 0, () => Played(269) && !Flag(33)),
            FastFlagStep("休達", () => Played(269) && !Flag(33)),
            // E106 (leave Istanbul) starts the clock, E92 at Ceuta, E93 back at Istanbul within 30 days sets flag 33; a late
            // return asks to retry, so the leg repeats until it is fast enough.
            new("休達往返（30 天內）", () => Flag(33), here => PlayCount(106) > PlayCount(92) ? Ceuta : PlayCount(92) > PlayCount(93) ? Istanbul : here == Istanbul ? Ceuta : Istanbul,
                (here, o) =>
                {
                    // TAS: wait N days at Istanbul before the timed leg (branch search picks N); counts once per attempt
                    if (here == Istanbul && PlayCount(106) == PlayCount(92) && PlayCount(92) == PlayCount(93) && _ceutaWaited < CeutaWait)
                    {
                        _ceutaWaited++;
                        o.Add(NewOrder(here, OrderKind.RestAtInn, $"wait for the Ceuta leg {_ceutaWaited}/{CeutaWait}"));
                    }
                }, Ready: () => Played(269)),
            EvStep("E267 伊斯坦堡城門、遺跡 8", 267, Istanbul, FGate, () => Flag(33) && OwnsItem(164)),
            new("E91 伊斯坦堡街上 #182", () => OwnsItem(182), _ => Istanbul, (h, o) => { }, Ready: () => Played(267)),
            MeetStep("亞力山卓酒館認識內莉", 223, Alexandria),
            GiftStep("亞力山卓酒館送 #136", 223, 136, Alexandria),
            EvStep("E221 亞力山卓酒館", 221, Alexandria, FTavern, () => TalkMark(223) >= 2),
            EvStep("E120 亞力山卓遺跡 #175", 120, Alexandria, FRuin, () => Played(221) && IsFirst(1)),
            new("E121 地中海公會", () => Played(121), here => Nearest(here, med),
                (here, o) => { if (med.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E121 guild", facilityId: FGuild)); }, Ready: () => OwnsItem(175)),
            EvStep("E137 亞力山卓碼頭收鐵禮列（備用）", 137, Alexandria, FDock, () => !Mine(26) && !Mine(7)),
            DockStep("E122 地中海碼頭合成", 122, med, () => Played(121) && OwnsItem(182)),
            SearchStep("海上探索地中海霸者之證 #149", 149, () => Played(122)),
            // North Sea
            BuyStep("阿姆斯特丹公會買 #128", 128, Amsterdam, () => TalkMark(215) >= 2),
            BuyStep("阿姆斯特丹公會買遺跡地圖 #162（E255 要）", 162, Amsterdam, () => OwnsItem(174)),
            GoodsStep("買大砲 2", 91, 2, new[] { London, 9 }, () => Played(293)),
            MeetStep("倫敦酒館認識瑪麗", 215, London),
            GiftStep("倫敦酒館送 #128", 215, 128, London),
            TreatFirstStep("請全場到北海第一", 0, 800, London, () => Played(256) && Played(124)),
            DockStep("E256 北海碼頭", 256, ns, () => TalkMark(215) >= 2 && Influence(0) >= 700),
            EvStep("E257 倫敦公會（借藥）", 257, London, FGuild, () => Played(256)),
        });
        // early (advisor BB): Clifford is met by now; squeeze him before he monopolises London and Brest
        if (EarlyHouses.Contains(4)) list.AddRange(HouseBlock(4, London, 0, slander: false));
        list.AddRange(new RouteStep[] {
            WarFleetStep(London, 19),
            // E257 gives the lime-juice info: search #21 off Sao Tome, then cross from the Gulf of Guinea
            OceanRefitStep("倫敦改補給艙（南下＋橫渡大西洋）", London, 1, () => Played(257) && !Played(298)),
            SearchStep("海上探索萊姆的滴汁 #21（聖多美）", 21, () => Played(257) && !Played(258)),
            // New World
            WarStep(19, Havana),
            TreatFirstStep("請全場到新大陸 2000", 6, 2100, Havana, () => Played(298)),
            EvStep("E298 哈瓦那公會", 298, Havana, FGuild, () => Influence(6) >= 2000),
            new("E34 加勒比入港", () => Played(34), here => here == Havana ? 62 : Havana, (h, o) => { }, Ready: () => Played(298)),
            EvStep("E299 哈瓦那公會（幽靈船後）", 299, Havana, FGuild, () => Played(29)),
            BuyStep("委拉克路斯公會買 #172", 172, Veracruz, () => Played(296)),
            EvStep("E296 哈瓦那城門、遺跡 19", 296, Havana, FGate, () => Played(299) && OwnsItem(172)),
            new("E102 哈瓦那街上 #180", () => OwnsItem(180), _ => Havana, (h, o) => { }, Ready: () => Played(296)),
        });
        list.AddRange(HouseBlock(19, Havana, 6));
        list.AddRange(new RouteStep[] {
            EvStep("E127 委拉克路斯總督府（#19 已除）", 127, Veracruz, FGov, () => Gone(19)),
            // E34 stays open until E29: every dock in sea area 19 may replay it (ghost ship fight). Retry with the war fleet before selling it.
            new("幽靈船再戰（海域 19 入港→E34→E29）", () => Played(29) || _ghostTries >= 30,
                // a dock outside area 19 clears E34's edge mark; the next area-19 dock can replay it
                // a failed roll (10% per area-19 dock) leaves no edge mark: just bounce between the closest pair
                here => here == 62 ? 63 : 62,
                (here, o) => { if (new[] { 61, 62, 63, 64 }.Contains(here)) { _ghostTries++; Note($"[GHOST] d{_bs.ElapsedDays} try {_ghostTries} at {_bs.TownName(here)} played34 {Played(34)}"); } },
                Ready: () => Played(34) && Played(127)),
            SellWarFleetStep("新大陸賣戰艦（去喀勞前）", nw, () => Played(127), () => OwnsItem(187)),
            LongLegRefitStep("新大陸改補給艙（繞合恩角）", nw, () => Played(127), () => OwnsItem(187)),
            // Callao is on the Pacific coast: relay along the supply villages round Cape Horn and back
            RelayStep("補給村接力：里約", 2, () => Played(127), () => OwnsItem(187)),
            RelayStep("補給村接力：蒙特維多", 7, () => Played(127), () => OwnsItem(187)),
            RelayStep("補給村接力：法耳巴拉索", 4, () => Played(127), () => OwnsItem(187)),
            new("喀勞 E301 #187", () => OwnsItem(187) || Played(301), _ => -1, SeaPoint: () => VillagePoint(17), Village: 17, Ready: () => Played(127)),
            RelayStep("回程接力：法耳巴拉索", 4, () => OwnsItem(187), () => Played(128)),
            RelayStep("回程接力：蒙特維多", 7, () => OwnsItem(187), () => Played(128)),
            RelayStep("回程接力：里約", 2, () => OwnsItem(187), () => Played(128)),
            DockStep("E128 新大陸碼頭合成", 128, nw, () => OwnsItem(180) && OwnsItem(187)),
            SearchStep("海上探索新大陸霸者之證 #154", 154, () => Played(128)),
            // North Sea, second visit: E258 starts the 30-day clock, #4 removal fills it
            EvStep("E258 倫敦公會（交萊姆滴汁）", 258, London, FGuild, () => OwnsItem(21)),
        });
        list.Add(WarFleetStep(London, 4));
        list.AddRange(HouseBlock(4, London, 0));
        list.AddRange(new RouteStep[] {
            EvStep("E124 倫敦碼頭（#4 已除）", 124, London, FDock, () => Gone(4) && IsFirst(0)),
            EvStep("E125 阿姆斯特丹酒館 #181", 125, Amsterdam, FTavern, () => Played(124)),
            EvStep("E261 倫敦公會（還藥）", 261, London, FGuild, () => Played(258) || Played(257) && !Flag(32)),
            EvStep("E255 倫敦城門、遺跡 0", 255, London, FGate, () => Played(261)),
            new("E90 倫敦街上 #174（遺跡 0 從城門進）", () => OwnsItem(174), _ => London, Enter(London, FGate), Ready: () => Played(255)),
            DockStep("E126 北海碼頭合成", 126, ns, () => OwnsItem(174) && OwnsItem(181)),
            SearchStep("海上探索北海霸者之證 #148", 148, () => Played(126)),
            // the house wars and the Atlantic lose crates (plunder, sunk escorts): top them up while still in Europe
            GoodsStep("補買甲冑 5", 93, 5, new[] { Seville, Genoa, 8 }, () => Played(291)),
            GoodsStep("補買洋槍 5", 90, 5, new[] { Seville, Lisbon, London, 3 }, () => Played(292)),
            GoodsStep("補買大砲 2", 91, 2, new[] { London, 9 }, () => Played(293)),
        });
        return list;
    }

    /// <summary>Return: West Africa deliveries, Africa proof, Basra, India proof, South-East Asia, East Asia tail, ending.</summary>
    private List<RouteStep> SegReturn()
    {
        int[] afr = RegionTownsB(2), ind = RegionTownsB(3), sea = RegionTownsB(4), ea = RegionTownsB(5);
        var list = new List<RouteStep>
        {
        };
        list.AddRange(HouseBlock(12, Sofala, 2));
        list.AddRange(new RouteStep[] {
            new("E49 索法拉（#12 已除）", () => Played(49), _ => Sofala, (h, o) => { }, Ready: () => Gone(12) && IsFirst(2)),
            EvStep("E291 聖喬治交甲冑", 291, StGeorge, FGuild, () => Played(290) && _port.CratesOf(93) >= 5),
            EvStep("E292 聖喬治交洋槍", 292, StGeorge, FGuild, () => Played(291) && _port.CratesOf(90) >= 5),
            EvStep("E293 聖喬治交大砲", 293, StGeorge, FGuild, () => Played(292) && _port.CratesOf(91) >= 2),
            EvStep("E288 聖喬治城門、遺跡 10", 288, StGeorge, FGate, () => Played(293) && OwnsItem(165)),
            new("E99 聖喬治街上 #176", () => OwnsItem(176), _ => StGeorge, (h, o) => { }, Ready: () => Played(288)),
            DockStep("E119 非洲碼頭合成", 119, afr, () => OwnsItem(176) && OwnsItem(183)),
            // the crates are delivered: every empty hold becomes a supply room for the leg round the Cape
            OceanRefitStep("非洲證前改補給艙（繞好望角）", -1, 0, () => Played(119)),
            FastFlagStep("非洲證", () => Played(119)),
            SearchStep("海上探索非洲霸者之證 #150", 150, () => Played(119)),
            EvStep("E275 巴斯拉造船廠（查理）", 275, Basra, FYard, () => Mine(21) && !Flag(30)),
            EvStep("E276 巴斯拉公會 #184", 276, Basra, FGuild, () => Flag(30)),
            new("E117 印度旅館合成", () => Played(117), here => Nearest(here, ind.Where(t => FacilityOpenAt(t, FInn)).ToArray()),
                (here, o) => { if (ind.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E117 inn", facilityId: FInn)); },
                Ready: () => OwnsItem(177) && OwnsItem(184)),
            FastFlagStep("印度證", () => Played(117)),
            SearchStep("海上探索印度霸者之證 #151", 151, () => Played(117)),
            // South-East Asia
            // fin is locked until the baby shark (#4, won from the E105 shark with Sevy and Al aboard) is given to a fin town's trade house
            GoodsStep("買魚翅 1", 21, 1, new[] { 84, 55, 93 }, () => Played(264) || Played(265)) is var fin ? fin with { Ready = () => (OwnsItem(4) || (W.Commodities[21].TradeFlags & 1) != 0) && fin.Ready!() } : null!,
            WarStep(16, Malacca),
            BuyStep("雅加達公會買 #168", 168, Jakarta, () => Played(262)),
            TreatFirstStep("請全場到東南亞第一", 4, 1100, Malacca, () => Played(263) && Played(112)),
            EvStep("E263 麻六甲公會", 263, Malacca, FGuild, () => Mine(25) && Mine(20) && Influence(4) >= 1000),
            CannonStep("打鯊魚前換大砲（E105 要贏）", () => Played(263) && !Played(105)),
            new("E105 東南亞出港", () => Played(105), here => here == Malacca ? 51 : Malacca, (h, o) => SharkCrew(h, o), Ready: () => Played(263)),
            EvStep("E264 麻六甲公會（魚翅）", 264, Malacca, FGuild, () => Played(263) && _port.CratesOf(21) >= 1 && !Played(265)),
            EvStep("E262 麻六甲城門、遺跡 14", 262, Malacca, FGate, () => (Played(264) || Played(265)) && OwnsItem(168)),
            EvStep("E266 麻六甲城門 #178", 266, Malacca, FGate, () => Played(262)),
        });
        list.AddRange(HouseBlock(16, Malacca, 4));
        list.AddRange(new RouteStep[] {
            DockStep("E112 東南亞碼頭（#16 已除）", 112, sea.Where(t => t != Malacca).ToArray(), () => Gone(16) && IsFirst(4)),
            EvStep("E113 麻六甲碼頭", 113, Malacca, FDock, () => Played(112)),
            new("關島 E300 #185", () => OwnsItem(185) || Played(300), _ => -1, SeaPoint: () => VillagePoint(20), Village: 20, Ready: () => Played(113)),
            DockStep("E114 東南亞碼頭合成", 114, sea, () => OwnsItem(178) && OwnsItem(185)),
            FastFlagStep("東南亞證", () => Played(114)),
            SearchStep("海上探索東南亞霸者之證 #152", 152, () => Played(114)),
            // East Asia tail
            EvStep("E277 大阪城門、遺跡 18、E96", 277, Osaka, FGate, () => OwnsItem(171) && Played(282)),
            new("大阪改物資艙（去科爾夫）", () => SupplyRoomsOk() || OwnsItem(179) || _osakaRefitTries > 6, _ => Osaka, // a hold with crates cannot be remodelled (1,187 retries in a day)
                (here, o) => { if (HasFacility(here, FYard) && ++_osakaRefitTries <= 6) AddSupplyRefit(here, o); }, Ready: () => Flag(34)),
            new("科爾夫 E305 拿 #179", () => OwnsItem(179) || Played(305), _ => -1, SeaPoint: () => VillagePoint(Korf), Village: Korf, Ready: () => Flag(34)),
            new("E109 東亞碼頭合成竹地圖 #160", () => OwnsItem(160) || OwnsItem(153), here => ea.Contains(here) ? here : Hangzhou,
                (here, o) => { if (ea.Contains(here)) o.Add(NewOrder(here, OrderKind.EnterFacility, "E109 dock", facilityId: FDock)); }, Ready: () => OwnsItem(179) && OwnsItem(186)),
            SearchStep("海上探索東亞霸者之證 #153", 153, () => OwnsItem(160)),
            new("E54/E56 杭州結局", () => Played(56), _ => Hangzhou, (h, o) => { },
                Ready: () => new[] { 148, 149, 150, 151, 152, 153, 154 }.All(OwnsItem)),
        });
        // phase gates: Africa/India after the west, South-East Asia after Africa/India, the East Asia tail after South-East Asia
        int sea0 = list.FindIndex(x => x.Name.StartsWith("買魚翅")), ea0 = list.FindIndex(x => x.Name.StartsWith("E277"));
        for (int i = 0; i < list.Count; i++)
        {
            Func<bool> gate = i < sea0 ? WestDone : i < ea0 ? () => WestDone() && AfricaIndiaDone() : () => WestDone() && AfricaIndiaDone() && SeaDone();
            var st = list[i];
            Func<bool>? ready = st.Ready;
            list[i] = st with { Ready = () => gate() && (ready?.Invoke() ?? true) };
        }
        return list;
    }
}
