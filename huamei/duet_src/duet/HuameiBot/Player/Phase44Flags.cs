namespace Uw4.Bot.Player;

/// <summary>
/// Phase 4.4 對照實驗開關（環境變數設為 1 即關閉該項；UW4BOT_P44OFF=1 全部關閉＝回到 Phase 4.3 行為）。
/// 七主角 100% 共用，不寫死任何主角劇本；每一項皆可單獨消融驗證。
/// </summary>
public static class Phase44Flags
{
    public static readonly bool P44Off = Environment.GetEnvironmentVariable("UW4BOT_P44OFF") == "1";

    private static bool Off(string name) => P44Off || Environment.GetEnvironmentVariable(name) == "1";

    /// <summary>UW4BOT_NORUSH44：關閉 7/7 霸者之證集齊後的真正終局直奔（停用換砲遠征／支線／港內非必要作業、禁止對結局鏈冷卻）。</summary>
    public static readonly bool NoRush44 = Off("UW4BOT_NORUSH44");

    /// <summary>UW4BOT_NOVILLAGE44：關閉主線補給村目的地防誤折返（比最近城鎮更近且水糧足夠時續航進村免費補滿，放寬多段村莊接力時限）。</summary>
    public static readonly bool NoVillage44 = Off("UW4BOT_NOVILLAGE44");

    /// <summary>UW4BOT_NOTRUCE44：關閉「0 地方艦隊困境」下的 KeepWar 停戰鬆綁（避免擋停戰連撤 500～720 次且無法組地方艦隊）。</summary>
    public static readonly bool NoTruce44 = Off("UW4BOT_NOTRUCE44");
}
