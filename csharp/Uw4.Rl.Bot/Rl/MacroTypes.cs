using System.Text.Json.Serialization;

namespace Uw4.Bot.Rl;

/// <summary>
/// 平坦離散宏動作空間（Discrete(16)）：上層策略（攻略劇本老師或 MaskablePPO）決定「打哪區／何時跑商／何時組地方艦隊／何時衝帆速／何時收關鍵同伴／何時改戰艦攻港」，
/// 底層執行器（BasePlayer＋PortManager＋QuestPlayer 葉子執行器）負責「怎麼做到」。
/// </summary>
public enum MacroAction
{
    FocusRegion0 = 0, // 北海
    FocusRegion1 = 1, // 地中海
    FocusRegion2 = 2, // 非洲
    FocusRegion3 = 3, // 印度洋
    FocusRegion4 = 4, // 東南亞
    FocusRegion5 = 5, // 東亞
    FocusRegion6 = 6, // 新大陸
    TradeMerchant = 7,          // 純商船跑商滾資金（DeckMode.Trade + MerchantCargo）
    UpgradeWarFleet = 8,        // 換大船／改戰艦／裝砲甲（DeckMode.Battle + RefitIntent.War）
    FullInvestFocusRegion = 9,  // 在當前主攻大海域單趟買滿 100% 佔有率（含交戰份額）
    AttackFocusForce = 10,      // 對當前主攻大海域阻擋勢力發起攻港開城＋買滿＋清艦
    RushEndingPort = 11,        // 集齊 7/7 霸證後直奔結局港（DeckMode.Sail，先觸發 E113 再直衝巴斯拉 E114）
    RegionAccelerator = 12,     // 區域加速器（納哥普爾破產合約 #76+#39→#42、索法拉預購 #166）
    FormProxyFleet = 13,        // 主動前往和平造船港組成地方艦隊（滾雪球被動金流＋勢力值）
    FastSailSprint = 14,        // 極速航海模式（DeckMode.Sail＋全艦補滿追加帆，拉升大洋航速並直衝目標）
    RecruitKeyCompanion = 15,   // 順路直取關鍵速通同伴（吉阿丁 #81 查理 #21 省里斯本 390 天繞路；亞力山卓 #25 謝爾 #37）
}

public static class MacroSpace
{
    public const int ActionCount = 16;
    public const int ObsDim = 72;
}

/// <summary>單次宏動作回傳結果（供本機老師、測試與 Python Gymnasium Bridge 共用）。</summary>
public sealed record MacroStepResult(
    [property: JsonPropertyName("obs")] float[] Obs,
    [property: JsonPropertyName("reward")] float Reward,
    [property: JsonPropertyName("terminated")] bool Terminated,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("action_mask")] bool[] ActionMask,
    [property: JsonPropertyName("days")] long Days,
    [property: JsonPropertyName("steps")] int Steps,
    [property: JsonPropertyName("gold")] long Gold,
    [property: JsonPropertyName("certs")] int Certs,
    [property: JsonPropertyName("ending_reached")] bool EndingReached,
    [property: JsonPropertyName("stop_reason")] string StopReason,
    [property: JsonPropertyName("town_id")] int TownId,
    [property: JsonPropertyName("focus_region")] int FocusRegion);
