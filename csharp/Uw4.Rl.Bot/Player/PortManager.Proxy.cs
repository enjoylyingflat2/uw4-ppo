using Uw4.Bot.Harness;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>
/// Phase 4.0 突破點 1：地方艦隊自動營運引擎（七主角共用，全部照 Core 規則、走真實 UI）。
/// <list type="bullet">
/// <item>Core（ProxyFleetRules／ProxyFleetFlow／NpcFleetRules.PortTrade／MonthEndRules）：地方艦隊 63..68，押金 10 萬、提督統率力 ≥ 150、本城船塢有船。
/// 命令 1「海域委任」（目標港要有我方佔有率）→ 每次靠港賣光貨（全區賣價）、流行品大賣 +2% 佔有率與勢力值、買最多 25 格貨（單趟 10 萬）、
/// 利潤投一袋到該港（+1 佔有率）；月底「收入 − 支出 − 投資」直接入國庫（問 99 答否也一樣入帳）。在港時 Core 每天免費修船、補水手（記帳）。</item>
/// <item>流程：造船廠「購買」標準船體（艦隊滿 5 艘時新船自動停本城船塢，ShipyardRules.PlaceNewShip）→「船塢」→「組成地方艦隊」→ 選提督 →
/// 272 是 → 選船畫面把本城船塢的貨船放進左欄 → 決定 →「這樣可以嗎？」是 → 命令選單「海域委任」→ 航線圖點目標港。</item>
/// </list>
/// </summary>
public sealed partial class PortManager
{
    private const int ProxyFirst = ProxyFleetRules.FirstProxyFleet;

    /// <summary>本次靠港的地方艦隊計畫：還要買幾艘、買哪一型、要不要組成、提督、目標港。</summary>
    private int _proxyBuyLeft;
    private int _proxyBuyType = -1;
    private long _proxyBuyCap;
    private bool _proxyBuyAwait;
    private bool _proxyForm;
    private bool _proxyDockTried;
    private int _proxyCommander = -1;
    private readonly List<int> _proxyTargets = new();
    private int _proxyTargetIdx;
    private int _proxyStage; // 0 無、1 選提督、2 選船、3 確認、4 命令、5 選城、6 完成
    private int _proxyPickedCommander = -1;
    private int _proxySwapOps;
    private long _proxyNextPlanDay;

    public int ProxyFormed { get; private set; }

    /// <summary>Phase 4.1：主線保留同伴（結局閉包裡還沒完成的事件要求「屬玩家勢力」的人物）；由 QuestPlayer 接上。</summary>
    public Func<IReadOnlySet<int>>? ProtectedCompanions { get; set; }

    /// <summary>上層（宏動作／路線表）額外鎖定留隊的主線同伴（如伍丁 #88 米哈易爾、#37 謝爾、#21 查理）。</summary>
    public HashSet<int> ExtraProtectedCompanions { get; } = new();

    private bool IsProtectedCompanion(int pid)
        => ExtraProtectedCompanions.Contains(pid) || ProtectedCompanions?.Invoke()?.Contains(pid) == true;

    /// <summary>Phase 4.1：主線還缺勢力值的大海域（地方艦隊目標港加權）；由 QuestPlayer 接上。</summary>
    public Func<IReadOnlySet<int>>? ProxyWantRegions { get; set; }
    public int ProxyShipsBought { get; private set; }
    public List<string> ProxyLog { get; } = new();

    /// <summary>地方艦隊月結淨額累計（每月 Prev* 帳本變動時累加）與最多同時幾支。</summary>
    public long ProxyNetTotal { get; private set; }
    public int ProxyMaxActive { get; private set; }
    public int ProxyLost { get; private set; }
    private readonly (int R, int E, int I)[] _proxyPrev = new (int, int, int)[6];
    private readonly bool[] _proxyWasActive = new bool[6];

    private bool ProxyBusy => _proxyBuyLeft > 0 || _proxyForm || _recallFid >= 0;

    // ── Phase 4.1：召回主線保留同伴（解散他帶的地方艦隊） ──
    private int _recallFid = -1;
    private long _proxyRecallDay = -1;
    private readonly Dictionary<int, long> _proxyLostRegion = new();
    private int _recallStage; // 0 未開始、1 已進船塢、2 已選解散、3 已選艦隊
    public int ProxyRecalled { get; private set; }

