using Uw4.Bot.Harness;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Core.Sailing;
using Uw4.Data;

namespace Uw4.Bot.Nav;

/// <summary>海上目的地：港（含未發現的港）或任意海面座標。</summary>
public sealed record SeaDestination(int? TownId, int X, int Y, string Why)
{
    public static SeaDestination Town(World w, int town, string why)
    {
        TownStatic st = w.TownStatics[town];
        return new SeaDestination(town, st.SeaEntryX, st.SeaEntryY, why);
    }
}

/// <summary>
/// 海上導航（手動操船）：A* 繞陸地 → 依航點轉舵 → 依風調帆 → 前進；卡住就改道脫困；水糧、耐久、疲勞不足就就近返港。
/// 為什麼不靠碼頭「自動移動」：自動移動要求起訖兩港都有玩家佔有率、旗艦測量室與艦長室有人（PierFlow.CheckAutoSailMove），
/// 開局多半不成立；手動航行對任何港、補給村、海面座標都適用，才能讓七位主角共用同一套引擎。
/// </summary>
public sealed partial class SeaNavigator
{
    // experiment knobs (claude line G2): max zero-tick sail trims per step, max ticks per sail step
    private static readonly int TrimMax = int.TryParse(Environment.GetEnvironmentVariable("UW4SR_TRIM_MAX"), out int tm) ? tm : 12;
    private static readonly int StepMax = int.TryParse(Environment.GetEnvironmentVariable("UW4SR_STEP_MAX"), out int sm) ? sm : 16;

    private readonly BotSession _bs;
    private readonly CoreQueries _q;
    private readonly List<string> _log;

    private List<(int X, int Y)>? _path;
    private int _wp;
    private (int X, int Y)? _detour;
    private int _detourTicks;

    // 卡點偵測
    private int _lastX = -1, _lastY = -1;
    private uint _lastMoveTick;
    private double _bestWpDist = double.MaxValue;
    private uint _bestWpTick;
    private int _replans;
    private int _trimBudget;

    // 速度估計（像素／tick）：用實際位移平滑，初值取原版小型船的常見量級。
    private double _pxPerTick = 2.0;
    private uint _speedTick;
    private int _speedX = -1, _speedY;

    // 靠港回繞：到了目的港附近卻沒被問靠港（上次問過、或剛從這港出發）時，先駛離再回來觸發詢問。
    private int _arrivalBounces;
    private uint _shortSinceTick;
    private long _avoidLogDay = -1;
    private bool _avoiding;
    private int _avoidTicks;
    private uint _lastAvoidTick;
    private readonly HashSet<int> _avoid = new();
    private double _longPxPerTick = 2.0;
    private int _destReplans;
    private uint _destSetTick;

    public SeaNavigator(BotSession bs, CoreQueries q, List<string> log)
    {
        _bs = bs;
        _q = q;
        _log = log;
        War = new Uw4.Bot.Player.WarPower(bs);
    }

    /// <summary>Phase 3.9 戰力估計（火力係數、電腦範本艦的真實耐久與水手）。</summary>
    public Uw4.Bot.Player.WarPower War { get; }

    public SeaDestination? Destination { get; private set; }

    /// <summary>估計航速（像素／天），TradePlanner 用來估航程天數。</summary>
    public double PixelsPerDay => _pxPerTick * BotSession.TicksPerDay;

    public int EmergencyDiversions { get; private set; }

    /// <summary>Phase 3.8：可不可以靠進「城市怒氣」的港（要有王宮／總督府做軍事投資解怒、錢夠）；null＝一律不靠。</summary>
    public Func<int, bool>? AllowAngryDock { get; set; }

    /// <summary>城市怒氣中（TownFlags 位元 2）、而且不允許靠進去的港。</summary>
    public bool AngryBlocked(int town) => town < W.Towns.Length && (W.Towns[town].TownFlags & 4) != 0 && AllowAngryDock?.Invoke(town) != true;

    /// <summary>Phase 3.8：目的港城市怒氣而改港的次數（報告用）。</summary>
    public int AngryRedirects { get; private set; }

    /// <summary>Phase 3.8：目的港未啟用而改港的次數（報告用）。</summary>
    public int InactiveRedirects { get; private set; }

    /// <summary>Phase 3.8：水糧只夠到最近其他港（×1.3＋4 天）而強制改道求生的次數（報告用）。</summary>
    public int SupplyBailouts { get; private set; }

    /// <summary>Phase 3.8：往開闊海面拉出的脫困機動次數（報告用）。</summary>
    public int OpenSeaPullouts { get; private set; }

    /// <summary>緊急改道時通知（參數＝原本的目的港）：規劃器據此把「一直到不了」的港暫時列入黑名單。</summary>
    public Action<int>? OnDiversion { get; set; }

    public int TackChoices { get; private set; }

    /// <summary>Phase 3：主線要停靠附近的補給村（觸發補給村事件）。</summary>
    public Func<bool>? WantVillageDock { get; set; }

    public int AutoSailSteps { get; private set; }

    private readonly List<(long Day, int Fat)> _fatSamples = new();

    /// <summary>Phase 3.9：疲勞過高改去最近港的次數（報告用）。</summary>
    public int FatigueDiversions { get; private set; }

    /// <summary>Phase 3.9：自動移動水糧不夠而提早取消的次數（報告用）。</summary>
    public int AutoSailAborts { get; private set; }
    public int StuckReplans { get; private set; }
    public int Voyages { get; private set; }

    private World W => _bs.World;

    private SailingRules Sail => _q.For(W).Sailing;
    public bool IsAutoSailingNow => Sail.IsAutoSailing || Sail.AutoSailArrivedTown != null;

    private PassMap Map => PassMap.Shared(Sail);

    public void SetDestination(SeaDestination d)
    {
        // Phase 3.8：目的港「未啟用」（TownFlags 位元 0 ＝ 0，例：赫德拉姆劇本的班加西）：Core 不會掃描它、永遠不會被發現也不會被問停靠，
        // 船到了入口外只會原地打轉到斷糧（Phase 3.7 赫德拉姆第 2598 天回標題的真因）。改去離它最近的已啟用已知港。
        if (d.TownId is int dt0 && dt0 < W.Towns.Length && !TownQueries.IsActive(W, dt0))
        {
            int alt = NearestKnownTown(W.TownStatics[dt0].SeaEntryX, W.TownStatics[dt0].SeaEntryY, dt0);
            InactiveRedirects++;
            if (_log.Count < 20000) _log.Add($"[導航] 第 {_bs.ElapsedDays} 天 目的港 {_bs.TownName(dt0)} 未啟用（Core 不會問停靠）→ 改去 {(alt >= 0 ? _bs.TownName(alt) : "海面座標")}（{d.Why}）");
            d = alt >= 0 ? SeaDestination.Town(W, alt, d.Why) : new SeaDestination(null, d.X, d.Y, d.Why);
        }
        // 城市怒氣（被玩家攻擊過，TownFlags 位元 2）的港：Phase 3.9 起碼頭可進出（Core ba6747a），但造船廠、酒館、交易所…不開；
        // 主線沒有要在那裡做事（AllowAngryDock）時改去最近的其他港（緊急改道除外）。
        if (d.TownId is int at0 && at0 < W.Towns.Length && AngryBlocked(at0) && (Uw4.Bot.Player.Phase39Flags.OldAngry || !d.Why.StartsWith("緊急", StringComparison.Ordinal)))
        {
            int alt = NearestKnownTown(W.TownStatics[at0].SeaEntryX, W.TownStatics[at0].SeaEntryY, at0);
            AngryRedirects++;
            if (_log.Count < 20000) _log.Add($"[導航] 第 {_bs.ElapsedDays} 天 目的港 {_bs.TownName(at0)} 城市怒氣中（攻擊過，造船廠／交易所不開）→ 改去 {(alt >= 0 ? _bs.TownName(alt) : "海面座標")}（{d.Why}）");
            d = alt >= 0 ? SeaDestination.Town(W, alt, d.Why) : new SeaDestination(null, d.X, d.Y, d.Why);
        }
        if (Destination != null && d.TownId == Destination.TownId && d.X == Destination.X && d.Y == Destination.Y) return;
        Destination = d;
        _path = null;
        _wp = 0;
        _detour = null;
        _arrivalBounces = 0;
        _bestWpDist = double.MaxValue;
        _lastChosen = -1;
        _destSetTick = W.WorldTick;
        _destReplans = 0;
        try
        {
            (int fx, int fy) = FleetPos();
            _destEstDays = d.TownId is int dt ? EstimateDays(fx, fy, dt) : PassMap.PixelDistance(fx, fy, d.X, d.Y) * 1.3 / Math.Max(20, PlanPixelsPerDay) + 1;
            _destStartPx = d.TownId is int dt2 ? PassMap.PixelDistance(fx, fy, W.TownStatics[dt2].SeaEntryX, W.TownStatics[dt2].SeaEntryY) : PassMap.PixelDistance(fx, fy, d.X, d.Y);
        }
        catch { _destEstDays = 15; }
        _avoidTicks = 0;
        _lastAvoidTick = 0;
        if (_avoid.Count > 400) _avoid.Clear();
        ResetTack();
        CommitLeg = false;
        if (d.TownId != _overtimeTown)
        {
            _overtimeTown = d.TownId;
            _overtimeResets = 0;
        }
        Voyages++;
    }

    public void Clear()
    {
        Destination = null;
        _path = null;
    }

    public (int X, int Y) FleetPos()
    {
        Fleet f = _bs.PlayerFleet;
        return (f.PosX, f.PosY);
    }

    private int FlagHeading()
    {
        Fleet f = _bs.PlayerFleet;
        int ms = f.MobileShipIds[0];
        return ms < W.MobileShips.Length ? W.MobileShips[ms].Heading : 0;
    }

    /// <summary>可航行天數（Core 的 PierRules.SailableDays：Min(水,糧)×10÷水手）。</summary>
    public int SailableDays() => _q.For(W).Pier.SailableDays();

    /// <summary>旗艦（或任一船）耐久比例最低值。</summary>
    public double MinHullRatio()
    {
        double min = 1;
        foreach (Ship s in _bs.PlayerShips)
        {
            int max = Math.Max(1, (int)s.MaxDurability);
            min = Math.Min(min, s.Durability / (double)max);
        }
        return min;
    }

    /// <summary>從目前位置到港的估計航行天數（直線 × 1.35 繞路係數 ÷ 估計航速）。</summary>
    public double EstimateDays(int fromX, int fromY, int town, bool longRun = false)
    {
        TownStatic st = W.TownStatics[town];
        double d;
        if (Destination?.TownId == town && _path != null && _wp < _path.Count)
        {
            // 正在去這個港：用 A* 路徑剩下的長度（比直線準得多）
            d = PassMap.PixelDistance(fromX, fromY, _path[_wp].X, _path[_wp].Y);
            for (int i = _wp; i < _path.Count - 1; i++) d += PassMap.PixelDistance(_path[i].X, _path[i].Y, _path[i + 1].X, _path[i + 1].Y);
        }
        else
        {
            d = PassMap.PixelDistance(fromX, fromY, st.SeaEntryX, st.SeaEntryY) * 1.5;
        }
        return d / Math.Max(20, longRun ? LongPixelsPerDay : Math.Max(PixelsPerDay, LongPixelsPerDay * 0.9));
    }

    /// <summary>Phase 3.7：這一段堅持走完（只在可航行 ≤ 4 天或估計明顯不夠時才緊急改道）；SetDestination 會清掉。</summary>
    public bool CommitLeg { get; set; }

    /// <summary>Gate 3/4：尋路強制繞開非目標之敵對 100% 獨佔港 144px 砲擊警戒圈（避免英吉利海峽倫敦攻城死循環）。</summary>
    public bool AvoidHostilePortZones { get; set; }
    /// <summary>追艦時關閉海上避敵，避免 4 連射戰艦主動獵敵卻被避敵演算法轉向逃跑。</summary>
    public bool SuppressAvoid { get; set; }
    /// <summary>北海缺船時，航路上的海盜與無砲敵艦即使戰力低也要避開。</summary>
    public bool AvoidBoardingFleets { get; set; }
    /// <summary>高續航長段（如 P9 盧安達→開普敦已改裝補給艙）跳過無謂的補給村繞路。</summary>
    public bool SuppressVillageDetour { get; set; }

    /// <summary>目前顯式攻城中的港口編號（豁免敵對警戒圈封鎖）；非攻城為 -1。</summary>
    public int AllowedSiegeTown { get; set; } = -1;

    public void InvalidatePath()
    {
        _path = null;
        _wp = 0;
        _detour = null;
    }

