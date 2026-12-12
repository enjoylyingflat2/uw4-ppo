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

    /// <summary>UW4SR_KNIFE=1 answers the New World #187 chain (E183, E185, E187) with (0,2,1) so E187 hands over #173 at once
    /// (no E188 Portobelo round trip), then enters the Veracruz gate in the same stop (ruin 20; E121 fires on the way back to the street).</summary>
    public static readonly bool KnifeSheath = Env("UW4SR_KNIFE") == "1";

    /// <summary>UW4SR_P8_FAST=1: P8 squeezes every #18/#19 port only down to a common keep level (the capital to its fleet floor),
    /// so the force keeps its towns (no 10-round buy-back, no sieges of ports it left), then one or two naval victories
    /// (-2% at every port within 3,333px, no floor) dissolve it in one go. Engages per force only with 2x the keep-level
    /// squeeze (+200k) in hand; until then the old P8 logic runs. Default off.</summary>
    public static readonly bool NewWorldFast = Env("UW4SR_P8_FAST") == "1";

    /// <summary>UW4SR_P8_KEEP=N: share P8_FAST leaves the force in each non-capital port (default 2).</summary>
    public static readonly int NewWorldFastKeep = int.TryParse(Env("UW4SR_P8_KEEP"), out int k) ? k : 2;

    /// <summary>UW4SR_P8_ECON=1 (with P8_FAST): P8 money plan. Squeeze with the cheaper of commercial (E/2) and military (M/2)
    /// investment; #18 (no in-port buy-back) is swept pay-as-you-go, #19 engages at 1.2x the keep-level bill + 200k; the #187
    /// chain no longer holds the #19 war when New World influence is below 1,000 (it runs after #19 falls); full resupply at
    /// every P8 departure; repair at the nearest open shipyard; never siege a port a peaceful force shares (Jamaica). Default off.</summary>
    public static readonly bool NewWorldEcon = Env("UW4SR_P8_ECON") == "1";

    /// <summary>UW4SR_P8_V2=1: P8 #18/#19 campaign rewritten (WoodinSpeedrunRunner.P8V2.cs): cheaper palace bag, #18 pay-as-you-go
    /// to a keep level, #19 taken port by port to 0% with a truce pause at its keep level, hunts only for beatable fleets, hops
    /// that keep failing are skipped for a while. Implies the P8_ECON resupply/repair/kite-cap/#187-chain rules. Default off.</summary>
    public static readonly bool NewWorldV2 = Env("UW4SR_P8_V2") == "1";

    /// <summary>UW4SR_NAVAL_V2=1: "never lose a ship" naval mode for the pure rapid-fire kite phases (P8/P9): no boarding,
    /// fight only when our flagship outranges the enemy flagship, keep every ship outside each heavy gun's range (+8px),
    /// leave when one of our ships drops under 40% hull; in New World combat ports fill the flagship gun rooms and give every
    /// rapid-fire escort an officer captain (range 86 -> 99/100, reload 51 -> ~42 frames). Default off.</summary>
    public static readonly bool NavalV2 = Env("UW4SR_NAVAL_V2") == "1";

    /// <summary>UW4SR_START_GOLD=N sets the treasury once at the start (diagnostic: how much of the bot's time is money). Default off.</summary>
    public static readonly uint StartGold = uint.TryParse(Env("UW4SR_START_GOLD"), out uint g) ? g : 0;

    /// <summary>UW4SR_DUMP_PHASES=dir: write a resumable snapshot s&lt;seed&gt;_p&lt;phase&gt;.json on first entry to each phase (dev benchmark only).</summary>
    public static readonly string DumpPhasesDir = Env("UW4SR_DUMP_PHASES");

    /// <summary>UW4SR_RESUME_GOLD=N sets the treasury when resuming a phase snapshot (diagnostic). Default off.</summary>
    public static readonly uint ResumeGold = uint.TryParse(Env("UW4SR_RESUME_GOLD"), out uint rg) ? rg : 0;

    /// <summary>UW4SR_SAVE_GOLD=N: before the Atlantic crossing (P8 start) run a dedicated North Sea trade loop until the treasury
    /// reaches N or UW4SR_SAVE_MAXDAYS (default 900) days have passed (WoodinSpeedrunRunner.Save.cs). Default off.</summary>
    public static readonly uint SaveGold = uint.TryParse(Env("UW4SR_SAVE_GOLD"), out uint sg) ? sg : 0;

    /// <summary>UW4SR_RICH=1: rich-player play when the treasury is huge (5M+; meant for UW4SR_START_GOLD=99990000):
    /// no trading, influence bought by pouring development into owned ports, no war on Africa's #12 (WoodinSpeedrunRunner.Rich.cs). Default off.</summary>
    public static readonly bool Rich = Env("UW4SR_RICH") == "1";

    public static readonly int SaveMaxDays = int.TryParse(Env("UW4SR_SAVE_MAXDAYS"), out int sd) ? sd : 900;

    /// <summary>UW4SR_SAVE_CARGO (cloud-exp, bits, default 0): saving visits at a yard fill every ship to 5 cargo rooms from extra
    /// (21/22) and supply rooms above 2 (1); buy a North Sea carrack (type 7, 4 cargo + 1 extra) when under 5 ships (2); after
    /// the saving, turn those rooms back (4).</summary>
    public static readonly int SaveCargo = int.TryParse(Env("UW4SR_SAVE_CARGO"), out int sc) ? sc : 0;

    /// <summary>UW4SR_NAV_FIX=1, every phase: when a fleet marker sits on the destination port, clicking it on the route map
    /// opens the overlap menu instead of the town panel, so Core refuses the auto-sail confirm. The fix picks the town from
    /// that menu and confirms; if that still fails it points the navigator at the order's port before going manual.
    /// Without it the fleet sails for the previous leg's destination, the port it just left, and docks there again.
    /// Default off (the saving loop always has it: SpeedrunPortExecutor.DestOnAutoSailFail).</summary>
    public static readonly bool NavFix = Env("UW4SR_NAV_FIX") == "1";

    /// <summary>UW4SR_AFRICA_FIX=1: legs inside Africa (Luanda -> Cape Town against the north wind) no longer turn back just because
    /// water and food run out before the port: running dry only adds fatigue (+3/day), so the leg goes on while fatigue stays
    /// below the limit (not after the fleet got stuck on the leg). Long African legs always detour to the Kalibib supply village,
    /// docked with the v11b fix and without the 180-day ban after a miss. With Sofala or Cape Town closed by war, P5 invests in
    /// West Africa (as UW4SR_WAF11). Default off.</summary>
    public static readonly bool AfricaFix = Env("UW4SR_AFRICA_FIX") == "1";

    /// <summary>UW4SR_EARLY_FIX=1: early-game (P0-P7) time savers, docs/claude_line/AB_前段修正.md. Default off.</summary>
    public static readonly bool EarlyFix = Env("UW4SR_EARLY_FIX") == "1";

    /// <summary>UW4SR_LATE_FIX=1, P8/P9 only (docs/claude_line/AA_後段修正.md): P8 refuses #18/#19 truce offers, sends every war
    /// letter in one guild visit and otherwise declares on contact at sea, skips supply villages; P8/P9 legs are committed; P9
    /// docks at an enemy-held African port when every port ahead is one (normal s3 looped Luanda/Sao Tome to day 8,000) and
    /// sails home to Basra in long legs. Default off.</summary>
    public static readonly bool LateFix = Env("UW4SR_LATE_FIX") == "1";

    /// <summary>UW4SR_NAVAL_FIX=1, P2 battles only (Saeki; in P6/P7 it cost 60-84 days) (docs/claude_line/AD_佐伯一戰.md): an enemy stack that sits
    /// still (a fleet docked at a pier, Saeki at Manila/Macau) is shot from anchor just outside its heavy guns (their range + 6,
    /// 77px for Saeki) instead of the 84px orbit that drifted past the 192px battle boundary (Core: our retreat). Default off.</summary>
    public static readonly bool NavalFix = Env("UW4SR_NAVAL_FIX") == "1";

    /// <summary>UW4SR_NAVAL_STATION=N: NAVAL_FIX station distance in px (0 = default, the enemy heavy-gun range + 6).</summary>
    public static readonly int NavalStation = int.TryParse(Env("UW4SR_NAVAL_STATION"), out int ns) ? ns : 0;

    /// <summary>UW4SR_SAIL_FIX=1 (docs/claude_line/AC_開船速度.md): near the coast steer the best velocity-made-good heading, not
    /// straight into the wind; end the path on the port's dock point (the last A* tile can sit just outside Core's dock ring);
    /// rich: fill the main-sail cabins early (auto-move speed counts them); steer by hand when that beats auto-move;
    /// no inn rest or village stop for fatigue unless it would near 100 on the next leg; keep sailing on an empty hold on any
    /// long leg while fatigue stays below 85 (as AFRICA_FIX). Default off.</summary>
    public static readonly bool SailFix = Env("UW4SR_SAIL_FIX") == "1";

    /// <summary>UW4SR_LOOP_FIX=1 (docs/claude_line/AE_迴圈修正.md): strategy-loop fixes. P2 rich: no Hangzhou &lt;-&gt; Macau bounce
    /// once Hangzhou has refit what it can; P7 (and P5 rich): dock at a quest port held 100% by a force at war (Core lets any
    /// port be docked, only the bot refused), P7 tries a truce instead of hunting it open and skips an angry transit port;
    /// P8: sail to the New World yard only with the gold that visit can spend; plus one loop guard: 120 days of docking in at
    /// most 3 ports with no progress is logged and, in rich play, redirects the next departure. Default off.</summary>
    public static readonly bool LoopFix = Env("UW4SR_LOOP_FIX") == "1";

    /// <summary>UW4SR_P8W_FIX=1 (docs/claude_line/AF_新大陸戰爭.md): P8 New World war. No village detour after #192; rich: a yard
    /// trip only under 60% hull, and a port with squeeze work is worked before it; hunts meet a fleet before it reaches its
    /// destination port and skip fleets that would dock first. Default off.</summary>
    public static readonly bool P8wFix = Env("UW4SR_P8W_FIX") == "1";

    /// <summary>UW4SR_NORM_FIX=1 (docs/claude_line/AG_正常資金.md), normal money only (no effect while Rich): with UW4SR_SAVE_GOLD,
    /// P8 starts with 3 rapid ships and refits the 4th at a North Sea yard out of the savings (P7 waited 120-990 days for it),
    /// and the #192 pickup sails back into the North Sea so the saving loop always runs (with truce letters to P7's wars);
    /// P7 no longer books refit money for ships it does not have; P5 docks at a Sofala held by #12 at war (as rich play). Default off.</summary>
    public static readonly bool NormFix = Env("UW4SR_NORM_FIX") == "1";

    /// <summary>UW4SR_NORM3_FIX=1 (docs/claude_line/AI_正常資金3.md), with NORM_FIX, normal money only: P7 with under 3 rapid ships
    /// (and 4+ ships) saves for the next one and sails to a yard to refit it. Default off.</summary>
    public static readonly bool Norm3Fix = Env("UW4SR_NORM3_FIX") == "1";

    /// <summary>UW4SR_NORM4_FIX=1: North Sea trade planning and pirate avoidance for normal-money Woodin. Default off.</summary>
    public static readonly bool Norm4Fix = Env("UW4SR_NORM4_FIX") == "1";

    /// <summary>UW4SR_P8S_FIX=1 (docs/claude_line/AK_正常資金新大陸.md), normal money only: P8 war on sight. Sailing in the New
    /// World with #18/#19 at peace, a beatable fleet of theirs within UW4SR_P8P_SIGHT px is hunted and war declared on contact;
    /// in port the declaring hunt looks across the New World; fatigue does not hold back P8 hunts. Default off.</summary>
    public static readonly bool P8sFix = Env("UW4SR_P8S_FIX") == "1";
    /// <summary>UW4SR_P9S_FIX=1: P8+ homeward, a siege that opened the enemy port we were heading to docks there
    /// instead of turning back to the nearest safe port (s11: Sofala opened, bot sailed 20 days back to Cape Town).</summary>
    public static readonly bool P9sFix = Env("UW4SR_P9S_FIX") == "1";
    /// <summary>UW4SR_P5H_FIX=1 (docs/claude_line/AQ item 1): P5 does not send a declare-war hunt on #11 while at war with #11.</summary>
    public static readonly bool P5hFix = Env("UW4SR_P5H_FIX") == "1";
    /// <summary>UW4SR_P8Y_FIX=1 (docs/claude_line/AQ item 5): the New World rebuild skips a shipyard on the 60-day avoid list.</summary>
    public static readonly bool P8yFix = Env("UW4SR_P8Y_FIX") == "1";
    /// <summary>UW4SR_P8B_FIX=1 (docs/claude_line/AQ item 4): at war with #19 while saving, fill a held port to 100% if one visit pays.</summary>
    public static readonly bool P8bFix = Env("UW4SR_P8B_FIX") == "1";
    /// <summary>UW4SR_P9_AUTO=1 (docs/claude_line/AR item 1): P9 India legs may use Core auto-move (straight to the goal if routed).</summary>
    public static readonly bool P9Auto = Env("UW4SR_P9_AUTO") == "1";
    /// <summary>UW4SR_P9_AUTO2=1: the P9 ending leg back to Basra may use Core auto-move as well.</summary>
    public static readonly bool P9Auto2 = Env("UW4SR_P9_AUTO2") == "1";
    /// <summary>UW4SR_P9_SEARCH78=1 (docs/claude_line/AS item 1): search #195 from Madras when Masulipatam has no auto-move route.</summary>
    public static readonly bool P9Search78 = Env("UW4SR_P9_SEARCH78") == "1";

    // ───────── P8 tuning knobs (UW4SR_P8P_<NAME>), for the offline parameter search (tools/claude_line/optuna_p8.py) ─────────
    // Defaults are the hand-set values, so with none set the bot plays exactly as before. docs/claude_line/W_參數搜尋.md.

    /// <summary>Rich P8 (P8Rich) starts at this much gold...</summary>
    public static readonly long P8RichOn = (long)P8P("RICH_ON", 1_000_000);
    /// <summary>...and stays on down to this much.</summary>
    public static readonly long P8RichOff = (long)P8P("RICH_OFF", 300_000);
    /// <summary>Rapid-fire ships rich P8 fights with (healthy), and with which the rebuild no longer detours to the yard.</summary>
    public static readonly int P8RichRapid = (int)P8P("RICH_RAPID", 2);
    /// <summary>Fleet size under which P8 rebuilds (buys ships), also the size the rich campaign fights on with.</summary>
    public static readonly int P8RebuildShips = (int)P8P("REBUILD_SHIPS", 4);
    /// <summary>Lowest hull ratio of any ship at which P8 V2/rich still hunts and sieges.</summary>
    public static readonly double P8HealthyHull = P8P("HEALTHY_HULL", 0.80);
    /// <summary>A port with an enemy fleet within this many px is "guarded" (swept last, capital not squeezed).</summary>
    public static readonly double P8GuardDist = P8P("GUARD_DIST", 400);
    /// <summary>Hunt targets up to this power ratio (enemy / ours); the kite cap is this + 0.2.</summary>
    public static readonly double P8HuntRatio = P8P("HUNT_RATIO", 2.0);
    /// <summary>Same for the finishing hunts (every port at its keep level).</summary>
    public static readonly double P8FinishRatio = P8P("FINISH_RATIO", 3.0);
    /// <summary>Rich P8: search radius (px) for a fleet to declare war on by contact.</summary>
    public static readonly double P8DeclareDist = P8P("DECLARE_DIST", 1800);
    /// <summary>Rich P8: search radius (px) for the finishing hunts.</summary>
    public static readonly double P8FinishDist = P8P("FINISH_DIST", 2600);
    /// <summary>Hunts from the same port that never reached a battle before hunting from elsewhere.</summary>
    public static readonly int P8DryHunts = (int)P8P("DRY_HUNTS", 2);
    /// <summary>P8/P9 (pure rapid kite): engage a non-kite battle with this power edge (other phases keep 1.8).</summary>
    public static readonly double P8Engage = P8P("ENGAGE", 1.8);
    /// <summary>P8/P9 (pure rapid kite): leave a battle when our flagship's hull drops under this (other phases keep 0.4).</summary>
    public static readonly double P8RetreatHull = P8P("RETREAT_HULL", 0.4);
    /// <summary>Bounded fallback: misses in a row on one target before it is banned...</summary>
    public static readonly int P8FbMisses = (int)P8P("FB_MISSES", 2);
    /// <summary>...for this many days.</summary>
    public static readonly int P8FbBan = (int)P8P("FB_BAN", 60);
    /// <summary>P8S: sight radius (px) at sea for war on contact with a fleet of #18/#19 at peace.</summary>
    public static readonly double P8Sight = P8P("SIGHT", 1200);
    /// <summary>P8S: search radius (px) in port for a fleet to declare war on by contact (P8DeclareDist without P8S).</summary>
    public static readonly double P8sDeclareDist = P8P("S_DECLARE_DIST", 6000);

    private static double P8P(string name, double fallback)
        => double.TryParse(Env("UW4SR_P8P_" + name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : fallback;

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
