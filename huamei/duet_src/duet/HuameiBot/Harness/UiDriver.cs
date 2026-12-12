using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Harness;

/// <summary>一個是／否詢問的完整情境：訊息編號、全文、底下是哪個畫面。</summary>
public sealed record YesNoAsk(int? MsgId, string Text, ScreenId BaseScreen)
{
    public bool Has(string s) => Text.Contains(s, StringComparison.Ordinal);
}

/// <summary>策略層對是／否的意見；null＝沒意見，交給 UiDriver 的預設規則。</summary>
public interface IYesNoPolicy
{
    bool? Decide(YesNoAsk ask);
}

/// <summary>
/// 畫面操作的乾淨封裝：對話推進、是／否分派、依「選單文字」選項（不盲猜 index）、各種等待點的合理預設、
/// 以及「策略的動作被拒時」的逃生路徑。策略層只決定「要做什麼」，怎麼在畫面上做到由這裡負責。
/// </summary>
public sealed class UiDriver
{
    private readonly BotSession _bs;
    private readonly List<string> _log;

    public UiDriver(BotSession bs, List<string> log)
    {
        _bs = bs;
        _log = log;
    }

    /// <summary>
    /// Phase 3.7 精簡水手：艦隊物資倉庫少、續航不到 40 天時，分配水手只補到必要人數的 1.04 倍（平時 1.15 倍）——
    /// 可航行天數＝Min(水,糧)×10÷水手，多帶的人直接縮短航程（拉斐爾 5 艘大船 387 人只能航行 32 天，盧安達→開普敦來回折返上百次）。
    /// </summary>
    public bool LeanCrew { get; set; }

    /// <summary>Phase 3.7 滿編水手：資金充裕、主線要宣戰卻只差艦隊戰力（耐久＋2×水手）時，水手補到每艘船的容量上限。</summary>
    public bool FullCrew { get; set; }

    /// <summary>Phase 3.8 戰鬥水手倍率（0＝不用）：每艘船帶必要人數 × 倍率（不超過容量）。</summary>
    public double CombatCrewFactor { get; set; }

    /// <summary>速通模式專用：跳過 Phase 3.9 旗艦硬塞 +60 人（連射砲風箏不接舷，避免把 3 物資倉旗艦續航砍半成 15 天）。</summary>
    public bool SkipFlagshipCrewBonus { get; set; }

    /// <summary>對照實驗：UW4BOT_NOFLAGCREW=1 關閉 Phase 3.9「旗艦多帶 60 人」。</summary>
    public static readonly bool FlagshipCrewOff = Environment.GetEnvironmentVariable("UW4BOT_NOFLAGCREW") == "1" || Uw4.Bot.Player.Phase39Flags.P39Off;



    /// <summary>連續被拒（含逃生也失敗）的步數；BasePlayer 用它判定卡死。</summary>
    public int ConsecutiveFailures { get; private set; }

    public int Escapes { get; private set; }

    // ───────────────────────── 是／否 ─────────────────────────

    /// <summary>
    /// 預設的是／否規則（策略沒意見時）：會開戰、宣戰、攻城、解雇、付違約金、改補給比例、收下奇怪禮物的一律「否」；
    /// 其他（確認交易、補給、修船、住宿、募兵、劇情詢問）預設「是」。
    /// </summary>
    public static bool DefaultYesNo(YesNoAsk a)
    {
        if (a.MsgId is 962 or 266 or 2854 or 64 or 991) return false;
        if (a.MsgId is >= 1522 and <= 1529) return false; // 支援交戰中的同盟
        if (a.MsgId is >= 2028 and <= 2035) return false; // 攻打港口
        if (a.MsgId is >= 1730 and <= 1744) return false; // 宣戰
        if (a.Has("宣戰") || a.Has("進攻") || a.Has("支援嗎") || a.Has("解雇") || a.Has("違約金")) return false;
        if (a.Has("結束遊戲") || a.Has("回到標題")) return false;
        return true;
    }

    public YesNoAsk Describe(PendingInput p)
    {
        string text = p.Text ?? _bs.Data.Messages.Text(p.MsgId) ?? "";
        ScreenId baseScreen = ScreenId.TownSceneView;
        try { baseScreen = _bs.Session.Screen.BaseScreen; } catch { /* 畫面現算失敗不影響回答 */ }
        return new YesNoAsk(p.MsgId, text, baseScreen);
    }

