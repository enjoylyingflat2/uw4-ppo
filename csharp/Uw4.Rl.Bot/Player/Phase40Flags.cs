namespace Uw4.Bot.Player;

/// <summary>
/// Phase 4.0 對照實驗開關（環境變數設成 1 就關掉該項；UW4BOT_P40OFF=1 全部關掉＝回到 Phase 3.9 行為）。
/// 七主角共用、不寫死劇本；每一項都可以單獨關掉做消融。
/// </summary>
public static class Phase40Flags
{
    public static readonly bool P40Off = Environment.GetEnvironmentVariable("UW4BOT_P40OFF") == "1";

    private static bool Off(string name) => P40Off || Environment.GetEnvironmentVariable(name) == "1";

    // ── 突破點 1：地方艦隊 ──

    /// <summary>UW4BOT_NOPROXY：不組成地方艦隊（海域委任自動跑商）。</summary>
    public static readonly bool NoProxy = Off("UW4BOT_NOPROXY");

    /// <summary>地方艦隊最多幾支（UW4BOT_PROXYMAX，預設 4；Core 上限 6）。</summary>
    public static readonly int ProxyMax = int.TryParse(Environment.GetEnvironmentVariable("UW4BOT_PROXYMAX"), out int pm) ? Math.Clamp(pm, 0, 6) : Phase41Flags.NoProxy41 ? 4 : 6; // Phase 4.1：預設 6 支（Core 上限）

    // ── 突破點 2：戰力上限 ──

    /// <summary>UW4BOT_NOWARREFIT：戰艦改造配置（4 砲台、貨艙降到 1～2、續航門檻 18 天、追加帆）改回 Phase 3.9 的「砲台鎖死」配置。</summary>
    public static readonly bool NoWarRefit = Off("UW4BOT_NOWARREFIT");

    /// <summary>UW4BOT_NOSAIL：不做「追加帆」改造（頂帆、三角帆、船首／船尾帆）。</summary>
    public static readonly bool NoSail = Off("UW4BOT_NOSAIL");

    /// <summary>決戰形態（募滿戰鬥水手）至少保留的續航天數：Phase 3.9 是 9 天，Phase 4.0 改 14 天（v3 實測：戰艦配置＋決戰形態 600 多名水手，撤退後斷糧 3 局）。</summary>
    public static int WarFormDays => P40Off ? 9 : 14;

    /// <summary>UW4BOT_NOTOPSHIP：頂級大型船（戰列艦、大型西班牙方帆、北海大船、鐵甲船）的汰換倍數門檻不放寬（維持 1.8 倍）。</summary>
    public static readonly bool NoTopShip = Off("UW4BOT_NOTOPSHIP");

    /// <summary>UW4BOT_NOGUNHUNT：不主動去高武裝港（≥5000／≥7000）換重加農／連射砲。</summary>
    public static readonly bool NoGunHunt = Off("UW4BOT_NOGUNHUNT");

    /// <summary>
    /// UW4BOT_NOESCORTFIGHT：敵方各艦隊的旗艦都沉了／被俘時照舊撤退（Core NavalBattleRules.CheckBoundary 只看各參戰艦隊旗艦 MobileShips[p*5] 越界，
    /// 敵旗艦不在了撤多遠都不會結束海戰——v5 拉斐爾種子 4 逃到地圖北緣 5,600 步、全員餓死）。
    /// </summary>
    public static readonly bool NoEscortFight = Off("UW4BOT_NOESCORTFIGHT");

    /// <summary>UW4BOT_NOKITE：海戰不用射程優勢（連射砲 98）風箏。</summary>
    public static readonly bool NoKite = Off("UW4BOT_NOKITE");

    // ── 突破點 3：經濟／甲板 ──

    /// <summary>UW4BOT_NOTREND：跑商不加權流行品、不用主計長雙倍買。</summary>
    public static readonly bool NoTrend = Off("UW4BOT_NOTREND");

    /// <summary>UW4BOT_NODECK：甲板不裝備、不讓能力更高的同伴取代、維持 Phase 3.9 艙室順序。</summary>
    public static readonly bool NoDeck = Off("UW4BOT_NODECK");

    // ── 突破點 4：長航疲勞 ──

    /// <summary>UW4BOT_NOINN：長航段（&gt; 12 天）出港前不強制住旅館清疲勞。</summary>
    public static readonly bool NoInn = Off("UW4BOT_NOINN");

    /// <summary>UW4BOT_NOVILLAGE：長航段／疲勞高時不順路停靠補給村。</summary>
    public static readonly bool NoVillage = Off("UW4BOT_NOVILLAGE");

    /// <summary>UW4BOT_NOCURE：海上異常狀態不用道具解除。</summary>
    public static readonly bool NoCure = Off("UW4BOT_NOCURE");

    // ── 突破點 5：戰略癱瘓 ──

    /// <summary>UW4BOT_NOLONGCOMMIT：長程主線（繞非洲送禮、遠洋事件）的打轉判定改回直線距離、追太久固定 150 天。</summary>
    public static readonly bool NoLongCommit = Off("UW4BOT_NOLONGCOMMIT");

    /// <summary>UW4BOT_NOFORCEFIX：宣戰對象／停戰對象改回讀不可信的 Fleet.ForceId。</summary>
    public static readonly bool NoForceFix = Off("UW4BOT_NOFORCEFIX");

    /// <summary>UW4BOT_NOATTRITION：不做漸進消耗戰（戰力夠就先宣戰、獵艦、攻港，不要求一次買斷）。</summary>
    public static readonly bool NoAttrition = Off("UW4BOT_NOATTRITION");

    /// <summary>UW4BOT_NOTRUCEGUARD：刻意宣戰的對象在戰力仍夠時也照舊送停戰。</summary>
    public static readonly bool NoTruceGuard = Off("UW4BOT_NOTRUCEGUARD");

    /// <summary>UW4BOT_NOSUBJ：雷達不把「X 有宗主」數值條件轉成威壓葉子。</summary>
    public static readonly bool NoSubjugate = Off("UW4BOT_NOSUBJ");
}
