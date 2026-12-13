using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Core.Sailing;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>
/// 海戰戰術：開場評估雙方戰力（耐久＋水手），明顯優勢才迎戰（拉近、讓砲擊與接舷自動發生），否則一開始就背離敵旗艦撤退。
/// 戰鬥中旗艦耐久低於 40% 或水手低於 30% 立刻改撤退，保住旗艦不 GameOver。
/// Core 的撤退條件（NavalBattleRules.CheckBoundary）：以玩家艦隊為中心時，敵旗艦和我方旗艦任一軸距離 ≥ 192 像素就「脫離戰線」，
/// 所以撤退＝朝遠離敵旗艦的方向全速走（避開陸地）。
/// </summary>
public sealed class NavalBattleController
{
    private readonly BotSession _bs;
    private readonly SeaNavigator _nav;
    private readonly List<string> _log;
    private readonly CombatIntent _combat;

    private bool? _fight;
    /// <summary>Current engage (true) / avoid (false) choice of this battle; null before the first look (decision log).</summary>
    public bool? Fight => _fight;
    private int _battleSteps;
    private int _trims;

    /// <summary>Phase 4.2d 迎戰僵持上限步數（預設 1200 不動舊 Bot）。</summary>
    public int StalemateSteps { get; set; } = 1200;
    /// <summary>claude line: sea monsters (types 34..37, the E105 shark) are fought to the end while the flagship is fine (the baby shark needs a win).</summary>
    public bool MonsterToEnd { get; set; }

    /// <summary>連射砲 #5 放風箏繞行半徑（預設 84 不動舊 Bot；Core gunnerAb≤100 時 #5 實效射程=86，速通設 72 確保全隊連射開火！）。</summary>
    public int KiteOrbitDist { get; set; } = 84;

    /// <summary>連射砲放風箏時敵艦逼近拉距門檻（預設 68 不動舊 Bot；速通配合 72 半徑設 58 防無限外逃斷射！）。</summary>
    public int KiteThreatDist { get; set; } = 68;

    /// <summary>進入連射砲 #5 風箏壓制所需的最少連射艦數（預設 3，保持舊架構與 Gate 1B 100% 不變；Gate 2 主動追擊巴夏可降至 1）。</summary>
    public int MinRapidKiteShips { get; set; } = 3;

    /// <summary>Wipe mode (speedrun Gate 4): sinking the enemy flagship ends the battle at once (NavalBattleRules.Retreat.cs:93),
    /// so a fleet is only wiped if its escorts go down first. When on, the rapid-gun kite orbits the nearest escort and leaves the flagship for last.</summary>
    public bool WipeFleetMode { get; set; }

    /// <summary>Capture flagship mode (speedrun Gate 4): after all escorts are sunk (WipeFleetMode), if our flagship has strong crew/hull,
    /// charge and board the lone enemy flagship to capture it (BattleState=4 -> steals enemy TreasuryGold / 20 or / 50!).</summary>
    public bool CaptureFlagshipMode { get; set; }

    /// <summary>Pure rapid-fire kite mode (speedrun Gate 4): never let stillBoardable override rapid-fire kiting
    /// (prevents charging into a 5-ship enemy fleet just because an escort has 44 sailors).</summary>
    public bool PureRapidKite { get; set; }

    /// <summary>P8_ECON: no rapid-fire kite engagement when the enemy power exceeds ours by this factor (default: no cap).
    /// Seed 11 lost a ship at 1,824 vs 4,421 and spent ~700k and 250 days rebuilding.</summary>
    public double MaxKiteEnemyRatio { get; set; } = double.MaxValue;

    private bool _captureLogged;

    public NavalBattleController(BotSession bs, SeaNavigator nav, List<string> log, CombatIntent combat)
    {
        _bs = bs;
        _nav = nav;
        _log = log;
        _combat = combat;
    }

    public int Engaged { get; private set; }

    /// <summary>Phase 3.7：最近一次遇到戰力 ≥ 我方 1.5 倍、只能撤退的海戰（天；沒有＝-1）。港內據此提早換大船。</summary>
    public long LastDangerDay { get; private set; } = -1;
    public int Fled { get; private set; }

    /// <summary>這一場的戰術（報表用）：迎戰／撤退。</summary>
    private bool _ghostFight;
    public string? Stance => _fight == null ? null : _fight.Value ? "迎戰" : "撤退";

    private bool _escortFight;
    private List<(int X, int Y)>? _escortPath;
    private int _escortPathStep = -999;

    /// <summary>僚艦階段：每 30 步重算一次到目標的 A* 路徑，朝前方第 3 個航點走。</summary>
    private int? EscortPathHeading(SailingRules sail, int x, int y, int tx, int ty)
    {
        PassMap map = PassMap.Shared(sail);
        if (_escortPath == null || _battleSteps - _escortPathStep >= 30)
        {
            _escortPathStep = _battleSteps;
            try { _escortPath = map.FindPath(x, y, tx, ty, 60000); } catch { _escortPath = null; }
        }
        if (_escortPath is not { Count: > 0 } path) return null;
        int best = 0;
        double bd = double.MaxValue;
        for (int i = 0; i < path.Count; i++)
        {
            double d = PassMap.PixelDistance(x, y, path[i].X, path[i].Y);
            if (d < bd) { bd = d; best = i; }
        }
        (int wx, int wy) = path[Math.Min(path.Count - 1, best + 3)];
        return sail.DirectionTo(x, y, wx, wy);
    }

    public void OnBattleStart()
    {
        _escortFight = false;
        _ghostFight = false;
        _escortPath = null;
        _escortPathStep = -999;
        _fight = null;
        _battleSteps = 0;
        _fleeSteps = 0;
        _gaveUpFleeing = false;
        _stuckBias = 0;
        _still = 0;
        _lastX = int.MinValue;
        _lockHeading = -1;
        _lastSentHeading = -1;
        _microSince = -99;
        _stallSteps = 0;
        _lockSteps = 0;
        _forceRelock = false;
        _blockedSteps = 0;
        _blocked.Clear();
        _siegeLogged = false;
        _siegeRetreat = false;
        _siegeStartSailors = 0;
        _siegeStartPower = 0;
        _siegeSpot = null;
        _patrolSide = 1;
        _patrolPath = null;
        _orbitStill = 0;
        _engageStill = 0;
        _orbitSide = 1;
        _captureLogged = false;
        _evadeUntil = 0;
        _targetTrack.Clear();
        _station = null;
    }

