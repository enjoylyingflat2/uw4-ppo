using System;
using System.IO;
using Uw4.Bot.Harness;
using Uw4.Bot.Speedrun;
using Uw4.Bot.Video;
using Xunit;

namespace Uw4.Rl.Tests;

public sealed class SpeedrunGate1ATests
{
    private readonly ITestOutputHelper _out;
    public SpeedrunGate1ATests(ITestOutputHelper output) => _out = output;

    private static string FindCoreRoot()
    {
        foreach (string p in new[] { @"D:\UW4_PPO_core", Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "UW4_PPO_core")) })
            if (Directory.Exists(Path.Combine(p, "data"))) return p;
        throw new DirectoryNotFoundException("Cannot locate UW4_PPO_core");
    }

    [Fact]
    public void Gate1A_FromTitle_RecordsAndReplaysVideoTape_Equivalently()
    {
        string root = FindCoreRoot();
        var data = BotSession.GameData.Load(root);
        string tapePath = Path.Combine(Path.GetTempPath(), $"uw4_gate1a_test_{Guid.NewGuid():N}.jsonl");
        try
        {
            var cfg = new SpeedrunConfig(
                Hero: 5,
                Seed: 1,
                Gate: "1a",
                OpeningMode: "B",
                StripArmorOnCopy: true,
                FromTitle: true,
                RecordVideoPath: tapePath,
                MaxDays: 450,
                MaxSteps: 80000,
                Minutes: 2.0);
            var runner = new WoodinSpeedrunRunner(data, cfg);
            Gate1AResult res = runner.Run();
            _out.WriteLine($"Gate1A Seed 1 (FromTitle): ok={res.Gate1AOk} d={res.Days} ships5=d{res.Ships5Day} auto=d{res.AutoSailDay} e243=d{res.E243Day} #167=d{res.Item184Day} malacca=d{res.MalaccaDay} gold={res.Gold:N0} ships={res.Ships} cargo={res.CargoCap} evan={res.EvanActive} docks={res.Docks} stop={res.Stop}");

            Assert.True(res.Gate1AOk, $"Expected Gate 1A OK (E243 + #167 + Malacca), got ok={res.Gate1AOk} stop={res.Stop}");
            Assert.True(res.MalaccaDay > 0 && res.MalaccaDay <= 280, $"Expected Malacca <= 280d, got d{res.MalaccaDay}");
            Assert.True(res.Ships >= 5, $"Expected >=5 ships via custom copy, got {res.Ships}");
            Assert.True(res.CargoCap >= 20, $"Expected >=20 cargo slots, got {res.CargoCap}");
            Assert.True(res.EvanActive, "Evan (#66) proxy fleet must stay active");
            Assert.False(res.GameOver, "Must not GameOver in Gate 1A");
            Assert.False(res.ReturnedTitle, "Must not return to title in Gate 1A");
            Assert.True(File.Exists(tapePath), "VideoTape file must be created");

            // HeadlessVideo.Replay equivalence check (RuleSig + FlowSig)
            TapeFile tape = TapeFile.Load(tapePath);
            var (total, matched, first, endRule, endFlow) = HeadlessVideo.Replay(data, tape);
            _out.WriteLine($"VideoTape Replay: matched={matched}/{total}, firstDiff={first?.Detail ?? "NONE"}, endRule={endRule[..Math.Min(16, endRule.Length)]}");
            Assert.True(total > 0, "Tape must contain recorded ops");
            Assert.Null(first);
            Assert.Equal(total, matched);
        }
        finally
        {
            if (File.Exists(tapePath)) File.Delete(tapePath);
        }
    }

    [Fact]
    public void Gate1B_Seed31_CompletesSeaAndEastAsiaProofsAndRapidShips()
    {
        string root = FindCoreRoot();
        var data = BotSession.GameData.Load(root);
        var cfg = new SpeedrunConfig(
            Hero: 5,
            Seed: 31,
            Gate: "1b",
            OpeningMode: "B",
            StripArmorOnCopy: true,
            FromTitle: false,
            MaxDays: 1800,
            MaxSteps: 250000,
            Minutes: 2.0);
        var runner = new WoodinSpeedrunRunner(data, cfg);
        Gate1AResult res = runner.Run();
        _out.WriteLine($"Gate1B Seed 31: ok={res.Gate1BOk} d={res.Days} hz7k=d{res.HangzhouMil7kDay} r={res.RapidGunShips} s188=d{res.Saeki188Day} #197=d{res.Proof197Day} #196=d{res.Proof196Day} gold={res.Gold:N0} stop={res.Stop}");

        Assert.True(res.Gate1BOk, $"Expected Gate 1B OK, got stop={res.Stop}");
        Assert.True(res.Proof197Day > 0, "Expected East Asia proof #197");
        Assert.True(res.Proof196Day > 0, "Expected Southeast Asia proof #196");
        Assert.True(res.RapidGunShips >= 3, $"Expected >=3 rapid-fire ships, got {res.RapidGunShips}");
        Assert.True(res.EvanActive, "Evan (#66) proxy fleet must stay active");
        Assert.False(res.GameOver, "Must not GameOver in Gate 1B");
        Assert.False(res.ReturnedTitle, "Must not return to title in Gate 1B");
    }

    [Fact]
    public void Gate2_Seed14_CompletesIndiaTransitAfricaAndMedProofs()
    {
        string root = FindCoreRoot();
        var data = BotSession.GameData.Load(root);
        var cfg = new SpeedrunConfig(
            Hero: 5,
            Seed: 14,
            Gate: "2",
            OpeningMode: "B",
            StripArmorOnCopy: true,
            FromTitle: false,
            MaxDays: 3200,
            MaxSteps: 450000,
            Minutes: 4.0);
        var runner = new WoodinSpeedrunRunner(data, cfg);
        Gate1AResult res = runner.Run();
        _out.WriteLine($"Gate2 Seed 14: ok={res.Gate2Ok} d={res.Days} #197=d{res.Proof197Day} #196=d{res.Proof196Day} #184=d{res.India184Day} #194=d{res.Proof194Day} sher=d{res.Sher37Day} #193=d{res.Proof193Day} gold={res.Gold:N0} stop={res.Stop}");

        Assert.True(res.Gate2Ok, $"Expected Gate 2 OK, got stop={res.Stop}");
        Assert.True(res.Proof197Day > 0 && res.Proof196Day > 0, "Expected EA #197 + SEA #196");
        Assert.True(res.India184Day > 0 && res.E224Day > 0, "Expected India transit #184 + E224");
        Assert.True(res.Proof194Day > 0, "Expected Africa proof #194");
        Assert.True(res.Sher37Day > 0, "Expected Sher #37 recruited at Alexandria");
        Assert.True(res.Proof193Day > 0, "Expected Med proof #193");
        Assert.True(res.EvanActive, "Evan (#66) proxy fleet must stay active");
        Assert.False(res.GameOver, "Must not GameOver in Gate 2");
        Assert.False(res.ReturnedTitle, "Must not return to title in Gate 2");
    }

    [Fact]
    public void Gate3_Seed17_CompletesNorthSeaProofAndRapidFleet()
    {
        string root = FindCoreRoot();
        var data = BotSession.GameData.Load(root);
        var cfg = new SpeedrunConfig(
            Hero: 5,
            Seed: 17,
            Gate: "3",
            OpeningMode: "B",
            StripArmorOnCopy: true,
            FromTitle: false,
            MaxDays: 3600,
            MaxSteps: 550000,
            Minutes: 4.0);
        var runner = new WoodinSpeedrunRunner(data, cfg);
        Gate1AResult res = runner.Run();
        _out.WriteLine($"Gate3 Seed 17: ok={res.Gate3Ok} d={res.Days} #197=d{res.Proof197Day} #196=d{res.Proof196Day} #184=d{res.India184Day} #194=d{res.Proof194Day} #193=d{res.Proof193Day} #192=d{res.Proof192Day} rap={res.RapidGunShips}/{res.Ships} gold={res.Gold:N0} stop={res.Stop}");

        Assert.True(res.Gate3Ok, $"Expected Gate 3 OK, got stop={res.Stop}");
        Assert.True(res.Gate2Ok, "Expected Gate 2 prerequisites complete");
        Assert.True(res.Proof192Day > 0, "Expected North Sea proof #192");
        Assert.True(res.RapidGunShips >= 4, $"Expected >=4 rapid-fire gunships for New World, got {res.RapidGunShips}");
        Assert.True(res.EvanActive, "Evan (#66) proxy fleet must stay active");
        Assert.False(res.GameOver, "Must not GameOver in Gate 3");
        Assert.False(res.ReturnedTitle, "Must not return to title in Gate 3");
    }

    [Fact]
    public void Gate4_Seed11_CompletesAll7ProofsAndOfficialEnding()
    {
        string root = FindCoreRoot();
        var data = BotSession.GameData.Load(root);
        var cfg = new SpeedrunConfig(
            Hero: 5,
            Seed: 11,
            Gate: "4",
            OpeningMode: "B",
            StripArmorOnCopy: true,
            FromTitle: false,
            MaxDays: 8000,
            MaxSteps: 400_000,
            Minutes: 5.0);
        var runner = new WoodinSpeedrunRunner(data, cfg);
        Gate1AResult res = runner.Run();
        _out.WriteLine($"Gate4 Seed 11: ok={res.Gate4Ok} d={res.Days} #197=d{res.Proof197Day} #196=d{res.Proof196Day} #194=d{res.Proof194Day} #193=d{res.Proof193Day} #192=d{res.Proof192Day} #198=d{res.Proof198Day} #195=d{res.Proof195Day} ending={res.Ending} gold={res.Gold:N0} stop={res.Stop}");

        Assert.True(res.Gate4Ok, $"Expected Gate 4 OK, got stop={res.Stop}");
        Assert.True(res.Ending, "Expected official ending E114");
        Assert.True(res.Proof198Day > 0, "Expected New World proof #198");
        Assert.True(res.Proof195Day > 0, "Expected India proof #195");
        Assert.True(res.Days <= 4650, $"Expected fast clear <= 4650d, got {res.Days}");
        Assert.False(res.GameOver, "Must not GameOver in Gate 4");
        Assert.False(res.ReturnedTitle, "Must not return to title in Gate 4");
    }
}
