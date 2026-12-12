using System.Text;
using Uw4.Bot.Graph;
using Uw4.Bot.Harness;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Quest;

/// <summary>一位主角的主線實跑結果。</summary>
public sealed record QuestStats(
    int Hero,
    string HeroName,
    RunResult Result,
    bool Ending,
    long EndingDay,
    IReadOnlyList<int> ProofsHeld,
    int ProofCount,
    IReadOnlyDictionary<int, long> ProofDays,
    (int Done, int Total) Must,
    (int Done, int Total) All,
    IReadOnlyDictionary<int, long> ClosureCompletions,
    int EventsPlayed,
    uint StartGold,
    uint EndGold,
    uint MaxGold,
    int EndShips,
    int MaxShips,
    IReadOnlyList<string> VisitedTowns,
    int Regions,
    int BattlesWon,
    int BattlesLost,
    int BattlesRetreated,
    int BattlesUnknown,
    IReadOnlyList<InvariantFinding> Findings,
    IReadOnlyList<string> DeadForces,
    IReadOnlyList<string> ProtectedUnlocks,
    IReadOnlyDictionary<LeafKind, int> LeafChosen,
    int QuestSteps,
    int SeaSearches,
    int SeaSearchHits,
    long QuestInvested,
    long TradeMargin,
    IReadOnlyList<FrontierDump> Frontiers,
    string FinalFrontier,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<string> Log,
    IReadOnlyList<int> PlayedEvents)
{
    /// <summary>Phase 3.6 追加統計。</summary>
    public QuestExtra Extra { get; init; } = new();
}

