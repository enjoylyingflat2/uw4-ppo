namespace Uw4.Bot.Player;

/// <summary>
/// Phase 3.9 對照實驗開關（環境變數設成 1 就關掉該項；UW4BOT_P39OFF=1 全部關掉＝回到 Phase 3.8 行為）。
/// </summary>
public static class Phase39Flags
{
    private static bool On(string name) => Environment.GetEnvironmentVariable(name) == "1" || Environment.GetEnvironmentVariable("UW4BOT_P39OFF") == "1";

    /// <summary>UW4BOT_NOLONGLEG：長航段先裁精簡水手／改道。</summary>
    public static readonly bool NoLongLeg = On("UW4BOT_NOLONGLEG");

    /// <summary>UW4BOT_NOLEANRETRY：長航段先裁精簡水手。</summary>
    public static readonly bool NoLeanRetry = NoLongLeg || On("UW4BOT_NOLEANRETRY");

    /// <summary>
    /// 長航段改道：預設關閉，UW4BOT_DIVERT=1 才開。拉斐爾 16 種子消融：開啟時必經 183／證 4、關閉時 241／12——
    /// 它在「同航段折返過 1 次」或「估計 30 天以上、水糧不到九成」就改道並把目的港記失敗，會把繞好望角的航段封掉，
    /// 和 Phase 3.7「折返 2 次後堅持走完（CommitLeg）」互相衝突。
    /// </summary>
    public static readonly bool NoDivert = NoLongLeg || Environment.GetEnvironmentVariable("UW4BOT_DIVERT") != "1";

    /// <summary>UW4BOT_NOFATIGUE：海上疲勞看門狗。</summary>
    public static readonly bool NoFatigue = On("UW4BOT_NOFATIGUE");

    /// <summary>UW4BOT_NOWIND：選修船／賣船自救／突圍港時不看逆風係數。</summary>
    public static readonly bool NoWind = On("UW4BOT_NOWIND");

    /// <summary>UW4BOT_NOESCAPE：死結突圍。</summary>
    public static readonly bool NoEscape = On("UW4BOT_NOESCAPE");

    /// <summary>UW4BOT_NOAUTOABORT：自動移動提早取消。</summary>
    public static readonly bool NoAutoAbort = On("UW4BOT_NOAUTOABORT");

    /// <summary>UW4BOT_OLDREPAIR：修船目標改回 Phase 3.8（最近的造船廠，不看避開／到不到得了）。</summary>
    public static readonly bool OldRepair = On("UW4BOT_OLDREPAIR");

    /// <summary>UW4BOT_NOSPOTCHECK：攻港前的射擊點 A* 驗證與「附近要有造船廠」條件。</summary>
    public static readonly bool NoSpotCheck = On("UW4BOT_NOSPOTCHECK");

    /// <summary>UW4BOT_OLDANGRY：怒氣港規則改回 Phase 3.8（設施判斷不看怒氣、緊急也不靠、硬投解怒）。</summary>
    public static readonly bool OldAngry = On("UW4BOT_OLDANGRY");

    /// <summary>UW4BOT_OLDBOARD：衝敵旗艦接舷不要求我方旗艦水手 ≥ 100。</summary>
    public static readonly bool OldBoard = On("UW4BOT_OLDBOARD");

    /// <summary>UW4BOT_OLDHUNT：獵艦準備度回到「可航行 ≥ 12 天」、航程 ×0.3。</summary>
    public static readonly bool OldHunt = On("UW4BOT_OLDHUNT");

    public static readonly bool P39Off = Environment.GetEnvironmentVariable("UW4BOT_P39OFF") == "1";
}