    public bool AnswerYesNo(PendingInput p, IYesNoPolicy? policy)
    {
        YesNoAsk ask = Describe(p);
        bool yes = policy?.Decide(ask) ?? DefaultYesNo(ask);
        if (_bs.TryAnswer(yes)) return Ok();
        // 回答被拒幾乎不可能（只有不是 YesNo 時）：試另一個答案。
        return _bs.TryAnswer(!yes) ? Ok() : Fail($"是／否回答被拒：{_bs.LastReject}");
    }

    // ───────────────────────── 選單 ─────────────────────────

    /// <summary>依選單畫面產生正確種類的選單動作（交易所收 SelectTradeMenu、碼頭收 SelectPierMenu……其他收 ChooseMenuItem）。</summary>
    public static PlayerAction MenuAction(ScreenId screen, int index) => screen switch
    {
        ScreenId.TradeMenu => new SelectTradeMenu(index),
        ScreenId.PierMenu => new SelectPierMenu(index),
        ScreenId.DepartMenu => new SelectDepartMenu(index),
        ScreenId.SystemMenu => new SelectSystemMenu(index),
        ScreenId.ShipyardMenu => new SelectShipyardMenu(index),
        ScreenId.ShipyardBuyMenu => new SelectShipyardBuyMenu(index),
        ScreenId.DockMenu or ScreenId.PierDockMenu => new SelectDockMenu(index),
        ScreenId.TavernMenu => new SelectTavernMenu(index),
        ScreenId.InnMenu => new SelectInnMenu(index),
        ScreenId.InnDaysMenu => new SelectInnDaysMenu(index),
        ScreenId.GuildMenu => new SelectGuildMenu(index),
        _ => new ChooseMenuItem(index),
    };

    /// <summary>找文字含 text 且可選的選項。</summary>
    public static MenuChoice? FindOption(PendingInput p, string text)
        => p.MenuOptions?.FirstOrDefault(o => o.Enabled && o.Text.Contains(text, StringComparison.Ordinal));

    /// <summary>依選項文字選（找不到或被拒回 false，不亂猜 index）。</summary>
    public bool ChooseByText(PendingInput p, params string[] texts)
    {
        foreach (string t in texts)
        {
            if (FindOption(p, t) is MenuChoice c && _bs.TrySubmit(MenuAction(p.Screen, c.Index))) return Ok();
        }
        return false;
    }

    /// <summary>選第一個可選項（劇情二選一、海上選單等沒有偏好時）。</summary>
    public bool ChooseFirst(PendingInput p)
    {
        MenuChoice? c = p.MenuOptions?.FirstOrDefault(o => o.Enabled);
        return c != null && _bs.TrySubmit(MenuAction(p.Screen, c.Index)) && Ok();
    }

    /// <summary>離開選單：先找「離開／取消／出港／返回」字樣，再用 −1（右鍵／Esc）。</summary>
    public bool LeaveMenu(PendingInput p)
    {
        if (ChooseByText(p, "離開", "取消", "返回")) return true;
        if (_bs.TrySubmit(MenuAction(p.Screen, -1))) return Ok();
        if (_bs.TrySubmit(new LeaveFacility())) return Ok();
        return false;
    }

    // ───────────────────────── 送動作 ─────────────────────────

    /// <summary>送策略的動作；被拒就走逃生路徑。回傳是否有任何動作被接受。</summary>
    public bool Do(PlayerAction action, string why = "")
    {
        if (_bs.Rec != null && why.Length > 0) _bs.Rec.Doing = why;
        if (_bs.TrySubmit(action)) return Ok();
        string reason = _bs.LastReject ?? "";
        if (_log.Count < 20000) _log.Add($"[拒絕] 第 {_bs.Steps} 步 {Safe(() => _bs.Pending.Kind + "/" + _bs.Pending.Screen)} {action} {why} → {reason}");
        return Escape();
    }

    private static string Safe(Func<string> f)
    {
        try { return f(); } catch { return "?"; }
    }

