namespace Uw4.Bot.Player;

/// <summary>
/// Phase 4.2 對照實驗開關（環境變數設為 1 即關閉該項；UW4BOT_P42OFF=1 全部關閉＝回到 Phase 4.1h 行為）。
/// 七主角 100% 共用，不寫死任何主角劇本；每一項皆可單獨消融驗證。
/// </summary>
public static class Phase42Flags
{
    public static readonly bool P42Off = Environment.GetEnvironmentVariable("UW4BOT_P42OFF") == "1";

    private static bool Off(string name) => P42Off || Environment.GetEnvironmentVariable(name) == "1";

    /// <summary>UW4BOT_NOSPAREFIX：關閉 SpareForces 死鎖修正（僅在真的能威壓時才保護目標，不再讓不可威壓的威壓葉子封鎖攻港與獵艦）。</summary>
    public static readonly bool NoSpareFix = Off("UW4BOT_NOSPAREFIX");

    /// <summary>UW4BOT_NORADAR42：關閉深度上限 14→40、未挖出霸者之證略過搶回事件、ProofTrees 以 ItemInfo 為主的雷達修正（麗璐／杏太郎脫困）。</summary>
    public static readonly bool NoRadar42 = Off("UW4BOT_NORADAR42");

    /// <summary>UW4BOT_NORAPID42：關閉 3/4 砲台連射砲 #5 加速成形、100 萬推武裝 7000 與地方艦隊階梯加速。</summary>
    public static readonly bool NoRapid42 = Off("UW4BOT_NORAPID42");

    /// <summary>UW4BOT_NOESCAPE42：關閉怒氣港碼頭阻擋解怒脫困、殘血堵港多日避敵、補給村單程防餓死與保護港發展優先。</summary>
    public static readonly bool NoEscape42 = Off("UW4BOT_NOESCAPE42");
}
