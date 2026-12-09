using System.Text;
using Uw4.Bot.Graph;
using Uw4.Bot.Harness;

namespace Uw4.Bot.Player;

/// <summary>一位主角跑完的統計（報表一列）。</summary>
public sealed record HeroStats(
    int Hero,
    string HeroName,
    RunResult Result,
    uint StartGold,
    uint EndGold,
    uint MaxGold,
    int StartShips,
    int EndShips,
    int MaxShips,
    int VisitedTowns,
    int KnownTownsStart,
    int KnownTownsEnd,
    int Dockings,
    int EventsPlayed,
    int BattlesWon,
    int BattlesLost,
    int BattlesRetreated,
    int BattlesUnknown,
    long TradeIncome,
    long TradeExpense,
    long TradeMargin,
    int TradesSettled,
    int Departures,
    int AutoSails,
    int Contracts,
    int Investments,
    long InvestedGold,
    int EmergencyDiversions,
    int StuckReplans,
    int ShipsBought,
    int ShipsSold,
    int RecruitSessions,
    int InnStays,
    int Drinks,
    int DeckAssignments,
    int Rejected,
    int Escapes,
    double PixelsPerDay,
    IReadOnlyList<InvariantFinding> Findings,
    IReadOnlyList<string> ClosedSignInfo,
    IReadOnlyList<string> Log,
    IReadOnlyList<string> VisitedTownNames);