    /// <summary>
    /// 逃生：依目前等待點的種類試一串「關掉／離開／取消」動作，第一個被接受就停。
    /// 都不行就記一次失敗（BasePlayer 連續失敗太多次判定卡死）。
    /// </summary>
    public bool Escape()
    {
        PendingInput p;
        try { p = _bs.Pending; }
        catch (Exception ex) { return Fail($"取不到等待點：{ex.Message}"); }
        Escapes++;
        foreach (PlayerAction a in EscapeCandidates(p))
        {
            if (_bs.TrySubmit(a)) return Ok();
        }
        if (p.Kind == PendingKind.YesNo && _bs.TryAnswer(false)) return Ok();
        return Fail($"逃生路徑全被拒（{p.Kind}/{p.Screen}）：{_bs.LastReject}");
    }

    private static IEnumerable<PlayerAction> EscapeCandidates(PendingInput p)
    {
        switch (p.Kind)
        {
            case PendingKind.EventDialog:
                yield return new AdvanceDialog();
                break;
            case PendingKind.Menu:
                if (p.MenuOptions?.FirstOrDefault(o => o.Enabled && (o.Text.Contains("離開") || o.Text.Contains("取消") || o.Text.Contains("返回") || o.Text.Contains("出港"))) is MenuChoice leave)
                    yield return MenuAction(p.Screen, leave.Index);
                yield return MenuAction(p.Screen, -1);
                yield return new LeaveFacility();
                if (p.MenuOptions?.FirstOrDefault(o => o.Enabled) is MenuChoice first) yield return MenuAction(p.Screen, first.Index);
                break;
            case PendingKind.SupplyRatio:
                yield return new AdjustSupplyRatio(Math.Clamp(p.WaterRatio == 0 ? 50 : p.WaterRatio, 40, 60));
                break;
            case PendingKind.AutoSailTarget:
                yield return new CloseAutoSailTarget();
                yield return new AutoSailGoManual();
                break;
            case PendingKind.TargetPort:
                yield return new ClosePricePortSelect();
                break;
            case PendingKind.SaveSlot:
                yield return new SelectSaveLoadSlot(-1);
                break;
            case PendingKind.Amount:
                yield return new CommercialInvest(0);
                break;
            case PendingKind.Ship:
                yield return new SelectShipSlot(-1);
                break;
            case PendingKind.Text:
                yield return new ConfirmShipName(null);
                yield return new CancelTextPad();
                break;
            case PendingKind.Remodel:
                yield return new CancelCannonSelect();
                yield return new CancelItemSelect();
                yield return new CancelTextPad();
                yield return new CancelRemodel();
                break;
            case PendingKind.Item:
                yield return new CancelItemSelect();
                break;
            case PendingKind.CrewAlloc:
                yield return new ConfirmCrewAlloc();
                yield return new CancelCrewAlloc();
                break;
            case PendingKind.Cargo when p.Cargo is { Mode: 0 } sale:
                // Keep the previous automatic loading order using the legal sale cargo UI.
                int warehouseSlot = Array.FindIndex(sale.Warehouse, item => !item.IsEmpty);
                if (warehouseSlot >= 0)
                {
                    for (int ship = 0; ship < sale.Ships.Length; ship++)
                    {
                        if (!sale.Ships[ship].Take(sale.CargoRooms[ship]).Any(item => item.IsEmpty)) continue;
                        yield return ship == sale.SelectedShip
                            ? new CargoOrganizeOp("wh_to_ship", Slot: warehouseSlot)
                            : new CargoOrganizeOp("select_ship", ShipSlot: ship);
                        yield break;
                    }
                }
                yield return new ConfirmCargoOrganize();
                yield break;
            case PendingKind.Cargo:
                yield return new ConfirmCargoOrganize();
                yield return new CancelCargoOrganize();
                break;
            case PendingKind.Person:
                yield return new CancelPersonSelect();
                break;
            case PendingKind.DockShipSwap:
                yield return new CancelDockShipSwap();
                break;
            case PendingKind.DockReorder:
                yield return new CancelDockReorder();
                break;
            case PendingKind.BattleTarget:
                yield return new CancelBattleTargetSelect();
                break;
            case PendingKind.BootyCargo:
                yield return new ConfirmBootyCargo();
                yield return new CancelBootyCargo();
                break;
        }
        // 畫面動作：依常見畫面的關閉鈕
        switch (p.Screen)
        {
            case ScreenId.TradingView: yield return new CancelTrade(); break;
            case ScreenId.PriceInformationView: yield return new ClosePriceInfo(); break;
            case ScreenId.BoardingView: yield return new ContinueBoarding(); break;
            case ScreenId.DuelView: yield return new ContinueDuel(); break;
        }
        if (p.Panel != null)
        {
            yield return new PanelOp(PanelOpKind.Close);
            yield return new PanelOp(PanelOpKind.Cancel);
            yield return new DeckOp(DeckOpKind.Leave);
        }
        yield return new CloseRouteMapTownInfo();
        yield return new CloseRouteMapFleetInfo();
        yield return new CloseRouteMapForceInfo();
        yield return new CloseRouteMap();
        yield return new DeckOp(DeckOpKind.Leave);
        yield return new PanelOp(PanelOpKind.Close);
        yield return new LeaveFacility();
        yield return new AdvanceDialog();
    }

