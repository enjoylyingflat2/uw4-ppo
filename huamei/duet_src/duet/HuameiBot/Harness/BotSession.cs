using Uw4.Core;
using Uw4.Core.Events;
using Uw4.Core.Flow;
using Uw4.Core.Persistence;
using Uw4.Core.Text;
using Uw4.Data;

namespace Uw4.Bot.Harness;

/// <summary>開新遊戲與回標題的世界：和 Playtest 一樣用 saves/newgame_N.json（Bot 自己一份，不依賴 Playtest 專案）。</summary>
public sealed class FileWorldSource(string savesDir) : IGameWorldSource
{
    public World CreateBlank() => new();

    public World CreateNewGame(int hero) => WorldStore.Load(Path.Combine(savesDir, $"newgame_{hero}.json"));
}

/// <summary>一場海戰的結局（機器人自己從畫面狀態歸類；Core 沒有公開的結局欄位）。</summary>
public enum BattleResult { Won, Lost, Retreated, Unknown }

/// <summary>
/// 無頭驅動殼：封裝一局 GameSession，所有動作都從這裡送，順便記帳（步數、世代時鐘、城鎮、事件、海戰、交易、金幣、船數）。
/// 為什麼統計放在殼而不是策略層：Phase 3／4 換策略（HTN、搜尋）時統計口徑要一致，報表才能跨版本比較。
/// </summary>
public sealed class BotSession
{
    public const int TicksPerDay = Uw4Constants.TICKS_PER_DAY;

    /// <summary>共用的遊戲資料（文字、事件庫）：七位主角連跑時只載一次。</summary>
    public sealed record GameData(string Root, string DataDir, string SavesDir, GameTexts Texts, EventLibrary Library, MessageTable Messages)
    {
        public static GameData Load(string root)
        {
            string data = Path.Combine(root, "data");
            return new GameData(root, data, Path.Combine(root, "saves"), GameTexts.Load(data), EventLibrary.Load(data), MessageTable.Load(data));
        }
    }

    private int _epoch;
    private uint _segmentStartTick;
    private uint _lastTick;
    private long _closedTicks;
    private readonly Queue<string> _recent = new();

    private BotSession(GameSession session, GameData data, string label)
    {
        Session = session;
        Data = data;
        Label = label;
        Queries = new CoreQueries(data.Texts);
        _epoch = session.WorldEpoch;
        _segmentStartTick = _lastTick = session.World.WorldTick;
        StartGold = Gold;
        MaxGold = StartGold;
        StartShips = ShipCount;
        MaxShips = StartShips;
        NoteTown();
    }

    /// <summary>以指定主角的開局世界（saves/newgame_N.json）啟動；seed≠0 時改寫世界亂數種子（同主角不同局）。</summary>
    public static BotSession StartHero(GameData data, int hero, uint seed)
        => StartSave(data, $"newgame_{hero}", seed);

    /// <summary>以 saves/ 底下任一存檔啟動（帶它的事件狀態；沒有事件狀態檔就不啟用事件，和 Playtest 一致）。</summary>
    public static BotSession StartSave(GameData data, string save, uint seed)
    {
        World world = WorldStore.Load(Path.Combine(data.SavesDir, save + ".json"));
        if (seed != 0) WorldStore.WithSeed(world, seed);
        EventStateSnapshot? eventState = EventStateSnapshot.TryLoadFor(data.DataDir, save);
        GameSession s = GameSession.StartGame(world, data.Texts, GameOptions.Original, new MemorySaveSlotStore(),
            new FileWorldSource(data.SavesDir), data.Library, eventState);
        return new BotSession(s, data, save);
    }

    /// <summary>
    /// 綁定一局「已經存在」的 GameSession（任務 W：Godot 殼自己開的那一局，或無頭從標題開的那一局）。
    /// 綁定後 Bot 不自己送動作也可以：外部每送一筆就呼叫 <see cref="ObserveExternal"/>，統計與導航用的時鐘照樣前進。
    /// </summary>
    public static BotSession Attach(GameSession session, GameData data, string label) => new(session, data, label);

