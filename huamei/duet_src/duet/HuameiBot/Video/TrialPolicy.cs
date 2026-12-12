using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Core;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Video;

/// <summary>
/// 任務 W 首片劇本的單步決策器：拉斐爾從標題開新局 → 開場劇情（事件 46）→ 里斯本買貨＋募水手＋補給 → 出港
/// → 手動航行到休達（導航器即時算航向）→ 休達事件 47 → 賣貨成交 → 回到街上收尾。
/// <para>
/// 只「提出」一筆操作（<see cref="Next"/>），不自己送：送的人是無頭執行器或 Godot 的 VideoDriver，送完呼叫 <see cref="Observe"/>。
/// 固定的只有起局與目標港；買什麼、買幾箱、補給、航向、是／否答案都依當下 Screen／Pending 現算，不寫死按鍵。
/// 決策只看 Core 狀態與自己的計數器（沒有亂數、沒有時鐘），所以同一串狀態 → 同一串操作，無頭與 Godot 兩端一致。
/// </para>
/// </summary>
public sealed class TrialPolicy
{
    private readonly BotSession _bs;
    private readonly int _hero;
    private readonly List<string> _log;
    private SeaNavigator? _nav;

    private Stage _stage = Stage.Title;
    private int _homeTown = -1;
    private int _targetTown = -1;
    private int _skillsPicked;
    private bool _boughtHome;
    private bool _recruited;
    private bool _soldTarget;
    private bool _tradeSubmitted;
    private int _guard;
    private uint _goldBeforeSale;

    private enum Stage { Title, Opening, HomeTrade, Tavern, Pier, Sail, Arrive, TargetTrade, Finish, Done }

    public TrialPolicy(BotSession bs, int hero, List<string> log)
    {
        _bs = bs;
        _hero = hero;
        _log = log;
    }

    public string TargetName { get; private set; } = "休達";

    /// <summary>休達成交：賣前金錢、賣後金錢（報告與 HUD 用）。</summary>
    public (uint Before, uint After)? Sale { get; private set; }

    /// <summary>里斯本買進的貨（品名×箱數）。</summary>
    public List<string> Bought { get; } = new();

    public List<string> Log => _log;

    private GameSession S => _bs.Session;

    private World W => _bs.World;

    // ───────────────────────── 對外 ─────────────────────────

    /// <summary>看當下狀態，提出下一筆操作（不送）。</summary>
    public TrialOp Next()
    {
        if (_stage == Stage.Done) return TrialOp.Done(GoalText(), "收尾");
        ScreenState scr = S.Screen;
        PendingInput p = S.Pending;

        // 劇情對話：要玩家按一下才往下（事件 46／47 的每一句）。
        if (p.Kind == PendingKind.EventDialog || p.Kind == PendingKind.GameOver)
            return Op(new AdvanceDialog(), DialogDoing(scr, "劇情"));
        // 一般對話佇列：一則一則看完（只改畫面）。
        if (scr.Dialogs.Count > 0)
            return new TrialOp(TrialOpKind.Dismiss, null, false, GoalText(), DialogDoing(scr, "對話"), Phase());

        return p.Kind switch
        {
            PendingKind.YesNo => DecideYesNo(p, scr),
            PendingKind.Menu => DecideMenu(p, scr),
            PendingKind.CrewAlloc => DecideCrew(p),
            PendingKind.SupplyRatio => Op(new AdjustSupplyRatio(Math.Clamp(p.WaterRatio == 0 ? 50 : p.WaterRatio, 40, 60)), "補給比例：水糧各半"),
            PendingKind.AutoSailTarget => Op(new AutoSailGoManual(), "改手動出海（AI 自己掌舵）"),
            PendingKind.Action => DecideAction(p, scr),
            _ => Fallback(p, $"未預期的等待點 {p.Kind}/{p.Screen}"),
        };
    }

