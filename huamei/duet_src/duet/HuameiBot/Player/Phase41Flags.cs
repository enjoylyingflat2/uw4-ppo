namespace Uw4.Bot.Player;

/// <summary>
/// Phase 4.1 對照實驗開關（環境變數設成 1 就關掉該項；UW4BOT_P41OFF=1 全部關掉＝回到 Phase 4.0 行為）。
/// 七主角共用、不寫死劇本；每一項都可以單獨關掉做消融。
/// </summary>
public static class Phase41Flags
{
    public static readonly bool P41Off = Environment.GetEnvironmentVariable("UW4BOT_P41OFF") == "1";

    private static bool Off(string name) => P41Off || Environment.GetEnvironmentVariable(name) == "1";

    // ── 支柱 1：頂級戰艦艦隊 ──

    /// <summary>UW4BOT_NOFLEET41：頂級戰艦汰換不解除價差／冷卻、僚艦不改零貨艙、不主動遠征軍港換艦（回到 4.0 的戰艦規則）。</summary>
    public static readonly bool NoFleet = Off("UW4BOT_NOFLEET41");

    /// <summary>UW4BOT_NORAPIDKITE：關閉 Phase 4.1b 連射砲 #5 升級解鎖、放風箏點殺敵旗艦與戰略戰力評估。</summary>
    public static readonly bool NoRapidKite = Off("UW4BOT_NORAPIDKITE");

    // ── 支柱 2：甲板裝備／外交官說明力 ──

    /// <summary>UW4BOT_NOEQUIP：不買、不穿說明力／會計／統率裝備，海上不用救命道具。</summary>
    public static readonly bool NoEquip = Off("UW4BOT_NOEQUIP");

    // ── 支柱 3：地方艦隊 ──

    /// <summary>UW4BOT_NOPROXY41：保留 4.0 的地方艦隊規則（最多 4 支、Core 2669 避險、不保護主線同伴）。</summary>
    public static readonly bool NoProxy41 = Off("UW4BOT_NOPROXY41");

    // ── 支柱 4：交戰上限／停戰紀律 ──

    /// <summary>UW4BOT_NOWARCAP：同時交戰上限維持 2～3 個、停戰照 4.0。</summary>
    public static readonly bool NoWarCap = Off("UW4BOT_NOWARCAP");

    // ── 支柱 5：雷達與導航 Bug ──

    /// <summary>UW4BOT_NORADARFIX：雷達不套設施守門事件、關閉公會照樣發 Unknown、海上探索量吸附點距離（4.0 行為）。</summary>
    public static readonly bool NoRadarFix = Off("UW4BOT_NORADARFIX");

    /// <summary>UW4BOT_NOFLEEFIX：海戰撤退鎖定航向照 4.0（每步強傳 Heading、近岸微調改寫鎖定）。</summary>
    public static readonly bool NoFleeFix = Off("UW4BOT_NOFLEEFIX");

    /// <summary>UW4BOT_NOSTARVEFIX：補給村繞路照 4.0（找不到就放棄）。</summary>
    public static readonly bool NoStarveFix = Off("UW4BOT_NOSTARVEFIX");

    // ── 支柱 6：終局 ──

    /// <summary>UW4BOT_NOENDGAME：7/7 證後不額外把結局事件提到最高優先。</summary>
    public static readonly bool NoEndgame = Off("UW4BOT_NOENDGAME");
}
