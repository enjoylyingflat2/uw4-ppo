using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_DECISION_LOG=&lt;path.tsv&gt;: one TSV row per choice point of the speedrun bot (off by default; nothing else changes).
/// new=1 rows are strategic decisions, new=0 rows repeat the previous plan (same port plan in the same visit, same departure
/// rule); exec counts the execution actions under the row (port orders, battle steps). Classes: ROUTE, PORT, WAR, BATTLE.
/// Notes: docs/claude_line/Y_決策紀錄.md.
/// </summary>
internal sealed class DecisionLog
{
    public static readonly string[] Classes = { "ROUTE", "PORT", "WAR", "BATTLE" };
    private readonly StreamWriter _w;
    private readonly SortedDictionary<int, Dictionary<string, (int Dec, int Exec)>> _count = new();

    private DecisionLog(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _w = new StreamWriter(path, false, new UTF8Encoding(false));
        _w.WriteLine("day\tphase\tregion\tclass\tnew\trule\tchosen\talts\texec\tgold\tships\trapid\tminhull\tsupply\ttown");
    }

    public static DecisionLog? Open()
    {
        string p = Environment.GetEnvironmentVariable("UW4SR_DECISION_LOG") ?? "";
        return p == "" ? null : new DecisionLog(p);
    }

    private static string Clean(string s, int max)
    {
        s = (s ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();
        return s.Length == 0 ? "-" : s.Length > max ? s[..max] : s;
    }

    private void Count(int phase, string cls, int dec, int exec)
    {
        if (!_count.TryGetValue(phase, out var byCls)) _count[phase] = byCls = new();
        var c = byCls.GetValueOrDefault(cls);
        byCls[cls] = (c.Dec + dec, c.Exec + exec);
    }

    /// <summary>One row; state = gold, ships, rapid, minhull%, supply days, town (already tab-joined).</summary>
    public void Row(long day, int phase, int region, string cls, bool isNew, string rule, string chosen, string alts, int exec, string state)
    {
        Count(phase, cls, isNew ? 1 : 0, exec);
        _w.WriteLine($"{day}\tP{phase}\t{region}\t{cls}\t{(isNew ? 1 : 0)}\t{Clean(rule, 200)}\t{Clean(chosen, 300)}\t{Clean(alts, 400)}\t{exec}\t{state}");
    }

    /// <summary>Execution actions with no row of their own (e.g. a war declaration confirmed while a hunt runs).</summary>
    public void Exec(int phase, string cls, int n = 1) => Count(phase, cls, 0, n);

    /// <summary>DECISION_SUMMARY JSON: per phase, per class [decisions, execution actions], plus totals.</summary>
    public string Close()
    {
        _w.Dispose();
        var sb = new StringBuilder("{");
        var tot = Classes.ToDictionary(c => c, _ => (Dec: 0, Exec: 0));
        foreach (var (phase, byCls) in _count)
        {
            sb.Append($"\"P{phase}\":{{");
            sb.Append(string.Join(",", Classes.Select(c =>
            {
                var v = byCls.GetValueOrDefault(c);
                tot[c] = (tot[c].Dec + v.Dec, tot[c].Exec + v.Exec);
                return $"\"{c}\":[{v.Dec},{v.Exec}]";
            })));
            sb.Append("},");
        }
        sb.Append("\"total\":{").Append(string.Join(",", Classes.Select(c => $"\"{c}\":[{tot[c].Dec},{tot[c].Exec}]"))).Append("}}");
        return sb.ToString();
    }
}
