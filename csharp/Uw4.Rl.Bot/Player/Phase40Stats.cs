namespace Uw4.Bot.Player;

/// <summary>Phase 4.0 的實戰統計（報告用）：計數器與事件紀錄，掛在 BotSession 上讓導航、港內、主線、海戰共用。</summary>
public sealed class Phase40Stats
{
    private readonly Dictionary<string, long> _counts = new();

    public List<string> Log { get; } = new();

    public void Add(string key, long n = 1) => _counts[key] = _counts.GetValueOrDefault(key) + n;

    public void Max(string key, long v) => _counts[key] = Math.Max(_counts.GetValueOrDefault(key), v);

    public long this[string key]
    {
        get => _counts.GetValueOrDefault(key);
        set => _counts[key] = value;
    }

    public IReadOnlyDictionary<string, long> Counts => _counts;

    public void Note(string line)
    {
        if (Log.Count < 300) Log.Add(line);
    }
}