/// <summary>Phase 3.6：宣戰／威壓文書、勢力滅亡歸因、保護港解鎖時間線、重複觸發防呆、主線買貨、艦隊升級、出港防餓死、局末軌跡。</summary>
public sealed record QuestExtra
{
    public IReadOnlyList<int> ProofIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> ForceDeaths { get; init; } = Array.Empty<string>();
    public int BotDestroyed { get; init; }
    public IReadOnlyList<string> ProtectedUnlockLog { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Letters { get; init; } = Array.Empty<string>();
    public IReadOnlyList<int> LetterCounts { get; init; } = new int[6];
    public IReadOnlyList<string> Wars { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<int, int> ReplayBlocks { get; init; } = new Dictionary<int, int>();
    public int CargoBuys { get; init; }
    public int ShipUpgrades { get; init; }
    public int CannonUpgrades { get; init; }
    public int StarveHolds { get; init; }
    public IReadOnlyList<string> UpgradeLog { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Tail { get; init; } = Array.Empty<string>();
    public IReadOnlyList<int> Vassals { get; init; } = Array.Empty<int>();

    // ── Phase 3.7 ──
    public IReadOnlyList<string> FocusLog { get; init; } = Array.Empty<string>();
    public int FocusFinal { get; init; } = -1;
    public int AutoSails { get; init; }
    public int Departures { get; init; }
    public int TackLegs { get; init; }
    public int FleeLocks { get; init; }
    public int ThreatWaits { get; init; }
    public int EmergencyDiversions { get; init; }
    public long LastDangerDay { get; init; } = -1;

    // ── Phase 3.8 ──
    public int SiegeStarts { get; init; }
    public int SiegeWins { get; init; }
    public int SiegeFails { get; init; }
    public int HuntStarts { get; init; }
    public int HuntWins { get; init; }
    public int HuntFails { get; init; }
    public int SeaDeclarations { get; init; }
    public int SiegeRetreats { get; init; }
    public int GunOrbitSteps { get; init; }
    public IReadOnlyList<string> CombatLog { get; init; } = Array.Empty<string>();
    public int ReserveClamps { get; init; }
    public int RescueActions { get; init; }
    public int ShipsSold { get; init; }
    public int AngryInvests { get; init; }
    public int InactiveRedirects { get; init; }
    public int AngryRedirects { get; init; }
    public int SupplyBailouts { get; init; }
    public int OpenSeaPullouts { get; init; }
    public int LoopBreaks { get; init; }

    // Phase 3.9
    public double MaxPower { get; init; }
    public long MaxPowerDay { get; init; }
    public double MaxPowerOld { get; init; }
    public int Refits { get; init; }
    public IReadOnlyList<string> RefitLog { get; init; } = Array.Empty<string>();
    public int WarFormVisits { get; init; }
    public IReadOnlyList<string> PowerCensus { get; init; } = Array.Empty<string>();
    public int LongLegHolds { get; init; }
    public int LeanRetries { get; init; }
    public int DeadlockEscapes { get; init; }
    public int RepairHops { get; init; }
    public int AutoSailAborts { get; init; }
    public int CollisionSteers { get; init; }
    public int SpotChecks { get; init; }
    public int SpotRejects { get; init; }
    public int BattlesWon { get; init; }
    public int BattlesLost { get; init; }
    public int BattlesRetreated { get; init; }

    // Phase 4.0
    public IReadOnlyDictionary<string, long> P40 { get; init; } = new Dictionary<string, long>();
    public IReadOnlyList<string> P40Log { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ProxyLog { get; init; } = Array.Empty<string>();
    public long MaxGold { get; init; }

    // Phase 4.1
    public IReadOnlyDictionary<string, long> P41 { get; init; } = new Dictionary<string, long>();
    public IReadOnlyList<string> EquipLog { get; init; } = Array.Empty<string>();
}

/// <summary>quest 指令：七位主角各開一局，用同一套 QuestPlayer（L2 雷達＋L3 HTN＋BasePlayer）推主線，產出 Markdown 報告。</summary>
public static class QuestRunner
{
    private static Dictionary<string, long> P40Counts(QuestPlayer qp, BotSession bs)
    {
        var d = new Dictionary<string, long>(bs.P40.Counts);
        var port = qp.Base.Port;
        d["proxy.formed"] = port.ProxyFormed;
        d["proxy.max"] = port.ProxyMaxActive;
        d["proxy.lost"] = port.ProxyLost;
        d["proxy.net"] = port.ProxyNetTotal;
        d["proxy.ships"] = port.ProxyShipsBought;
        d["sail.refit"] = port.SailRefits;
        for (int k = 0; k < 6; k++) d["letter." + k] = port.LetterCounts[k];
        return d;
    }

    private static Dictionary<string, long> P41Counts(QuestPlayer qp, BotSession bs)
    {
        var d = new Dictionary<string, long>(bs.P41.Counts);
        d["equip.total"] = qp.Base.Port.EquipsDone;
        d["proxy.recalled"] = qp.Base.Port.ProxyRecalled;
        return d;
    }

    public static List<QuestStats> Run(BotSession.GameData data, GameKnowledge k, IReadOnlyList<int> heroes, long days, int seed, int maxSteps, TimeSpan budget, Action<string> progress, string? recordPath = null, bool fastMode = false)
    {
        var results = new QuestStats?[heroes.Count];
        var players = new QuestPlayer?[heroes.Count];
        var threads = new List<(Thread T, int Index)>();
        for (int i = 0; i < heroes.Count; i++)
        {
            int idx = i, hero = heroes[i];
            var t = new Thread(() =>
            {
                try
                {
                    string? tape = recordPath == null ? null : heroes.Count == 1 ? recordPath
                        : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(recordPath))!, $"{Path.GetFileNameWithoutExtension(recordPath)}_hero{hero}{Path.GetExtension(recordPath)}");
                    results[idx] = RunOne(data, k, hero, days, seed, maxSteps, budget, p => players[idx] = p, tape, fastMode);
                    QuestStats s = results[idx]!;
                    progress($"主角 {hero}（{s.HeroName}）：{s.Result.StopReason}；{s.Result.Days} 天、{s.Result.Steps} 步、證 {s.ProofCount}/7、必經 {s.Must.Done}/{s.Must.Total}、{s.Result.Seconds:F0} 秒");
                }
                catch (Exception ex)
                {
                    progress($"主角 {hero} 執行緒例外：{ex}");
                }
            }, 256 * 1024 * 1024) { IsBackground = true, Name = $"quest{hero}" };
            t.Start();
            threads.Add((t, idx));
        }
        foreach (var (t, idx) in threads)
        {
            if (!t.Join(budget + TimeSpan.FromMinutes(3)))
            {
                QuestPlayer? p = players[idx];
                progress($"主角 {heroes[idx]} 看門狗逾時，最後在做：{p?.Base.Current}");
                p?.Base.Oracle.Report(Severity.P0, "無窮迴圈", $"整局預算＋3 分鐘後仍未結束，最後在做：{p?.Base.Current}");
            }
        }
        return results.Where(r => r != null).Select(r => r!).ToList();
    }

    private static QuestStats RunOne(BotSession.GameData data, GameKnowledge k, int hero, long days, int seed, int maxSteps, TimeSpan budget, Action<QuestPlayer> expose, string? tapePath = null, bool fastMode = false)
    {
        uint rngSeed = (uint)Math.Max(1, seed * 1000 + hero);
        BotSession bs = BotSession.StartHero(data, hero, rngSeed);
        bs.FastMode = fastMode;
        var qp = new QuestPlayer(k, bs, hero, 1729); // Fixed independently of the world seed.
        expose(qp);
        // Opt-in operator output; use already observed state/logs only, never steer this run.
        if (Environment.GetEnvironmentVariable("UW4BOT_LIVE") == "1")
        {
            var step = qp.Base.StepHook;
            int cursor = 0, lastHeld = -1, lastEvents = -1;
            long checkedDay = -1, changedDay = 0, reportedDay = -1;
            string leg = "", port = "";
            qp.Base.StepHook = () =>
            {
                string? stop = step?.Invoke();
                long day = bs.ElapsedDays;
                if (bs.Session.EventsEnabled && day != checkedDay)
                {
                    checkedDay = day;
                    int held = qp.Radar.Proofs.Count(id => (bs.World.Items[id].Flags & 4) != 0);
                    int events = qp.ClosureCompletions.Count;
                    bool advanced = held != lastHeld || events != lastEvents;
                    if (advanced) { lastHeld = held; lastEvents = events; changedDay = day; }
                    if (advanced || day - reportedDay >= 180)
                    {
                        reportedDay = day;
                        Console.WriteLine($"[即時] 主角 {hero} 第 {day} 天｜現持證 {held}/7、相關事件 {events}（上次變化 D{changedDay}）、現金 {bs.Gold}｜目標 {qp.CurrentGoal}");
                    }
                }
                for (; cursor < qp.Log.Count; cursor++)
                {
                    string line = qp.Log[cursor];
                    if (line.StartsWith("[出港]")) leg = line;
                    else if (line.StartsWith("[港]")) { leg = ""; port = ""; }
                    else if (line.StartsWith("[攻港]") && line.Contains("開始攻打")) port = line;
                    else if (line.StartsWith("[攻港]") && line.Contains("撤退："))
                        Console.WriteLine($"[即時查核] 主角 {hero}｜{leg}｜{port}｜{line}｜現持證 {lastHeld}/7，前次證或相關事件變化 D{changedDay}");
                }
                return stop;
            };
        }
        if (tapePath != null)
        {
            bs.Tape = ActionTape.Open(tapePath, bs, hero, rngSeed);
            bs.Tape.GoalProvider = () => qp.CurrentGoal;
        }
        RunResult r;
        try { r = qp.Base.Run(days, maxSteps, budget); }
        catch
        {
            bs.Tape?.Dispose();
            throw;
        }
        bs.Tape?.Close(bs, r.StopReason);
        string final;
        try { final = bs.Session.EventsEnabled ? qp.DumpFrontier() : "（局末已回到標題、Core 事件狀態已清空；以下是回標題前最後一次快照）" + Environment.NewLine + qp.LastFrontier; }
        catch (Exception ex) { final = $"（前緣傾印失敗：{ex.Message}）"; }
        World w = bs.World;
        var dead = qp.StartAliveForces.Except(qp.AliveForces()).Select(f => $"{data.Texts.ForceName(f)}#{f}").ToList();
        var unlocks = new List<string>();
        foreach ((int town, uint before) in qp.StartProtectedBits)
        {
            uint now = w.Towns[town].FacilityBitmask;
            uint opened = now & ~before;
            if (opened != 0)
                unlocks.Add($"{bs.TownName(town)}({town}) 開了 {string.Join("、", Enumerable.Range(0, 12).Where(b => (opened & (1u << b)) != 0).Select(b => Uw4.Core.Flow.GameSession.FacilityName(b)))}");
        }
        int regions = bs.VisitedTowns.Where(t => t < w.Towns.Length).Select(t => TownQueries.RegionOf(w, t)).Distinct().Count();
        IReadOnlyList<int> played = qp.PlayedHistory;
        var extra = new QuestExtra
        {
            ProofIds = qp.Radar.Proofs.ToList(),
            ForceDeaths = qp.ForceDeaths.ToList(),
            BotDestroyed = qp.BotDestroyed,
            ProtectedUnlockLog = qp.ProtectedUnlockLog.ToList(),
            Letters = qp.Base.Port.LetterLog.ToList(),
            LetterCounts = qp.Base.Port.LetterCounts.ToArray(),
            Wars = qp.WarsDeclared.ToList(),
            ReplayBlocks = new Dictionary<int, int>(qp.ReplayBlocks),
            CargoBuys = qp.Base.Port.QuestCargoBuys,
            ShipUpgrades = qp.Base.Port.ShipUpgrades,
            CannonUpgrades = qp.Base.Port.CannonUpgrades,
            StarveHolds = qp.Base.Port.StarveHolds,
            UpgradeLog = qp.Base.Port.UpgradeLog.ToList(),
            Tail = r.StopReason.Contains("標題") || r.StopReason.Contains("GameOver") || r.StopReason.Contains("卡") || r.StopReason.Contains("停止")
                ? qp.Log.Where(l => !l.StartsWith("[軌跡]", StringComparison.Ordinal)).TakeLast(25).ToList() : new List<string>(),
            Vassals = Enumerable.Range(0, Math.Min(24, w.Forces.Length)).Where(f => w.Forces[f].OverlordForceId == w.PlayerForceId && f != w.PlayerForceId).ToList(),
            FocusLog = qp.FocusLog.ToList(),
            FocusFinal = qp.Focus,
            AutoSails = qp.Base.Port.AutoSails,
            Departures = qp.Base.Port.Departures,
            TackLegs = qp.Base.Navigator.TackLegs,
            FleeLocks = qp.Base.Battle.FleeLocks,
            ThreatWaits = qp.Base.Port.ThreatWaits,
            EmergencyDiversions = qp.Base.Navigator.EmergencyDiversions,
            LastDangerDay = qp.Base.Battle.LastDangerDay,
            SiegeStarts = qp.CombatStats.SiegeStarts,
            SiegeWins = qp.CombatStats.SiegeWins,
            SiegeFails = qp.CombatStats.SiegeFails,
            HuntStarts = qp.CombatStats.HuntStarts,
            HuntWins = qp.CombatStats.HuntWins,
            HuntFails = qp.CombatStats.HuntFails,
            SeaDeclarations = qp.CombatStats.SeaDeclarations,
            SiegeRetreats = qp.Base.Battle.SiegeRetreats,
            GunOrbitSteps = qp.Base.Battle.GunOrbitSteps,
            CombatLog = qp.CombatStats.Log.Append("獵艦候選統計：" + (qp.HuntRejects.Count > 0 ? string.Join("、", qp.HuntRejects.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}×{kv.Value}")) : "（沒有呼叫）")).ToList(),
            ReserveClamps = qp.Base.Port.ReserveClamps,
            RescueActions = qp.Base.Port.RescueActions,
            ShipsSold = qp.Base.Port.ShipsSold,
            AngryInvests = qp.Base.Port.AngryInvests,
            InactiveRedirects = qp.Base.Navigator.InactiveRedirects,
            AngryRedirects = qp.Base.Navigator.AngryRedirects,
            SupplyBailouts = qp.Base.Navigator.SupplyBailouts,
            OpenSeaPullouts = qp.Base.Navigator.OpenSeaPullouts,
            LoopBreaks = qp.LoopBreaks,
            MaxPower = qp.MaxPower,
            MaxPowerDay = qp.MaxPowerDay,
            MaxPowerOld = qp.MaxPowerOld,
            Refits = qp.Base.Port.Refits,
            RefitLog = qp.Base.Port.RefitLog.ToList(),
            WarFormVisits = qp.Base.Port.WarFormVisits,
            PowerCensus = qp.PowerCensus.ToList(),
            LongLegHolds = qp.Base.Port.LongLegHolds,
            LeanRetries = qp.Base.Port.LeanRetries,
            DeadlockEscapes = qp.Base.Port.DeadlockEscapes,
            RepairHops = qp.Base.Planner.RepairHops,
            AutoSailAborts = qp.Base.Navigator.AutoSailAborts,
            CollisionSteers = qp.Base.Navigator.CollisionSteers + qp.Base.Battle.BattleCollisionSteers,
            SpotChecks = qp.SpotChecks,
            SpotRejects = qp.SpotRejects,
            BattlesWon = bs.BattlesWon,
            BattlesLost = bs.BattlesLost,
            BattlesRetreated = bs.BattlesRetreated,
            P40 = P40Counts(qp, bs),
            P41 = P41Counts(qp, bs),
            EquipLog = qp.Base.Port.EquipLog.ToList(),
            P40Log = bs.P40.Log.ToList(),
            ProxyLog = qp.Base.Port.ProxyLog.ToList(),
            MaxGold = bs.MaxGold,
        };
        return new QuestStats(
            hero, GameKnowledge.HeroName(hero), r, qp.EndingReached, qp.EndingDay,
            qp.ProofDays.Keys.ToList(), qp.ProofDays.Count, new SortedDictionary<int, long>(qp.ProofDays),
            qp.MustHistory(), qp.AllHistory(), new SortedDictionary<int, long>(qp.ClosureCompletions),
            Math.Max(bs.PlayedEventCount, qp.MaxPlayed), bs.StartGold, bs.Gold, bs.MaxGold, bs.ShipCount, bs.MaxShips,
            bs.VisitedTowns.Select(bs.TownName).ToList(), regions,
            bs.BattlesWon, bs.BattlesLost, bs.BattlesRetreated, bs.BattlesUnknown,
            qp.Base.Oracle.Findings.ToList(), dead, unlocks,
            new Dictionary<LeafKind, int>(qp.LeafChosen), qp.Base.Port.QuestStepsRun, qp.SeaSearches, qp.SeaSearchHits, qp.Base.Port.QuestInvested, bs.TradeMargin,
            qp.Frontiers.ToList(), final, qp.Diagnostics.ToList(), qp.Log.ToList(), played) { Extra = extra };
    }

    public static string Report(IReadOnlyList<QuestStats> stats, long days, int seed, int maxSteps, double minutes, double wallSeconds)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Phase 3.9 主線通關報告（Uw4.Bot quest）");
        sb.AppendLine();
        sb.AppendLine($"- 產生時間：{DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"- 參數：最多 {days} 天、種子 {seed}、每局最多 {maxSteps} 步／{minutes} 分鐘；七位主角平行，總耗時 {wallSeconds:F0} 秒");
        sb.AppendLine("- 引擎：QuestPlayer（L2 LiveEventRadar：事件依賴圖＋結局反向閉包＋經反射呼叫 Core 自己的 EventEngine.Check／EventConditions.Evaluate；L3 HTN：葉子子目標→目的地／港內步驟／海上探索）插在 BasePlayer 的目標最前面；七位主角同一套程式，不寫死劇本");
        sb.AppendLine();
        sb.AppendLine("## 總表");
        sb.AppendLine();
        sb.AppendLine("| 主角 | EndingRequested | 結束原因 | 天數 | 步數 | 霸者之證 | 必經事件 | 閉包事件 | 總播過事件 | 金 起→終（最高） | 船 終（最高） | 去過城鎮／大海域 | 海戰 勝/敗/撤/不明 | P0/P1 | P0-1 勢力滅亡 | P0-2 保護港解鎖 |");
        sb.AppendLine("|---|---|---|---:|---:|---|---|---|---:|---|---|---|---|---|---|---|");
        foreach (QuestStats s in stats)
        {
            int p0 = s.Findings.Count(f => f.Severity == Severity.P0), p1 = s.Findings.Count(f => f.Severity == Severity.P1);
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {(s.Ending ? $"**是**（第 {s.EndingDay} 天）" : "否")} | {s.Result.StopReason} | {s.Result.Days} | {s.Result.Steps} | {s.ProofCount}/7 | {s.Must.Done}/{s.Must.Total}（{Pct(s.Must)}） | {s.All.Done}/{s.All.Total}（{Pct(s.All)}） | {s.EventsPlayed} | {s.StartGold:N0} → {s.EndGold:N0}（{s.MaxGold:N0}） | {s.EndShips}（{s.MaxShips}） | {s.VisitedTowns.Count}／{s.Regions} | {s.BattlesWon}/{s.BattlesLost}/{s.BattlesRetreated}/{s.BattlesUnknown} | {p0}/{p1} | {(s.DeadForces.Count > 0 ? string.Join("、", s.DeadForces) : "—")} | {(s.ProtectedUnlocks.Count > 0 ? string.Join("；", s.ProtectedUnlocks) : "—")} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 主線行為統計");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 選定葉子（種類×次） | 港內主線步驟 | 海上探索 次／取得 | 主線投資金額 | 跑商毛利 | 冷卻診斷筆數 | 卡關前緣快照 |");
        sb.AppendLine("|---|---|---:|---|---:|---:|---:|---:|");
        foreach (QuestStats s in stats)
        {
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {(s.LeafChosen.Count > 0 ? string.Join("、", s.LeafChosen.OrderByDescending(x => x.Value).Select(x => $"{x.Key}×{x.Value}")) : "—")} | {s.QuestSteps} | {s.SeaSearches}／{s.SeaSearchHits} | {s.QuestInvested:N0} | {s.TradeMargin:N0} | {s.Diagnostics.Count} | {s.Frontiers.Count} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Phase 3.6 追加統計（宣戰／威壓、P0-1／P0-2 實戰、重複觸發防呆、艦隊升級、出港防餓死）");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 霸者之證編號 | 文書寄出（親善/協議/撕毀/停戰/宣戰/威壓） | 附庸 | 勢力滅亡（Bot 造成／全部） | 保護港新開設施 | 重複觸發擋下 | 主線買貨 | 換船／換砲 | 出港防餓死攔下 |");
        sb.AppendLine("|---|---|---|---|---|---:|---|---:|---|---:|");
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            string proofs = x.ProofIds.Count > 0 ? $"{x.ProofIds[0]}..{x.ProofIds[^1]}" : "—";
            string blocks = x.ReplayBlocks.Count > 0 ? string.Join("、", x.ReplayBlocks.Select(kv => $"E{kv.Key}×{kv.Value}")) : "—";
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {proofs} | {string.Join("/", x.LetterCounts)} | {(x.Vassals.Count > 0 ? string.Join("、", x.Vassals.Select(v => "#" + v)) : "—")} | {x.BotDestroyed}／{x.ForceDeaths.Count} | {x.ProtectedUnlockLog.Count} | {blocks} | {x.CargoBuys} | {x.ShipUpgrades}／{x.CannonUpgrades} | {x.StarveHolds} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Phase 3.7 追加統計（區域集中攻略、自動移動、逆風長腿搶風、撤退鎖定航向、港外避敵）");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 主攻海域切換次數（局末主攻） | 出港／自動移動 | 長腿搶風 | 緊急改道 | 撤退鎖定逃逸航向 | 港外強敵留港 | 最後一次被強敵逼退 | 海戰 GameOver |");
        sb.AppendLine("|---|---|---|---:|---:|---:|---:|---|---|");
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            int picks = x.FocusLog.Count(l => l.Contains("主攻海域 →"));
            bool naval = s.Result.StopReason.Contains("海戰");
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {picks}（{(x.FocusFinal >= 0 ? $"海域 {x.FocusFinal}" : "—")}） | {x.Departures}／{x.AutoSails} | {x.TackLegs} | {x.EmergencyDiversions} | {x.FleeLocks} | {x.ThreatWaits} | {(x.LastDangerDay >= 0 ? $"第 {x.LastDangerDay} 天" : "—")} | {(naval ? "**是**" : "否")} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Phase 3.8 追加統計（主動攻港／獵艦、經濟護欄、導航修正）");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 攻港 發起/開城/失敗（戰中撤退） | 獵艦 發起/勝/未勝（海上宣戰） | 砲擊繞射步數 | 經濟護欄縮減 | 破產自救（賣船） | 解怒軍事投資 | 未啟用港改道 | 怒氣港改道 | 水糧求生線 | 開闊海拉出 | 打轉硬冷卻 |");
        sb.AppendLine("|---|---|---|---:|---:|---|---:|---:|---:|---:|---:|---:|");
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {x.SiegeStarts}/{x.SiegeWins}/{x.SiegeFails}（{x.SiegeRetreats}） | {x.HuntStarts}/{x.HuntWins}/{x.HuntFails}（{x.SeaDeclarations}） | {x.GunOrbitSteps} | {x.ReserveClamps} | {x.RescueActions}（{x.ShipsSold}） | {x.AngryInvests} | {x.InactiveRedirects} | {x.AngryRedirects} | {x.SupplyBailouts} | {x.OpenSeaPullouts} | {x.LoopBreaks} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Phase 3.9 追加統計（戰力上限、戰艦改造、決戰形態、生存邊界）");
        sb.AppendLine();
        sb.AppendLine("戰力口徑：(耐久＋2×水手)×火力係數 √(砲彈威力÷7)（WarPower；括號內是 Phase 3.8 的舊口徑「耐久＋2×水手」）。");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 最高戰力（舊口徑）＠天 | 戰艦改造 | 決戰形態靠港 | 攻港 發起/開城 | 獵艦 發起/勝 | 海戰 勝/敗/撤 | 長航段 改道/先裁水手 | 死結突圍 | 修船中繼 | 自動移動提早取消 | 碰撞改向步數 | 射擊點驗證/不通過 |");
        sb.AppendLine("|---|---|---:|---:|---|---|---|---|---:|---:|---:|---:|---|");
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {x.MaxPower:F0}（{x.MaxPowerOld:F0}）＠{x.MaxPowerDay} | {x.Refits} | {x.WarFormVisits} | {x.SiegeStarts}/{x.SiegeWins} | {x.HuntStarts}/{x.HuntWins} | {x.BattlesWon}/{x.BattlesLost}/{x.BattlesRetreated} | {x.LongLegHolds}/{x.LeanRetries} | {x.DeadlockEscapes} | {x.RepairHops} | {x.AutoSailAborts} | {x.CollisionSteers} | {x.SpotChecks}/{x.SpotRejects} |");
        }
        sb.AppendLine();
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            if (x.RefitLog.Count == 0 && x.PowerCensus.Count == 0) continue;
            sb.AppendLine($"<details><summary>主角 {s.Hero} 戰艦改造（{x.RefitLog.Count} 筆）與戰力普查</summary>");
            sb.AppendLine();
            foreach (string l in x.RefitLog.Take(40)) sb.AppendLine("- 改造：" + l);
            foreach (string l in x.PowerCensus) sb.AppendLine("- 普查：" + l);
            sb.AppendLine();
            sb.AppendLine("</details>");
            sb.AppendLine();
        }
        sb.AppendLine("## Phase 4.0 追加統計（地方艦隊、戰艦配置、長航疲勞、戰略癱瘓）");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 地方艦隊 組成/最多同時/損失 | 地方艦隊月結淨額 | 最高金 | 最高戰力 | 追加帆/戰艦改造 | 長航住旅館 | 補給村 停靠/順路 | 海上治療 | 消耗戰宣戰 | 停戰擋下 | 威壓/親善寄出 | 換砲遠征 | 風箏步數 |");
        sb.AppendLine("|---|---|---:|---:|---:|---|---:|---|---:|---:|---:|---|---:|---:|");
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            long C(string k) => x.P40.TryGetValue(k, out long v) ? v : 0;
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {C("proxy.formed")}/{C("proxy.max")}/{C("proxy.lost")} | {C("proxy.net"):N0} | {x.MaxGold:N0} | {x.MaxPower:F0} | {C("sail.refit")}/{x.Refits} | {C("inn.longleg")} | {C("village.stop")}/{C("village.divert")} | {C("cure.used")} | {C("attrition.declare")} | {C("truce.blocked")} | {C("letter.5")}/{C("letter.0")} | {C("gunhunt.trips")} | {C("kite.steps")} |");
        }
        sb.AppendLine();
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            if (x.ProxyLog.Count == 0 && x.P40Log.Count == 0) continue;
            sb.AppendLine($"<details><summary>主角 {s.Hero} Phase 4.0 紀錄（地方艦隊 {x.ProxyLog.Count} 筆、其他 {x.P40Log.Count} 筆）</summary>");
            sb.AppendLine();
            foreach (string l in x.ProxyLog.Take(60)) sb.AppendLine("- 地方艦隊：" + l);
            foreach (string l in x.P40Log.Take(120)) sb.AppendLine("- " + l);
            sb.AppendLine();
            sb.AppendLine("</details>");
            sb.AppendLine();
        }
        sb.AppendLine("## Phase 4.1 追加統計（頂級戰艦、甲板裝備、地方艦隊保護、交戰上限、雷達與撤退修正）");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 局末戰力 | 頂級戰艦 局末/最多 | 4 砲台船 | 連射砲船 | 外交官說明力 局末/最高 | 甲板穿裝備 | 地方艦隊 局末現役 | 保留同伴略過/召回/召回專程 | 頂級船 買/汰換 | 停戰擋下(4.1) | 補給村延長 | 撤退沿用舵令步 |");
        sb.AppendLine("|---|---:|---|---:|---:|---|---:|---:|---|---|---:|---:|---:|");
        foreach (QuestStats s in stats)
        {
            QuestExtra x = s.Extra;
            long D(string k) => x.P41.TryGetValue(k, out long v) ? v : 0;
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {D("power.last")} | {D("topships.last")}/{D("topships.max")} | {D("guns4.last")} | {D("cannon5.last")} | {D("eloquence.last")}/{D("eloquence.max")} | {D("equip.total")} | {D("proxy.active.last")} | {D("proxy.keepskip")}/{D("proxy.recalled")}/{D("proxy.recalltrip")} | {D("fleet.topbuy")}/{D("fleet.topswap")} | {D("truce.blocked41")} | {D("village.extend")} | {D("flee.heldheading")} |");
        }
        sb.AppendLine();
        foreach (QuestStats s in stats)
        {
            if (s.Extra.EquipLog.Count == 0) continue;
            sb.AppendLine($"<details><summary>主角 {s.Hero} 甲板裝備紀錄（{s.Extra.EquipLog.Count} 筆）</summary>");
            sb.AppendLine();
            foreach (string l in s.Extra.EquipLog.Take(40)) sb.AppendLine("- " + l);
            sb.AppendLine();
            sb.AppendLine("</details>");
            sb.AppendLine();
        }
        foreach (QuestStats s in stats)
        {
            sb.AppendLine($"## 主角 {s.Hero} {s.HeroName}");
            sb.AppendLine();
            sb.AppendLine($"- 結束：{s.Result.StopReason}（第 {s.Result.Days} 天、{s.Result.Steps} 步、{s.Result.Seconds:F0} 秒）");
            sb.AppendLine($"- 霸者之證取得日：{(s.ProofDays.Count > 0 ? string.Join("、", s.ProofDays.Select(p => $"#{p.Key} 第 {p.Value} 天")) : "—")}");
            sb.AppendLine($"- 閉包事件完成時間線（事件＠天）：{(s.ClosureCompletions.Count > 0 ? string.Join("、", s.ClosureCompletions.OrderBy(x => x.Value).Select(x => $"E{x.Key}@{x.Value}")) : "—")}");
            sb.AppendLine($"- 播過的事件（依序前 80）：{string.Join(",", s.PlayedEvents.Take(80))}{(s.PlayedEvents.Count > 80 ? "…" : "")}");
            sb.AppendLine();
            QuestExtra ex = s.Extra;
            if (ex.Wars.Count + ex.Letters.Count + ex.ForceDeaths.Count + ex.ProtectedUnlockLog.Count + ex.UpgradeLog.Count > 0)
            {
                sb.AppendLine("### Phase 3.6 實戰紀錄");
                sb.AppendLine();
                foreach (string l in ex.ForceDeaths) sb.AppendLine($"- 勢力滅亡：{l}");
                foreach (string l in ex.ProtectedUnlockLog) sb.AppendLine($"- P0-2：{l}");
                foreach (string l in ex.Letters.Take(30)) sb.AppendLine($"- 文書：{l}");
                if (ex.Letters.Count > 30) sb.AppendLine($"- 文書：…共 {ex.Letters.Count} 封");
                foreach (string l in ex.UpgradeLog.Take(20)) sb.AppendLine($"- 艦隊：{l}");
                sb.AppendLine();
            }
            if (ex.CombatLog.Count > 0)
            {
                sb.AppendLine($"<details><summary>Phase 3.8 主動作戰紀錄（{ex.CombatLog.Count} 筆）</summary>");
                sb.AppendLine();
                foreach (string l in ex.CombatLog.Take(80)) sb.AppendLine($"- {Trim(l, 400)}");
                sb.AppendLine();
                sb.AppendLine("</details>");
                sb.AppendLine();
            }
            if (ex.FocusLog.Count > 0)
            {
                sb.AppendLine($"<details><summary>主攻海域紀錄（{ex.FocusLog.Count} 筆）</summary>");
                sb.AppendLine();
                foreach (string l in ex.FocusLog.Take(40)) sb.AppendLine($"- {Trim(l, 600)}");
                sb.AppendLine();
                sb.AppendLine("</details>");
                sb.AppendLine();
            }
            if (ex.Tail.Count > 0)
            {
                sb.AppendLine("<details><summary>局末最後 25 筆行動日誌（查回標題／卡住原因）</summary>");
                sb.AppendLine();
                sb.AppendLine("```");
                foreach (string l in ex.Tail) sb.AppendLine(Trim(l, 300));
                sb.AppendLine("```");
                sb.AppendLine();
                sb.AppendLine("</details>");
                sb.AppendLine();
            }
            sb.AppendLine("### 局末主線前緣");
            sb.AppendLine();
            sb.AppendLine(s.FinalFrontier);
            if (s.Frontiers.Count > 0)
            {
                sb.AppendLine("<details><summary>連續 180 天無進展時的前緣快照（" + s.Frontiers.Count + " 次）</summary>");
                sb.AppendLine();
                foreach (FrontierDump f in s.Frontiers.Take(4))
                {
                    sb.AppendLine($"**第 {f.Day} 天（第 {f.Step} 步）**");
                    sb.AppendLine();
                    sb.AppendLine(f.Text);
                }
                sb.AppendLine("</details>");
                sb.AppendLine();
            }
            sb.AppendLine("### 「去了沒觸發」診斷（前 25 筆）");
            sb.AppendLine();
            if (s.Diagnostics.Count == 0) sb.AppendLine("- 無。");
            foreach (string d in s.Diagnostics.Take(25)) sb.AppendLine($"- {Trim(d, 500)}");
            sb.AppendLine();
            sb.AppendLine("### 不變量發現");
            sb.AppendLine();
            if (s.Findings.Count == 0) sb.AppendLine("- 沒有發現。");
            foreach (var g in s.Findings.GroupBy(f => (f.Severity, f.Kind)).OrderBy(g => g.Key.Severity))
            {
                sb.AppendLine($"- **[{g.Key.Severity}] {g.Key.Kind}**（{g.Count()} 筆）");
                foreach (InvariantFinding f in g.Take(5)) sb.AppendLine($"  - 第 {f.Day} 天／第 {f.Step} 步：{Trim(f.Message, 500)}");
            }
            sb.AppendLine();
            var questLog = s.Log.Where(l => l.StartsWith("[主線", StringComparison.Ordinal)).ToList();
            sb.AppendLine($"<details><summary>主線日誌（共 {questLog.Count} 筆，前 60 與最後 40）</summary>");
            sb.AppendLine();
            sb.AppendLine("```");
            foreach (string l in questLog.Take(60)) sb.AppendLine(Trim(l, 300));
            if (questLog.Count > 100) sb.AppendLine("…");
            foreach (string l in questLog.Skip(Math.Max(60, questLog.Count - 40))) sb.AppendLine(Trim(l, 300));
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("</details>");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string Pct((int Done, int Total) x) => x.Total == 0 ? "—" : $"{100.0 * x.Done / x.Total:F0}%";

    private static string Trim(string s, int n) => (s.Length > n ? s[..n] + "…" : s).Replace("\r", "").Replace("\n", " ⏎ ");
}