    /// <summary>
    /// 外部（試錄驅動器）已經送出一筆操作：照 TrySubmit 的同一套記帳（步數、接受／拒絕、時鐘、靠港）。
    /// 無頭與 Godot 兩端都走這一條，導航器看到的「經過天數、靠港序號」才會一致。
    /// </summary>
    public void ObserveExternal(string what, bool accepted, string? reason = null)
    {
        Steps++;
        if (!FastMode) Remember(what, accepted);
        if (!accepted)
        {
            Rejected++;
            LastReject = reason;
            return;
        }
        Accepted++;
        AfterAccepted();
    }

    public GameSession Session { get; }

    public GameData Data { get; }

    /// <summary>影子規則簿（唯讀查詢物價、風、陸地、船的必要水手）。</summary>
    public CoreQueries Queries { get; }

    public string Label { get; }

    public World World => Session.World;

    public PendingInput Pending => Session.Pending;

    // ───────────────────────── 統計 ─────────────────────────

    public int Steps { get; private set; }
    public int Accepted { get; private set; }
    public int Rejected { get; private set; }
    public int EpochChanges { get; private set; }

    /// <summary>同世代累計經過的 tick（讀檔／新局換世界時分段相加，不會下溢；做法同 Playtest 的 RandomPlayer）。</summary>
    public long ElapsedTicks => _closedTicks + (_lastTick - (long)_segmentStartTick);

    public long ElapsedDays => ElapsedTicks / TicksPerDay;

    public SortedSet<int> VisitedTowns { get; } = new();
    public uint StartGold { get; }
    public uint MaxGold { get; private set; }
    public int StartShips { get; }
    public int MaxShips { get; private set; }
    public int MinShips { get; private set; } = int.MaxValue;
    /// <summary>Phase 4.0 實戰統計（報告用）。</summary>
    public Uw4.Bot.Player.Phase40Stats P40 { get; } = new();

    /// <summary>Phase 4.1 的實戰統計（同一個計數器型別）。</summary>
    public Uw4.Bot.Player.Phase40Stats P41 { get; } = new();

    public int BattlesWon { get; set; }
    public int BattlesLost { get; set; }
    public int BattlesRetreated { get; set; }
    public int BattlesUnknown { get; set; }
    public int Dockings { get; private set; }
    public long TradeIncome { get; set; }
    public long TradeExpense { get; set; }

    /// <summary>賣出貨物的毛利（賣價－當初進價，逐件相加）。</summary>
    public long TradeMargin { get; set; }

    public int TradesSettled { get; set; }

    /// <summary>同一個「時鐘倒退」只記一次；給 InvariantOracle 讀。</summary>
    public List<string> ClockAnomalies { get; } = new();

    public IReadOnlyCollection<string> RecentActions => _recent;

    /// <summary>玩家勢力金庫（所持金）。</summary>
    public uint Gold => World.PlayerForceId < World.Forces.Length ? World.Forces[World.PlayerForceId].TreasuryGold : 0u;

    public Fleet PlayerFleet => World.Fleets[World.PlayerFleetId];

    public IEnumerable<Ship> PlayerShips => PlayerFleet.ShipInstanceIds.Where(id => id != Uw4Constants.NO_SHIP && id < World.Ships.Length).Select(id => World.Ships[id]);

    public int ShipCount => World.Fleets.Length == 0 || World.PlayerFleetId >= World.Fleets.Length ? 0 : PlayerShips.Count();

    /// <summary>玩家艦隊停靠的港（海上為 98）。</summary>
    public int CurrentTown => World.Fleets.Length == 0 ? Uw4Constants.NO_TOWN : PlayerFleet.CurrentTownId;

    public int PlayedEventCount
    {
        get
        {
            try { return Session.PlayedEvents.Count; }
            catch { return -1; }
        }
    }

    public string TownName(int town) => Session.TownName(town);

    // ───────────────────────── 送動作 ─────────────────────────

    /// <summary>T02 FastMode：關閉訓練期純診斷開銷（InvariantOracle 序列化、每步字串記帳），不改變任何決策或亂數。</summary>
    public bool FastMode { get; set; }

