namespace Uw4.Bot.Player;

/// <summary>
/// Phase 4.3 對照實驗開關（環境變數設為 1 即關閉該項；UW4BOT_P43OFF=1 全部關閉＝回到 Phase 4.2 行為）。
/// 七主角 100% 共用，不寫死任何主角劇本；每一項皆可單獨消融驗證。
/// </summary>
public static class Phase43Flags
{
    public static readonly bool P43Off = Environment.GetEnvironmentVariable("UW4BOT_P43OFF") == "1";

    private static bool Off(string name) => P43Off || Environment.GetEnvironmentVariable(name) == "1";

    /// <summary>UW4BOT_NOFOCUS43：關閉主攻海域僅追蹤本區進度（FocusSig 修正）、45/240 天快速切換與 Boss 難度感知。</summary>
    public static readonly bool NoFocus43 = Off("UW4BOT_NOFOCUS43");

    /// <summary>UW4BOT_NOCOMMIT43：關閉 CountCommit 對齊 SafePath 航程、跨洋硬冷卻修正與補給村先於緊急改道（盧安達↔開普敦卡里比布中繼）。</summary>
    public static readonly bool NoCommit43 = Off("UW4BOT_NOCOMMIT43");

    /// <summary>UW4BOT_NOCOMBAT43：關閉連射砲主力艦隊交戰上限放寬、攻港造船廠放寬、統率裝備購置與換砲遠征提早啟動。</summary>
    public static readonly bool NoCombat43 = Off("UW4BOT_NOCOMBAT43");

    /// <summary>UW4BOT_NOPROTGATE43：關閉保護港主動發展門檻上調（金 ≥ 120 萬且地方艦隊 ≥ 2，或 6,200 天後 ≥ 60 萬，避免前中期分心）。</summary>
    public static readonly bool NoProtGate43 = Off("UW4BOT_NOPROTGATE43");
}