    /// <summary>外部送完一筆之後呼叫：推進統計時鐘，並依結果推進劇本階段。</summary>
    public void Observe(TrialOp op, bool accepted, string? reason)
    {
        _bs.ObserveExternal(op.Action?.ToString() ?? op.Kind.ToString(), accepted, reason);
        if (!accepted)
        {
            _guard++;
            if (_log.Count < 4000) _log.Add($"[拒絕] #{_bs.Steps} {op.Kind} {op.Action} → {reason}");
        }
        else _guard = 0;
        if (_guard > 30) throw new InvalidOperationException($"試錄策略連續被拒 30 次：最後 {op.Kind} {op.Action} → {reason}");
        Stage before = _stage;
        AdvanceStage();
        if (before != _stage || _stage == Stage.Opening) UpdateProofs();
    }

    public string CurrentPhase => Phase();

    /// <summary>持有的霸者之證數（Core 的條件求值，前後還原亂數；每筆操作後更新，兩端同一條路）。</summary>
    public int ProofsHeld { get; private set; }

    /// <summary>目前目標（HUD 用；不推進任何狀態）。</summary>
    public string CurrentGoal => GoalText();

    private Uw4.Bot.Quest.LiveEventState? _live;

    private void UpdateProofs()
    {
        try
        {
            if (W.Items.Length == 0 || !S.EventsEnabled) return;
            _live ??= new Uw4.Bot.Quest.LiveEventState(S);
            int b = Uw4.Bot.Quest.LiveEventRadar.ProofBase(_hero);
            int n = 0;
            for (int i = 0; i < 7; i++) if (b + i < W.Items.Length && _live.ItemHeld(b + i)) n++;
            ProofsHeld = n;
        }
        catch { /* 換世界中 */ }
    }

    // ───────────────────────── 階段 ─────────────────────────

    private void AdvanceStage()
    {
        ScreenState scr;
        try { scr = S.Screen; }
        catch { return; }
        int town = scr.TownInfo?.TownId ?? -1;
        switch (_stage)
        {
            case Stage.Title when scr.Title == null && W.Fleets.Length > 0:
                _stage = Stage.Opening;
                break;
            case Stage.Opening when scr.TopScreen == ScreenId.TownSceneView && scr.Dialogs.Count == 0 && scr.Event == null && town >= 0:
                _homeTown = town;
                _targetTown = FindTown("休達");
                TargetName = _targetTown >= 0 ? S.TownName(_targetTown) : "休達";
                _stage = Stage.HomeTrade;
                _log.Add($"[劇本] 開場結束：在 {S.TownName(town)}，目標港 {TargetName}（{_targetTown}）");
                break;
            case Stage.HomeTrade when _boughtHome && scr.TopScreen == ScreenId.TownSceneView && scr.Dialogs.Count == 0:
                _stage = NeedCrew() ? Stage.Tavern : Stage.Pier;
                break;
            case Stage.Tavern when _recruited && scr.TopScreen == ScreenId.TownSceneView && scr.Dialogs.Count == 0:
                _stage = Stage.Pier;
                break;
            case Stage.Pier when scr.TopScreen == ScreenId.OceanSceneView:
                _stage = Stage.Sail;
                _nav ??= new SeaNavigator(_bs, _bs.Queries, _log);
                _nav.SetDestination(SeaDestination.Town(W, _targetTown, $"前往{TargetName}交易"));
                _log.Add($"[劇本] 出港：第 {_bs.ElapsedDays} 天，往 {TargetName}");
                break;
            case Stage.Sail when town == _targetTown && !_bs.AtSea:
                _stage = Stage.Arrive;
                _log.Add($"[劇本] 靠 {TargetName}：第 {_bs.ElapsedDays} 天");
                break;
            case Stage.Arrive when scr.TopScreen is ScreenId.TownSceneView or ScreenId.TradeMenu or ScreenId.TradingView && scr.Dialogs.Count == 0 && scr.Event == null:
                _stage = Stage.TargetTrade;
                break;
            case Stage.TargetTrade when _soldTarget && scr.TopScreen == ScreenId.TownSceneView && scr.Dialogs.Count == 0:
                Sale = (_goldBeforeSale, _bs.Gold);
                _log.Add($"[劇本] {TargetName}成交：所持金 {_goldBeforeSale:N0} → {_bs.Gold:N0}（第 {_bs.ElapsedDays} 天）");
                _stage = Stage.Finish;
                break;
            case Stage.Finish:
                _stage = Stage.Done;
                break;
        }
    }