    public PlayerAction NextAction(NavalBattleViewState? view)
    {
        _battleSteps++;
        if (view == null) return new SailStep(1);
        World w = _bs.World;
        int pf = w.PlayerFleetId;
        BattleShipView? me = view.Ships.FirstOrDefault(s => s.FleetId == pf && s.ShipSlot == 0 && Alive(s))
                             ?? view.Ships.FirstOrDefault(s => s.FleetId == pf && Alive(s));
        if (me == null) return new SailStep(1);
        int mySide = me.Side;
        var mine = view.Ships.Where(s => s.Side == mySide && Alive(s)).ToList();
        var enemies = view.Ships.Where(s => s.Side != mySide && Alive(s)).ToList();
        // Phase 3.8 攻港戰：沒有敵艦（或守軍弱）時繞著港口砲擊；開城或撤退前不能只送 SailStep 停在原地（Core 不會自己開城）。
        if (w.UnderFireTownId != Uw4Constants.NO_TOWN && w.UnderFireTownId < w.TownStatics.Length)
            return SiegeAction(w, me, mine, enemies);
        // Core assigns sides 0 and 1 to one team and excludes neutral side 5.
        var retreatThreats = enemies.Where(s => s.Side != 5 && (s.Side is 0 or 1) != (mySide is 0 or 1)).ToList();
        if (retreatThreats.Count == 0) return new SailStep(1);

        // Phase 4.0：真正的敵旗艦＝參戰槽的第 0 艘（MobileSlot % 5 == 0）。接舷／砲擊目標仍沿用 3.9 的選法（ShipSlot 最小）——
        // v6 試過改成真旗艦，每一場海戰的接舷判斷都變了，拉斐爾 16 種子證 13→8，所以只用它判斷「敵旗艦都不在了」。
        bool enemyFlagAlive = enemies.Any(e => e.MobileSlot % 5 == 0);
        BattleShipView enemyFlag0 = enemies.OrderBy(e => e.ShipSlot).First();
        BattleShipView? trueEnemyFlag = enemies.FirstOrDefault(e => e.MobileSlot % 5 == 0);
        // Phase 4.1b/e 連射砲 #5 放風箏壓制：旗艦裝 #5 連射砲（射程 98、威力 5）且 ≥ 3 砲台、全隊 ≥ 3 艘 #5、敵無具威脅長程重砲（威力 ≥ 4）、我旗艦耐久 ≥ 60% →
        // 繞 84 像素專打敵旗艦，敵短砲（射程 70）打不到、雜魚 #1 曲射砲（威力 2）打不穿裝甲，3～4 發轟沉敵旗艦直接勝利（Core c523916）。
        bool kiteDominant = !Phase41Flags.NoRapidKite && !Phase40Flags.NoKite && HullRatio(me) >= 0.6
                            && (Phase42Flags.NoEscape42 || me.SailorCount >= Math.Max(20, (int)(me.MaxSailorCount * 0.3)))
                            && CannonIdOf(me.ShipSlot) == 5 && GunRoomsOf(me.ShipSlot) >= 3
                            && mine.Count(s => CannonIdOf(s.ShipSlot) == 5 && GunRoomsOf(s.ShipSlot) >= 3) >= MinRapidKiteShips
                            && enemies.All(e => !DangerousLongRange(e.ShipSlot))
                            && Power(enemies) <= Power(mine) * MaxKiteEnemyRatio;
        if (!Phase40Flags.NoEscortFight && !enemyFlagAlive && _fight == false && !_escortFight && Power(mine) >= Power(enemies) * 0.6)
        {
            _escortFight = true;
            _fight = true;
            _bs.P40.Add("battle.escortfight");
            if (_log.Count < 20000) _log.Add($"[海戰] 敵方各艦隊旗艦都已不在（Core 只看旗艦越界才結束海戰，撤退永遠脫離不了）→ 改迎戰剩下的 {enemies.Count} 艘僚艦（我方 {Power(mine):F0} vs {Power(enemies):F0}）");
        }
        // 路過時保留旗艦自己能撐的水糧；全隊合計會把僚艦的庫存當成旗艦可用。
        var flag = view.Ships.FirstOrDefault(s => s.FleetId == pf && s.MobileSlot % 5 == 0 && Alive(s));
        bool preserveStores = !_combat.Active && !_gaveUpFleeing
                              && retreatThreats.Any(s => s.Side == 2 && s.MobileSlot % 5 == 0)
                              && flag != null && (uint)flag.ShipSlot < (uint)w.Ships.Length
                              && Math.Min(w.Ships[flag.ShipSlot].Water, w.Ships[flag.ShipSlot].Food) * 10 < flag.SailorCount * 4
                              // a sea monster has to be beaten (E105 shark): the gunned warship leading it carries little; the fleet total decides
                              && !(MonsterToEnd && retreatThreats.Any(s => s.Side == 2 && s.ShipTypeId is >= 34 and <= 37) && _nav.SailableDays() >= 8);
        if (_fight == true && preserveStores && !_escortFight)
        {
            _fight = false;
            if (_log.Count < 20000) _log.Add($"[海戰] 第 {_bs.ElapsedDays} 天 旗艦水糧不足 4 天 → 提早撤退");
        }
        if (_fight == null)
        {
            double my = Power(mine) * MyPowerX, en = Power(enemies);
            // 迎戰條件：整體明顯優勢；或我方旗艦水手是敵旗艦的 2.5 倍以上（直接接舷拿下敵旗艦＝這場就贏了）。
            // Phase 3.8：主線主動獵殺（先確認過我方 ≥ 敵 1.35 倍才開戰）用 1.35 倍門檻、接舷看 1.6 倍水手。
            bool hunting = _combat.HuntFleet >= 0;
            // Phase 3.8：非獵艦時整體戰力還要占優（≥ 敵 1.2 倍）——種子 2 敵旗艦只有 21 名水手、整體戰力 1826 vs 我 1140，
            // 衝上去接舷反被打到旗艦水手 105→4，連兩場後海戰戰敗。
            // Phase 3.9：我方旗艦水手也要 ≥ 100——旗艦 87 人衝 21 人的敵旗艦，接舷時被旁邊的敵艦一起打，旗艦水手歸 0 回標題（拉斐爾種子 5）。
            bool boardable = me.SailorCount >= enemyFlag0.SailorCount * (hunting ? 1.6 : 2.5) && (Phase39Flags.OldBoard || (me.SailorCount >= 100 && enemyFlag0.ShipTypeId is < 34 or > 37)) && HullRatio(me) > 0.5 && (hunting || my >= en * 1.2);
            _fight = !preserveStores && ((my >= en * (hunting ? 1.35 : Engage) && HullRatio(me) > 0.6) || boardable || kiteDominant);
            _boardFlag = boardable && !kiteDominant;
            if (V2)
            {
                // NAVAL_V2: never board; fight a kite (or a 1.8x edge) when our flagship outranges the enemy flagship.
                boardable = false;
                _boardFlag = false;
                _fight = !preserveStores && (kiteDominant || (my >= en * Engage && HullRatio(me) > 0.6))
                         && (trueEnemyFlag == null || MyRange(w) >= GunRange(w, trueEnemyFlag) + 2);
            }
            // UW4BOT_FORCE_FIGHT=1 (claude line, house-removal test): always fight while our flagship is healthy
            if (ForceFight && HullRatio(me) > 0.3 && !preserveStores) { _fight = true; boardable = false; _boardFlag = false; }
            // The ghost ship (type 38): contact does no harm and it cannot be boarded; E29 (-> E299/E296/E102 #180) needs a win or it fleeing.
            if (enemyFlag0.ShipTypeId == 38 && HullRatio(me) > 0.3) { _fight = true; _boardFlag = false; _ghostFight = true; }
            // claude line: sea monsters (the E105 shark) like the ghost: orbit 40..range, never touch (a touch pushes it out past the 192 px boundary)
            else if (MonsterToEnd && enemyFlag0.ShipTypeId is >= 34 and <= 37 && HullRatio(me) > 0.3) { _fight = true; _boardFlag = false; _ghostFight = true; }
            if (kiteDominant) _bs.P41.Add("battle.kitedom");
            if (!_fight.Value && en >= my * 1.5) LastDangerDay = _bs.ElapsedDays;
            if (_fight.Value) Engaged++; else Fled++;
            string ranges = trueEnemyFlag == null ? "" : $"、我射程 {MyRange(w)}、敵旗艦砲#{CannonIdOf(trueEnemyFlag.ShipSlot)}射程 {GunRange(w, trueEnemyFlag)}"
                + $"、敵艦 {string.Join(" ", enemies.Select(e => $"#{CannonIdOf(e.ShipSlot)}x{GunRoomsOf(e.ShipSlot)}/{e.Durability}"))}";
            if (_log.Count < 20000) _log.Add($"[海戰] 第 {_bs.ElapsedDays} 天 我方戰力 {my:F0} vs 敵 {en:F0}（我旗艦水手 {me.SailorCount}、敵旗艦水手 {enemyFlag0.SailorCount}{ranges}）→{(_fight.Value ? (kiteDominant ? "迎戰（連射砲風箏點殺旗艦）" : boardable ? "迎戰（衝敵旗艦接舷）" : "迎戰") : preserveStores ? "撤退（旗艦水糧不足 4 天）" : "撤退")}");
        }
        // 旗艦危險 → 改撤退（但敵旗艦還是比我們弱很多時，繼續接舷比背對敵人挨打更安全）
        // Phase 3.9：海怪（船型 34..37）不能接舷；旗艦耐久 < 25% 也不再硬拚接舷（華梅種子 1 旗艦耐久 1/80 還在「迎戰」耐久 276 的海怪，下一場戰敗）。
        bool stillBoardable = !V2 && me.SailorCount >= enemyFlag0.SailorCount * 1.5 && (Phase39Flags.OldBoard || (enemyFlag0.ShipTypeId is < 34 or > 37 && HullRatio(me) >= 0.25));
        bool soloOutnumbered = !Phase42Flags.NoEscape42 && _battleSteps > 600 && mine.Count == 1 && enemies.Count >= 2 && HullRatio(me) < 0.8;
        // Phase 4.2d：迎戰僵持破局——打了 1,200 步敵旗艦耐久仍在 50% 以上（華梅種子 1 打 2,200 步把疲勞燒到 100 斷糧），
        // 水手占優就改接舷快結，否則撤退保糧。
        if (!Phase42Flags.NoEscape42 && _fight == true && !_escortFight && !_ghostFight && !(WipeKite && HullRatio(me) >= 0.5) && _battleSteps > StalemateSteps
            && !(MonsterToEnd && enemyFlag0.ShipTypeId is >= 34 and <= 37 && HullRatio(me) >= 0.5 && _bs.PlayerFleet.Fatigue < 70)
            && (V2 ? trueEnemyFlag == null || HullRatio(trueEnemyFlag) > 0.5 || _battleSteps > StalemateSteps + 900
                   : HullRatio(enemyFlag0) > 0.5 || (PureRapidKite && _battleSteps > StalemateSteps + 300))
            && !(EarlyBattle && _battleSteps <= StalemateSteps * 2 && HullRatio(me) >= 0.6 && Power(mine) >= Power(enemies) * 2
                 && trueEnemyFlag != null && HullRatio(trueEnemyFlag) <= 0.75 && _bs.PlayerFleet.Fatigue < 40)
            // NAVAL_FIX station fight: the escorts soak the shells first, so the flagship's hull says nothing; keep going while we are fine
            && !(_station != null && _battleSteps <= StalemateSteps * 2 && HullRatio(me) >= 0.6 && _bs.PlayerFleet.Fatigue < 40)
            // P9S: the target is almost sunk (s123 P9: 500 -> 40 hull in 1,500 steps, then retreated after 13 days for nothing)
            && !(SpeedrunFlags.P9sFix && trueEnemyFlag != null && HullRatio(trueEnemyFlag) <= 0.15 && HullRatio(me) >= 0.5
                 && _battleSteps <= StalemateSteps + 1500))
        {
            if (!PureRapidKite && me.SailorCount >= enemyFlag0.SailorCount * 1.25 && me.SailorCount >= 80 && HullRatio(me) >= 0.5 && enemyFlag0.ShipTypeId is < 34 or > 37)
                _boardFlag = true;
            else
            {
                _fight = false;
                if (_log.Count < 20000) _log.Add($"[海戰] 迎戰僵持超過 {_battleSteps} 步 → 主動撤退保水糧");
            }
        }
        if (_fight == true && !_escortFight && (!stillBoardable || PureRapidKite) && (HullRatio(me) < (PureRapidKite ? SpeedrunFlags.P8RetreatHull : 0.4) || soloOutnumbered || (me.MaxSailorCount > 0 && me.SailorCount < me.MaxSailorCount * 0.3)))
        {
            _fight = false;
            if (_log.Count < 20000) _log.Add($"[海戰] 旗艦耐久 {me.Durability}/{me.MaxDurability}、水手 {me.SailorCount} → 改撤退");
        }

        // NAVAL_V2: a rapid-fire ship under 40% hull while the enemy flagship still has 35%+ -> leave before we lose it
        // (a sunk rapid ship = 200-400 days); other escorts may take damage, and a nearly dead flagship is finished.
        // Known gap: the retreat takes 100-250 frames under fire, so a ship already at 5-9 hull often sinks anyway (s11 d3665, s18 d4804).
        if (V2 && _fight == true && !_escortFight && trueEnemyFlag != null && HullRatio(trueEnemyFlag) > 0.35
            && mine.FirstOrDefault(s => CannonIdOf(s.ShipSlot) == 5 && HullRatio(s) < 0.4) is { } hurt)
        {
            _fight = false;
            if (_log.Count < 20000) _log.Add($"[海戰] NAVAL_V2 我方 #{hurt.MobileSlot} 耐久 {hurt.Durability}/{hurt.MaxDurability}、敵旗艦 {trueEnemyFlag.Durability}/{trueEnemyFlag.MaxDurability} → 撤退保船");
        }

        // BattleShipView.FineX／FineY 已經是世界像素（Core 先除過 128；NavalBattleRules.BuildBattleView）。
        int mx = (int)me.FineX, my2 = (int)me.FineY;
        _curMe = me;
        _curHeading = me.Heading;
        _stillNow = _lastX != int.MinValue && PassMap.PixelDistance(mx, my2, _lastX, _lastY) < 1;
        if (_fight == true && _stillNow) _engageStill++;
        else _engageStill = 0;
        SailingRules sail = _bs.Queries.For(w).Sailing;
        BattleShipView enemyFlag = enemyFlag0;
        double engageSep = PassMap.PixelDistance(mx, my2, (int)enemyFlag.FineX, (int)enemyFlag.FineY);
        // Phase 4.3（常駐安全）：迎戰時被海岸或船群夾住原地不動超過 36 步且敵艦已逼近接舷距離 → 立即轉撤退，避免全滅（華梅 S2 麻六甲海峽 120 步不動陣亡）。
        if (_fight == true && !_escortFight && !_ghostFight && _engageStill >= 36 && engageSep < 55)
        {
            _fight = false;
            if (_log.Count < 20000) _log.Add($"[海戰] 迎戰原地卡住 {_engageStill} 步且敵逼近（距離 {engageSep:F0}）→ 主動撤退保艦");
        }
        // 場界看參戰槽第 0 艘；實例船號最小的船可能是僚艦。撤退時仍避開所有敵船。
        BattleShipView retreatReference = retreatThreats.FirstOrDefault(s => s.Side == 2 && s.MobileSlot % 5 == 0)
            ?? retreatThreats.MinBy(s => s.ShipSlot)!;
        int ex = (int)retreatReference.FineX, ey = (int)retreatReference.FineY;
        double retreatSep = PassMap.PixelDistance(mx, my2, ex, ey);
        TrackProgress(mx, my2, _fight == true ? engageSep : retreatSep);

        // 撤退甩不掉（敵船較快、或被困在岸邊）超過 240 步：與其耗到水糧用盡，不如回頭一搏（旗艦耐久還夠時）。
        // Phase 3.5：只有戰力不太差（≥ 敵 80%）才回頭；第一版不管戰力比都改迎戰，結果 1:4 的局面衝上去被接舷全滅（華梅、伍丁 GameOver）。
        // Phase 3.7：已經拉開（＞150 像素）或旗艦水手剩不到四成就不回頭（拉斐爾第 3226 天距離 664 還回頭，旗艦水手 16 人被接舷全滅）。
        bool crewOk = me.MaxSailorCount <= 0 || me.SailorCount >= me.MaxSailorCount * 0.4;
        if (_fight == false && _fleeSteps > 240 && HullRatio(me) > 0.5 && !_gaveUpFleeing && Power(mine) >= Power(enemies) * 0.8 && retreatSep < 150 && crewOk)
        {
            _gaveUpFleeing = true;
            _fight = true;
            if (_log.Count < 20000) _log.Add($"[海戰] 撤退 {_fleeSteps} 步仍甩不掉（距離 {retreatSep:F0}）→ 改迎戰");
        }

        if (_battleSteps % 40 == 1 && _log.Count < 20000)
        {
            bool fighting = _fight == true;
            BattleShipView reported = fighting ? enemyFlag : retreatReference;
            _log.Add($"[海戰細節] 步 {_battleSteps} {(fighting ? "迎戰" : "撤退")} 我({mx},{my2}) 耐久 {me.Durability}/{me.MaxDurability} 水手 {me.SailorCount} 船頭 {me.Heading}｜敵參考艦({(int)reported.FineX},{(int)reported.FineY}) 耐久 {reported.Durability} 水手 {reported.SailorCount}｜距離 {(fighting ? engageSep : retreatSep):F0}｜我方 {mine.Count} 艘 敵 {enemies.Count} 艘");
        }
        int heading;
        if (_fight == true)
        {
            bool board = !WipeKite && (_boardFlag || (!PureRapidKite && stillBoardable));
            // Phase 4.1b/e：連射砲 #5 放風箏時不衝上去接舷，優先鎖定真正的敵旗艦（砲沉即勝）；若有敵艦逼近 68 像素內先拉開距離。
            bool kiteSnipe = (WipeKite && trueEnemyFlag != null) || (!Phase41Flags.NoRapidKite && !Phase40Flags.NoKite && !board && CannonIdOf(me.ShipSlot) == 5
                             && trueEnemyFlag != null && !DangerousLongRange(trueEnemyFlag.ShipSlot));
            BattleShipView? wipeEscort = (WipeFleetMode || WipeKite) && kiteSnipe
                ? enemies.Where(e => e.MobileSlot % 5 != 0 && e.Side == trueEnemyFlag!.Side && !DangerousLongRange(e.ShipSlot))
                    .OrderBy(e => PassMap.PixelDistance(mx, my2, (int)e.FineX, (int)e.FineY)).FirstOrDefault()
                : null;
            // Gate 4 接舷俘獲敵旗艦：僚艦全滅後、我旗艦健康且水手充裕時，直接衝上敵旗艦接舷奪船（掠奪敵國庫 1/20 ≈ 45 萬金！）
            bool captureCharge = CaptureFlagshipMode && kiteSnipe && wipeEscort == null && trueEnemyFlag != null
                && enemies.Count == 1
                && trueEnemyFlag.ShipTypeId is < 34 or > 37
                && HullRatio(me) >= 0.55
                && me.SailorCount >= Math.Max(110, (int)(trueEnemyFlag.SailorCount * 0.65));
            if (captureCharge)
            {
                board = true;
                if (!_captureLogged && _log.Count < 20000)
                {
                    _captureLogged = true;
                    _log.Add($"[海戰] 第 {_bs.ElapsedDays} 天 敵僚艦清光，旗艦改衝鋒接舷俘獲敵旗艦！（我水手 {me.SailorCount} vs 敵 {trueEnemyFlag!.SailorCount}）");
                }
            }
            BattleShipView target = captureCharge
                ? trueEnemyFlag!
                : board
                    ? enemyFlag
                    : kiteSnipe
                        ? wipeEscort ?? trueEnemyFlag!
                        : enemies.OrderBy(e => PassMap.PixelDistance(mx, my2, (int)e.FineX, (int)e.FineY)).First();
            int toward = sail.DirectionTo(mx, my2, (int)target.FineX, (int)target.FineY);
            bool escortFar = false;
            // Phase 4.0 僚艦階段：敵方各艦隊旗艦都不在了（Core 的邊界脫離只看旗艦，這時只能把敵船打光才會結束）——
            // 追最近的敵船，離它 > 60 像素就沿 A* 路徑接近（目標常貼著海岸，3.9 的 ±96° 選向會越漂越遠，v7 華梅種子 3 追了 4,000 步餓死）。
            if (!Phase40Flags.NoEscortFight && !enemyFlagAlive)
            {
                target = enemies.OrderBy(e => PassMap.PixelDistance(mx, my2, (int)e.FineX, (int)e.FineY)).First();
                double td = PassMap.PixelDistance(mx, my2, (int)target.FineX, (int)target.FineY);
                if (td > 60 && EscortPathHeading(sail, mx, my2, (int)target.FineX, (int)target.FineY) is int ph)
                {
                    toward = ph;
                    escortFar = true;
                    _bs.P40.Add("battle.escortpath");
                }
                else toward = sail.DirectionTo(mx, my2, (int)target.FineX, (int)target.FineY);
                board = false;
            }
            if (escortFar)
            {
                heading = toward;
            }
            else if (StationFight && !PureRapidKite && kiteSnipe && wipeEscort == null && !captureCharge
                     && StationHeading(sail, w, me, mine, trueEnemyFlag!, enemies, out PlayerAction? anchorAct) is int sth)
            {
                if (anchorAct != null) return anchorAct;
                heading = sth;
                if (_engageStill >= 6 && UnstickBattleHeading(sail, mx, my2, _engageStill) is int unh3) heading = unh3;
                GunOrbitSteps++;
            }
            else if ((V2 && !WipeKite) || _ghostFight)
            {
                heading = V2Heading(sail, w, me, mine, enemies, target); // ghost: orbit 40..range, never touch (a touch teleports it and can end the fight)
                if (_engageStill >= 6 && UnstickBattleHeading(sail, mx, my2, _engageStill) is int unh2) heading = unh2;
                GunOrbitSteps++;
            }
            else if (board || (!kiteSnipe && HullRatio(target) < 0.25))
            {
                // 水手優勢（或目標快沉）：直接衝上去接舷／一騎討，一次拿下。和撤退同一套選向（考慮風、避開陸地），卡住就加偏轉。
                heading = FleeHeading(sail, mx, my2, (toward + _stuckBias) & 255);
            }
            else
            {
                // Phase 3.8：沒有水手優勢就不硬接舷——繞著目標保持砲擊距離（約 46 像素、舷側對準），讓全艦隊的砲一直開火。
                // Phase 4.0/4.1b：旗艦射程 98 而目標 < 90 → 繞 84 像素放風箏；若有別的敵艦衝到 68 像素內，改先拉離該威脅艦免得吃短砲或被接舷。
                int orbit = 46;
                BattleShipView? threat = null;
                if (WipeKite)
                {
                    // UW4BOT_WIPE_KITE (claude line, house removal): escorts carry the guns (captain gunnery ~350 -> #3 reaches ~81 px vs the
                    // enemy's 71): circle the nearest enemy escort just outside the enemy's reach and pull away from anything closer.
                    // phase 2 (agy CR6 S1B): once the enemy has <= 6 heavy gun rooms left, close to 42 px (shells scatter ~0.375 x range)
                    int heavyRooms = enemies.Where(e => CannonIdOf(e.ShipSlot) >= 3).Sum(e => GunRoomsOf(e.ShipSlot));
                    orbit = heavyRooms <= WipeCloseRooms ? 42 : WipeKiteOrbit;
                    int keep = orbit == 42 ? 32 : WipeKiteOrbit - 4;
                    threat = enemies.Where(e => PassMap.PixelDistance(mx, my2, (int)e.FineX, (int)e.FineY) < keep)
                        .OrderBy(e => PassMap.PixelDistance(mx, my2, (int)e.FineX, (int)e.FineY)).FirstOrDefault();
                }
                else if (!Phase40Flags.NoKite && CannonRange(me.ShipSlot) >= 98 && (kiteSnipe || CannonRange(target.ShipSlot) < 90))
                {
                    orbit = kiteSnipe
                        ? (PureRapidKite && enemies.Count == 1 && HullRatio(target) < 0.25 ? Math.Min(KiteOrbitDist, 62) : KiteOrbitDist)
                        : 80;
                    _bs.P40.Add("kite.steps");
                    if (kiteSnipe)
                        threat = enemies.Where(e => PassMap.PixelDistance(mx, my2, (int)e.FineX, (int)e.FineY) < KiteThreatDist)
                            .OrderBy(e => PassMap.PixelDistance(mx, my2, (int)e.FineX, (int)e.FineY)).FirstOrDefault();
                }
                heading = threat != null
                    ? FleeHeading(sail, mx, my2, sail.DirectionTo((int)threat.FineX, (int)threat.FineY, mx, my2))
                    : OrbitHeading(sail, mx, my2, (int)target.FineX, (int)target.FineY, orbit);
                // Phase 4.3（常駐安全）：無論走 threat 拉距或 OrbitHeading，只要迎戰連續 ≥6 步原地不動就拉往外海可走且有風的航向，
                // 超過 12 步仍不動則輪換候選方向，根治 threat 分支走 FleeHeading 撞細座標海岸卡死 120 步之問題。
                if (_engageStill >= 6 && UnstickBattleHeading(sail, mx, my2, _engageStill) is int unh) heading = unh;
                GunOrbitSteps++;
            }
        }
        else
        {
            _fleeSteps++;
            heading = LockedFleeHeading(sail, mx, my2, ex, ey, retreatThreats);
        }

        // NAVAL_FIX anchors only in StationHeading: any other branch weighs anchor first
        if ((w.PlayerFleetNavControlFlags & 2) != 0) return new ToggleAnchor(false);
        // 調帆（海戰中也照風向；最多連調 8 次）
        if (_trims < 8)
        {
            int best = _nav.BestSailAngle(me.Heading, mx, my2);
            int diff = SeaNavigator.SignedAngle(best - w.PlayerFleetSailAngle);
            if (Math.Abs(diff) >= 4)
            {
                _trims++;
                return new TurnSail(diff > 0 ? 4 : -4);
            }
        }
        _trims = 0;
        // Phase 3.9（實驗，預設關閉；UW4BOT_BATTLECOLLIDE=1 開）：海戰中玩家船撞岸就原地不動（NavalBattleRules.StepMobileForward 對玩家不自動偏轉）——
        // 伍丁種子 1 撤退時貼著北海岸 80 步不動、被打沉。送出前用 Core 的 IsBlocked 預檢前方 3～12 像素，撞岸就改最接近的不撞航向。
        // 拉斐爾 16 種子消融：開啟 證 10／必經 239（1 局海戰戰敗）、關閉 證 12／必經 249——改向常把撤退航向轉回敵艦方向，淨效果為負，所以預設關閉。
        if (!Phase39Flags.P39Off && BattleCollide)
        {
            int safe = SafeHeading(sail, mx, my2, heading);
            if (safe != heading)
            {
                BattleCollisionSteers++;
                heading = safe;
            }
        }
        // Phase 4.1c/4.2b：只在「靠岸原地卡住（_stillNow）且目標航向本身會撞岸」時省略 Heading 讓 Core 自動偏轉；
        // 若目標航向（例如背敵撤退 48）本身像素開闊（BattleClear），必須繼續送出 Heading 把船頭轉離岸邊（修麗璐種子 1 卡死 (22901,6086) 400 步戰敗）。
        if (!Phase41Flags.NoFleeFix && _fight != true && _stillNow && heading == _lastSentHeading
            && (Phase42Flags.NoEscape42 || !BattleClear(sail, mx, my2, heading, w, me))
            && Math.Abs(SeaNavigator.SignedAngle(_curHeading - heading)) <= 32)
        {
            _bs.P41.Add("flee.heldheading");
            return new SailStep(1);
        }
        _lastSentHeading = heading;
        _lastSentStep = _battleSteps;
        return new SailStep(1, Heading: heading);
    }

