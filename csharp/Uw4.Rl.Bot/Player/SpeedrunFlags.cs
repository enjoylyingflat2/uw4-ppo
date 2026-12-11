namespace Uw4.Bot.Player;

/// <summary>
/// Woodin speedrun experiment switches (env vars), so one Colab package can run several variants side by side.
/// Defaults reproduce the current champion; flip a default only after a 32-seed comparison.
/// </summary>
public static class SpeedrunFlags
{
    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    /// <summary>UW4SR_KITE: comma list of phases (besides 8/9, which always use it) that fight with the P8 pure rapid-fire kite
    /// (PureRapidKite, orbit 74 / threat 60, 1,500-step stalemate retreat). Default: none (= v10d). Candidate: "6" (P6 Pasha #44 hunt).</summary>
    public static readonly HashSet<int> KitePhases = ParsePhases(Env("UW4SR_KITE"), "none");

    /// <summary>UW4SR_VILLAGE=1 turns on the v11b supply-village docking fix (start the give-up clock only inside the dock ring,
    /// 180-day cooldown on failure, low-stores divert to nearest port, 6px heading probe near the village). Default off (= v10d).</summary>
    public static readonly bool VillageFix = Env("UW4SR_VILLAGE") == "1";

    /// <summary>UW4SR_WAF11=1 turns on v11b P5 West-Africa direct war on #11 (westAvailNow &lt; 15) and the reachable West-Africa pool when the Cape is blocked. Default off (= v10d).</summary>
    public static readonly bool WestAfrica11 = Env("UW4SR_WAF11") == "1";

    /// <summary>UW4SR_P8_RECOVERY=0 restores v10d's Atlantic cargo floor and trade fallback.</summary>
    public static readonly bool NewWorldRecovery = Env("UW4SR_P8_RECOVERY") is "" or "1";

    /// <summary>UW4SR_P8_TRADE_BOUNCE=0 restores v10e's Caribbean trade departures.</summary>
    public static readonly bool NewWorldTradeBounce = Env("UW4SR_P8_TRADE_BOUNCE") is "" or "1";

    /// <summary>UW4SR_START_GOLD (R29 diagnostic only, never a champion default): when set, the player treasury is set to this
    /// value once at the Basra opening, the same way the owner's 99,990,000 test game did. Default empty = untouched.</summary>
    public static readonly long StartGold = long.TryParse(Env("UW4SR_START_GOLD"), out long g) ? g : -1;

    /// <summary>UW4SR_NW19FIRST=1 (R29 B): in P8 squeeze/destroy Escante #19 before Maldonado #18, the order the owner used
    /// (12/11 run: #19 gone d1776, #18 d1877), and drop the "finish #187 before war on #19" detour. Default off (= v10f).</summary>
    public static readonly bool NewWorld19First = Env("UW4SR_NW19FIRST") == "1";

    /// <summary>UW4SR_FLEET5=1 (R30): from phase UW4SR_FLEET_PHASE (default 3) on, at any shipyard port with gold &gt;= UW4SR_FLEET5_GOLD
    /// (default 600,000), buy a ship (type UW4SR_FLEET5_TYPE, default 15, else the dearest affordable) whenever the fleet has fewer
    /// than 5 ships, and put cannon #5 on any ship that already has 3+ gun rooms. Rich runs lost 2 traders in SE Asia and sailed
    /// P4-P7 with 3 ships. Default off (= v10f).</summary>
    public static readonly bool Fleet5 = Env("UW4SR_FLEET5") == "1";
    public static readonly long Fleet5Gold = long.TryParse(Env("UW4SR_FLEET5_GOLD"), out long fg) ? fg : 600000;
    public static readonly int Fleet5Type = int.TryParse(Env("UW4SR_FLEET5_TYPE"), out int ft) ? ft : 15;
    public static readonly int FleetPhase = int.TryParse(Env("UW4SR_FLEET_PHASE"), out int fp) ? fp : 3;

    /// <summary>UW4SR_SUPPLY_DAYS=N (R30): at shipyard ports from phase UW4SR_FLEET_PHASE on, convert cargo rooms to supply rooms
    /// until the fleet's supply holds N days at required crew x1.2, keeping UW4SR_CARGO_KEEP (default 2) cargo rooms per ship.
    /// Rich runs sailed with 13-15 days and made 28-201 emergency diversions per run. Default 0 = off (= v10f).</summary>
    public static readonly int SupplyDays = int.TryParse(Env("UW4SR_SUPPLY_DAYS"), out int sd) ? sd : 0;
    public static readonly int CargoKeep = int.TryParse(Env("UW4SR_CARGO_KEEP"), out int ck) ? ck : 2;

    /// <summary>UW4SR_P8_SIEGE_OPEN=1 (R30): in P8, when every Caribbean port of the target force is locked (no free slot, e.g. Jamaica
    /// shared 19=64%/18=32%), siege it before hunting fleets. A won siege takes 12/n from each owner and gives the player a 10% slot
    /// (Core NpcFleetRules.TownCaptured), so the port can then be squeezed by investing; a hunt only takes 2%. Shared ports count.
    /// Default off (= v10f).</summary>
    public static readonly bool NewWorldSiegeOpen = Env("UW4SR_P8_SIEGE_OPEN") == "1";
    /// <summary>UW4SR_P8_SIEGE_EAGER=1 (R38): with P8_SIEGE_OPEN, siege a locked Caribbean port of the target force as soon as
    /// we are not squeezing this visit, instead of only when every remaining port is locked. Rich s1 left Jamaica (44% #18, locked)
    /// until d2141 while the capital sat at its floor for ~60 days.</summary>
    public static readonly bool P8SiegeEager = Env("UW4SR_P8_SIEGE_EAGER") == "1";

