namespace Uw4.Bot.Player;

/// <summary>
/// Numeric tunables for black-box parameter search (cloud experiments). Each value reads env var UW4T_&lt;NAME&gt;;
/// when unset it returns the hard-coded default, so behaviour is identical to the champion build.
/// </summary>
public static class Tun
{
    private static readonly Dictionary<string, long> Cache = new();

    public static long L(string name, long def)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out long v)) return v;
            string? s = Environment.GetEnvironmentVariable("UW4T_" + name);
            v = long.TryParse(s, out long p) ? p : def;
            Cache[name] = v;
            return v;
        }
    }

    public static int I(string name, int def) => (int)L(name, def);
}
