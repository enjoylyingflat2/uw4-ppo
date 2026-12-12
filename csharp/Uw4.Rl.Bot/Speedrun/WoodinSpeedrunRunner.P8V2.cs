using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// P8 V2 (UW4SR_P8_V2=1), the #18/#19 campaign after the shared P8 preamble (Atlantic, #187 chain, end chain, rebuild,
/// repair). One force at a time, squeezed with the cheaper palace bag (min(E, M)/2 per %), finished by naval victories
/// (-2% at every port of every warring force within 3,333px, no floor; NavalBattleRules.Loot.cs:337,367).
///   #18 never buys back while resting in port (NpcFleetRules.Tick.cs:676): squeezed pay-as-you-go to 2% per port, its
///   capital to its fleet floor, then one victory.
///   #19 buys back daily while its fleets rest in a port we share: war starts with half the bill in hand, each port is taken
///   to 0% and filled to 100% in one visit (no share, no room = no buyback), the capital last; at its keep level with nothing
///   beatable in reach the war is paused by truce and restarted by meeting a beatable fleet.
///   Hunts pick fleets the rapid-fire kite can beat (pirates too, once at war), never by sieges.
/// docs/claude_line/I_新大陸V2.md has the failure modes, the design and the single-snapshot results.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private int _v2Tf = -1;
    private bool _v2Strike;
    private int _v2Hop = -1, _v2MissHop = -1, _v2Misses;
    private int _v2HuntEngaged = -1, _v2HuntTown = -1, _v2DryHunts;
    private double _v2MaxRatio = 2.0;
    private readonly Dictionary<int, long> _v2Avoid = new();

    private bool V2Avoided(int t) => _v2Avoid.TryGetValue(t, out long until) && _bs.ElapsedDays < until;

    /// <summary>A hop that ends somewhere else twice in a row (turned back outside the entrance, water bail-out) is not used as
    /// a hop for 60 days (seed 1 turned back outside Jamaica for 200 days, seed 14 bounced off Cayenne for 150).</summary>
    private void V2CheckHop(int town)
    {
        if (_v2Hop < 0 || town == _v2Hop) { _v2Misses = 0; return; }
        _v2Misses = _v2MissHop == _v2Hop ? _v2Misses + 1 : 1;
        _v2MissHop = _v2Hop;
        if (_v2Misses < 2) return;
        _v2Avoid[_v2Hop] = _bs.ElapsedDays + 60;
        _v2Misses = 0;
        if (_log.Count < 4000) _log.Add($"[P8V2] d{_bs.ElapsedDays} missed {_bs.TownName(_v2Hop)} twice -> avoid as a hop for 60 days");
    }

    private void V2RecordHop(List<PortOrder> orders) => _v2Hop = orders.LastOrDefault(o => o.Kind == OrderKind.Depart)?.DestinationTownId ?? -1;

    /// <summary>Cheaper palace bag for 1% of a squeeze: military (M/2) when M &lt; E or the port is angry, else commercial (E/2).</summary>
    private OrderKind V2Bag(int t) => (W.Towns[t].TownFlags & 4) != 0 || W.Towns[t].MilitaryDev < W.Towns[t].EconomyDev ? OrderKind.InvestMil : OrderKind.InvestEco;

    private long V2Step(int t) => Math.Max(1, (V2Bag(t) == OrderKind.InvestMil ? W.Towns[t].MilitaryDev : W.Towns[t].EconomyDev) / 2);

    private double V2Route(int a, int b) => RouteDistance.Pixels(W, _bs.Data.Texts.SailRoutes, a, b);

    private void PlanPhase8V2(int town, List<PortOrder> orders)
    {
        if (V2Rich) { PlanPhase8Rich(town, orders); return; }
        bool f18 = ForceAlive(18);
        int nw18 = f18 ? NewWorldTowns.Where(t => TownQueries.IsActive(W, t)).Sum(t => ShareOf(t, 18)) : 0;
        int tf = f18 && nw18 > 0 ? 18 : 19;
        if (tf != _v2Tf) { _v2Tf = tf; _v2Strike = false; }
        int cap = W.Forces[tf].CapitalTownId;
        int capKeep = Math.Max(1, CountActiveForceFleets(tf));
        // the capital cannot go below its fleet floor (TownShareRules.cs:56-58), so it takes ceil(floor/2) victories.
        // #18 (no buyback) keeps 2% per victory in its other ports, so it holds them all until the last victory.
        // #19 is squeezed out of every other port and we fill it to 100%: with no #19 share and no free room its resting fleets
        // cannot buy it back (NpcFleetRules.Tick.cs:671-688), so each port taken stays taken. Keeping 2% everywhere let #19 buy
        // back faster than we could pay (seed 11: 1,800 days vs 340 for the old squeeze-to-zero). 69/71 are squeezed out too.
        int wins = (capKeep + 1) / 2;
        int Keep(int t) => t == cap ? capKeep : tf == 19 || t is 69 or 71 ? 0 : 2 * wins;
        // a #19 port is only worth touching if we can take it all the way in one visit
        long DayCost(int t) => (tf == 19 && t != cap ? Excess(t) + UnoccupiedShare(t) : Math.Min(Excess(t), 20)) * V2Step(t);
        int Excess(int t) => Math.Max(0, ShareOf(t, tf) - Keep(t));
        int[] ports = NewWorldTowns.Where(t => TownQueries.IsActive(W, t) && ShareOf(t, tf) > 0).ToArray();
        long bill = ports.Sum(t => Excess(t) * V2Step(t));
        long reserve = tf == 18 ? 60_000 : 25_000;
        if (!_v2Strike && _bs.Gold >= (tf == 18 ? 0 : bill / 2 + 100_000)) _v2Strike = true;
        bool war = AtWar(tf);
        bool healthy = CountRapidGunShips() >= 3 && _nav.MinHullRatio() >= SpeedrunFlags.P8HealthyHull && _bs.PlayerFleet.Fatigue < 40;
        // two hunts from the same port that never reached a battle: hunt from somewhere else
        if (_v2HuntEngaged >= 0) { _v2DryHunts = _battle.Engaged > _v2HuntEngaged ? 0 : _v2DryHunts + 1; _v2HuntEngaged = -1; }
        if (town != _v2HuntTown) _v2DryHunts = 0;
        bool canHunt = healthy && _v2DryHunts < SpeedrunFlags.P8DryHunts;
        // #19 out-bought us (its resting fleets buy back free of charge while at war, NpcFleetRules.Tick.cs:671-688): call the
        // war off, which stops the buyback and keeps what we hold, and save up for a new strike. Also at war with #19 unfunded.
        if (tf == 19 && war && _v2Strike && _bs.Gold < 100_000 && bill > 400_000)
        {
            _v2Strike = false;
            if (_log.Count < 4000) _log.Add($"[P8V2] d{_bs.ElapsedDays} out of money at war with #19 (gold {_bs.Gold}, bill {bill}) -> truce, save again");
        }
        // P8B_FIX (docs/claude_line/AQ item 4): at war with #19 but saving for a strike, still fill a port we hold to 100% when one
        // visit pays for it (s630 d4444 Havana: 84% ours, 16% #19 for 33,456 with 136,691 in hand; #19 later bought it back to 66%).
        bool fillNow = SpeedrunFlags.P8bFix && tf == 19 && war && !_v2Strike && town != cap && _planner.Share(town) > 0;
        if (tf == 19 && war && !_v2Strike && !fillNow) TryQueueGuildTruce(town, orders, 19);
        string Status() => $"tf={tf} strike={_v2Strike} war={war} bill={bill} keep={2 * wins}/{capKeep} dry={_v2DryHunts} {NwStatus()}";

        // 1. squeeze this port down to its keep level (contract first at 0%: a contract only takes free room)
        long goldAfter = _bs.Gold;
        int ex = Excess(town);
        if (war && (_v2Strike || fillNow) && ex > 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= reserve + DayCost(town))
        {
            int fill = _planner.Share(town) > 0 ? UnoccupiedShare(town) : 0;
            if (_planner.Share(town) <= 0)
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"V2 contract {_bs.TownName(town)}", maxBags: 20, reserveGold: reserve));
            orders.Add(NewOrder(town, V2Bag(town), $"V2 squeeze #{tf} {_bs.TownName(town)} {ShareOf(town, tf)}% -> {Keep(town)}%",
                maxBags: ex + fill, reserveGold: reserve));
            goldAfter = Math.Max(reserve, _bs.Gold - (ex + fill) * V2Step(town));
        }
        if (fillNow) TryQueueGuildTruce(town, orders, 19); // after the buy: a truce first would end the squeeze
        // saving for #19 at peace: take the room #18 left before #19 buys it at peace (same price we would pay to squeeze it later)
        if (tf == 19 && !war && Array.IndexOf(CaribbeanTowns, town) >= 0 && UnoccupiedShare(town) > 0 && _bs.Gold >= 60_000 + V2Step(town))
        {
            int vacant = UnoccupiedShare(town);
            orders.Add(_planner.Share(town) <= 0
                ? NewOrder(town, OrderKind.ContractTown, $"V2 claim vacant {_bs.TownName(town)}", maxBags: Math.Min(20, vacant), reserveGold: 50_000)
                : NewOrder(town, V2Bag(town), $"V2 claim vacant {_bs.TownName(town)} ({vacant}%)", maxBags: vacant, reserveGold: 50_000));
            goldAfter = Math.Max(50_000, _bs.Gold - vacant * V2Step(town));
        }
        bool investing = orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.InvestMil or OrderKind.ContractTown);

        // 2. landfall ports: Pernambuco -> Cayenne -> the Caribbean hub with the shortest sailing route
        if (town is 69 or 71)
        {
            int hub = town == 69 && !IsHostileExclusiveTown(71) ? 71
                : new[] { 68, 62, 63, 64, 67 }.Where(t => !IsHostileExclusiveTown(t) && !V2Avoided(t)).OrderBy(t => V2Route(town, t)).DefaultIfEmpty(68).First();
            V2Depart(town, orders, hub, "landfall", Status(), trade: false);
            return;
        }

        // wait where tf's fleets come and go: the open Caribbean port nearest to its ports (not this one)
        bool Stage()
        {
            int stage = CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && !_nav.AngryBlocked(t) && !V2Avoided(t))
                .OrderBy(t => ports.Where(p => Array.IndexOf(CaribbeanTowns, p) >= 0).Select(p => V2Route(t, p)).DefaultIfEmpty(0).Min())
                .DefaultIfEmpty(-1).First();
            if (stage < 0) return false;
            V2Depart(town, orders, RouteNewWorldStep(town, stage), "stage", Status());
            return true;
        }

        // every port at its keep level (or only reachable by a victory): one more victory finishes the force, so it is worth a
        // harder fight (seed 11 waited 1,000 days at 3% for #19's last fleet, 2.6x our power, to weaken; a lost ship costs ~250 days)
        bool done = ports.All(t => Excess(t) == 0 || IsHostileExclusiveTown(t) || _nav.AngryBlocked(t));
        bool finishing = done && !ports.Any(t => Excess(t) > 0 && IsHostileExclusiveTown(t));
        _v2MaxRatio = finishing ? SpeedrunFlags.P8FinishRatio : SpeedrunFlags.P8HuntRatio;
        _battle.MaxKiteEnemyRatio = _v2MaxRatio + 0.2;

        // 3. declare war once funded (#18 at once, #19 with the bill in hand): the first victory opens 2% of room in every port.
        //    #19 paused at (about) its keep level: war again only by meeting a beatable fleet, so the victory comes at once.
        if (_v2Strike && !war)
        {
            if (canHunt && !investing && V2Hunt(town, orders, tf, tf == 19 && bill <= 150_000 ? 2600 : 1800, "declare")) return;
            if (tf == 19 && bill <= 150_000) { if (healthy && Stage()) return; }
            else if (_planner.Share(town) > 0 && TryQueueGuildDeclareWar(town, orders, tf)) war = true;
            else if (healthy && Stage()) return;
        }

        if (war && _v2Strike)
        {
            // 4. sweep: nearest open port above its keep level that the purse covers for a day of bags; the capital last (its
            //    resting fleets buy back there while we sweep the rest)
            int[] sweep = ports.Where(t => t != town && Excess(t) > 0 && !IsHostileExclusiveTown(t) && !_nav.AngryBlocked(t) && !V2Avoided(t)
                    && goldAfter >= reserve + DayCost(t))
                .OrderBy(t => t == cap ? 1 : 0).ThenBy(t => V2Route(town, t)).ToArray();
            int goal = sweep.DefaultIfEmpty(-1).First();
            if (_dl != null) _dlAlts += $"sweep[{string.Join(" ", sweep.Select(t => $"{t}{(t == cap ? "c" : "")}:x{Excess(t)}/d{V2Route(town, t):F0}"))}] ";
            if (goal >= 0)
            {
                V2Depart(town, orders, RouteNewWorldStep(town, goal), $"sweep -> {_bs.TownName(goal)}", Status());
                return;
            }
            // 5. nothing open and affordable: every port at keep (finishing victory), the rest is 100% locked (a victory opens
            //    it), or the purse is short (a victory is -2% at all its ports for free). Hunt while healthy.
            bool locked = ports.Any(t => Excess(t) > 0 && IsHostileExclusiveTown(t));
            if (canHunt && !investing && V2Hunt(town, orders, tf, done || locked ? 2600 : 1200, done ? "finish" : locked ? "open" : "short")) return;
            // #19 at its keep level and nothing beatable in reach: pause the war (truce) so its resting fleets stop buying back
            if (tf == 19 && done && !locked && TryQueueGuildTruce(town, orders, 19) && _log.Count < 4000)
                _log.Add($"[P8V2] d{_bs.ElapsedDays} #19 at keep, no beatable fleet near -> truce until one shows up");
            if ((done || locked) && healthy && Stage()) return;
        }

        // 6. trade (saving for #19, or #18 pay-as-you-go between squeezes)
        int[] pool = CaribbeanTowns.Where(t => !V2Avoided(t)).ToArray();
        int next = PickNorthSeaTradePort(town, pool);
        if (next < 0 || next == town) next = NearestOwnedOrAnyTown(pool.Where(t => t != town && !IsHostileExclusiveTown(t)).DefaultIfEmpty(town).ToArray());
        V2Depart(town, orders, RouteNewWorldStep(town, next), "trade", Status());
    }

    private void V2Depart(int town, List<PortOrder> orders, int hop, string why, string status, bool trade = true)
    {
        bool investing = orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.InvestMil or OrderKind.ContractTown);
        if (trade && hop != town && _planner.Share(town) > 0 && (_planner.Share(hop) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"V2 trade -> {_bs.TownName(hop)}", destinationTownId: hop,
                reserveGold: investing ? 0 : Math.Min(15000, _bs.Gold / 4)));
        orders.Add(NewOrder(town, OrderKind.Depart, $"V2 {why}", destinationTownId: hop, allowAutoSail: true));
        LogPort(town, "P8V2", hop, orders, $"{why} {status}");
    }

    /// <summary>A fleet the rapid-fire kite can beat (power at most 2x ours, 3x for the finishing victory) within maxDist:
    /// one of tf (war is declared on contact), or at war, any pirate or other warring fleet, since every victory with us as the
    /// main target takes 2% from every warring force at every nearby port (NavalBattleFlow.cs:767). Fleets heading home
    /// (mode 6) are never drawn into a battle.</summary>
    private int V2FindTarget(int tf, double maxDist)
    {
        (int fx, int fy) = _nav.FleetPos();
        double my = Math.Max(1, _nav.MyPower());
        bool war = AtWar(tf);
        int best = -1;
        double bestScore = double.MaxValue;
        List<(double Score, string Text)>? dlCands = _dl != null ? new() : null;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if (!IsNpcFleetAtSea(f) || f.ActionOrderMode == 6) continue;
            int rf = _nav.War.FleetForceOf(f);
            if (rf != tf && !(war && (rf == NavalBattleRules.NoAffiliationForce || AtWar(rf))) || P8Banned("hunt", i)) continue;
            double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
            double ratio = _nav.FleetPower(f) / my;
            if (d > maxDist || ratio > _v2MaxRatio) continue;
            if (P8wOn && P8wMeetPoint(f) == null) continue; // docks before we can meet it: only a dry hunt
            double sc = d + ratio * 500;
            dlCands?.Add((sc, $"#{i}f{rf}:d{d:F0}/r{ratio:F1}"));
            if (sc < bestScore) { bestScore = sc; best = i; }
        }
        if (dlCands != null) _dlAlts += $"hunt[{string.Join(" ", dlCands.OrderBy(c => c.Score).Take(8).Select(c => c.Text))}] ";
        return best;
    }

    /// <summary>Hunt a beatable fleet within maxDist (declaring war on tf on contact when at peace); a fleet over 900px away is
    /// first approached from a closer open port. False when there is nothing to hunt.</summary>
    private bool V2Hunt(int town, List<PortOrder> orders, int tf, double maxDist, string why)
    {
        int target = V2FindTarget(tf, maxDist);
        if (target < 0) return false;
        int targetForce = _nav.War.FleetForceOf(W.Fleets[target]);
        Fleet rf = W.Fleets[target];
        double Dist(int t) => PassMap.PixelDistance(W.TownStatics[t].MapX, W.TownStatics[t].MapY, rf.PosX, rf.PosY);
        double dCur = Dist(town);
        (int X, int Y)? meet = P8wOn ? P8wMeetPoint(rf) : null;
        int closer = dCur > 900 && meet == null
            ? CaribbeanTowns.Where(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && !_nav.AngryBlocked(t) && !V2Avoided(t) && Dist(t) < dCur - 300)
                .OrderBy(Dist).DefaultIfEmpty(-1).First()
            : -1;
        if (closer >= 0)
        {
            V2Depart(town, orders, RouteNewWorldStep(town, closer), $"stage hunt #{target} d={dCur:F0}", $"tf={tf}");
            return true;
        }
        _activeHuntFleet = target;
        P8Begin("hunt", target, town);
        _huntStartEngaged = _battle.Engaged;
        _v2HuntEngaged = _battle.Engaged;
        _v2HuntTown = town;
        _chaseStartDay = _bs.ElapsedDays;
        _lastChaseUpdateStep = _bs.Steps;
        _combat.BeginHunt(target, declare: targetForce == tf && !AtWar(tf), $"V2 hunt f#{targetForce} fleet#{target}");
        orders.Add(NewOrder(town, OrderKind.Depart, $"V2 hunt #{targetForce}", destX: meet?.X ?? rf.PosX, destY: meet?.Y ?? rf.PosY, allowAutoSail: false));
        LogPort(town, "P8V2", -1, orders, $"HUNT({why}) f{targetForce}#{target} ratio={_nav.FleetPower(rf) / Math.Max(1, _nav.MyPower()):F1} {NwStatus()}");
        return true;
    }
}