    /// <summary>靠港時：主線保留同伴帶的地方艦隊正停在本港（FleetsInPort）→ 規劃解散召回。</summary>
    private void PlanRecall(int town)
    {
        _recallFid = -1;
        _recallStage = 0;
        if (Phase41Flags.NoProxy41 || _proxyForm || town >= Uw4Constants.TOWN_COUNT || !FacilityOpen(town, FacilityShipyard) || (W.Towns[town].TownFlags & 4) != 0) return;
        try
        {
            foreach (int fid in R.Proxy.FleetsInPort(town))
            {
                if (!IsProtectedCompanion(W.Fleets[fid].CommanderPersonId)) continue;
                _recallFid = fid;
                if (_log.Count < 20000) _log.Add($"[地方艦隊] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)}：地方艦隊 #{fid} 的提督 {_bs.Data.Texts.FindPerson(W.Fleets[fid].CommanderPersonId)?.FirstName}#{W.Fleets[fid].CommanderPersonId} 是主線保留同伴 → 解散召回");
                return;
            }
        }
        catch { _recallFid = -1; }
    }

    /// <summary>主線保留同伴正在帶地方艦隊（供主線前往召回）：(艦隊, 它現在停的港或目標港)。</summary>
    public (int Fid, int Town)? RecallWanted()
    {
        if (Phase41Flags.NoProxy41) return null;
        for (int i = 0; i < ProxyFleetRules.ProxyFleetCount; i++)
        {
            int fid = ProxyFirst + i;
            if (fid >= W.Fleets.Length || (W.Fleets[fid].NavigationFlags & 1) != 0 || !IsProtectedCompanion(W.Fleets[fid].CommanderPersonId)) continue;
            Fleet f = W.Fleets[fid];
            int t = f.CurrentTownId < Uw4Constants.TOWN_COUNT ? f.CurrentTownId : f.ActionTargetTownId;
            if (t < Uw4Constants.TOWN_COUNT) return (fid, t);
        }
        return null;
    }

    /// <summary>上層宏動作（FormProxyFleet）顯式要求本趟優先組建地方艦隊：跳過冷卻、放寬起步門檻至 22 萬／2 艘貨船。</summary>
    public bool ForcedProxyForm { get; set; }

    /// <summary>供上層觀測與遮罩查詢：目前是否具備組建新地方艦隊的合法條件（空槽、滿 5 船、有空閒提督、存款足夠、且本區非戰區有安全委任港）。</summary>
    public bool CanFormProxyFleetNow(int here)
    {
        if (Phase40Flags.NoProxy || Phase40Flags.ProxyMax <= 0 || _bs.ShipCount < 5) return false;
        try
        {
            int active = ActiveProxyFleets();
            if (active >= Phase40Flags.ProxyMax || R.Proxy.FreeFleetSlot() < 0 || !R.Proxy.PlayerForceExists) return false;
            long gate = active == 0 ? 220000L : 340000L + 120000L * (active - 1);
            if (_bs.Gold < gate) return false;
            if (PickProxyCommander(out _) < 0) return false;
            return ProxyTargets(here).Count > 0;
        }
        catch { return false; }
    }

    public int ActiveProxyFleets()
    {
        int n = 0;
        for (int i = 0; i < ProxyFleetRules.ProxyFleetCount; i++)
        {
            int fid = ProxyFirst + i;
            if (fid < W.Fleets.Length && (W.Fleets[fid].NavigationFlags & 1) == 0) n++;
        }
        return n;
    }

    /// <summary>
    /// 第 n 支（0 起算）地方艦隊的存款門檻：第 1 支維持 30 萬保護早期本錢；Phase 4.2 起第 2～6 支改階梯 48/64/80/96/112 萬加速滾起多區金流。
    /// </summary>
    private static long ProxyGoldGate(int active) => Phase42Flags.NoRapid42
        ? FirstProxyGate + 250000L * active
        : active == 0 ? FirstProxyGate : 480000L + 160000L * (active - 1);

    private static readonly long FirstProxyGate = long.TryParse(Environment.GetEnvironmentVariable("UW4BOT_PROXYGATE"), out long g0) ? g0 : 300000;

