using System.Text.RegularExpressions;
using Uw4.Bot.Graph;
using Uw4.Bot.Harness;
using Uw4.Bot.Player;
using Uw4.Bot.Quest;
using Uw4.Bot.Rl;
using Uw4.Data;

namespace Uw4.Rl.Tests;

public sealed class ExecutorTests
{
    private static string ResolveCoreRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            string candidate = Path.Combine(dir, "UW4_PPO_core");
            if (Directory.Exists(Path.Combine(candidate, "data")) && Directory.Exists(Path.Combine(candidate, "saves")))
                return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        return @"D:\UW4_PPO_core";
    }

    private static string ResolveBotSourceDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            string candidate = Path.Combine(dir, "csharp", "Uw4.Rl.Bot");
            if (Directory.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        return @"D:\UW4_PPO\csharp\Uw4.Rl.Bot";
    }

    [Fact]
    public void RedLineStaticScanPasses()
    {
        string botDir = ResolveBotSourceDir();
        string[] forbiddenCalls =
        {
            "ScriptWind",
            "StageDeckEventSeed",
            "StageSeaSearchSeed",
            "StageSeaSituation",
            "BeginRngStep",
            "EventsBehindClosedSigns",
            "AutoArrange",
        };
        var hits = new List<string>();
        foreach (string file in Directory.EnumerateFiles(botDir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(botDir, file).Replace('\\', '/');
            string content = File.ReadAllText(file);
            // Strip comments so doc comments explaining the rules do not false-positive.
            string stripped = Regex.Replace(content, @"//.*?$|/\*.*?\*/", "", RegexOptions.Multiline | RegexOptions.Singleline);

            foreach (string fn in forbiddenCalls)
            {
                if (Regex.IsMatch(stripped, $@"\b{fn}\s*\("))
                    hits.Add($"{rel}: forbidden call {fn}()");
            }
            if (rel.StartsWith("Player/", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith("Quest/", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith("Rl/", StringComparison.OrdinalIgnoreCase))
            {
                if (Regex.IsMatch(stripped, @"\bRngState\b"))
                    hits.Add($"{rel}: reads RngState in strategy/executor/rl");
            }
        }
        Assert.True(hits.Count == 0, "Red-line violations:\n" + string.Join("\n", hits));
    }

    [Fact]
    public void WoodinMerchantCargoRefitExpandsShip3AndReplaysCleanly()
    {
        string root = ResolveCoreRoot();
        var data = BotSession.GameData.Load(root);
        var knowledge = new GameKnowledge(data.DataDir, data.SavesDir);

        uint rngSeed = 101 * 1000 + 5;
        BotSession bs = BotSession.StartHero(data, 5, rngSeed);
        bs.FastMode = true;

        int initialCargo = bs.PlayerShips.Sum(s => s.RoomTypes.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE));
        Assert.Equal(10, initialCargo);

        string tapePath = Path.Combine(Path.GetTempPath(), $"uw4_rl_exec_test_{Guid.NewGuid():N}.json");
        try
        {
            bs.Tape = ActionTape.Open(tapePath, bs, 5, rngSeed);
            var qp = new QuestPlayer(knowledge, bs, 5, 1729);
            RunResult res = qp.Base.Run(maxDays: 90, maxSteps: 20000, budget: TimeSpan.FromMinutes(2));
            bs.Tape.Close(bs, res.StopReason);

            int afterCargo = bs.PlayerShips.Sum(s => s.RoomTypes.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE));
            Assert.True(qp.Base.Port.CargoRefits >= 1, $"Expected CargoRefits >= 1, got {qp.Base.Port.CargoRefits}");
            Assert.True(afterCargo >= 13, $"Expected Woodin fleet cargo >= 13 after Ship #3 free refit, got {afterCargo}");
            Assert.Equal(Uw4Constants.NO_PERSON, bs.World.DeckHeldPersonId);

            TapeReplay.Result rr = TapeReplay.Run(data, tapePath);
            Assert.Null(rr.FirstDiff);
            Assert.Equal(0, rr.ActionMismatches);
            Assert.Equal(rr.Hashes, rr.HashMatches);
        }
        finally
        {
            if (File.Exists(tapePath)) File.Delete(tapePath);
        }
    }

    [Fact]
    public void DeckModesProduceValidNonEmptyPlans()
    {
        string root = ResolveCoreRoot();
        var data = BotSession.GameData.Load(root);
        BotSession bs = BotSession.StartHero(data, 5, 5005);
        var bp = new BasePlayer(bs, 5, 1729);

        foreach (PortManager.DeckMode mode in Enum.GetValues<PortManager.DeckMode>())
        {
            var plan = bp.Port.ComputeOptimalDeck(mode);
            Assert.True(plan.Count >= 4, $"Mode {mode} assigned only {plan.Count} cabins");
            Assert.Contains(5, plan.Values); // Woodin hero #5 stays in Captain room
            // No duplicate person across slots
            Assert.Equal(plan.Values.Count, plan.Values.Distinct().Count());
        }
    }

    [Fact]
    public void MacroEnvRandomMaskedAndTeacherSmokePass()
    {
        string root = ResolveCoreRoot();
        var env = new RlMacroEnv(root, fastMode: true, maxDays: 200, maxSteps: 60000, wallBudget: TimeSpan.FromMinutes(2));

        // 1. 亂按合法遮罩動作 15 步不當機、遮罩永不為全空、觀測無 NaN/Inf
        var rng = new Random(42);
        var st = env.Reset(hero: 5, seed: 101);
        Assert.Equal(MacroSpace.ObsDim, st.Obs.Length);
        Assert.Equal(MacroSpace.ActionCount, st.ActionMask.Length);
        for (int i = 0; i < 15 && !env.IsDone; i++)
        {
            int[] legal = Enumerable.Range(0, st.ActionMask.Length).Where(a => st.ActionMask[a]).ToArray();
            Assert.True(legal.Length > 0, $"Empty action mask at macro step {i}");
            Assert.All(st.Obs, v => Assert.True(float.IsFinite(v), $"Non-finite obs value {v}"));
            int pick = legal[rng.Next(legal.Length)];
            st = env.StepMacro(pick);
        }

        // 2. 攻略劇本老師透過環境跑 200 天，可重播 0 偏差且確定性一致
        string tapePath = Path.Combine(Path.GetTempPath(), $"uw4_rl_macro_teacher_{Guid.NewGuid():N}.json");
        try
        {
            var teacher1 = new WoodinGuideTeacher(variantIndex: 0);
            var st1 = env.Reset(hero: 5, seed: 7, recordTapePath: tapePath);
            while (!env.IsDone) st1 = env.StepMacro(teacher1.ChooseAction(st1));

            var teacher2 = new WoodinGuideTeacher(variantIndex: 0);
            var st2 = env.Reset(hero: 5, seed: 7);
            while (!env.IsDone) st2 = env.StepMacro(teacher2.ChooseAction(st2));

            Assert.Equal(st1.Days, st2.Days);
            Assert.Equal(st1.Steps, st2.Steps);
            Assert.Equal(st1.Gold, st2.Gold);

            var data = BotSession.GameData.Load(root);
            TapeReplay.Result rr = TapeReplay.Run(data, tapePath);
            Assert.Null(rr.FirstDiff);
            Assert.Equal(0, rr.ActionMismatches);
            Assert.Equal(rr.Hashes, rr.HashMatches);
        }
        finally
        {
            if (File.Exists(tapePath)) File.Delete(tapePath);
        }
    }
}
