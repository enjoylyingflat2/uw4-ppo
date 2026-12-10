import sys
from pathlib import Path
B = Path("/home/claude/enjoylyingflat2/uw4-ppo/csharp/Uw4.Rl.Bot")
T = "Uw4.Bot.Player.Tun"
P = [
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "if (_bs.Gold >= 320000 || _bs.ElapsedDays >= 1150)", f"if (_bs.Gold >= {T}.L(\"G1B_P3_GOLD\", 320000) || _bs.ElapsedDays >= {T}.L(\"G1B_P3_DAY\", 1150))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "int fatigueLimit = combatMode ? 20 : (seaWarMode ? 25 : 35);", f"int fatigueLimit = combatMode ? {T}.I(\"G1B_FAT_COMBAT\", 20) : (seaWarMode ? {T}.I(\"G1B_FAT_WAR\", 25) : {T}.I(\"G1B_FAT_IDLE\", 35));"),
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "if ((_planner.Share(town) > 0 || contractedHere) && _bs.Gold >= 55000)", f"if ((_planner.Share(town) > 0 || contractedHere) && _bs.Gold >= {T}.L(\"G1B_SEA_ECO_GOLD\", 55000))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "(seaInf >= 1450 && _bs.Gold >= 200000))", f"(seaInf >= 1450 && _bs.Gold >= {T}.L(\"G1B_SEA_MIL_RICH\", 200000)))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "&& !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _bs.Gold >= 95000)", f"&& !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _bs.Gold >= {T}.L(\"G1B_SEA_MIL_GOLD\", 95000))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "TotalAvailableShare(EaTowns) < 15) && _bs.Gold >= 95000)", f"TotalAvailableShare(EaTowns) < 15) && _bs.Gold >= {T}.L(\"G1B_EA_MIL_GOLD\", 95000))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "rapidShips < 3 && _bs.Gold >= 165000)", f"rapidShips < 3 && _bs.Gold >= {T}.L(\"G1B_RAPID_GOLD\", 165000))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate1B.cs", "if ((_planner.Share(town) > 0 || contractedEa) && _bs.Gold >= 65000)", f"if ((_planner.Share(town) > 0 || contractedEa) && _bs.Gold >= {T}.L(\"G1B_EA_ECO_GOLD\", 65000))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate2.cs", "(_planner.Share(town) > 0 || contractedHere) && _bs.Gold >= 60000)", f"(_planner.Share(town) > 0 || contractedHere) && _bs.Gold >= {T}.L(\"G2_AF_ECO_GOLD\", 60000))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate2.cs", "int minMilShare = hasHighShareMilPort ? 65 : 35;", f"int minMilShare = hasHighShareMilPort ? 65 : {T}.I(\"G2_MILSHARE_LO\", 35);", 2),
 ("Speedrun/WoodinSpeedrunRunner.Gate2.cs", "&& !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _bs.Gold >= 75000)", f"&& !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _bs.Gold >= {T}.L(\"G2_AF_MIL_GOLD\", 75000))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate3.cs", "long upgradeGoldMin = has3GunNonRapid ? 85000 : 155000;", f"long upgradeGoldMin = has3GunNonRapid ? {T}.L(\"G3_UPG_LO\", 85000) : {T}.L(\"G3_UPG_HI\", 155000);"),
 ("Speedrun/WoodinSpeedrunRunner.Gate3.cs", "(rapidShips < targetRapid && (_bs.Gold >= 260000 || _bs.ShipCount < 5));", f"(rapidShips < targetRapid && (_bs.Gold >= {T}.L(\"G3_REBUILD5_GOLD\", 260000) || _bs.ShipCount < 5));"),
 ("Speedrun/WoodinSpeedrunRunner.Gate3.cs", "int minNsMilShare = hasHighNsMil ? 50 : 25;", f"int minNsMilShare = hasHighNsMil ? 50 : {T}.I(\"G3_MILSHARE_LO\", 25);"),
 ("Speedrun/WoodinSpeedrunRunner.Gate3.cs", "((roomHere >= 3 || declaredWarHere) && _bs.Gold >= 60000 || ecoDevBoost)", f"((roomHere >= 3 || declaredWarHere) && _bs.Gold >= {T}.L(\"G3_NS_ECO_GOLD\", 60000) || ecoDevBoost)"),
 ("Speedrun/WoodinSpeedrunRunner.Gate4.cs", "long warChestGoal = tf == 18 ? Math.Min(550_000L, squeezeCost + 60_000L) : Math.Min(2_400_000L, squeezeCost + 200_000L);", f"long warChestGoal = tf == 18 ? Math.Min({T}.L(\"G4_WC18_CAP\", 550_000L), squeezeCost + {T}.L(\"G4_WC18_MARGIN\", 60_000L)) : Math.Min({T}.L(\"G4_WC19_CAP\", 2_400_000L), squeezeCost + {T}.L(\"G4_WC19_MARGIN\", 200_000L));"),
 ("Speedrun/WoodinSpeedrunRunner.Gate4.cs", "_bs.Gold < Math.Min(220_000L, squeezeCost) && tfTotal > 35", f"_bs.Gold < Math.Min({T}.L(\"G4_STRIKE_ABORT\", 220_000L), squeezeCost) && tfTotal > 35"),
 ("Speedrun/WoodinSpeedrunRunner.Gate4.cs", "Math.Min(portHereCost + invReserve, 380_000L)", f"Math.Min(portHereCost + invReserve, {T}.L(\"G4_FINISH_CAP\", 380_000L))"),
 ("Speedrun/WoodinSpeedrunRunner.Gate4.cs", "if (_bs.PlayerFleet.Fatigue >= 28 &&", f"if (_bs.PlayerFleet.Fatigue >= {T}.I(\"G4_FAT_REST\", 28) &&"),
 ("Speedrun/WoodinSpeedrunRunner.Gate4.cs", "(finishCap || needBattleToOpen) ? 2600 : 1800", f"(finishCap || needBattleToOpen) ? {T}.I(\"G4_FLEET_DIST_HI\", 2600) : {T}.I(\"G4_FLEET_DIST_LO\", 1800)"),
 ("Speedrun/WoodinSpeedrunRunner.Gate4.cs", "PickNewWorldSiegeTarget(town, maxMil: 6500, onlyForce: tf)", f"PickNewWorldSiegeTarget(town, maxMil: {T}.I(\"G4_SIEGE_MAXMIL\", 6500), onlyForce: tf)"),
 ("Speedrun/WoodinSpeedrunRunner.Gate3.cs", "if (_bs.PlayerFleet.Fatigue >= 28 &&", f"if (_bs.PlayerFleet.Fatigue >= {T}.I(\"G3_FAT_REST\", 28) &&"),
 ("Program.cs", 'long departGold = long.Parse(Arg("--depart-gold", "240000"));', f'long departGold = long.Parse(Arg("--depart-gold", {T}.L("P0_DEPART_GOLD", 240000).ToString()));'),
 ("Program.cs", 'long maxIndiaDay = long.Parse(Arg("--max-india-day", "175"));', f'long maxIndiaDay = long.Parse(Arg("--max-india-day", {T}.L("P0_MAX_INDIA_DAY", 175).ToString()));'),
]
for spec in P:
    f, old, new = spec[:3]; n = spec[3] if len(spec) > 3 else 1
    p = B / f; s = p.read_text(encoding="utf-8")
    c = s.count(old)
    if c != n: sys.exit(f"{f}: expected {n} got {c}: {old}")
    p.write_text(s.replace(old, new), encoding="utf-8")
print("patched", len(P))
