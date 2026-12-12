using Uw4.Bot.Graph;
using Uw4.Bot.Harness;
using Uw4.Bot.Quest;
using Uw4.Core.Events;

namespace Uw4.Bot.Audit;

internal static class FairnessSmoke
{
    public static void Run(string root)
    {
        var data = BotSession.GameData.Load(root);
        Require(LiveEventState.NominalHits(0u, 1) == 0, "zero threshold");
        Require(LiveEventState.NominalHits(500u, 1) == 500, "half threshold");
        Require(LiveEventState.NominalHits(500u, 2) == 1, "equality threshold");
        Require(LiveEventState.NominalHits(500u, 4) == 499, "greater threshold");
        Require(LiveEventState.NominalHits(999u, 4) == 0, "upper threshold");
        Require(LiveEventState.NominalHits(1000u, 1) == 1000, "threshold outside die");

        int checks = 0, randomRules = 0, facilityChecks = 0;
        foreach (int hero in new[] { 0, 5 })
        {
            BotSession a = BotSession.StartHero(data, hero, 17), b = BotSession.StartHero(data, hero, 987613);
            uint ar = a.World.RngState, br = b.World.RngState;
            Require(ar != br, "smoke seeds must differ");
            var aa = new LiveEventState(a.Session);
            var bb = new LiveEventState(b.Session);
            HeroEventData rules = data.Library.ForHero(hero)!;
            foreach (uint word in rules.Pool.Where(w => (w >> 28) == 0).Append(500u))
                Require(aa.Evaluate(word) == null && bb.Evaluate(word) == null, "random value leaked");
            foreach (RawTrigger t in CoreBridge.Records(rules))
            {
                if (t.Problem != null) continue;
                if (t.PoolTerms.Concat(t.OrClauses.SelectMany(x => x))
                    .Any(x => (rules.Pool[x.PoolIndex] >> 28) == 0)) randomRules++;
                for (int town = 0; town < Math.Min(97, a.World.Towns.Length); ++town)
                {
                    var key = new ScanKey(t.Group, t.Group is 0 or 8 ? t.TriggerParam : town,
                        t.Group == 7 ? t.FacilityCode : 0);
                    Require(aa.Check(t.Seq, key) == bb.Check(t.Seq, key),
                        $"seed changed observation hero={hero} record={t.Seq} town={town}");
                    checks++;
                }
            }
            for (int town = 0; town < Math.Min(97, a.World.Towns.Length); ++town)
            for (int f = 0; f <= 11; ++f)
            {
                Require(aa.EventsAtFacility(town, f).SequenceEqual(bb.EventsAtFacility(town, f)),
                    $"seed changed facility hero={hero} town={town} f={f}");
                facilityChecks++;
            }
            Require(a.World.RngState == ar && b.World.RngState == br, "observation advanced RNG");
        }
        Require(checks > 0 && randomRules > 0 && facilityChecks > 0, "missing coverage");
        Console.WriteLine($"No-oracle preflight smoke: {checks} trigger observations, {randomRules} stochastic records, {facilityChecks} facilities.");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