    private string Phase() => _stage switch
    {
        Stage.Title => "標題開新局",
        Stage.Opening => "開場劇情",
        Stage.HomeTrade => "里斯本買貨",
        Stage.Tavern => "酒館募水手",
        Stage.Pier => "碼頭補給出港",
        Stage.Sail => "航行",
        Stage.Arrive => "靠港事件",
        Stage.TargetTrade => "休達交易",
        _ => "收尾",
    };

    private string GoalText()
    {
        string home = _homeTown >= 0 ? S.TownName(_homeTown) : "里斯本";
        return _stage switch
        {
            Stage.Title => "目標：開新局，扮演拉斐爾",
            Stage.Opening => "目標：看完開場，接手家族商會",
            Stage.HomeTrade => $"目標：{home}買貨 → 前往{TargetName}交易",
            Stage.Tavern => "目標：募集水手，準備出港",
            Stage.Pier => "目標：補給水糧後出港",
            Stage.Sail => $"目標：航行前往{TargetName}（已出海 {Math.Max(0, _bs.ElapsedDays - _departDay)} 天）",
            Stage.Arrive => $"目標：靠{TargetName}，處理入港事件",
            Stage.TargetTrade => $"目標：在{TargetName}賣出{home}的貨",
            _ => Sale is { } s ? $"完成：{TargetName}成交，所持金 {s.Before:N0} → {s.After:N0}" : "完成",
        };
    }

    private long _departDay;

    // ───────────────────────── 是／否 ─────────────────────────

    private TrialOp DecideYesNo(PendingInput p, ScreenState scr)
    {
        string text = p.Text ?? _bs.Data.Messages.Text(p.MsgId) ?? scr.YesNo?.Text ?? "";
        var ask = new YesNoAsk(p.MsgId, text, scr.BaseScreen);
        string q = Short(text);
        if (text.Contains("停靠"))
        {
            bool dock = _targetTown >= 0 && text.Contains(TargetName);
            return Answer(dock, dock ? $"靠港「{q}」→ 是" : $"不是目的港「{q}」→ 否");
        }
        if (_stage == Stage.Title) return Answer(true, $"確認「{q}」→ 是");
        if (_stage is Stage.HomeTrade or Stage.TargetTrade && scr.BaseScreen == ScreenId.TradingView)
        {
            _tradeSubmitted = true;
            return Answer(true, $"成交「{q}」→ 是");
        }
        if (_stage == Stage.Tavern && text.Contains("募集"))
        {
            // 第一次問「要募集嗎」答是；之後「還要再募嗎」答否。
            bool yes = !_recruitAsked;
            _recruitAsked = true;
            return Answer(yes, $"募集水手「{q}」→ {(yes ? "是" : "否")}");
        }
        bool def = UiDriver.DefaultYesNo(ask);
        return Answer(def, $"「{q}」→ {(def ? "是" : "否")}");
    }

    private bool _recruitAsked;

    private TrialOp Answer(bool yes, string doing) => new(TrialOpKind.YesNo, null, yes, GoalText(), doing, Phase());

    // ───────────────────────── 選單 ─────────────────────────

