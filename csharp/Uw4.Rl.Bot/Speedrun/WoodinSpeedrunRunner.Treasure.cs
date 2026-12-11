using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_TREASURE: Indian Ocean equipment-treasure intel chain (docs/claude_line/F_寶物情報鏈.md).
/// Core facts used: treating the whole tavern (0 days, E/25+100 gold) flags the lowest-BonusValue unfound region-3 item
/// as heard when no other region-3 item is heard-but-unfound and hero SeaExp+TradeExp &gt;= Bonus*250 (no RNG);
/// a sea search within the radius of a heard item takes it (0 days, no RNG); a guild buys it for base*(80+acc/50)/100.
/// Hero exp is 6,000 at the start, so P0 reaches #36 (already heard) and #53 only; P4 (hero 15k+) takes #28 -> #60 -> #110.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private int _treasureAfterPort = -1;
    private bool _treasureLegOpen;
    private bool _treasureQuit;

    /// <summary>Last chain index pursued: flag 1 = P0 only (#36, #53), 2 = P4 up to #110.
    /// (#71 at the north end of the Red Sea was tried: s11 Karachi -> #71 took 138 days of headwind and Aden resupply loops.)</summary>
    private static int TreasureLimit => SpeedrunFlags.Treasure == 1 ? 1 : 4;

    private int NextTreasure()
    {
        foreach (int i in TreasureChain.Items)
            if ((W.Items[i].Flags & 2) == 0) return i;
        return -1;
    }

    private bool TreasureHeard(int item) => (W.Items[item].Flags & 1) != 0;

    private bool TreasureExpOk(int item) => (long)W.PlayerPerson.SeaExp + W.PlayerPerson.TradeExp >= W.Items[item].BonusValue * 250L;

    private bool IndiaTavern(int town)
        => town >= 0 && Array.IndexOf(IndiaTowns, town) >= 0 && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0
            && (W.Towns[town].TownFlags & 4) == 0;

    /// <summary>P4 port after each item (a tavern to hear the next one; the last one goes on to Socotra for P5).</summary>
    private int TreasureP4After(int item) => item switch
    {
        28 => 41,
        60 => 38,
        53 => 42,
        _ => 76,
    };

    private bool TreasureWanted(int item)
        => SpeedrunFlags.Treasure > 0 && !_treasureQuit && item >= 0 && Array.IndexOf(TreasureChain.Items, item) <= TreasureLimit;

    /// <summary>Keeps P4 open while the chain still has a leg to sail (checked on arrival and after a find at sea).</summary>
    private bool TreasureP4Pending()
    {
        int it = NextTreasure();
        if (SpeedrunFlags.Treasure < 2 || !TreasureWanted(it)) return false;
        if (TreasureHeard(it)) return true;
        return _treasureLegOpen && TreasureExpOk(it);
    }

    /// <summary>
    /// Called while planning a P0/P4 stop, before trade and departure. Returns the item to sea-search on departure (-1 = none);
    /// queues the tavern treat when the item is not heard yet and moves nextDest to the port after the find.
    /// </summary>
    private int PlanTreasureLeg(int town, List<PortOrder> orders, ref int nextDest, bool p4Free)
    {
        int it = NextTreasure();
        if (!TreasureWanted(it)) { _treasureLegOpen = false; return -1; }
        bool heard = TreasureHeard(it);
        if (!heard && !(IndiaTavern(town) && TreasureExpOk(it))) { _treasureLegOpen = false; return -1; }

        int after = -1;
        if (_phase == 0)
        {
            // Muscat -> Red Sea mouth runs into the Jul-Dec climate layer headwind (s6 left d179: 110 days); only leave before mid-June
            // (a sail-flip remodel queued in this stop takes ~7 days per ship).
            int leaveDay = Uw4.Core.Time.Calendar.At(W.WorldTick).DayIndex % 365 + 7 * orders.Count(o => o.Kind == OrderKind.RemodelShip);
            if (it == 36 && town is 40 or 39 or 76 && ReadyToLeaveGulf() && leaveDay <= 165) after = 42;
            else if (it == 53 && town == 42 && nextDest == 44) after = 44;
        }
        else if (_phase == 4 && p4Free && SpeedrunFlags.Treasure >= 2)
        {
            // Manual legs in the Jul-Dec climate layer crawl at 40-70 px/day here (s14 Basra -> #110 from late July: 174 days of
            // Muscat resupply loops); s11 ran the chain mid-Dec..Feb fine. Start a leg only from mid-Dec to mid-June, else drop the chain.
            int doy = Uw4.Core.Time.Calendar.At(W.WorldTick).DayIndex % 365;
            if (doy <= 165 || doy >= 340) after = TreasureP4After(it);
            else { _treasureQuit = true; _treasureLegOpen = false; return -1; }
        }
        if (after < 0) return -1;

        if (!heard) orders.Add(NewOrder(town, OrderKind.TreatAll, $"請全場喝酒聽#{it}情報"));
        _activeSearchItem = it;
        _searchTries = 0;
        _treasureAfterPort = after;
        _treasureLegOpen = _phase == 4;
        nextDest = after;
        return it;
    }

    /// <summary>Sell owned chain items at any guild stop (all phases).</summary>
    private void QueueTreasureSale(int town)
    {
        if (SpeedrunFlags.Treasure <= 0 || town < 0 || (W.Towns[town].FacilityBitmask & (1u << 5)) == 0) return;
        if (!TreasureChain.Items.Any(OwnsItem)) return;
        _port.Prepend(NewOrder(town, OrderKind.GuildSellItem, "公會賣寶物"));
        if (_log.Count < 8000)
            _log.Add($"[寶物] d{_bs.ElapsedDays} {_bs.TownName(town)} 賣 {string.Join(",", TreasureChain.Items.Where(OwnsItem).Select(i => "#" + i))} gold={_bs.Gold:N0}");
    }
}