    /// <summary>最後一次被拒的原因（UiDriver 卡住時寫進報表）。</summary>
    public string? LastReject { get; private set; }

    /// <summary>
    /// 送一個動作：接受回 true、被拒回 false（原因在 LastReject）。Core 丟例外不吞：往上拋給 BasePlayer 記成「當掉」並結束這局，
    /// 因為例外後 GameSession 的協程狀態已不可信，硬撐下去只會產生假資料。
    /// </summary>
    public bool TrySubmit(PlayerAction action)
    {
        Steps++;
        FlushDialogs();
        ActionResult r;
        if (action is SailStep)
        {
            // 和玩家（Godot OceanLayer）同一條路：鏡頭先推進，沒推進才開船（TrialOpKind.SeaStep）。
            if (Rec != null) { var (cam, rr) = Rec.SeaStep(action); if (cam) return true; r = rr!; }
            else if (Session.AdvanceOceanCamera()) return true;
            else r = Session.Submit(action);
        }
        else r = Rec != null ? Rec.Submit(action) : Session.Submit(action);
        if (!FastMode) Remember(action.ToString() ?? action.GetType().Name, r.Accepted);
        if (!r.Accepted)
        {
            Rejected++;
            LastReject = r.Reason;
            Tape?.RecordAction(this, action, false, r.Reason);
            OnVideoAction?.Invoke(action, false, r.Reason);
            return false;
        }
        Accepted++;
        AfterAccepted();
        Tape?.RecordAction(this, action, true, null);
        OnVideoAction?.Invoke(action, true, null);
        return true;
    }

    /// <summary>Phase 3.8：動作錄製器（--record 才有；null＝不錄，零額外成本）。</summary>
    public ActionTape? Tape { get; set; }

    /// <summary>Gate 1A VideoTape 錄影掛鉤（null＝不錄，零額外成本）。</summary>
    public Action<PlayerAction, bool, string?>? OnVideoAction { get; set; }
    public Action<bool, bool, string?>? OnVideoYesNo { get; set; }
    public Action? OnVideoDismiss { get; set; }

    /// <summary>是／否回答（同樣記帳）。</summary>
    public bool TryAnswer(bool yes)
    {
        Steps++;
        FlushDialogs();
        ActionResult r = Rec != null ? Rec.Answer(yes) : Session.AnswerYesNo(yes);
        if (!FastMode) Remember(yes ? "是" : "否", r.Accepted);
        if (!r.Accepted)
        {
            Rejected++;
            LastReject = r.Reason;
            Tape?.RecordYesNo(this, yes, false, r.Reason);
            OnVideoYesNo?.Invoke(yes, false, r.Reason);
            return false;
        }
        Accepted++;
        AfterAccepted();
        Tape?.RecordYesNo(this, yes, true, null);
        OnVideoYesNo?.Invoke(yes, true, null);
        return true;
    }

    /// <summary>送出並在被拒時記一筆日誌（給「這步不該被拒」的地方用）。</summary>
    public bool SubmitOrLog(PlayerAction action, List<string> log)
    {
        if (TrySubmit(action)) return true;
        if (log.Count < 400) log.Add($"[拒絕] 第 {Steps} 步 {Pending.Kind}/{Pending.Screen} {action} → {LastReject}");
        return false;
    }

    /// <summary>duet：正式帶全部經同一個 TrialDriver（null＝搜尋時直接送，行為相同、不簽章）。</summary>
    public Uw4.Bot.Video.DuetRecorder? Rec { get; set; }

    /// <summary>送任何操作前先把畫面上的一般對話看完（玩家也得先關掉才能按別的）；只動畫面、不動世界。</summary>
    public void FlushDialogs()
    {
        for (int i = 0; i < 64 && Session.Screen.Dialogs.Count > 0; i++) DismissDialog();
    }

    public void DismissDialog()
    {
        if (Rec != null) Rec.Dismiss(); else Session.DismissDialog();
        OnVideoDismiss?.Invoke();
    }