    private TrialOp DecideMenu(PendingInput p, ScreenState scr)
    {
        IReadOnlyList<MenuChoice> opts = p.MenuOptions ?? Array.Empty<MenuChoice>();
        switch (p.Screen)
        {
            case ScreenId.TitleView:
                return Choose(p, "開新局：選「新遊戲」", "新遊戲", "開始");
            case ScreenId.ScenarioSelectView:
                return Op(new ChooseMenuItem(_hero), $"選主角 {_hero}（拉斐爾）");
            case ScreenId.PlayerStatusView:
                return Op(new ChooseMenuItem(0), "主角確認：決定");
            case ScreenId.SkillMenu:
                {
                    // 選三項熟練技能：商人路線優先挑跟交易、航海有關的（依選單文字；沒有就依序挑）。
                    string[] prefer = { "會計", "交涉", "測量", "航海", "砲術", "語言" };
                    var picked = scr.Title?.PickedSkills ?? (IReadOnlyList<int>)Array.Empty<int>();
                    MenuChoice? c = prefer.Select(t => opts.FirstOrDefault(o => o.Enabled && !picked.Contains(o.Index) && o.Text.Contains(t))).FirstOrDefault(o => o != null)
                        ?? opts.FirstOrDefault(o => o.Enabled && !picked.Contains(o.Index));
                    _skillsPicked++;
                    return c != null ? Op(new ChooseMenuItem(c.Index), $"選熟練技能「{c.Text.Trim()}」") : Fallback(p, "沒有可選技能");
                }
            case ScreenId.EventChoiceMenu:
                {
                    // 劇情二選一：開場拉斐爾選第一項（實測：選「自己也能做的」會設事件旗標 0，休達的事件 47 就不會發生）。
                    _log.Add($"[劇情選擇] {string.Join("／", opts.Select(o => $"{o.Index}:{o.Text.Trim()}"))}");
                    MenuChoice? c = opts.FirstOrDefault(o => o.Enabled);
                    return c != null ? Op(new ChooseMenuItem(c.Index), $"劇情選擇「{c.Text.Trim()}」") : Fallback(p, "劇情選單沒有選項");
                }
            case ScreenId.TradeMenu:
                if (Trading && !TradeDoneHere())
                {
                    _tradeSubmitted = false;
                    return Choose(p, "交易所：選「交易」", "交易");
                }
                return Choose(p, "離開交易所", "離開");
            case ScreenId.TavernMenu:
                if (_stage == Stage.Tavern && !_recruited) return Choose(p, "酒館：選「募集水手」", "募集");
                return Op(UiDriver.MenuAction(p.Screen, opts.Count > 0 ? opts[^1].Index : -1), "離開酒館");
            case ScreenId.PierMenu:
                if (_stage == Stage.Pier) return Choose(p, "碼頭：選「出港」", "出港");
                return Op(UiDriver.MenuAction(p.Screen, -1), "離開碼頭");
            case ScreenId.DepartMenu:
                _departDay = _bs.ElapsedDays;
                return Choose(p, "出港方式：手動「出海」，由 AI 自己掌舵", "出海", "手動");
        }
        // 沒有偏好的選單：離開。
        MenuChoice? leave = opts.FirstOrDefault(o => o.Enabled && (o.Text.Contains("離開") || o.Text.Contains("取消") || o.Text.Contains("返回")));
        if (leave != null) return Op(UiDriver.MenuAction(p.Screen, leave.Index), $"離開「{leave.Text.Trim()}」");
        return Op(UiDriver.MenuAction(p.Screen, -1), $"關閉選單 {p.Screen}");
    }

    private bool Trading => _stage is Stage.HomeTrade or Stage.TargetTrade or Stage.Arrive;

    private bool TradeDoneHere() => _stage == Stage.HomeTrade ? _boughtHome : _soldTarget;

    private TrialOp Choose(PendingInput p, string doing, params string[] texts)
    {
        foreach (string t in texts)
        {
            if (UiDriver.FindOption(p, t) is MenuChoice c)
                return Op(UiDriver.MenuAction(p.Screen, c.Index), doing);
        }
        return Fallback(p, $"{doing}：找不到選項（{string.Join("／", (p.MenuOptions ?? Array.Empty<MenuChoice>()).Select(o => o.Text.Trim()))}）");
    }

    // ───────────────────────── 畫面動作 ─────────────────────────

    private TrialOp DecideAction(PendingInput p, ScreenState scr)
    {
        switch (p.Screen)
        {
            case ScreenId.TownSceneView:
                return TownStep(scr);
            case ScreenId.TradingView:
                return TradingStep(scr);
            case ScreenId.OceanSceneView:
                return SeaStep(scr);
        }
        return Fallback(p, $"畫面 {p.Screen}");
    }

    private TrialOp TownStep(ScreenState scr)
    {
        switch (_stage)
        {
            case Stage.HomeTrade:
            case Stage.TargetTrade:
            case Stage.Arrive:
                if (!TradeDoneHere()) return Op(new EnterFacility(1), "走進交易所");
                break;
            case Stage.Tavern:
                return Op(new EnterFacility(4), "走進酒館募水手");
            case Stage.Pier:
                return Op(new EnterFacility(3), "走到碼頭");
            case Stage.Finish:
            case Stage.Done:
                return TrialOp.Done(GoalText(), Phase());
        }
        return TrialOp.Done(GoalText(), Phase());
    }

