using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Quest;

/// <summary>
/// Phase 3.8 主動海戰與攻港（七主角共用，不含劇本知識；全部規則都照 Core）：
/// <list type="bullet">
/// <item>攻港開城（SiegePort）：海上 <c>SelectBattleTarget("town", t)</c>（港在 ±96 像素內、玩家在該港佔有率 0、不是同盟／宗主／屬下的港）→ 副官問攻城答是 →
/// 守軍（停港艦隊各 1/3 機率）參戰 → 我方船自動砲擊港口、城防武裝度跌破門檻擲骰開城。開城（NavalBattleRules.ApplyPortSurrender）：
/// 每個佔有勢力 −12÷n 佔有率、友好度 −50、該港海域勢力值 −(經濟＋武裝＋1000)×50÷2000；玩家 +10 佔有率（佔有勢力 &lt; 3 時）、勢力值 +(…)×10÷2000。
/// 不需要先交戰——100% 獨佔港（合約、投資都不收）只能靠它打開缺口，對「某海域第一名」更是一次扣對手 75～300 點勢力值。</item>
/// <item>獵殺落單敵艦（HuntEnemyFleet）：選目標勢力在海上、我方戰力 ≥ 它 1.35 倍的艦隊開戰（中立就在海上宣戰＝外交改 2）。
/// 玩家每打贏一場（NavalBattleRules.SettlePlayerBattleShares），所有「交戰中」勢力在玩家 3333 像素內的港各 −2 佔有率（獨佔港也扣），
/// 扣到 0 就走 P0-1 失港檢查。交戰中順手打落單的海盜也算（勝利結算對所有交戰勢力都做）。</item>
/// </list>
/// </summary>
public sealed partial class QuestPlayer
{
    /// <summary>一次主動作戰行動。</summary>
    private sealed class CombatOp
    {
        public required bool Siege { get; init; }
        public int Town { get; init; } = Uw4Constants.NO_TOWN;
        public int Fleet { get; init; } = -1;
        public int Force { get; init; } = -1;
        public required string Why { get; init; }
        public required string LeafKey { get; init; }
        public long Since { get; set; }
        public int Serial { get; set; }
        public bool Fired { get; set; }
        public int FiredStep { get; set; }
        public int Steps { get; set; }
        public (int X, int Y)? Spot { get; set; }
        public long NearSince { get; set; } = -1;
        public string Key => Siege ? $"siege:{Town}" : $"hunt:{Fleet}";
    }

    private CombatOp? _op;

    /// <summary>對照實驗：UW4BOT_NOCAMPAIGN=1 關閉主動攻港／獵艦。</summary>
    private static readonly bool NoCampaign = Environment.GetEnvironmentVariable("UW4BOT_NOCAMPAIGN") == "1";
    private readonly Dictionary<string, long> _opCooldown = new();
    private long _campaignWantDay = -9999;

    private CombatIntent Combat => Base.Combat;

    /// <summary>Phase 3.9 主攻戰區：最近一次作戰需求的目標港（消滅對象的港、第一名對手在該海域有佔有率的港）。</summary>
    private HashSet<int> _theater = new();
    private long _theaterDay = -9999;

    private static readonly bool NoWarForm = Environment.GetEnvironmentVariable("UW4BOT_NOWARFORM") == "1";

    private void SetTheater(IEnumerable<int> towns)
    {
        _theater = towns.Where(t => t < Uw4Constants.TOWN_COUNT).ToHashSet();
        _theaterDay = _bs.ElapsedDays;
    }

    /// <summary>
    /// Phase 3.9 決戰形態：存款 ≥ 50 萬，而且作戰中、或 60 天內有作戰需求且目前港離戰區（目標勢力的港）5 天內。
    /// 其他時候（跨洲、跑商）維持精簡水手，續航才夠。
    /// </summary>
    private bool WarFormNow()
    {
        if (NoWarForm || NoCampaign || Phase39Flags.P39Off || _bs.Gold < 500000) return false;
        int here = _bs.CurrentTown;
        if (_op != null)
        {
            // Phase 4.1e：跨洲遠征攻港（目標港在 > 12 天外）趕路期間維持精簡水手，否則 14 天決戰水手會連 16 天印度洋都過不去（連退 25 次浪費 1,000 天）。
            if (!Phase41Flags.NoRapidKite && _op.Siege && here < Uw4Constants.TOWN_COUNT && _op.Town < Uw4Constants.TOWN_COUNT && _op.Town != here && Planner.Days(here, _op.Town) > 12)
                return false;
            return true;
        }
        if (_bs.ElapsedDays - _theaterDay > 60 || _theater.Count == 0) return false;
        if (here >= Uw4Constants.TOWN_COUNT) return false;
        return _theater.Any(t => t == here || Planner.Days(here, t) <= 5);
    }

    /// <summary>報告用：主動作戰紀錄。</summary>
    public CombatIntent CombatStats => Base.Combat;

    /// <summary>艦隊所屬勢力（照 Core FleetQueries：由司令推算；Fleet.ForceId 不可信）。</summary>
    private int FleetForce(Fleet f)
    {
        int c = f.CommanderPersonId;
        if (c >= Uw4Constants.NO_PERSON || c >= W.Persons.Length) return Uw4Constants.NO_FORCE;
        if (c == (int)W.ProtagonistId) return W.PlayerPerson.ForceId;
        return W.Persons[c].ForceId;
    }

    private int ShareIn(int town, int force) => W.Towns[town].ForceShares.Where(s => s.ForceId == force).Sum(s => s.SharePercent);

    /// <summary>可以攻港：已啟用、玩家佔有率 0、沒有同盟／宗主／屬下佔有（Core ClassifyTownTarget）、不在冷卻、不是要威壓的對象的港。</summary>
    /// <summary>上次攻港開城成功的日子（同一港 720 天內不重攻：開城後若沒接著擠市佔，佔有率會被搶回去——種子 4 巴鄰旁被開城 3 次）。</summary>
    private readonly Dictionary<int, long> _siegedAt = new();

    private bool Siegeable(int town, HashSet<int> spare)
    {
        if (town >= Uw4Constants.TOWN_COUNT || town >= W.Towns.Length || !TownQueries.IsActive(W, town)) return false;
        if (_siegedAt.TryGetValue(town, out long sd) && _bs.ElapsedDays - sd < 720) return false;
        if (_opCooldown.TryGetValue($"siege:{town}", out long cd) && _bs.ElapsedDays < cd) return false;
        try
        {
            if (R.NavalBattle.ClassifyTownTarget(town) != TownTargetVerdict.Attackable) return false;
        }
        catch { return false; }
        foreach (TownForceShare s in W.Towns[town].ForceShares)
            if (s.ForceId != Uw4Constants.NO_FORCE && s.SharePercent > 0 && spare.Contains(s.ForceId)) return false;
        return true;
    }

