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
/// 伍丁單圈分段速通：Gate 1B（P1A 東南亞開局 #185+查理 → P2 東亞 #197+杭州7000連射戰艦 → P1B 東南亞 #196 收尾）。
/// 嚴格依 Core 事件圖實測設計，零折返、含 L2 求生與 L3 動態候選港重排。
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private static readonly int[] SeaTowns = { 47, 50, 51, 53, 52, 48, 81, 80, 84, 83, 82, 49, 93 };
    private static readonly int[] EaTowns = { 54, 55, 56, 59, 58, 60, 85, 57 };

    private bool OwnsItem(int id) => id >= 0 && id < W.Items.Length && (W.Items[id].Flags & 4) != 0;
    private bool Played(int ev) => _bs.Session.PlayedEvents.Contains(ev);
    private bool HasCompanion(int personId)
        => personId >= 0 && personId < W.Persons.Length && W.Persons[personId].ForceId == W.PlayerForceId;

    private int CountRapidGunShips()
    {
        int n = 0;
        foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
        {
            if (sid == Uw4Constants.NO_SHIP || sid >= W.Ships.Length) continue;
            Ship sh = W.Ships[sid];
            if (sh.CannonId >= 5 && sh.RoomTypes.Count(r => r == 8) >= 3) n++;
        }
        return n;
    }

    private bool AtWar(int forceId)
    {
        if (forceId < 0 || forceId >= W.Forces.Length || forceId == W.PlayerForceId) return false;
        int me = W.PlayerForceId, lo = Math.Min(me, forceId), hi = Math.Max(me, forceId);
        return hi < W.Forces[lo].DiplomaticStates.Length && W.Forces[lo].DiplomaticStates[hi] == 2;
    }

    private int UnoccupiedShare(int town)
    {
        int occ = 0;
        foreach (TownForceShare s in W.Towns[town].ForceShares)
            if (s.ForceId != Uw4Constants.NO_FORCE) occ += s.SharePercent;
        return Math.Max(0, 100 - occ);
    }

    private int AvailableShareRoom(int town)
    {
        if (RichAvoidsTown(town)) return 0;
        int unocc = UnoccupiedShare(town);
        // Core 鐵律（PalaceRules.cs:87-96）：持股 0% 時簽約只能吃真正未佔領份額 unocc 且必須有空槽！
        // 絕不能用 _planner.FreeSharePoints（它含交戰敵佔，會讓 0% 滿港簽約報 1343 失敗＋商業投資白燒幾十萬金！）
        if (_planner.Share(town) <= 0)
            return W.Towns[town].ForceShares.Any(s => s.ForceId == Uw4Constants.NO_FORCE) ? unocc : 0;
        int squeezable = 0;
        foreach (TownForceShare s in W.Towns[town].ForceShares)
        {
            if (s.ForceId == Uw4Constants.NO_FORCE || s.ForceId == W.PlayerForceId || s.SharePercent == 0) continue;
            if (AtWar(s.ForceId))
            {
                // Core TownShareRules.cs:275：對方本據地保底＝在世現役艦隊數，精準扣掉杜絕幻影額度卡死！
                int floor = (s.ForceId < W.Forces.Length && W.Forces[s.ForceId].CapitalTownId == town)
                    ? CountActiveForceFleets(s.ForceId) : 0;
                squeezable += Math.Max(0, s.SharePercent - floor);
            }
        }
        return Math.Min(100 - _planner.Share(town), unocc + squeezable);
    }

    private bool IsHostileExclusiveTown(int town)
    {
        if (_planner.Share(town) > 0 || UnoccupiedShare(town) > 0) return false;
        return W.Towns[town].ForceShares.Any(s =>
            s.ForceId != Uw4Constants.NO_FORCE && s.ForceId != W.PlayerForceId && s.SharePercent > 0 && AtWar(s.ForceId));
    }

    private int TotalAvailableShare(int[] towns) => towns.Sum(AvailableShareRoom);

    private int CountActiveForceFleets(int forceId)
    {
        int n = 0;
        for (int i = 0; i < W.Fleets.Length; i++)
            if (IsNpcFleetAlive(W.Fleets[i]) && _nav.War.FleetForceOf(W.Fleets[i]) == forceId) n++;
        return n;
    }

    private static bool IsNpcFleetAlive(Fleet f)
        => (f.NavigationFlags & 1) == 0 && f.CommanderPersonId != Uw4Constants.NO_PERSON;

    private static bool IsNpcFleetAtSea(Fleet f)
        => IsNpcFleetAlive(f) && (f.NavigationFlags & 8) != 0 && f.PosX > 0 && f.PosY > 0;

    private int[] RankRegionRivals(int[] regionTowns)
    {
        // 東南亞勢力真相（newgame_5.json 實測）：
        //   #15 普雷依拉（本據麻六甲 #47，資金 49k，弱勢力！在麻六甲/阿鎮/吉阿丁/巴鄰旁皆與我方共港，開戰即秒擠光！）
        //   #16 庫恩（本據雅加達 #50，資金 100k，戰力 3,312 重裝大魔王！且佔雅加達/安勃那，開戰會鎖死安勃那＋打沉商船！）
        // 故東南亞一律絕對優先宣戰 #15 普雷依拉，絕不無故招惹 #16 庫恩！
        var totals = new Dictionary<int, int>();
        foreach (int t in regionTowns)
        {
            bool owned = _planner.Share(t) > 0;
            foreach (TownForceShare s in W.Towns[t].ForceShares)
            {
                if (s.ForceId == Uw4Constants.NO_FORCE || s.ForceId == W.PlayerForceId || s.SharePercent == 0) continue;
                if (AtWar(s.ForceId)) continue;
                int weight = owned ? s.SharePercent * 4 : s.SharePercent;
                if (s.ForceId == 15) weight += 1000; // 絕對優先擠弱勢力 #15 普雷依拉！
                if (s.ForceId == 16) weight -= 500;  // 除非 #15 已滅且真的別無選擇，否則不碰荷蘭大魔王 #16 庫恩！
                totals[s.ForceId] = totals.GetValueOrDefault(s.ForceId) + weight;
            }
        }
        return totals.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToArray();
    }

    private void UpdatePhase()
    {
        if (_cfg.Gate == "1a") { _phase = 0; return; }
        if (_phase == 0 && _malaccaDay >= 0 && _e243Day >= 0 && (_item167Day >= 0 || _item184Day >= 0))
            _phase = 1;
        if (_phase == 1)
        {
            // 最優單圈順序：P1A 麻六甲(#47) 直奔吉阿丁(#81) 秒收查理 #21（測量 123 必解自航！）＋開遺跡 24，
            // 立刻帶 ~22 萬金北上 P2 東亞吃滿免費大港（不繞巴鄰旁/雅加達，直接省 30 天且早 30 天進東亞！）。
            if (OwnsItem(196) || (HasCompanion(21) && R.Ruins.IsDiscovered(81)))
            {
                _phase = 2;
                if (_log.Count < 4000) _log.Add($"[階段切換] d{_bs.ElapsedDays} P1A 查理#21+遺跡24完成 → 立刻北上P2東亞！");
            }
        }
        if (_phase == 2 && OwnsItem(197) && CountRapidGunShips() >= 3 && !OwnsItem(196))
        {
            // 在東亞黃金商路（杭州⇄澳門，10 萬/趟！）湊滿 32 萬現鈔立刻南下東南亞收尾 #196（杜絕進東南亞後中途沒錢拖 100 天！）
            if (_bs.Gold >= 320000 || _bs.ElapsedDays >= 1150)
            {
                _phase = 3; // SEA2：帶著 3 艘連射砲風箏戰艦＋≥32 萬現鈔南下東南亞全掃收 #196！
                if (_log.Count < 4000) _log.Add($"[階段切換] d{_bs.ElapsedDays} 東亞#197＋3連射砲＋{_bs.Gold:N0}金完成 → 進入P3(SEA2)收尾#196！");
            }
        }
        // 保底：若在 P3 拿齊 #196+#197 但中途沉了連射戰艦（<3 艘），或連射戰艦慘跌到 <2 艘 → 立刻切回 P2 回杭州補艦！
        if (_phase == 3 && ((OwnsItem(196) && OwnsItem(197) && CountRapidGunShips() < 3) || CountRapidGunShips() < 2))
        {
            _phase = 2;
            if (_log.Count < 4000) _log.Add($"[階段切換] d{_bs.ElapsedDays} 連射戰艦={CountRapidGunShips()}<3 → 回P2杭州補艦！");
        }
        if (_cfg.Gate != "1b") UpdatePhaseGate2();
        if (_cfg.Gate != "1b" && _cfg.Gate != "2") UpdatePhaseGate3();
        if (_cfg.Gate == "4") UpdatePhaseGate4();
    }

    // ───────────────────────── 海上迴圈（探索取寶＋追艦開戰＋求生） ─────────────────────────

    private void StepOceanGate1B()
    {
        _nav.AvoidHostilePortZones = _phase >= 7;
        _nav.SuppressAvoid = false;
        // LATE_FIX (P8): no supply-village detours (rich s31: an Azores detour that failed cost 11 days; the owner never stops).
        // Not in P9: Luanda -> Cape Town needs the Kalibib village (rich s31 turned back to Luanda 8 times without it).
        _nav.SuppressVillageDetour = SpeedrunFlags.LateFix && _phase == 8;
        _nav.AllowedSiegeTown = _combat.SiegeTown != Uw4Constants.NO_TOWN ? _combat.SiegeTown : -1;

        // 若剛遭非攻城目標之敵對獨佔港攔截砲擊（如英吉利海峽倫敦 #0 128px 封鎖圈）：立刻清航線重算；
        // 僅在 P7+ 啟用，保持 Gate 1A/1B/2/3（P0–P6）路徑 100% 位元一致！
        if (_lastUnwantedSiegeTown >= 0)
        {
            int ambushedBy = _lastUnwantedSiegeTown;
            _lastUnwantedSiegeTown = -1;
            if (_phase >= 7) _nav.InvalidatePath();
            if (_phase == 7 && ambushedBy == 0)
            {
                (int fx0, int fy0) = _nav.FleetPos();
                if (fx0 < W.TownStatics[0].MapX && _nav.Destination?.TownId is int d0 && d0 is 2 or 3 or 5 or 6 or 7 or 8 or 9 or 10)
                {
                    int westSafe = !IsHostileExclusiveTown(1) ? 1 : (!IsHostileExclusiveTown(4) ? 4 : -1);
                    if (westSafe >= 0)
                    {
                        _nav.SetDestination(SeaDestination.Town(W, westSafe, $"避開倫敦砲台封鎖改靠{_bs.TownName(westSafe)}"));
                        if (_log.Count < 8000) _log.Add($"[避封鎖] d{_bs.ElapsedDays} 遭倫敦砲擊攔截 ({fx0},{fy0}) → 改靠西側 {_bs.TownName(westSafe)}");
                    }
                }
            }
            else if (_phase >= 8 && (_nav.Destination?.TownId == ambushedBy || _bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s) * 1.05)))
            {
                (int fx0, int fy0) = _nav.FleetPos();
                int safeNear = Enumerable.Range(0, Uw4Constants.TOWN_COUNT)
                    .Where(t => t != ambushedBy && TownQueries.IsActive(W, t) && !IsHostileExclusiveTown(t))
                    .OrderBy(t => PassMap.PixelDistance(fx0, fy0, W.TownStatics[t].MapX, W.TownStatics[t].MapY))
                    .DefaultIfEmpty(-1).First();
                if (safeNear >= 0)
                {
                    _nav.SetDestination(SeaDestination.Town(W, safeNear, $"避開{_bs.TownName(ambushedBy)}砲台改靠{_bs.TownName(safeNear)}"));
                    if (_log.Count < 8000) _log.Add($"[避封鎖] d{_bs.ElapsedDays} 遭{_bs.TownName(ambushedBy)}攔截 → 改靠 {_bs.TownName(safeNear)}");
                }
            }
        }

        // Gate 4 跨大西洋與卡恩內/伯南布哥長段開啟 CommitLeg（避免水糧被 need+1 提前折返卡死千天）
        if (_phase >= 8 && (W.PlayerFleetDepartureTownId is 32 or 71 or 69 || _nav.Destination?.TownId is 71 or 69))
            _nav.CommitLeg = true;
        // LATE_FIX: every P8/P9 leg is committed (turn back for supply only at <= 5 days left, not at need + 1)
        if (SpeedrunFlags.LateFix && _phase >= 8) _nav.CommitLeg = true;
        // NAV_FIX: same leg turned back twice in 60 days for supply -> commit to it, but only when the supplies cover it at the
        // long-run speed (PortManager: sailable >= need + 2). A leg that is short even then just sails farther before the same turn-back.
        if (SpeedrunFlags.NavFix && _nav.Destination?.TownId is int dT && _nav.RecentTurnBacks(W.PlayerFleetDepartureTownId, dT, 60) >= 2)
        {
            (int fx, int fy) = _nav.FleetPos();
            if (_nav.SailableDays() >= _nav.EstimateDays(fx, fy, dT, longRun: true) + 2) _nav.CommitLeg = true;
        }

        // 只攔截「目的地為敵對獨佔港」（若正顯式攻打該港 _combat.SiegeTown == dstT 則放行！杜絕誤攔攻城！）
        if (_nav.Destination?.TownId is int dstT && IsHostileExclusiveTown(dstT) && _combat.SiegeTown != dstT && dstT != _lateDockTown)
        {
            if (_activeSearchItem >= 0 || _activeHuntFleet >= 0)
            {
                _activeSearchItem = -1;
                _activeHuntFleet = -1;
                _combat.Clear();
                _battle.MinRapidKiteShips = 3;
            }
            int nearest = NearestOwnedOrAnyTown(ActiveRegionFallbackTowns(), ownedOnly: true);
            if (_nav.Destination?.TownId != nearest)
                _nav.SetDestination(SeaDestination.Town(W, nearest, "L2避開敵獨佔港改去最近友港"));
            _ui.Do(_nav.NextAction(), "改航避敵港");
            return;
        }

        // 0. 顯式攻港開城（Gate 3 北海破 100% 獨佔／Gate 4 新大陸滅 #18/#19！完全比照 Core FiringSpot + SelectBattleTarget("town")）
        if (_activeSiegeTown >= 0)
        {
            int st = _activeSiegeTown;
            bool opened = !IsHostileExclusiveTown(st) && _planner.Share(st) > 0;
            bool stillAttackable = true;
            try { stillAttackable = R.NavalBattle.ClassifyTownTarget(st) == TownTargetVerdict.Attackable; } catch { }
            if (opened || !stillAttackable || _bs.ElapsedDays - _chaseStartDay > 35
                || _nav.MinHullRatio() < 0.65 || _nav.SailableDays() < 6 || _bs.PlayerFleet.Fatigue >= 65
                || _bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s) * 0.85))
            {
                _activeSiegeTown = -1;
                _siegeSpot = null;
                _combat.Clear();
                _battle.MinRapidKiteShips = 3;
                int retP = opened ? st : NearestOwnedOrAnyTown(ActiveRegionFallbackTowns());
                _nav.SetDestination(SeaDestination.Town(W, retP, opened ? "攻港開城成功入港" : "攻港中止回近港"));
            }
            else
            {
                TownStatic tst = W.TownStatics[st];
                _siegeSpot ??= NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, st) ?? (tst.SeaEntryX, tst.SeaEntryY);
                (int spx, int spy) = _siegeSpot.Value;
                (int fx, int fy) = _nav.FleetPos();
                int dx = Math.Abs(PassMap.WrapDx(fx - tst.MapX)), dy = Math.Abs(fy - tst.MapY);
                if (dx <= 90 && dy <= 90 && PassMap.PixelDistance(fx, fy, spx, spy) <= 22 && _bs.Steps - _siegeFiredStep > 45)
                {
                    bool listed = false;
                    try { listed = R.NavalBattle.BuildTargetOptions().Any(o => o.TargetKind == "town" && o.TargetId == st); } catch { }
                    if (listed)
                    {
                        _siegeFiredStep = _bs.Steps;
                        _combat.BeginSiege(st, $"顯式攻港開城({_bs.TownName(st)})");
                        if (_log.Count < 4000) _log.Add($"[攻港發起] d{_bs.ElapsedDays} ({fx},{fy}) 攻打 {_bs.TownName(st)}（武裝 {W.Towns[st].MilitaryDev}）");
                        _ui.Do(new SelectBattleTarget("town", st), $"顯式攻港 {_bs.TownName(st)}");
                        return;
                    }
                }
                if (_nav.Destination == null || (PassMap.PixelDistance(fx, fy, spx, spy) < 500 && (_nav.Destination.X != spx || _nav.Destination.Y != spy)))
                    _nav.SetDestination(new SeaDestination(null, spx, spy, $"攻港射擊點:{_bs.TownName(st)}"));
            }
        }

        // 1. 海上探索取霸者之證（#196 / #197 / #194 / #193）
        if (_activeSearchItem >= 0)
        {
            if (OwnsItem(_activeSearchItem))
            {
                int doneItem = _activeSearchItem;
                _activeSearchItem = -1;
                _searchTries = 0;
                UpdateMilestones();
                UpdatePhase();
                if (_log.Count < 4000) _log.Add($"[證物取得] d{_bs.ElapsedDays} 海上探索取得 #{doneItem}！進入 Phase {_phase}");
                int hub = _phase switch
                {
                    2 => 56,
                    3 => 50,
                    4 => 47,
                    5 => 37,
                    6 => doneItem == 194 ? 32 : 28,
                    7 => doneItem == 193 ? (!IsHostileExclusiveTown(12) ? 12 : 28) : PickNorthSeaShipyard(),
                    // NORM_FIX: back into the North Sea to save first (normal s6 headed for Pernambuco, docked at Lisbon,
                    // skipped the saving and spent 2,444 days in P8 on 44k)
                    8 => NormSaveOn && _saveStartDay < 0 ? NearestOwnedOrAnyTown(NorthSeaTowns) : NearestOwnedOrAnyTown(NewWorldTowns),
                    9 => doneItem == 198 ? NearestOwnedOrAnyTown(NewWorldTowns) : 79,
                    _ => 54,
                };
                if (P8wOn && _phase == 8) _nav.SuppressVillageDetour = true; // P8W: no village detour on the crossing (s2: 12 days at the Azores)
                _nav.SetDestination(SeaDestination.Town(W, hub, $"取得#{doneItem}後往下一區"));
            }
            else
            {
                Item it = W.Items[_activeSearchItem];
                (int fx, int fy) = _nav.FleetPos();
                double d = PassMap.PixelDistance(fx, fy, it.PosX, it.PosY);
                if (d <= Math.Max(20, R.SeaSearch.Radius() - 2) && _searchTries < 5)
                {
                    _searchTries++;
                    if (_log.Count < 4000) _log.Add($"[探索] d{_bs.ElapsedDays} ({fx},{fy}) 探索 #{_activeSearchItem}（距 {d:F0} / 半徑 {R.SeaSearch.Radius()}）");
                    _ui.Do(new OpenExplore(), $"海上探索#{_activeSearchItem}");
                    return;
                }
                if (_searchTries >= 5)
                {
                    _activeSearchItem = -1;
                    _searchTries = 0;
                    int fallback = NearestOwnedOrAnyTown(ActiveRegionFallbackTowns());
                    _nav.SetDestination(SeaDestination.Town(W, fallback, "探索重試轉回近港"));
                }
            }
        }

        // 2. 追艦（P2 獵佐伯 #4；P3 獵東南亞勢力；P5 獵非洲 #11；P6 獵巴夏軍 #9/#44 取 #182！）
        if (_activeHuntFleet >= 0)
        {
            int targetForce = _activeHuntFleet < W.Fleets.Length ? _nav.War.FleetForceOf(W.Fleets[_activeHuntFleet]) : -1;
            bool huntDone = _phase switch
            {
                2 => _activeHuntFleet == 4 ? OwnsItem(188) : (AtWar(targetForce) || W.Forces[W.PlayerForceId].SeaAreaInfluence[5] >= 2000),
                3 => AtWar(targetForce) || W.Forces[W.PlayerForceId].SeaAreaInfluence[4] >= 2000,
                5 => AtWar(targetForce) || W.Forces[W.PlayerForceId].SeaAreaInfluence[2] >= 2000,
                6 => OwnsItem(182) || (Played(31) && _activeHuntFleet < W.Fleets.Length && W.Fleets[_activeHuntFleet].CommanderPersonId != 44),
                7 => _battle.Engaged > _huntStartEngaged || W.Forces[W.PlayerForceId].SeaAreaInfluence[0] >= 2000,
                8 => _battle.Engaged > _huntStartEngaged || !ForceAlive(targetForce),
                _ => true,
            };
            if (huntDone || _activeHuntFleet >= W.Fleets.Length)
            {
                _activeHuntFleet = -1;
                _combat.Clear();
                _battle.MinRapidKiteShips = 3;
                int retPort = _phase switch
                {
                    2 => 54,
                    3 => 50,
                    5 => NearestOwnedOrAnyTown(AfricaTowns),
                    6 => NearestOwnedOrAnyTown(MedSafeHubTowns),
                    7 => NearestOwnedOrAnyTown(NorthSeaTowns),
                    8 => NearestOwnedOrAnyTown(NewWorldTowns),
                    _ => 54,
                };
                _nav.SetDestination(SeaDestination.Town(W, retPort, "追艦達標回港"));
            }
            else
            {
                Fleet cf = W.Fleets[_activeHuntFleet];
                bool atSea = IsNpcFleetAtSea(cf);
                if (!atSea || _bs.ElapsedDays - _chaseStartDay > 45 || _nav.MinHullRatio() < 0.65
                    || _nav.SailableDays() < 8 || _bs.PlayerFleet.Fatigue >= 55)
                {
                    _activeHuntFleet = -1;
                    _combat.Clear();
                    int port = NearestOwnedOrAnyTown(ActiveRegionFallbackTowns());
                    _nav.SetDestination(SeaDestination.Town(W, port, "追艦中止回近港"));
                }
                else
                {
                    (int fx, int fy) = _nav.FleetPos();
                    double dist = PassMap.PixelDistance(fx, fy, cf.PosX, cf.PosY);
                    if (dist <= 95 && _bs.Steps - _chaseFiredStep > 35)
                    {
                        bool slotted = false;
                        for (int s = 1; s < W.BattleParticipantSlots.Length; s++)
                            if (W.BattleParticipantSlots[s].FleetId == _activeHuntFleet) { slotted = true; break; }
                        if (slotted)
                        {
                            int force = _nav.War.FleetForceOf(cf);
                            bool neutral = force != Uw4Constants.NO_FORCE && force < W.Forces.Length && !AtWar(force);
                            _combat.BeginHunt(_activeHuntFleet, declare: neutral, $"主動迎擊艦隊#{_activeHuntFleet}");
                            _chaseFiredStep = _bs.Steps;
                            if (_log.Count < 4000) _log.Add($"[追艦迎戰] d{_bs.ElapsedDays} ({fx},{fy}) 迎擊艦隊#{_activeHuntFleet}(勢力{force})（距 {dist:F0}，宣戰={neutral}）");
                            _ui.Do(new SelectBattleTarget("npc_fleet", _activeHuntFleet), "迎擊目標艦隊");
                            return;
                        }
                    }
                    if (_bs.Steps - _lastChaseUpdateStep >= 25)
                    {
                        _lastChaseUpdateStep = _bs.Steps;
                        // P8W: head for where it can be met before it reaches its destination port
                        (int X, int Y) aim = P8wOn && _phase == 8 && P8wMeetPoint(cf) is { } mp ? mp : (cf.PosX, cf.PosY);
                        _nav.SetDestination(new SeaDestination(null, aim.X, aim.Y, $"追擊艦隊#{_activeHuntFleet}"));
                    }
                }
            }
        }

        _ui.Do(_nav.NextAction(), "航行");
    }

    // ───────────────────────── Gate 1B 港內指令規劃 ─────────────────────────

    private void PlanOrdersForGate1B()
    {
        int town = _bs.CurrentTown;
        var orders = new List<PortOrder>();
        // 追殺佐伯 #4 用 1.32× 戰鬥水手；P3 東南亞交戰維持 1.25× 兼顧長續航（30d+）與零戰敗，搭配 96% 修船門檻防戰損！
        bool combatMode = _phase == 2 && CountRapidGunShips() >= 3 && !OwnsItem(188);
        if (SpeedrunFlags.P2MoneyFix && !Rich) _port.FullResupply = combatMode;
        bool seaWarMode = _phase == 3 && (AtWar(15) || AtWar(16));
        double wantCrewFactor = combatMode ? (Rich ? RichCombatCrew : 1.32) : (seaWarMode ? 1.25 : 1.05);

        // 0. 怒氣港先 1 袋解怒（嚴守亞丁 #39 / 索哥德拉 #76 零軍投硬規則！）
        if ((W.Towns[town].TownFlags & 4) != 0 && !SpeedrunGuards.IsMilitaryInvestForbidden(town)
            && _planner.Share(town) > 0 && _bs.Gold >= 15000)
        {
            orders.Add(NewOrder(town, OrderKind.InvestMil, "1袋解怒", maxBags: RichDeAngerBags(1), reserveGold: 5000));
        }

        // 0.5 疲勞過高先在旅館睡 1 天歸零（戰鬥態壓到 ≥20 就睡，杜絕帶疲勞打佐伯打到疲勞100回標題！）
        int fatigueLimit = InnFatigue(combatMode ? 20 : (seaWarMode ? 25 : 35));
        if (_bs.PlayerFleet.Fatigue >= fatigueLimit && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0 && _bs.Gold >= 500)
            orders.Add(NewOrder(town, OrderKind.RestAtInn, $"疲勞{_bs.PlayerFleet.Fatigue}旅館睡1天"));

        // 1. 僅在有造船廠的港口修船（海戰期間門檻拉高至 0.96，杜絕半血戰艦被 #15 擊沉！）
        double repairThr = (combatMode || seaWarMode) ? 0.96 : 0.88;
        if ((W.Towns[town].FacilityBitmask & (1u << 2)) != 0
            && _bs.PlayerShips.Any(s => s.MaxDurability > 0 && s.Durability < s.MaxDurability * repairThr))
            orders.Add(NewOrder(town, OrderKind.RepairAll, "修船"));

        // 2. 水手補給與分配（非戰鬥段若水手超載 > 1.20× 立刻透過 CrewAlloc 精簡，確保 35–45 天長續航！）
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int wantSailors = Math.Min(cap, (int)(req * wantCrewFactor) + 2);
        bool overCrewed = !combatMode && sailors > req * 1.18 + 10;
        if (_bs.PlayerShips.Any(s => s.SailorCount < R.Ships.RequiredCrew(s)) || (combatMode && sailors < wantSailors - 20) || overCrewed)
        {
            if (sailors < wantSailors)
                orders.Add(NewOrder(town, OrderKind.RecruitSailors, combatMode ? "募戰備水手" : "補必要水手", allowTreatAll: true, crewFactor: wantCrewFactor));
            orders.Add(NewOrder(town, OrderKind.CrewAlloc, overCrewed ? "精簡水手保續航" : "分配水手", crewFactor: wantCrewFactor));
        }

        // 3. 甲板檢查（僅在有缺測量/新夥伴或剛進戰鬥態時套用，絕不每港白進！）
        if (NeedsDeckUpdate() || (combatMode && !_combatDeckApplied))
        {
            if (combatMode) _combatDeckApplied = true;
            orders.Add(NewOrder(town, OrderKind.ApplyDeck, combatMode ? "戰鬥甲板(模板B)" : "航商甲板(模板A)",
                deckMode: combatMode ? DeckTemplate.Combat : DeckTemplate.SailTrade));
        }

        // 4. 翻橫帆 [15,15,15]（解自航後一次性改裝）
        if (_cfg.FlipSquareSailsOnAuto && !_sailsFlipped && HasSurveyor() && _bs.Gold >= 150000
            && (W.Towns[town].FacilityBitmask & (1u << 2)) != 0)
        {
            _sailsFlipped = true;
            foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
            {
                if (sid == Uw4Constants.NO_SHIP || sid >= W.Ships.Length) continue;
                Ship sh = W.Ships[sid];
                byte[] wantSail = (byte[])sh.SailConfig.Clone();
                for (int m = 0; m < 3 && m < wantSail.Length; m++)
                    if ((wantSail[m] & 1) != 0) wantSail[m] = (byte)(wantSail[m] | 2 | 4 | 8);
                orders.Add(NewOrder(town, OrderKind.RemodelShip, $"翻橫帆 #{sid}", targetShipId: sid, desiredSails: wantSail));
            }
        }

        if (_phase == 2) PlanPhase2EastAsia(town, orders);
        else PlanPhase1Or3Sea(town, orders);

        _port.BeginVisit(orders);
    }

    private bool HasGunnerAssigned()
    {
        int flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP || flagId >= W.Ships.Length) return false;
        byte[] rooms = W.Ships[flagId].RoomTypes;
        for (int k = 0; k < rooms.Length && k < W.FlagshipCabinPersonIds.Length; k++)
            if (rooms[k] == 8 && W.FlagshipCabinPersonIds[k] != Uw4Constants.NO_PERSON) return true;
        return false;
    }

    // ───────────────────────── P1 (SEA1) 與 P3 (SEA2)：東南亞（#196 瓊恰克的王冠） ─────────────────────────

    private void PlanPhase1Or3Sea(int town, List<PortOrder> orders)
    {
        int seaInf = W.Forces[W.PlayerForceId].SeaAreaInfluence[4];
        bool inSea = Array.IndexOf(SeaTowns, town) >= 0;
        string pTag = _phase == 1 ? "P1" : "P3";

        // 1. 吉阿丁 (#81)：先收查理 #21（測量 123 必解自航！）、開遺跡 24、E229 後取 #178
        bool contractedHere = false;
        if (town == 81)
        {
            if (_planner.Share(81) <= 0 && _bs.Gold >= 15000)
            {
                contractedHere = true;
                orders.Add(NewOrder(81, OrderKind.ContractTown, "吉阿丁簽約開通", maxBags: 20, reserveGold: 20000));
            }
            if (!HasCompanion(21))
            {
                orders.Add(NewOrder(81, OrderKind.EnterFacility, "吉阿丁交易所收查理#21(測量123)", facilityId: 1));
                orders.Add(NewOrder(81, OrderKind.ApplyDeck, "查理#21進測量室解自航", deckMode: DeckTemplate.SailTrade));
            }
            if (!R.Ruins.IsDiscovered(81))
                orders.Add(NewOrder(81, OrderKind.EnterFacility, "吉阿丁城門發現遺跡24", facilityId: 11));
            if (Played(229) && !OwnsItem(178))
                orders.Add(NewOrder(81, OrderKind.EnterFacility, "吉阿丁城門E230取#178", facilityId: 11));
            // EARLY_FIX rich: Jiadin is the last port before Saeki (Manila, RichNextAfterJiadin). Top the x2 combat crew up (Basra
            // recruited it) and put the combat deck (gunner: range 99) on here; P2's first port is Manila itself, where the tavern
            // gave the flagship only 144 sailors in 14 days (s31 first fight 2,966 vs 3,499).
            if (_phase == 1 && SpeedrunFlags.EarlyFix && RichRapidReady && !OwnsItem(188))
            {
                orders.Add(NewOrder(81, OrderKind.RecruitSailors, "rich Saeki combat crew", allowTreatAll: true, crewFactor: RichCombatCrew));
                orders.Add(NewOrder(81, OrderKind.CrewAlloc, "rich Saeki crew alloc", crewFactor: RichCombatCrew));
                orders.Add(NewOrder(81, OrderKind.ApplyDeck, "rich Saeki combat deck", deckMode: DeckTemplate.Combat));
                _combatDeckApplied = true;
            }
        }

        // 2. 麻六甲 (#47)：P1A 首抵立刻簽 20 袋（20% 持股！永不被 #15 擠歸零鎖死 #185、解鎖自航、P3 開戰即單趟榨乾剩餘 80% 麻六甲！）；
        //    E94 → 酒館 E164（選青蛙→#168）→ 城門 E169（向右走→#185）同趟一次拿齊！
        if (town == 47)
        {
            if (_planner.Share(47) <= 0 && !contractedHere && _bs.Gold >= 25000 && AvailableShareRoom(47) > 0)
            {
                contractedHere = true;
                orders.Add(NewOrder(47, OrderKind.ContractTown, "麻六甲20袋穩固插旗(永防獨佔+開自航)", maxBags: 20, reserveGold: 120000));
            }
            if (Played(94) && !OwnsItem(168))
                orders.Add(NewOrder(47, OrderKind.EnterFacility, "麻六甲酒館E164取#168", facilityId: 4));
            if ((OwnsItem(168) || Played(94)) && !OwnsItem(185))
                orders.Add(NewOrder(47, OrderKind.EnterFacility, "麻六甲城門E169取#185", facilityId: 11));
        }

        // 3. 異港觸發條件：E163（非麻六甲碼頭，SEA≥1000）、E229（非吉阿丁酒館，SEA≥2000+遺跡24）、E259（任一東南亞碼頭合成#159）
        if (inSea && town != 47 && seaInf >= 1000 && !Played(163))
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "東南亞碼頭觸發E163", facilityId: 3));
        if (inSea && town != 81 && seaInf >= 2000 && R.Ruins.IsDiscovered(81) && !Played(229)
            && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0)
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "東南亞酒館觸發E229", facilityId: 4));
        bool willHave178 = OwnsItem(178) || (town == 81 && Played(229));
        bool willHave185 = OwnsItem(185) || (town == 47 && (OwnsItem(168) || Played(94)));
        if (inSea && willHave178 && willHave185 && !OwnsItem(159) && !OwnsItem(196))
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "東南亞碼頭E259合成#159地圖", facilityId: 3));

        // 3.5 P3 (SEA2)：待免費大港吃乾（avail < 60 或最大單港 < 12），或已站上麻六甲 #47 且 seaInf >= 900（順手單趟榨乾麻六甲 80%！），
        //     經公會 0 天宣戰弱勢力 #15 普雷依拉；即使中途沉了 1 艘（r>=2）照樣能宣戰收尾 #196！
        int availSeaNow = TotalAvailableShare(SeaTowns);
        int maxSeaPortAvail = SeaTowns.Where(t => !IsHostileExclusiveTown(t)).Select(AvailableShareRoom).DefaultIfEmpty(0).Max();
        bool p15HasSea = SeaTowns.Any(t => W.Towns[t].ForceShares.Any(s => s.ForceId == 15 && s.SharePercent > 0));
        bool readyWar15Here = availSeaNow < 60 || maxSeaPortAvail < 12 || (town is 47 or 80 or 81 && seaInf >= 900);
        bool declaredWarHere = false;
        if (_phase == 3 && inSea && seaInf < 2050 && CountRapidGunShips() >= 2 && readyWar15Here && !Rich)
        {
            int[] seaRivals = RankRegionRivals(SeaTowns);
            if (!AtWar(15) && seaRivals.Contains(15))
                declaredWarHere = TryQueueGuildDeclareWar(town, orders, 15);
            else if (!p15HasSea && (availSeaNow < 25 || maxSeaPortAvail < 10) && seaInf < 1650 && seaRivals.Length > 0)
                declaredWarHere = TryQueueGuildDeclareWar(town, orders, seaRivals);
        }

        // 4. 東南亞投資衝勢力（P1A 只簽麻六甲20袋+吉阿丁保留東亞本金；P3 單趟 0%→100% 連簽帶投！）
        int roomHere = AvailableShareRoom(town);
        if (_phase == 3 && inSea && (roomHere >= 3 || declaredWarHere) && seaInf < 2050)
        {
            if (_planner.Share(town) <= 0 && !contractedHere && _bs.Gold >= 25000 && roomHere > 0)
            {
                contractedHere = true;
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"東南亞簽約({_bs.TownName(town)})", maxBags: 20, reserveGold: 20000));
            }
            if ((_planner.Share(town) > 0 || contractedHere) && _bs.Gold >= 55000)
                orders.Add(NewOrder(town, OrderKind.InvestEco, $"東南亞單趟衝勢力({_bs.TownName(town)})", maxBags: 100, reserveGold: 35000));
            // 投完順手檢查 E163 / E229（避免多繞一趟）
            if (town != 47 && !Played(163))
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "投完順手碼頭觸發E163", facilityId: 3));
            if (town != 81 && R.Ruins.IsDiscovered(81) && !Played(229) && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0)
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "投完順手酒館觸發E229", facilityId: 4));
        }
        else if (_phase == 3 && inSea && _planner.Share(town) <= 0 && !contractedHere && _bs.Gold >= 20000 && roomHere > 0)
        {
            contractedHere = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"1袋開通{_bs.TownName(town)}", maxBags: 1, reserveGold: 15000));
        }

        // 4.5 獨立和平收尾軍投（絕不掛在 else if 下被小殘渣擋死！）：#15 已開戰/滅亡且無大港可投（或已 ≥1450 且手握 ≥20 萬）→ 高持股未滿港 1 趟軍投衝破 2,050！
        if (_phase == 3 && inSea && seaInf < 2050 && roomHere < 10 && !declaredWarHere
            && (maxSeaPortAvail < 12 || availSeaNow < 35 || (seaInf >= 1450 && _bs.Gold >= 200000))
            && (AtWar(15) || !p15HasSea || seaInf >= 1650)
            && _planner.Share(town) >= 85 && W.Towns[town].MilitaryDev < 9700
            && !SpeedrunGuards.IsMilitaryInvestForbidden(town) && _bs.Gold >= 95000)
        {
            orders.Add(NewOrder(town, OrderKind.InvestMil, $"東南亞軍投收尾衝SEA勢力({_bs.TownName(town)})", maxBags: 100, reserveGold: 45000));
            if (town != 81 && R.Ruins.IsDiscovered(81) && !Played(229) && (W.Towns[town].FacilityBitmask & (1u << 4)) != 0)
                orders.Add(NewOrder(town, OrderKind.EnterFacility, "軍投完順手酒館觸發E229", facilityId: 4));
        }

        if (_phase == 3 && inSea && seaInf < 2050) RichPump(town, 4, 2050, orders, contractedHere);

        // 5. 若已持 #159 且在離 #196 最近的非敵對獨佔港（安勃那 #53 / 德爾納特 #52 / 馬納多 #93）→ 直接出海探索 #196！
        bool readySearch196 = (OwnsItem(159) || (inSea && willHave178 && willHave185)) && !OwnsItem(196);
        if (readySearch196 && town is 53 or 52 or 93)
        {
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "賣貨後出海取#196", destinationTownId: 56, reserveGold: 15000));
            _activeSearchItem = 196;
            _searchTries = 0;
            Item it = W.Items[196];
            orders.Add(NewOrder(town, OrderKind.Depart, "出海探索#196瓊恰克的王冠", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
            LogPort(town, pTag, -1, orders, $"seaInf={seaInf} #178={OwnsItem(178)} #185={OwnsItem(185)} #159={OwnsItem(159)} SEARCH#196");
            return;
        }

        // 6. P3 (SEA2) 攔截弱勢力 #15 普雷依拉開戰：待免費大港吃乾，或已站在麻六甲 #47/阿鎮 #80 且 seaInf >= 900 時就近(≤1000px)順手攔截開戰！
        bool nearMalaccaIntercept = town is 47 or 80 && seaInf >= 900 && !AtWar(15) && p15HasSea;
        if (_phase == 3 && !declaredWarHere && seaInf < 2000 && CountRapidGunShips() >= 2 && (availSeaNow < 30 || maxSeaPortAvail < 12 || nearMalaccaIntercept) && !Rich)
        {
            int targetFleet = -1;
            double maxInterceptDist = (availSeaNow < 30 || maxSeaPortAvail < 12) ? 2000 : 1000;
            if (!AtWar(15) && p15HasSea)
                targetFleet = FindSeaRivalFleet(15); // 鎖定只打弱勢力 #15，絕不滑落到 #16 庫恩！
            else if (!p15HasSea && seaInf < 1650 && (availSeaNow < 20 || maxSeaPortAvail < 10))
            {
                int[] seaRivals = RankRegionRivals(SeaTowns);
                if (seaRivals.Length > 0) targetFleet = FindSeaRivalFleet(seaRivals);
            }
            if (targetFleet >= 0)
            {
                Fleet rf = W.Fleets[targetFleet];
                int rForce = _nav.War.FleetForceOf(rf);
                TownStatic curSt = W.TownStatics[town];
                double distHere = PassMap.PixelDistance(curSt.MapX, curSt.MapY, rf.PosX, rf.PosY);
                int bestLaunch = NearestOwnedTownToPos(rf.PosX, rf.PosY, SeaTowns);
                double distBest = bestLaunch >= 0 ? PassMap.PixelDistance(W.TownStatics[bestLaunch].MapX, W.TownStatics[bestLaunch].MapY, rf.PosX, rf.PosY) : distHere;
                bool urgent = availSeaNow < 30 || maxSeaPortAvail < 12;
                if (distHere <= maxInterceptDist || (urgent && (bestLaunch == town || distBest > distHere * 0.75)))
                {
                    if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "出戰前清貨", destinationTownId: 50, reserveGold: 15000, sellOnly: true));
                    _activeHuntFleet = targetFleet;
                    _chaseStartDay = _bs.ElapsedDays;
                    _lastChaseUpdateStep = _bs.Steps;
                    _combat.BeginHunt(targetFleet, declare: !AtWar(rForce), $"SEA2攔截勢力{rForce}艦隊#{targetFleet}");
                    orders.Add(NewOrder(town, OrderKind.Depart, $"SEA2攔截勢力{rForce}艦隊#{targetFleet}開戰擠市佔", destX: rf.PosX, destY: rf.PosY, allowAutoSail: false));
                    LogPort(town, pTag, -1, orders, $"seaInf={seaInf} HUNT_SEA_RIVAL#{targetFleet}(f={rForce}) dist={distHere:F0}");
                    return;
                }
                else if (urgent && bestLaunch >= 0 && bestLaunch != town)
                {
                    if (_planner.Share(town) > 0)
                        orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"先跳{_bs.TownName(bestLaunch)}攔截開戰", destinationTownId: bestLaunch, reserveGold: Math.Min(15000, (int)(_bs.Gold / 4))));
                    orders.Add(NewOrder(town, OrderKind.Depart, $"跳近港{_bs.TownName(bestLaunch)}攔截", destinationTownId: bestLaunch, allowAutoSail: true));
                    LogPort(town, pTag, bestLaunch, orders, $"seaInf={seaInf} JUMP_SEA_RIVAL#{targetFleet}");
                    return;
                }
            }
        }

        int nextDest = ChooseNextSea(town, seaInf, readySearch196, inSea);
        int seaTradeRes = Math.Min(15000, (int)(_bs.Gold / 4));
        if ((_planner.Share(town) > 0 || contractedHere) && nextDest >= 0 && (_planner.Share(nextDest) > 0 || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"{pTag}賣買→{_bs.TownName(nextDest)}", destinationTownId: nextDest, reserveGold: seaTradeRes));
        orders.Add(NewOrder(town, OrderKind.Depart, $"{pTag}往{_bs.TownName(nextDest)}", destinationTownId: nextDest, allowAutoSail: true));
        LogPort(town, pTag, nextDest, orders, $"seaInf={seaInf} avail={TotalAvailableShare(SeaTowns)} ch={HasCompanion(21)} r24={R.Ruins.IsDiscovered(81)} e163={Played(163)} #185={OwnsItem(185)} e229={Played(229)} #178={OwnsItem(178)} #159={OwnsItem(159)}");
    }

    private int ChooseNextSea(int town, int seaInf, bool readySearch196, bool inSea)
    {
        // 從東亞南下 P3 東南亞：先經澳門 #56，若馬尼拉 #49 有免費大額度先就近 6 天吃掉馬尼拉→汶萊順時針單掃（省一趟橫跨群島 80 天！），否則直飛麻六甲 #47！
        if (!inSea)
        {
            if (town != 56 && Array.IndexOf(EaTowns, town) >= 0) return 56;
            if (AvailableShareRoom(49) >= 20 && !IsHostileExclusiveTown(49)) return 49;
            return 47;
        }

        // Rich P1 at Jiadin (Charlie + ruin 24 are queued this visit): go straight on, never back to Malacca
        if (_phase == 1 && Rich && town == 81) return RichNextAfterJiadin();

        int target;
        if (readySearch196)
        {
            // 從西東南亞（吉阿丁/麻六甲/阿鎮/巴鄰旁/雅加達）→ 先中繼汶萊 #48 / 漢傑魯馬辰 #82；
            // 從汶萊 #48 / 馬尼拉 #49 去安勃那 #53 會繞婆羅洲超距折返（修掉 s32 卡 60 天！），改直跳馬納多 #93（僅 900px＝7 天，進港即直接出海搜 #196！）
            if (town is 47 or 80 or 81 or 51 or 50)
                return !IsHostileExclusiveTown(48) ? 48 : 82;
            if (town is 48 or 49 && !IsHostileExclusiveTown(93))
                return 93;
            target = !IsHostileExclusiveTown(53) ? 53 : (!IsHostileExclusiveTown(52) ? 52 : 93);
            return target;
        }
        else if (!HasCompanion(21) || !R.Ruins.IsDiscovered(81))
            target = 81; // 先收查理 #21 解自航＋開遺跡 24！
        else if (Played(163) && !OwnsItem(185) && !IsHostileExclusiveTown(47))
            target = 47; // 麻六甲一次取 #168＋#185！
        else if (Played(229) && !OwnsItem(178))
            target = 81; // 吉阿丁取 #178！
        else if (seaInf >= 2000 && R.Ruins.IsDiscovered(81) && !Played(229))
            target = town == 47 ? 48 : 47; // 異港酒館觸發 E229
        else if (seaInf >= 1000 && !Played(163) && town == 47)
            target = !IsHostileExclusiveTown(80) ? 80 : 48; // 異港碼頭觸發 E163（避開敵獨佔港！）
        else if (_phase == 3 && seaInf < 2050 && (AtWar(15) || !SeaTowns.Any(t => W.Towns[t].ForceShares.Any(s => s.ForceId == 15 && s.SharePercent > 0)))
            && (SeaTowns.Where(t => !IsHostileExclusiveTown(t)).Select(AvailableShareRoom).DefaultIfEmpty(0).Max() < 12
                || (seaInf >= 1500 && _bs.Gold >= 200000 && SeaTowns.Where(t => !IsHostileExclusiveTown(t)).Select(AvailableShareRoom).DefaultIfEmpty(0).Max() < 25))
            && _bs.Gold >= 150000)
        {
            // 無大港可搶時，直飛最近且武裝未滿 9,600 的高持股港（≥85%）做軍投收尾（杜絕 s13 在兩個滿武裝港間抱 80 萬金空轉！）
            TownStatic cur = W.TownStatics[town];
            int milPort = SeaTowns
                .Where(t => t != town && !IsHostileExclusiveTown(t) && !SpeedrunGuards.IsMilitaryInvestForbidden(t)
                    && _planner.Share(t) >= 85 && W.Towns[t].MilitaryDev < 9600)
                .OrderBy(t => PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY))
                .DefaultIfEmpty(-1)
                .First();
            target = milPort >= 0 ? milPort : PickNextInvestOrTradePort(town, SeaTowns, needInfluence: true, preferredHub: 47);
        }
        else if (_phase == 3 && seaInf < 2050 && TotalAvailableShare(SeaTowns) < 60 && town != 47 && !IsHostileExclusiveTown(47) && !Rich)
            target = 47; // 進麻六甲公會 0 天宣戰打開大港！
        else
            target = PickNextInvestOrTradePort(town, SeaTowns, needInfluence: seaInf < 2050, preferredHub: 47);

        if (target == town || IsHostileExclusiveTown(target))
            target = SeaTowns.FirstOrDefault(t => t != town && !IsHostileExclusiveTown(t) && _planner.Share(t) > 0, 47);
        return GuardBounce(target, SeaTowns, town);
    }

    private bool TryQueueGuildDeclareWar(int town, List<PortOrder> orders, params int[] rivalForces)
    {
        if ((W.Towns[town].FacilityBitmask & (1u << 5)) == 0 || _bs.Gold < 5000) return false;
        if (!R.Guild.DiplomacyEnabled(town)) return false;
        var menu = R.Schemes.LetterMenu(town);
        if (!menu.Contains(4)) return false;
        // 注意 Core 簽名為 LetterTargets(int kind, int townId)！4 = 宣戰布告！
        var targets = R.Schemes.LetterTargets(4, town);
        foreach (int rf in rivalForces)
        {
            if (AtWar(rf)) continue;
            if (targets.Contains(rf))
            {
                orders.Add(NewOrder(town, OrderKind.SendDeclareWar, $"公會0天宣戰勢力#{rf}擠市佔", targetItemId: rf));
                return true;
            }
        }
        return false;
    }

    private int FindSeaRivalFleet(params int[] rivalForces)
    {
        (int fx, int fy) = _nav.FleetPos();
        int best = -1;
        double bestD = double.MaxValue;
        foreach (int rf in rivalForces)
        {
            for (int i = 0; i < W.Fleets.Length; i++)
            {
                if (i == W.PlayerFleetId) continue;
                Fleet f = W.Fleets[i];
                // 必須用 FleetForceOf(f) + IsNpcFleetAtSea（NavigationFlags bit0=0 現役、bit3=1 在海上！）
                int ff = _nav.War.FleetForceOf(f);
                if (ff != rf || !IsNpcFleetAtSea(f)) continue;
                double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best >= 0) return best;
        }
        return -1;
    }

    // ───────────────────────── P2：東亞（#197 殷代方形鼎 ＋ 杭州 7,000 連射砲戰艦） ─────────────────────────

    private bool P2MoneyOn => SpeedrunFlags.P2MoneyFix && !Rich && _phase == 2;

    private bool HangzhouNeedsMilitary => W.Towns[54].MilitaryDev < 7000
        && (!P2MoneyOn || SpeedrunGuards.MilitaryDevNextMonth(W, 54) < 7000);

    private void PlanPhase2EastAsia(int town, List<PortOrder> orders)
    {
        int eaInf = W.Forces[W.PlayerForceId].SeaAreaInfluence[5];
        bool inEa = Array.IndexOf(EaTowns, town) >= 0;
        int rapidShips = CountRapidGunShips();

        // 1. 杭州 (#54)：100% 持股＋軍投 7,000＋買 #94 火藥秘傳書＋2 艘 #26 改裝 4 砲台連射砲 #5＋遺跡 16＋E222 取 #179
        bool contractedEa = false;
        if (town == 54)
        {
            if (_planner.Share(54) <= 0 && _bs.Gold >= 20000)
            {
                contractedEa = true;
                orders.Add(NewOrder(54, OrderKind.ContractTown, "杭州簽約", maxBags: 20, reserveGold: 20000));
            }
            // 杭州軍投提早啟動：吃掉杭州/澳門/泉州（eaInf >= 1100）或免費空額耗盡（修掉 s20 死鎖！）即直接拉杭州武裝 7,000！
            if (P2MoneyOn && HangzhouNeedsMilitary && AvailableShareRoom(town) > 0 && eaInf < 2050 && _bs.Gold >= 65000)
            {
                // Military investment buys the same open shares and pays towards the cannon unlock.
                orders.Add(NewOrder(54, OrderKind.InvestMil, "杭州份額與軍投衝7000", maxBags: 100, reserveGold: 45000));
            }
            else if (HangzhouNeedsMilitary && (eaInf >= 1100 || TotalAvailableShare(EaTowns) < 15) && _bs.Gold >= 95000 && !RichRapidReady)
            {
                orders.Add(NewOrder(54, OrderKind.InvestMil, $"杭州軍投衝7000(現{W.Towns[54].MilitaryDev})", maxBags: Rich ? 200 : 100, reserveGold: 55000));
            }
            else if (W.Towns[54].MilitaryDev >= 7000 && W.Towns[54].MilitaryDev < 9800 && rapidShips >= 3 && eaInf < 2010 && TotalAvailableShare(EaTowns) < 15 && _bs.Gold >= 130000)
            {
                // 僅在 3 連射砲戰艦已造完且 eaInf 還差幾十點破 2,000 時，小批量補 25 袋杭州軍投和平破 2,010（絕不卡死等自然長！）
                orders.Add(NewOrder(54, OrderKind.InvestMil, $"杭州和平補東亞勢力(eaInf={eaInf})", maxBags: 25, reserveGold: 60000));
            }
            else if (HangzhouNeedsMilitary && _bs.Gold >= 220000 && !RichRapidReady)
            {
                // 現金極充裕時順手拉杭州軍投
                orders.Add(NewOrder(54, OrderKind.InvestMil, $"杭州順手軍投(現{W.Towns[54].MilitaryDev})", maxBags: Rich ? 200 : 100, reserveGold: 120000));
            }
            // #94 精製火藥秘傳書（50k）等到 3 艘連射砲都造齊再買，絕不跟改造搶本金導致破產（修掉 s06 d579 剩 2086 金死鎖！）
            if (!OwnsItem(94) && rapidShips >= 3 && _bs.Gold >= 80000)
                orders.Add(NewOrder(54, OrderKind.GuildBuyItem, "杭州買#94精製火藥秘傳書", targetItemId: 94));
            // 若艦隊大型船（#26/#29/#15）不足 3 艘且有空位 → 立刻買 #29 大型中國帆船（68,000 金、80HP、3桅13格！）
            int largeCount = _bs.PlayerShips.Count(s => s.ShipTypeId is 26 or 29 or 15);
            // EARLY_FIX rich: also replace a ship lost to Saeki (4 large ships already): rapid-fire 5 is RapidGoal, and with 4 ships
            // P2 sailed Hangzhou <-> Macau for 3,900 days (s31 with the #26 copies, the #25 sank in the third Saeki fight).
            if (_bs.ShipCount < 5 && (largeCount < 3 || (SpeedrunFlags.EarlyFix && Rich)) && _bs.Gold >= 100000)
            {
                orders.Add(NewOrder(54, OrderKind.BuyNewShip, "杭州買#29大型中國帆船補戰艦", targetShipId: 29, reserveGold: 30000));
                orders.Add(NewOrder(54, OrderKind.RecruitSailors, "新大船募水手", allowTreatAll: true, crewFactor: 1.25));
                orders.Add(NewOrder(54, OrderKind.CrewAlloc, "新大船分配水手", crewFactor: 1.25));
            }
            // 升級到 3 艘連射砲 #5 戰艦（最小改動省 6 萬改造費！留足 ≥50k 商本絕不破產！）
            if (W.Towns[54].MilitaryDev >= 7000 && rapidShips < RapidGoal && _bs.Gold >= 165000)
            {
                if (_planner.Share(54) > 0 && _planner.HeldCargo().Count > 0)
                    orders.Add(NewOrder(54, OrderKind.TradeSingleVisit, "改造前清倉賣貨", destinationTownId: 54, reserveGold: 0, sellOnly: true));
                int canDo = _bs.Gold >= 380000 ? 3 : (_bs.Gold >= 265000 ? 2 : 1);
                EnqueueRapidFireUpgrade(orders, maxNew: Rich ? RapidGoal - rapidShips : Math.Min(3 - rapidShips, canDo));
                orders.Add(NewOrder(54, OrderKind.RecruitSailors, "杭州募戰備水手", allowTreatAll: true, crewFactor: Rich ? RichCombatCrew : 1.32));
                orders.Add(NewOrder(54, OrderKind.CrewAlloc, "戰備水手分配", crewFactor: Rich ? RichCombatCrew : 1.32));
                orders.Add(NewOrder(54, OrderKind.ApplyDeck, "套用模板B(戰鬥)", deckMode: DeckTemplate.Combat));
            }
            if (OwnsItem(169) && !R.Ruins.IsDiscovered(54))
                orders.Add(NewOrder(54, OrderKind.EnterFacility, "杭州城門發現遺跡16", facilityId: 11));
            if (Played(127) && OwnsItem(188) && !OwnsItem(179))
                orders.Add(NewOrder(54, OrderKind.EnterFacility, "杭州城門E222取#179(周唐秦)", facilityId: 11));
        }

        // 2. 京城 (#57)：一趟收希恩 #28＋E162 取 #186（戰人行靜）＋公會買 #169 北京地圖！
        if (town == 57)
        {
            if (_planner.Share(57) <= 0 && _bs.Gold >= 20000)
            {
                contractedEa = true;
                orders.Add(NewOrder(57, OrderKind.ContractTown, "京城簽約", maxBags: 20, reserveGold: 20000));
            }
            if (!HasCompanion(28))
                orders.Add(NewOrder(57, OrderKind.EnterFacility, "京城廣場收希恩#28", facilityId: 0));
            if (OwnsItem(170) && !OwnsItem(186))
            {
                orders.Add(NewOrder(57, OrderKind.EnterFacility, "京城城門E162(1)", facilityId: 11));
                orders.Add(NewOrder(57, OrderKind.EnterFacility, "京城城門E162(2)", facilityId: 11));
            }
            if (!OwnsItem(169) && _bs.Gold >= 3000)
                orders.Add(NewOrder(57, OrderKind.GuildBuyItem, "京城公會買#169地圖", targetItemId: 169));
        }

        // 3. 大阪 (#59)：順手買 #112 紀伊國屋算盤（會計 +50，0 天！）
        if (town == 59 && !OwnsItem(112) && _bs.Gold >= 60000)
            orders.Add(NewOrder(59, OrderKind.GuildBuyItem, "大阪公會買#112算盤", targetItemId: 112));

        // 4. 任一東亞港旅館觸發 E261 合成 #160 竹地圖（需 #179 + #186）
        bool willHave179 = OwnsItem(179) || (town == 54 && Played(127) && OwnsItem(188));
        if (inEa && willHave179 && OwnsItem(186) && !OwnsItem(160) && !OwnsItem(197)
            && (W.Towns[town].FacilityBitmask & (1u << 8)) != 0)
            orders.Add(NewOrder(town, OrderKind.EnterFacility, "東亞旅館E261合成#160地圖", facilityId: 8));

        // 5. 東亞優先單趟 0%→100% 一口氣吃光免費大港（杭州/泉州/澳門/大阪/長崎/那霸/沂州）衝 eaInf ≥ 2,050 與高利商路！
        if (inEa && AvailableShareRoom(town) > 0 && eaInf < 2050)
        {
            if (_planner.Share(town) <= 0 && !contractedEa && _bs.Gold >= 25000)
            {
                contractedEa = true;
                orders.Add(NewOrder(town, OrderKind.ContractTown, $"東亞簽約({_bs.TownName(town)})", maxBags: 20, reserveGold: 20000));
            }
            if ((_planner.Share(town) > 0 || contractedEa) && _bs.Gold >= 65000
                && !(P2MoneyOn && town == 54 && HangzhouNeedsMilitary))
                orders.Add(NewOrder(town, OrderKind.InvestEco, $"東亞單趟衝勢力({_bs.TownName(town)})", maxBags: 100, reserveGold: 45000));
        }
        else if (inEa && _planner.Share(town) <= 0 && !contractedEa && _bs.Gold >= 20000)
        {
            contractedEa = true;
            orders.Add(NewOrder(town, OrderKind.ContractTown, $"1袋開通{_bs.TownName(town)}", maxBags: 1, reserveGold: 15000));
        }

        if (inEa && eaInf < 2050) RichPump(town, 5, 2050, orders, contractedEa);

        // 若東亞空額被 AI 搶光且仍不足 1,800（如 s20 極端種子）或杭州已滿 9800 仍不足 2,000 → 公會 0 天宣戰東亞對手擠市佔
        if (inEa && rapidShips >= 3 && eaInf < 2000 && TotalAvailableShare(EaTowns) < 15 && (eaInf < 1750 || W.Towns[54].MilitaryDev >= 9800))
        {
            int[] eaRivals = RankRegionRivals(EaTowns);
            if (eaRivals.Length > 0) TryQueueGuildDeclareWar(town, orders, eaRivals);
        }

        // 6. 決定 P2 下一站：
        //    (a) 已持 #160 且在京城 #57 / 長崎 #58 → 直接出海探索 #197 殷代方形鼎！
        bool readySearch197 = (OwnsItem(160) || (inEa && willHave179 && OwnsItem(186))) && !OwnsItem(197);
        if (readySearch197 && town is 57 or 58)
        {
            if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "賣貨後出海取#197", destinationTownId: 54, reserveGold: 15000));
            _activeSearchItem = 197;
            _searchTries = 0;
            Item it = W.Items[197];
            orders.Add(NewOrder(town, OrderKind.Depart, "出海探索#197殷代方形鼎", destX: it.PosX, destY: it.PosY, allowAutoSail: false));
            LogPort(town, "P2", -1, orders, $"eaInf={eaInf} rapid={rapidShips} #188={OwnsItem(188)} #179={OwnsItem(179)} #186={OwnsItem(186)} SEARCH#197");
            return;
        }

        //    (b) 已備 3 艘連射砲 #5 風箏戰艦：只主動攔截佐伯艦隊 #4（E6 → #188），絕不無故招惹來島 #17！
        bool willHave3Rapid = rapidShips >= RapidGoal || (!Rich && town == 54 && W.Towns[54].MilitaryDev >= 7000 && rapidShips >= 2 && _bs.Gold >= 175000);
        int eaHuntTarget = -1;
        if (willHave3Rapid && !OwnsItem(188) && 4 < W.Fleets.Length && IsNpcFleetAtSea(W.Fleets[4]))
        {
            eaHuntTarget = 4;
        }
        else if (willHave3Rapid && eaInf < 2000 && TotalAvailableShare(EaTowns) < 15 && W.Towns[54].MilitaryDev >= 9800)
        {
            int[] eaRivals = RankRegionRivals(EaTowns);
            if (eaRivals.Length > 0) eaHuntTarget = FindSeaRivalFleet(eaRivals);
        }

        if (eaHuntTarget >= 0)
        {
            Fleet targetF = W.Fleets[eaHuntTarget];
            TownStatic curSt = W.TownStatics[town];
            double distHere = PassMap.PixelDistance(curSt.MapX, curSt.MapY, targetF.PosX, targetF.PosY);
            int bestLaunch = NearestOwnedTownToPos(targetF.PosX, targetF.PosY, EaTowns.Concat(SeaTowns));
            double distBest = bestLaunch >= 0 ? PassMap.PixelDistance(W.TownStatics[bestLaunch].MapX, W.TownStatics[bestLaunch].MapY, targetF.PosX, targetF.PosY) : distHere;
            if (distHere <= 2000 || bestLaunch == town || distBest > distHere * 0.75)
            {
                if (_planner.Share(town) > 0 && _planner.HeldCargo().Count > 0)
                    orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, "出戰前清貨", destinationTownId: 54, reserveGold: 15000, sellOnly: true));
                _activeHuntFleet = eaHuntTarget;
                _chaseStartDay = _bs.ElapsedDays;
                _lastChaseUpdateStep = _bs.Steps;
                int tForce = _nav.War.FleetForceOf(targetF);
                _combat.BeginHunt(eaHuntTarget, declare: !AtWar(tForce), $"出海獵殺艦隊#{eaHuntTarget}");
                orders.Add(NewOrder(town, OrderKind.Depart, $"出海獵殺艦隊#{eaHuntTarget}(距{distHere:F0})", destX: targetF.PosX, destY: targetF.PosY, allowAutoSail: false));
                LogPort(town, "P2", -1, orders, $"eaInf={eaInf} rapid={rapidShips} HUNT#{eaHuntTarget}(f={targetF.ForceId}) dist={distHere:F0}");
                return;
            }
            else if (bestLaunch >= 0 && bestLaunch != town)
            {
                // 跨區續航防呆：若現在人在東南亞卻要北跳東亞港，必先經吉阿丁(#81)→澳門(#56)接力，杜絕 s26 巴鄰旁超距死鎖！
                int jumpDest = bestLaunch;
                if (!inEa && Array.IndexOf(EaTowns, jumpDest) >= 0)
                    jumpDest = (town is 81 or 49 or 48 or 47) ? 56 : 81;
                if (jumpDest == town) jumpDest = 56;
                if (_planner.Share(town) > 0)
                    orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"先跳{_bs.TownName(jumpDest)}追艦#{eaHuntTarget}", destinationTownId: jumpDest, reserveGold: 15000));
                orders.Add(NewOrder(town, OrderKind.Depart, $"跳近港{_bs.TownName(jumpDest)}追艦", destinationTownId: jumpDest, allowAutoSail: true));
                LogPort(town, "P2", jumpDest, orders, $"eaInf={eaInf} rapid={rapidShips} JUMP_TO_HUNT#{eaHuntTarget} dist={distHere:F0}->{distBest:F0}");
                return;
            }
        }

        int nextDest = ChooseNextP2(town, eaInf, rapidShips, readySearch197);
        bool tradeBeforeContract = P2MoneyOn && Array.IndexOf(EaTowns, nextDest) >= 0 && _planner.Contractable(nextDest);
        int eaTradeRes = tradeBeforeContract ? 65000 : Math.Min(15000, (int)(_bs.Gold / 4));
        if ((_planner.Share(town) > 0 || contractedEa) && nextDest >= 0
            && (_planner.Share(nextDest) > 0 || tradeBeforeContract || _planner.HeldCargo().Count > 0))
            orders.Add(NewOrder(town, OrderKind.TradeSingleVisit, $"P2賣買→{_bs.TownName(nextDest)}", destinationTownId: nextDest, reserveGold: eaTradeRes)
                with { TradeBeforeContract = tradeBeforeContract });
        orders.Add(NewOrder(town, OrderKind.Depart, $"P2往{_bs.TownName(nextDest)}", destinationTownId: nextDest, allowAutoSail: true));
        string s4State = 4 < W.Fleets.Length ? $"t{W.Fleets[4].CurrentTownId}({W.Fleets[4].PosX},{W.Fleets[4].PosY})" : "none";
        LogPort(town, "P2", nextDest, orders, $"eaInf={eaInf}(av={TotalAvailableShare(EaTowns)}) hzMil={W.Towns[54].MilitaryDev} rapid={rapidShips} s4={s4State} #170={OwnsItem(170)} #186={OwnsItem(186)} r16={R.Ruins.IsDiscovered(54)} #188={OwnsItem(188)} e125={Played(125)} e126={Played(126)} #179={OwnsItem(179)} #160={OwnsItem(160)}");
    }

    private int ChooseNextP2(int town, int eaInf, int rapidShips, bool readySearch197)
    {
        if (RichSaekiFirst(town) is int saeki and >= 0) return saeki;

        // 跨區續航防呆：若目前人不在東亞（例如追佐伯滑落東南亞巴鄰旁/馬尼拉），必先經吉阿丁(#81)→澳門(#56)北返！
        if (Array.IndexOf(EaTowns, town) < 0)
            return (town is 81 or 49 or 48 or 47) ? 56 : 81;

        // 若已在 P2 拿完 #197 與 3 艘連射砲，僅差在杭州⇄澳門黃金線賺滿 26 萬金再南下 P3 → 固定走杭州⇄澳門！
        if (OwnsItem(197) && rapidShips >= 3)
            return P2MoneyOn ? PickP2CashPort(town) : town == 54 ? 56 : 54;

        int target;
        if (readySearch197)
            target = 57; // 京城距 #197 僅 309px（~3天！）
        else if (!OwnsItem(170))
            target = town == 56 ? 54 : 56; // 澳門/杭州入港觸發 E93 取 #170
        else if (!OwnsItem(186) || !OwnsItem(169))
            target = 57; // 京城一趟取 #186 + #169 + 希恩 #28
        else if (OwnsItem(169) && !R.Ruins.IsDiscovered(54))
            target = 54; // 杭州城門開遺跡 16
        else if (eaInf < 1150 && TotalAvailableShare(EaTowns) >= 15)
            target = PickNextInvestOrTradePort(town, EaTowns, needInfluence: true, preferredHub: 54); // 先吃杭州/澳門/泉州核心大港！
        else if (HangzhouNeedsMilitary && _bs.Gold >= 145000 && town != 54 && !RichRapidReady)
            target = 54; // 帶錢回杭州衝軍投 7,000！
        // LOOP_FIX rich: the bounce is a money trip; with no money to earn, once at Hangzhou (its refits are queued on arrival)
        // move on to the story (claude-sail rich s2: 4 ships, no 5th rapid possible, bounced to day 8,000 with E126 undone)
        else if (W.Towns[54].MilitaryDev >= 7000 && rapidShips < RapidGoal && !(SpeedrunFlags.LoopFix && Rich && town == 54))
        {
            int next = town == 54 ? 56 : 54;
            if (P2MoneyOn && (town == 54 || _bs.Gold < 165000))
            {
                int refits = _bs.Gold >= 380000 ? 3 : _bs.Gold >= 265000 ? 2 : _bs.Gold >= 165000 ? 1 : 0;
                next = town == 54 && rapidShips + refits >= RapidGoal && !OwnsItem(188) && W.Fleets[4].CurrentTownId == 49
                    ? 55 : PickP2CashPort(town, yard: true);
            }
            target = next;
        }
        else if (eaInf < 2050 && TotalAvailableShare(EaTowns) >= 15)
            target = PickNextInvestOrTradePort(town, EaTowns, needInfluence: true, preferredHub: 54); // 補吃其餘東亞免費港衝破 2,050！
        else if (Played(125) && !Played(126))
            target = 55; // 泉州觸發 E126
        else if (Played(126) && !OwnsItem(179))
            target = 54; // 杭州觸發 E127 + E222 取 #179
        else if (eaInf >= 2000 && OwnsItem(188) && OwnsItem(189) && R.Ruins.IsDiscovered(54) && !Played(125))
            target = town == 55 ? 54 : (town == 54 ? 59 : 54); // 異於泉州的東亞港入港觸發 E125
        else if (rapidShips >= RapidGoal && !OwnsItem(188) && 4 < W.Fleets.Length && W.Fleets[4].CurrentTownId < 97)
        {
            // E6 擊沉佐伯 #4 不需等 eaInf >= 2000，造好 3 艘連射戰艦立刻直撲佐伯！
            int docked = W.Fleets[4].CurrentTownId;
            target = P2MoneyOn && docked == 49 && town is not (55 or 56)
                ? 55 : docked == town ? (town == 54 ? 59 : 54) : docked;
        }
        else if (eaInf < 2010 && TotalAvailableShare(EaTowns) < 15 && rapidShips >= 3 && W.Towns[54].MilitaryDev < 9800 && _bs.Gold >= 130000 && town != 54)
            target = 54; // 回杭州和平補發展度破 2,010（零戰爭！）
        else
            target = PickNextInvestOrTradePort(town, EaTowns, needInfluence: eaInf < 2050, preferredHub: 54);

        if (target == town) target = town == 54 ? 59 : 54;
        return GuardBounce(target, EaTowns, town);
    }

    private void EnqueueRapidFireUpgrade(List<PortOrder> orders, int maxNew, int townId = 54)
    {
        // 必須先把旗艦（船 #0）升級為 3 砲台連射砲 #5（NavalBattleController kiteDominant 硬要求旗艦本身有 #5 且 ≥3 砲台！），
        // 且給旗艦配 5 個物資倉（27+ 天高續航），其餘僚艦維持 4–5 貨艙保跑商印鈔速度！
        int added = 0;
        byte flagSid = _bs.PlayerFleet.ShipInstanceIds[0];
        var orderedSids = _bs.PlayerFleet.ShipInstanceIds
            .Where(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length)
            .OrderByDescending(id => id == flagSid ? 3 : (W.Ships[id].ShipTypeId is 26 or 29 or 15 ? 2 : 1))
            .ToList();

        foreach (byte sid in orderedSids)
        {
            Ship sh = W.Ships[sid];
            int curGuns = sh.RoomTypes.Count(r => r == 8);
            if (sh.CannonId >= 5 && curGuns >= 3) continue;

            // 北海/後期（townId != 54）：若該船已內建 ≥3 座砲台（如 #15 戰列艦！），只換 #5 連射砲、完全不動艙室與船帆 →
            // 費用從 ~25 萬驟降至 ~7 萬且 1 鍵必成，徹底杜絕 s18/s20 坐擁 23 萬金連續改造失敗 600 天！
            if (townId != 54 && curGuns >= 3)
            {
                orders.Add(NewOrder(townId, OrderKind.RemodelShip, $"戰艦直裝連射砲#5 #{sid}(type={sh.ShipTypeId})",
                    targetShipId: sid, desiredCabins: null, desiredSails: null,
                    desiredCannonId: 5, maxDays: 15));
                if (++added >= maxNew) break;
                continue;
            }

            // 最小改艙策略（每船僅把 3 格改為砲台，不動其餘物資倉/貨艙 → 每艘省 5 萬改造費且保留 22 貨艙高印鈔速度！）
            int wantCargo = sh.ShipTypeId is 26 or 29 or 15 ? 4 : 2;
            byte[] wantRooms = FitGunSlots(sh, Rich ? RichWarshipCabins(sh.RoomTypes) : BuildHybridWarshipCabins(sh.RoomTypes, targetGuns: 3, targetCargo: wantCargo, minSupply: 3));
            byte[]? wantSails = null;
            if (townId == 54 || _bs.Gold >= 230000)
            {
                wantSails = (byte[])sh.SailConfig.Clone();
                for (int m = 0; m < 3 && m < wantSails.Length; m++)
                    if ((wantSails[m] & 1) != 0) wantSails[m] = (byte)(wantSails[m] | 2 | 4 | 8);
            }
            orders.Add(NewOrder(townId, OrderKind.RemodelShip, $"升級連射砲戰艦 #{sid}(type={sh.ShipTypeId})",
                targetShipId: sid, desiredCabins: wantRooms, desiredSails: wantSails,
                desiredCannonId: 5, maxDays: 20));
            if (++added >= maxNew) break;
        }
    }

    /// <summary>Core b0c033d only takes a gun room (8) in some slots by hull size (RemodelSession.CanInstallCannonRoom: size 0 not
    /// slot 16, size 1 below 18, size 2 below 25, larger none); the click cycle skips 8 elsewhere, so a gun planned there is silently
    /// left out and the refit "succeeds" with fewer than 3 guns (seed 28: type-7 ship, guns planned at 22/23, refit twice, 1 gun).
    /// Each gun in a barred slot swaps with a non-gun room in an allowed changeable slot (supply first, cargo last).</summary>
    private byte[] FitGunSlots(Ship sh, byte[] want)
    {
        int size = R.Ships.SizeClass(sh);
        bool GunOk(int i) => size switch { 0 => i != 16, 1 => i < 18, 2 => i < 25, _ => false };
        bool Changeable(int i) => sh.RoomTypes[i] is 7 or 8 or 9 or 10 || (i, sh.RoomTypes[i]) is (24, 21) or (30, 22);
        byte[] res = (byte[])want.Clone();
        for (int i = 0; i < res.Length; i++)
        {
            if (res[i] != 8 || GunOk(i)) continue;
            int j = Enumerable.Range(0, res.Length).Where(k => GunOk(k) && Changeable(k) && res[k] is 7 or 9 or 10)
                .OrderBy(k => res[k] == 10 ? 1 : 0).DefaultIfEmpty(-1).First();
            res[i] = j >= 0 ? res[j] : (byte)9;
            if (j >= 0) res[j] = 8;
        }
        return res;
    }

    private static byte[] BuildHybridWarshipCabins(byte[] cur, int targetGuns, int targetCargo, int minSupply = 3)
    {
        byte[] res = (byte[])cur.Clone();
        // 注意 Core 限制：船艙前段非貨艙可改格才允許裝砲台 (8)，尾端貨艙轉物資倉 (9) 則 100% 合法！
        var nonCargo = new List<int>();
        var cargoSlots = new List<int>();
        for (int i = 0; i < res.Length; i++)
        {
            if (res[i] == 10) cargoSlots.Add(i);
            else if (res[i] is 7 or 8 or 9 or 11 or 21 or 22) nonCargo.Add(i);
        }

        int curCargo = cargoSlots.Count;
        int idx = 0;
        while (curCargo < targetCargo && idx < nonCargo.Count) { res[nonCargo[idx++]] = 10; curCargo++; }
        int gunsPlaced = 0;
        while (gunsPlaced < targetGuns && idx < nonCargo.Count) { res[nonCargo[idx++]] = 8; gunsPlaced++; }
        int cIdx = cargoSlots.Count - 1;
        while (gunsPlaced < targetGuns && curCargo > targetCargo && cIdx >= 0)
        {
            res[cargoSlots[cIdx--]] = 8;
            gunsPlaced++;
            curCargo--;
        }
        int supplyCount = 0;
        while (idx < nonCargo.Count) { res[nonCargo[idx++]] = 9; supplyCount++; }
        while (supplyCount < minSupply && cIdx >= 0)
        {
            res[cargoSlots[cIdx--]] = 9;
            supplyCount++;
            curCargo--;
        }
        return res;
    }

    // ───────────────────────── L3 動態候選港重排與輔助 ─────────────────────────

    private int PickNextInvestOrTradePort(int curTown, int[] regionTowns, bool needInfluence, int preferredHub)
    {
        TownStatic cur = W.TownStatics[curTown];
        if (needInfluence && _bs.Gold >= 80000)
        {
            int best = -1;
            double bestScore = double.MinValue;
            foreach (int t in regionTowns)
            {
                if (t == curTown || IsHostileExclusiveTown(t)) continue;
                int avail = AvailableShareRoom(t);
                if (avail < 5) continue;
                double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
                int k = W.Towns[t].EconomyDev + W.Towns[t].MilitaryDev + 1000;
                // 優先「每趟可賺勢力值高（大港 × 可投資額）」且航程短、必在單程續航內的港口（禁 >1,700px 與繞島海峽空跳：馬尼拉不直飛德爾納特/安勃那！）
                double estGain = k * avail / 2000.0;
                bool islandBlocked = (curTown == 49 && t is 52 or 53 or 83) || (curTown == 48 && t is 53 or 52);
                double score = estGain * 10.0 - d * 1.6 - (d > 1700 || islandBlocked ? 3000.0 : 0.0) + (_planner.Share(t) > 0 ? 250.0 : 0.0);
                if (score > bestScore) { bestScore = score; best = t; }
            }
            if (best >= 0) return best;
        }

        if (P2MoneyOn && regionTowns == EaTowns) return PickP2CashPort(curTown);

        int bestTrade = -1;
        double bestDist = double.MaxValue;
        foreach (int t in regionTowns)
        {
            if (t == curTown || _planner.Share(t) <= 0) continue;
            double d = PassMap.PixelDistance(cur.MapX, cur.MapY, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            double score = Math.Abs(d - 1200) - (t == preferredHub ? 400 : 0);
            if (score < bestDist) { bestDist = score; bestTrade = t; }
        }
        return bestTrade >= 0 ? bestTrade : (curTown == preferredHub ? regionTowns.First(t => t != curTown) : preferredHub);
    }

    private int NearestOwnedTownToPos(int x, int y, IEnumerable<int> candidates)
    {
        int best = -1;
        double bestD = double.MaxValue;
        foreach (int t in candidates)
        {
            if (_planner.Share(t) <= 0) continue;
            double d = PassMap.PixelDistance(W.TownStatics[t].MapX, W.TownStatics[t].MapY, x, y);
            if (d < bestD) { bestD = d; best = t; }
        }
        return best;
    }

    private int NearestOwnedOrAnyTown(int[] candidates, bool ownedOnly = false)
    {
        (int fx, int fy) = _nav.FleetPos();
        int best = -1;
        double bestD = double.MaxValue;
        foreach (int t in candidates)
        {
            if (IsHostileExclusiveTown(t)) continue;
            if (ownedOnly && _planner.Share(t) <= 0 && _planner.FreeSharePoints(t) <= 0) continue;
            double d = PassMap.PixelDistance(fx, fy, W.TownStatics[t].MapX, W.TownStatics[t].MapY);
            if (_planner.Share(t) > 0) d *= 0.85;
            if (d < bestD) { bestD = d; best = t; }
        }
        return best >= 0 ? best : candidates[0];
    }

    private int GuardBounce(int target, int[] pool, int curTown)
    {
        if (target == _lastGoalTown) _bounceCount++;
        else { _lastGoalTown = target; _bounceCount = 0; }
        if (_bounceCount >= 3)
        {
            _bounceCount = 0;
            foreach (int alt in pool)
                if (alt != curTown && alt != target) return alt;
        }
        return target;
    }

    private void LogPort(int town, string phaseTag, int nextDest, List<PortOrder> orders, string extra)
    {
        if (_dl != null) _dlRule = $"{phaseTag} {extra}";
        if (_log.Count >= 8000) return;
        string dst = nextDest >= 0 ? $"{_bs.TownName(nextDest)}({nextDest})" : "SEA_OP";
        _log.Add($"[{phaseTag}] d{_bs.ElapsedDays} {_bs.TownName(town)}({town}) gold={_bs.Gold:N0} {extra} → {dst} | {string.Join("→", orders.Select(x => x.Kind))}");
    }
}