    private TrialOp TradingStep(ScreenState scr)
    {
        TradingViewState t = scr.Trading!;
        if (_tradeSubmitted)
        {
            // 「這樣可以吧？」答完後交易視窗又開著（殺價等）：取消離開。
            return Op(new CancelTrade(), "交易視窗：關閉");
        }
        int here = scr.TownInfo?.TownId ?? W.Fleets[W.PlayerFleetId].CurrentTownId;
        if (_stage == Stage.HomeTrade)
        {
            // 買：以「休達賣價 − 本港買價」最高的特產為主，艙位與錢夠就再買一箱。
            int rooms = t.Ships.Where(sh => sh.HasShip).Sum(sh => sh.CargoRooms);
            int held = t.CargoSlots.Count(c => c.CommodityId != null && c.IsRoom);
            uint gold = t.GoldAfterSettlement;
            var best = t.Offers
                .Where(o => o.Remaining > 0)
                .Select(o => (o, margin: (long)SellAt(_targetTown, o.CommodityId, o.Grade) - o.Price))
                .OrderByDescending(x => x.margin)
                .FirstOrDefault();
            bool keepGold = gold > 0 && best.o != null && gold - best.o.Price >= ReserveGold;
            if (best.o != null && held < rooms && best.margin > 0 && gold >= best.o.Price && keepGold && _buyClicks < 12)
            {
                _buyClicks++;
                Bought.Add(best.o.Name);
                return Op(new BuySpecialty(best.o.OfferRow), $"買進「{best.o.Name}」@{best.o.Price}（休達估價 {SellAt(_targetTown, best.o.CommodityId, best.o.Grade)}，每箱賺 {best.margin}）");
            }
            if (t.TotalExpense > 0 || t.TotalIncome > 0)
            {
                _boughtHome = true;
                return Op(new ConfirmTrade(), $"按「決定」：共支出 {t.TotalExpense:N0}");
            }
            _boughtHome = true;
            return Op(new CancelTrade(), "沒有划算的貨，離開交易視窗");
        }
        // 休達：全部賣掉。
        if (t.CargoSlots.Any(c => c.CommodityId != null && !c.IsNewPurchase) && t.SellSlots.All(s => s.CommodityId == null))
        {
            _goldBeforeSale = t.TreasuryGold;
            return Op(new SellAll(), $"把船上的貨全部放到賣出區（{string.Join("、", t.CargoSlots.Where(c => c.CommodityId != null).Select(c => c.Name).Distinct())}）");
        }
        if (t.TotalIncome > 0 || t.TotalExpense > 0)
        {
            _soldTarget = true;
            return Op(new ConfirmTrade(), $"按「決定」：賣出收入 {t.TotalIncome:N0}");
        }
        _soldTarget = true;
        return Op(new CancelTrade(), "船上沒貨可賣，離開交易視窗");
    }

    private int _buyClicks;

    /// <summary>出港要留的錢（補給、募水手）。</summary>
    private const uint ReserveGold = 600;

    private uint SellAt(int town, int cid, int grade)
    {
        if (town < 0) return 0;
        try { return _bs.Queries.For(W).Prices.GetSellPrice(town, cid, grade); }
        catch { return 0; }
    }

    private TrialOp SeaStep(ScreenState scr)
    {
        if (_stage != Stage.Sail || _nav == null)
            return new TrialOp(TrialOpKind.SeaStep, new SailStep(1), false, GoalText(), "航行", Phase(), Sea: true);
        PlayerAction a = _nav.NextAction();
        int heading = scr.Ocean?.Heading ?? 0;
        if (a is SailStep ss)
        {
            int h = ss.Heading ?? heading;
            return new TrialOp(TrialOpKind.SeaStep, new SailStep(1, h), false, GoalText(), $"航行中：航向{Compass(h)}，往{TargetName}", Phase(), Sea: true);
        }
        return a switch
        {
            TurnSail ts => Op(ts, $"依風向調帆（{(ts.Delta > 0 ? "右" : "左")}轉帆）"),
            _ => Op(a, $"操船：{a.GetType().Name}"),
        };
    }

