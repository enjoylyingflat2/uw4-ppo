using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// 伍丁單圈分段速通：Gate 2（P4 印度過境 #184/E224 → P5 非洲 #194 + E107 + #166 → P6 地中海 #193 + 謝爾 #37）。
/// Core 實證依賴鏈：
///   1. 印度 #195 (E226/E228) 需地中海亞力山卓收到的謝爾 #37，且巴斯拉城門 (E210) 需索法拉公會 #166 地圖，
///      故此段只過境卡利亥特 (#42) 取 #184+E224、於索法拉買 #166，#195 留待 Gate 4 單圈返抵巴斯拉收尾（零折返！）。
///   2. 開局 E37 將 #165（撒哈拉大沙漠地圖）從公會下架至無公會港 #1，唯一合法來源為聖喬治面具任務：
///      afInf≥1000 非聖喬治碼頭 E189 → 聖喬治公會 E190 → 聖喬治廣場 E191 → 塞爾維亞(#13) E192(交易所)→E193(碼頭)→E195(交易所)
///      → 聖喬治公會 E196（贈 #165 ＋ 非洲勢力 +200 ＋ 聖喬治市占 +5%！）→ 聖喬治城門開 Ruin 10 → E117(#176) + E107！
///   3. 全程硬性禁止對亞丁 (#39) 與索哥德拉 (#76) 軍事投資。
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private static readonly int[] IndiaTowns = { 38, 39, 40, 41, 42, 43, 44, 45, 46, 76, 77, 78, 79 };
    private static readonly int[] AfricaTowns = { 37, 75, 36, 74, 34, 35, 33, 73, 29, 72, 32 };
    private static readonly int[] AfricaWestTowns = { 29, 73, 33, 72, 32 };
    private static readonly int[] MedTowns = { 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 30, 31, 87, 91, 92 };
    private static readonly int[] MedSafeHubTowns = { 25, 20, 19, 21, 24, 26, 28, 17, 14, 12, 11 };

    private int[] ActiveRegionFallbackTowns() => _phase switch
    {
        2 => EaTowns,
        3 => SeaTowns,
        4 => IndiaTowns.Concat(SeaTowns).ToArray(),
        5 => AfricaTowns.Concat(new[] { 31, 12, 13, 76 }).ToArray(),
        6 => MedTowns.Concat(AfricaWestTowns).ToArray(),
        7 => NorthSeaTowns,
        8 => NewWorldTowns.Concat(new[] { 31, 32, 11 }).ToArray(),
        9 => IndiaTowns.Concat(AfricaTowns).ToArray(),
        _ => EaTowns.Concat(SeaTowns).ToArray(),
    };

    private bool HasFlag(int flagId)
    {
        int word = flagId / 32;
        int bit = flagId % 32;
        return word >= 0 && word < W.EventFlags.Length && (W.EventFlags[word] & (1u << bit)) != 0;
    }

    private void UpdatePhaseGate2()
    {
        // 含 _phase == 2：若 P3 沉艦曾回 P2 杭州補滿第 3 艘連射戰艦且 #196+#197 皆已持有，立刻切入 P4！（救回 s17/18/19/23/28 等 5 局！）
        if ((_phase == 2 || _phase == 3) && OwnsItem(196) && OwnsItem(197) && CountRapidGunShips() >= 3)
        {
            _phase = 4;
            if (_log.Count < 4000) _log.Add($"[階段切換] d{_bs.ElapsedDays} 雙證#197+#196＋{CountRapidGunShips()}連射艦完成 → 進入P4印度過境(#184/E224)！");
        }

        if (_phase == 4 && OwnsItem(184) && Played(224))
        {
            _phase = 5;
            if (_log.Count < 4000) _log.Add($"[階段切換] d{_bs.ElapsedDays} 印度過境#184+E224完成 → 進入P5非洲(#194+E107+#166)！");
        }

        if (_phase == 5 && (OwnsItem(194) || SpeedrunFlags.Defer194) && Played(107))
        {
            _phase = 6;
            if (_log.Count < 4000) _log.Add($"[階段切換] d{_bs.ElapsedDays} 非洲#194+E107完成 → 進入P6地中海(#193+謝爾#37)！");
        }
    }

    // ───────────────────────── Gate 2 港內總規劃（P4 / P5 / P6） ─────────────────────────

    private void PlanOrdersForGate2()
    {
        int town = _bs.CurrentTown;
        var orders = new List<PortOrder>();

        bool pashaCombat = _phase == 6 && Played(108) && !OwnsItem(182) && !OwnsItem(156) && !OwnsItem(193) && !IsForceWiped(9);
        // 僅在主動出港追擊巴夏 #44 時才降為 1 艘風箏壓制，平時回港一律重置為 3（杜絕非目標隨機遭遇戰硬拚回標題！）
        _battle.MinRapidKiteShips = 3;
        // P4/P5 維持 1.02× 極簡水手保長續航；P6 戰巴夏用 1.18× 兼顧連射砲風箏戰力與地中海 24 天續航
        double wantCrewFactor = pashaCombat ? 1.18 : 1.02;

        // 0. 怒氣港 1 袋解怒（嚴守亞丁 #39 / 索哥德拉 #76 零軍投硬護欄！）
        if ((W.Towns[town].TownFlags & 4) != 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town)
            && _planner.Share(town) > 0 && _bs.Gold >= 15000)
        {
            orders.Add(NewOrder(town, OrderKind.InvestMil, "1袋解怒", maxBags: 1, reserveGold: 5000));
        }

        // 0.5 疲勞歸零（戰前壓至 20，遠洋長航壓至 28 避免斷水疲勞爆表）
        int fatigueLimit = pashaCombat ? 20 : 28;
        if (_bs.PlayerFleet.Fatigue >= fatigueLimit && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0 && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"疲勞{_bs.PlayerFleet.Fatigue}旅館睡1天"));

        // 1. 造船廠修船（打巴夏軍門檻 0.96，平常 0.90）
        double repairThr = pashaCombat ? 0.96 : 0.90;
        if ((W.Towns[town].FacilityBitmask & (1u << 2)) != 0
            && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * repairThr))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "修船"));

        // 2. 水手補給與精簡（長距離跨海維持極簡水手保長續航；戰巴夏補 1.32× 戰鬥水手）
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int wantSailors = Math.Min(cap, (int)(req * wantCrewFactor) + 2);
        bool overCrewed = !pashaCombat && sailors > req * 1.08 + 5;
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) || (pashaCombat && sailors < wantSailors - 20) || overCrewed)
        {
            if (sailors < wantSailors && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0)
                orders.Add(NewOrder(town, OrderKind.RecruitSailors, pashaCombat ? "募戰備水手" : "補必要水手", allowTreatAll: true, crewFactor: wantCrewFactor));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, overCrewed ? "精簡水手保續航" : "分配水手", crewFactor: wantCrewFactor));
        }

        // 3. 甲板檢查（收謝爾 #37 或進巴夏戰鬥態時自動切換）
        if (NeedsDeckUpdate() || (pashaCombat && !_combatDeckApplied))
        {
            if (pashaCombat) _combatDeckApplied = true;
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, pashaCombat ? "戰鬥甲板(模板B)" : "航商甲板(模板A)",
                deckMode: pashaCombat ? DeckTemplate.Combat : DeckTemplate.SailTrade));
        }

        if (_phase == 4) PlanPhase4IndiaTransit(town, orders);
        else if (_phase == 5) PlanPhase5Africa(town, orders);
        else PlanPhase6Mediterranean(town, orders);

        EnqueueFleetDoctrine(town, orders);
        _port.BeginVisit(orders);
    }

    // ───────────────────────── P4：印度過境（#184 貴霜朝的大盤 + E224） ─────────────────────────

    private void PlanPhase4IndiaTransit(int town, List<PortOrder> orders)
    {
        bool willFinishP4 = OwnsItem(184) && Played(224);
        if (town == 42 && !willFinishP4)
        {
            orders.Add(NewOrder(42, OrderKind.EnterFacility, "卡利亥特城門E224+Ruin13→#184", facilityId: 11));
            willFinishP4 = OwnsItem(167);
        }

        bool contractedHere = false;
        if (town is 46 or 45 or 78 or 44 or 42 or 76 && _planner.Share(town) <= 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= 20000)
        {
            contractedHere = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"1袋開通{_bs.TownName(town)}", maxBags: 1, reserveGold: 15000));
        }

        int nextDest = ChooseNextP4(town, willFinishP4);
        int res = Math.Min(15000, (int)(_bs.Gold / 4));
        if ((_planner.Share(town) > 0 || contractedHere) && nextDest >= 0 && (_planner.Share(nextDest) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P4賣買→{_bs.TownName(nextDest)}", destinationTownId: nextDest, reserveGold: res));

        orders.Add(NewOrder(town, OrderKind.Depart, $"P4往{_bs.TownName(nextDest)}", destinationTownId: nextDest, allowAutoSail: true));
        LogPort(town, "P4", nextDest, orders, $"#167={OwnsItem(167)} e224={Played(224)} #184={OwnsItem(184)} r13={R.Ruins.IsDiscovered(42)}");
    }

    private int ChooseNextP4(int town, bool willFinishP4)
    {
        if (willFinishP4)
            return town == 76 ? 37 : 76;

        // 孟加拉灣混合航線：預設直飛阿鎮 #80 → 錫蘭 #44（P4 中位僅 53 天！）；
        // 若 #44 為敵獨佔或阿鎮 #80 反彈過 1 次（逆風折返）才自動切北岸短跳 80 → 46 → 45 → 78 → 42，兼顧速度與 32/32 零卡死！
        int hubSea = !IsHostileExclusiveTown(50) ? 50 : (!IsHostileExclusiveTown(51) ? 51 : 48);
        int from80 = (!IsHostileExclusiveTown(44) && !(_lastGoalTown == 44 && _bounceCount >= 1)) ? 44 : 46;
        int from78 = !IsHostileExclusiveTown(44) ? 44 : 42;
        int target = town switch
        {
            53 or 52 or 93 => hubSea,
            50 or 51 or 48 or 81 or 49 => 47,
            47 => 80,
            80 => from80,
            46 => 45,
            45 => 78,
            78 or 79 => from78,
            44 => 42,
            42 => 76,
            _ => Array.IndexOf(IndiaTowns, town) >= 0 ? 42 : 47,
        };
        if (target == town) target = 42;
        return GuardBounce(target, new[] { 46, 45, 78, 44, 42, 76 }, town);
    }

    // ───────────────────────── P5：非洲（#194 + E107 + #166 + 聖喬治面具任務 #165） ─────────────────────────

    private void PlanPhase5Africa(int town, List<PortOrder> orders)
    {
        int afInf = W.Forces[W.PlayerForceId].SeaAreaInfluence[2];
        bool inAf = Array.IndexOf(AfricaTowns, town) >= 0;
        bool contractedHere = false;

        // 0. 過境港索哥德拉 (#76) / 拉斯帕馬斯 (#31) / 塞爾維亞 (#13) 簽 1 袋開自航（索哥德拉嚴禁軍投！）
        if (town is 76 or 31 or 12 or 13 && _planner.Share(town) <= 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= 20000)
        {
            contractedHere = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"{_bs.TownName(town)}1袋開自航", maxBags: 1, reserveGold: 15000));
        }

        // 1. 索法拉 (#34)：公會買 #166（巴斯拉清真寺地圖，給 Gate 4 零折返收尾！）＋開遺跡 11＋E124 後觸發 E221 取 #183！
        bool willHave183 = OwnsItem(183);
        if (town == 34)
        {
            if (!OwnsItem(166) && _bs.Gold >= 15000)
                orders.Add(NewOrder(34, OrderKind.GuildBuyItem, "索法拉公會買#166巴斯拉地圖", targetItemId: 166, reserveGold: 10000));
            if (!R.Ruins.IsDiscovered(34))
                orders.Add(NewOrder(34, OrderKind.EnterFacility, "索法拉遺跡發現Ruin11", facilityId: 9));
            if (Played(124) && !OwnsItem(183))
            {
                orders.Add(NewOrder(34, OrderKind.EnterFacility, "索法拉遺跡E221取#183", facilityId: 9));
                willHave183 = true;
            }
        }

        // 2. 聖喬治面具支線（唯一合法取得 #165 撒哈拉大沙漠地圖，並贈非洲勢力 +200！）：
        //    Step A：afInf >= 1000 時於任一非聖喬治(#29)非洲港碼頭觸發 E189
        bool willHaveE189 = Played(189);
        if (inAf && town != 29 && afInf >= 1000 && !Played(189))
        {
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "非洲碼頭觸發E189聖喬治找人", facilityId: 3));
            willHaveE189 = true;
        }

        //    Step B：聖喬治 (#29) 公會 E190 → 廣場 E191（同港一次完成！）
        bool willHaveE190 = Played(190);
        bool willHaveE191 = Played(191);
        bool willHave165 = OwnsItem(165);
        bool willHave176 = OwnsItem(176);
        bool willHaveE107 = Played(107);
        bool hasMaskFlag75 = HasFlag(75);
        if (town == 29)
        {
            if (willHaveE189 && !Played(190))
            {
                orders.Add(NewOrder(29, OrderKind.EnterFacility, "聖喬治公會E190接面具委託", facilityId: 5));
                willHaveE190 = true;
            }
            if (willHaveE190 && !Played(191))
            {
                orders.Add(NewOrder(29, OrderKind.EnterFacility, "聖喬治廣場E191打聽面具去向", facilityId: 0));
                willHaveE191 = true;
            }
            if (hasMaskFlag75 && !OwnsItem(165))
            {
                orders.Add(NewOrder(29, OrderKind.EnterFacility, "聖喬治公會E196交面具取#165(+200非勢)", facilityId: 5));
                willHave165 = true;
            }
            if (willHave165 && !R.Ruins.IsDiscovered(29))
            {
                orders.Add(NewOrder(29, OrderKind.EnterFacility, "聖喬治城門Ruin10→E117(#176)+E107", facilityId: 11));
                willHave176 = true;
                if (OwnsItem(189)) willHaveE107 = true;
            }
        }

        //    Step C：塞爾維亞 (#13) 同港三連爆 E192(交易所) → E193(碼頭) → E195(交易所買回面具設 flag 75)！
        if (town == 13 && willHaveE191 && !hasMaskFlag75 && _bs.Gold >= 10000)
        {
            if (!Played(192))
                orders.Add(NewOrder(13, OrderKind.EnterFacility, "塞爾維亞交易所E192問面具", facilityId: 1));
            if (!HasFlag(71))
                orders.Add(NewOrder(13, OrderKind.EnterFacility, "塞爾維亞碼頭E193問出採橘子(flag71)", facilityId: 3));
            orders.Add(NewOrder(13, OrderKind.EnterFacility, "塞爾維亞交易所E195買回面具(flag75)", facilityId: 1));
            hasMaskFlag75 = true;
        }

        // 3. 合成 #157 地圖（任一非洲碼頭，需 #176 + #183）
        bool willHave157 = OwnsItem(157);
        if (inAf && willHave176 && willHave183 && !OwnsItem(157) && !OwnsItem(194))
        {
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "非洲碼頭E257合成#157地圖", facilityId: 3));
            willHave157 = true;
        }

        // 4. 非洲勢力值衝刺（未交 E196 前先衝到 ≥1,850 即可，因 E196 免費贈 +200 剛好破 2,050！）：
        int targetAfInf = (!OwnsItem(165) && !Played(196)) ? 1850 : 2050;
        bool needAfInf = afInf < targetAfInf && !Played(124) && !OwnsItem(183) && !OwnsItem(194);
        bool inWestAf = Array.IndexOf(AfricaWestTowns, town) >= 0;
        bool capeBlocked = SpeedrunFlags.WestAfrica11 && (IsHostileExclusiveTown(34) || IsHostileExclusiveTown(35));
        int[] activeAfPool = (inWestAf && capeBlocked) ? AfricaWestTowns : AfricaTowns;
        int availAf = TotalAvailableShare(activeAfPool);
        int maxAfPortAvail = activeAfPool.Where(t => !IsHostileExclusiveTown(t)).Select(AvailableShareRoom).DefaultIfEmpty(0).Max();
        bool f11HasAf = AfricaTowns.Any(t => W.Towns[t].ForceShares.Any(s => s.ForceId == 11 && s.SharePercent > 0));
        bool declaredWarHere = false;

        //    4.1 順序鐵律：先簽約本港免費空額（讓本港持股 > 0！），再嘗試公會宣戰 #11 / 停戰 #12，再單趟商投榨乾！
        int roomHere = AvailableShareRoom(town);
        if (inAf && needAfInf && roomHere >= 3)
        {
            if (_planner.Share(town) <= 0 && !contractedHere && _bs.Gold >= 25000)
            {
                contractedHere = true;
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"非洲簽約({_bs.TownName(town)})", maxBags: 20, reserveGold: 35000));
            }
        }
        else if (inAf && _planner.Share(town) <= 0 && !contractedHere && _bs.Gold >= 20000 && roomHere > 0)
        {
            contractedHere = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"1袋開通{_bs.TownName(town)}", maxBags: 1, reserveGold: 20000));
        }

        //    4.15 若東非強敵 #12 埃斯皮諾沙對我方開戰且封鎖索法拉 #34 / 開普敦 #35 → 立刻在任一公會港送「停戰協定」(LetterKind 3)！
        if (AtWar(12) && (IsHostileExclusiveTown(34) || IsHostileExclusiveTown(35) || IsHostileExclusiveTown(36))
            && (W.Towns[town].FacilityBitmask & (1u << 5)) != 0)
        {
            TryQueueGuildTruce(town, orders, 12);
        }

        // 4.2 盡早對弱勢力 #11 開戰以沿路榨乾盧安達/聖多美/希拉雷奧湟/綠角；
        //     僅在所有高持股非洲港軍發皆滿 9,500 且全非洲無可投資空額仍不足時才最後宣戰 #12！
        int westAvailNow = AfricaWestTowns.Where(t => !IsHostileExclusiveTown(t)).Sum(AvailableShareRoom);
        bool allAfMilMaxed = AfricaTowns.Where(t => _planner.Share(t) >= 50 && !IsHostileExclusiveTown(t)).All(t => W.Towns[t].MilitaryDev >= 9500);
        if (inAf && needAfInf && !AtWar(11) && f11HasAf
            && (availAf < 240 || town == 29 || (town == 34 && AvailableShareRoom(29) == 0)))
        {
            declaredWarHere = TryQueueGuildDeclareWar(town, orders, 11);
        }
        else if (inAf && needAfInf && (AtWar(11) || !f11HasAf) && maxAfPortAvail < 5 && allAfMilMaxed && !AtWar(12) && _bs.Gold >= 150000)
        {
            declaredWarHere = TryQueueGuildDeclareWar(town, orders, 12);
        }

        // 4.3 單趟商業投資（維持 45k 安全底金零破產；門檻降至 60k 避免手握 65k 卡住不動）
        if (inAf && needAfInf && (roomHere >= 3 || declaredWarHere) && (_planner.Share(town) > 0 || contractedHere) && _bs.Gold >= Uw4.Bot.Player.Tun.L("G2_AF_ECO_GOLD", 60000))
        {
            orders.Add(NewOrder(town, OrderKind.InvestEco, $"非洲單趟衝勢力({_bs.TownName(town)})", maxBags: 100, reserveGold: 45000));
            if (town != 29 && !willHaveE189)
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "投完順手碼頭試觸E189", facilityId: 3));
        }

        // 4.4 高效軍事投資（核心修復 v13：絕不在低持股港燒 40 萬金幫敵人漲勢力！
        //     只在：(1) 全非洲免費/戰時空額已近榨乾 (availAf < 30 或 maxAfPortAvail < 5) 或西非空額耗盡且已接近目標 (afInf >= 1450)；
        //     且 (2) 本港持股 >= 65%（若全非洲無 >=65% 可軍投港才放寬至 >=35%），確保每袋軍投幾乎 100% 進我方勢力！
        //     門檻 75k＋55k 安全底金，零破產且快速收尾！）
        bool hasHighShareMilPort = AfricaTowns.Any(t => !IsHostileExclusiveTown(t) && !SpeedrunGuards.IsMilitaryInvestForbidden(t)
            && _planner.Share(t) >= 65 && W.Towns[t].MilitaryDev < 9700);
        int minMilShare = hasHighShareMilPort ? 65 : Uw4.Bot.Player.Tun.I("G2_MILSHARE_LO", 35);
        bool allowMilNow = availAf < 30 || maxAfPortAvail < 5 || (westAvailNow < 5 && (afInf >= 1450 || _bs.Gold >= 300000));
        if (inAf && needAfInf && roomHere < 10 && !declaredWarHere
            && allowMilNow
            && _planner.Share(town) >= minMilShare && W.Towns[town].MilitaryDev < 9700
            && !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _bs.Gold >= Uw4.Bot.Player.Tun.L("G2_AF_MIL_GOLD", 75000))
        {
            orders.Add(NewOrder(town, OrderKind.InvestMil, $"非洲高持股軍投({_bs.TownName(town)},{_planner.Share(town)}%)", maxBags: 100, reserveGold: 55000));
            if (town != 29 && !willHaveE189)
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "軍投完順手碼頭試觸E189", facilityId: 3));
        }

        // 5. 若已持 #157 且在希拉雷奧湟 (#72，距 #194 僅 91px！) 或綠角 (#32) → 立刻出海探索 #194！
        bool readySearch194 = willHave157 && !OwnsItem(194);
        if (readySearch194 && town is 72 or 32)
        {
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "賣貨後出海取#194", destinationTownId: 32, reserveGold: 15000));
            _activeSearchItem = 194;
            _searchTries = 0;
            Item it = W.Items[194];
            orders.Add(NewOrder(town, OrderKind.Depart, "出海探索#194阿克斯姆王的金印", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
            LogPort(town, "P5", -1, orders, $"afInf={afInf} #176={willHave176} #183={willHave183} #157={willHave157} SEARCH#194");
            return;
        }

        // 6. 若無法在公會宣戰 #11 且非洲無空額 → 就近出海攔截 #11 弱艦開戰
        if (SpeedrunFlags.P5Fix && AtWar(11)) _p5HuntTries = 0;
        bool p5HuntOk = !SpeedrunFlags.P5Fix || _bs.ElapsedDays >= _p5HuntBlockUntil;
        if (p5HuntOk && inAf && needAfInf && !declaredWarHere && !AtWar(11) && f11HasAf && (availAf < 40 || maxAfPortAvail < 12 || (SpeedrunFlags.WestAfrica11 && inWestAf && westAvailNow < 15)))
        {
            int f11Fleet = FindSeaRivalFleet(11);
            if (f11Fleet >= 0)
            {
                Fleet rf = W.Fleets[f11Fleet];
                double distHere = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, rf.PosX, rf.PosY);
                if (distHere <= 1800)
                {
                    if (SpeedrunFlags.P5Fix && ++_p5HuntTries >= 3) { _p5HuntTries = 0; _p5HuntBlockUntil = _bs.ElapsedDays + 180; }
                    _activeHuntFleet = f11Fleet;
                    _chaseStartDay = _bs.ElapsedDays;
                    _lastChaseUpdateStep = _bs.Steps;
                    _combat.BeginHunt(f11Fleet, declare: true, $"攔截西魯韋拉#11艦隊#{f11Fleet}開戰");
                    orders.Add(NewOrder(town, OrderKind.Depart, $"攔截#11艦隊#{f11Fleet}開戰", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
                    LogPort(town, "P5", -1, orders, $"afInf={afInf} HUNT_AF11#{f11Fleet} dist={distHere:F0}");
                    return;
                }
            }
        }

        // P5_FIX：船體太低又沒造船廠 → 直航最近非敵獨佔非洲造船廠（杜絕「緊急折返同一無船廠港」無限循環）
        if (SpeedrunFlags.P5Fix && inAf && (W.Towns[town].FacilityBitmask & (1u << 2)) == 0 && _nav.MinHullRatio() < 0.6)
        {
            TownStatic ct = W.TownStatics[town];
            int yard = AfricaTowns.Where(t => t != town && !IsHostileExclusiveTown(t) && (W.Towns[t].FacilityBitmask & (1u << 2)) != 0)
                .OrderBy(t => PassMap.PixelDistance(ct.MapX, ct.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY)).DefaultIfEmpty(-1).First();
            if (yard >= 0 && PassMap.PixelDistance(ct.MapX, ct.MapY, W.TownStatics[yard].MapX, W.TownStatics[yard].MapY) <= 1600)
            {
                orders.Add(NewOrder(town, OrderKind.Depart, $"P5修船→{_bs.TownName(yard)}", destinationTownId: yard, allowAutoSail: true));
                LogPort(town, "P5", yard, orders, $"REPAIR_SEEK hull={_nav.MinHullRatio():F2}");
                return;
            }
        }

        int nextDest = ChooseNextP5(town, afInf, targetAfInf, inAf, willHaveE189, willHaveE191, hasMaskFlag75, willHave165, willHave176, willHaveE107, willHave183, willHave157);
        int tradeRes = Math.Min(15000, (int)(_bs.Gold / 4));
        // 綠角(#32)北上大西洋逆風跨海往拉斯帕馬斯(#31)/塞爾維亞(#13)解面具任務時，只賣不買把全貨艙留給水糧保長續航！
        bool maskNorthLeg = town == 32 && nextDest is 31 or 30 && _bs.Gold >= 35000;
        if ((_planner.Share(town) > 0 || contractedHere) && nextDest >= 0 && (_planner.Share(nextDest) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P5賣買→{_bs.TownName(nextDest)}", destinationTownId: nextDest, reserveGold: tradeRes, sellOnly: maskNorthLeg));
        orders.Add(NewOrder(town, OrderKind.Depart, $"P5往{_bs.TownName(nextDest)}", destinationTownId: nextDest, allowAutoSail: true));
        LogPort(town, "P5", nextDest, orders, $"afInf={afInf}(av={availAf}) r11={R.Ruins.IsDiscovered(34)} r10={R.Ruins.IsDiscovered(29)} e189={willHaveE189} e191={willHaveE191} f75={hasMaskFlag75} #165={willHave165} #176={willHave176} e107={willHaveE107} e124={Played(124)} #183={willHave183} #157={willHave157}" + (SpeedrunFlags.P5Dbg ? P5Dbg() : ""));
    }

    private string _p5Br = "";
    private bool _p5Seen29;
    private int _p5HuntTries;
    private long _p5HuntBlockUntil;
    private int ChooseNextP5(
        int town, int afInf, int targetAfInf, bool inAf,
        bool hasE189, bool hasE191, bool hasMask75, bool has165,
        bool has176, bool hasE107, bool has183, bool has157)
    {
        // A. 剛從塞爾維亞 (#13) 買回面具 (flag 75) → 南下回聖喬治 (#29) 交面具拿 #165 + 開 Ruin 10！
        if (hasMask75 && !has165)
        {
            if (town is 13 or 12 or 11) { _p5Br = "L404"; return 31; }
            if (town is 31 or 30) { _p5Br = "L405"; return 32; }
            if (inAf) { _p5Br = "L406"; return RouteAfricaStep(town, 29); }
            _p5Br = "L407"; return 31;
        }

        // B. 已完成聖喬治廣場 E191，還沒買回面具 (flag 75) → 需帶 ≥ 25,000 金才北上去塞爾維亞 (#13) 買面具（杜絕 0 金破產空飛！）
        if (hasE191 && !hasMask75 && !has165 && (_bs.Gold >= 25000 || town is 13 or 12 or 11 or 31))
        {
            if (town == 13) { _p5Br = "L413"; return _bs.Gold >= 10000 ? 31 : 32; }
            if (town is 31 or 30 or 12 or 11) { _p5Br = "L414"; return _bs.Gold >= 15000 ? 13 : 32; }
            if (town == 32) { _p5Br = "L415"; return 31; }
            if (inAf) { _p5Br = "L416"; return RouteAfricaStep(town, 32); }
            _p5Br = "L417"; return 31;
        }

        // C. 若還在印度側還沒進非洲（索哥德拉 #76 → 摩加迪休 #37）
        if (!inAf)
        {
            if (town is 76 or 39) { _p5Br = "L423"; return 37; }
            if (town is 31 or 30 or 12 or 13 or 11) { _p5Br = "L424"; return 32; }
            _p5Br = "L425"; return 76;
        }

        // D. 已持 #157 → 直航北上西非 #72 希拉雷奧湟撈 #194（不繞小港！）
        if (has157 && !OwnsItem(194))
        {
            int launch = !IsHostileExclusiveTown(72) ? 72 : 32;
            _p5Br = "L432"; return RouteAfricaStep(town, launch);
        }

        // E. 已觸發 E124，去索法拉 (#34) 遺跡觸發 E221 取 #183！
        //    若索法拉 #34 或好望角中繼港開普敦 #35 被交戰中的 #12 獨佔封鎖，先回聖喬治 #29 試停戰並防無限跨海折返！
        if (Played(124) && !has183)
        {
            if ((IsHostileExclusiveTown(34) || IsHostileExclusiveTown(35)) && AtWar(12))
                { _p5Br = "L440"; return town == 29 ? 73 : RouteAfricaStep(town, 29); }
            _p5Br = "L441"; return RouteAfricaStep(town, 34);
        }

        // F. 條件已齊（#176 + Ruin 11 + afInf >= 2000）卻還沒觸發 E124 → 去最近非 #29/#34 的非洲港（往索法拉順路！）
        if (has176 && R.Ruins.IsDiscovered(34) && afInf >= 2000 && !Played(124))
            { _p5Br = "L446"; return town == 29 ? 73 : (town == 34 ? 35 : RouteAfricaStep(town, 34)); }

        // G. 已持 #165 但還沒開聖喬治 Ruin 10 (#176 + E107) → 直奔聖喬治 #29！
        if (has165 && (!has176 || !hasE107))
            { _p5Br = "L450"; return RouteAfricaStep(town, 29); }

        // H. 還沒開索法拉 Ruin 11（剛進東非）→ 單向前進（絕不往回頭走！）沿東非收免費港到索法拉 #34！
        if (!R.Ruins.IsDiscovered(34))
        {
            int[] eastChain = { 37, 75, 36, 74, 34 };
            int iCur = Array.IndexOf(eastChain, town);
            for (int k = Math.Max(0, iCur + 1); k < eastChain.Length; k++)
            {
                int t = eastChain[k];
                if (IsHostileExclusiveTown(t)) continue;
                if (t == 34 || (AvailableShareRoom(t) >= 20 && _bs.Gold >= 60000))
                    { _p5Br = "L462"; return RouteAfricaStep(town, t); }
            }
            _p5Br = "L464"; return RouteAfricaStep(town, 34);
        }

        // I. 已觸發 E189 但還沒解 E191 → 直奔聖喬治 #29 一次做完 E190(公會)+E191(廣場)！
        if (hasE189 && !hasE191 && !has165)
            { _p5Br = "L469"; return RouteAfricaStep(town, 29); }

        // J. 還沒觸發 E189（需要 afInf >= 1000 於非聖喬治碼頭）或還沒衝到目標勢力值（1,850 / 2,050）：
        //    1) 若已達 1000 且人在聖喬治 #29，先跳最近的聖多美 #73 碼頭立刻觸發 E189！
        if (!hasE189 && afInf >= 1000 && town == 29)
            { _p5Br = "L474"; return 73; }

        //    2) 首圈單向西進直衝西非（趁 #12 尚未敵對一口氣吃下開普敦 #35 → 盧安達 #33 → 聖多美 #73 → 聖喬治 #29 宣戰 #11！絕不回頭！）
        if (town == 29) _p5Seen29 = true;
        bool reachedStGeorge = _planner.Share(29) > 0 || AtWar(11) || (SpeedrunFlags.P5Fix && _p5Seen29);
        if (!reachedStGeorge && town is 37 or 75 or 36 or 74 or 34 or 35 or 33 or 73 && afInf < targetAfInf)
        {
            int[] westChain = { 34, 35, 33, 73, 29 };
            int iCur = Array.IndexOf(westChain, town);
            for (int k = Math.Max(0, iCur + 1); k < westChain.Length; k++)
            {
                int t = westChain[k];
                if (IsHostileExclusiveTown(t)) continue;
                if (t == 29 || t == 35 || (AvailableShareRoom(t) >= 15 && _bs.Gold >= 70000))
                    { _p5Br = "L487"; return RouteAfricaStep(town, t); }
            }
            if (!IsHostileExclusiveTown(29)) { _p5Br = "L489"; return RouteAfricaStep(town, 29); }
        }

        //    3) 衝勢力值到 targetAfInf（優先同側最近可投港/高持股可軍投港，杜絕跨非洲 29↔33 乒乓！）
        if (afInf < targetAfInf)
        {
            int pick = PickNextAfricaInvestPort(town);
            if (pick >= 0 && pick != town) { _p5Br = "L496"; return RouteAfricaStep(town, pick); }
        }

        int fallback = !has165 ? RouteAfricaStep(town, 29) : RouteAfricaStep(town, 34);
        _p5Br = "L500"; return GuardBounce(fallback, AfricaTowns, town);
    }

    /// <summary>沿非洲沿海單線拓撲安全分段跳轉，嚴格避開敵對獨佔港，避免 L2 無限原地折返！</summary>
    private int RouteAfricaStep(int cur, int goal)
    {
        if (cur == goal) return goal;
        int[] spine = { 37, 75, 36, 74, 34, 35, 33, 73, 29, 72, 32 };
        int iCur = Array.IndexOf(spine, cur);
        int iGoal = Array.IndexOf(spine, goal);
        if (iCur < 0 || iGoal < 0) return IsHostileExclusiveTown(goal) ? cur : goal;

        double directD = PassMap.PixelDistance(W.TownStatics[cur].MapX, W.TownStatics[cur].MapY, W.TownStatics[goal].MapX, W.TownStatics[goal].MapY);
        bool crossesCape = (iCur < 5 && iGoal > 5) || (iCur > 5 && iGoal < 5);
        // 縮緊直飛上限至 1,950px（杜絕 73 聖多美硬切幾內亞灣 2,455px 直飛 72 希拉雷奧湟折返，改穩走 73→29→72！）
        if (!crossesCape && !IsHostileExclusiveTown(goal) && directD <= 1950) return goal;

        int[] hubs = { 37, 75, 74, 36, 34, 35, 33, 73, 29, 72, 32 };
        int dir = iGoal > iCur ? 1 : -1;
        int bestHop = -1;
        foreach (int h in hubs)
        {
            if (h == cur || IsHostileExclusiveTown(h)) continue;
            int ih = Array.IndexOf(spine, h);
            if ((dir > 0 && ih > iCur && ih <= iGoal) || (dir < 0 && ih < iCur && ih >= iGoal))
            {
                double dh = PassMap.PixelDistance(W.TownStatics[cur].MapX, W.TownStatics[cur].MapY, W.TownStatics[h].MapX, W.TownStatics[h].MapY);
                bool hopCrossCape = (iCur < 5 && ih > 5) || (iCur > 5 && ih < 5);
                // 33↔35 無中間港（2,820px）特例允許，其餘嚴守 ≤ 2,050px！
                double maxLeg = ((cur == 33 && h == 35) || (cur == 35 && h == 33)) ? 2900 : 2050;
                if (!hopCrossCape && dh <= maxLeg)
                {
                    if (bestHop < 0 || (dir > 0 ? ih > Array.IndexOf(spine, bestHop) : ih < Array.IndexOf(spine, bestHop)))
                        bestHop = h;
                }
            }
        }
        if (bestHop >= 0) return bestHop;
        // 絕不回傳 IsHostileExclusiveTown！若前方唯一通路都被敵獨佔港封死，改往最近非敵獨佔港（如公會港 #29 或反方向友港）！
        for (int k = iCur + dir; k >= 0 && k < spine.Length; k += dir)
            if (!IsHostileExclusiveTown(spine[k])) return spine[k];
        for (int k = iCur - dir; k >= 0 && k < spine.Length; k -= dir)
            if (!IsHostileExclusiveTown(spine[k])) return spine[k];
        return cur;
    }

    private string P5Dbg()
    {
        var sb = new System.Text.StringBuilder(" DBG br=" + _p5Br + " w11=" + AtWar(11) + " w12=" + AtWar(12) + " ");
        foreach (int t in AfricaTowns)
            sb.Append($"{t}:{_planner.Share(t)}/{AvailableShareRoom(t)}{(IsHostileExclusiveTown(t) ? "H" : "")}m{W.Towns[t].MilitaryDev / 100} ");
        return sb.ToString();
    }

    private int PickNextAfricaInvestPort(int curTown)
    {
        TownStatic cur = W.TownStatics[curTown];
        int afInf = W.Forces[W.PlayerForceId].SeaAreaInfluence[2];
        bool inWestAf = Array.IndexOf(AfricaWestTowns, curTown) >= 0;
        bool capeBlocked = SpeedrunFlags.WestAfrica11 && (IsHostileExclusiveTown(34) || IsHostileExclusiveTown(35));
        int[] pool = (inWestAf && capeBlocked) ? AfricaWestTowns : AfricaTowns;
        int totalAvail = TotalAvailableShare(pool);
        int maxAvail = pool.Where(t => !IsHostileExclusiveTown(t)).Select(AvailableShareRoom).DefaultIfEmpty(0).Max();
        int westAvail = AfricaWestTowns.Where(t => !IsHostileExclusiveTown(t)).Sum(AvailableShareRoom);
        bool hasHighShareMilPort = pool.Any(t => !IsHostileExclusiveTown(t) && !SpeedrunGuards.IsMilitaryInvestForbidden(t)
            && _planner.Share(t) >= 65 && W.Towns[t].MilitaryDev < 9700);
        int minMilShare = hasHighShareMilPort ? 65 : Uw4.Bot.Player.Tun.I("G2_MILSHARE_LO", 35);
        bool allowMilPick = totalAvail < 30 || maxAvail < 5 || (westAvail < 5 && (afInf >= 1450 || _bs.Gold >= 300000));

        if (_bs.Gold >= 60000)
        {
            int best = -1;
            double bestScore = double.MinValue;
            foreach (int t in pool)
            {
                if (t == curTown || IsHostileExclusiveTown(t)) continue;
                int avail = AvailableShareRoom(t);
                bool canMil = allowMilPick && avail < 10 && _planner.Share(t) >= minMilShare
                    && W.Towns[t].MilitaryDev < 9700 && !SpeedrunGuards.IsMilitaryInvestForbidden(t) && _bs.Gold >= 75000;
                if (avail < 5 && !canMil) continue;
                double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
                int k = W.Towns[t].EconomyDev + W.Towns[t].MilitaryDev + 1000;
                // 免費/敵戰份額 (InvestEco) 報酬率為軍投 3 倍以上，明確優先吃份額，僅在空額耗盡才軍投高持股港！
                double gain = avail >= 5
                    ? (k * avail / 2000.0) * 14.0
                    : (9700 - W.Towns[t].MilitaryDev) * (_planner.Share(t) / 100.0) * 0.45;
                double score = gain - d * 1.1 + (_planner.Share(t) > 0 ? 350.0 : 0.0);
                if (score > bestScore) { bestScore = score; best = t; }
            }
            if (best >= 0) return best;
        }

        // 沒錢補投資：用 TradePlanner 實算「本港買→目標港賣＋身上帶貨」真實日利潤，徹底根除 72↔32 零利潤無限乒乓！
        var held = _planner.HeldCargo();
        int free = Math.Max(0, _planner.CargoCapacity() - held.Count);
        long budget = Math.Max(0, _bs.Gold - Math.Min(15000, _bs.Gold / 4));
        bool canBuyHere = _planner.Share(curTown) > 0;

        int bestTrade = -1;
        double bestTradeScore = 0;
        var ownedAf = AfricaTowns.Where(t => _planner.Share(t) > 0 && !IsHostileExclusiveTown(t)).ToList();
        foreach (int t in ownedAf)
        {
            if (t == curTown) continue;
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            if (d > 2400) continue;
            double heldVal = held.Sum(h => Math.Max(0.0, (double)_planner.SellPrice(t, h.Cid, h.Grade) - h.Cost));
            double buyProf = canBuyHere ? _planner.BuyValue(curTown, t, free, budget).Profit : 0.0;
            double totalProf = heldVal + buyProf;
            if (totalProf < 2500) continue;
            double score = totalProf / (d / 120.0 + 2.0);
            if (score > bestTradeScore) { bestTradeScore = score; bestTrade = t; }
        }
        if (bestTrade >= 0) return bestTrade;

        // 兩段式：若本港無利可圖（如 #72/#32 特產低價），挑能買到高價貨（黃金/象牙/鑽石）的鄰近非洲已持股港 A！
        double bestTwoStep = 0;
        int bestA = -1;
        foreach (int a in ownedAf)
        {
            if (a == curTown) continue;
            double da = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[a].MapX, W.TownStatics[a].MapY);
            if (da > 2400) continue;
            foreach (int b in ownedAf)
            {
                if (b == a) continue;
                double db = PassMap.PixelDistance(W.TownStatics[a].MapX, W.TownStatics[a].MapY, W.TownStatics[b].MapX, W.TownStatics[b].MapY);
                if (db > 2400) continue;
                double p = _planner.BuyValue(a, b, Math.Max(0, _planner.CargoCapacity() - held.Count), budget).Profit;
                double score = p / ((da + db) / 120.0 + 4.0);
                if (score > bestTwoStep && p >= 4000) { bestTwoStep = score; bestA = a; }
            }
        }
        if (bestA >= 0) return bestA;
        return curTown == 29 ? 73 : 29;
    }

    private bool TryQueueGuildTruce(int town, List<PortOrder> orders, int rivalForce)
    {
        if (!AtWar(rivalForce)) return false;
        if ((W.Towns[town].FacilityBitmask & (1u << 5)) == 0 || _bs.Gold < 5000) return false;
        if (!R.Guild.DiplomacyEnabled(town)) return false;
        // Core SchemeRules.cs:283：種類 3 才是「停戰協定」(State == 2)；種類 2 是斷交！
        var menu = R.Schemes.LetterMenu(town);
        if (!menu.Contains(3)) return false;
        var targets = R.Schemes.LetterTargets(3, town);
        if (!targets.Contains(rivalForce)) return false;
        orders.Add(NewOrder(town, OrderKind.SendTruce, $"公會送停戰協定→勢力#{rivalForce}", targetItemId: rivalForce, reserveGold: 3000));
        return true;
    }

    // ───────────────────────── P6：地中海（#193 肯畢西斯的王冠 + 謝爾 #37，零勢力值需求！） ─────────────────────────

    private void PlanPhase6Mediterranean(int town, List<PortOrder> orders)
    {
        bool inMed = Array.IndexOf(MedTowns, town) >= 0;
        bool contractedHere = false;

        if (town is 31 or 12 or 28 or 26 or 25 or 20 or 19 or 21
            && _planner.Share(town) <= 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= 20000)
        {
            contractedHere = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"1袋開通{_bs.TownName(town)}", maxBags: 1, reserveGold: 15000));
        }

        // 1. 亞力山卓 (#25，本身就在東地中海 sa=9！)：一趟四連爆 E253(酒館) → E254(遺跡第1次收謝爾#37+#175) → Ruin 9(遺跡第2次) → E108(回街道)！
        bool willHaveSher = HasCompanion(37);
        bool willHave175 = OwnsItem(175);
        bool willHaveE108 = Played(108);
        if (town == 25)
        {
            if (!Played(253))
                orders.Add(NewOrder(25, OrderKind.EnterFacility, "亞力山卓酒館E253", facilityId: 4));
            if (!HasCompanion(37) || !OwnsItem(175))
            {
                orders.Add(NewOrder(25, OrderKind.EnterFacility, "亞力山卓遺跡E254收謝爾#37+#175", facilityId: 9));
                willHaveSher = true;
                willHave175 = true;
            }
            if (!R.Ruins.IsDiscovered(25))
            {
                orders.Add(NewOrder(25, OrderKind.EnterFacility, "亞力山卓遺跡第2次發現Ruin9→E108", facilityId: 9));
                if (Played(107)) willHaveE108 = true;
            }
            if (!HasCompanion(37))
                orders.Add(NewOrder(25, OrderKind.ApplyDeck, "收謝爾後進戰鬥甲板(模板B)", deckMode: DeckTemplate.Combat));
        }

        // 2. 合成 #156 地圖（任一地中海碼頭，需 #175 + #182）
        bool willHave156 = OwnsItem(156);
        if (inMed && willHave175 && OwnsItem(182) && !OwnsItem(156) && !OwnsItem(193))
        {
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "地中海碼頭E256合成#156地圖", facilityId: 3));
            willHave156 = true;
        }

        // 3. 若已持 #156 且在突尼斯 (#28，距 #193 僅 344px！) 或的黎波里 (#26，379px) → 直接出海探索 #193！
        bool readySearch193 = willHave156 && !OwnsItem(193);
        if (readySearch193 && town is 28 or 26)
        {
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "賣貨後出海取#193", destinationTownId: 12, reserveGold: 15000, sellOnly: true));
            _activeSearchItem = 193;
            _searchTries = 0;
            Item it = W.Items[193];
            orders.Add(NewOrder(town, OrderKind.Depart, "出海探索#193肯畢西斯的王冠", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
            LogPort(town, "P6", -1, orders, $"sher={willHaveSher} #175={willHave175} #182={OwnsItem(182)} #156={willHave156} SEARCH#193");
            return;
        }

        // 4. 獵殺巴夏軍 #9 主力（艦長 #44 巴夏本人）觸發 E31 + E12 取 #182！（注意：合成 #156 會消耗 #182，故已持 #156 或 #193 時絕不重複追殺！）
        bool pashaWiped = IsForceWiped(9);
        if (inMed && willHaveE108 && !OwnsItem(182) && !willHave156 && !OwnsItem(193) && !pashaWiped)
        {
            if (!AtWar(9) && (W.Towns[town].FacilityBitmask & (1u << 5)) != 0)
                TryQueueGuildDeclareWar(town, orders, 9);

            int targetFleet = FindPashaHuntFleet();
            if (targetFleet >= 0)
            {
                Fleet pf = W.Fleets[targetFleet];
                double distHere = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, pf.PosX, pf.PosY);
                int bestLaunch = NearestOwnedOrAnyTownToPos(pf.PosX, pf.PosY, MedSafeHubTowns);
                double distBest = bestLaunch >= 0 ? PassMap.PixelDistance(W.TownStatics[bestLaunch].MapX, W.TownStatics[bestLaunch].MapY, pf.PosX, pf.PosY) : distHere;

                // 只在距巴夏 ≤ 1,350px 或已站在最近安全港時直接出海追擊（杜絕從的黎波里 2,400px 外硬追折返！）
                if (distHere <= 1350 || bestLaunch == town || distBest > distHere * 0.78)
                {
                    if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "戰巴夏前清貨", destinationTownId: 25, reserveGold: 15000, sellOnly: true));
                    _activeHuntFleet = targetFleet;
                    _chaseStartDay = _bs.ElapsedDays;
                    _lastChaseUpdateStep = _bs.Steps;
                    _combat.BeginHunt(targetFleet, declare: !AtWar(9), $"獵殺巴夏軍艦隊#{targetFleet}(cmdr={pf.CommanderPersonId})");
                    _battle.MinRapidKiteShips = 1; // 即使非洲折損僚艦，只要旗艦仍配連射砲 #5 照樣點殺巴夏旗艦不撤退！
                    orders.Add(NewOrder(town, OrderKind.Depart, $"出海獵殺巴夏艦隊#{targetFleet}(距{distHere:F0})", destX: pf.PosX, destY: pf.PosY, allowAutoSail: false));
                    LogPort(town, "P6", -1, orders, $"e108={willHaveE108} e31={Played(31)} HUNT_PASHA#{targetFleet}(cmdr={pf.CommanderPersonId}) dist={distHere:F0}");
                    return;
                }
                else if (bestLaunch >= 0 && bestLaunch != town)
                {
                    orders.Add(NewOrder(town, OrderKind.Depart, $"跳近港{_bs.TownName(bestLaunch)}追巴夏", destinationTownId: bestLaunch, allowAutoSail: true));
                    LogPort(town, "P6", bestLaunch, orders, $"e108={willHaveE108} e31={Played(31)} JUMP_PASHA#{targetFleet} dist={distHere:F0}->{distBest:F0}");
                    return;
                }
            }
        }

        int nextDest = ChooseNextP6(town, inMed, willHaveSher, willHave175, willHaveE108, willHave156, pashaWiped);
        int tradeRes = Math.Min(15000, (int)(_bs.Gold / 4));
        // P6 地中海零勢力需求！特別是綠角(#32)→拉斯帕馬斯(#31)頂逆風跨海段（或身上已有 >=10 萬金），一律只賣不買把全貨艙留給水糧（續航 15d→40d，杜絕 s12/s16/s27 反彈百天！）
        bool p6SellOnly = !inMed || _bs.Gold >= 100000;
        if ((_planner.Share(town) > 0 || contractedHere) && nextDest >= 0 && ((!p6SellOnly && _planner.Share(nextDest) > 0) || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, p6SellOnly ? $"P6清貨保續航→{_bs.TownName(nextDest)}" : $"P6賣買→{_bs.TownName(nextDest)}", destinationTownId: nextDest, reserveGold: tradeRes, sellOnly: p6SellOnly));
        orders.Add(NewOrder(town, OrderKind.Depart, $"P6往{_bs.TownName(nextDest)}", destinationTownId: nextDest, allowAutoSail: true));
        LogPort(town, "P6", nextDest, orders, $"e253={Played(253)} sher={willHaveSher} r9={R.Ruins.IsDiscovered(25)} e108={willHaveE108} e31={Played(31)} #182={OwnsItem(182)} #156={willHave156} f9fleets={CountActiveForceFleets(9)}");
    }

    private int ChooseNextP6(int town, bool inMed, bool hasSher, bool has175, bool hasE108, bool has156, bool pashaWiped)
    {
        if (!inMed)
        {
            int atlanticHop = !IsHostileExclusiveTown(31) ? 31 : (!IsHostileExclusiveTown(30) ? 30 : 12);
            return town switch
            {
                72 => 32,
                32 => atlanticHop,
                _ => RouteAfricaStep(town, 32),
            };
        }

        if (town is 31 or 30) return 12;

        if (!hasSher || !has175 || !hasE108)
        {
            return town switch
            {
                11 or 12 or 13 or 14 => 28,
                27 or 28 => 26,
                26 or 17 or 19 or 20 or 21 or 24 => 25,
                25 => 20,
                _ => 25,
            };
        }

        if (has156 && !OwnsItem(193))
        {
            return town switch
            {
                25 or 24 or 21 => 26,
                22 or 19 or 20 => 28,
                _ => 28,
            };
        }

        if (OwnsItem(182)) return town == 28 ? 26 : 28;
        if (pashaWiped) return town == 22 ? 19 : 22;

        // 巴夏 #44 暫時躲在港內不出海：只在「非敵對獨佔港」短跳巡邏釣魚（絕不撞巴夏獨佔的克里特/雅典觸發攻港餓死！）
        int[] safePatrol = new[] { 25, 20, 19, 21, 26, 28 }.Where(t => !IsHostileExclusiveTown(t)).ToArray();
        if (safePatrol.Length < 2) safePatrol = new[] { 25, 26, 28 };
        int idx = Array.IndexOf(safePatrol, town);
        int patrol = idx >= 0 ? safePatrol[(idx + 1) % safePatrol.Length] : safePatrol[0];
        return GuardBounce(patrol, safePatrol, town);
    }

    // ───────────────────────── Gate 2 輔助查詢 ─────────────────────────

    private bool IsForceWiped(int forceId)
    {
        if (forceId < 0 || forceId >= W.Forces.Length) return true;
        return W.Forces[forceId].CapitalTownId == Uw4Constants.NO_TOWN && CountActiveForceFleets(forceId) == 0;
    }

    private int FindPashaHuntFleet()
    {
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if (IsNpcFleetAtSea(f) && f.CommanderPersonId == 44)
                return i;
        }
        if (!Played(31))
            return FindSeaRivalFleet(9);
        return -1;
    }

    private int FindPashaCommanderTown()
    {
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if (IsNpcFleetAlive(f) && f.CommanderPersonId == 44 && f.CurrentTownId < Uw4Constants.TOWN_COUNT)
                return f.CurrentTownId;
        }
        return -1;
    }

    private int NearestOwnedOrAnyTownToPos(int x, int y, int[] candidates)
    {
        int best = -1;
        double bestD = double.MaxValue;
        foreach (int t in candidates)
        {
            if (IsHostileExclusiveTown(t)) continue;
            double d = PassMap.PixelDistance(W.TownStatics[t].MapX, W.TownStatics[t].MapY, x, y);
            if (_planner.Share(t) > 0) d *= 0.80;
            if (d < bestD) { bestD = d; best = t; }
        }
        return best;
    }
}