    // ───────────────────────── 各種等待點的預設 ─────────────────────────

    /// <summary>
    /// 策略不管的等待點用這裡的預設處理（回傳是否處理成功）。
    /// 補給比例→維持 50；選港→取消；存讀檔→取消；數字盤→0；選船→取消；字盤→沿用預填名；改造→取消；
    /// 選寶物→取消；分配水手→依必要人數分配後決定；分配貨物→決定；人選→取消；船塢兩窗→取消；選敵→取消；
    /// 戰利品→先把俘獲的貨盡量裝上船再決定；白兵、一騎討→繼續。
    /// </summary>
    public bool HandleDefault(PendingInput p)
    {
        switch (p.Kind)
        {
            case PendingKind.EventDialog:
                return Do(new AdvanceDialog());
            case PendingKind.SupplyRatio:
                return Do(new AdjustSupplyRatio(Math.Clamp(p.WaterRatio == 0 ? 50 : p.WaterRatio, 40, 60)));
            case PendingKind.CrewAlloc:
                return HandleCrewAlloc(p);
            case PendingKind.BootyCargo:
                return HandleBooty(p);
            case PendingKind.Menu:
                // 沒有偏好的選單：劇情二選一、技能選單選第一項；叛亂選「懷柔」（不需要衝鋒隊長）；船員全失選「編組水手」。
                if (p.Screen == ScreenId.MutinyMenu && ChooseByText(p, "懷柔")) return true;
                if (p.Screen == ScreenId.CrewGoneMenu && ChooseByText(p, "編組水手")) return true;
                if (p.Screen is ScreenId.EventChoiceMenu or ScreenId.SkillMenu or ScreenId.SeaChoiceMenu or ScreenId.MutinyMenu) return ChooseFirst(p) || Escape();
                return LeaveMenu(p) || Escape();
            case PendingKind.Action:
                return p.Screen switch
                {
                    ScreenId.BoardingView => Do(new ContinueBoarding()),
                    ScreenId.DuelView => Do(new ContinueDuel()),
                    _ => Escape(),
                };
            default:
                return Escape();
        }
    }