    private readonly Dictionary<int, (int N, long Day)> _portStuck = new();
    private readonly Dictionary<int, long> _undockable = new();

    private int? _overtimeTown;
    private int _overtimeResets;

    private readonly List<(long Day, int From, int To)> _turnBacks = new();

    /// <summary>從 from 出發往 to、因水糧估計不夠而緊急折返的次數（最近 days 天）。</summary>
    /// <summary>從 from 出發、不論目的地，因水糧不夠而緊急折返的次數（最近 days 天）。</summary>
    public int RecentTurnBacksFrom(int from, int days) => _turnBacks.Count(t => t.From == from && _bs.ElapsedDays - t.Day <= days);

    public int RecentTurnBacks(int from, int to, int days) => _turnBacks.Count(t => t.From == from && t.To == to && _bs.ElapsedDays - t.Day <= days);

    /// <summary>規劃用航速（短期與長期各半，至少 20 像素／天）：港內規劃不要被最後一段進港的低速帶偏。</summary>
    public double PlanPixelsPerDay => Math.Max(20, 0.5 * PixelsPerDay + 0.5 * LongPixelsPerDay);

    /// <summary>長期平均航速（像素／天；慢速平滑，不受出港、繞岬角的瞬間低速影響）。</summary>
    public double LongPixelsPerDay => _longPxPerTick * BotSession.TicksPerDay;

    // 緊急補給不能依賴先打贏敵方獨佔港的砲台；這不是對手動靠港的規則限制。
    internal bool IsHostileMonopoly(int town)
    {
        TownForceShare owner = W.Towns[town].ForceShares[0];
        return owner.SharePercent >= 100 && owner.ForceId < 24 && owner.ForceId != W.PlayerForceId
            && SchemeRules.State(W, W.PlayerForceId, owner.ForceId) == 2;
    }