    /// <summary>停在港裡的守軍（Core RollTownDefenders：佔有勢力的停港艦隊各 1/3 機率參戰）戰力總和與最強一支（看不到戰力用 220×船數）。</summary>
    private (double Sum, double Max) Defenders(int town)
    {
        double sum = 0, max = 0;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) != 0 || (f.NavigationFlags & 8) != 0 || f.CurrentTownId != town) continue;
            int force = FleetForce(f);
            if (force == Uw4Constants.NO_FORCE || force >= W.Forces.Length || ShareIn(town, force) <= 0) continue;
            int ships = f.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP);
            if (ships == 0) continue;
            double p = Nav.FleetPower(f);
            if (p <= 0) p = ships * 220.0;
            sum += p;
            max = Math.Max(max, p);
        }
        return (sum, max);
    }

    /// <summary>勢力最強一支艦隊的戰力（看不到戰力用 220×船數；和 WarOpening 同一口徑）。</summary>
    private double StrongestFleet(int force)
    {
        double strongest = 0;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet fl = W.Fleets[i];
            if ((fl.NavigationFlags & 1) != 0 || FleetForce(fl) != force) continue;
            int n = fl.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP);
            if (n == 0) continue;
            double p = Nav.FleetPower(fl);
            strongest = Math.Max(strongest, p > 0 ? p : n * 220.0);
        }
        return strongest;
    }

    /// <summary>可以靠進「城市怒氣」的港：主線正要在這港做事（目前葉子的目標港）、有王宮／總督府、不是他方獨佔（軍事投資才不會被拒）、
    /// 扣掉安全週轉金後付得起約 5 次 20 袋的軍事投資（每次 20% 機率解怒）。</summary>
    private bool AngryDockOk(int t)
    {
        if (t >= W.Towns.Length) return false;
        bool needed = t == _activeTown || Base.Port.FullInvestTownId == t;
        if (!needed && SafeScan() is RadarResult sr)
            needed = sr.Leaves.Any(l => l.Town == t || (l.Towns != null && l.Towns.Contains(t)));
        if (!needed) return false;
        Town town = W.Towns[t];
        if ((town.FacilityBitmask & ((1u << 6) | (1u << 7))) == 0) return false;
        long step;
        try { step = Math.Max(1, R.Palace.MilitaryStep(t)); }
        catch { return false; }
        return Base.Port.AboveReserve >= step * 25;
    }

    /// <summary>
    /// 不要攻擊的勢力：目前「真的能靠威壓收服」（SubjugateKind ≥ 0：外交官說明力 ≥ 200、已持有該勢力大海域霸者之證、非交戰、拉滿友好度指數 > 255）的對象。
    /// Phase 4.2 修正死鎖：原本只要雷達出現 Subjugate 葉子就無條件保護該勢力，導致「消滅 X 或 威壓 X」的 OR 條件下，
    /// 還沒拿到該海域霸者之證（不可能威壓）卻同時禁止攻港／獵艦消滅 X，把拉斐爾、華梅、麗璐、蒂雅全面鎖死！
    /// </summary>
    private HashSet<int> SpareForces(RadarResult r)
    {
        var set = new HashSet<int>();
        foreach (QuestLeaf l in r.Leaves)
        {
            if (l.Kind != LeafKind.Subjugate || l.ForceId is not int f) continue;
            if (Phase42Flags.NoSpareFix || SubjugateKind(f, out _) >= 0) set.Add(f);
        }
        return set;
    }

    /// <summary>攻港的準備度：4 艘以上、存款 ≥ 30 萬、全艦耐久 ≥ 85%、艦隊戰力 ≥ 800。</summary>
    private bool SiegeReady(out string why)
    {
        double my = Nav.MyPower();
        why = _bs.ShipCount < 4 ? $"船 {_bs.ShipCount} 艘（攻港要 ≥4）" : _bs.Gold < 300000 ? $"金 {_bs.Gold:N0}（攻港要 ≥300,000）"
            : Nav.MinHullRatio() < 0.85 ? $"耐久 {Nav.MinHullRatio():P0}（攻港要 ≥85%，先修船）" : my < 800 ? $"艦隊戰力 {my:F0}（攻港要 ≥800）" : "";
        return why.Length == 0;
    }

    /// <summary>
    /// 攻港目標：在 towns 裡挑「可攻、守軍打得過（我方 ≥ 最強守軍 1.35 倍、≥ 全部守軍 0.9 倍）」、得分最高者；
    /// 得分＝對手勢力值損失（經濟＋武裝＋1000）/40 ÷ (1＋天數/12)。回傳港（沒有 -1）與說明。
    /// </summary>
    /// <summary>停港守軍中是否有具威脅的長程重砲（威力 ≥ 4 且射程 ≥ 90；#1 曲射砲威力僅 2 不足為懼）。</summary>
    private bool DefendersHaveDangerousLongRange(int town)
    {
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) != 0 || (f.NavigationFlags & 8) != 0 || f.CurrentTownId != town) continue;
            int force = FleetForce(f);
            if (force == Uw4Constants.NO_FORCE || force >= W.Forces.Length || ShareIn(town, force) <= 0) continue;
            if (Nav.War.FleetHasDangerousLongRange(f)) return true;
        }
        return false;
    }

    private int PickSiegeTown(IEnumerable<int> towns, int here, HashSet<int> spare, out string note)
    {
        note = "";
        double my = Nav.MyPower();
        // Phase 4.3：與 WarPower.StrategicPower 對齊（大型 3 砲台連射砲 #5 ≥ 3 艘且旗艦為 3 砲台連射砲），不再卡死在 4 艘門檻。
        bool rapidFleet = !Phase41Flags.NoRapidKite && Nav.War.RapidGunShips() >= (Phase43Flags.NoCombat43 ? 4 : 3)
                          && _bs.PlayerFleet.ShipInstanceIds[0] is byte f0 && f0 != Uw4Constants.NO_SHIP && f0 < W.Ships.Length
                          && W.Ships[f0].CannonId == 5 && (Phase43Flags.NoCombat43 || W.Ships[f0].RoomTypes.Count(r => r == 8) >= 3);
        (int hx, int hy) = Here(here);
        int best = -1;
        double bestScore = 0;
        foreach (int t in towns.Distinct())
        {
            if (!Siegeable(t, spare)) continue;
            (double sum, double max) = Defenders(t);
            double myDef = rapidFleet && !DefendersHaveDangerousLongRange(t) ? Math.Max(my, 11000.0) : my;
            if (myDef < max * 1.35 || myDef < sum * 0.9)
            {
                note = $"{_bs.TownName(t)} 守軍戰力 {sum:F0}（最強 {max:F0}）＞我方 {myDef:F0} 的安全線";
                continue;
            }
            Town town0 = W.Towns[t];
            // 港口砲台威力 2×(武裝÷3000×3＋1)：未配重砲／戰力不足的商船隊只打弱港（<2200），杜絕拿 1,000 戰力硬撞京城 3,742 砲台疲勞 100 回標題；
            // 已配 3 艘中重砲且戰力 ≥1,800 可打 5,500；3 艘 3 砲台連射砲 #5 主力艦隊可遠距無傷轟開 10,000 高防城！
            bool hasHeavyGuns = Nav.War.RapidGunShips() >= 1 || _bs.PlayerShips.Count(s => s.CannonId >= 3 && s.RoomTypes.Count(r => r == 8) >= 2) >= 3;
            int milLimit = rapidFleet ? 10000 : (hasHeavyGuns && my >= 1800 ? 5500 : 2200);
            if (town0.MilitaryDev >= milLimit)
            {
                note = $"{_bs.TownName(t)} 城防武裝 {town0.MilitaryDev}（砲台太強，上限 {milLimit}）";
                continue;
            }
            // 開城會讓每個佔有勢力友好度 −50（常引來宣戰）：佔有勢力裡最強一支艦隊比我方戰略戰力強 1.5 倍以上（被追上連逃都難）的港不攻。
            int strongOwner = -1;
            double strongP = 0;
            foreach (TownForceShare fs in town0.ForceShares)
            {
                if (fs.ForceId == Uw4Constants.NO_FORCE || fs.SharePercent <= 0 || fs.ForceId >= W.Forces.Length) continue;
                double sp = StrongestFleet(fs.ForceId);
                double myEff = Nav.War.StrategicPower(fs.ForceId);
                if (sp > myEff * 1.5 && sp > strongP)
                {
                    strongP = sp;
                    strongOwner = fs.ForceId;
                }
            }
            if (strongOwner >= 0)
            {
                note = $"{_bs.TownName(t)} 的佔有勢力 {_bs.Data.Texts.ForceName(strongOwner)}#{strongOwner} 最強艦隊 {strongP:F0}＞我方 {my:F0}×1.5（開城後多半會被宣戰追殺）";
                continue;
            }
            // Phase 3.9 射擊點預先驗證：射擊點要存在，而且從目前位置（或目前港的入口）用 A* 開得到；不然選了也開不進去
            //（Phase 3.8 拉斐爾種子 1 大阪：同一個射擊點 40 天內被選定 8 次，每次都「射擊點開不進去」）。結果快取 180 天。
            if (!Phase39Flags.NoSpotCheck && !SpotReachable(t, hx, hy))
            {
                note = $"{_bs.TownName(t)} 的射擊點從目前位置開不到（A* 驗證）";
                continue;
            }
            // Phase 3.9/4.1f/4.3：攻完要有地方整補——連射砲主力艦隊對無長程重砲守軍近乎零傷，放寬至 40 天內任一已啟用非怒氣造船港（不再因東非未探索港被 18 天已知港門檻鎖死埃斯皮諾沙）。
            bool rapidSafe = !Phase43Flags.NoCombat43 && rapidFleet && !DefendersHaveDangerousLongRange(t);
            int maxYardDays = Phase41Flags.NoRapidKite ? 6 : (rapidSafe ? 40 : rapidFleet || _bs.Gold >= 1000000 ? 18 : 10);
            bool hasYard = rapidSafe
                ? Enumerable.Range(0, Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length))
                    .Any(o => o != t && TownQueries.IsActive(W, o) && (W.Towns[o].TownFlags & 4) == 0 && (W.Towns[o].FacilityBitmask & 4u) != 0 && Planner.Days(t, o) <= maxYardDays)
                : Planner.KnownTowns().Any(o => o != t && Planner.HasShipyard(o) && Planner.Days(t, o) <= maxYardDays);
            if (!Phase39Flags.NoSpotCheck && !hasYard)
            {
                note = $"{_bs.TownName(t)} 附近 {maxYardDays} 天內沒有可用的造船廠（攻完無處修船補人）";
                continue;
            }
            TownStatic st = W.TownStatics[t];
            double days = here < Uw4Constants.TOWN_COUNT ? (t == here ? 0 : Planner.Days(here, t)) : DaysTo(hx, hy, st.SeaEntryX, st.SeaEntryY);
            // Phase 4.1c：已有連射砲主力艦隊（或存款充裕）時允許跨洲分段遠征敵方獨佔港（走 TownTarget 多段航行，上限 150 天），
            // 不再因人在東南亞離雅典 50 天而整整 1,300 天不進地中海攻打巴夏軍。
            double maxSiegeDays = !Phase41Flags.NoRapidKite && (rapidFleet || _bs.Gold >= 1000000) ? 150 : Math.Max(12, Planner.MaxTripDays() * 1.5);
            if (days > maxSiegeDays) continue;
            Town town = W.Towns[t];
            double k = town.EconomyDev + town.MilitaryDev + 1000;
            int mult = town.MilitaryDev / 3000 * 3 + 1;
            double score = (k / 40 + k / 200) / (1 + days / 12) / (1 + mult / 4.0);
            if (score > bestScore)
            {
                bestScore = score;
                best = t;
            }
        }
        return best;
    }

    // ───────────────────────── Phase 3.9 戰力普查（報告用） ─────────────────────────

    /// <summary>全局最高艦隊戰力（WarPower 口徑）與那一天、當時的舊口徑（耐久＋2×水手）。</summary>
    public double MaxPower { get; private set; }
    public long MaxPowerDay { get; private set; }
    public double MaxPowerOld { get; private set; }

    /// <summary>每 1000 天一筆：我方戰力（新／舊口徑）、水手、各勢力最強艦隊前三名。</summary>
    public List<string> PowerCensus { get; } = new();

    private void SamplePower(long day)
    {
        try
        {
            double p = Nav.MyPower();
            // Phase 4.1 報表：外交官說明力、頂級戰艦艘數、4 砲台船數、局末（每 30 天）戰力快照。
            if (day % 30 == 0)
            {
                try { _bs.P41.Max("eloquence.max", R.Schemes.Eloquence()); _bs.P41["eloquence.last"] = R.Schemes.Eloquence(); } catch { }
                _bs.P41["topships.last"] = _bs.PlayerShips.Count(s => PortManager.TopShipTypes.Contains(s.ShipTypeId));
                _bs.P41.Max("topships.max", _bs.P41["topships.last"]);
                _bs.P41["guns4.last"] = _bs.PlayerShips.Count(s => s.RoomTypes.Count(r => r == 8) >= 4);
                _bs.P41["power.last"] = (long)p;
                _bs.P41["cannon5.last"] = _bs.PlayerShips.Count(s => s.CannonId >= 5);
                _bs.P41["proxy.active.last"] = Base.Port.ActiveProxyFleets();
            }
            if (p > MaxPower)
            {
                MaxPower = p;
                MaxPowerDay = day;
                MaxPowerOld = _bs.PlayerShips.Sum(s => s.Durability + 2.0 * s.SailorCount);
            }
            if (day % 1000 != 0 || day == 0) return;
            var strongest = new Dictionary<int, double>();
            for (int i = 0; i < W.Fleets.Length; i++)
            {
                if (i == W.PlayerFleetId) continue;
                Fleet f = W.Fleets[i];
                if ((f.NavigationFlags & 1) != 0 || f.ShipInstanceIds[0] == Uw4Constants.NO_SHIP) continue;
                int force = FleetForce(f);
                if (force == Uw4Constants.NO_FORCE || force >= W.Forces.Length || W.Forces[force].CapitalTownId == Uw4Constants.NO_TOWN) continue;
                strongest[force] = Math.Max(strongest.GetValueOrDefault(force), Nav.FleetPower(f));
            }
            string top = string.Join("、", strongest.OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{_bs.Data.Texts.ForceName(kv.Key)}#{kv.Key} {kv.Value:F0}"));
            PowerCensus.Add($"第 {day} 天：我方 {p:F0}（舊口徑 {_bs.PlayerShips.Sum(s => s.Durability + 2.0 * s.SailorCount):F0}，水手 {_bs.PlayerShips.Sum(s => (int)s.SailorCount)}，船 {_bs.ShipCount}，金 {_bs.Gold:N0}）；各勢力最強艦隊：{top}");
        }
        catch { }
    }

    private readonly Dictionary<int, (long Day, bool Ok)> _spotOk = new();

    /// <summary>攻港射擊點驗證次數／不通過次數（報告用）。</summary>
    public int SpotChecks { get; private set; }
    public int SpotRejects { get; private set; }

    /// <summary>射擊點存在、而且從 (x,y) 用 A* 開得到（最多展開 400,000 格；通過快取 180 天、不通過 60 天）。</summary>
    private bool SpotReachable(int town, int x, int y)
    {
        if (_spotOk.TryGetValue(town, out var c) && _bs.ElapsedDays - c.Day < (c.Ok ? 180 : 60)) return c.Ok;
        SpotChecks++;
        bool ok;
        try
        {
            PassMap map = PassMap.Shared(R.Sailing);
            (int X, int Y)? spot = NavalBattleController.FiringSpot(map, W, town);
            ok = spot is (int sx, int sy) && map.FindPath(x, y, sx, sy, 400000) != null;
        }
        catch { ok = false; }
        if (!ok) SpotRejects++;
        _spotOk[town] = (_bs.ElapsedDays, ok);
        return ok;
    }

    /// <summary>
    /// 獵殺目標：forces 的海上艦隊（不是回港中、戰力看得到、我方 ≥ 它 1.35 倍、6 天內到得了）；
    /// includePiratesNear＝交戰中時，靠近這些港（3000 像素）的落單海盜也算（勝利結算對所有交戰勢力在附近的港 −2）。
    /// </summary>
    /// <summary>獵艦候選被濾掉的原因統計（報告用：為什麼沒有獵艦）。</summary>
    public Dictionary<string, int> HuntRejects { get; } = new();

    private void HuntReject(string why) => HuntRejects[why] = HuntRejects.GetValueOrDefault(why) + 1;

    private int PickHuntFleet(HashSet<int> forces, IReadOnlyCollection<int> includePiratesNear, bool allowDeclare, int here)
    {
        HuntReject("（呼叫次數）");
        double my = Nav.MyPower();
        (int hx, int hy) = Here(here);
        double maxDays = Math.Min(6, Math.Max(2, Nav.SailableDays() * (Phase39Flags.OldHunt ? 0.3 : 0.4)));
        int best = -1;
        double bestDays = double.MaxValue;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) != 0 || (f.NavigationFlags & 8) == 0 || f.ShipInstanceIds[0] == Uw4Constants.NO_SHIP || f.ActionOrderMode == 6) continue;
            if (_opCooldown.TryGetValue($"hunt:{i}", out long cd) && _bs.ElapsedDays < cd) continue;
            int force = FleetForce(f);
            bool pirate = force == Uw4Constants.NO_FORCE || force >= W.Forces.Length;
            if (pirate)
            {
                if (includePiratesNear.Count == 0 || !includePiratesNear.Any(t => PassMap.PixelDistance(f.PosX, f.PosY, W.TownStatics[t].SeaEntryX, W.TownStatics[t].SeaEntryY) < 3000)) continue;
            }
            else if (!forces.Contains(force)) continue;
            HuntReject("目標勢力的海上艦隊（候選）");
            // 海上電腦艦隊的 MobileShips 多半沒有值（FleetPower＝0）：改用船數 × 220 估（和宣戰判斷 WarOpening 同一口徑）。
            // Phase 4.1b：若我方具備連射砲 #5 無傷風箏壓制力，不受對方白刃水手總戰力門檻卡死。
            double p = HuntPower(f);
            bool kiteWin = Nav.War.HasRapidKiteAgainst(f);
            if (!kiteWin && (p <= 0 || p * 1.35 > my)) { HuntReject("戰力不到我方 1/1.35"); continue; }
            FleetTargetVerdict v;
            try { v = R.NavalBattle.ClassifyFleetTarget(i); }
            catch { continue; }
            if (v is FleetTargetVerdict.OwnFleet or FleetTargetVerdict.SameForce or FleetTargetVerdict.Friendly) continue;
            if (v == FleetTargetVerdict.Neutral && !allowDeclare) { HuntReject("中立且不宣戰"); continue; }
            if (v == FleetTargetVerdict.Neutral && !pirate && Base.Port.ProxySiegeRisk(force)) { HuntReject("海上宣戰會讓地方艦隊攻城（Core 2669 台詞 Bug 避險）"); continue; }
            double days = DaysTo(hx, hy, f.PosX, f.PosY);
            if (days > maxDays) { HuntReject($"超過 {maxDays:F0} 天航程"); continue; }
            if (days >= bestDays) continue;
            bestDays = days;
            best = i;
        }
        return best;
    }

    /// <summary>獵艦用的戰力估計：MobileShips 有值就用（耐久＋2×水手），沒有就 220×船數。</summary>
    private double HuntPower(Fleet f)
    {
        double p = Nav.FleetPower(f);
        if (p > 0) return p;
        return f.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP) * 220.0;
    }

    /// <summary>獵艦準備度：3 艘以上、全艦耐久 ≥ 80%、存款 ≥ 10 萬（修船、補人）。</summary>
    /// Phase 3.9：決戰形態只保留約 9 天水糧，可航行天數門檻 12 → 6（獵艦本來就只找 6 天內的目標）。
    private bool HuntReady() => _bs.ShipCount >= 3 && Nav.MinHullRatio() >= 0.8 && _bs.Gold >= 100000 && Nav.SailableDays() >= (Phase39Flags.OldHunt ? 12 : 6);

    /// <summary>
    /// DestroyForce 的作戰目標：被它 100% 獨佔的港（投資擠不動）→ 攻港；交戰中（或宣戰條件已達）→ 獵它的落單艦隊（含附近海盜）。
    /// </summary>
    private (int Town, int Fleet, string Why)? DestroyCombat(int force, int here, RadarResult r)
    {
        if (NoCampaign) return null;
        _campaignWantDay = _bs.ElapsedDays;
        var spare = SpareForces(r);
        if (spare.Contains(force)) return null;
        SetTheater(ForceTowns(force));
        var mono = ForceTowns(force).Where(t => ShareIn(t, force) >= 100 && !TownShareRules.IsProtectedHomePort(W, t)).ToList();
        // Phase 3.8 第二版：只在「開城後接得上擠市佔」時才攻——交戰中或宣戰條件已達、而且假設獨佔港都開城後整個勢力擠得完（DestroyFeasible）。
        // 第一版看到獨佔港就攻，留下一堆怒氣港、引來宣戰，主線反而退步（拉斐爾 4 種子必經 60→43）。
        if (mono.Count > 0 && !(AtWar(force) || WarReady(out _)))
        {
            _destroyNote = $"{_bs.Data.Texts.ForceName(force)}#{force} 有獨佔港，但還沒交戰也不夠格宣戰——攻港開城後接不上擠市佔，先不攻";
            mono.Clear();
        }
        else if (mono.Count > 0 && !DestroyFeasible(force, out string after, assumeSieged: true) && !AttritionOk(force, out _))
        {
            _destroyNote = $"{_bs.Data.Texts.ForceName(force)}#{force} 就算獨佔港都開城也擠不完（{after}），先不攻";
            mono.Clear();
        }
        if (mono.Count > 0)
        {
            if (SiegeReady(out string why))
            {
                int t = PickSiegeTown(mono, here, spare, out string note);
                if (t >= 0) return (t, -1, $"攻港開城：{_bs.TownName(t)} 被 {_bs.Data.Texts.ForceName(force)}#{force} 100% 獨佔（投資擠不動），開城一次 −12%");
                _destroyNote = $"想攻 {_bs.Data.Texts.ForceName(force)}#{force} 的獨佔港但{(note.Length > 0 ? note : "都在冷卻／太遠")}";
            }
            else _destroyNote = $"想攻 {_bs.Data.Texts.ForceName(force)}#{force} 的獨佔港 {_bs.TownName(mono[0])}，先準備：{why}";
        }
        bool war = AtWar(force);
        if (!(war || WarReady(out string wrWhy))) HuntReject("消滅對象：未交戰也不夠格宣戰（" + System.Text.RegularExpressions.Regex.Replace(wrWhy, "[0-9,]+", "n") + "）");
        else if (!HuntReady()) HuntReject("獵艦準備度不足（船/耐久/金/水糧）");
        if ((war || WarReady(out _)) && HuntReady())
        {
            int fl = PickHuntFleet(new HashSet<int> { force }, war ? ForceTowns(force).ToList() : Array.Empty<int>(), allowDeclare: !war, here);
            if (fl >= 0) return (-1, fl, $"獵殺 {_bs.Data.Texts.ForceName(force)}#{force} 的落單艦隊（勝利後它在附近港各 −2%）");
        }
        return null;
    }

    /// <summary>
    /// 「某海域第一名」的作戰目標：海域裡勢力值最高的對手（擋在我們前面的）——它有佔有率、我們沒有佔有率的港 → 攻港（一次扣它大量勢力值）；
    /// 已和它交戰 → 獵它的落單艦隊。
    /// </summary>
    private (int Town, int Fleet, string Why)? FirstPlaceCombat(int region, int here, RadarResult r)
    {
        if (NoCampaign) return null;
        _campaignWantDay = _bs.ElapsedDays;
        var spare = SpareForces(r);
        int me = W.PlayerForceId, rival = -1, rivalInf = -1;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
        {
            if (f == me || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN || spare.Contains(f)) continue;
            if (W.Forces[f].OverlordForceId == me || W.Forces[me].OverlordForceId == f) continue;
            if (W.Forces[f].SeaAreaInfluence[region] > rivalInf)
            {
                rivalInf = W.Forces[f].SeaAreaInfluence[region];
                rival = f;
            }
        }
        if (rival < 0 || rivalInf + 50 <= Influence.Current(region)) return null;
        var towns = Enumerable.Range(0, Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length))
            .Where(t => TownQueries.IsActive(W, t) && TownQueries.RegionOf(W, t) == region && ShareIn(t, rival) > 0).ToList();
        SetTheater(towns);
        // Phase 3.8 第二版：只在「最多兩次開城＋買得到的勢力值」補得上差距時才攻（差距太大攻了也只是多兩個怒氣港）。
        int second = 0;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
            if (f != me && f != rival && W.Forces[f].CapitalTownId != Uw4Constants.NO_TOWN) second = Math.Max(second, W.Forces[f].SeaAreaInfluence[region]);
        var swings = towns.Where(t => Siegeable(t, spare)).Select(t => (W.Towns[t].EconomyDev + W.Towns[t].MilitaryDev + 1000) / 40.0).OrderByDescending(v => v).Take(2).ToList();
        double rivalAfter = Math.Max(second, rivalInf - swings.Sum());
        int gap = (int)Math.Ceiling(rivalAfter + 50 - Influence.Current(region) - swings.Sum() / 5);
        (long est, double reach) = gap > 0 ? Influence.Estimate(region, gap) : (0, 0);
        bool closable = gap <= 0 || (reach >= gap && est <= InfluenceBudget + 200000);
        // Phase 4.0 漸進消耗戰：打得過對手最強艦隊就照攻（每開城一次扣它 (經濟＋武裝＋1000)×50÷2000 點），不要求兩次就補滿。
        if (!closable && AttritionOk(rival, out _)) closable = true;
        if (!closable)
        {
            if (_influenceWaiting.Length == 0) _influenceWaiting = $"海域 {region} 第一名 {_bs.Data.Texts.ForceName(rival)}#{rival}（{rivalInf}）：兩次開城後仍差 {gap} 點、空額只能買 {reach:F0} 點（約 {est:N0} 金），攻港補不上，先不攻";
            return null;
        }
        if (SiegeReady(out string why))
        {
            int t = PickSiegeTown(towns, here, spare, out string note);
            if (t >= 0)
            {
                Town tw = W.Towns[t];
                int k = tw.EconomyDev + tw.MilitaryDev + 1000;
                return (t, -1, $"攻港開城：{_bs.TownName(t)}（海域 {region} 第一名 {_bs.Data.Texts.ForceName(rival)}#{rival} 勢力值 {rivalInf}，開城一次扣它約 {k * 50 / 2000} 點）");
            }
            _influenceWaiting = $"海域 {region} 想攻 {_bs.Data.Texts.ForceName(rival)}#{rival} 的港但{(note.Length > 0 ? note : "沒有可攻的港")}";
        }
        else if (_influenceWaiting.Length == 0) _influenceWaiting = $"海域 {region} 第一名 {_bs.Data.Texts.ForceName(rival)}#{rival}（{rivalInf}）擋路，攻港前先準備：{why}";
        if (!AtWar(rival)) HuntReject("第一名對手：未交戰");
        if (AtWar(rival) && HuntReady())
        {
            int fl = PickHuntFleet(new HashSet<int> { rival }, towns, allowDeclare: false, here);
            if (fl >= 0) return (-1, fl, $"獵殺海域 {region} 第一名 {_bs.Data.Texts.ForceName(rival)}#{rival} 的落單艦隊");
        }
        return null;
    }

    /// <summary>
    /// Phase 4.1c：非「第一名」的勢力值目標（例如海域 5 影響力 ≥ 2000）在全區無空額（被來島家／埃斯康特軍等 100% 獨佔）時，
    /// 找該區裡打得過的獨佔勢力之獨佔港進行攻港開城（開城 −12% 立刻打開投資缺口），或獵殺已交戰對手的海上艦隊。
    /// </summary>
    private (int Town, int Fleet, string Why)? RegionBreakCombat(int region, int here, RadarResult r)
    {
        if (NoCampaign || Phase41Flags.NoRapidKite) return null;
        _campaignWantDay = _bs.ElapsedDays;
        var spare = SpareForces(r);
        int me = W.PlayerForceId;
        var monoTowns = new List<int>();
        var warForces = new HashSet<int>();
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t) || TownQueries.RegionOf(W, t) != region || TownShareRules.IsProtectedHomePort(W, t)) continue;
            TownForceShare top = W.Towns[t].ForceShares[0];
            if (top.ForceId == Uw4Constants.NO_FORCE || top.ForceId == me || top.ForceId >= W.Forces.Length || spare.Contains(top.ForceId)) continue;
            if (W.Forces[top.ForceId].OverlordForceId == me || W.Forces[me].OverlordForceId == top.ForceId) continue;
            if (AtWar(top.ForceId)) warForces.Add(top.ForceId);
            if (top.SharePercent >= 100 && (AtWar(top.ForceId) || AttritionOk(top.ForceId, out _)))
                monoTowns.Add(t);
        }
        if (monoTowns.Count > 0) SetTheater(monoTowns);
        if (monoTowns.Count > 0 && SiegeReady(out _))
        {
            int st = PickSiegeTown(monoTowns, here, spare, out _);
            if (st >= 0) return (st, -1, $"破獨佔攻港：{_bs.TownName(st)}（海域 {region} 無空額，開城 −12% 打開投資缺口）");
        }
        if (warForces.Count > 0 && HuntReady())
        {
            var regTowns = Enumerable.Range(0, Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length))
                .Where(t => TownQueries.IsActive(W, t) && TownQueries.RegionOf(W, t) == region).ToList();
            int fl = PickHuntFleet(warForces, regTowns, allowDeclare: false, here);
            if (fl >= 0) return (-1, fl, $"海域 {region} 破獨佔獵艦（勝利後附近港各 −2%）");
        }
        return null;
    }

    // ───────────────────────── Phase 4.0：漸進消耗戰 ─────────────────────────

    /// <summary>以消耗戰宣戰的對象（報告用）。</summary>
    private readonly HashSet<int> _attritionFor = new();

    /// <summary>
    /// 消耗戰可行：我方戰力 ≥ 它最強艦隊 1.1 倍（全艦裝連射砲、射程優勢時 0.95 倍）、4 艘以上、存款 ≥ 30 萬（有地方艦隊金流時 20 萬）、
    /// 對象不是同盟／宗主／屬下、不是威壓對象。
    /// </summary>
    private bool AttritionOk(int force, out string why)
    {
        why = "";
        if (Phase40Flags.NoAttrition || force < 0 || force >= W.Forces.Length || W.Forces[force].CapitalTownId == Uw4Constants.NO_TOWN) return false;
        int me = W.PlayerForceId;
        if (W.Forces[force].OverlordForceId == me || W.Forces[me].OverlordForceId == force) return false;
        double my = Nav.War.StrategicPower(force), strong = StrongestFleet(force);
        bool range = _bs.PlayerShips.Count() >= 3 && _bs.PlayerShips.All(s => s.CannonId == 5);
        double need = strong * (range ? 0.95 : 1.1);
        long gold = Base.Port.ActiveProxyFleets() > 0 ? 200000 : 300000;
        if (_bs.ShipCount < 4) why = "船不到 4 艘";
        else if (_bs.Gold < gold) why = $"金 {_bs.Gold:N0} < {gold:N0}";
        else if (my < need) why = $"我方戰力 {my:F0} < 它最強艦隊 {strong:F0}×{(range ? 0.95 : 1.1)}";
        if (why.Length > 0)
        {
            if (my < need && _bs.ShipCount >= 4) _powerShortDay = _bs.ElapsedDays;
            return false;
        }
        why = $"我方戰力 {my:F0} ≥ 它最強艦隊 {strong:F0}";
        return true;
    }

    /// <summary>海域 region 第一名對手（勢力值最高的他方），打得過（AttritionOk）而且還沒交戰 → 回傳它。</summary>
    private int? AttritionRival(int region)
    {
        if (Phase40Flags.NoAttrition) return null;
        int me = W.PlayerForceId, rival = -1, rivalInf = -1;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
        {
            if (f == me || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN) continue;
            if (W.Forces[f].SeaAreaInfluence[region] > rivalInf)
            {
                rivalInf = W.Forces[f].SeaAreaInfluence[region];
                rival = f;
            }
        }
        if (rival < 0 || AtWar(rival) || rivalInf + 50 <= Influence.Current(region) || LetterCooling(4, rival)) return null;
        return AttritionOk(rival, out _) ? rival : null;
    }

    private bool CountTruceBlock()
    {
        _bs.P40.Add("truce.blocked");
        return true;
    }

    /// <summary>作戰目標 → Target（攻港＝到那個港（可先靠港）；獵艦＝艦隊目前位置）。</summary>
    private Target? CombatTarget((int Town, int Fleet, string Why)? c, QuestLeaf leaf, int force, Func<int, int?, Target?> townTarget, Func<int, int, Target?> point)
    {
        if (c is not (int town, int fleet, string why)) return null;
        if (town != Uw4Constants.NO_TOWN && town >= 0)
        {
            Target? t = townTarget(town, null);
            return t == null ? null : t with { Op = new CombatOp { Siege = true, Town = town, Force = force, Why = why, LeafKey = leaf.Key } };
        }
        if (fleet >= 0)
        {
            Fleet f = W.Fleets[fleet];
            Target? t = point(f.PosX, f.PosY);
            return t == null ? null : t with { Town = null, Op = new CombatOp { Siege = false, Fleet = fleet, Force = FleetForce(f), Why = why, LeafKey = leaf.Key } };
        }
        return null;
    }

    /// <summary>選定作戰目標：攻港先到該港（或沿航線分段），獵艦直接航向艦隊。</summary>
    private GoalDecision CommitOp(Target t, int here)
    {
        CombatOp op = t.Op!;
        op.Since = _bs.ElapsedDays;
        op.Serial = Combat.BattleSerial;
        op.Fired = false;
        op.Steps = 0;
        _op = op;
        _activeTown = -1; // 作戰目標由 OceanOp 結算，不走「靠港沒完成就冷卻」
        CurrentGoal = $"{(op.Siege ? "攻港" : "獵艦")}：{op.Why}（約 {t.Days:F1} 天）";
        if (Log.Count < 20000) Log.Add($"[作戰] 第 {_bs.ElapsedDays} 天 選定 {CurrentGoal}");
        Combat.Note($"第 {_bs.ElapsedDays} 天 選定 {CurrentGoal}");
        SeaDestination dest;
        if (op.Siege)
        {
            TownStatic st = W.TownStatics[op.Town];
            // 不靠進目標港（攻擊後它會進入城市怒氣，靠進去碼頭不開）：目標港在補給範圍內就直接航向它的入口外海，否則沿航線先到中繼港。
            int hop = here < Uw4Constants.TOWN_COUNT ? HopTown(here, op.Town) : op.Town;
            dest = hop == op.Town || hop == here
                ? new SeaDestination(null, st.SeaEntryX, st.SeaEntryY, "攻港出擊：" + _bs.TownName(op.Town))
                : SeaDestination.Town(W, hop, $"攻港中繼（往 {_bs.TownName(op.Town)}）");
        }
        else dest = new SeaDestination(null, t.X, t.Y, "獵艦：" + op.Why);
        return new GoalDecision(dest.TownId != null ? GoalKind.GoToTown : GoalKind.GoToSeaCoord, dest, 1e6, (op.Siege ? "攻港：" : "獵艦：") + op.Why);
    }

    private PlayerAction? EndOp(bool success, string why)
    {
        CombatOp? op = _op;
        _op = null;
        Combat.Clear();
        if (op == null) return null;
        if (!success) _opCooldown[op.Key] = _bs.ElapsedDays + (op.Siege ? 30 : 20);
        string line = $"第 {_bs.ElapsedDays} 天 {(op.Siege ? $"攻港 {_bs.TownName(op.Town)}" : $"獵艦 #{op.Fleet}")} {(success ? "成功" : "結束")}：{why}";
        Combat.Note(line);
        if (Log.Count < 20000) Log.Add("[作戰] " + line);
        _active = null;
        return Replan();
    }

    /// <summary>海上每一步：作戰行動的推進（航向目標、送出開戰、戰後結算）。回 null＝交給導航。</summary>
    private PlayerAction? OceanOp()
    {
        CombatOp op = _op!;
        op.Steps++;
        if (_bs.ElapsedDays - op.Since > (op.Siege ? 80 : 25)) return EndOp(false, $"{(op.Siege ? 80 : 25)} 天內沒完成");
        // 送出開戰之後的那一場打完了：結算
        if (op.Fired && Combat.BattleSerial != op.Serial)
        {
            if (op.Siege)
            {
                bool opened = Planner.Share(op.Town) > 0;
                if (opened)
                {
                    Combat.SiegeWins++;
                    _siegedAt[op.Town] = _bs.ElapsedDays;
                    Town tw = W.Towns[op.Town];
                    string shares = string.Join("、", tw.ForceShares.Where(s => s.ForceId != Uw4Constants.NO_FORCE && s.SharePercent > 0).Select(s => $"{_bs.Data.Texts.ForceName(s.ForceId)}#{s.ForceId} {s.SharePercent}%"));
                    return EndOp(true, $"開城！佔有率：{shares}；城防 {tw.MilitaryDev}");
                }
                Combat.SiegeFails++;
                return EndOp(false, $"沒開城（{Combat.LastOutcome}，旗艦耐久 {Nav.MinHullRatio():P0}），冷卻 120 天");
            }
            if (Combat.LastWon) Combat.HuntWins++;
            else Combat.HuntFails++;
            return EndOp(Combat.LastWon, Combat.LastWon ? $"打贏（{Combat.LastOutcome}）" : $"沒打贏（{Combat.LastOutcome}）");
        }
        if (op.Fired && _bs.Steps - op.FiredStep > 40) return EndOp(false, "送出開戰後 Core 沒有進入海戰（目標不可攻或拒絕）");
        if (op.Fired) return null;
        if (Nav.Destination?.Why.StartsWith("緊急", StringComparison.Ordinal) == true) return EndOp(false, $"海上補給／船況告急（{Nav.Destination.Why}）");
        (int fx, int fy) = Nav.FleetPos();
        if (op.Siege)
        {
            if (Planner.Share(op.Town) > 0) return EndOp(true, "已有佔有率（不必再攻）");
            try
            {
                if (R.NavalBattle.ClassifyTownTarget(op.Town) != TownTargetVerdict.Attackable) return EndOp(false, "港變成不可攻（同盟／宗主佔有）");
            }
            catch { return EndOp(false, "攻港預檢例外"); }
            TownStatic st = W.TownStatics[op.Town];
            // 先開到射擊點（港口中心 34～50 像素、入口開得到的海格）才發起攻港戰。
            op.Spot ??= NavalBattleController.FiringSpot(PassMap.Shared(R.Sailing), W, op.Town) ?? (st.SeaEntryX, st.SeaEntryY);
            (int spx, int spy) = op.Spot.Value;
            int dx = Math.Abs(PassMap.WrapDx(fx - st.MapX)), dy = Math.Abs(fy - st.MapY);
            if (dx <= 90 && dy <= 90 && PassMap.PixelDistance(fx, fy, spx, spy) <= 18)
            {
                if (Nav.MinHullRatio() < 0.7) return EndOp(false, $"到了港外但耐久 {Nav.MinHullRatio():P0} 太低");
                (double sum, double max) = Defenders(op.Town);
                double my = Nav.MyPower();
                bool rapidOk = !Phase41Flags.NoRapidKite && Nav.War.RapidGunShips() >= 3
                               && _bs.PlayerFleet.ShipInstanceIds[0] is byte f0 && f0 != Uw4Constants.NO_SHIP && f0 < W.Ships.Length
                               && W.Ships[f0].CannonId == 5 && W.Ships[f0].RoomTypes.Count(r => r == 8) >= 3
                               && !DefendersHaveDangerousLongRange(op.Town);
                double myDef = rapidOk ? Math.Max(my, 11000.0) : my;
                if (myDef < max * 1.35 || myDef < sum * 0.9) return EndOp(false, $"到了港外，守軍 {sum:F0}（最強 {max:F0}）超出安全線（我方 {myDef:F0}）");
                bool listed;
                try { listed = R.NavalBattle.BuildTargetOptions().Any(o => o.TargetKind == "town" && o.TargetId == op.Town); }
                catch { listed = true; }
                if (listed)
                {
                    Combat.BeginSiege(op.Town, op.Why);
                    Combat.SiegeStarts++;
                    op.Fired = true;
                    op.FiredStep = _bs.Steps;
                    op.Serial = Combat.BattleSerial;
                    string line = $"第 {_bs.ElapsedDays} 天 ({fx},{fy}) 對 {_bs.TownName(op.Town)} 發起攻港戰（城防 {W.Towns[op.Town].MilitaryDev}、守軍 {sum:F0}、我方 {my:F0}）";
                    Combat.Note(line);
                    if (Log.Count < 20000) Log.Add("[作戰] " + line);
                    return new SelectBattleTarget("town", op.Town);
                }
            }
            if (Nav.Destination == null || (PassMap.PixelDistance(fx, fy, spx, spy) < 500 && (Nav.Destination.X != spx || Nav.Destination.Y != spy)))
                Nav.SetDestination(new SeaDestination(null, spx, spy, "攻港射擊點：" + _bs.TownName(op.Town)));
            // 射擊點附近繞不進去（逾 6 天還在 120 像素外打轉）就放棄
            if (_bs.ElapsedDays - op.Since > 6 && PassMap.PixelDistance(fx, fy, spx, spy) < 120 && op.NearSince < 0) op.NearSince = _bs.ElapsedDays;
            if (op.NearSince >= 0 && _bs.ElapsedDays - op.NearSince > 6) return EndOp(false, $"射擊點 ({spx},{spy}) 開不進去");
            return null;
        }
        // 獵艦
        Fleet f = W.Fleets[op.Fleet];
        if ((f.NavigationFlags & 8) == 0 || (f.NavigationFlags & 1) != 0 || f.ShipInstanceIds[0] == Uw4Constants.NO_SHIP) return EndOp(false, "目標艦隊回港或消失");
        double fp = HuntPower(f);
        if (!Nav.War.HasRapidKiteAgainst(f) && (fp <= 0 || fp * 1.35 > Nav.MyPower())) return EndOp(false, $"目標戰力 {fp:F0} 已不在優勢範圍（我方 {Nav.MyPower():F0}）");
        double d = PassMap.PixelDistance(fx, fy, f.PosX, f.PosY);
        if (d > 1500) return EndOp(false, $"跟丟（距離 {d:F0}）");
        if (d <= 90 && Nav.MinHullRatio() >= 0.6)
        {
            bool slotted = false;
            for (int p = 1; p < W.BattleParticipantSlots.Length; p++) if (W.BattleParticipantSlots[p].FleetId == op.Fleet) slotted = true;
            if (slotted)
            {
                int force = FleetForce(f);
                bool neutral = force != Uw4Constants.NO_FORCE && force < W.Forces.Length && !AtWar(force);
                Combat.BeginHunt(op.Fleet, declare: neutral, op.Why);
                Combat.HuntStarts++;
                if (neutral) _intentWar.Add(force);
                op.Fired = true;
                op.FiredStep = _bs.Steps;
                op.Serial = Combat.BattleSerial;
                string line = $"第 {_bs.ElapsedDays} 天 ({fx},{fy}) 對 {(force < W.Forces.Length ? _bs.Data.Texts.ForceName(force) + "#" + force : "海盜")} 艦隊 #{op.Fleet}（戰力 {fp:F0} vs 我方 {Nav.MyPower():F0}）主動開戰{(neutral ? "（海上宣戰）" : "")}";
                Combat.Note(line);
                if (Log.Count < 20000) Log.Add("[作戰] " + line);
                return new SelectBattleTarget("npc_fleet", op.Fleet);
            }
        }
        if (op.Steps % 12 == 1) Nav.SetDestination(new SeaDestination(null, f.PosX, f.PosY, "獵艦：" + op.Why));
        return null;
    }
}
