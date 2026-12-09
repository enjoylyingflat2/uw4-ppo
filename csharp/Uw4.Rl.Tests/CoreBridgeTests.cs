using Uw4.Bot.Audit;

namespace Uw4.Rl.Tests;

public sealed class CoreBridgeTests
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

    [Fact]
    public void CoreBridgeAndFairnessSmokePass()
    {
        CoreBridgeSelfCheck.Run(ResolveCoreRoot());
    }
}