    /// <summary>UW4SR_ATL_DIRECT=1 (R30): in P8, sail straight from Europe/West Africa to St John's #63 when the fleet's supply
    /// (at current crew) covers 1.3x the estimated leg + 4 days, the way the owner went Nantes -> St John's in 26 days. The default
    /// Lisbon -> Canaries -> Cape Verde -> Cayenne chain took a 131-day median and looped at Cayenne. Default off (= v10f).</summary>
    public static readonly bool AtlanticDirect = Env("UW4SR_ATL_DIRECT") == "1";

    /// <summary>UW4SR_P9_TRUCE=1 (R30): on the P9 way home through Africa, send a guild truce to every force at war with us that
    /// holds an East-African port exclusively, and if the Africa route would turn back (all hubs ahead hostile), sail straight to
    /// Socotra/Muscat/Basra when supply covers 1.3x the leg + 4 days. Rich runs looped Cape Town <-> Luanda for 4,000+ days.
    /// <summary>R30: water target (days at required crew) for the P8 Atlantic supply refit; 0 keeps the old 25-day target.
    /// Basis: Cape Verde -> Cayenne took 31-35 days and Cayenne -> St John's 37-41 days in rI logs, so 25 days bounced fleets back.</summary>
    public static readonly int AtlanticDays = int.TryParse(Env("UW4SR_ATL_DAYS"), out int ad) ? ad : 0;
    /// <summary>R31: gold at which a normal-money P8 run strikes #19 in stages (port by port) instead of waiting for the whole
    /// squeeze cost, which grows with #19 and is never caught at ~1,100 gold a day; 0 keeps the old all-at-once war chest.</summary>
    public static readonly long P8Stage = long.TryParse(Env("UW4SR_P8_STAGE"), out long ps) ? ps : 0;
    /// <summary>R32: before crossing to the New World, trade a North Sea 2-port loop until gold reaches this (0 = off).</summary>
    public static readonly long P8Earn = long.TryParse(Env("UW4SR_P8_EARN"), out long pe) ? pe : 0;
    public static readonly int P8EarnMaxDays = int.TryParse(Env("UW4SR_P8_EARN_MAXD"), out int pem) ? pem : 900;
    /// <summary>R32: squeeze a New World force's shares in any non-New-World port we stand in (stops the 71-69-Cape Verde bounce).</summary>
    public static readonly bool P8Fix = Env("UW4SR_P8_FIX") == "1";
    /// <summary>R32: leave Africa once E107 is done; fetch #194 on the way to India in P9 (the owner took #194 last).</summary>
    /// <summary>UW4SR_AUTO_DEST_FIX=N：從 Phase N 起，自動移動選港時先設好導航目的地（1＝全程；空＝關）。</summary>
    public static readonly int AutoDestFixFrom = int.TryParse(Env("UW4SR_AUTO_DEST_FIX"), out int adf) ? adf : int.MaxValue;
    /// <summary>目前速通階段（runner 每步更新，給 port executor 等看）。</summary>
    public static int CurrentPhase;
    public static readonly bool ChainAngry = Env("UW4SR_CHAIN_ANGRY") == "1";
    public static readonly bool HopFix = Env("UW4SR_HOP_FIX") == "1";
    public static readonly bool Defer194 = Env("UW4SR_DEFER194") == "1";
    /// <summary>R33: P8 sink escorts first so a whole fleet dies (lowers the capital floor). 1 = all P8 battles, 2 = only while finishing the last port.</summary>
    public static readonly int P8Wipe = int.TryParse(Env("UW4SR_P8_WIPE"), out int pw) ? pw : 0;
    /// <summary>R33: P8 hunt any nearby fleet of the target force whenever healthy and not investing this visit (each win is -2% at every warring port).</summary>
    public static readonly bool P8HuntAggr = Env("UW4SR_P8_HUNT_AGGR") == "1";
    /// <summary>R31: P7 anti-stall (Iberia trade never targets a North Sea port; war allowed when the North Sea has no free share).</summary>
    public static readonly bool P7Unstick = Env("UW4SR_P7_UNSTICK") == "1";
    public static readonly bool P5Dbg = Env("UW4SR_P5_DBG") == "1";
    public static readonly bool P5Fix = Env("UW4SR_P5_FIX") == "1";
    /// Default off (= v10f).</summary>
    public static readonly bool P9Truce = Env("UW4SR_P9_TRUCE") == "1";

    private static HashSet<int> ParsePhases(string spec, string fallback)
    {
        if (string.IsNullOrWhiteSpace(spec)) spec = fallback;
        var set = new HashSet<int>();
        if (spec.Trim() == "none") return set;
        foreach (string part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(part, out int p)) set.Add(p);
        return set;
    }
}