    /// <summary>
    /// 分配水手：每艘船先 1 人、再補到必要水手（旗艦優先）、剩下的依序補到容量。先減後加，避免中途總數超過可用人數。
    /// </summary>
    private bool HandleCrewAlloc(PendingInput p)
    {
        if (p.CrewShips is not { Count: > 0 } ships || p.CrewCapacities is not { } caps || p.CrewCounts is not { } counts) return Do(new ConfirmCrewAlloc());
        RuleBook rb = _bs.Queries.For(_bs.World);
        int n = Math.Min(ships.Count, Math.Min(caps.Count, counts.Count));
        int remaining = p.CrewTarget;
        var want = new int[n];
        // 第 0 輪：每艘船至少 1 人（Core 的出港檢查：任何一艘船 0 人就不能出港）
        for (int i = 0; i < n && remaining > 0; i++)
        {
            if (caps[i] <= 0) continue;
            want[i] = 1;
            remaining--;
        }
        // 第 1 輪：補到必要人數（旗艦優先）
        for (int i = 0; i < n; i++)
        {
            int req = ships[i] < _bs.World.Ships.Length ? rb.Ships.RequiredCrew(_bs.World.Ships[ships[i]]) : 0;
            int add = Math.Min(Math.Max(0, Math.Min(req, caps[i]) - want[i]), remaining);
            want[i] += add;
            remaining -= add;
        }
        // Phase 3.9 第 1.5 輪：多出來的人旗艦（第 0 格，主角座艦）先拿，最多「必要 ＋ Min(60, 容量−必要)」——總人數不變、只改分配。
        // 旗艦水手歸 0＝GameOver／回標題；第一版旗艦只拿必要人數的倍數（87 人），全艦隊 459 人卻在一次接舷裡被打光（拉斐爾種子 5 第 7000 天）。
        // （試過「多募 60 人給旗艦」：必要水手少的艦隊等於多帶三成，續航大減，繞好望角的長航段過不去，拉斐爾 16 種子必經 222→182。）
        if (n > 0 && remaining > 0 && !FlagshipCrewOff && !SkipFlagshipCrewBonus)
        {
            int req0 = ships[0] < _bs.World.Ships.Length ? rb.Ships.RequiredCrew(_bs.World.Ships[ships[0]]) : 0;
            int t0 = Math.Min(caps[0], req0 + Math.Min(60, Math.Max(0, caps[0] - req0)));
            int add0 = Math.Min(Math.Max(0, t0 - want[0]), remaining);
            want[0] += add0;
            remaining -= add0;
        }
        // 第 2 輪：補到必要人數的 1.15 倍（不超過容量）——留一點海戰與疾病折損的餘裕，但不多帶（多的人吃水糧、縮短航程）。
        // 剩下沒配的人：有新募／俘獲時 Core 會捨棄（問 77..79「%s名水手未配置」答是），主動開窗時等於解雇。
        for (int i = 0; i < n && remaining > 0; i++)
        {
            int req = ships[i] < _bs.World.Ships.Length ? rb.Ships.RequiredCrew(_bs.World.Ships[ships[i]]) : 0;
            int target = FullCrew ? caps[i] : CombatCrewFactor > 0 ? Math.Min(caps[i], (int)Math.Ceiling(req * CombatCrewFactor) + 1)
                : Math.Min(caps[i], LeanCrew ? (int)Math.Ceiling(req * 1.04) + 1 : (int)Math.Ceiling(req * 1.15) + 2);
            int add = Math.Min(Math.Max(0, target - want[i]), remaining);
            want[i] += add;
            remaining -= add;
        }
        // 先減後加
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < n; i++)
            {
                bool dec = want[i] < counts[i];
                if ((pass == 0) == dec && want[i] != counts[i]) return Do(new AdjustCrewAlloc(i, want[i]), "分配水手");
            }
        }
        return Do(new ConfirmCrewAlloc());
    }

    private int _bootyLoads;

    /// <summary>戰利品：選每艘船，把倉庫裡的貨逐格裝上（裝不下 Core 會略過），試過一輪就決定（剩下的照 317／326 丟棄或拖走）。</summary>
    private bool HandleBooty(PendingInput p)
    {
        CargoSession? c = p.Cargo;
        if (c == null || !c.WarehouseHasCargo || _bootyLoads > 40)
        {
            _bootyLoads = 0;
            return Do(new ConfirmBootyCargo());
        }
        for (int s = 0; s < c.ShipIds.Count; s++)
        {
            int rooms = s < c.CargoRooms.Count ? c.CargoRooms[s] : 0;
            int used = c.Ships[s].Take(rooms).Count(x => !x.IsEmpty);
            if (used >= rooms) continue;
            if (c.SelectedShip != s) return Do(new BootyCargoOp("select_ship", s));
            for (int i = 0; i < c.Warehouse.Length; i++)
            {
                if (c.Warehouse[i].IsEmpty) continue;
                _bootyLoads++;
                return Do(new BootyCargoOp("captured_to_player", s, i));
            }
        }
        _bootyLoads = 0;
        return Do(new ConfirmBootyCargo());
    }

    private bool Ok()
    {
        ConsecutiveFailures = 0;
        return true;
    }

    private bool Fail(string why)
    {
        ConsecutiveFailures++;
        if (_log.Count < 20000) _log.Add($"[失敗] 第 {_bs.Steps} 步 {why}");
        return false;
    }
}