    public static string Compass(int heading)
    {
        string[] names = { "北", "東北", "東", "東南", "南", "西南", "西", "西北" };
        return names[((heading & 255) + 16) / 32 % 8];
    }

    // ───────────────────────── 分配水手 ─────────────────────────

    private TrialOp DecideCrew(PendingInput p)
    {
        _recruited = true;
        if (p.CrewShips is not { Count: > 0 } ships || p.CrewCapacities is not { } caps || p.CrewCounts is not { } counts)
            return Op(new ConfirmCrewAlloc(), "分配水手：確定");
        RuleBook rb = _bs.Queries.For(W);
        int n = Math.Min(ships.Count, Math.Min(caps.Count, counts.Count));
        int remaining = p.CrewTarget;
        var want = new int[n];
        for (int i = 0; i < n && remaining > 0; i++)
        {
            if (caps[i] <= 0) continue;
            want[i] = 1;
            remaining--;
        }
        for (int i = 0; i < n; i++)
        {
            int req = ships[i] < W.Ships.Length ? rb.Ships.RequiredCrew(W.Ships[ships[i]]) : 0;
            int add = Math.Min(Math.Max(0, Math.Min(req, caps[i]) - want[i]), remaining);
            want[i] += add;
            remaining -= add;
        }
        for (int i = 0; i < n && remaining > 0; i++)
        {
            int req = ships[i] < W.Ships.Length ? rb.Ships.RequiredCrew(W.Ships[ships[i]]) : 0;
            int target = Math.Min(caps[i], (int)Math.Ceiling(req * 1.15) + 2);
            int add = Math.Min(Math.Max(0, target - want[i]), remaining);
            want[i] += add;
            remaining -= add;
        }
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < n; i++)
            {
                bool dec = want[i] < counts[i];
                if ((pass == 0) == dec && want[i] != counts[i])
                    return Op(new AdjustCrewAlloc(i, want[i]), $"分配水手：第 {i + 1} 艘 {counts[i]} → {want[i]} 人（必要人數＋一成餘裕）");
            }
        }
        return Op(new ConfirmCrewAlloc(), "分配水手：確定");
    }

    private bool NeedCrew()
    {
        try
        {
            RuleBook rb = _bs.Queries.For(W);
            return _bs.PlayerShips.Any(sh => sh.SailorCount < Math.Max(1, rb.Ships.RequiredCrew(sh)));
        }
        catch { return true; }
    }

    // ───────────────────────── 共用 ─────────────────────────

    private TrialOp Op(PlayerAction a, string doing) => new(TrialOpKind.Submit, a, false, GoalText(), doing, Phase());

    private TrialOp Fallback(PendingInput p, string why)
    {
        if (_log.Count < 4000) _log.Add($"[後備] #{_bs.Steps} {why}");
        foreach (PlayerAction a in EscapeOrder(p)) return Op(a, $"後備處理：{why}");
        return Op(new LeaveFacility(), $"後備處理：{why}");
    }

    private static IEnumerable<PlayerAction> EscapeOrder(PendingInput p)
    {
        if (p.Kind == PendingKind.Menu) yield return UiDriver.MenuAction(p.Screen, -1);
        if (p.Screen == ScreenId.TradingView) yield return new CancelTrade();
        if (p.Panel != null) yield return new PanelOp(PanelOpKind.Close);
        yield return new LeaveFacility();
    }

    private int FindTown(string name)
    {
        for (int i = 0; i < W.TownStatics.Length; i++)
        {
            if (W.TownStatics[i].Name == name) return i;
        }
        return -1;
    }

    private static string Short(string s)
    {
        s = s.Replace('\n', ' ').Replace("\r", "").Trim();
        return s.Length > 24 ? s[..24] + "…" : s;
    }

    private static string DialogDoing(ScreenState scr, string what)
    {
        if (scr.Dialogs.Count == 0) return $"{what}：繼續";
        DialogView d = scr.Dialogs[0];
        string who = d.SpeakerName is { Length: > 0 } n ? n + "：" : "";
        return $"{what}　{who}{Short(d.Line.ShownText)}";
    }
}