    private HashSet<int>? BuildHostilePortForbidden(int curX, int curY, int? destTownId)
    {
        HashSet<int>? set = null;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < W.Towns.Length; t++)
        {
            if (t == AllowedSiegeTown || t == destTownId || !TownQueries.IsActive(W, t) || !IsHostileMonopoly(t)) continue;
            TownStatic st = W.TownStatics[t];
            int off = st.IsMajorPort ? 24 : 16;
            int cx = st.MapX + off, cy = st.MapY + off;
            double curD = PassMap.PixelDistance(curX, curY, cx, cy);
            double rad = curD < 148 ? Math.Max(48, curD - 10) : 148;
            int ctx = (cx + Uw4Constants.WORLD_PIXEL_WIDTH) / PassMap.Tile, cty = cy / PassMap.Tile;
            int rTiles = (int)Math.Ceiling(rad / PassMap.Tile);
            set ??= new HashSet<int>();
            for (int dy = -rTiles; dy <= rTiles; dy++)
            {
                int ty = cty + dy;
                if (ty < 0 || ty >= PassMap.H) continue;
                for (int dx = -rTiles; dx <= rTiles; dx++)
                {
                    int tx = PassMap.Wrap(ctx + dx);
                    int px = tx * PassMap.Tile + PassMap.Tile / 2, py = ty * PassMap.Tile + PassMap.Tile / 2;
                    if (PassMap.PixelDistance(px, py, cx, cy) <= rad)
                        set.Add(ty * PassMap.W + tx);
                }
            }
        }
        return set is { Count: > 0 } ? set : null;
    }

    /// <summary>最近的已知、可停靠港（排除 exclude）。</summary>
    public int NearestKnownTown(int x, int y, int exclude = -1, bool needShipyard = false)
    {
        int best = -1;
        double bd = double.MaxValue;
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < W.Towns.Length; t++)
        {
            if (t == exclude || !TownQueries.IsActive(W, t) || (W.Towns[t].TownFlags & 2) == 0 || AngryBlocked(t) || IsHostileMonopoly(t)) continue;
            if (needShipyard && (W.Towns[t].FacilityBitmask & 4u) == 0) continue;
            TownStatic st = W.TownStatics[t];
            double d = PassMap.PixelDistance(x, y, st.SeaEntryX, st.SeaEntryY);
            if (d < bd)
            {
                bd = d;
                best = t;
            }
        }
        return best;
    }

    /// <summary>
    /// 海上要不要靠這個地方（靠港詢問的回答）：是目的港、或緊急狀態下任何已知港、或補給村且水糧偏低。
    /// </summary>
    public bool ShouldDock(int? townId, bool isVillage)
    {
        if (isVillage) return WantVillageDock?.Invoke() == true || VillageDetourActive || SailableDays() < 12 || MinHullRatio() < 0.5
            || (!Uw4.Bot.Player.Phase40Flags.NoVillage && ((!Uw4.Bot.Player.SpeedrunFlags.SailFix && _bs.PlayerFleet.Fatigue >= 35) || W.PlayerFleetStatus is 0 or 1 or 23));
        if (townId == null) return false;
        // 城市怒氣的港：Phase 3.9 起（Core ba6747a）碼頭照常補給、出港，只是造船廠、交易所…不開——平常不靠（沒事可做），快斷糧／船快沉時照樣靠。
        if (townId is int at && AngryBlocked(at) && (Uw4.Bot.Player.Phase39Flags.OldAngry || (SailableDays() > 4 && MinHullRatio() >= 0.35))) return false;
        if (Destination?.TownId == townId) return true;
        // 緊急：水糧快沒了、船快沉了——任何港都靠；疲勞 ≥ 90 且該港沒怒氣又有旅館也靠（免得在怒氣港外打轉到水手崩潰）。
        if (SailableDays() <= 4 || MinHullRatio() < 0.35) return true;
        if (!Uw4.Bot.Player.Phase42Flags.NoEscape42 && _bs.PlayerFleet.Fatigue >= 90 && !AngryBlocked(townId.Value) && (W.Towns[townId.Value].FacilityBitmask & (1u << 8)) != 0) return true;
        return false;
    }

    /// <summary>海上一步：回傳要送的動作。</summary>
    public PlayerAction NextAction()
    {
        World w = W;
        Fleet fleet = _bs.PlayerFleet;
        (int x, int y) = FleetPos();
        TrackSpeed(x, y);
        if (SailLog) LogSailDay(x, y);

        // 自動移動中：沿航線走（不能轉舵、不能操帆）；只在緊急時取消改手動。
        SailingRules sail = Sail;
        if (sail.IsAutoSailing || sail.AutoSailArrivedTown != null)
        {
            // Phase 4.3：自動移動中若疲勞已達危險線（≥72，或 ≥55 且到港前估計衝破 95），提早取消自動移動交給手動看門狗避險（救回蒂雅開局慢船頂風 62 天疲勞 100）。
            bool autoFat = !Uw4.Bot.Player.Phase43Flags.NoCommit43 && (fleet.Fatigue >= 72
                || (fleet.Fatigue >= 55 && Destination?.TownId is int adt0 && fleet.Fatigue + EstimateDays(x, y, adt0) * 1.8 >= 95));
            if (SailableDays() <= 3 || MinHullRatio() < 0.3 || autoFat) return new StopAutoSail();
            if (AvoidBoardingFleets && sail.IsAutoSailing && Destination?.TownId is int boardingDest
                && SailableDays() > EstimateDays(x, y, boardingDest) + 4
                && BoardingFleetOnCourse(x, y, FlagHeading()) != null)
                return new StopAutoSail();
            // Phase 3.9：自動移動逆風走不動（蒂雅馬德拉→綠角走了 60 天斷糧；原本只在可航行 ≤ 3 天才取消，改手動已經來不及）——
            // 可航行天數只剩「到目的港估計＋3 天」以內就取消，交給手動導航（緊急改道、搶風、水糧求生線）。
            if (!Uw4.Bot.Player.Phase39Flags.NoAutoAbort && sail.IsAutoSailing && Destination?.TownId is int adt && SailableDays() <= Math.Min(12, EstimateDays(x, y, adt) + 3))
            {
                AutoSailAborts++;
                if (_log.Count < 20000) _log.Add($"[自動移動] 第 {_bs.ElapsedDays} 天 ({x},{y}) 往 {_bs.TownName(adt)} 可航行只剩 {SailableDays()} 天（估計還要 {EstimateDays(x, y, adt):F1} 天）→ 取消自動移動改手動");
                return new StopAutoSail();
            }
            AutoSailSteps++;
            return new SailStep(16);
        }
        if ((w.PlayerFleetNavControlFlags & 2) != 0) return new ToggleAnchor(false);
        if ((w.PlayerFleetNavControlFlags & 1) != 0) return new ToggleHalfSail(false);

        // Phase 4.2d/4.3：所有非緊急航段（含盧安達↔開普敦 3,104 px 與大阪→科爾夫 #22）皆先跑 VillageDetour 撿沿途補給村免費加油，
        // 避免 CheckEmergency 在半途先一步誤判水糧不夠而折返原港（麗璐 S4 盧安達↔開普敦卡里比布 #9 就在正中間卻連折返 6,000 天）。
        if (!Uw4.Bot.Player.Phase43Flags.NoCommit43 && Destination != null && !Destination.Why.StartsWith("緊急", StringComparison.Ordinal))
            VillageDetour(x, y);
        else if (!Uw4.Bot.Player.Phase42Flags.NoEscape42 && Destination?.TownId == null && Destination?.Why.Contains("補給村") == true)
            VillageDetour(x, y);
        CheckEmergency(x, y);
        if (Destination == null)
        {
            // 沒有目的地（開局在海上、或規劃者沒給）：先回最近的已知港，再由港內規劃接手。
            int t = NearestKnownTown(x, y);
            if (t < 0) return new SailStep(8);
            SetDestination(SeaDestination.Town(w, t, "無目的地，回最近已知港"));
        }
        VillageDetour(x, y);
        SeaDestination dest = Destination!;

        int heading = FlagHeading();
        (int X, int Y) target;
        int desired;
        TrackLegProgress(x, y, dest);
        if (!FollowPath && TackLeg(x, y, dest) is int tack)
        {
            // Phase 3.7 長腿搶風：固定航向走 3～4 天（不追航點、不做卡點偵測——刻意不朝航點走）。
            desired = tack;
            target = (x + Sail.Dir(tack) * 200 / 256, y - Sail.Dir((tack + 64) & 255) * 200 / 256);
        }
        else
        {
            target = NextWaypoint(x, y, dest);
            int toward = Sail.DirectionTo(x, y, target.X, target.Y);
            // FOLLOWPATH: keep the planned heading unless it is far worse than tacking toward the node (planned wind != wind met).
            desired = FollowPath && EstimateSpeed(toward, x, y) >= 0.6 * BestVmg(toward, x, y) ? toward : ChooseHeading(x, y, toward, heading);
        }
        if (Unfreeze(x, y) is int free)
        {
            // Phase 3.6 脫困機動：船 2 天幾乎沒動（卡在河口、岸邊、逆風死角）→ 半天內朝「開闊而且估計最快」的方向走，之後從新位置重算航線。
            desired = free;
            target = (x + Sail.Dir(free) * 200 / 256, y - Sail.Dir((free + 64) & 255) * 200 / 256);
        }
        // 避敵有預算：同一個目的地最多繞 1.5 天、而且水糧要夠（第一版沒上限，赫德拉姆被一支戰力只有 0.7 倍的艦隊「跟著」來回閃了 14 天，餓死回標題）。
        // Phase 3.7：戰力 ≥ 我方 1.5 倍的強敵預算放寬到 3 天（Phase 3.6 四位主角被 2～5 倍的艦隊追上擊沉）。
        bool canAvoid = !SuppressAvoid && W.WorldTick - _destSetTick < 40 * BotSession.TicksPerDay && _avoidTicks < BotSession.TicksPerDay * 3
            && (Destination?.TownId is not int dtn || SailableDays() > EstimateDays(x, y, dtn) + 4);
        var boardingFleet = canAvoid && AvoidBoardingFleets ? BoardingFleetOnCourse(x, y, desired) : null;
        if (canAvoid && (boardingFleet ?? NearestThreat(x, y)) is { } threat
            && (boardingFleet != null || threat.Ratio >= 1.2 && (_avoidTicks < BotSession.TicksPerDay * 3 / 2 || threat.Ratio >= 1.5)))
        {
            if (_lastAvoidTick != 0 && W.WorldTick > _lastAvoidTick) _avoidTicks += (int)Math.Min(16, W.WorldTick - _lastAvoidTick);
            _lastAvoidTick = W.WorldTick;
            int avoid = AvoidHeading(x, y, desired, threat);
            if (avoid != desired)
            {
                AvoidSteps++;
                if (_avoidLogDay != _bs.ElapsedDays && _log.Count < 20000)
                {
                    _avoidLogDay = _bs.ElapsedDays;
                    _log.Add(boardingFleet != null
                        ? $"[NORM4] d{_bs.ElapsedDays} 避接舷 距離 {threat.Dist:F0} 戰力比 {threat.Ratio:F2} 航向 {desired}→{avoid}"
                        : $"[避敵] 第 {_bs.ElapsedDays} 天 ({x},{y}) 敵對艦隊在 {threat.Dist:F0} 像素外（戰力比 {threat.Ratio:F1}），航向 {desired}→{avoid}");
                }
                desired = avoid;
                _avoiding = true;
            }
        }
        else if (_avoiding)
        {
            _avoiding = false;
            _path = null; // 威脅解除：從新位置重算航線
        }

        if (TracePos && _bs.ElapsedDays != _tracePosDay && _log.Count < 20000)
        {
            _tracePosDay = _bs.ElapsedDays;
            _log.Add($"[位置] 第 {_bs.ElapsedDays} 天 ({x},{y}) 目的 {(dest.TownId is int tpt ? _bs.TownName(tpt) : $"({dest.X},{dest.Y})")} 航點 ({target.X},{target.Y}) 想走 {desired} 船頭 {heading} 可航行 {SailableDays()} 天 疲勞 {_bs.PlayerFleet.Fatigue} 估計 {(dest.TownId is int tpt2 ? EstimateDays(x, y, tpt2) : 0):F1} 天");
        }
        // Phase 3.9 Core 碰撞預檢：前方幾個像素會撞岸（SailingRules.IsBlocked：格子邊緣 5 像素內、那一側鄰格是陸地）就改最接近的不撞航向。
        bool steered = false;
        if (!NoCollide && !Uw4.Bot.Player.Phase39Flags.P39Off)
        {
            int safe = CollisionSafeHeading(x, y, desired);
            if (safe != desired)
            {
                CollisionSteers++;
                desired = safe;
                steered = true;
            }
        }

        // 調帆：最多連續調 12 次（每次 ±4、零 tick），之後一定前進，避免在帆角上打轉。
        if (_trimBudget > 0)
        {
            // 船頭已接近要走的航向才調帆（轉向途中帆角會被連動改掉，調了也白調）
            // Core moves on the current heading first and turns afterwards (SailingRules.ManualTick), so UW4SR_TRIM_CUR=1 trims for the current heading.
            int best = BestSailAngle(TrimCur || Math.Abs(SignedAngle(desired - heading)) <= 16 ? heading : desired, x, y);
            int cur = w.PlayerFleetSailAngle;
            int diff = SignedAngle(best - cur);
            if (Math.Abs(diff) >= 4)
            {
                _trimBudget--;
                return new TurnSail(diff > 0 ? 4 : -4);
            }
        }
        _trimBudget = TrimMax;

        double dist = PassMap.PixelDistance(x, y, target.X, target.Y);
        int turn = Math.Abs(SignedAngle(desired - heading));
        int ticks = (int)Math.Clamp(dist / Math.Max(0.5, _pxPerTick) * 0.5, 1, StepMax);
        if (turn > 24) ticks = Math.Min(ticks, 3);
        if (steered) ticks = Math.Min(ticks, 2);
        return new SailStep(ticks, Heading: desired);
    }

    private static readonly bool NoCollide = Environment.GetEnvironmentVariable("UW4BOT_NOCOLLIDE") == "1";

    /// <summary>除錯：UW4BOT_TRACE_POS=1 每天記一次海上位置、航點、航向與水糧。</summary>
    private static readonly bool TracePos = Environment.GetEnvironmentVariable("UW4BOT_TRACE_POS") == "1";
    private long _tracePosDay = -1;

    /// <summary>Phase 3.9：為了不撞岸改過航向的步數（報告用）。</summary>
    public int CollisionSteers { get; private set; }

    /// <summary>沿航向 h 前進 3..maxProbe 像素都不會被 Core 判撞岸。</summary>
    private bool HeadingClear(int x, int y, int h, int maxProbe = 12)
    {
        SailingRules sail = Sail;
        int fx = Sail.Dir(h), fy = -Sail.Dir((h + 64) & 255);
        for (int d = 3; d <= maxProbe; d += 3)
        {
            int px = x + fx * d / 256, py = y + fy * d / 256;
            if (sail.IsBlocked(px * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2, py * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2)) return false;
        }
        return true;
    }

    /// <summary>
    /// 大阪港口實例（Phase 3.9 華梅）：船停在入口格、航點在西南，斜著走時下一點落在格子下緣、正下方鄰格是陸地 → Core 每一步都判撞岸，
    /// 40 天出不了大阪灣斷糧。先橫移（或任何不撞的偏角）就出得去：在 ±96 內由近到遠找第一個前方 12 像素都不撞、而且還朝目標前進的航向。
    /// </summary>
    private int CollisionSafeHeading(int x, int y, int desired)
    {
        // v11b: within 40px of a supply village probe only 6px, otherwise the 12px probe stops the ship 1px outside the 32px dock ring.
        int probe = VillageFixFor(_villageTarget) && _villageTarget >= 0 && Destination is SeaDestination vd
            && PassMap.PixelDistance(x, y, vd.X, vd.Y) < 40 ? 6 : 12;
        if (HeadingClear(x, y, desired, probe)) return desired;
        for (int off = 8; off <= 96; off += 8)
            foreach (int sign in new[] { 1, -1 })
            {
                int h = (desired + sign * off) & 255;
                if (HeadingClear(x, y, h, probe)) return h;
            }
        return desired;
    }

    /// <summary>目前要追的航點（含脫困與靠港回繞）。</summary>
    private (int X, int Y) NextWaypoint(int x, int y, SeaDestination dest)
    {
        uint tick = W.WorldTick;
        if (_detour is (int dx, int dy))
        {
            if (_detourTicks-- > 0 && PassMap.PixelDistance(x, y, dx, dy) > 12) return (dx, dy);
            _detour = null;
            _path = null; // 脫困後從新位置重算
        }
        if (_path == null)
        {
            // Phase 3.8：港的終點改用「靠港半徑內、從入口開得到的海格」（DockApproach）。
            (int ex, int ey) = dest.TownId is int dtw ? DockApproach(dtw) : (dest.X, dest.Y);
            HashSet<int>? forbidden = AvoidHostilePortZones ? BuildHostilePortForbidden(x, y, dest.TownId) : null;
            double vmax = 0; Func<int, int, int, double>? spd = WindAstar ? WindSpeedFunc(out vmax) : null;
            _path = Map.FindPath(x, y, ex, ey, avoid: _avoid.Count > 0 ? _avoid : null, forbidden: forbidden, speedPx: spd, maxSpeed: spd != null ? vmax : 0) ?? new List<(int, int)> { (ex, ey) };
            // SAIL_FIX: A* ends on a tile centre, which can sit just outside Core's dock ring (Madras: 40px, ring 32) -> end on the dock point.
            if (Uw4.Bot.Player.SpeedrunFlags.SailFix && dest.TownId != null && _path[^1] != (ex, ey)) _path.Add((ex, ey));
            _wp = 0;
            _bestWpDist = double.MaxValue;
            _bestWpTick = tick;
        }
        // 前進到還沒到的航點
        while (_wp < _path.Count - 1 && PassMap.PixelDistance(x, y, _path[_wp].X, _path[_wp].Y) < 20)
        {
            _wp++;
            _bestWpDist = double.MaxValue;
            _bestWpTick = tick;
        }
        // UW4SR_LOOKAHEAD=1: on open water aim at the farthest path node in straight line of sight, so tacking (ChooseHeading)
        // works toward the real direction instead of an A* detour node (Cape Verde -> Cayenne lost ~half its VMG this way).
        if (Lookahead && _wp < _path.Count - 1 && (LookaheadCoast || OpenWater(x, y)))
        {
            for (int j = _path.Count - 1; j > _wp; j--)
                if (Map.LineClear((x, y), _path[j])) { _wp = j; _bestWpDist = double.MaxValue; _bestWpTick = tick; break; }
        }
        (int X, int Y) wp = _path[Math.Min(_wp, _path.Count - 1)];
        double d = PassMap.PixelDistance(x, y, wp.X, wp.Y);

        // 到了終點附近卻沒被問靠港：駛離 80 像素再回來（Core 只在候選港改變時才問）。
        if (_wp >= _path.Count - 1 && dest.TownId is int town
            && (Uw4.Bot.Player.SpeedrunFlags.SailFix ? InDockRing(town, x, y) || d < 5 : d < 14))
        {
            _arrivalBounces++;
            if (_arrivalBounces > 6)
            {
                _undockable[town] = _bs.ElapsedDays + 20;
                _log.Add($"[導航] 到了 {_bs.TownName(town)} 附近反覆回繞仍未被問靠港，改目的地為最近其他港");
                int alt = NearestKnownTown(x, y, town);
                if (alt >= 0) SetDestination(SeaDestination.Town(W, alt, "回繞失敗改港"));
                return (x, y);
            }
            StartDetour(x, y, 90, 30);
            return _detour!.Value;
        }

        // 卡點：80 tick 內對目前航點沒有明顯接近 → 換一條路（偏轉繞行）。
        if (d < _bestWpDist - 4)
        {
            _bestWpDist = d;
            _bestWpTick = tick;
        }
        else if (tick - _bestWpTick > 80)
        {
            StuckReplans++;
            _replans++;
            // Phase 3.7：同一個港的脫困次數跨「重設目的地」累計（主線／緊急改道會把目的地改來改去，每段的計數歸零，
            // 赫德拉姆在班加西入口外卡了 90 多次、16 天到斷糧）。60 天內累計 ≥ 15 次＝這個入口進不去。
            if (dest.TownId is int st0)
            {
                var c = _portStuck.GetValueOrDefault(st0);
                if (_bs.ElapsedDays - c.Day > 60) c = (0, _bs.ElapsedDays);
                _portStuck[st0] = (c.N + 1, c.Day);
                if (c.N + 1 >= 15) _destReplans = Math.Max(_destReplans, 13);
            }
            if (++_destReplans > 12 && dest.TownId is int stuckTown)
            {
                // 同一個目的地脫困 12 次以上（港口入口繞不進去、海峽卡住）：判定到不了，改去最近的其他已知港。
                // 不改的話「目的港就是最近港」時緊急改道也不會觸發，會一直卡到船員餓死（Phase 3 伍丁在班加西外海卡 341 次）。
                int alt = NearestKnownTown(x, y, stuckTown);
                if (alt >= 0)
                {
                    EmergencyDiversions++;
                    OnDiversion?.Invoke(stuckTown);
                    _log.Add($"[導航] 第 {_bs.Steps} 步 往 {_bs.TownName(stuckTown)} 脫困 {_destReplans} 次仍到不了 → 改去 {_bs.TownName(alt)}");
                    SetDestination(SeaDestination.Town(W, alt, "緊急：卡住改港"));
                    return (x, y);
                }
            }
            // 把「卡住的方向」前方的格記成難走（3×3），脫困後重算 A* 就會換條路，而不是一再撞同一個岬角。
            double len = Math.Max(1, PassMap.PixelDistance(x, y, wp.X, wp.Y));
            int ax = x + (int)(PassMap.WrapDx(wp.X - x) * Math.Min(1, 24 / len)), ay = y + (int)((wp.Y - y) * Math.Min(1, 24 / len));
            int atx = PassMap.Wrap((ax + Uw4Constants.WORLD_PIXEL_WIDTH) / PassMap.Tile), aty = ay / PassMap.Tile;
            for (int ddy = -1; ddy <= 1; ddy++)
                for (int ddx = -1; ddx <= 1; ddx++)
                    if (aty + ddy >= 0 && aty + ddy < PassMap.H) _avoid.Add((aty + ddy) * PassMap.W + PassMap.Wrap(atx + ddx));
            if (_log.Count < 20000) _log.Add($"[導航] 第 {_bs.Steps} 步 ({x},{y}) 往航點 ({wp.X},{wp.Y}) 80 tick 沒接近，脫困重算（第 {_replans} 次；避開格 {_avoid.Count}）");
            StartDetour(x, y, 60 + 20 * (_replans % 4), 40);
            _bestWpDist = double.MaxValue;
            _bestWpTick = tick;
            return _detour!.Value;
        }
        return wp;
    }

    private readonly Dictionary<int, (int X, int Y)> _dockApproach = new();

    /// <summary>入口座標不在靠港半徑內而改用的終點次數（報告用）。</summary>
    public int DockApproachFixes { get; private set; }

    /// <summary>
    /// Phase 3.8：Core 的靠港詢問看「艦隊離 (MapX＋偏移, MapY＋偏移) ≤ 偏移＋16」（SailingRules.ScanNearbyPort；偏移＝大港 24、小港 16），
    /// 但有些港的 SeaEntry 本身就在這個半徑外（卡利亥特 44 像素＞40、班加西 33＞32）：Bot 開到入口也永遠不會被問停靠，只能回繞到斷糧
    ///（Phase 3.8 第一版杏太郎在卡利亥特外回繞到可航行 0 天）。改用半徑內、可航行、從入口 A* 開得到、離入口最近的海格當終點。
    /// </summary>
    public (int X, int Y) DockApproach(int town)
    {
        if (_dockApproach.TryGetValue(town, out var cached)) return cached;
        TownStatic st = W.TownStatics[town];
        int off = st.IsMajorPort ? 24 : 16, r = off + 16;
        int cx = st.MapX + off, cy = st.MapY + off;
        (int X, int Y) best = (st.SeaEntryX, st.SeaEntryY);
        double entryD = PassMap.PixelDistance(st.SeaEntryX, st.SeaEntryY, cx, cy);
        // 入口離中心不到「半徑 − 10」就夠用（船停在終點前十幾像素也還在半徑內）；否則找更靠近中心的海格（至少近 4 像素）。
        if (entryD > r - 10)
        {
            double bestC = entryD - 4;
            int ctx = (cx + Uw4Constants.WORLD_PIXEL_WIDTH) / PassMap.Tile, cty = cy / PassMap.Tile;
            for (int dy = -3; dy <= 3; dy++)
            {
                for (int dx = -3; dx <= 3; dx++)
                {
                    int tx = ctx + dx, ty = cty + dy;
                    if (Map.Level(tx, ty) < 1) continue;
                    int px = PassMap.Wrap(tx) * PassMap.Tile + PassMap.Tile / 2, py = ty * PassMap.Tile + PassMap.Tile / 2;
                    double dc = PassMap.PixelDistance(px, py, cx, cy);
                    if (dc >= bestC) continue;
                    if (Map.FindPath(st.SeaEntryX, st.SeaEntryY, px, py, 20000) == null) continue;
                    bestC = dc;
                    best = (px, py);
                }
            }
            if (best != (st.SeaEntryX, st.SeaEntryY))
            {
                DockApproachFixes++;
                if (_log.Count < 20000) _log.Add($"[導航] {_bs.TownName(town)} 的入口 ({st.SeaEntryX},{st.SeaEntryY}) 離靠港判定中心 {entryD:F0}（半徑 {r}，太邊緣：船停在入口前就不會被問停靠）→ 終點改用 ({best.X},{best.Y})");
            }
        }
        _dockApproach[town] = best;
        return best;
    }

    /// <summary>朝一個開闊海面方向退開一段（依序試 8 個方向，挑離陸地最遠的）。</summary>
    private void StartDetour(int x, int y, int distance, int ticks)
    {
        int bestScore = -1;
        (int, int) best = (x, y + distance);
        int rot = _replans * 3;
        for (int k = 0; k < 8; k++)
        {
            double a = (k + rot) * Math.PI / 4;
            int tx = x + (int)(Math.Cos(a) * distance), ty = y + (int)(Math.Sin(a) * distance);
            if (!Map.LineClear((x, y), (tx, ty)) && Map.LevelAtPixel(tx + Uw4Constants.WORLD_PIXEL_WIDTH, ty) == 0) continue;
            int score = Map.LevelAtPixel(tx + Uw4Constants.WORLD_PIXEL_WIDTH, ty) * 10 + (Map.LineClear((x, y), (tx, ty)) ? 5 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = (tx, ty);
            }
        }
        _detour = best;
        _detourTicks = ticks;
    }

    /// <summary>水糧、耐久、疲勞不足 → 改道最近的已知港（只改一次，直到靠港重新規劃）。</summary>
    private double _destEstDays = 15;
    private double _destStartPx;
    private int _frX = int.MinValue, _frY;
    private uint _frTick, _unfreezeUntil, _frLastCheck;
    private int _unfreezeHeading;

    /// <summary>脫困機動次數（報告用）。</summary>
    public int Unfreezes { get; private set; }

    // Phase 3.8：同一個卡點（40 像素內）試過、卻沒把船帶走的脫困航向（下次不再選）。
    private (int X, int Y) _frSpot = (int.MinValue, 0);
    private readonly List<int> _frFailed = new();
    private int _frHeadingTried = -1;
    private int _frSpotCount;

    /// <summary>
    /// 船 2 天內位移不到 12 像素：回傳脫困航向；沒卡住回 null。
    /// Phase 3.8：①「2 天不動」也計入同目的地的脫困次數（_destReplans）與同港累計（_portStuck），不會繞過脫困改港門檻；
    /// ② 脫困改成「往開闊海面拉出」：在 16 個方向裡挑前方 320 像素開闊海水比例最高（再看估計船速）的方向，固定走 2 天（同一卡點第 2 次起 2.5 天），
    /// 再從開闊海面重算航線——Phase 3.7 華梅在馬尼拉灣口的窄水道每次都挑「最快」的北向，其實被岸擋住，40 天位置完全不變到斷糧；
    /// ③ 同一卡點上一次的脫困航向沒把船帶走（仍在 40 像素內）就記下、不再選。水糧不多（≤ 8 天）時只拉 1 天。
    /// </summary>
    /// <summary>對照實驗：UW4BOT_OLDNAV=1 改回 Phase 3.7 的脫困（10 像素、半天、挑最快）並關閉水糧求生線。</summary>
    private static readonly bool OldNav = Environment.GetEnvironmentVariable("UW4BOT_OLDNAV") == "1";

    private int? Unfreeze(int x, int y)
    {
        if (OldNav) return UnfreezeOld(x, y);
        uint now = W.WorldTick;
        if (now < _unfreezeUntil) return _unfreezeHeading;
        // a gap of more than a day since the last check means the fleet sat in port: that is not being stuck at sea
        bool portGap = now - _frLastCheck > BotSession.TicksPerDay; _frLastCheck = now;
        if (_frX == int.MinValue || PassMap.PixelDistance(x, y, _frX, _frY) > 12 || now < _frTick || portGap)
        {
            _frX = x;
            _frY = y;
            _frTick = now;
            return null;
        }
        if (now - _frTick < 2 * BotSession.TicksPerDay) return null;
        // 同一卡點（40 像素內）：上一次試的航向沒用 → 記下
        if (_frSpot.X != int.MinValue && PassMap.PixelDistance(x, y, _frSpot.X, _frSpot.Y) <= 40)
        {
            _frSpotCount++;
            if (_frHeadingTried >= 0 && !_frFailed.Contains(_frHeadingTried)) _frFailed.Add(_frHeadingTried);
        }
        else
        {
            _frSpot = (x, y);
            _frSpotCount = 1;
            _frFailed.Clear();
        }
        // ① 計入同目的地脫困次數（和「80 tick 沒接近」同一個計數器）
        if (Destination?.TownId is int st0)
        {
            _destReplans++;
            var c = _portStuck.GetValueOrDefault(st0);
            if (_bs.ElapsedDays - c.Day > 60) c = (0, _bs.ElapsedDays);
            _portStuck[st0] = (c.N + 1, c.Day);
            if (c.N + 1 >= 15) _destReplans = Math.Max(_destReplans, 13);
        }
        PassMap map = Map;
        int best = -1;
        double bestV = double.MinValue, maxV = 1;
        for (int k = 0; k < 16; k++) maxV = Math.Max(maxV, EstimateSpeed(k * 16, x, y));
        int toDest = Destination != null ? Sail.DirectionTo(x, y, Destination.X, Destination.Y) : -1;
        for (int k = 0; k < 16; k++)
        {
            int h = (k * 16) & 255;
            if (_frFailed.Any(b => Math.Abs(SignedAngle(h - b)) < 24)) continue;
            int tx = x + Sail.Dir(h) * 48 / 256, ty = y - Sail.Dir((h + 64) & 255) * 48 / 256;
            if (!map.LineClear((x, y), (tx, ty))) continue;
            double open = OpenSea(x, y, h);
            double v = EstimateSpeed(h, x, y) / maxV;
            // 兼顧目的地方位：背對目的地的順風方向拉出去之後常常回不來（種子 2 拉斯帕馬斯港外往東南拉了 2 天，逆風回不了港到斷糧）。
            double toward = toDest < 0 ? 1 : 0.45 + 0.55 * (Math.Cos(SignedAngle(h - toDest) * Math.PI / 128) + 1) / 2;
            double score = open * open * (0.35 + 0.65 * v) * toward;
            if (score > bestV)
            {
                bestV = score;
                best = h;
            }
        }
        _frTick = now;
        if (best < 0)
        {
            _frFailed.Clear();
            return null;
        }
        Unfreezes++;
        OpenSeaPullouts++;
        _frHeadingTried = best;
        _unfreezeHeading = best;
        // 同一卡點第一次只拉半天（多半只是港口外逆風轉向）；第二次起才拉 2～2.5 天到開闊海面重算（華梅馬尼拉灣口那種真卡住）。
        double pullDays = _frSpotCount <= 1 ? 0.5 : SailableDays() <= 8 ? 1 : _frSpotCount >= 3 ? 2.5 : 2;
        _unfreezeUntil = now + (uint)(BotSession.TicksPerDay * pullDays);
        _path = null;
        _detour = null;
        if (_log.Count < 20000) _log.Add($"[導航] 第 {_bs.ElapsedDays} 天 ({x},{y}) 2 天位移 < 12 像素（往 {Destination?.Why}；同目的地脫困第 {_destReplans} 次）→ 往開闊海面拉出：航向 {best}（前方開闊 {OpenSea(x, y, best):P0}）走 {pullDays} 天後重算進港航線{(_frFailed.Count > 0 ? $"（排除無效航向 {string.Join(",", _frFailed)}）" : "")}");
        return best;
    }

    /// <summary>Phase 3.7 的脫困（對照實驗用）。</summary>
    private int? UnfreezeOld(int x, int y)
    {
        uint now = W.WorldTick;
        if (now < _unfreezeUntil) return _unfreezeHeading;
        // a gap of more than a day since the last check means the fleet sat in port: that is not being stuck at sea
        bool portGap = now - _frLastCheck > BotSession.TicksPerDay; _frLastCheck = now;
        if (_frX == int.MinValue || PassMap.PixelDistance(x, y, _frX, _frY) > 10 || now < _frTick || portGap)
        {
            _frX = x;
            _frY = y;
            _frTick = now;
            return null;
        }
        if (now - _frTick < 2 * BotSession.TicksPerDay) return null;
        int best = -1;
        double bestV = 0;
        int seed = (int)(now / BotSession.TicksPerDay) * 37;
        for (int k = 0; k < 16; k++)
        {
            int h = (k * 16 + seed) & 255;
            int tx = x + Sail.Dir(h) * 80 / 256, ty = y - Sail.Dir((h + 64) & 255) * 80 / 256;
            if (!Map.LineClear((x, y), (tx, ty))) continue;
            double v = EstimateSpeed(h, x, y);
            if (v > bestV)
            {
                bestV = v;
                best = h;
            }
        }
        _frTick = now;
        if (best < 0) return null;
        Unfreezes++;
        _unfreezeHeading = best;
        _unfreezeUntil = now + BotSession.TicksPerDay / 2;
        _path = null;
        _detour = null;
        return best;
    }

    /// <summary>航向 h 從 (x,y) 往前 24..320 像素的開闊海水比例（PassMap 等級 2＝外海；碰到陸地之後的取樣都算 0）。</summary>
    private double OpenSea(int x, int y, int h)
    {
        int sea = 0;
        for (int k = 1; k <= 14; k++)
        {
            int d = 24 * k;
            int px = x + Sail.Dir(h) * d / 256, py = y - Sail.Dir((h + 64) & 255) * d / 256;
            int lv = Map.LevelAtPixel(px + Uw4Constants.WORLD_PIXEL_WIDTH, py);
            if (lv == 0) break;
            if (lv >= 2) sea++;
        }
        return sea / 14.0;
    }

    /// <summary>航程逾時改港的次數（報告用）。</summary>
    public int OvertimeDiversions { get; private set; }

    private void CheckEmergency(int x, int y)
    {
        // Phase 3.6 航程逾時看門狗：這一段走了「估計天數 × 2 ＋ 6」（至少 20 天）還沒到（被追擊後迷航、港口繞不進去、卡在岬角），
        // 不管是不是已經在緊急改道，都改去最近的「其他」已知港（至少 10 天）——Phase 3.6 試跑伍丁海戰撤退後在馬尼拉外海打轉 88 天斷糧回標題。
        double legDays = (W.WorldTick - _destSetTick) / (double)BotSession.TicksPerDay;
        // Phase 3.9 疲勞看門狗：海上疲勞（Core FleetDailyRules：航行第 10 天起每天約 +1～2、高緯度再 +1）到 100 後每天少一成水手。
        // 拉斐爾種子 1 盧安達→開普敦逆風南下 57 天，水糧還夠 18 天，卻在疲勞 100 後水手崩潰回標題——原本的緊急改道只看水糧與船況。
        // 疲勞 ≥ 60 而且「目前疲勞＋1.6×到目的港剩餘天數 ≥ 98」→ 改去估計比目的港近的最近港（住旅館恢復）。
        int fatNow = _bs.PlayerFleet.Fatigue;
        if (_fatSamples.Count == 0 || _fatSamples[^1].Day != _bs.ElapsedDays)
        {
            _fatSamples.Add((_bs.ElapsedDays, fatNow));
            if (_fatSamples.Count > 4) _fatSamples.RemoveAt(0);
        }
        double fatRate = FatigueRate();
        if (!Uw4.Bot.Player.Phase39Flags.NoFatigue && Destination != null && fatNow >= 50)
        {
            int? fd = Destination.TownId;
            double remain = fd is int fdId
                ? EstimateDays(x, y, fdId)
                : PassMap.PixelDistance(x, y, Destination.X, Destination.Y) * 1.35 / Math.Max(20, Math.Max(PixelsPerDay, LongPixelsPerDay * 0.9));
            // Phase 4.3（常駐安全）：TownId == null（如順路補給村卡里比布 #9、海上探索、攻港）原本完全跳過疲勞看門狗，導致麗璐 S4／蒂雅 S3 剩 40 天水糧卻疲勞 100 陣亡。
            bool fatTrigger = fd != null ? fatNow + remain * fatRate >= 98 : (fatNow >= 65 && (fatNow + remain * fatRate >= 95 || fatNow >= 80));
            if (fatTrigger)
            {
                int alt = -1;
                double best = fd != null ? remain - 1 : Math.Max(remain + 2, 18);
                for (int tw = 0; tw < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); tw++)
                {
                    if (fd == tw || !Uw4.Core.Rules.TownQueries.IsActive(W, tw) || IsHostileMonopoly(tw)) continue;
                    // Phase 4.2b：疲勞改道只選「沒怒氣、有旅館、最近沒靠港失敗」的港（伍丁種子 5 第 9373～9415 天反覆改道怒氣中的哈瓦那被拒靠港，疲勞 100 水手歸零回標題）。
                    if (!Uw4.Bot.Player.Phase42Flags.NoEscape42 && (AngryBlocked(tw) || (W.Towns[tw].FacilityBitmask & (1u << 8)) == 0 || (_undockable.TryGetValue(tw, out long ub) && _bs.ElapsedDays < ub))) continue;
                    double dd = EstimateDays(x, y, tw);
                    if (dd < best)
                    {
                        best = dd;
                        alt = tw;
                    }
                }
                if (alt >= 0)
                {
                    _villageResume = null;
                    _villageTarget = -1;
                    FatigueDiversions++;
                    EmergencyDiversions++;
                    string curLabel = fd is int fdl ? _bs.TownName(fdl) : Destination.Why;
                    _log.Add($"[導航] 第 {_bs.ElapsedDays} 天 疲勞 {fatNow}（每天 +{fatRate:F1}）、到 {curLabel} 還要約 {remain:F0} 天（到港前會到 100、水手開始崩潰）→ 改去 {_bs.TownName(alt)}（約 {best:F0} 天）");
                    SetDestination(SeaDestination.Town(W, alt, "緊急：疲勞過高"));
                    return;
                }
            }
        }
        if (Destination?.TownId is int cur && (legDays > Math.Max(10, _destEstDays * 2 + 6) || (legDays > _destEstDays + 8 && SailableDays() < 8))
            && !(legDays <= Math.Max(10, _destEstDays * 2 + 6) && NearestKnownTown(x, y) == cur))
        {
            int alt = NearestKnownTown(x, y, cur);
            // 已知港都比目的地遠（蒂雅剛橫渡大西洋、只認得新大陸的港）：改挑最近的任何開放港（未發現的港靠近時 Core 一樣會問停靠），
            // 絕不為了「已知」而掉頭橫渡大洋；連這種港都比目的地遠，就清掉避開格從新位置重算，照原目的地走。
            double curPx = PassMap.PixelDistance(x, y, W.TownStatics[cur].SeaEntryX, W.TownStatics[cur].SeaEntryY);
            if (alt < 0 || PassMap.PixelDistance(x, y, W.TownStatics[alt].SeaEntryX, W.TownStatics[alt].SeaEntryY) > curPx * 1.2)
            {
                alt = -1;
                double bd = curPx * 1.2;
                for (int tw = 0; tw < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); tw++)
                {
                    if (tw == cur || !Uw4.Core.Rules.TownQueries.IsActive(W, tw) || IsHostileMonopoly(tw)) continue;
                    double dd = PassMap.PixelDistance(x, y, W.TownStatics[tw].SeaEntryX, W.TownStatics[tw].SeaEntryY);
                    if (dd < bd)
                    {
                        bd = dd;
                        alt = tw;
                    }
                }
            }
            // Phase 3.7：同一個目的港已經逾時重算過一次還是到不了（港口入口繞不進去）→ 這次接受最近的其他已知港（就算比較遠）。
            if (alt < 0 && _overtimeResets >= 1) alt = NearestKnownTown(x, y, cur);
            if (alt < 0)
            {
                _overtimeResets++;
                _avoid.Clear();
                _path = null;
                _destSetTick = W.WorldTick;
                _destEstDays = Math.Max(5, _destEstDays / 2);
                _log.Add($"[導航] 第 {_bs.Steps} 步 往 {_bs.TownName(cur)} 逾時，但沒有更近的港：清掉避開格重算航線");
            }
            if (alt >= 0)
            {
                OvertimeDiversions++;
                EmergencyDiversions++;
                OnDiversion?.Invoke(cur);
                _log.Add($"[導航] 第 {_bs.Steps} 步 往 {_bs.TownName(cur)} 已走 {(W.WorldTick - _destSetTick) / BotSession.TicksPerDay} 天（估計 {_destEstDays:F0} 天）仍未到、可航行 {SailableDays()} 天 → 改去 {_bs.TownName(alt)}");
                SetDestination(SeaDestination.Town(W, alt, "緊急：航程逾時改港"));
                return;
            }
        }
        // Phase 3.8 水糧求生線（緊急改道中也做）：卡在目的港入口附近（進不去）時，剩餘可航行天數一降到
        // 「到最近其他已知港估計天數 × 1.3 ＋ 4」以內（而且還到得了）就強制放棄原目的港、改去那個港，
        // 絕不撐到 0 天水糧（Phase 3.7 赫德拉姆在班加西外海、華梅在馬尼拉灣口都是卡到可航行 0 天才改道）。
        if (!OldNav && Destination?.TownId is int curT && legDays >= 1)
        {
            int sd = SailableDays();
            int altT = NearestKnownTown(x, y, curT);
            if (altT >= 0)
            {
                double altDays = EstimateDays(x, y, altT), destDays = EstimateDays(x, y, curT);
                double destPx = PassMap.PixelDistance(x, y, W.TownStatics[curT].SeaEntryX, W.TownStatics[curT].SeaEntryY);
                // 只處理「卡在目的港入口附近」（250 像素內、同目的地脫困 ≥ 4 次、或就在剛脫困過的卡點）：遠洋途中的水糧不足交給下面原本的緊急改道。
                bool stuckish = destPx < 250 && (_destReplans >= 4 || (_frSpot.X != int.MinValue && _frSpotCount >= 1 && PassMap.PixelDistance(x, y, _frSpot.X, _frSpot.Y) <= 60));
                // 目的港比替代港近得多（3 倍以上）時要卡得很嚴重（脫困 ≥ 8 次）才放棄——第一版蒂雅在開普敦外 2 天處被改道回 37 天外的盧安達。
                bool stuckHard = _destReplans >= 8 || _frSpotCount >= 3;
                if (stuckish && destDays * 3 < altDays && !stuckHard) stuckish = false;
                // 替代港要「現有水糧到得了」（估計天數 ≤ 可航行天數）；第一版允許 +1 天，伍丁往 9.5 天外的錫蘭改道、半路斷糧。
                if (stuckish && altDays <= sd && sd <= altDays * 1.3 + 4)
                {
                    SupplyBailouts++;
                    EmergencyDiversions++;
                    OnDiversion?.Invoke(curT);
                    _log.Add($"[導航] 第 {_bs.ElapsedDays} 天 ({x},{y}) 水糧求生線：可航行 {sd} 天 ≤ 到 {_bs.TownName(altT)} 估計 {altDays:F1} 天×1.3＋4（往 {_bs.TownName(curT)} 已脫困 {_destReplans} 次、入口外 {destPx:F0} 像素）→ 放棄原目的港改去 {_bs.TownName(altT)}");
                    SetDestination(SeaDestination.Town(W, altT, "緊急：水糧求生線改港"));
                    return;
                }
            }
        }
        if (Destination?.Why.StartsWith("緊急", StringComparison.Ordinal) == true) return;
        int days = SailableDays();
        // 出港頭 2 天（出河口、港邊轉向，速度估計還不準）只在真的快斷糧時才改道，避免巴斯拉這種河港一出港就誤判折返。
        bool early = W.WorldTick - _destSetTick < 2 * BotSession.TicksPerDay;
        if (early && days > 3 && MinHullRatio() >= 0.3) return;
        // 海面座標目的地（海上探索、補給村、追艦隊）：用直線×1.3 估。第一版一律當 999 天，出海兩天就「緊急」折返——
        // 這是 Phase 3 海上探索 0 次的原因（拉斐爾拿到北海霸者之地圖後，往 (20568,3096) 出港 30 多次都在第 2 天折回阿姆斯特丹）。
        double need = Destination?.TownId is int t ? EstimateDays(x, y, t)
            : Destination != null ? PassMap.PixelDistance(x, y, Destination.X, Destination.Y) * 1.3 / Math.Max(20, Math.Max(PixelsPerDay, LongPixelsPerDay * 0.9)) + 1
            : 999;
        // Phase 3.6：走了 8 天以上就用「實際每天縮短的直線距離」估剩下要幾天（逆風搶風、繞岬角時比名目航速慢很多）；
        // 蒂雅橫渡大西洋估 47 天、走了 61 天還沒到、只剩 7 天水糧才發現。
        legDays = (W.WorldTick - _destSetTick) / (double)BotSession.TicksPerDay;
        double progressNeed = 0;
        if (Destination != null && legDays >= 8)
        {
            double rem = Destination.TownId is int t2 ? PassMap.PixelDistance(x, y, W.TownStatics[t2].SeaEntryX, W.TownStatics[t2].SeaEntryY) : PassMap.PixelDistance(x, y, Destination.X, Destination.Y);
            double rate = (_destStartPx - rem) / legDays;
            // 只在「確實在接近」時用（繞好望角這類航線一開始會先遠離目標，淨進度為負，不能拿來判斷）。
            if (rate > 2) need = Math.Max(need, progressNeed = Math.Min(rem / rate + 1, 999));
        }
        // Phase 3.7：已經在目的港外面脫困 6 次以上（入口繞不進去）→ 水糧要夠到「最近的其他港」才算夠，
        // 否則等到只剩 3 天才改道，已經到不了別的港（赫德拉姆班加西外海斷糧）。
        if (Destination?.TownId is int pinned && _destReplans >= 6 && PassMap.PixelDistance(x, y, W.TownStatics[pinned].SeaEntryX, W.TownStatics[pinned].SeaEntryY) < 200
            && NearestKnownTown(x, y, pinned) is int alt2 && alt2 >= 0)
            need = Math.Max(need, EstimateDays(x, y, alt2) + 2);
        // 判斷「不夠到目的地」要連續成立一段時間（≥ 1 天）才改道：出河口、繞岬角時瞬間航速很低，估出來的天數會暴增
        //（Phase 3.5 實跑：盧安達→開普敦出港第 3 天估成 54 天，反覆折返 62 次）。
        bool shortNow = days < need + 1;
        if (!shortNow) _shortSinceTick = 0;
        else if (_shortSinceTick == 0) _shortSinceTick = W.WorldTick;
        bool persistent = shortNow && W.WorldTick - _shortSinceTick >= BotSession.TicksPerDay * 3 / 2;
        bool lowSupply = CommitLeg ? days <= 5 || (persistent && days < need * 0.9) : days <= 3 || (persistent && days < need + 1);
        // Phase 4.3：海面座標探索在出港前 10 天內若離最近已知港還留有充裕安全餘裕（可航行 > 最近港天數 + 5 且 > 6 天），
        // 不因沿岸瞬間逆風把 need 拉高 1～2 天就反覆中止折返（超過 10 天則照常緊急改道，避免無解座標重試打轉）。
        if (!Uw4.Bot.Player.Phase43Flags.NoCommit43 && lowSupply && Destination != null && Destination.TownId == null
            && (legDays < 10 || Destination.Why.Contains("補給村")) && days > 6 && need <= days * 1.4)
        {
            int nearSea = NearestKnownTown(x, y);
            double margin = !Uw4.Bot.Player.Phase44Flags.NoVillage44 && Destination.Why.Contains("補給村") ? 2.5 : 5;
            if (nearSea >= 0 && EstimateDays(x, y, nearSea) + margin < days) lowSupply = false;
        }
        bool africaStarve = Uw4.Bot.Player.SpeedrunFlags.AfricaFix && AfricaLeg();
        // SAIL_FIX: the same on any port-to-port ocean leg with 8+ days to go (Atlantic crossings, long Indian Ocean legs);
        // not on short hops, where the strategy may turn the fleet to a siege or a sea op before it docks (rich s14 off Crete).
        if (lowSupply && (africaStarve || Uw4.Bot.Player.SpeedrunFlags.SailFix && Destination?.TownId != null) && _destReplans < 3)
        {
            // AFRICA_FIX: with no water and food left only fatigue grows faster (+3/day, FleetDailyRules); sailors are lost at 100.
            // Keep sailing while the leg ends below the fatigue limit; the Kalibib detour keeps room for the half after the village.
            // Not once the fleet has had to work itself loose on this leg (stuck off a cape or a port entrance).
            // Remaining days at the long-run speed (or the measured progress after 8 days): the speed just out of port is not the leg's.
            double longNeed = Math.Max(progressNeed, Destination?.TownId is int lt ? EstimateDays(x, y, lt, longRun: true)
                : PassMap.PixelDistance(x, y, Destination!.X, Destination.Y) * 1.3 / Math.Max(20, LongPixelsPerDay) + 1);
            double reach = StarveReach();
            if (longNeed + 1 <= reach && (africaStarve || longNeed >= 8))
            {
                lowSupply = false;
                if (_bs.ElapsedDays != _starveLogDay && _log.Count < 20000)
                {
                    _starveLogDay = _bs.ElapsedDays;
                    _log.Add($"[非洲] 第 {_bs.ElapsedDays} 天 ({x},{y}) 可航行 {days} 天、還要約 {longNeed:F0} 天；疲勞 {_bs.PlayerFleet.Fatigue}（每天 +{fatRate:F1}），斷糧後還能走約 {reach:F0} 天 → 繼續往 {Destination?.Why}");
                }
            }
        }
        bool hull = MinHullRatio() < 0.3;
        bool fatigue = _bs.PlayerFleet.Fatigue >= 90;
        if (!lowSupply && !hull && !fatigue) return;
        int nearest = NearestKnownTown(x, y);
        bool stuckAtDest = false;
        // Phase 3.7：目的港就是最近港、但已經在它外面脫困 6 次以上（入口繞不進去，赫德拉姆在班加西外海 13 天到斷糧）→ 改去最近的「其他」港。
        if (lowSupply && Destination?.TownId is int stuckDest && nearest == stuckDest && _destReplans >= 6)
        {
            int other = NearestKnownTown(x, y, stuckDest);
            if (other >= 0)
            {
                nearest = other;
                stuckAtDest = true;
            }
            _destReplans = 0;
        }
        if (hull && !lowSupply && !fatigue)
        {
            // 船體耐久過低：要去「能修船」的港（有造船廠）；正在去的就是造船廠港就照走。
            if (Destination?.TownId is int dt0 && (W.Towns[dt0].FacilityBitmask & 4u) != 0) return;
            int yard = NearestKnownTown(x, y, -1, needShipyard: true);
            if (yard >= 0 && EstimateDays(x, y, yard) <= Math.Max(3, days - 2)) nearest = yard;
            // NAV_FIX: no shipyard in reach -> a port that cannot repair only starts a dock/depart loop
            // (P5 Africa: 綠角／開普敦 without a shipyard, thousands of days at hull < 30%). Keep the planned leg.
            else if (Uw4.Bot.Player.SpeedrunFlags.NavFix) return;
        }
        if (nearest < 0 || nearest == Destination?.TownId) return;
        double nd = EstimateDays(x, y, nearest);
        // 目的港比最近港更近或差不多：照原計畫走（但卡在目的港外面時例外，見上）。
        if (Destination?.TownId is int dt && EstimateDays(x, y, dt) <= nd + 1 && !stuckAtDest) return;
        // Phase 4.4（通用）：補給村本身即免費補滿 100% 水糧——過半程後補給村比最近城鎮更近且續航有把握時繼續進村，
        // 避免離開北海道 #18 往科爾夫 #22 時因大阪越來越遠而反覆緊急折返（拉斐爾 S4 連退 6 次耗 982 天、華梅 S2 卡東亞證）。
        if (!Uw4.Bot.Player.Phase44Flags.NoVillage44 && lowSupply && !hull && !fatigue && Destination is { TownId: null } vd && vd.Why.Contains("補給村"))
        {
            double vSpd = Math.Max(40, Math.Max(PixelsPerDay, LongPixelsPerDay * 0.85));
            double vDays = PassMap.PixelDistance(x, y, vd.X, vd.Y) * 1.25 / vSpd + 1;
            if (vDays <= nd + 1 && days >= vDays * 0.75) return;
        }
        EmergencyDiversions++;
        if (Destination?.TownId is int failed)
        {
            OnDiversion?.Invoke(failed);
            if (lowSupply)
            {
                _turnBacks.Add((_bs.ElapsedDays, W.PlayerFleetDepartureTownId, failed));
                if (_turnBacks.Count > 200) _turnBacks.RemoveAt(0);
            }
        }
        string why = lowSupply ? $"緊急：可航行 {days} 天、目的地約需 {need:F0} 天（航速 {PixelsPerDay:F0}／長期 {LongPixelsPerDay:F0} 像素/天）" : hull ? "緊急：船體耐久過低" : "緊急：疲勞過高";
        _log.Add($"[導航] 第 {_bs.Steps} 步 {why} → 改去 {_bs.TownName(nearest)}");
        SetDestination(SeaDestination.Town(W, nearest, why));
    }

    private long _starveLogDay = -1;

    /// <summary>疲勞增速：最近幾天實測（高緯度、長航程時每天 4～6），至少 1.6。</summary>
    private double FatigueRate() => _fatSamples.Count >= 2 && _fatSamples[^1].Day > _fatSamples[0].Day
        ? Math.Max(1.6, (double)(_fatSamples[^1].Fat - _fatSamples[0].Fat) / (_fatSamples[^1].Day - _fatSamples[0].Day)) : 1.6;

    /// <summary>AFRICA_FIX: days the fleet can sail before fatigue reaches 85, counting +3/day once water and food are gone
    /// (also for the Kalibib detour: a lower limit there kept the slower normal fleet turning back, see X_非洲航段.md).</summary>
    private double StarveReach()
    {
        const double limit = 85;
        double rate = FatigueRate();
        int fat0 = _bs.PlayerFleet.Fatigue, days = SailableDays();
        double dryFat = fat0 + rate * days;
        return dryFat >= limit ? (limit - fat0) / rate : days + (limit - dryFat) / (rate + 3);
    }

    /// <summary>AFRICA_FIX: a leg from an African port to an African port (directly or through the Kalibib village detour).</summary>
    private bool AfricaLeg()
    {
        int? dest = Destination?.TownId ?? (_villageTarget == KalibibVillage ? _villageResume?.TownId : null);
        int from = W.PlayerFleetDepartureTownId;
        return dest is int d && from < W.Towns.Length && TownQueries.RegionOf(W, from) == AfricaRegion && TownQueries.RegionOf(W, d) == AfricaRegion;
    }

    private const int AfricaRegion = 2, KalibibVillage = 9;

    private void TrackSpeed(int x, int y)
    {
        uint tick = W.WorldTick;
        if (_speedX < 0 || tick < _speedTick)
        {
            _speedX = x;
            _speedY = y;
            _speedTick = tick;
            return;
        }
        uint dt = tick - _speedTick;
        if (dt >= 24)
        {
            double v = PassMap.PixelDistance(_speedX, _speedY, x, y) / dt;
            if (v > 0.2 && v < 20)
            {
                _pxPerTick = _pxPerTick * 0.7 + v * 0.3;
                _longPxPerTick = _longPxPerTick * 0.97 + v * 0.03;
            }
            _speedX = x;
            _speedY = y;
            _speedTick = tick;
        }
        if (x != _lastX || y != _lastY)
        {
            _lastX = x;
            _lastY = y;
            _lastMoveTick = tick;
        }
    }

    // ───────────────────────── 海上主動避敵（Phase 3.5） ─────────────────────────

    /// <summary>艦隊戰力估計（Phase 3.9：(耐久＋2×水手)×火力係數；電腦範本艦照 Core 公式估水手，見 WarPower）。</summary>
    public double FleetPower(Fleet f) => War.FleetPower(f);

    public double MyPower() => War.MyPower();

    /// <summary>
    /// 附近（400 像素內）會攻擊我方的艦隊（Core 的 NavalBattleRules.ClassifyEncounter：海盜、交戰中、戰略態勢針對玩家）且戰力不弱於我方 55% 的，
    /// 取最近的一支。遭遇條件是雙方兩軸距離都 &lt; 96 像素（DistClass 0），所以在那之前轉向拉開就不會開戰。
    /// </summary>
    public (int X, int Y, double Dist, double Ratio)? NearestThreat(int x, int y)
    {
        RuleBook rb = _q.For(W);
        double my = Math.Max(1, MyPower());
        (int, int, double, double)? best = null;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) != 0 || (f.NavigationFlags & 8) == 0 || f.ShipInstanceIds[0] == Uw4Constants.NO_SHIP) continue;
            if (f.ActionOrderMode == 6) continue; // 回港中的艦隊不會配進參戰槽
            double d = PassMap.PixelDistance(x, y, f.PosX, f.PosY);
            if (d > 400 || (best is { } b && d >= b.Item3)) continue;
            Uw4.Core.Rules.NavalBattleRules.EncounterKind kind;
            try { kind = rb.NavalBattle.ClassifyEncounter(f); }
            catch { continue; }
            if (kind == Uw4.Core.Rules.NavalBattleRules.EncounterKind.None) continue;
            double ratio = FleetPower(f) / my;
            if (ratio < 0.55) continue;
            best = (f.PosX, f.PosY, d, ratio);
        }
        return best;
    }

    public int AvoidSteps { get; private set; }

    private (int X, int Y, double Dist, double Ratio)? BoardingFleetOnCourse(int x, int y, int heading)
    {
        RuleBook rules = _q.For(W);
        Fleet? nearest = null;
        double distance = 240;
        foreach (Fleet fleet in W.Fleets)
        {
            // Skip inactive and already encountered fleets, but moored fleets can still attack.
            if ((fleet.NavigationFlags & 5) != 0 || fleet.ActionOrderMode == 6 || fleet.ShipInstanceIds[0] == Uw4Constants.NO_SHIP) continue;
            double d = PassMap.PixelDistance(x, y, fleet.PosX, fleet.PosY);
            if (d >= distance) continue;
            double angle = SignedAngle(Sail.DirectionTo(x, y, fleet.PosX, fleet.PosY) - heading) * Math.PI / 128;
            if (Math.Abs(angle) >= Math.PI / 2 || Math.Abs(d * Math.Sin(angle)) > 100) continue;
            var kind = rules.NavalBattle.ClassifyEncounter(fleet);
            if (kind == NavalBattleRules.EncounterKind.None) continue;
            int flag = fleet.ShipInstanceIds[0];
            if (kind != NavalBattleRules.EncounterKind.Pirate && (flag < 100
                || _bs.Data.Texts.Battle.NpcShips[flag - 100].CannonId != 0)) continue;
            nearest = fleet;
            distance = d;
        }
        return nearest is { } f ? (f.PosX, f.PosY, distance, FleetPower(f) / Math.Max(1, MyPower())) : null;
    }

    /// <summary>
    /// Phase 3.7：(x,y) 半徑 radius 內有會攻擊我方的艦隊，且戰力 ≥ 我方 ratio 倍（看不到戰力時——港內電腦艦隊的 MobileShips 常沒值——
    /// 改用船數：比我方多 2 艘以上）。有就回說明文字，沒有回 null。
    /// </summary>
    public string? ThreatNear(int x, int y, double radius, double ratio)
    {
        RuleBook rb = _q.For(W);
        double my = Math.Max(1, MyPower());
        int myShips = _bs.ShipCount;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) != 0 || (f.NavigationFlags & 8) == 0 || f.ShipInstanceIds[0] == Uw4Constants.NO_SHIP || f.ActionOrderMode == 6) continue;
            double d = PassMap.PixelDistance(x, y, f.PosX, f.PosY);
            if (d > radius) continue;
            Uw4.Core.Rules.NavalBattleRules.EncounterKind kind;
            try { kind = rb.NavalBattle.ClassifyEncounter(f); }
            catch { continue; }
            if (kind == Uw4.Core.Rules.NavalBattleRules.EncounterKind.None) continue;
            double p = FleetPower(f);
            int ships = f.ShipInstanceIds.Count(id => id != Uw4Constants.NO_SHIP);
            if ((p > 0 && p / my >= ratio) || (p <= 0 && ships >= myShips + 2))
                return $"艦隊 #{i} 距 {d:F0} 像素、{ships} 艘、戰力 {(p > 0 ? $"{p:F0}（我方 {my:F0}）" : "未知")}";
        }
        return null;
    }

    /// <summary>除錯：附近 300 像素內的艦隊（旗標、行動模式、遭遇種類、戰力比）。</summary>
    public string DescribeNearbyFleets()
    {
        (int x, int y) = FleetPos();
        RuleBook rb = _q.For(W);
        double my = Math.Max(1, MyPower());
        var parts = new List<string>();
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if (f.ShipInstanceIds[0] == Uw4Constants.NO_SHIP) continue;
            double d = PassMap.PixelDistance(x, y, f.PosX, f.PosY);
            if (d > 300) continue;
            string kind;
            try { kind = rb.NavalBattle.ClassifyEncounter(f).ToString(); } catch (Exception ex) { kind = "例外" + ex.GetType().Name; }
            parts.Add($"#{i} d={d:F0} 旗標={f.NavigationFlags} 模式={f.ActionOrderMode} 勢力={f.ForceId} {kind} 比={FleetPower(f) / my:F1}");
        }
        return string.Join("；", parts);
    }

    /// <summary>有威脅時的航向：在 360 度內挑「往目標的有效速度」與「遠離威脅」的加權最佳，越近越偏重逃開；前方撞陸的不選。</summary>
    private int AvoidHeading(int x, int y, int desired, (int X, int Y, double Dist, double Ratio) th)
    {
        int away = Sail.DirectionTo(th.X, th.Y, x, y);
        double wAway = th.Dist < 160 ? 3.0 : th.Dist < 260 ? 1.5 : 0.6;
        double bestS = double.MinValue;
        int best = desired;
        for (int h = 0; h < 256; h += 8)
        {
            double v = EstimateSpeed(h, x, y);
            int tx = x + Sail.Dir(h) * 60 / 256, ty = y - Sail.Dir((h + 64) & 255) * 60 / 256;
            if (!Map.LineClear((x, y), (tx, ty))) continue;
            double s = v * Math.Cos(SignedAngle(h - desired) * Math.PI / 128) + wAway * v * Math.Cos(SignedAngle(h - away) * Math.PI / 128);
            if (s > bestS)
            {
                bestS = s;
                best = h;
            }
        }
        return best;
    }

    /// <summary>
    /// 依 Core 的船速公式（SailingRules.CalcShipRawSpeed 的推力項，3.3 節）挑推力最大的帆角。
    /// 只看帆角相關的推力，潮流與划槳和帆角無關所以不必算。候選＝目前帆角 ±4k（TurnSail 一次只轉 ±4），跳過 64..192 死區。
    /// </summary>
    public int BestSailAngle(int heading, int x, int y)
    {
        World w = W;
        byte flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP) return w.PlayerFleetSailAngle;
        RuleBook rb = _q.For(w);
        SailPower p = rb.Ships.SailPower(w.Ships[flagId]);
        SeaConditions sea = rb.Sailing.ConditionsAt(x, y);
        int cur = w.PlayerFleetSailAngle;
        int best = cur;
        long bestThrust = long.MinValue;
        bool dz = DeadZoneAt(x, y);
        for (int k = -32; k <= 32; k++)
        {
            int a = (cur + 4 * k) & 255;
            if (!dz && a > 63 && a < 193) continue;
            long t = Thrust(rb.Sailing, p, heading, a, sea);
            // 推力相同時取轉動次數少的
            if (t > bestThrust || (t == bestThrust && Math.Abs(k) < Math.Abs(SignedAngle(best - cur)) / 4))
            {
                bestThrust = t;
                best = a;
            }
        }
        return best;
    }

    private int _lastChosen = -1;

    /// <summary>
    /// 搶風：在目標方向左右 ±64（約 ±90 度）內每 8 試一個航向，估「朝目標的有效速度」＝估計船速 × cos(偏角)，
    /// 前方 48 像素撞陸的打折，取最大者。逆風時自然會選斜向（之字形前進），順風時就是直線。
    /// 上一次選的航向只要還有最佳值的 90% 就沿用，避免左右舷來回切換（轉向本身要花時間）。
    /// </summary>
    private int ChooseHeading(int x, int y, int desired, int heading)
    {
        // 窄水道（河口、海峽、港邊）不搶風：偏離航線容易擱淺，直接朝航點走。
        if (!OpenWater(x, y)) return _lastChosen = Uw4.Bot.Player.SpeedrunFlags.SailFix ? CoastalHeading(x, y, desired) : desired;
        double bestV = double.MinValue;
        int best = desired;
        double lastV = double.MinValue;
        for (int off = -64; off <= 64; off += 8)
        {
            int h = (desired + off) & 255;
            double v = EstimateSpeed(h, x, y) * Math.Cos(off * Math.PI / 128);
            int tx = x + Sail.Dir(h) * 48 / 256, ty = y - Sail.Dir((h + 64) & 255) * 48 / 256;
            if (!Map.LineClear((x, y), (tx, ty))) v *= 0.3;
            if (v > bestV)
            {
                bestV = v;
                best = h;
            }
            if (_lastChosen >= 0 && Math.Abs(SignedAngle(h - _lastChosen)) <= 4) lastV = Math.Max(lastV, v);
        }
        if (lastV >= bestV * 0.9 && _lastChosen >= 0 && Math.Abs(SignedAngle(_lastChosen - desired)) <= 64) best = _lastChosen;
        if (best != desired) TackChoices++;
        _lastChosen = best;
        return best;
    }

    // ───────────────────────── Phase 3.7：逆風長腿搶風（Volta do Mar） ─────────────────────────

    private readonly List<(uint Tick, double Rem)> _legSamples = new();
    private uint _tackUntil;
    private int _tackHeading = -1;
    private int _tackLeg;
    private int _tackSide;
    private int _tackBearing;
    private uint _tackCooldownUntil;

    /// <summary>長腿搶風次數（報告用）。</summary>
    public int TackLegs { get; private set; }

    private static readonly bool NoTack = Environment.GetEnvironmentVariable("UW4BOT_NOTACK") == "1";

    private int _tackRounds;
    private double _tackStartDist;

    private void ResetTack()
    {
        _tackRounds = 0;
        _legSamples.Clear();
        _tackUntil = 0;
        _tackHeading = -1;
        _tackLeg = 0;
        _tackCooldownUntil = 0;
    }

    /// <summary>剩餘航程（A* 路徑剩下的長度；沒有路徑用直線）。</summary>
    private double Remaining(int x, int y, SeaDestination dest)
    {
        if (_path == null || _wp >= _path.Count) return PassMap.PixelDistance(x, y, dest.X, dest.Y);
        double d = PassMap.PixelDistance(x, y, _path[_wp].X, _path[_wp].Y);
        for (int i = _wp; i < _path.Count - 1; i++) d += PassMap.PixelDistance(_path[i].X, _path[i].Y, _path[i + 1].X, _path[i + 1].Y);
        return d;
    }

    /// <summary>
    /// 每天記一次到目的地的直線距離（留最近 4 筆），用來判斷「連續 2 天淨推進太少」。出港第 1 天（出河口、港邊轉向）不記；
    /// 用直線而不是 A* 剩餘長度：路徑重算（脫困、避敵）會讓剩餘長度跳動，第一版因此在里斯本一出港就誤判頂風。
    /// </summary>
    private void TrackLegProgress(int x, int y, SeaDestination dest)
    {
        uint now = W.WorldTick;
        if (now - _destSetTick < BotSession.TicksPerDay) return;
        if (_legSamples.Count > 0 && (now < _legSamples[^1].Tick || now - _legSamples[^1].Tick < BotSession.TicksPerDay)) return;
        _legSamples.Add((now, PassMap.PixelDistance(x, y, dest.X, dest.Y)));
        if (_legSamples.Count > 4) _legSamples.RemoveAt(0);
    }

    /// <summary>往前看的航向：沿路徑找第一個 ≥ 400 像素外的航點（沒有就目的地）。</summary>
    private int FarBearing(int x, int y, SeaDestination dest)
    {
        if (_path != null)
        {
            for (int i = _wp; i < _path.Count; i++)
                if (PassMap.PixelDistance(x, y, _path[i].X, _path[i].Y) >= 400) return Sail.DirectionTo(x, y, _path[i].X, _path[i].Y);
        }
        return Sail.DirectionTo(x, y, dest.X, dest.Y);
    }

    /// <summary>航向 h 前方 320 像素的開闊度（0..1：取樣點落在海上的比例；前 64 像素撞陸＝0）。</summary>
    private double Openness(int x, int y, int h)
    {
        int ax = x + Sail.Dir(h) * 64 / 256, ay = y - Sail.Dir((h + 64) & 255) * 64 / 256;
        if (!Map.LineClear((x, y), (ax, ay))) return 0;
        int sea = 0;
        for (int k = 1; k <= 16; k++)
        {
            int d = 20 * k;
            int px = x + Sail.Dir(h) * d / 256, py = y - Sail.Dir((h + 64) & 255) * d / 256;
            if (Map.LevelAtPixel(px + Uw4Constants.WORLD_PIXEL_WIDTH, py) >= 2) sea++;
        }
        return sea / 16.0;
    }

    /// <summary>
    /// 挑一條搶風腿：與「往前看的航向」夾 22°～79°（side＝+1 右舷／−1 左舷／0 兩邊都看；一定要朝目標有正的分量），
    /// 評分＝估計船速 × cos 偏角 × 開闊度²（偏向開闊外海那一側，把船帶離海岸線與頂風區）。找不到回 -1。
    /// 第一版允許到 112°，兩條腿互相抵銷（伯南布哥外海來回 7 天回到原點）。
    /// </summary>
    private int PickTackHeading(int x, int y, int bearing, int side, out double score)
    {
        score = 0;
        int best = -1;
        for (int off = 16; off <= 56; off += 8)
        {
            foreach (int sgn in side == 0 ? new[] { 1, -1 } : new[] { side })
            {
                int h = (bearing + sgn * off) & 255;
                double open = Openness(x, y, h);
                if (open < 0.5) continue;
                double s = EstimateSpeed(h, x, y) * Math.Cos(off * Math.PI / 128) * open * open;
                if (s > score)
                {
                    score = s;
                    best = h;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// Volta do Mar：目標方向嚴重頂風（朝它的估計船速不到最快航向的 62%）、而且連續 2 天剩餘航程縮短不到 35 像素時，
    /// 不再每幾 tick 左右翻面——先挑「偏向開闊外海那一側」的高 VMG 航向固定走 3.5 天（第一腿），再換另一舷固定走最多 3.5 天（第二腿），
    /// 之後回到 A* 航線重算。腿上只有正前方 64 像素快撞陸時才微調 ±16／±32，都不通就提早換腿。回傳本步航向；沒有在搶風回 null。
    /// </summary>
    private int? TackLeg(int x, int y, SeaDestination dest)
    {
        uint now = W.WorldTick;
        if (_tackHeading >= 0)
        {
            // 腿上反而離目的地更遠 250 像素以上：提早結束（不再換另一舷）。
            bool losing = PassMap.PixelDistance(x, y, dest.X, dest.Y) > _tackStartDist + 250;
            if (losing) _tackLeg = 2;
            bool expired = now >= _tackUntil || losing;
            bool near = PassMap.PixelDistance(x, y, dest.X, dest.Y) < 220;
            // 第二腿：朝目的地的直線已經不頂風（或看得到目的地）就提早結束。
            bool freed = _tackLeg == 2 && (EstimateSpeed(Sail.DirectionTo(x, y, dest.X, dest.Y), x, y) >= MaxSpeed(x, y) * 0.75
                                           || Map.LineClear((x, y), (dest.X, dest.Y)));
            int h = _tackHeading;
            if (Openness(x, y, h) == 0)
            {
                h = -1;
                foreach (int d in new[] { 16, -16, 32, -32 })
                {
                    int c = (_tackHeading + d) & 255;
                    if (Openness(x, y, c) > 0)
                    {
                        h = c;
                        break;
                    }
                }
            }
            if (!expired && !near && !freed && h >= 0)
            {
                _tackHeading = h;
                return h;
            }
            if (_tackLeg == 1 && !near)
            {
                int second = PickTackHeading(x, y, _tackBearing, -_tackSide, out _);
                if (second >= 0)
                {
                    _tackLeg = 2;
                    _tackHeading = second;
                    _tackUntil = now + (uint)(BotSession.TicksPerDay * 7 / 2);
                    if (_log.Count < 20000) _log.Add($"[搶風] 第 {_bs.ElapsedDays} 天 ({x},{y}) 第一腿結束，換另一舷航向 {second} 走最多 3.5 天（往 {dest.Why}）");
                    return second;
                }
            }
            _tackHeading = -1;
            _tackLeg = 0;
            _tackCooldownUntil = now + (uint)(BotSession.TicksPerDay * 2);
            _legSamples.Clear();
            _path = null;
            _bestWpDist = double.MaxValue;
            _bestWpTick = now;
            return null;
        }
        if (now < _tackCooldownUntil || _legSamples.Count < 3 || NoTack) return null;
        // 水糧吃緊（可航行天數不到剩餘估計的 1.5 倍＋6 天）不搶風：繞遠路會斷糧。
        double remDays = dest.TownId is int rt ? EstimateDays(x, y, rt) : PassMap.PixelDistance(x, y, dest.X, dest.Y) * 1.3 / Math.Max(20, PlanPixelsPerDay);
        if (SailableDays() < remDays * 1.5 + 6) return null;
        double straight = PassMap.PixelDistance(x, y, dest.X, dest.Y);
        if (straight < 300) return null;
        // 航線要繞過大陸（A* 剩餘長度遠大於直線）時，直線距離本來就不會縮短：不算頂風卡住。
        if (Remaining(x, y, dest) > straight * 1.6) return null;
        double gain = _legSamples[^3].Rem - _legSamples[^1].Rem;
        if (gain >= 35) return null;
        // 每一段航程最多搶風一輪（兩腿）；要在開闊海面（周圍 3 格都是外海）才搶。
        if (_tackRounds >= 1 || !OpenWater(x, y)) return null;
        int bearing = FarBearing(x, y, dest);
        double max = MaxSpeed(x, y);
        if (EstimateSpeed(bearing, x, y) >= max * 0.5) return null;
        int leg1 = PickTackHeading(x, y, bearing, 0, out _);
        if (leg1 < 0) return null;
        TackLegs++;
        _tackRounds++;
        _tackStartDist = straight;
        _tackBearing = bearing;
        _tackSide = SignedAngle(leg1 - bearing) >= 0 ? 1 : -1;
        _tackLeg = 1;
        _tackHeading = leg1;
        _tackUntil = now + (uint)(BotSession.TicksPerDay * 7 / 2);
        _detour = null;
        if (_log.Count < 20000) _log.Add($"[搶風] 第 {_bs.ElapsedDays} 天 ({x},{y}) 往 {dest.Why} 頂風（方位 {bearing} 估計航速 {EstimateSpeed(bearing, x, y):F0}／最快 {max:F0}）、2 天只推進 {gain:F0} 像素 → 長腿搶風：航向 {leg1} 固定走 3.5 天（開闊外海側）");
        return leg1;
    }

    private double MaxSpeed(int x, int y)
    {
        double m = 1;
        for (int h = 0; h < 256; h += 16) m = Math.Max(m, EstimateSpeed(h, x, y));
        return m;
    }

    /// <summary>周圍 3 格（約 48 像素）都是開闊海面。</summary>
    private bool OpenWater(int x, int y)
    {
        int tx = (x + Uw4Constants.WORLD_PIXEL_WIDTH) / PassMap.Tile, ty = y / PassMap.Tile;
        for (int dy = -3; dy <= 3; dy++)
            for (int dx = -3; dx <= 3; dx++)
                if (Map.Level(tx + dx, ty + dy) < 2) return false;
        return true;
    }

    /// <summary>估計航向 h 的船速（最佳帆角下的推力合成潮流；SailingRules.CalcShipRawSpeed 的帆與潮流部分）。</summary>
    /// <summary>
    /// Phase 3.9 逆風係數：在 (x,y) 目前的風與海流下，朝 (tx,ty) 方位（含 ±64 搶風、乘 cos 投影）能有的最快有效航速 ÷ 任何方向的最快航速，夾在 0.3～1。
    /// 用來把「頂風方向」的港估得比較遠（西非北上頂風：Phase 3.8 杏太郎、3.9 麗璐都是選了北上 30 天的塞爾維亞自救，途中壞血病／疲勞崩潰）。
    /// </summary>
    public double WindFactor(int x, int y, int tx, int ty)
    {
        if (Uw4.Bot.Player.Phase39Flags.NoWind) return 1;
        try
        {
            int bearing = Sail.DirectionTo(x, y, tx, ty);
            double max = 1, best = 0;
            for (int h = 0; h < 256; h += 16) max = Math.Max(max, EstimateSpeed(h, x, y));
            for (int off = -64; off <= 64; off += 16) best = Math.Max(best, EstimateSpeed((bearing + off) & 255, x, y) * Math.Cos(off * Math.PI / 128));
            return Math.Clamp(best / max, 0.3, 1);
        }
        catch { return 1; }
    }

    // UW4SR_WIND_ASTAR=1 (claude line Q25): plan paths by sailing time using the climate wind of each 800 px cell, not by distance
    private static readonly bool WindAstar = Environment.GetEnvironmentVariable("UW4SR_WIND_ASTAR") == "1";
    private static readonly bool Lookahead = Environment.GetEnvironmentVariable("UW4SR_LOOKAHEAD") is "1" or "2";
    private static readonly bool LookaheadCoast = Environment.GetEnvironmentVariable("UW4SR_LOOKAHEAD") == "2";
    // UW4SR_DEADZONE=1: Core TurnSail (OceanFlow.cs:149-151) does not apply LinkedSailAngle, so sail angles 64..192 are reachable;
    // there CalcShipRawSpeed takes the lateen-only branch with full weight (about +10% thrust for an all-lateen rig).
    private static readonly bool DeadZone = Environment.GetEnvironmentVariable("UW4SR_DEADZONE") == "1";
    private static readonly bool TrimCur = Environment.GetEnvironmentVariable("UW4SR_TRIM_CUR") == "1";
    // UW4SR_FOLLOWPATH=1: steer straight at the next path node (no per-step tacking); meant for UW4SR_WIND_ASTAR paths, which already zigzag.
    private static readonly bool FollowPath = Environment.GetEnvironmentVariable("UW4SR_FOLLOWPATH") == "1";
    // UW4SR_DEADZONE=2: dead-zone sail angles only on open water (steady heading; turning the rudder pushes the angle back out).
    private static readonly bool DeadZoneOpen = Environment.GetEnvironmentVariable("UW4SR_DEADZONE") == "2";
    private bool DeadZoneAt(int x, int y) => DeadZone || (DeadZoneOpen && OpenWater(x, y));
    private double[]? _windCache; private (int, int, int, int) _windKey; private double _windMax;
    private Func<int, int, int, double> WindSpeedFunc(out double vmax)
    {
        World w = W;
        int layer = Uw4.Core.Time.Calendar.At(w.WorldTick).MonthIndex <= 5 ? 0 : 1;
        var key = (layer, (int)w.WindAngleOffset, (int)w.WindGustFlag, (int)_bs.PlayerFleet.ShipInstanceIds[0]);
        if (_windCache == null || key != _windKey)
        {
            const int C = Uw4Constants.CLIMATE_CELL_PIXELS, GX = Uw4Constants.CLIMATE_GRID_COLS, GY = Uw4Constants.CLIMATE_GRID_ROWS;
            var s = _q.For(w).Sailing;
            int[] heads = new int[8];
            (int, int)[] v = { (100, 0), (100, 100), (0, 100), (-100, 100), (-100, 0), (-100, -100), (0, -100), (100, -100) };
            for (int d = 0; d < 8; d++) heads[d] = s.DirectionTo(20000, 5000, 20000 + v[d].Item1, 5000 + v[d].Item2);
            var cache = new double[GX * GY * 8]; double mx = 0;
            for (int gy = 0; gy < GY; gy++) for (int gx = 0; gx < GX; gx++) for (int d = 0; d < 8; d++)
            {
                double sp = EstimateSpeed(heads[d], gx * C + C / 2, gy * C + C / 2);
                cache[(gy * GX + gx) * 8 + d] = sp; if (sp > mx) mx = sp;
            }
            _windCache = cache; _windKey = key; _windMax = mx; if (_log.Count < 20000) { int gx0 = Math.Clamp(_bs.PlayerFleet.PosX / C, 0, GX - 1), gy0 = Math.Clamp(_bs.PlayerFleet.PosY / C, 0, GY - 1); _log.Add($"[風路] d{_bs.ElapsedDays} layer {layer} vmax {mx:F1} here8 [{string.Join(",", Enumerable.Range(0, 8).Select(d => cache[(gy0 * GX + gx0) * 8 + d].ToString("F0")))}]"); }
        }
        vmax = _windMax;
        double[] cc = _windCache;
        return (px, py, d) =>
        {
            int gx = Math.Clamp(((px % Uw4Constants.WORLD_PIXEL_WIDTH) + Uw4Constants.WORLD_PIXEL_WIDTH) % Uw4Constants.WORLD_PIXEL_WIDTH / Uw4Constants.CLIMATE_CELL_PIXELS, 0, Uw4Constants.CLIMATE_GRID_COLS - 1);
            int gy = Math.Clamp(py / Uw4Constants.CLIMATE_CELL_PIXELS, 0, Uw4Constants.CLIMATE_GRID_ROWS - 1);
            return cc[(gy * Uw4Constants.CLIMATE_GRID_COLS + gx) * 8 + d];
        };
    }

    public double EstimateSpeed(int h, int x, int y)
    {
        World w = W;
        byte flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP) return 1;
        RuleBook rb = _q.For(w);
        SailPower p = rb.Ships.SailPower(w.Ships[flagId]);
        SeaConditions sea = rb.Sailing.ConditionsAt(x, y);
        long bestT = 96;
        bool dz = DeadZoneAt(x, y);
        for (int a = 0; a < 256; a += 4)
        {
            if (!dz && a > 63 && a < 193) continue;
            bestT = Math.Max(bestT, Thrust(rb.Sailing, p, h, a, sea));
        }
        double t = bestT;
        double term = (double)rb.Sailing.Dir((sea.CurrentDirection - h + 64) & 255) * sea.CurrentSpeed * t / 256;
        double sq = t * t + (double)sea.CurrentSpeed * sea.CurrentSpeed + term;
        return Math.Sqrt(Math.Max(0, sq));
    }

    /// <summary>角度差（0..255 環）換成 −128..127 的有號值（用 int 算，避免 sbyte 取絕對值溢位）。</summary>
    public static int SignedAngle(int a) => ((a & 255) + 128) % 256 - 128;

    private static long Thrust(SailingRules s, SailPower p, int heading, int sailAngle, SeaConditions sea)
    {
        int edi = p.Main + p.Front;
        int ebp = p.Lateen + p.Mizzen;
        int absDiff = Math.Abs(heading - sea.WindAngle);
        if (absDiff < 32)
        {
            edi = p.Main * absDiff / 32 + p.Front;
            ebp = p.Lateen * absDiff / 32 + p.Mizzen;
        }
        int d1 = s.Dir((sailAngle + 64) & 255);
        int d2 = s.Dir((sailAngle + heading - sea.WindAngle + 64) & 255);
        long raw = sailAngle > 42 && sailAngle < 214
            ? (long)d1 * d2 * ebp * sea.WindSpeed / 131072
            : ((long)d1 * edi + ((long)ebp << 7)) * d2 * sea.WindSpeed / 131072;
        return raw <= 0 ? 96 : raw + ebp + 192;
    }
}
