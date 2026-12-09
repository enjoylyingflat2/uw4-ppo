using Uw4.Bot.Harness;
using Uw4.Bot.Quest;

namespace Uw4.Bot.Audit;

/// <summary>
/// Core reflection bridge self-check.
/// Run after updating D:\UW4_PPO_core to latest origin/core-audit.
/// </summary>
public static class CoreBridgeSelfCheck
{
    public static void Run(string root)
    {
        var data = BotSession.GameData.Load(root);
        int checkedHeroes = 0;
        foreach (int hero in new[] { 0, 5 })
        {
            BotSession bs = BotSession.StartHero(data, hero, 101);
            var live = new LiveEventState(bs.Session);
            if (live.RecordCount <= 0)
                throw new InvalidOperationException($"Hero {hero}: LiveEventState.RecordCount={live.RecordCount}");
            if (live.Record(0) == null)
                throw new InvalidOperationException($"Hero {hero}: LiveEventState.Record(0) returned null");
            _ = live.EndingRequested;
            _ = live.Stopped;
            string h1 = ActionTape.StateHash(bs);
            if (h1.Length != 16)
                throw new InvalidOperationException($"Hero {hero}: unexpected hash length {h1.Length}");
            checkedHeroes++;
        }
        FairnessSmoke.Run(root);
        Console.WriteLine($"CoreBridgeSelfCheck OK: {checkedHeroes} heroes verified (LiveEventState reflection + FairnessSmoke).");
    }
}