    private void Remember(string what, bool ok)
    {
        _recent.Enqueue($"#{Steps}{(ok ? "" : "✗")} {what}");
        while (_recent.Count > 30) _recent.Dequeue();
        string screen;
        try { screen = $"{Session.Pending.Kind}/{Session.Pending.Screen}"; } catch { screen = "?"; }
        _trace.Enqueue($"#{Steps} d{ElapsedDays} {(ok ? "" : "✗")}{what} ⇒ {screen}");
        while (_trace.Count > 200) _trace.Dequeue();
    }

    private readonly Queue<string> _trace = new();

    /// <summary>最近 200 步的「動作 ⇒ 之後停在哪個等待點」（除錯用，報表在異常時附上）。</summary>
    public IReadOnlyCollection<string> Trace => _trace;

    private void AfterAccepted()
    {
        TrackClock();
        uint g = Gold;
        if (g > MaxGold) MaxGold = g;
        int ships = ShipCount;
        if (ships > MaxShips) MaxShips = ships;
        if (ships < MinShips) MinShips = ships;
        NoteTown();
    }

    private int _lastTownSeen = Uw4Constants.NO_TOWN;
    private bool _wasAtSea;

    /// <summary>艦隊在海上（Fleet.NavigationFlags 位元 3；SailingRules.IsAtSea）。出港後 CurrentTownId 仍是出發港，不能拿它判斷。</summary>
    public bool AtSea => World.Fleets.Length > 0 && World.PlayerFleetId < World.Fleets.Length && (PlayerFleet.NavigationFlags & 8) != 0;

    /// <summary>
    /// 入港偵測：由「在海上」變成「在港」、或停靠港換了＝一次靠港（BasePlayer／PortManager 用 <see cref="ArrivalSerial"/> 觸發進港作業）。
    /// 第一版只看 CurrentTownId 變化，結果「出港後又靠回同一港」不算靠港，港內任務沒有重排（Phase 2 實跑抓到）。
    /// </summary>
    private void NoteTown()
    {
        if (World.Fleets.Length == 0 || World.PlayerFleetId >= World.Fleets.Length) return;
        int t = CurrentTown;
        bool atSea = AtSea;
        if (!atSea && t < Uw4Constants.TOWN_COUNT && (_wasAtSea || t != _lastTownSeen))
        {
            VisitedTowns.Add(t);
            Dockings++;
            ArrivalSerial++;
        }
        _wasAtSea = atSea;
        _lastTownSeen = t;
    }

    /// <summary>每次靠港（含開局所在港）遞增。</summary>
    public int ArrivalSerial { get; private set; }

    /// <summary>After restoring counters from a phase snapshot: the new session's world epoch is the current segment.</summary>
    internal void ResyncEpoch() => _epoch = Session.WorldEpoch;

    private void TrackClock()
    {
        int epoch = Session.WorldEpoch;
        uint tick = World.WorldTick;
        if (epoch != _epoch)
        {
            _closedTicks += _lastTick - (long)_segmentStartTick;
            EpochChanges++;
            _epoch = epoch;
            _segmentStartTick = _lastTick = tick;
            return;
        }
        if (tick < _lastTick)
        {
            if (ClockAnomalies.Count < 20) ClockAnomalies.Add($"第 {Steps} 步：同世代 {epoch} 內 WorldTick 由 {_lastTick} 倒退成 {tick}");
            _closedTicks += _lastTick - (long)_segmentStartTick;
            _segmentStartTick = tick;
        }
        _lastTick = tick;
    }

    // ───────────────────────── 快照（Phase 4 搜尋用） ─────────────────────────

    /// <summary>
    /// 世界深拷貝（JSON 來回）。只拷 World；事件進度另由 <see cref="GameSession.ExportEventProgress"/> 取。
    /// Phase 4 要「從快照分岔再跑」時，用這份世界＋事件進度另開一個 GameSession 即可（Core 的 StartGame 支援 resumeFromSave）。
    /// </summary>
    public World SnapshotWorld() => World.FromJson(World.ToJson());
}