    /// <summary>船型的預設貨艙／砲台／划槳室數。</summary>
    private (int Cargo, int Guns, int Rowing, int Supply) SpecRooms(int typeId)
    {
        var spec = _bs.Data.Texts.Facilities.BuildSpecs.FirstOrDefault(sp => sp.Id == typeId);
        if (spec == null) return (0, 0, 9, 0);
        return (spec.DefaultCabins.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE), spec.DefaultCabins.Count(r => r == 8), spec.DefaultCabins.Count(r => r == 11), spec.DefaultCabins.Count(r => r == 9));
    }

    /// <summary>適合放進地方艦隊的船（本城船塢裡）：有 ≥ 2 間貨艙、沒有划槳室、耐久 &gt; 0。</summary>
    private bool ProxyShipOk(int shipId)
    {
        if (shipId < 0 || shipId >= W.Ships.Length) return false;
        Ship s = W.Ships[shipId];
        return s.MaxDurability > 0 && s.RoomTypes.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE) >= 2 && !s.RoomTypes.Contains((byte)11);
    }

    /// <summary>
    /// 候選提督：Core 的 CandidateCommanders（統率力 ≥ 150、不是主角、不是別支艦隊的提督）。
    /// 旗艦測量室（3，自動移動）、副官室（6，航海士）、主計室（20）的人盡量不抽：先挑沒配艙的，再挑配在最不重要艙室的。
    /// </summary>
    private int PickProxyCommander(out string note)
    {
        note = "";
        IReadOnlyList<int> cands;
        try { cands = R.Proxy.CandidateCommanders(); }
        catch { return -1; }
        if (cands.Count == 0)
        {
            note = "沒有統率力 ≥ 150 的同伴";
            return -1;
        }
        int flag = _bs.PlayerFleet.ShipInstanceIds[0];
        byte[] rooms = flag != Uw4Constants.NO_SHIP && flag < W.Ships.Length ? W.Ships[flag].RoomTypes : Array.Empty<byte>();
        int RoomOf(int pid)
        {
            for (int k = 0; k < rooms.Length && k < W.FlagshipCabinPersonIds.Length; k++) if (W.FlagshipCabinPersonIds[k] == pid) return rooms[k];
            return -1;
        }
        bool captain(int pid) => _bs.PlayerShips.Any(s => s.CaptainPersonId == pid);
        int best = -1;
        double bestScore = double.MinValue;
        int skipped = 0;
        foreach (int pid in cands)
        {
            int room = RoomOf(pid);
            if (room is 3 or 5 or 6) continue; // 測量室／艦長室／副官室：自動移動與航海靠他們
            // 主線保留同伴（事件圖推導＋ExtraProtectedCompanions）絕不外派當地方艦隊提督。
            if (!Phase41Flags.NoProxy41 && IsProtectedCompanion(pid))
            {
                skipped++;
                continue;
            }
            double score = room < 0 ? 100 : RoomRank(room);
            if (captain(pid)) score -= 30; // 僚艦船長被抽走會自動補（船長位清空），扣一點分
            score += R.Proxy.Leadership(pid) / 100.0;
            if (score > bestScore)
            {
                bestScore = score;
                best = pid;
            }
        }
        if (best < 0) note = $"候選提督 {cands.Count} 人都在測量室／副官室{(skipped > 0 ? $"或是主線保留同伴（{skipped} 人）" : "")}";
        if (skipped > 0) _bs.P41.Add("proxy.keepskip", skipped);
        return best;
    }

    /// <summary>
    /// 地方艦隊的目標港（命令 1 海域委任要我方佔有率 ≥ 1）：我方有佔有率的港，評分＝同大海域我方有佔有率的港數 ×3 ＋ 該港規模；
    /// 有交戰中勢力佔有率的大海域扣分（商船艦隊會被交戰勢力的艦隊攔截）；已經有地方艦隊委任的港扣分（分散）。
    /// </summary>
    private List<int> ProxyTargets(int here)
    {
        var shareTowns = _planner.KnownTowns().Where(t => _planner.Share(t) > 0 && (W.Towns[t].TownFlags & 4) == 0).ToList();
        var used = new HashSet<int>();
        for (int i = 0; i < ProxyFleetRules.ProxyFleetCount; i++)
        {
            int fid = ProxyFirst + i;
            if (fid < W.Fleets.Length && (W.Fleets[fid].NavigationFlags & 1) == 0) used.Add(W.Fleets[fid].ActionTargetTownId);
        }
        int me = W.PlayerForceId;
        var warRegions = new HashSet<int>();
        var siegeRegions = new HashSet<int>();
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            // 交戰勢力 100% 獨佔的港所在海域：地方艦隊路過會自動攻城（佔領時觸發 Core 台詞 Bug，見 ProxySiegeRisk）——不派去。
            TownForceShare top = W.Towns[t].ForceShares[0];
            // Phase 4.1：Core 2669 台詞 Bug 已修，但「交戰勢力 100% 獨佔港」的海域就是交戰勢力的老巢——地方艦隊（貨船）派進去會被打沉
            //（v3 華梅種子 2 兩支地方艦隊各 20 多萬在交戰海域被擊沉、之後經濟崩潰）。保留為一般安全規則（不再是 Core 避險）。
            if (top.ForceId != Uw4Constants.NO_FORCE && top.ForceId != me && top.ForceId < W.Forces.Length && top.SharePercent >= 100 && SchemeRules.State(W, me, top.ForceId) == 2)
                siegeRegions.Add(TownQueries.RegionOf(W, t));
            foreach (TownForceShare s in W.Towns[t].ForceShares)
                if (s.ForceId != Uw4Constants.NO_FORCE && s.ForceId != me && s.SharePercent > 0 && s.ForceId < W.Forces.Length && SchemeRules.State(W, me, s.ForceId) == 2)
                    warRegions.Add(TownQueries.RegionOf(W, t));
        }
        // Phase 4.1b：目前所在港本身就在交戰海域（warRegions／siegeRegions）時不組新地方艦隊——
        // 商船隊剛從戰區出港就會被敵艦打沉（拉斐爾在交戰中的聖喬治連組 7 支往卡利亥特，全死在非洲半路、淨虧 180 萬）。
        if (!Phase41Flags.NoProxy41 && here < Uw4Constants.TOWN_COUNT)
        {
            int hereReg = TownQueries.RegionOf(W, here);
            if (siegeRegions.Contains(hereReg) || warRegions.Contains(hereReg)) return new List<int>();
        }
        var usedRegions = new Dictionary<int, int>();
        foreach (int ut in used) if (ut < Uw4Constants.TOWN_COUNT && ut < W.TownStatics.Length) usedRegions[TownQueries.RegionOf(W, ut)] = usedRegions.GetValueOrDefault(TownQueries.RegionOf(W, ut)) + 1;
        var scored = new List<(int T, double S)>();
        foreach (int t in shareTowns)
        {
            int region = TownQueries.RegionOf(W, t);
            int peers = shareTowns.Count(o => o != t && TownQueries.RegionOf(W, o) == region);
            int minPeers = Phase43Flags.NoCombat43 ? 2 : 1;
            if (peers < minPeers || siegeRegions.Contains(region)) continue; // 同區至少要有 2～3 個我方港才有地方跑
            // Phase 4.3：絕不把無武裝地方艦隊派進交戰中勢力盤據的海域（warRegions），且若正處交戰狀態也不跨洋（>45 天）派往遠方大洲送死
            // （修拉斐爾 S10 在雅加達／麻六甲連組 3 隊卻派去拉斯帕馬斯、途經印度洋與東非全滅導致經濟歸零）。
            if (!Phase43Flags.NoCombat43 && warRegions.Contains(region)) continue;
            if (!Phase43Flags.NoCombat43 && warRegions.Count > 0 && here < Uw4Constants.TOWN_COUNT && TownQueries.RegionOf(W, here) != region && _planner.Days(here, t) > 45) continue;
            // Phase 4.1：地方艦隊在這個海域被打沉過 → 720 天內不再派。
            if (!Phase41Flags.NoProxy41 && _proxyLostRegion.TryGetValue(region, out long lostDay) && _bs.ElapsedDays - lostDay < 720) continue;
            double s = peers * 3 + _planner.Share(t) / 20.0 + W.Towns[t].EconomyDev / 2000.0;
            if (warRegions.Contains(region)) s -= 12;
            if (used.Contains(t)) s -= 6;
            if (here < Uw4Constants.TOWN_COUNT && TownQueries.RegionOf(W, here) == region) s += Phase41Flags.NoProxy41 ? 2 : 10;
            else if (!Phase43Flags.NoCombat43 && here < Uw4Constants.TOWN_COUNT) s -= _planner.Days(here, t) * 0.2;
            // Phase 4.1：主線還缺勢力值的大海域（雷達有該海域的勢力值葉子）加權——地方艦隊靠流行品＋自動投資每次靠港 +1～2% 佔有率，
            // 分散到全球主要海域一邊賺錢一邊拉抬主線海域的勢力值；同一海域已有地方艦隊的再扣分（不要全擠在同一區）。
            if (!Phase41Flags.NoProxy41)
            {
                if (ProxyWantRegions?.Invoke()?.Contains(region) == true) s += 6;
                s -= 4 * usedRegions.GetValueOrDefault(region);
            }
            scored.Add((t, s));
        }
        return scored.OrderByDescending(x => x.S).Select(x => x.T).Take(8).ToList();
    }

    /// <summary>
    /// 靠港時規劃地方艦隊：艦隊滿 5 艘、本港造船廠開著、空槽、押金與門檻、有提督、有目標港 → 補買貨船（新船停本城船塢）並組成。
    /// </summary>
    private void PlanProxy(int town)
    {
        _proxyBuyLeft = 0;
        _proxyBuyType = -1;
        _proxyForm = false;
        _proxyDockTried = false;
        _proxyBuyAwait = false;
        _proxyStage = 0;
        _proxyPickedCommander = -1;
        _proxySwapOps = 0;
        _proxyTargets.Clear();
        _proxyTargetIdx = 0;
        if (Phase40Flags.NoProxy || Phase40Flags.ProxyMax <= 0) return;
        if (!ForcedProxyForm && _bs.ElapsedDays < _proxyNextPlanDay) return;
        if (town >= Uw4Constants.TOWN_COUNT) return;
        if (!FacilityOpen(town, FacilityShipyard) || (W.Towns[town].TownFlags & 4) != 0 || _bs.ShipCount < 5) return;
        try
        {
            RuleBook r = R;
            int active = ActiveProxyFleets();
            if (active >= Phase40Flags.ProxyMax || r.Proxy.FreeFleetSlot() < 0 || !r.Proxy.PlayerForceExists) return;
            long gate = ForcedProxyForm
                ? (active == 0 ? 220000L : 340000L + 120000L * (active - 1))
                : ProxyGoldGate(active);
            if (_bs.Gold < gate) return;
            int cmd = PickProxyCommander(out string cnote);
            if (cmd < 0)
            {
                _proxyNextPlanDay = _bs.ElapsedDays + 60;
                if (ProxyLog.Count < 200 && _bs.ElapsedDays % 180 < 60) ProxyLog.Add($"第 {_bs.ElapsedDays} 天 {_bs.TownName(town)} 想組地方艦隊但{cnote}（金 {_bs.Gold:N0}）");
                return;
            }
            List<int> targets = ProxyTargets(town);
            if (targets.Count == 0)
            {
                _proxyNextPlanDay = _bs.ElapsedDays + 60;
                return;
            }
            int docked = r.Shipyard.DockedShips(town).Count(ProxyShipOk);
            int want = Math.Max(0, Math.Min(5, 4) - docked);
            long keep = Math.Max(SafetyReserve * 2, ForcedProxyForm ? (active == 0 ? 60000 : 120000) : (active == 0 ? 120000 : 200000)) + ProxyFleetRules.Deposit;
            long budget = (long)_bs.Gold - keep;
            if (want > 0)
            {
                // 貨艙多、價格低、沒有划槳室；有砲台加分（海盜會攔）。每格貨艙約抵 1 萬基準價。
                var choices = r.Shipyard.StandardShipChoices(town).Where(c => c.Enabled).ToList();
                ShipChoice? pick = null;
                double bestScore = double.MinValue;
                foreach (ShipChoice c in choices)
                {
                    (int cargo, int guns, int rowing, int supply) = SpecRooms(c.ShipTypeId);
                    if (rowing > 0 || cargo < 3) continue;
                    double score = (Math.Min(5, cargo) * 10 + guns * 3 + supply) / (c.Price / 10000.0 + 3);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        pick = c;
                    }
                }
                if (pick == null)
                {
                    _proxyNextPlanDay = _bs.ElapsedDays + 30;
                    return;
                }
                int afford = (int)Math.Min(want, budget / Math.Max(1, pick.Price * 11 / 10));
                int minShips = ForcedProxyForm ? 2 : 3;
                if (docked + afford < minShips) return;
                _proxyBuyLeft = afford;
                _proxyBuyType = pick.ShipTypeId;
                _proxyBuyCap = pick.Price * 13 / 10;
            }
            else if (budget < 0) return;
            _proxyForm = true;
            _proxyCommander = cmd;
            _proxyTargets.AddRange(targets);
            _proxyNextPlanDay = _bs.ElapsedDays + 20;
            if (_log.Count < 20000) _log.Add($"[地方艦隊] 第 {_bs.ElapsedDays} 天 {_bs.TownName(town)} 規劃：已有 {active} 支、船塢可用 {docked} 艘、再買 {_proxyBuyLeft} 艘{(_proxyBuyType >= 0 ? $"（{_bs.Data.Texts.Facilities.BuildSpecs.First(s => s.Id == _proxyBuyType).Name}）" : "")}；提督 {_bs.Data.Texts.FindPerson(cmd)?.FirstName}（統率 {r.Proxy.Leadership(cmd)}）、目標 {string.Join("／", targets.Take(3).Select(_bs.TownName))}（金 {_bs.Gold:N0}）");
        }
        catch (Exception ex)
        {
            if (_log.Count < 20000) _log.Add($"[地方艦隊] 規劃例外：{ex.GetType().Name}: {ex.Message}");
            _proxyBuyLeft = 0;
            _proxyForm = false;
        }
    }

    /// <summary>造船廠主選單：先把要買的貨船買完，再進船塢組成。</summary>
    private bool ProxyShipyardMenu(PendingInput p)
    {
        if (_recallFid >= 0 && _recallStage == 0)
        {
            _recallStage = 1;
            if (_ui.ChooseByText(p, "船塢")) return true;
            _recallFid = -1;
        }
        if (_proxyBuyLeft > 0 && !_proxyBuyAwait)
        {
            if (_ui.ChooseByText(p, "購買")) return true;
            _proxyBuyLeft = 0;
        }
        if (_proxyForm && _proxyBuyLeft <= 0 && !_proxyDockTried)
        {
            _proxyDockTried = true;
            if (_ui.ChooseByText(p, "船塢")) return true;
        }
        return false;
    }

    /// <summary>購買子選單：還要買就選「標準船體」；選了卻又回到這裡（254 船位滿、255 造不出）＝買不到，停止。</summary>
    private bool ProxyBuyMenu(PendingInput p)
    {
        if (_proxyBuyLeft <= 0) return false;
        if (_proxyBuyAwait)
        {
            // 選了標準船體卻沒有看到選船視窗：買不到（船位滿或本港造不出），停止買船（已有的照樣組）。
            _proxyBuyAwait = false;
            _proxyBuyLeft = 0;
            if (_log.Count < 20000) _log.Add($"[地方艦隊] {_bs.TownName(Town)} 標準船體買不到：{(_bs.Session.DialogLog.Count > 0 ? _bs.Session.DialogLog[^1].Text : "")}");
            return _ui.ChooseByText(p, "取消") || _ui.LeaveMenu(p);
        }
        _proxyBuyAwait = true;
        return _ui.ChooseByText(p, "標準");
    }

    /// <summary>選船視窗（購買）：買規劃的那一型（價格在上限內）。</summary>
    private bool ProxyBuyPick(IReadOnlyList<ShipChoice> choices)
    {
        _proxyBuyAwait = false;
        int pick = -1;
        for (int i = 0; i < choices.Count; i++)
        {
            if (!choices[i].Enabled || choices[i].ShipTypeId != _proxyBuyType || choices[i].Price > _proxyBuyCap) continue;
            if ((long)_bs.Gold - choices[i].Price < Math.Max(SafetyReserve * 2, ActiveProxyFleets() == 0 ? 120000 : 200000) + ProxyFleetRules.Deposit) continue;
            pick = i;
            break;
        }
        if (pick < 0)
        {
            _proxyBuyLeft = 0;
            return _ui.Do(new SelectShipSlot(-1));
        }
        _proxyBuyLeft--;
        ProxyShipsBought++;
        ShipsBought++;
        if (_log.Count < 20000) _log.Add($"[地方艦隊] {_bs.TownName(Town)} 買貨船 {choices[pick].Name}（{choices[pick].Price:N0} 金，停本城船塢；還要買 {_proxyBuyLeft} 艘）");
        return _ui.Do(new SelectShipSlot(pick), "地方艦隊買船");
    }

    /// <summary>Phase 4.1 召回：船塢選單選「解散地方艦隊」（只做一次；之後離開）。</summary>
    private bool RecallDockMenu(PendingInput p)
    {
        if (_recallFid < 0) return false;
        if (_recallStage == 1 && UiDriver.FindOption(p, "解散地方艦隊") != null)
        {
            _recallStage = 2;
            return _ui.ChooseByText(p, "解散地方艦隊");
        }
        if (_recallStage >= 2)
        {
            bool gone = _recallFid < W.Fleets.Length && (W.Fleets[_recallFid].NavigationFlags & 1) != 0;
            if (gone)
            {
                _proxyRecallDay = _bs.ElapsedDays;
                ProxyRecalled++;
                _bs.P41.Add("proxy.recall");
                string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 解散地方艦隊 #{_recallFid}：召回主線保留同伴";
                if (ProxyLog.Count < 200) ProxyLog.Add(line);
                if (_log.Count < 20000) _log.Add("[地方艦隊] " + line);
            }
        }
        _recallFid = -1;
        return false;
    }

    /// <summary>Phase 4.1 召回：選艦隊窗選要解散的那一支（SelectListPanel.Ids＝艦隊編號）。</summary>
    private bool RecallPickFleet(PendingInput p)
    {
        int idx = p.Panel is SelectListPanel sl ? IndexOfId(sl.Ids, _recallFid) : -1;
        if (_recallFid < 0 || _recallStage != 2 || idx < 0) return _ui.ChooseByText(p, "取消") || _ui.LeaveMenu(p);
        _recallStage = 3;
        return _ui.Do(new ChooseMenuItem(idx), "選要解散的地方艦隊");
    }

    private static int IndexOfId(IReadOnlyList<int> ids, int v)
    {
        for (int i = 0; i < ids.Count; i++) if (ids[i] == v) return i;
        return -1;
    }

    /// <summary>船塢選單：組成地方艦隊。</summary>
    private bool ProxyDockMenu(PendingInput p)
    {
        if (!_proxyForm) return false;
        if (_proxyStage == 0 && UiDriver.FindOption(p, "組成地方艦隊") != null)
        {
            _proxyStage = 1;
            return _ui.ChooseByText(p, "組成地方艦隊");
        }
        // 組成完成（或選單沒有這項、中途取消）：離開船塢。
        if (_proxyStage is 0 or >= 1)
        {
            if (_proxyStage < 6 && _log.Count < 20000)
                _log.Add($"[地方艦隊] {_bs.TownName(Town)} 船塢{(_proxyStage == 0 ? "沒有「組成地方艦隊」" : $"組成中斷（階段 {_proxyStage}）")}：{string.Join("、", p.MenuOptions?.Select(o => o.Text) ?? [])}");
            _proxyForm = false;
        }
        return false;
    }

    /// <summary>選提督窗（CaptainSelectView，組成地方艦隊時）。</summary>
    private bool ProxyPickCommander(PendingInput p)
    {
        if (_proxyStage != 1) return false;
        int pid = _proxyCommander;
        if (p.PersonChoices?.Contains(pid) != true) pid = p.PersonChoices?.FirstOrDefault(c => c != (int)W.ProtagonistId, -1) ?? -1;
        if (pid < 0)
        {
            _proxyStage = 9;
            return _ui.Do(new CancelPersonSelect());
        }
        _proxyPickedCommander = pid;
        _proxyStage = 2;
        return _ui.Do(new SelectPerson(pid), "地方艦隊提督");
    }

    /// <summary>選船畫面：把本城船塢裡適合的貨船（最多 5 艘）放進左欄，然後決定。</summary>
    private bool ProxySwap(PendingInput p)
    {
        DockShipSwapView? v = _bs.Session.Screen.DockShipSwap;
        if (v == null || _proxyStage is < 2 or > 3 || ++_proxySwapOps > 60) return _ui.Do(new CancelDockShipSwap());
        int left = v.FleetSlots.Count(c => c != null);
        if (_proxyStage == 3)
        {
            // 「這樣可以嗎？」之後又回到選船畫面＝被否決：取消。
            _proxyStage = 9;
            return _ui.Do(new CancelDockShipSwap());
        }
        if (left < 5)
        {
            DockShipCardView? card = v.DockSlots.FirstOrDefault(c => ProxyShipOk(c.ShipId));
            if (card != null) return _ui.Do(new DockShipSwapOp("dock_to_fleet", card.Slot), "放船進地方艦隊");
            if (v.CanScrollDown) return _ui.Do(new DockShipSwapOp("scroll_down"), "船塢捲動");
        }
        if (left == 0)
        {
            _proxyStage = 9;
            return _ui.Do(new CancelDockShipSwap());
        }
        _proxyStage = 3;
        return _ui.Do(new ConfirmDockShipSwap(), "地方艦隊選船決定");
    }

    /// <summary>命令選單（航線圖上）：海域委任。</summary>
    private bool ProxyOrderMenu(PendingInput p)
    {
        if (_proxyStage is 3 or 4)
        {
            _proxyStage = 5;
            if (_ui.ChooseByText(p, "海域委任")) return true;
        }
        // 不是我們的組成流程（或第二次回到這裡＝選城都不行）：有取消就取消，沒有就硬選海域委任（組成中沒有取消）。
        return _ui.ChooseByText(p, "取消") || _ui.ChooseByText(p, "海域委任");
    }

    /// <summary>航線圖選城（命令的目標港）：依序試目標清單裡的港（不符條件 Core 說 134 後會再問）。</summary>
    private bool ProxyPickTown(PendingInput p)
    {
        var allowed = p.PortChoices ?? Array.Empty<int>();
        while (_proxyTargetIdx < _proxyTargets.Count)
        {
            int t = _proxyTargets[_proxyTargetIdx++];
            if (!allowed.Contains(t)) continue;
            if (_proxyStage == 5)
            {
                _proxyStage = 6;
                OnProxyFormed(t);
            }
            return _ui.Do(new SelectProxyTown(t), "地方艦隊目標港");
        }
        // 清單用完：挑任何我方有佔有率的開放港（組成中一定要選完）。
        int any = allowed.Where(t => t < W.Towns.Length && _planner.Share(t) > 0).OrderByDescending(t => _planner.Share(t)).FirstOrDefault(-1);
        if (any >= 0 && _proxyTargetIdx < _proxyTargets.Count + 3)
        {
            _proxyTargetIdx++;
            if (_proxyStage == 5)
            {
                _proxyStage = 6;
                OnProxyFormed(any);
            }
            return _ui.Do(new SelectProxyTown(any), "地方艦隊目標港（備援）");
        }
        return _ui.Do(new CloseProxyTownSelect());
    }

    private void OnProxyFormed(int target)
    {
        ProxyFormed++;
        string who = _proxyPickedCommander >= 0 ? _bs.Data.Texts.FindPerson(_proxyPickedCommander)?.FirstName ?? "?" : "?";
        string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 組成地方艦隊（提督 {who}、統率 {(_proxyPickedCommander >= 0 ? R.Proxy.Leadership(_proxyPickedCommander) : 0)}）→ 海域委任 {_bs.TownName(target)}（金 {_bs.Gold:N0}、現役 {ActiveProxyFleets()} 支）";
        if (ProxyLog.Count < 200) ProxyLog.Add(line);
        if (_log.Count < 20000) _log.Add("[地方艦隊] " + line);
        // 提督從旗艦艙位卸任：下一次靠港重排甲板（測量室、副官室補人）。
        _visitsSinceDeck = 99;
        _lastCompanions = -1;
    }

    /// <summary>
    /// 疑似 Core Bug 避險：地方艦隊抵達「被交戰勢力 100% 獨佔」的港會自動攻城（NpcFleetRules.ArrivalSiegeCheck），佔領時
    /// NpcFleetRules.AutoSiege.cs:207 用港名當參數說 ProxyVictory（訊息 2669..2676「我們勝利了！」沒有 %s）→ MessageFormatter 丟 ArgumentException、整局當掉
    ///（Phase 4.0 伍丁種子 1 第 2782 天）。所以有地方艦隊在附近（同大海域或 3,000 像素內）時，不對持有 100% 獨佔港的勢力宣戰。
    /// </summary>
    public bool ProxySiegeRisk(int force)
    {
        // Phase 4.1：Core 已在 c523916 修好 AutoSiege.cs:207 的佔領台詞參數（ProxyVictory 不再帶港名），這個避險不再需要——
        // 它擋下了「有地方艦隊在附近時對獨佔港勢力宣戰」，白白鎖住主攻宣戰。保留 UW4BOT_NOPROXY41=1 可回到 4.0 行為做消融。
        if (!Phase41Flags.NoProxy41) return false;
        if (Phase40Flags.NoProxy || force < 0 || force >= W.Forces.Length) return false;
        var fleets = new List<(int X, int Y, int Region)>();
        for (int i = 0; i < ProxyFleetRules.ProxyFleetCount; i++)
        {
            int fid = ProxyFirst + i;
            if (fid >= W.Fleets.Length || (W.Fleets[fid].NavigationFlags & 1) != 0) continue;
            Fleet f = W.Fleets[fid];
            int t = f.ActionTargetTownId < W.TownStatics.Length ? f.ActionTargetTownId : f.CurrentTownId;
            fleets.Add((f.PosX, f.PosY, t < W.TownStatics.Length ? TownQueries.RegionOf(W, t) : -1));
        }
        if (fleets.Count == 0) return false;
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            TownForceShare top = W.Towns[t].ForceShares[0];
            if (top.ForceId != force || top.SharePercent < 100) continue;
            int region = TownQueries.RegionOf(W, t);
            TownStatic st = W.TownStatics[t];
            if (fleets.Any(f => f.Region == region || Uw4.Bot.Nav.PassMap.PixelDistance(f.X, f.Y, st.SeaEntryX, st.SeaEntryY) < 3000))
            {
                _bs.P40.Add("proxy.siegeguard");
                return true;
            }
        }
        return false;
    }

    /// <summary>每天記帳：月結 Prev* 變動 → 累加淨額；現役支數下降 → 記損失（被打沉／解散）。</summary>
    public void TrackProxyLedger()
    {
        try
        {
            int active = 0;
            for (int i = 0; i < 6 && i < W.ProxyFleetRecords.Length; i++)
            {
                int fid = ProxyFirst + i;
                bool on = fid < W.Fleets.Length && (W.Fleets[fid].NavigationFlags & 1) == 0;
                if (on) active++;
                if (_proxyWasActive[i] && !on)
                {
                    ProxyLost++;
                    Fleet lf = W.Fleets[fid];
                    if (lf.ActionTargetTownId < Uw4Constants.TOWN_COUNT && lf.ActionTargetTownId < W.TownStatics.Length && _proxyRecallDay != _bs.ElapsedDays)
                        _proxyLostRegion[TownQueries.RegionOf(W, lf.ActionTargetTownId)] = _bs.ElapsedDays;
                    string where = $"({lf.PosX},{lf.PosY}) 目標 {(lf.ActionTargetTownId < W.TownStatics.Length ? _bs.TownName(lf.ActionTargetTownId) : "?")}";
                    string line = $"第 {_bs.ElapsedDays} 天 地方艦隊 #{fid} 消失（被擊沉或解散）：{where}；最近台詞：{string.Join("／", _bs.Session.DialogLog.Skip(Math.Max(0, _bs.Session.DialogLog.Count - 3)).Select(d => d.Text))}";
                    if (ProxyLog.Count < 200) ProxyLog.Add(line);
                    if (_log.Count < 20000) _log.Add("[地方艦隊] " + line);
                }
                _proxyWasActive[i] = on;
                ProxyFleetRecord rec = W.ProxyFleetRecords[i];
                var now = (rec.PrevRevenue, rec.PrevExpense, rec.PrevCarryoverLoss);
                if (now != _proxyPrev[i])
                {
                    _proxyPrev[i] = now;
                    if (on) ProxyNetTotal += (long)rec.PrevRevenue - rec.PrevExpense - rec.PrevCarryoverLoss;
                }
            }
            ProxyMaxActive = Math.Max(ProxyMaxActive, active);
        }
        catch { /* 換世界中 */ }
    }
}