/// <summary>
/// survive 指令：七位主角各開一局（同一套 BasePlayer），平行跑到指定天數，產出 Markdown 報表。
/// 每局一條執行緒＋看門狗：Core 是同步的，一步卡在無窮迴圈就永遠不回來，看門狗逾時就記下最後在做什麼。
/// </summary>
public static class SurviveRunner
{
    public static List<HeroStats> Run(BotSession.GameData data, IReadOnlyList<int> heroes, long days, int seed, int maxSteps, TimeSpan perHeroBudget, Action<string> progress, string? recordPath = null)
    {
        var results = new HeroStats?[heroes.Count];
        var threads = new List<(Thread T, int Index, BasePlayer? Player)>();
        var players = new BasePlayer?[heroes.Count];
        for (int i = 0; i < heroes.Count; i++)
        {
            int idx = i, hero = heroes[i];
            var t = new Thread(() =>
            {
                try
                {
                    string? tape = recordPath == null ? null : heroes.Count == 1 ? recordPath
                        : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(recordPath))!, $"{Path.GetFileNameWithoutExtension(recordPath)}_hero{hero}{Path.GetExtension(recordPath)}");
                    results[idx] = RunOne(data, hero, days, seed, maxSteps, perHeroBudget, p => players[idx] = p, tape);
                    progress($"主角 {hero}（{GameKnowledge.HeroName(hero)}）：{results[idx]!.Result.StopReason}，{results[idx]!.Result.Days} 天、{results[idx]!.Result.Steps} 步、{results[idx]!.Result.Seconds:F0} 秒");
                }
                catch (Exception ex)
                {
                    progress($"主角 {hero} 執行緒例外：{ex}");
                }
            }, 256 * 1024 * 1024) { IsBackground = true, Name = $"hero{hero}" };
            t.Start();
            threads.Add((t, idx, null));
        }
        foreach (var (t, idx, _) in threads)
        {
            if (!t.Join(perHeroBudget + TimeSpan.FromMinutes(2)))
            {
                BasePlayer? p = players[idx];
                progress($"主角 {heroes[idx]} 看門狗逾時，最後在做：{p?.Current}");
                p?.Oracle.Report(Severity.P0, "無窮迴圈", $"整局預算＋2 分鐘後仍未結束，最後在做：{p?.Current}");
            }
        }
        return results.Where(r => r != null).Select(r => r!).ToList();
    }

    private static HeroStats RunOne(BotSession.GameData data, int hero, long days, int seed, int maxSteps, TimeSpan budget, Action<BasePlayer> expose, string? tapePath = null)
    {
        uint rngSeed = (uint)Math.Max(1, seed * 1000 + hero);
        BotSession bs = BotSession.StartHero(data, hero, rngSeed);
        var player = new BasePlayer(bs, hero, 1729); // Fixed independently of the world seed.
        expose(player);
        int knownStart = player.Planner.KnownCount;
        if (tapePath != null)
        {
            bs.Tape = ActionTape.Open(tapePath, bs, hero, rngSeed);
            bs.Tape.GoalProvider = () => player.Port.Plan?.Reason ?? "";
        }
        RunResult r;
        try { r = player.Run(days, maxSteps, budget); }
        catch
        {
            bs.Tape?.Dispose();
            throw;
        }
        bs.Tape?.Close(bs, r.StopReason);
        return new HeroStats(
            hero, GameKnowledge.HeroName(hero), r,
            bs.StartGold, bs.Gold, bs.MaxGold,
            bs.StartShips, bs.ShipCount, bs.MaxShips,
            bs.VisitedTowns.Count, knownStart, player.Planner.KnownCount, bs.Dockings,
            bs.PlayedEventCount,
            bs.BattlesWon, bs.BattlesLost, bs.BattlesRetreated, bs.BattlesUnknown,
            bs.TradeIncome, bs.TradeExpense, bs.TradeMargin, bs.TradesSettled,
            player.Port.Departures, player.Port.AutoSails, player.Port.Contracts, player.Port.Investments, player.Port.InvestedGold,
            player.Navigator.EmergencyDiversions, player.Navigator.StuckReplans,
            player.Port.ShipsBought, player.Port.ShipsSold, player.Port.RecruitSessions, player.Port.InnStays, player.Port.Drinks, player.Port.DeckAssignments,
            bs.Rejected, player.Ui.Escapes, player.Navigator.PixelsPerDay,
            player.Oracle.Findings.ToList(), player.Oracle.ClosedSignInfo.ToList(), player.Log.ToList(),
            bs.VisitedTowns.Select(bs.TownName).ToList());
    }

    public static string Report(IReadOnlyList<HeroStats> stats, long days, int seed, int maxSteps, double wallSeconds)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Phase 2 生存測試報告（Uw4.Bot survive）");
        sb.AppendLine();
        sb.AppendLine($"- 產生時間：{DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"- 參數：目標 {days} 天、種子 {seed}、每局最多 {maxSteps} 步；七位主角平行，總耗時 {wallSeconds:F0} 秒");
        sb.AppendLine("- 引擎：同一套 BasePlayer（UiDriver＋SeaNavigator＋PortManager＋TradePlanner＋NavalBattleController＋InvariantOracle），不寫死主角劇本");
        sb.AppendLine();
        sb.AppendLine("## 總表");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 結束原因 | 遊戲天數 | 步數 | 起始金 → 結束金（最高） | 船數 起→終（最高） | 去過城鎮 | 已知港 起→終 | 觸發事件 | 海戰 勝/敗/撤/不明 | 交易收入／支出／毛利 | 不變量發現（P0/P1） |");
        sb.AppendLine("|---|---|---:|---:|---|---|---:|---|---:|---|---|---|");
        foreach (HeroStats s in stats)
        {
            int p0 = s.Findings.Count(f => f.Severity == Severity.P0), p1 = s.Findings.Count(f => f.Severity == Severity.P1);
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {s.Result.StopReason} | {s.Result.Days} | {s.Result.Steps} | {s.StartGold:N0} → {s.EndGold:N0}（{s.MaxGold:N0}） | {s.StartShips}→{s.EndShips}（{s.MaxShips}） | {s.VisitedTowns} | {s.KnownTownsStart}→{s.KnownTownsEnd} | {s.EventsPlayed} | {s.BattlesWon}/{s.BattlesLost}/{s.BattlesRetreated}/{s.BattlesUnknown} | {s.TradeIncome:N0}／{s.TradeExpense:N0}／{s.TradeMargin:N0} | {p0}/{p1} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 行為統計");
        sb.AppendLine();
        sb.AppendLine("| 主角 | 出港（自動移動） | 靠港 | 成交 | 合約／投資（金額） | 買船／賣船 | 募兵 | 住宿 | 酒館喝酒 | 甲板補人 | 緊急返港 | 卡點脫困 | 估計航速(px/天) | Core 拒絕 | 逃生 | 耗時(秒) |");
        sb.AppendLine("|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (HeroStats s in stats)
        {
            sb.AppendLine($"| {s.Hero} {s.HeroName} | {s.Departures}（{s.AutoSails}） | {s.Dockings} | {s.TradesSettled} | {s.Contracts}／{s.Investments}（{s.InvestedGold:N0}） | {s.ShipsBought}／{s.ShipsSold} | {s.RecruitSessions} | {s.InnStays} | {s.Drinks} | {s.DeckAssignments} | {s.EmergencyDiversions} | {s.StuckReplans} | {s.PixelsPerDay:F0} | {s.Rejected} | {s.Escapes} | {s.Result.Seconds:F0} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 不變量發現");
        sb.AppendLine();
        foreach (HeroStats s in stats)
        {
            sb.AppendLine($"### 主角 {s.Hero} {s.HeroName}");
            sb.AppendLine();
            if (s.Findings.Count == 0) sb.AppendLine("- 沒有發現。");
            foreach (var g in s.Findings.GroupBy(f => (f.Severity, f.Kind)).OrderBy(g => g.Key.Severity))
            {
                sb.AppendLine($"- **[{g.Key.Severity}] {g.Key.Kind}**（{g.Count()} 筆）");
                foreach (InvariantFinding f in g.Take(8)) sb.AppendLine($"  - 第 {f.Day} 天／第 {f.Step} 步：{Trim(f.Message, 600)}");
                if (g.Count() > 8) sb.AppendLine($"  - …另有 {g.Count() - 8} 筆");
            }
            if (s.ClosedSignInfo.Count > 0) sb.AppendLine($"- （純資訊）關閉招牌後的事件但別處有開放候選港：{s.ClosedSignInfo.Count} 筆，例：{string.Join("；", s.ClosedSignInfo.Take(3))}");
            sb.AppendLine($"- 去過的城鎮：{string.Join("、", s.VisitedTownNames)}");
            sb.AppendLine();
        }
        sb.AppendLine("## 行動日誌摘錄（每位主角前 40 筆與最後 25 筆）");
        sb.AppendLine();
        foreach (HeroStats s in stats)
        {
            sb.AppendLine($"<details><summary>主角 {s.Hero} {s.HeroName}（共 {s.Log.Count} 筆）</summary>");
            sb.AppendLine();
            sb.AppendLine("```");
            foreach (string l in s.Log.Take(40)) sb.AppendLine(Trim(l, 300));
            if (s.Log.Count > 65) sb.AppendLine("…");
            foreach (string l in s.Log.Skip(Math.Max(40, s.Log.Count - 25))) sb.AppendLine(Trim(l, 300));
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("</details>");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string Trim(string s, int n) => (s.Length > n ? s[..n] + "…" : s).Replace("\r", "").Replace("\n", " ⏎ ");
}