    private int _lastSentHeading = -1;
    private int _stallSteps;
    private int _lastSentStep;
    private int _microSince = -99;

    private bool V2 => SpeedrunFlags.NavalV2 && PureRapidKite;

    /// <summary>UW4SR_EARLY_FIX, non-pure kite (P0-P7): no stalemate retreat while we are winning big (2x the power left, our
    /// flagship hull 60%+, the enemy flagship already down to 75% or less, fatigue under 40), for up to twice the stalemate steps.
    /// s31/s11 Saeki: 4 of 5 enemy ships sunk, lone flagship at 78/110 -> retreat at 1,200 steps, then a Macau refit and a new
    /// chase (d224-268). Without the hull and fatigue terms a 467-hull ship we could not dent held s11 for 2,400 steps and the
    /// fleet ran out of fatigue on the next leg.</summary>
    public bool EarlyBattle { get; set; }

    /// <summary>NAVAL_FIX (set by the runner for P2, Saeki): shoot a still heavy-gun stack from anchor (StationHeading).</summary>
    public bool StationFight { get; set; }

    private double Engage => PureRapidKite ? SpeedrunFlags.P8Engage : 1.8;
    // UW4BOT_MYPOWER_X (claude line): scale our power estimate (it ignores crew skill; trained crews are far stronger than durability+sailors suggest).
    private static readonly double MyPowerX = double.TryParse(Environment.GetEnvironmentVariable("UW4BOT_MYPOWER_X"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mx) ? mx : 1.0;

    /// <summary>Core effective cannon range (NavalBattleRules.cs CanFireAndComputeCannonShot): gunner ability <=100 -> base-12, <=300 -> +ab/75, else +ab/30.</summary>
    private static int EffRange(int baseRange, int ab) => ab <= 100 ? baseRange - 12 : ab <= 300 ? baseRange + ab / 75 : baseRange + ab / 30;

    /// <summary>Our flagship's range: its cannon with the first gun-room gunner (GetRoleStat(9,6,0), the slot-0 gunner in Core).</summary>
    private int MyRange(World w)
    {
        byte flag = _bs.PlayerFleet.ShipInstanceIds[0];
        return EffRange(CannonRange(flag), _bs.Queries.For(w).Ability.GetRoleStat(9, 6, 0));
    }

    /// <summary>Effective range of an enemy's heavy gun (power >= 3: #2/#3/#4/#5; its fleet commander is the gunner), 0 for #1
    /// (power 2, range 99-100: can't be outranged, ~10 per hit).</summary>
    private int GunRange(World w, BattleShipView e)
    {
        int cid = CannonIdOf(e.ShipSlot);
        var spec = _bs.Data.Texts.Battle.CannonSpecs.FirstOrDefault(c => c.CannonId == cid);
        if (spec == null || spec.BasePower < 3) return 0;
        int cmd = e.FleetId < w.Fleets.Length ? w.Fleets[e.FleetId].CommanderPersonId : Uw4Constants.NO_PERSON;
        int ab = cmd < w.Persons.Length ? _bs.Queries.For(w).Ability.GetPersonStat(cmd, 6, 24, 0) : 0;
        return EffRange(spec.BaseRange, ab);
    }

    /// <summary>NAVAL_V2 distance to keep from an enemy ship. Everyone: 40 (contact/boarding starts at ~16px, Loop.cs:631).
    /// The target (enemy flagship): 58, just outside where a #3 ship stops chasing bow-on and starts circling broadside
    /// (0.8 x base range = 56, NpcAi.cs:243-255). Other heavy guns: their range - 8 (shells at the edge scatter +-27px).</summary>
    private int DangerRadius(World w, BattleShipView e, BattleShipView target)
    {
        int g = GunRange(w, e);
        if (e == target && ((e.BattleFlags & 1) != 0 || HullRatio(e) < 0.25)) return 40;
        return g == 0 ? 40 : e == target ? Math.Max(40, g * 4 / 5) : Math.Max(40, g - 8);
    }

    /// <summary>NAVAL_V2 kite: if any enemy is inside its danger radius of any of our ships, open the range: 92 (of 256) off the line
    /// to it when the wind allows (it stays on our broadside, we stay on its bow: an approaching ship can't broadside), else straight away;
    /// otherwise orbit the target just outside its danger radius and inside our range (tangent = broadside on).</summary>
    private int V2Heading(SailingRules sail, World w, BattleShipView me, List<BattleShipView> mine, List<BattleShipView> enemies, BattleShipView target)
    {
        int mx = (int)me.FineX, my = (int)me.FineY;
        BattleShipView? threat = null;
        double worst = 0;
        foreach (BattleShipView e in enemies)
        {
            int r = DangerRadius(w, e, target);
            foreach (BattleShipView s in mine)
            {
                // Distance only. Ignoring heavy guns that chase bow-on (they can't broadside) let them close on the trailing
                // escort: 4 seeds went 0 sunk / 2 captured -> 1 sunk / 7 captured, so every gun range counts in every direction.
                double gap = PassMap.PixelDistance((int)s.FineX, (int)s.FineY, (int)e.FineX, (int)e.FineY) - r;
                if (gap < worst) { worst = gap; threat = e; }
            }
        }
        if (threat == null)
        {
            // commit to the flagship kill: orbit at the edge of its heavy gun (scatter there is +-27px, mostly a miss) and well
            // inside ours (the round-1 orbit at range+13 hit a chasing flagship so rarely that 12-18 battles a run hit the stalemate)
            // a panicked (hull < 1/4) target runs from us, and past 192px it escapes with no victory (Retreat.cs:29-87): close in
            int tg = GunRange(w, target);
            int orbit = (target.BattleFlags & 1) != 0 || HullRatio(target) < 0.25 ? 48
                : tg > 0 ? Math.Min(tg - 2, MyRange(w) - 4) : MyRange(w) - 10;
            return OrbitHeading(sail, mx, my, (int)target.FineX, (int)target.FineY, orbit, band: 3);
        }
        _bs.P41.Add("battle.v2evade");
        // Hold an evade heading 6 steps (18 frames): re-picking every step between flee and broadside kept the ship turning in
        // place (s6 d5868: started 38px off, closed to 10px in 80 steps, 2 escorts boarded).
        if (_battleSteps < _evadeUntil) return _evadeHeading;
        _evadeUntil = _battleSteps + 6;
        return _evadeHeading = EvadeHeading(sail, w, me, threat, worst);
    }

    private int _evadeHeading, _evadeUntil;

    private readonly Queue<(int X, int Y)> _targetTrack = new();
    private (int X, int Y)? _station;
    private (int X, int Y) _stationFor;

    /// <summary>NAVAL_FIX: a still enemy flagship (moved at most ~6px in the last 30 steps). A fleet docked at a pier barely moves
    /// in battle and its escorts follow its trail, so all five ships sit on one pixel (s31 Saeki at Manila: (33416,8392) +-20px
    /// for 390 steps). Our 84px orbit around that spot ran wide (ring 68-190px, half of it over land) until the enemy flagship
    /// was 192px off on one axis: Core then ends the battle as our retreat (NavalBattleRules.Retreat.cs CheckBoundary, Side 2
    /// flagship out and not panicked -> Retreat).</summary>
    private bool TargetStill(int tx, int ty)
    {
        _targetTrack.Enqueue((tx, ty));
        if (_targetTrack.Count > 30) _targetTrack.Dequeue();
        (int ox, int oy) = _targetTrack.Peek();
        return PassMap.PixelDistance(tx, ty, ox, oy) <= 2 + _targetTrack.Count * 0.15;
    }

    /// <summary>NAVAL_FIX: shoot a still enemy stack from anchor, just outside its heavy guns and inside ours. Saeki's #4/#2 reach
    /// 71px (base 70 + gunner 126/75), our rapid-fire 86-99px; a #1 (98px) hits for only ~4. Anchored (ToggleAnchor; Core's
    /// BattleManualTick skips the move) the fleet can't drift out to the 192px boundary. Shell scatter is +-0.375 x distance per
    /// axis (NavalBattleRules.EmitShell), so at 77px about 1 shell in 9 lands on the stack. Weigh anchor when an enemy comes
    /// within its heavy-gun range of one of our ships, the target leaves our flagship's broadside arc or it drifts off; otherwise
    /// sail to a station on that circle (A* when far, OrbitHeading on the circle). Null = not this case (old tactics).</summary>
    private int? StationHeading(SailingRules sail, World w, BattleShipView me, List<BattleShipView> mine, BattleShipView t,
        List<BattleShipView> enemies, out PlayerAction? act)
    {
        act = null;
        int mx = (int)me.FineX, my = (int)me.FineY, tx = (int)t.FineX, ty = (int)t.FineY;
        bool anchored = (w.PlayerFleetNavControlFlags & 2) != 0;
        int safe = enemies.Max(e => GunRange(w, e));
        int r = SpeedrunFlags.NavalStation > 0 ? SpeedrunFlags.NavalStation : safe + 6;
        // only a heavy-gun stack we outrange (no heavy gun: the old orbit is safe; anchoring at 38px off a 500-hull hulk let it touch us)
        if (!TargetStill(tx, ty) || safe < 40 || r > MyRange(w) - 4)
        {
            _station = null;
            if (anchored) act = new ToggleAnchor(false);
            return anchored ? 0 : null;
        }
        double gap = mine.Min(s => enemies.Min(e => PassMap.PixelDistance((int)s.FineX, (int)s.FineY, (int)e.FineX, (int)e.FineY)));
        double d = PassMap.PixelDistance(mx, my, tx, ty);
        int rel = (sail.DirectionTo(mx, my, tx, ty) - me.Heading) & 255;
        bool Broad(int m) => rel >= 32 + m && rel <= 96 - m || rel >= 160 + m && rel <= 224 - m;
        if (anchored)
        {
            act = gap < safe + 1 || d > r + 14 || !Broad(2) ? new ToggleAnchor(false) : new SailStep(1);
            return 0;
        }
        if (gap >= safe + 2 && d <= r + 8 && Broad(8))
        {
            if (_log.Count < 20000) _log.Add($"[海戰] NAVAL_FIX 第 {_battleSteps} 步 下錨：距敵旗艦 {d:F0}、舷側角 {rel}、最近敵我距 {gap:F0}（敵重砲射程 {safe}）");
            act = new ToggleAnchor(true);
            return 0;
        }
        // boarding contact starts at about 16px (ShipsInContact): step off anything closer than 30 (the battle opens at 16-47px)
        BattleShipView? close = enemies.MinBy(e => PassMap.PixelDistance(mx, my, (int)e.FineX, (int)e.FineY));
        if (close != null && PassMap.PixelDistance(mx, my, (int)close.FineX, (int)close.FineY) < 30)
            return FleeHeading(sail, mx, my, sail.DirectionTo((int)close.FineX, (int)close.FineY, mx, my));
        int h;
        if (Math.Abs(d - r) <= 20) h = OrbitHeading(sail, mx, my, tx, ty, r, band: 4);
        else
        {
            if (_station == null || PassMap.PixelDistance(tx, ty, _stationFor.X, _stationFor.Y) > 10)
            {
                _station = PickStation(sail, mx, my, tx, ty, r);
                _stationFor = (tx, ty);
                if (_log.Count < 20000) _log.Add($"[海戰] NAVAL_FIX 敵旗艦停在 ({tx},{ty}) → 站位 {(_station is { } s ? $"({s.X},{s.Y})" : "找不到")}（距 {r}）");
            }
            if (_station is not { } st) return null;
            h = PatrolHeading(sail, mx, my, tx, ty, st.X, st.Y, r - 6, r + 8);
        }
        // never sail into their guns: a heading whose point 24px ahead is inside r - 20 of an enemy turns straight away from it
        int ax = mx + sail.Dir(h) * 24 / 256, ay = my - sail.Dir((h + 64) & 255) * 24 / 256;
        if (enemies.FirstOrDefault(e => PassMap.PixelDistance(ax, ay, (int)e.FineX, (int)e.FineY) < r - 20) is { } near)
            h = FleeHeading(sail, mx, my, sail.DirectionTo((int)near.FineX, (int)near.FineY, mx, my));
        return h;
    }

    /// <summary>Station: the open-water spot r px from the target (32 bearings) with room to patrol around it, nearest to us.</summary>
    private static (int X, int Y)? PickStation(SailingRules sail, int mx, int my, int tx, int ty, int r)
    {
        PassMap map = PassMap.Shared(sail);
        (int X, int Y)? best = null;
        double bestS = double.MinValue;
        for (int k = 0; k < 32; k++)
        {
            int h = k * 8;
            int px = tx + sail.Dir(h) * r / 256, py = ty - sail.Dir((h + 64) & 255) * r / 256;
            int open = 0;
            for (int a = 0; a < 8; a++)
            {
                int ah = a * 32;
                if (map.LineClear((px, py), (px + sail.Dir(ah) * 24 / 256, py - sail.Dir((ah + 64) & 255) * 24 / 256))) open++;
            }
            if (open < 6) continue;
            double s = open - PassMap.PixelDistance(mx, my, px, py) / 40.0;
            if (s > bestS)
            {
                bestS = s;
                best = (px, py);
            }
        }
        return best;
    }

    private int EvadeHeading(SailingRules sail, World w, BattleShipView me, BattleShipView threat, double worst)
    {
        int mx = (int)me.FineX, my = (int)me.FineY;
        int toT = sail.DirectionTo(mx, my, (int)threat.FineX, (int)threat.FineY);
        int away = (toT + 128) & 255;
        // Broadside evade while it still opens the range at 30%+ of the best flee heading's speed; straight away when it doesn't
        // (an upwind evade let s14 d3571 sit still while the flagship closed from 83 to 9px and boarded) or when 15px+ inside.
        // Always fleeing straight never shoots: s14 went 30 -> 4 wins, P8 1,850 -> 4,500+ days (stalemate retreats).
        double Opening(int h) => _nav.EstimateSpeed(h, mx, my) * Math.Cos(SeaNavigator.SignedAngle(h - away) * Math.PI / 128);
        int flee = FleeHeading(sail, mx, my, away);
        // Tried: turn broadside whenever fleeing opens the range at under half our best speed (s11 d3663 crawled away 27-36px
        // from the enemy flagship for 240 steps without shooting it). Worse: 2 seeds went 33-43 -> 93-106 battles, contact
        // frames 127-190 -> 377-452, 4 sunk + 9 captured. Staying close to shoot back invites boarding.
        if (worst < -15) return flee;
        double fleeV = Opening(flee);
        PassMap map = PassMap.Shared(sail);
        foreach (int side in new[] { _orbitSide, -_orbitSide })
        {
            int h = (toT + side * 92) & 255;
            int tx = mx + sail.Dir(h) * 40 / 256, ty = my - sail.Dir((h + 64) & 255) * 40 / 256;
            if (Opening(h) >= fleeV * 0.3 && map.LineClear((mx, my), (tx, ty)) && BattleClear(sail, mx, my, h, w, me)) { _orbitSide = side; return h; }
        }
        return flee;
    }

    private static readonly bool WipeKite = Environment.GetEnvironmentVariable("UW4BOT_WIPE_KITE") == "1";
    private static readonly int WipeCloseRooms = int.TryParse(Environment.GetEnvironmentVariable("UW4BOT_WIPE_CLOSE_ROOMS"), out int wc) ? wc : 6;
    private static readonly int WipeKiteOrbit = int.TryParse(Environment.GetEnvironmentVariable("UW4BOT_WIPE_ORBIT"), out int wo) ? wo : 77;
    private static readonly bool ForceFight = Environment.GetEnvironmentVariable("UW4BOT_FORCE_FIGHT") == "1";
    private static readonly bool BattleCollide = Environment.GetEnvironmentVariable("UW4BOT_BATTLECOLLIDE") == "1";

    private bool DangerousLongRange(int shipSlot)
    {
        int cid = CannonIdOf(shipSlot);
        return cid >= 0 && _nav.War.IsDangerousLongRange(cid);
    }

    private int CannonIdOf(int shipSlot)
    {
        if (shipSlot is >= 0 and < 100 && shipSlot < _bs.World.Ships.Length) return _bs.World.Ships[shipSlot].CannonId;
        if (shipSlot >= 100 && shipSlot - 100 < _bs.Data.Texts.Battle.NpcShips.Count) return _bs.Data.Texts.Battle.NpcShips[shipSlot - 100].CannonId;
        return -1;
    }

    private int GunRoomsOf(int shipSlot)
    {
        if (shipSlot is >= 0 and < 100 && shipSlot < _bs.World.Ships.Length) return _bs.World.Ships[shipSlot].RoomTypes.Count(r => r == 8);
        if (shipSlot >= 100 && shipSlot - 100 < _bs.Data.Texts.Battle.NpcShips.Count) return _bs.Data.Texts.Battle.NpcShips[shipSlot - 100].RoomTypes.Count(r => r == 8);
        return 0;
    }

    /// <summary>船的大砲基本射程（battle_tables cannon_specs：曲射 #1、連射 #5 是 98，其他 70）；真船看 Ships、電腦範本看 NpcShips。</summary>
    private int CannonRange(int shipSlot)
    {
        try
        {
            int cannon = shipSlot is >= 0 and < 100 && shipSlot < _bs.World.Ships.Length ? _bs.World.Ships[shipSlot].CannonId
                : shipSlot >= 100 && shipSlot - 100 < _bs.Data.Texts.Battle.NpcShips.Count ? _bs.Data.Texts.Battle.NpcShips[shipSlot - 100].CannonId : -1;
            foreach (var c in _bs.Data.Texts.Battle.CannonSpecs) if (c.CannonId == cannon) return c.BaseRange;
        }
        catch { }
        return 70;
    }

    /// <summary>Phase 3.9：海戰中為了不撞岸改過航向的步數（報告用）。</summary>
    public int BattleCollisionSteers { get; private set; }

    private static bool BattleClear(SailingRules sail, int x, int y, int h, World? w = null, BattleShipView? me = null)
    {
        int fx = sail.Dir(h), fy = -sail.Dir((h + 64) & 255);
        // Phase 4.2c：優先用船體真實細座標（FinePosX／FinePosY）測 1、2、3、6、9、12 像素，與 Core StepMobileForward 逐像素一致，
        // 修伍丁種子 8 在 (21471,6334) 貼岸 1 像素處被 d=3..12 漏檢、原地卡 400 步戰敗。
        int baseX = w != null && me != null && me.MobileSlot >= 0 && me.MobileSlot < w.MobileShips.Length
            ? w.MobileShips[me.MobileSlot].FinePosX : x * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2;
        int baseY = w != null && me != null && me.MobileSlot >= 0 && me.MobileSlot < w.MobileShips.Length
            ? w.MobileShips[me.MobileSlot].FinePosY : y * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2;
        int worldW = Uw4Constants.WORLD_PIXEL_WIDTH * Uw4Constants.FINE_SCALE;
        int worldH = Uw4Constants.WORLD_PIXEL_HEIGHT * Uw4Constants.FINE_SCALE - 1;
        ReadOnlySpan<int> dists = Phase42Flags.NoEscape42 ? new[] { 3, 6, 9, 12 } : new[] { 1, 2, 3, 6, 9, 12 };
        foreach (int d in dists)
        {
            int nx = baseX + fx * d * Uw4Constants.FINE_SCALE / 256;
            int ny = Math.Clamp(baseY + fy * d * Uw4Constants.FINE_SCALE / 256, 0, worldH);
            if (nx >= worldW) nx -= worldW;
            else if (nx < 0) nx += worldW;
            if (sail.IsBlocked(nx, ny)) return false;
        }
        return true;
    }

    private static bool Step1Clear(SailingRules sail, World w, BattleShipView me, int h)
    {
        if (me.MobileSlot < 0 || me.MobileSlot >= w.MobileShips.Length) return true;
        int fx = sail.Dir(h), fy = -sail.Dir((h + 64) & 255);
        int baseX = w.MobileShips[me.MobileSlot].FinePosX, baseY = w.MobileShips[me.MobileSlot].FinePosY;
        int worldW = Uw4Constants.WORLD_PIXEL_WIDTH * Uw4Constants.FINE_SCALE;
        int worldH = Uw4Constants.WORLD_PIXEL_HEIGHT * Uw4Constants.FINE_SCALE - 1;
        foreach (int d in new[] { 1, 2 })
        {
            int nx = baseX + fx * d * Uw4Constants.FINE_SCALE / 256;
            int ny = Math.Clamp(baseY + fy * d * Uw4Constants.FINE_SCALE / 256, 0, worldH);
            if (nx >= worldW) nx -= worldW;
            else if (nx < 0) nx += worldW;
            if (sail.IsBlocked(nx, ny)) return false;
        }
        return true;
    }

    private static int SafeHeading(SailingRules sail, int x, int y, int h)
    {
        if (BattleClear(sail, x, y, h)) return h;
        for (int off = 8; off <= 112; off += 8)
            foreach (int sign in new[] { 1, -1 })
            {
                int h2 = (h + sign * off) & 255;
                if (BattleClear(sail, x, y, h2)) return h2;
            }
        return h;
    }

    private int _lastX = int.MinValue, _lastY;
    private int _still;
    private int _stuckBias;
    private int _fleeSteps;
    private bool _gaveUpFleeing;
    private bool _boardFlag;

    /// <summary>位置幾乎沒變 8 步以上＝卡住，換偏轉角。</summary>
    private void TrackProgress(int x, int y, double sep)
    {
        if (_lastX != int.MinValue && PassMap.PixelDistance(x, y, _lastX, _lastY) < 1) _still++;
        else _still = 0;
        _lastX = x;
        _lastY = y;
        if (_still >= 8)
        {
            _still = 0;
            _stuckBias = (_stuckBias + 48) & 255;
            Stuck++;
        }
    }

    public int Stuck { get; private set; }

    // ───────────────────────── Phase 3.8：攻港戰與砲擊繞射 ─────────────────────────

    private bool _siegeLogged;
    private bool _siegeRetreat;
    private int _siegeStartSailors;
    private double _siegeStartPower;
    private (int X, int Y)? _siegeSpot;
    private int _patrolSide = 1;
    private int _patrolPick = 1;
    private List<(int X, int Y)>? _patrolPath;
    private int _patrolPathStep;
    private int _patrolWp;
    private int _orbitSide = 1;
    private int _orbitStill;

    /// <summary>
    /// 攻港射擊點：港口中心（MapX＋24／16）34～50 像素內、可航行（PassMap 等級 ≥ 1）、周圍 3×3 海格多、從港口入口（SeaEntry）A* 走得到的格，
    /// 越靠近入口越好。船砲射程 70（砲手弱 −12＝58）、最近 30 像素不能開砲（Core FireShipGunAt），所以要先開到這裡才發起攻港戰——
    /// Phase 3.8 第一版在長崎西南 91 像素外（陸地擋著、射程外）就開戰，打了 3000 步城防一點沒掉。找不到回 null。
    /// </summary>
    public static (int X, int Y)? FiringSpot(PassMap map, World w, int town)
    {
        if (town < 0 || town >= w.TownStatics.Length) return null;
        TownStatic st = w.TownStatics[town];
        int hh = st.IsMajorPort ? 24 : 16;
        int cx = st.MapX + hh, cy = st.MapY + hh;
        int ctx = (cx + Uw4Constants.WORLD_PIXEL_WIDTH) / PassMap.Tile, cty = cy / PassMap.Tile;
        (int X, int Y)? best = null;
        double bestScore = double.MinValue;
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                int tx = ctx + dx, ty = cty + dy;
                int lv = map.Level(tx, ty);
                if (lv < 1) continue;
                int px = PassMap.Wrap(tx) * PassMap.Tile + PassMap.Tile / 2, py = ty * PassMap.Tile + PassMap.Tile / 2;
                double d = PassMap.PixelDistance(px, py, cx, cy);
                if (d < 34 || d > 50) continue;
                int sea = 0;
                for (int ey = -1; ey <= 1; ey++)
                    for (int ex = -1; ex <= 1; ex++)
                        if (map.Level(tx + ex, ty + ey) >= 1) sea++;
                if (sea < 5) continue;
                double score = sea * 3 + lv * 4 - PassMap.PixelDistance(px, py, st.SeaEntryX, st.SeaEntryY) / 12.0;
                if (score <= bestScore) continue;
                if (PassMap.PixelDistance(px, py, st.SeaEntryX, st.SeaEntryY) > 20 && map.FindPath(st.SeaEntryX, st.SeaEntryY, px, py, 20000) == null) continue;
                bestScore = score;
                best = (px, py);
            }
        }
        return best;
    }

    /// <summary>海戰中用砲擊繞射（不接舷）的步數（報告用）。</summary>
    public int GunOrbitSteps { get; private set; }

    /// <summary>攻港戰撤退次數（旗艦耐久 &lt; 45%、水手 &lt; 30%、守軍太強、或 3000 步還沒開城）。</summary>
    public int SiegeRetreats { get; private set; }

    /// <summary>
    /// 攻港戰（NavalBattleRules.Siege）：Core 讓我方每艘船「先試打港口」（射程內、舷側對準港口中心就開火），港口砲台（射程 98）還擊，
    /// 城防武裝度跌破門檻擲骰開城。所以旗艦繞著港口中心（MapX＋24／16）保持約 44 像素、舷側朝港；
    /// 旗艦耐久 &lt; 45%、水手 &lt; 三成、守軍戰力 × 1.35 &gt; 我方、或打了 3000 步還沒開城 → 背離港口全速撤退（任一軸離港 ≥ 192 像素＝脫離戰線）。
    /// </summary>
    private PlayerAction SiegeAction(World w, BattleShipView me, List<BattleShipView> mine, List<BattleShipView> enemies)
    {
        int town = w.UnderFireTownId;
        TownStatic st = w.TownStatics[town];
        int hh = st.IsMajorPort ? 24 : 16;
        int cx = st.MapX + hh, cy = st.MapY + hh;
        int mx = (int)me.FineX, my = (int)me.FineY;
        _curHeading = me.Heading;
        _stillNow = _lastX != int.MinValue && PassMap.PixelDistance(mx, my, _lastX, _lastY) < 1;
        TrackProgress(mx, my, 0);
        SailingRules sail = _bs.Queries.For(w).Sailing;
        double myP = Power(mine), enP = Power(enemies);
        if (!_siegeLogged)
        {
            _siegeLogged = true;
            _fight = true;
            Engaged++;
            if (_log.Count < 20000) _log.Add($"[攻港] 第 {_bs.ElapsedDays} 天 開始攻打 {_bs.TownName(town)}：城防武裝 {w.Towns[town].MilitaryDev}（開城門檻 {w.TownAttackInitialMilitaryDev}）、守軍 {enemies.Count} 艘（戰力 {enP:F0}）vs 我方 {myP:F0}");
        }
        // 水手看「開戰時的人數」掉了多少（精簡水手的旗艦本來就只有容量的三成上下；第一版拿容量比，攻港第 1 步就撤退）。
        if (_siegeStartSailors <= 0) _siegeStartSailors = Math.Max(1, me.SailorCount);
        if (_siegeStartPower <= 0) _siegeStartPower = Math.Max(1, myP);
        // 全艦戰力掉到開戰時的 55% 以下、艦隊疲勞 >= 82 或剩餘水糧 < 4 天也撤（防止攻城 33 天餓死僚艦剩 1/1/1 水手）。
        bool siegeStarve = _bs.PlayerFleet.Fatigue >= 82 || _nav.SailableDays() < 4;
        bool crewLow = me.SailorCount < _siegeStartSailors * 0.5 || myP < _siegeStartPower * 0.55 || siegeStarve;
        // a port that opened fire on us (we never ask for a siege in the speedrun) with more guns than our fleet: leave at once
        bool outgunned = w.Towns[town].MilitaryDev > myP * 1.2;
        if (!_siegeRetreat && (HullRatio(me) < 0.45 || crewLow || outgunned || (enemies.Count > 0 && enP * 1.35 > myP) || _battleSteps > 3000))
        {
            _siegeRetreat = true;
            _fight = false;
            SiegeRetreats++;
            if (_log.Count < 20000) _log.Add($"[攻港] 第 {_bs.ElapsedDays} 天 撤退：旗艦耐久 {me.Durability}/{me.MaxDurability}、水手 {me.SailorCount}、守軍戰力 {enP:F0} vs 我方 {myP:F0}、已打 {_battleSteps} 步（城防 {w.Towns[town].MilitaryDev}）");
        }
        if (_battleSteps % 60 == 1 && _log.Count < 20000)
            _log.Add($"[攻港細節] 步 {_battleSteps} 我({mx},{my}) 距港 {PassMap.PixelDistance(mx, my, cx, cy):F0} 耐久 {me.Durability}/{me.MaxDurability} 水手 {me.SailorCount}｜城防 {w.Towns[town].MilitaryDev}／門檻 {w.TownAttackInitialMilitaryDev}｜守軍 {enemies.Count} 艘");
        if (_siegeSpot == null) _siegeSpot = FiringSpot(PassMap.Shared(sail), w, town) ?? (st.SeaEntryX, st.SeaEntryY);
        int heading = _siegeRetreat
            ? LockedFleeHeading(sail, mx, my, cx, cy, enemies)
            : PatrolHeading(sail, mx, my, cx, cy, _siegeSpot.Value.X, _siegeSpot.Value.Y);
        if (_trims < 8)
        {
            int best = _nav.BestSailAngle(me.Heading, mx, my);
            int diff = SeaNavigator.SignedAngle(best - w.PlayerFleetSailAngle);
            if (Math.Abs(diff) >= 4)
            {
                _trims++;
                return new TurnSail(diff > 0 ? 4 : -4);
            }
        }
        _trims = 0;
        return new SailStep(1, Heading: heading);
    }

    /// <summary>
    /// 攻港巡航（Phase 3.8 第二版）：離射擊點 &gt; 36 像素（被風或轉向帶開）就沿 A* 路徑開回射擊點；
    /// 在射擊點附近時，從「舷側對得到港口」的航向（與港口方位夾 ±36..±96）裡挑：估計船速高、不把船帶離射擊點、前方 30 像素不撞陸，
    /// 離港 &lt; 32 像素偏好拉開、&gt; 50 像素偏好靠近。第一版固定 ±64 來回，逆風那一舷走不動、被風推出 192 像素邊界判撤退。
    /// </summary>
    private int PatrolHeading(SailingRules sail, int x, int y, int cx, int cy, int sx, int sy, int near = 32, int far = 50)
    {
        PassMap map = PassMap.Shared(sail);
        double d = PassMap.PixelDistance(x, y, cx, cy);
        double ds = PassMap.PixelDistance(x, y, sx, sy);
        if (ds > 36)
        {
            if (_patrolPath == null || _battleSteps - _patrolPathStep > 120)
            {
                _patrolPath = map.FindPath(x, y, sx, sy, 60000);
                _patrolPathStep = _battleSteps;
                _patrolWp = 0;
            }
            (int X, int Y) wp = (sx, sy);
            if (_patrolPath is { Count: > 0 } path)
            {
                while (_patrolWp < path.Count - 1 && PassMap.PixelDistance(x, y, path[_patrolWp].X, path[_patrolWp].Y) < 14) _patrolWp++;
                wp = path[Math.Min(_patrolWp, path.Count - 1)];
            }
            return FleeHeading(sail, x, y, sail.DirectionTo(x, y, wp.X, wp.Y));
        }
        _patrolPath = null;
        int toC = sail.DirectionTo(x, y, cx, cy);
        double maxV = 1;
        for (int k = 0; k < 16; k++) maxV = Math.Max(maxV, _nav.EstimateSpeed(k * 16, x, y));
        double ax = 0, ay = 0;
        if (ds > 1)
        {
            ax = PassMap.WrapDx(x - sx) / ds;
            ay = (y - sy) / ds;
        }
        int best = -1;
        double bestS = double.MinValue;
        foreach (int off in new[] { 36, 48, 64, 80, 96 })
        {
            foreach (int sign in new[] { 1, -1 })
            {
                int h = (toC + sign * off) & 255;
                int tx = x + sail.Dir(h) * 30 / 256, ty = y - sail.Dir((h + 64) & 255) * 30 / 256;
                if (!map.LineClear((x, y), (tx, ty))) continue;
                double v = _nav.EstimateSpeed(h, x, y) / maxV;
                double hx = sail.Dir(h) / 256.0, hy = -sail.Dir((h + 64) & 255) / 256.0;
                double away = hx * ax + hy * ay;
                double sc = v - (ds > 12 ? away * ds / 18 : 0);
                if (d < near && off < 64) sc -= 0.6;
                if (d > far && off > 64) sc -= 0.6;
                if (sign == _patrolSide) sc += 0.08;
                if (sc > bestS)
                {
                    bestS = sc;
                    best = h;
                    _patrolPick = sign;
                }
            }
        }
        if (best < 0) return FleeHeading(sail, x, y, sail.DirectionTo(x, y, sx, sy));
        _patrolSide = _patrolPick;
        return best;
    }

    /// <summary>
    /// 繞著 (cx,cy) 保持 radius 像素、舷側對準它（Core 的射界：目標方位與船頭夾 32..96 或 160..224 才是舷側砲；FireShipGunAt）：
    /// 太遠用 ±36（斜著靠近、舷側仍對得到）、太近用 ±92（斜著拉開）、剛好 ±64（正橫）。前方 40 像素撞陸或這個方向幾乎沒風就換邊；
    /// 10 步沒動也換邊。
    /// </summary>
    private int OrbitHeading(SailingRules sail, int x, int y, int cx, int cy, int radius, int band = 12)
    {
        PassMap map = PassMap.Shared(sail);
        double d = PassMap.PixelDistance(x, y, cx, cy);
        int toC = sail.DirectionTo(x, y, cx, cy);
        int off = d > radius + band ? 36 : d < radius - band ? 92 : 64;
        if (_stillNow) _orbitStill++;
        else _orbitStill = 0;
        // Phase 4.2c：迎戰繞射貼岸卡住（≥6 步原地不動）在翻邊歸零前先往外海拉出，直到真的移動才恢復繞射（4.2b 在 >=10 就歸零導致只拉 2 步又撞回岸）。
        if (!Phase42Flags.NoEscape42 && _orbitStill >= 6)
        {
            BattleShipView? me0 = _bs.World.PlayerFleetId < _bs.World.Fleets.Length ? _curMe : null;
            int bestOpen = -1, bestDist = -1;
            for (int k = 0; k < 16; k++)
            {
                int h = (k * 16) & 255;
                if (!BattleClear(sail, x, y, h, _bs.World, me0)) continue;
                int ld = LandDistance(map, sail, x, y, h);
                if (ld > bestDist) { bestDist = ld; bestOpen = h; }
            }
            if (bestOpen < 0 && me0 != null)
            {
                for (int k = 0; k < 16; k++)
                {
                    int h = (k * 16) & 255;
                    if (!Step1Clear(sail, _bs.World, me0, h)) continue;
                    int ld = LandDistance(map, sail, x, y, h);
                    if (ld > bestDist) { bestDist = ld; bestOpen = h; }
                }
            }
            if (bestOpen >= 0) return bestOpen;
        }
        if (_orbitStill >= 10)
        {
            _orbitSide = -_orbitSide;
            _orbitStill = 0;
        }
        double maxV = 1;
        for (int k = 0; k < 16; k++) maxV = Math.Max(maxV, _nav.EstimateSpeed(k * 16, x, y));
        bool Clear(int h)
        {
            int tx = x + sail.Dir(h) * 40 / 256, ty = y - sail.Dir((h + 64) & 255) * 40 / 256;
            return map.LineClear((x, y), (tx, ty)) && (Phase42Flags.NoEscape42 || BattleClear(sail, x, y, h, _bs.World, _curMe));
        }
        foreach (int side in new[] { _orbitSide, -_orbitSide })
        {
            int h = (toC + side * off) & 255;
            if (Clear(h) && _nav.EstimateSpeed(h, x, y) >= maxV * 0.2)
            {
                _orbitSide = side;
                return h;
            }
        }
        foreach (int extra in new[] { 16, -16, 32, -32, 48, -48 })
        {
            int h = (toC + _orbitSide * off + extra) & 255;
            if (Clear(h)) return h;
        }
        return FleeHeading(sail, x, y, (toC + _orbitSide * off) & 255);
    }

    // ───────────────────────── Phase 3.7：撤退鎖定開闊逃逸航向 ─────────────────────────

    private int _lockHeading = -1;
    private int _lockSteps;
    private bool _forceRelock;
    private int _blockedSteps;
    private int _engageStill;
    private int _curHeading;
    private BattleShipView? _curMe;
    private bool _stillNow;

    /// <summary>Phase 4.3：迎戰原地不動時挑不撞細座標岸、有風且朝外海的脫困航向；持續不動時每 6 步輪換次佳方向。</summary>
    private int? UnstickBattleHeading(SailingRules sail, int x, int y, int still)
    {
        PassMap map = PassMap.Shared(sail);
        var cands = new List<(int H, double Score)>();
        for (int k = 0; k < 16; k++)
        {
            int h = (k * 16) & 255;
            if (!BattleClear(sail, x, y, h, _bs.World, _curMe)) continue;
            double v = _nav.EstimateSpeed(h, x, y);
            cands.Add((h, LandDistance(map, sail, x, y, h) * (v > 0 ? 1.0 + v / 400.0 : 0.2)));
        }
        if (cands.Count == 0 && _curMe != null)
        {
            for (int k = 0; k < 16; k++)
            {
                int h = (k * 16) & 255;
                if (!Step1Clear(sail, _bs.World, _curMe, h)) continue;
                double v = _nav.EstimateSpeed(h, x, y);
                cands.Add((h, LandDistance(map, sail, x, y, h) * (v > 0 ? 1.0 + v / 400.0 : 0.2)));
            }
        }
        if (cands.Count == 0) return null;
        cands.Sort((a, b) => b.Score.CompareTo(a.Score));
        int pick = still < 12 ? 0 : ((still - 6) / 6) % cands.Count;
        return cands[pick].H;
    }
    private readonly List<int> _blocked = new();

    /// <summary>撤退時重新選定逃逸航向的次數（報告用）。</summary>
    public int FleeLocks { get; private set; }

    /// <summary>航向 h 從 (x,y) 往前第一個陸地的距離（每 16 像素取樣，最多 320）。</summary>
    private static int LandDistance(PassMap map, SailingRules sail, int x, int y, int h)
    {
        for (int d = 16; d <= 320; d += 16)
        {
            int px = x + sail.Dir(h) * d / 256, py = y - sail.Dir((h + 64) & 255) * d / 256;
            if (map.LevelAtPixel(px + Uw4Constants.WORLD_PIXEL_WIDTH, py) == 0) return d - 16;
        }
        return 320;
    }

    /// <summary>
    /// 撤退航向（Phase 3.6 撤退每步重選，近岸時船頭 124→245→163→42 原地打轉被追上擊沉）：
    /// 評估 16 個方向——估計船速（照風與帆）× 背離敵旗艦程度 × 前方 250 像素開闊度²，朝任何敵艦的方向重罰——
    /// 選出最佳逃逸角後鎖定 25 個戰鬥步；鎖定期間只有正前方 60 像素快撞陸才微調 ±16／±32／±48，
    /// 卡住（8 步沒動）或鎖定航向已轉成朝向敵旗艦時才重選；重選時舊航向還有最佳分數 80% 就沿用（不左右翻面）。
    /// </summary>
    private int LockedFleeHeading(SailingRules sail, int x, int y, int ex, int ey, List<BattleShipView> enemies)
    {
        PassMap map = PassMap.Shared(sail);
        int away = sail.DirectionTo(ex, ey, x, y);
        bool fix = !Phase41Flags.NoFleeFix;
        // Phase 4.1：近岸微調改過的航向在 12 步內不因「偏離背敵方向」重選（4.0 伍丁 160→208→160 震盪：微調到 208 後下一步就因偏角 > 100 重選回 160）。
        bool angleRelock = Math.Abs(SeaNavigator.SignedAngle(_lockHeading - away)) > (fix ? 112 : 100) && !(fix && _battleSteps - _microSince < 12);
        bool relock = _lockHeading < 0 || _lockSteps <= 0 || _forceRelock || angleRelock;
        if (relock)
        {
            double Score(int h)
            {
                double v = _nav.EstimateSpeed(h, x, y);
                double awayCos = Math.Cos(SeaNavigator.SignedAngle(h - away) * Math.PI / 128);
                double s = v * (0.3 + 0.7 * (awayCos + 1) / 2);
                double land = LandDistance(map, sail, x, y, h);
                s *= Math.Pow(Math.Min(1.0, land / 250.0), 2);
                // 避免撤退時一頭撞進 1～2 格的海岸死胡同（如杭州灣內角 16px 牆壁反覆彈跳被圍殺），優先往開闊海面突圍。
                if (land < 48) s *= 0.05;
                // Phase 4.1c：輕微扣除 60 像素航線擋住的分數（0.45），不再把細座標擦邊重罰 ×0.05 逼船改往敵人臉上衝。
                if (fix)
                {
                    int lx = x + sail.Dir(h) * 60 / 256, ly = y - sail.Dir((h + 64) & 255) * 60 / 256;
                    if (!map.LineClear((x, y), (lx, ly))) s *= 0.45;
                    if (!Phase42Flags.NoEscape42 && _stillNow && !BattleClear(sail, x, y, h, _bs.World, _curMe)) s *= 0.05;
                }
                foreach (BattleShipView e in enemies)
                {
                    int toE = sail.DirectionTo(x, y, (int)e.FineX, (int)e.FineY);
                    double dE = PassMap.PixelDistance(x, y, (int)e.FineX, (int)e.FineY);
                    if (dE < 260 && Math.Abs(SeaNavigator.SignedAngle(h - toE)) < 32) s *= 0.25;
                }
                return s;
            }
            int best = -1;
            double bestS = double.MinValue;
            for (int k = 0; k < 16; k++)
            {
                int h = (k * 16 + (_forceRelock ? 8 : 0)) & 255;
                if (_blocked.Any(b => Math.Abs(SeaNavigator.SignedAngle(h - b)) < 20)) continue;
                double sc = Score(h);
                if (sc > bestS)
                {
                    bestS = sc;
                    best = h;
                }
            }
            if (!_forceRelock && _lockHeading >= 0 && Score(_lockHeading) >= bestS * 0.8) best = _lockHeading;
            if (best >= 0 && best != _lockHeading)
            {
                FleeLocks++;
                if (_log.Count < 20000) _log.Add($"[海戰] 撤退鎖定逃逸航向 {best}（背離敵旗艦 {away}、前方開闊 {LandDistance(map, sail, x, y, best)} 像素）");
            }
            _lockHeading = best >= 0 ? best : away;
            _lockSteps = 25;
            _forceRelock = false;
        }
        _lockSteps--;
        // 船頭已經轉到鎖定航向（±16）卻 24 步都沒動＝這個方向真的被擋住，才換方向（並記下不再選）；
        // 轉向途中本來就慢，第一版 8 步沒動就換，船頭永遠轉不完（拉斐爾第 3787 天在岸邊原地被擊沉）。
        if (Math.Abs(SeaNavigator.SignedAngle(_curHeading - _lockHeading)) <= 16 && _stillNow) _blockedSteps++;
        else if (!_stillNow) _blockedSteps = 0;
        if (_blockedSteps >= 24)
        {
            _blockedSteps = 0;
            _blocked.Add(_lockHeading);
            _forceRelock = true;
        }
        // Phase 4.1 停滯突破：船頭轉不到鎖定航向、整整 30 步原地不動（4.1 v2 華梅種子 3：船頭卡 16、鎖定 80，360 步沒動被打沉）——
        // 4.0 只在「船頭已對準」時才換方向，這種情形永遠不換。把鎖定航向與目前船頭兩個方向都排除、強制重選。
        if (fix)
        {
            _stallSteps = _stillNow ? _stallSteps + 1 : 0;
            if (_stallSteps >= 30)
            {
                _stallSteps = 0;
                _blocked.Add(_lockHeading);
                _blocked.Add(_curHeading);
                if (_blocked.Count > 10) _blocked.RemoveAt(0);
                _forceRelock = true;
                _bs.P41.Add("flee.stallbreak");
            }
        }
        // 正前方 60 像素快撞陸：微調（只改這一段，不重選）
        int ax = x + sail.Dir(_lockHeading) * 60 / 256, ay = y - sail.Dir((_lockHeading + 64) & 255) * 60 / 256;
        if (!map.LineClear((x, y), (ax, ay)))
        {
            foreach (int d in new[] { 16, -16, 32, -32, 48, -48 })
            {
                int c = (_lockHeading + d) & 255;
                int cx = x + sail.Dir(c) * 60 / 256, cy = y - sail.Dir((c + 64) & 255) * 60 / 256;
                if (map.LineClear((x, y), (cx, cy)) && (!fix || BattleClear(sail, x, y, c)))
                {
                    _lockHeading = c;
                    _microSince = _battleSteps;
                    break;
                }
            }
        }
        return _lockHeading;
    }

    /// <summary>
    /// 選向（撤退與迎戰共用）：在想去的方向左右 ±96 內每 16 試一個，取「估計船速 × cos(偏角)」最大（＝朝該方向最快）且前方 60 像素不撞陸的。
    /// 第一版撤退只會正背對敵人跑，碰上逆風就幾乎不動，被追上後全滅（主角 1 第 418 天 GameOver）。
    /// </summary>
    private int FleeHeading(SailingRules sail, int x, int y, int away)
    {
        PassMap map = PassMap.Shared(sail);
        double bestV = double.MinValue;
        int best = away;
        for (int off = -96; off <= 96; off += 16)
        {
            int h = (away + off) & 255;
            double v = _nav.EstimateSpeed(h, x, y) * Math.Cos(off * Math.PI / 128);
            int tx = x + sail.Dir(h) * 60 / 256, ty = y - sail.Dir((h + 64) & 255) * 60 / 256;
            if (!map.LineClear((x, y), (tx, ty))) v = v * 0.1 - 1000;
            if (v > bestV)
            {
                bestV = v;
                best = h;
            }
        }
        return best;
    }

    /// <summary>撤退方向若 60 像素內撞陸地，左右輪流偏轉找一條開闊的方向。</summary>
    private int ClearHeading(SailingRules sail, int x, int y, int heading)
    {
        PassMap map = PassMap.Shared(sail);
        for (int k = 0; k < 16; k++)
        {
            int h = (heading + (k % 2 == 0 ? 1 : -1) * ((k + 1) / 2) * 12) & 255;
            int tx = x + sail.Dir(h) * 60 / 256;
            int ty = y - sail.Dir((h + 64) & 255) * 60 / 256;
            if (map.LineClear((x, y), (tx, ty))) return h;
        }
        return heading;
    }

    private static bool Alive(BattleShipView s) => s.BattleState is not (4 or 5 or 6) && s.Durability > 0;

    private static double HullRatio(BattleShipView s) => s.MaxDurability > 0 ? s.Durability / (double)s.MaxDurability : 1;

    /// <summary>Phase 3.9：(耐久＋2×水手)×火力係數（WarPower.ViewShip）。</summary>
    private double Power(IEnumerable<BattleShipView> ships) => ships.Sum(s => _nav.War.ViewShip(s.ShipSlot, s.Durability, s.SailorCount));
}
