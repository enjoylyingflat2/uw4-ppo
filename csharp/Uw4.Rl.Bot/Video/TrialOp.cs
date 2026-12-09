using Uw4.Core.Flow;

namespace Uw4.Bot.Video;

/// <summary>試錄驅動器一次只提出的一筆操作種類。</summary>
public enum TrialOpKind
{
    /// <summary>送一個 PlayerAction（GameSession.Submit）。</summary>
    Submit,

    /// <summary>回答是／否（GameSession.AnswerYesNo）。</summary>
    YesNo,

    /// <summary>看完一般對話佇列的第一則（GameSession.DismissDialog；只改畫面對話、不動世界）。</summary>
    Dismiss,

    /// <summary>
    /// 海上一個畫面步：和 Godot 殼的 OceanLayer 同一條路——先試 GameSession.AdvanceOceanCamera()，
    /// 鏡頭有推進就算這一步（記成 c），沒有才送 Action（通常是 SailStep(1, 航向)）。
    /// </summary>
    SeaStep,

    /// <summary>劇本走完（休達成交後回到街上）。</summary>
    Done,
}

/// <summary>
/// 一筆語意操作＋給觀眾看的「AI 目標摘要」與「動作說明」（繁中）。
/// Phase 是片段標記（剪輯與速度表用）；Sea＝平穩航行步（Godot 可以依倍速一個畫格送好幾筆）。
/// </summary>
public sealed record TrialOp(TrialOpKind Kind, PlayerAction? Action, bool Yes, string Goal, string Doing, string Phase, bool Sea = false)
{
    public static TrialOp Done(string goal, string phase) => new(TrialOpKind.Done, null, false, goal, "劇本完成", phase);
}
