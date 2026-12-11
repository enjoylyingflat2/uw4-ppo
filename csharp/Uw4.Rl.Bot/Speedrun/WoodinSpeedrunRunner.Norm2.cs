using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_NORM2_FIX=1, normal money only (docs/claude_line/AH_正常資金2.md).
///   Last-mile influence (P2 East Asia, P3 Southeast Asia): once the free share is (nearly) gone, normal play crept toward 2,000
///   with small share buys and 25-bag military pumps while sea battles took points back (s14 P3 sat at 1,830-1,960 for 240
///   days, s18 P2 at 1,834-1,959 for 100). Rich play pours development into a port it holds 80%+ of, sized to the deficit
///   at the next month start (RichPumpDays); normal play now does the same out of what it has above a reserve.
///   Hangzhou's "to 7,000" military investment stops at what the next month start converts to 7,000 (it only looked at the
///   current value, so two visits in one month overshot: s6 9,066, s18 8,015, s3 7,838 - 130-170k each).
///   P2 money legs follow the best East Asia trade loop (Norm2LoopNext). P3 declares no war (Gate1B). P7 under 3 rapid ships
///   saves for the ship (Norm2SavesForRapid, Gate3).
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private bool Norm2On => SpeedrunFlags.Norm2Fix && !Rich;

    /// <summary>Gold the last-mile pump leaves for trading.</summary>
    private const long Norm2PumpReserve = 40_000;

    /// <summary>Normal money: pour development into this port (80%+ share, nothing left to buy here) to cover the influence
    /// deficit at the next month start, when the sea area's free share is nearly gone or the deficit is small.</summary>
    private void Norm2Pump(int town, int region, int[] regionTowns, List<PortOrder> orders)
    {
        if (!Norm2On || _bs.Gold < Norm2PumpReserve + 20_000) return;
        int share = _planner.Share(town);
        if (share < 80 || AvailableShareRoom(town) >= 5) return;
        int deficit = 2000 - W.Forces[W.PlayerForceId].SeaAreaInfluence[region] - PendingInfluence(region);
        if (deficit <= 0 || (deficit > 300 && TotalAvailableShare(regionTowns) >= 60)) return;
        (int eco, int mil) = RichPumpDays(town, share, deficit);
        if (eco > 0 && W.Towns[town].EconomyDev < 9900)
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"NORM2 衝發展 eco({_bs.TownName(town)},缺{deficit})", maxBags: eco * 20, reserveGold: Norm2PumpReserve));
        if (mil > 0 && W.Towns[town].MilitaryDev < 9900 && !SpeedrunGuards.IsMilitaryInvestForbidden(town))
            orders.Add(NewOrder(town, OrderKind.InvestMil, $"NORM2 pump mil({_bs.TownName(town)},缺{deficit})", maxBags: mil * 20, reserveGold: Norm2PumpReserve));
        if (_log.Count < 4000 && eco + mil > 0) _log.Add($"[NORM2] d{_bs.ElapsedDays} pump {_bs.TownName(town)} region={region} deficit={deficit} eco={eco} mil={mil} gold={_bs.Gold:N0}");
    }

    private int[] _n2Loop = Array.Empty<int>();
    private long _n2LoopDay = -1000;
    /// <summary>Ports after the current one on the P2 loop, for the trade order of this visit (null: not a loop leg).</summary>
    private int[]? _n2Ahead;

    /// <summary>P2 money legs (the Hangzhou-Macau bounce and the trade fallback): next port on the best East Asia trade loop
    /// through ports we hold shares in (BestSaveLoop, re-chosen every 30 days as shares grow), trading for the ports ahead.
    /// The saving loop's model rates Hangzhou-Macau at about 1,500/day (both indices worn by the bounce) and the best loop
    /// at 5,500-6,200 once five or six ports are open (s11 d374-d541). -1 when off.</summary>
    private int Norm2LoopNext(int town)
    {
        _n2Ahead = null;
        if (!Norm2On) return -1;
        if (_bs.ElapsedDays - _n2LoopDay >= 30)
        {
            _n2Loop = BestSaveLoop(out double rate, EaTowns);
            _n2LoopDay = _bs.ElapsedDays;
            if (_log.Count < 4000) _log.Add($"[NORM2] d{_bs.ElapsedDays} P2 loop {string.Join("->", _n2Loop.Select(_bs.TownName))} est={rate:F0}/day");
        }
        if (_n2Loop.Length < 3) return -1; // a two-port loop is the old bounce
        int n = _n2Loop.Length, i = Array.IndexOf(_n2Loop, town);
        int next = i >= 0 ? _n2Loop[(i + 1) % n] : _n2Loop.OrderBy(t => _planner.Days(town, t)).First();
        int j = Array.IndexOf(_n2Loop, next);
        // only the next two ports: the executor keeps any cargo some port ahead pays more for, and over a 6-7 port loop that
        // carried the whole hold for 30 days without a sale (s11 d440-d468)
        _n2Ahead = Enumerable.Range(0, Math.Min(2, n - 1)).Select(k => _n2Loop[(j + k) % n]).ToArray();
        return next;
    }

    /// <summary>P7 under 3 rapid-fire ships: no development pumping for North Sea influence (the shipyard's 7,000 and the refit
    /// or hull come first). With 2 rapid ships and no free share left, every 80k went into Nantes/Lubeck military for a few
    /// points and no hull was ever affordable (v2 s1: d2322-d4134); 3 rapid ships can hunt and siege for shares instead.</summary>
    private bool Norm2SavesForRapid => Norm2On && _phase == 7 && CountRapidGunShips() < 3;

    /// <summary>Hangzhou's military investment to 7,000: stop at what the next month start converts to 7,000.</summary>
    private string HangzhouYardWhy(string normal) => Norm2On ? $"NORM2 yard 7000 (Hangzhou, now {W.Towns[54].MilitaryDev})" : normal;
}
