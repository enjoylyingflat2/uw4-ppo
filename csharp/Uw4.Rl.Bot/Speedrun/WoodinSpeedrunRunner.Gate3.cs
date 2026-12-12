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
/// 伍丁單圈分段速通：Gate 3（P7 北海 #192 哈爾舒塔的供品車 ＋ 阿姆斯特丹/漢堡補滿 4–5 艘連射砲戰艦備戰新大陸！）。
/// Core 100% 實證依賴鏈：
///   1. 北海勢力值 SeaAreaInfluence[0]：≥1,000 觸發 E170（德國 sa=2 / 北歐 sa=3 任一港廣場 Plaza[0]）；
///      ≥2,000 ＋ 斯德哥爾摩 (#7) 教堂開 Ruin 3（木條教堂，免地圖！）→ 任一北海港街道觸發 E123！
///   2. 象棋信件支線（唯一合法取得被 E37 下架之 #162 石柱群地圖）：
///      E170(廣場) → 漢堡(#5)公會 E171 → 阿姆斯特丹(#2)公會 E173 → 斯德哥爾摩(#7)公會 E175
///      → 倫敦(#0)公會 E177 → 漢堡(#5)街道 E96＋公會 E179（贈 #162！）→ 倫敦(#0)城門開 Ruin 0 → 街道 E115 取 #174！
///   3. 教堂支線（6.1 小遊戲 Core 自動過關）：
///      E123 → 斯德哥爾摩(#7)教堂 E218 → 漢堡(#5)教堂 E219 取 #181！
///   4. 任一北海碼頭 Pier[3]（#174 + #181）→ E255 合成 #155 泰勒斯的紙地圖 → 最近北海港出海探索 #192！
///   5. 艦隊補強：於北海軍港（阿姆斯特丹 #2 / 漢堡 #5 / 倫敦 #0，武裝 ≥7,000）補買 #15 戰列艦並升級至 4–5 艘 #5 連射砲戰艦！
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    // 僅納入常駐啟用之 11 座北海港（#88 雷利史塔特與 #90 聖馬羅為劇情港，對伍丁未啟用，且所有查詢皆再加 TownQueries.IsActive 防護！）
    private static readonly int[] NorthSeaTowns = { 4, 1, 0, 3, 2, 5, 6, 9, 8, 7, 10 };
    private static readonly int[] NorthSeaWestTowns = { 4, 1, 0, 3, 2, 5, 8 };
    private static readonly int[] NorthSeaBalticTowns = { 6, 9, 7, 10 };
    private static readonly int[] NorthSeaE170Towns = { 5, 6, 7, 8, 9, 10 }; // sa=2(德) or sa=3(北歐)

    private void UpdatePhaseGate3()
    {
        if (_phase == 6 && OwnsItem(193) && HasCompanion(37) && OwnsItem(194) && OwnsItem(184) && OwnsItem(196) && OwnsItem(197))
        {
            _phase = 7;
            if (_log.Count < 4000) _log.Add($"[階段切換] d{_bs.ElapsedDays} 地中海#193+謝爾#37完成 → 進入P7北海(#192＋補滿戰艦)！");
        }
    }

    private void PlanOrdersForGate3()
    {
        int town = _bs.CurrentTown;
        var orders = new List<PortOrder>();
        _battle.MinRapidKiteShips = 3;

        // 0. 怒氣港解怒（Core PalaceRules.cs:164-178：免持股也可進王宮軍投，每輪 bags/100 機率清怒，清完立刻停手；保留 ≥3.5 萬周轉金絕不透支！）
        bool wantDeAnger = (W.Towns[town].TownFlags & 4) != 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town)
            && (_planner.Share(town) > 0 || town is 0 or 2 or 5 or 7);
        if (wantDeAnger && _bs.Gold >= 45000)
        {
            int bags = RichDeAngerBags(_planner.Share(town) > 0 ? 40 : 20);
            orders.Add(NewOrder(town, OrderKind.InvestMil, "王宮軍投解怒", maxBags: bags, reserveGold: 35000));
        }

        // 0.5 疲勞歸零
        if (_bs.PlayerFleet.Fatigue >= InnFatigue(28) && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0 && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"疲勞{_bs.PlayerFleet.Fatigue}旅館睡1天"));

        // 1. 造船廠修船
        if ((W.Towns[town].FacilityBitmask & (1u << 2)) != 0
            && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * 0.90))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "修船"));

        // 2. 水手補給與精簡（北海作戰/攻港期維持 1.25× 戰備水手，和平跑商 1.05× 保續航）
        bool nsCombatPrep = Array.IndexOf(NorthSeaTowns, town) >= 0 && W.Forces[W.PlayerForceId].SeaAreaInfluence[0] < 2050
            && TotalAvailableShare(NorthSeaTowns) < 35 && CountRapidGunShips() >= 2;
        double wantCrewFactor = nsCombatPrep ? 1.25 : 1.05;
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int wantSailors = Math.Min(cap, (int)(req * wantCrewFactor) + 2);
        bool overCrewed = !nsCombatPrep && sailors > req * 1.15 + 8;
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) || (nsCombatPrep && sailors < wantSailors - 15) || overCrewed)
        {
            if (sailors < wantSailors && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0)
                orders.Add(NewOrder(town, OrderKind.RecruitSailors, nsCombatPrep ? "北海募戰備水手" : "補必要水手", allowTreatAll: true, crewFactor: wantCrewFactor));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, overCrewed ? "精簡水手保續航" : "分配水手", crewFactor: wantCrewFactor));
        }

        // 3. 甲板檢查
        if (NeedsDeckUpdate())
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, "更新甲板配置", deckMode: nsCombatPrep ? DeckTemplate.Combat : DeckTemplate.SailTrade));

        PlanPhase7NorthSea(town, orders);
        _port.BeginVisit(orders);
    }

    // ───────────────────────── P7：北海（#192 哈爾舒塔的供品車 ＋ 補滿 4–5 連射戰艦） ─────────────────────────

    /// <summary>LOOP_FIX: a quest port held 100% by a force at war can still be docked at (Core OceanFlow.DockCheckAsync; only the
    /// bot refused, as LATE_FIX found in P9). Rich s6 waited 1,000+ days for Hamburg (E219, #181) to open, hunting F5 fleets it never
    /// caught, Nantes &lt;-&gt; Brest; claude-sail rich s11 4,500 days. RouteNorthSeaStep marks the port in _lateDockTown.
    /// Rich only: its guns fire on the way in, every approach; a normal-money fleet (2 rapid ships) lost its crew there in four
    /// port battles and the game (normal s1, day 2,639). Normal play keeps hunting the port open.</summary>
    private bool DockEnemyQuestPorts => SpeedrunFlags.LoopFix && Rich;
    private bool QuestPortOpen(int t) => DockEnemyQuestPorts || !IsHostileExclusiveTown(t);

    private void PlanPhase7NorthSea(int town, List<PortOrder> orders)
    {
        if (SpeedrunFlags.LoopFix) _lateDockTown = -1;
        int nsInf = W.Forces[W.PlayerForceId].SeaAreaInfluence[0];
        bool inNs = Array.IndexOf(NorthSeaTowns, town) >= 0;
        bool contractedHere = false;

        // 0. 過境港（休達 #12 / 里斯本 #11 / 塞爾維亞 #13）簽 1 袋開自航
        if (!inNs && town is 11 or 12 or 13 && _planner.Share(town) <= 0 && AvailableShareRoom(town) > 0 && _bs.Gold >= 20000)
        {
            contractedHere = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"{_bs.TownName(town)}1袋開自航", maxBags: 1, reserveGold: 15000));
        }

        // 1. 北海主線事件追蹤（所有條件 100% 對齊 Core event_all_triggers_5.json）
        bool willHaveR3 = R.Ruins.IsDiscovered(7);
        bool willHaveE170 = Played(170);
        bool willHaveE171 = Played(171);
        bool willHaveE173 = Played(173);
        bool willHaveE175 = Played(175);
        bool willHaveE177 = Played(177);
        bool willHave162 = OwnsItem(162) || R.Ruins.IsDiscovered(0) || OwnsItem(174) || OwnsItem(155) || OwnsItem(192);
        bool willHave174 = OwnsItem(174) || OwnsItem(155) || OwnsItem(192);
        bool willHaveE218 = Played(218) || OwnsItem(181) || OwnsItem(155) || OwnsItem(192);
        bool willHave181 = OwnsItem(181) || OwnsItem(155) || OwnsItem(192);
        bool willHave155 = OwnsItem(155) || OwnsItem(192);

        //    1.1 斯德哥爾摩 (#7)：開 Ruin 3（木條教堂，免地圖！）＋E175(公會)＋E218(教堂，需 E123)！
        if (town == 7)
        {
            if (!R.Ruins.IsDiscovered(7))
            {
                orders.Add(NewOrder(7, OrderKind.EnterFacility, "斯德哥爾摩教堂開Ruin3(木條教堂)", facilityId: 10));
                willHaveR3 = true;
            }
            if (Played(123) && !willHaveE218)
            {
                orders.Add(NewOrder(7, OrderKind.EnterFacility, "斯德哥爾摩教堂E218神父指示", facilityId: 10));
                willHaveE218 = true;
            }
            if (willHaveE173 && !willHaveE175)
            {
                orders.Add(NewOrder(7, OrderKind.EnterFacility, "斯德哥爾摩公會E175送信往倫敦", facilityId: 5));
                willHaveE175 = true;
            }
        }

        //    1.2 E170：nsInf >= 1,000 時於德國(sa=2)或北歐(sa=3)任一港廣場 Plaza[0] 觸發！
        if (Array.IndexOf(NorthSeaE170Towns, town) >= 0 && nsInf >= 1000 && !willHaveE170 && !willHave162)
        {
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "德/北歐廣場觸發E170漢堡找人", facilityId: 0));
            willHaveE170 = true;
        }

        //    1.3 漢堡 (#5)：公會 E171（接信往阿姆斯特丹） / E179（回信取 #162，需進漢堡街道已觸發 E96）＋教堂 E219（取 #181，需 E218）！
        if (town == 5)
        {
            if (willHaveE170 && !willHaveE171 && !willHave162)
            {
                orders.Add(NewOrder(5, OrderKind.EnterFacility, "漢堡公會E171送信往阿姆斯特丹", facilityId: 5));
                willHaveE171 = true;
            }
            if (Played(96) && !willHave162)
            {
                orders.Add(NewOrder(5, OrderKind.EnterFacility, "漢堡公會E179交信取#162石柱地圖", facilityId: 5));
                willHave162 = true;
            }
            if (willHaveE218 && !willHave181)
            {
                orders.Add(NewOrder(5, OrderKind.EnterFacility, "漢堡教堂E219取#181紅色染料", facilityId: 10));
                willHave181 = true;
            }
        }

        //    1.4 阿姆斯特丹 (#2)：公會 E173（轉信往斯德哥爾摩）
        if (town == 2 && willHaveE171 && !willHaveE173 && !willHave162)
        {
            orders.Add(NewOrder(2, OrderKind.EnterFacility, "阿姆斯特丹公會E173送信往斯德哥爾摩", facilityId: 5));
            willHaveE173 = true;
        }

        //    1.5 倫敦 (#0)：公會 E177（回信往漢堡）＋城門開 Ruin 0（石柱群→街道 E115 取 #174 老舊的羊皮紙）！
        if (town == 0)
        {
            if (willHaveE175 && !willHaveE177 && !willHave162)
            {
                orders.Add(NewOrder(0, OrderKind.EnterFacility, "倫敦公會E177送信回漢堡", facilityId: 5));
                willHaveE177 = true;
            }
            if (willHave162 && !R.Ruins.IsDiscovered(0))
            {
                orders.Add(NewOrder(0, OrderKind.EnterFacility, "倫敦城門開Ruin0→E115取#174羊皮紙", facilityId: 11));
                willHave174 = true;
            }
        }

        //    1.6 合成 #155 泰勒斯的紙地圖（任一北海碼頭 Pier[3]，需 #174 + #181）
        if (inNs && willHave174 && willHave181 && !willHave155)
        {
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "北海碼頭E255合成#155地圖", facilityId: 3));
            willHave155 = true;
        }

        // NORM3: under 3 rapid ships the money goes to the next rapid ship, not to influence (n3Dest: the yard once affordable)
        _norm3Saving = Norm3P7Rebuild(town, orders, out int n3Dest);

        // 2. 北海勢力值衝刺（目標 nsInf >= 2,050 以觸發 E123！）
        bool needNsInf = nsInf < 2050 && !Played(123) && !willHave181 && !OwnsItem(192);
        int availNs = TotalAvailableShare(NorthSeaTowns);
        int maxNsPortAvail = NorthSeaTowns.Where(t => !IsHostileExclusiveTown(t)).Select(AvailableShareRoom).DefaultIfEmpty(0).Max();
        int roomHere = AvailableShareRoom(town);
        bool declaredWarHere = false;

        if (inNs && needNsInf && roomHere >= 3)
        {
            if (_planner.Share(town) <= 0 && !contractedHere && _bs.Gold >= 25000)
            {
                contractedHere = true;
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"北海簽約({_bs.TownName(town)})", maxBags: 20, reserveGold: Math.Max(35000, Norm3Keep)));
            }
        }
        else if (inNs && _planner.Share(town) <= 0 && !contractedHere && roomHere > 0 && _bs.Gold >= 20000)
        {
            contractedHere = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"1袋開通{_bs.TownName(town)}", maxBags: 1, reserveGold: 15000));
        }

        //    2.1 若免費空額不足衝 2,050 → 選出安全可宣戰之北海勢力（避開「獨佔 100% 仍需解任務之母港 #0/#2/#5/#7」者；若無他選才放開！）
        int[] safeNsRivals = PickSafeNorthSeaRivals(willHaveR3, willHaveE173, willHaveE175, willHaveE218, willHave162, willHave181, willHave174);
        if (inNs && needNsInf && availNs < 60 && (W.Towns[town].FacilityBitmask & (1u << 5)) != 0 && safeNsRivals.Length > 0)
        {
            declaredWarHere = TryQueueGuildDeclareWar(town, orders, safeNsRivals);
        }

        //    2.2 單趟商業投資吃滿市占；若全北海免費空額耗盡且本港高持股 ≥80% 且商業未滿 9,700 → 帶「衝發展」直拉商發衝勢力值（零宣戰破 1,000！）
        bool ecoDevBoost = inNs && needNsInf && roomHere < 3 && !declaredWarHere && availNs < 15 && !_norm3Saving
            && _planner.Share(town) >= 80 && W.Towns[town].EconomyDev < 9700 && _bs.Gold >= 80000;
        if (inNs && needNsInf && ((roomHere >= 3 || declaredWarHere) && _bs.Gold >= 60000 || ecoDevBoost)
            && (_planner.Share(town) > 0 || contractedHere))
        {
            orders.Add(NewOrder(town, OrderKind.InvestEco, ecoDevBoost ? $"北海商投衝發展({_bs.TownName(town)})" : $"北海單趟衝勢力({_bs.TownName(town)})",
                maxBags: 100, reserveGold: Math.Max(ecoDevBoost ? 55000 : 45000, Norm3Keep)));
            if (Array.IndexOf(NorthSeaE170Towns, town) >= 0 && !willHaveE170 && !willHave162)
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "投完順手廣場試觸E170", facilityId: 0));
        }

        if (inNs && needNsInf) RichPump(town, 0, 2050, orders, contractedHere);

        // 3. 北海軍港補滿 4–5 艘連射砲 #5 戰艦（備戰 Gate 4 新大陸滅 #18/#19！）
        //    注意：造船廠買船／改造連射砲不需要本港持股（0% 照樣可做！），僅軍事投資拉 7,000 需要 Share > 0！
        int rapidShips = CountRapidGunShips();
        int targetRapid = 5;
        int shipyardGoal = PickNorthSeaShipyard();
        bool has3GunNonRapid = _bs.PlayerShips.Any(s => s.CannonId < 5 && s.RoomTypes.Count(r => r == 8) >= 3);
        long upgradeGoldMin = has3GunNonRapid ? 85000 : 155000;
        bool needFleetRebuild = rapidShips < 4 || (rapidShips < targetRapid && (_bs.Gold >= 260000 || _bs.ShipCount < 5));
        bool isNsShipyard = inNs && (W.Towns[town].FacilityBitmask & (1u << 2)) != 0;

        if (inNs && needFleetRebuild && !_norm3Saving)
        {
            if (town == shipyardGoal && (_planner.Share(town) > 0 || contractedHere)
                && W.Towns[town].MilitaryDev < 7000 && !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _bs.Gold >= 90000)
            {
                orders.Add(NewOrder(town, OrderKind.InvestMil, $"北海軍港拉7000({_bs.TownName(town)},現{W.Towns[town].MilitaryDev})", maxBags: 100, reserveGold: 55000));
                if (Array.IndexOf(NorthSeaE170Towns, town) >= 0 && !willHaveE170 && !willHave162)
                    orders.Add(NewOrder(town, OrderKind.EnterFacility, "軍投完順手廣場試觸E170", facilityId: 0));
            }
            if (isNsShipyard && (town == shipyardGoal || W.Towns[town].MilitaryDev >= 7000))
            {
                // 若已經有 3 砲台未裝 #5 的船（如剛買的 #15 戰列艦）且軍港 ≥7,000，先裝連射砲（只需 ~7 萬金）！
                long estGoldForShip = _bs.Gold;
                if (W.Towns[town].MilitaryDev >= 7000 && rapidShips < targetRapid && _bs.Gold >= upgradeGoldMin)
                {
                    if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "改造前清倉賣貨", destinationTownId: town, reserveGold: 0, sellOnly: true));
                    int canDo = has3GunNonRapid
                        ? (_bs.Gold >= 240000 ? 3 : (_bs.Gold >= 165000 ? 2 : 1))
                        : (_bs.Gold >= 380000 ? 3 : (_bs.Gold >= 260000 ? 2 : 1));
                    // NORM_FIX: only ships we have can be refitted (s3: 2 rapid ships of 2 booked 465k of refits, never bought a hull)
                    if (NormOn) canDo = Math.Min(canDo, _bs.PlayerShips.Count(s => !(s.CannonId >= 5 && s.RoomTypes.Count(r => r == 8) >= 3)));
                    EnqueueRapidFireUpgrade(orders, maxNew: Math.Min(targetRapid - rapidShips, canDo), townId: town);
                    orders.Add(NewOrder(town, OrderKind.RecruitSailors, "補完連射艦募水手", allowTreatAll: true, crewFactor: 1.10));
                    orders.Add(NewOrder(town, OrderKind.CrewAlloc, "分配水手", crewFactor: 1.10));
                    orders.Add(NewOrder(town, OrderKind.ApplyDeck, "更新甲板", deckMode: DeckTemplate.SailTrade));
                    estGoldForShip -= canDo * (has3GunNonRapid ? 85000 : 155000);
                }
                // 船數不足 5 艘（或只剩 ≤2 艘危急狀態）：優先買 #15 戰列艦（北海專屬 3 砲台超強戰艦！需武裝 ≥2,500），否則買 #8 大型北海三桅方帆船！
                bool emergencyShip = _bs.ShipCount <= 2 && estGoldForShip >= 70000 && W.Towns[town].MilitaryDev >= 700;
                if (_bs.ShipCount < 5 && ((estGoldForShip >= 130000 && W.Towns[town].MilitaryDev >= 700) || emergencyShip))
                {
                    int shipType = (W.Towns[town].MilitaryDev >= 2500 && estGoldForShip >= 130000) ? 15 : 8;
                    orders.Add(NewOrder(town, OrderKind.BuyNewShip, $"北海補建戰艦(type={shipType})", targetShipId: shipType, reserveGold: 30000));
                    orders.Add(NewOrder(town, OrderKind.RecruitSailors, "新戰艦募水手", allowTreatAll: true, crewFactor: 1.10));
                    orders.Add(NewOrder(town, OrderKind.CrewAlloc, "新戰艦分配水手", crewFactor: 1.10));
                }
            }
        }
        //    3.1 若北海免費空額已耗盡仍差勢力值 → 於任一已持股未滿軍發港軍投收尾（優先 ≥50%，無則放寬至 ≥25%）
        bool hasHighNsMil = NorthSeaTowns.Any(t => TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && _planner.Share(t) >= 50 && W.Towns[t].MilitaryDev < 9700);
        int minNsMilShare = hasHighNsMil ? 50 : 25;
        if (inNs && needNsInf && roomHere < 10 && !declaredWarHere && (availNs < 25 || maxNsPortAvail < 5)
            && _planner.Share(town) >= minNsMilShare && W.Towns[town].MilitaryDev < 9700 && _bs.Gold >= 80000
            && !orders.Any(o => o.Kind == OrderKind.InvestMil) && !_norm3Saving)
        {
            orders.Add(NewOrder(town, OrderKind.InvestMil, $"北海高持股軍投({_bs.TownName(town)},{_planner.Share(town)}%)", maxBags: 100, reserveGold: 55000));
            if (Array.IndexOf(NorthSeaE170Towns, town) >= 0 && !willHaveE170 && !willHave162)
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "軍投完順手廣場試觸E170", facilityId: 0));
        }

        // 4. 已持 #155 且站在距 #192 最近的北海港 → 立刻出海探索 #192 哈爾舒塔的供品車！
        bool readySearch192 = willHave155 && !OwnsItem(192);
        if (readySearch192 && inNs)
        {
            Item it = W.Items[192];
            int bestLaunch = NearestOwnedOrAnyTownToPos(it.PosX, it.PosY, NorthSeaTowns);
            double distHere = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, it.PosX, it.PosY);
            if (town == bestLaunch || distHere <= 550)
            {
                if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                    orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "賣貨後出海取#192", destinationTownId: 2, reserveGold: 15000, sellOnly: true));
                _activeSearchItem = 192;
                _searchTries = 0;
                orders.Add(NewOrder(town, OrderKind.Depart, "出海探索#192哈爾舒塔的供品車", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
                LogPort(town, "P7", -1, orders, $"nsInf={nsInf} rapid={rapidShips} #174={willHave174} #181={willHave181} #155={willHave155} SEARCH#192 dist={distHere:F0}");
                return;
            }
        }

        //    4.2 若全北海免費空額已耗盡（含已宣戰對手仍 100% 獨佔各港！）：
        //        Core SettlePlayerBattleShares：贏 1 場海戰，3,333px 內所有交戰敵港立刻全扣 -2%（100% 獨佔港瞬間變 98% 可進港收割！）
        //        安全機制：克利福德 #4 嚴守 rapidShips >= 3；若無可用軍港且 av < 15 陷入 2 連射死鎖（s04/s12/s26），允許 2 連射只打 #1/#2/#5 商會弱艦（≤3 艘）或弱城（≤3,200）破局！
        int[] warRivals = new[] { 1, 2, 5, 4 }.Where(f => AtWar(f) && NorthSeaTowns.Any(t => W.Towns[t].ForceShares.Any(s => s.ForceId == f && s.SharePercent > 0))).ToArray();
        int[] huntPool = safeNsRivals.Concat(warRivals).Distinct().ToArray();
        // 僅在「現在就卡在該任務港」時才為任務港主動開戰（絕不在 nsInf=260 且 av=276 時提早狂打 7 場無謂海戰損船，徹底修掉 s09/s13/s24！）
        bool questPortClosed = (willHaveE171 && !willHaveE173 && !willHave162 && IsHostileExclusiveTown(2))
            || (((nsInf >= 1400 && !willHaveR3) || (willHaveE173 && !willHaveE175 && !willHave162) || (Played(123) && !willHaveE218 && !willHave181)) && IsHostileExclusiveTown(7))
            || (((nsInf >= 1000 && !willHaveE171 && !willHave162) || (willHaveE177 && !willHave162) || (willHaveE218 && !willHave181)) && IsHostileExclusiveTown(5))
            || (((willHaveE175 && !willHaveE177 && !willHave162) || (willHave162 && !willHave174)) && IsHostileExclusiveTown(0));
        // LOOP_FIX: a closed quest port gets a truce letter (its guns shoot the fleet on the way in: rich s6 replay, flagship at
        // 5/70 hull); rich no longer hunts it open, it docks there anyway (QuestPortOpen)
        bool needHostileQuestOpen = questPortClosed && !DockEnemyQuestPorts;
        // 若勢力值已達標（或已拿 #192）且所有任務港已解鎖、卻還和敵勢力交戰導致艦隊被反覆攔截（如 s14/s17/s19/s20）→ 順路在公會簽停戰保船！
        if (inNs && (!needNsInf || OwnsItem(192)) && !needHostileQuestOpen && warRivals.Length > 0
            && (_bs.ShipCount < 5 || rapidShips < 4 || SpeedrunFlags.LoopFix && questPortClosed) && (W.Towns[town].FacilityBitmask & (1u << 5)) != 0)
        {
            TryQueueGuildTruce(town, orders, warRivals[0]);
        }
        // 若附近就有可用軍港（已 7,000 或我方有持股可拉 7,000）、手頭充裕且連射艦 < 3（或已有 7,000 軍港且 < 4），先補戰艦再出戰！
        bool canRebuildAtGoal = shipyardGoal >= 0 && (W.Towns[shipyardGoal].MilitaryDev >= 7000 || _planner.Share(shipyardGoal) > 0);
        bool upgradeFirst = canRebuildAtGoal && town != shipyardGoal
            && ((rapidShips < 4 && _bs.Gold >= upgradeGoldMin + 15000 && W.Towns[shipyardGoal].MilitaryDev >= 7000)
                || (rapidShips < 3 && _bs.Gold >= 220000));
        bool weakSeaCrack = rapidShips == 2 && !canRebuildAtGoal && availNs < 5 && _bs.ShipCount >= 4;
        bool healthyForCombat = (rapidShips >= 3 || weakSeaCrack) && _nav.MinHullRatio() >= 0.85 && _bs.PlayerFleet.Fatigue < 35;
        if (inNs && !upgradeFirst && healthyForCombat && (needNsInf && (availNs < 25 || maxNsPortAvail < 5) || needHostileQuestOpen) && !declaredWarHere)
        {
            // 先找海上弱敵艦開打（偏好 #1/#2/#5 商會艦隊、距 1,400px 內；贏 1 場＝北海全敵港 -2% 全面開鎖！）
            int[] effHuntPool = weakSeaCrack ? huntPool.Where(f => f != 4).ToArray() : huntPool;
            int targetFleet = effHuntPool.Length > 0 ? FindWeakNorthSeaFleet(effHuntPool, maxShips: weakSeaCrack ? 3 : 5) : -1;
            if (targetFleet >= 0)
            {
                Fleet rf = W.Fleets[targetFleet];
                int rForce = _nav.War.FleetForceOf(rf);
                double distHere = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, rf.PosX, rf.PosY);
                if (distHere <= 1400)
                {
                    if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "出戰開戰前清貨", destinationTownId: 2, reserveGold: 15000, sellOnly: true));
                    _activeHuntFleet = targetFleet;
                    _huntStartEngaged = _battle.Engaged;
                    _chaseStartDay = _bs.ElapsedDays;
                    _lastChaseUpdateStep = _bs.Steps;
                    _battle.MinRapidKiteShips = weakSeaCrack ? 2 : 3;
                    _combat.BeginHunt(targetFleet, declare: !AtWar(rForce), $"北海獵艦破獨佔 f#{rForce} fleet#{targetFleet}");
                    orders.Add(NewOrder(town, OrderKind.Depart, $"出海獵殺北海勢力#{rForce}破獨佔", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
                    LogPort(town, "P7", -1, orders, $"nsInf={nsInf}(av={availNs}) HUNT_NS_F{rForce}#{targetFleet} dist={distHere:F0}");
                    return;
                }
            }
            // 無近距弱敵艦可打 → 顯式攻港開城（嚴守 rapidShips >= 3、滿編水手與現金 ≥8 萬金，絕不缺糧缺水手硬攻導致回標題！）
            bool siegeCrewOk = _nav.SailableDays() >= 8 && _bs.PlayerShips.All(s => s.SailorCount >= R.Ships.RequiredCrew(s));
            int siegeTarget = (rapidShips >= 3 && siegeCrewOk) ? PickNorthSeaSiegeTarget(town, willHaveR3, willHaveE173, willHaveE175, willHaveE218, willHave162, willHave181, willHave174, maxMil: 4200) : -1;
            if (siegeTarget >= 0 && _bs.Gold >= 80000)
            {
                double sd = PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[siegeTarget].MapX, W.TownStatics[siegeTarget].MapY);
                if (sd <= 1200)
                {
                    if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "攻港前清貨", destinationTownId: 2, reserveGold: 15000, sellOnly: true));
                    TownStatic tst = W.TownStatics[siegeTarget];
                    _siegeSpot = NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, siegeTarget) ?? (tst.SeaEntryX, tst.SeaEntryY);
                    _activeSiegeTown = siegeTarget;
                    _chaseStartDay = _bs.ElapsedDays;
                    _battle.MinRapidKiteShips = 3;
                    _combat.BeginSiege(siegeTarget, $"北海顯式攻港({_bs.TownName(siegeTarget)})");
                    orders.Add(NewOrder(town, OrderKind.Depart, $"出港攻打{_bs.TownName(siegeTarget)}破獨佔", destX: _siegeSpot.Value.X, destY: _siegeSpot.Value.Y, allowAutoSail: false));
                    LogPort(town, "P7", -1, orders, $"nsInf={nsInf}(av={availNs}) SIEGE_NS#{siegeTarget}({_bs.TownName(siegeTarget)},mil={W.Towns[siegeTarget].MilitaryDev})");
                    return;
                }
            }
        }

        bool willInvestHere = orders.Any(o => o.Kind is OrderKind.InvestEco or OrderKind.InvestMil);
        long estGoldAfter = willInvestHere ? 50000 : _bs.Gold;
        int nextDest = ChooseNextP7(town, nsInf, inNs, willHaveR3, willHaveE170, willHaveE171, willHaveE173, willHaveE175, willHaveE177, willHave162, willHave174, willHaveE218, willHave181, willHave155, rapidShips, shipyardGoal, estGoldAfter, upgradeGoldMin);
        // NORM3 yard: step there inside the North Sea; from the south only a yard outside it (Seville) is sailed to directly
        if (n3Dest == town || n3Dest >= 0 && inNs) nextDest = n3Dest == town ? town : RouteNorthSeaStep(town, n3Dest);
        else if (n3Dest >= 0 && Array.IndexOf(NorthSeaTowns, n3Dest) < 0) nextDest = n3Dest;
        int tradeRes = Math.Min(15000, (int)(_bs.Gold / 4));
        // 地中海遠洋北上轉場段若現金 ≥20 萬則只賣不買保滿水糧全速北上；若專程跑伊比利⇄南特跨區補商本且本港有持股則正常賣買！
        bool p7SellOnly = !inNs && (_bs.Gold >= 200000 || town is not (11 or 12 or 13) || _planner.Share(town) <= 0);
        if ((_planner.Share(town) > 0 || contractedHere) && nextDest >= 0 && ((!p7SellOnly && _planner.Share(nextDest) > 0) || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, p7SellOnly ? $"P7清貨北上→{_bs.TownName(nextDest)}" : $"P7賣買→{_bs.TownName(nextDest)}", destinationTownId: nextDest, reserveGold: tradeRes, sellOnly: p7SellOnly));
        orders.Add(NewOrder(town, OrderKind.Depart, $"P7往{_bs.TownName(nextDest)}", destinationTownId: nextDest, allowAutoSail: true));
        LogPort(town, "P7", nextDest, orders, $"nsInf={nsInf}(av={availNs}) rapid={rapidShips}/{_bs.ShipCount} r3={willHaveR3} e170={willHaveE170} e171={willHaveE171} e173={willHaveE173} e175={willHaveE175} e177={willHaveE177} #162={willHave162} #174={willHave174} e123={Played(123)} e218={willHaveE218} #181={willHave181} #155={willHave155}");
    }

    private int ChooseNextP7(
        int town, int nsInf, bool inNs,
        bool hasR3, bool hasE170, bool hasE171, bool hasE173, bool hasE175, bool hasE177,
        bool has162, bool has174, bool hasE218, bool has181, bool has155,
        int rapidShips, int shipyardGoal, long estGoldAfter, long upgradeGoldMin)
    {
        // A. 從地中海／伊比利北上（若專程南下伊比利跑商籌錢且現金仍 <9 萬、且北海持股港 ≤1 座，容許在伊比利已持股港間多跑一趟賺足商本再北返！）
        if (!inNs)
        {
            if (town is 11 or 12 or 13 && _bs.Gold < 90000 && NorthSeaTowns.Count(t => _planner.Share(t) > 0) <= 1)
            {
                int ibTrade = PickNorthSeaTradePort(town);
                if (ibTrade >= 0 && ibTrade != town && _planner.Share(ibTrade) > 0) return ibTrade;
            }
            int gib = !IsHostileExclusiveTown(12) ? 12 : (!IsHostileExclusiveTown(13) ? 13 : 11);
            int iberia = !IsHostileExclusiveTown(11) ? 11 : (!IsHostileExclusiveTown(13) ? 13 : 4);
            int nsEntry = !IsHostileExclusiveTown(4) ? 4 : (!IsHostileExclusiveTown(1) ? 1 : 2);
            return town switch
            {
                25 or 24 or 21 or 19 or 20 or 22 => 26,
                26 or 17 => 28,
                28 or 27 or 14 => gib,
                12 or 13 => iberia == town ? nsEntry : iberia,
                11 or 31 or 30 => nsEntry,
                _ => gib,
            };
        }

        // B. 已持 #155 但還沒撈 #192 → 直奔最近北海發射港！
        if (has155 && !OwnsItem(192))
        {
            Item it = W.Items[192];
            int launch = NearestOwnedOrAnyTownToPos(it.PosX, it.PosY, NorthSeaTowns);
            return RouteNorthSeaStep(town, launch);
        }

        // B2. 若剛進北海且有可用軍港＋手頭充裕、連射戰艦不足（<4 且已有 7,000，或 <3 且有 ≥22 萬可就地拉 7,000 補艦）→ 立刻去軍港補艦！
        bool canRebuildGoal = shipyardGoal >= 0 && (W.Towns[shipyardGoal].MilitaryDev >= 7000 || _planner.Share(shipyardGoal) > 0);
        if (canRebuildGoal && town != shipyardGoal
            && ((rapidShips < 4 && _bs.Gold >= upgradeGoldMin + 10000 && W.Towns[shipyardGoal].MilitaryDev >= 7000)
                || (rapidShips < 3 && _bs.Gold >= 220000)))
            return RouteNorthSeaStep(town, shipyardGoal);

        // C. 已收 #192 但還沒補到 ≥4 艘連射砲戰艦 → 嚴格對齊 upgradeGoldMin，杜絕 130k..160k 無交易空轉死帶！
        if (OwnsItem(192) && rapidShips < 4)
        {
            long needGold = (canRebuildGoal && W.Towns[shipyardGoal].MilitaryDev >= 7000) ? upgradeGoldMin : 110000;
            if (estGoldAfter < needGold)
                return PickNorthSeaTradePort(town);
            if (canRebuildGoal && town != shipyardGoal)
                return RouteNorthSeaStep(town, shipyardGoal);
            // 人已在 shipyardGoal 剛完成一輪軍投／買船／改造：跳最近已持股商港賺一趟再回港觸發下一輪！
            return PickNorthSeaTradePort(town);
        }

        // D. 已持 #174 + #181 但還沒合成 #155（通常在同港已做完，兜底跳最近港碼頭）
        if (has174 && has181 && !has155)
            return RouteNorthSeaStep(town, town == 0 ? 2 : 0);

        // E. 已持 #162 但還沒拿 #174 → 直奔倫敦 (#0) 城門開 Ruin 0！
        if (has162 && !has174 && QuestPortOpen(0))
            return RouteNorthSeaStep(town, 0);

        // F. 同時檢查漢堡 (#5) 可一次收尾的任務：E179(#162) 或 E219(#181) 或 E171！
        bool hamburgHasWork = (hasE177 && !has162) || (hasE218 && !has181) || (hasE170 && !hasE171 && !has162);
        if (hamburgHasWork && town != 5 && QuestPortOpen(5))
        {
            // 若斯德哥爾摩 (#7) 也有 E218 待觸發且人已在波羅的海側，順手先點 #7 再回漢堡一趟雙收！
            if (Played(123) && !hasE218 && Array.IndexOf(NorthSeaBalticTowns, town) >= 0 && QuestPortOpen(7))
                return RouteNorthSeaStep(town, 7);
            return RouteNorthSeaStep(town, 5);
        }

        // G. 象棋信件鏈進度優先推進（漢堡#5 → 阿姆斯特丹#2 → 斯德哥爾摩#7 → 倫敦#0 → 漢堡#5）
        if (hasE171 && !hasE173 && !has162 && QuestPortOpen(2))
            return RouteNorthSeaStep(town, 2);
        if (hasE173 && !hasE175 && !has162 && QuestPortOpen(7))
            return RouteNorthSeaStep(town, 7);
        if (hasE175 && !hasE177 && !has162 && QuestPortOpen(0))
            return RouteNorthSeaStep(town, 0);

        // H. 若已觸發 E123 還沒解 E218 → 去斯德哥爾摩 (#7) 教堂！
        if (Played(123) && !hasE218 && QuestPortOpen(7))
            return RouteNorthSeaStep(town, 7);

        // I. 若 nsInf >= 1,000 還沒觸發 E170 → 跳最近德/北歐港（漢堡 #5 首選，同港廣場+公會一次做完 E170+E171！）
        if (nsInf >= 1000 && !hasE170 && !has162)
            return RouteNorthSeaStep(town, !IsHostileExclusiveTown(5) ? 5 : 6);

        // J. 還沒開斯德哥爾摩 Ruin 3（且已到達波羅的海附近或 nsInf >= 1,500）→ 順路開 Ruin 3！
        if (!hasR3 && (nsInf >= 1400 || Array.IndexOf(NorthSeaBalticTowns, town) >= 0) && QuestPortOpen(7))
            return RouteNorthSeaStep(town, 7);

        // K. 衝北海勢力值至 2,050（使用估計投完餘額 estGoldAfter；若為已持股對已持股商路（如 4↔6 / 4↔11），直接直飛不經 0% 持股中繼港，確保 TradeSingleVisit 滿艙賺差價！）
        if (nsInf < 2050 && !Played(123) && !has181)
        {
            // NORM3: saving for a rapid ship: free share is still worth a visit, development is not
            if (_norm3Saving && TotalAvailableShare(NorthSeaTowns) < 25) return PickNorthSeaTradePort(town);
            int inv = PickNextNorthSeaInvestPort(town, shipyardGoal, estGoldAfter);
            if (inv >= 0 && inv != town)
            {
                bool directOwnedTrade = _planner.Share(town) > 0 && _planner.Share(inv) > 0
                    && PassMap.PixelDistance(W.TownStatics[town].MapX, W.TownStatics[town].MapY, W.TownStatics[inv].MapX, W.TownStatics[inv].MapY) <= 1850;
                if (directOwnedTrade || Array.IndexOf(NorthSeaTowns, inv) < 0) return inv;
                return RouteNorthSeaStep(town, inv);
            }
        }

        // L. 若條件皆齊（Ruin 3 + nsInf >= 2,000）還沒觸發 E123 → 進任一最近非敵獨佔北海港街道即觸發（絕不回傳自身造成原地卡死！）
        if (!hasR3 && QuestPortOpen(7)) return RouteNorthSeaStep(town, 7);
        int hop = NorthSeaTowns.FirstOrDefault(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t));
        int stepped = RouteNorthSeaStep(town, hop);
        if (stepped == town)
            stepped = NorthSeaTowns.FirstOrDefault(t => t != town && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t));
        return GuardBounce(stepped, NorthSeaTowns, town);
    }

    /// <summary>LOOP_FIX: a transit port in city anger (we attacked it) is refused by the navigator, which sails for the nearest
    /// other port instead, here the one we left (normal s3: Hamburg -> Copenhagen -> Hamburg every 5 days for 400 days, on the way
    /// to Stockholm for E175). Then sail for the goal itself.</summary>
    private int RouteNorthSeaStep(int cur, int goal)
    {
        int step = NorthSeaStep(cur, goal);
        return SpeedrunFlags.LoopFix && step != goal && step != cur && _nav.AngryBlocked(step) ? goal : step;
    }

    /// <summary>北海沿海與日德蘭半島安全分段導航：#6/#7/#9/#10 為波羅的海側，跨海峽必經 #9(哥本哈根) ↔ #5(漢堡)/#2(阿姆斯特丹)，徹底杜絕 6↔9 乒乓！</summary>
    private int NorthSeaStep(int cur, int goal)
    {
        if (cur == goal) return goal;
        if (IsHostileExclusiveTown(goal))
        {
            if (!DockEnemyQuestPorts) return cur;
            _lateDockTown = goal; // LOOP_FIX rich: dock there anyway (see QuestPortOpen)
        }

        bool curBaltic = cur is 6 or 7 or 9 or 10;
        bool goalBaltic = goal is 6 or 7 or 9 or 10;
        if (curBaltic != goalBaltic)
        {
            if (!curBaltic)
            {
                if (cur is 4 or 1 or 0 && !IsHostileExclusiveTown(2)) return 2;
                if (goal != 9 && !IsHostileExclusiveTown(9)) return 9;
            }
            else
            {
                if (cur != 9 && !IsHostileExclusiveTown(9)) return 9;
                if (goal is 4 or 1 or 0 or 3 && !IsHostileExclusiveTown(2)) return 2;
                if (goal != 5 && goal != 2 && !IsHostileExclusiveTown(5)) return 5;
            }
        }
        double d = PassMap.PixelDistance(W.TownStatics[cur].MapX, W.TownStatics[cur].MapY, W.TownStatics[goal].MapX, W.TownStatics[goal].MapY);
        if (d > 1400 && cur != 2 && goal != 2 && !IsHostileExclusiveTown(2) && !curBaltic && !goalBaltic)
            return 2;
        return goal;
    }

    private bool HoldsExclusive(int townId, int forceId)
    {
        return W.Towns[townId].ForceShares.Any(s => s.ForceId == forceId && s.SharePercent >= 100);
    }

    private int[] PickSafeNorthSeaRivals(bool hasR3, bool hasE173, bool hasE175, bool hasE218, bool has162, bool has181, bool has174)
    {
        // 第一梯隊：未 100% 獨佔任何尚未完成任務港 (#0/#2/#5/#7) 之北海勢力（完全零副作用！）
        var neededPorts = new List<int>();
        if (!hasE173 && !has162) neededPorts.Add(2);
        if (!hasR3 || (!hasE175 && !has162) || (!hasE218 && !has181)) neededPorts.Add(7);
        if (!has162 || !has181) neededPorts.Add(5);
        if (!has174) neededPorts.Add(0);

        int[] weakOrder = { 1, 2, 5 }; // 嚴格優先弱商會（不駐守英吉利海峽、無重砲戰列艦！）
        var tier1 = new List<int>();
        var tier2 = new List<int>();
        int weakTotalShare = 0;
        foreach (int f in weakOrder)
        {
            int totalSh = NorthSeaTowns.Sum(t => W.Towns[t].ForceShares.Where(s => s.ForceId == f).Sum(s => (int)s.SharePercent));
            // A hostile Bruges can block the Channel even on a supply diversion to London.
            if (P2MoneyLate && HoldsExclusive(3, f)) continue;
            weakTotalShare += totalSh;
            if (AtWar(f) || totalSh < 15) continue;
            tier2.Add(f);
            if (!neededPorts.Any(p => HoldsExclusive(p, f))) tier1.Add(f);
        }
        if (tier1.Count > 0) return tier1.ToArray();
        if (TotalAvailableShare(NorthSeaTowns) < 25 && CountRapidGunShips() >= 3 && tier2.Count > 0)
            return tier2.ToArray();
        // 僅在 #1/#2/#5 三商會合計市占 < 80%（代表克利福德軍 #4 幾乎統一全北海！）且我方有 ≥3 艘連射戰艦且 #174 已完成或無他路時才碰 #4！
        if (!AtWar(4) && weakTotalShare < 80 && TotalAvailableShare(NorthSeaTowns) < 25 && CountRapidGunShips() >= 3)
        {
            int f4Sh = NorthSeaTowns.Sum(t => W.Towns[t].ForceShares.Where(s => s.ForceId == 4).Sum(s => (int)s.SharePercent));
            if (f4Sh >= 40 && (has174 || !HoldsExclusive(0, 4) || weakTotalShare < 30))
                return new[] { 4 };
        }
        return Array.Empty<int>();
    }

    private int FindWeakNorthSeaFleet(int[] forces, int maxShips = 5)
    {
        // 優先找非 #4 克利福德且船數 ≤3 的商會弱艦，避免硬撞 5 艘重砲戰列艦主力！
        int best = -1;
        double bestScore = double.MaxValue;
        (int fx, int fy) = _nav.FleetPos();
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if (!IsNpcFleetAtSea(f)) continue;
            int rf = _nav.War.FleetForceOf(f);
            if (Array.IndexOf(forces, rf) < 0) continue;
            int ships = f.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length);
            if (ships > maxShips) continue;
            if (rf == 4 && ships >= 4) continue; // 避開克利福德 4–5 艘重砲主力艦隊！
            double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
            double sc = d + ships * 250.0 + (rf == 4 ? 1200.0 : 0.0);
            if (sc < bestScore) { bestScore = sc; best = i; }
        }
        return best;
    }

    private int PickNorthSeaSiegeTarget(int curTown, bool hasR3, bool hasE173, bool hasE175, bool hasE218, bool has162, bool has181, bool has174, int maxMil = 4200)
    {
        // 1. 優先打開被 100% 敵佔的必要任務港（城防 ≤ 4,800 才打，避免硬撞重砲塞港！）
        int[] questPorts = { 5, 2, 7, 0 };
        foreach (int q in questPorts)
        {
            bool needed = q switch
            {
                2 => !hasE173 && !has162,
                7 => !hasR3 || (!hasE175 && !has162) || (!hasE218 && !has181),
                5 => !has162 || !has181,
                0 => !has174,
                _ => false,
            };
            if (needed && IsHostileExclusiveTown(q) && W.Towns[q].MilitaryDev <= Math.Min(4800, maxMil + 600)) return q;
        }
        // 2. 否則挑城防最低（≤ maxMil！）的 100% 佔有港開城（開城即得 10% 持股，絕不無故撞倫敦 #0 觸怒克利福德！）
        TownStatic cur = W.TownStatics[curTown];
        int best = -1;
        double bestScore = double.MaxValue;
        foreach (int t in NorthSeaTowns)
        {
            if (t == curTown || !TownQueries.IsActive(W, t) || _planner.Share(t) > 0) continue;
            if (AvailableShareRoom(t) > 0) continue;
            if (W.Towns[t].MilitaryDev > maxMil) continue;
            // 絕不無故攻打克利福德 #4 獨佔的倫敦 #0 / 布利斯特 #1 觸發英吉利海峽封鎖！
            if (!AtWar(4) && (t == 0 || t == 1) && HoldsExclusive(t, 4)) continue;
            try { if (R.NavalBattle.ClassifyTownTarget(t) != TownTargetVerdict.Attackable) continue; } catch { continue; }
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            double sc = W.Towns[t].MilitaryDev + d * 1.5;
            if (sc < bestScore) { bestScore = sc; best = t; }
        }
        return best;
    }

    private int PickNorthSeaShipyard()
    {
        // 1. 優先挑選「武裝已達 ≥7,000」且非敵獨佔之北海造船廠（0% 持股也能立刻買 #15 戰列艦＋裝 #5 連射砲！）
        foreach (int t in NorthSeaTowns)
            if (TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && (W.Towns[t].FacilityBitmask & (1u << 2)) != 0
                && W.Towns[t].MilitaryDev >= 7000)
                return t;
        // 2. 次優先：我方「已有持股（Share > 0）」且有造船廠的北海港（才能用 InvestMil 拉至 7,000！徹底修掉 s11 坐擁 86 萬金在 0% 港乾等 700 天！）
        int bestOwned = -1;
        int bestOwnedScore = int.MinValue;
        foreach (int t in NorthSeaTowns)
        {
            if (!TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t) || (W.Towns[t].FacilityBitmask & (1u << 2)) == 0) continue;
            if (_planner.Share(t) <= 0) continue;
            int sc = W.Towns[t].MilitaryDev + _planner.Share(t) * 20;
            if (sc > bestOwnedScore) { bestOwnedScore = sc; bestOwned = t; }
        }
        if (bestOwned >= 0) return bestOwned;
        // 3. 最後兜底：可簽約且武裝最高之北海船廠
        int best = 2;
        int bestScore = int.MinValue;
        foreach (int t in NorthSeaTowns)
        {
            if (!TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t) || (W.Towns[t].FacilityBitmask & (1u << 2)) == 0) continue;
            int sc = W.Towns[t].MilitaryDev + (AvailableShareRoom(t) > 0 ? 3000 : 0) + (t is 2 or 5 or 0 ? 500 : 0);
            if (sc > bestScore) { bestScore = sc; best = t; }
        }
        return best;
    }

    private int PickNextNorthSeaInvestPort(int curTown, int shipyardGoal, long estGoldAfter)
    {
        TownStatic cur = W.TownStatics[curTown];
        int totalAvail = TotalAvailableShare(NorthSeaTowns);
        int maxAvail = NorthSeaTowns.Where(t => TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t)).Select(AvailableShareRoom).DefaultIfEmpty(0).Max();
        bool allowDev = totalAvail < 25 || maxAvail < 5;
        bool hasHighMil = NorthSeaTowns.Any(t => TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && _planner.Share(t) >= 50 && W.Towns[t].MilitaryDev < 9700);
        int minMilSh = hasHighMil ? 50 : 25;

        if (estGoldAfter >= 65000)
        {
            int best = -1;
            double bestScore = double.MinValue;
            foreach (int t in NorthSeaTowns)
            {
                if (t == curTown || !TownQueries.IsActive(W, t) || IsHostileExclusiveTown(t)) continue;
                int avail = AvailableShareRoom(t);
                bool canEcoBoost = allowDev && avail < 3 && _planner.Share(t) >= 80 && W.Towns[t].EconomyDev < 9700 && estGoldAfter >= 80000;
                bool canMil = (allowDev || (t == shipyardGoal && CountRapidGunShips() < 4 && W.Towns[t].MilitaryDev < 7000))
                    && avail < 10 && _planner.Share(t) >= minMilSh && W.Towns[t].MilitaryDev < 9700 && estGoldAfter >= 80000;
                if (avail < 5 && !canEcoBoost && !canMil) continue;
                double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
                int k = W.Towns[t].EconomyDev + W.Towns[t].MilitaryDev + 1000;
                double gain = avail >= 5
                    ? (k * avail / 2000.0) * 14.0
                    : (canEcoBoost ? (9700 - W.Towns[t].EconomyDev) : (9700 - W.Towns[t].MilitaryDev)) * (_planner.Share(t) / 100.0) * 0.55;
                double score = gain - d * 1.4 + (_planner.Share(t) > 0 ? 300.0 : 0.0);
                if (score > bestScore) { bestScore = score; best = t; }
            }
            if (best >= 0) return best;
        }

        return PickNorthSeaTradePort(curTown);
    }

    private int PickNorthSeaTradePort(int curTown, int[]? poolOverride = null)
    {
        TownStatic cur = W.TownStatics[curTown];
        var held = _planner.HeldCargo();
        int free = Math.Max(0, _planner.CargoCapacity() - held.Count);
        long budget = Math.Max(0, _bs.Gold - Math.Min(15000, _bs.Gold / 4));
        bool filterAngry = poolOverride == null;
        bool canBuyHere = _planner.Share(curTown) > 0 && (!filterAngry || (W.Towns[curTown].TownFlags & 4) == 0);

        // 同時納入已持股之北海港＋近鄰伊比利港（#11/#13/#12），北海段嚴格排除怒港（交易所關閉，杜絕 s11 南特↔布魯日空跑 66 趟 400 天！）
        int[] tradePool = poolOverride ?? NorthSeaTowns.Concat(new[] { 11, 13, 12 }).ToArray();
        var owned = tradePool.Where(t => TownQueries.IsActive(W, t) && _planner.Share(t) > 0 && !IsHostileExclusiveTown(t) && (!filterAngry || (W.Towns[t].TownFlags & 4) == 0)).Distinct().ToList();

        // Before the 1,000 influence event, keep the original approach from unowned ports.
        if (Norm4On && _phase == 7 && poolOverride == null
            && (_planner.Share(curTown) > 0 || W.Forces[W.PlayerForceId].SeaAreaInfluence[0] >= 1000)
            && Norm4TradePort(curTown, owned) is int trade)
            return trade;

        int best = -1;
        double bestScore = 0;
        foreach (int t in owned)
        {
            if (t == curTown) continue;
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            if (d > 2600) continue;
            double heldVal = held.Sum(h => Math.Max(0.0, (double)_planner.SellPrice(t, h.Cid, h.Grade) - h.Cost));
            double buyProf = canBuyHere ? _planner.BuyValue(curTown, t, free, budget).Profit : 0.0;
            double prof = heldVal + buyProf;
            if (prof < 1500) continue;
            double sc = prof / (d / 120.0 + 2.0);
            if (sc > bestScore) { bestScore = sc; best = t; }
        }
        if (best >= 0) return best;

        // 兩段式商路：挑附近能買到高利貨的已持股港 A！
        double bestTwo = 0;
        int bestA = -1;
        foreach (int a in owned)
        {
            if (a == curTown) continue;
            double da = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[a].MapX, W.TownStatics[a].MapY);
            if (da > 2400) continue;
            foreach (int b in owned)
            {
                if (b == a) continue;
                double db = PassMap.PixelDistance(W.TownStatics[a].MapX, W.TownStatics[a].MapY, W.TownStatics[b].MapX, W.TownStatics[b].MapY);
                if (db > 2600) continue;
                double p = _planner.BuyValue(a, b, Math.Max(0, _planner.CargoCapacity() - held.Count), budget).Profit;
                double sc = p / ((da + db) / 120.0 + 4.0);
                if (sc > bestTwo && p >= 2500) { bestTwo = sc; bestA = a; }
            }
        }
        if (bestA >= 0) return bestA;
        foreach (int t in owned)
            if (t != curTown) return t;
        foreach (int t in tradePool)
            if (t != curTown && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t) && AvailableShareRoom(t) > 0) return t;
        if (poolOverride != null && SpeedrunFlags.NewWorldRecovery) return -1;
        return curTown == 4 ? 11 : 4;
    }
}
