using Uw4.Core.Events;

namespace Uw4.Bot.Graph;

/// <summary>對一個事實的需求：事實、允許的值集合、對應的條件（觸發池字或 4.0 字；旗標集合／前置表時為 null）。</summary>
public sealed record FactNeed(FactKey Fact, IReadOnlyList<int> Allowed, ConditionInfo? Condition, string Text)
{
    /// <summary>布林事實必須的值（1／0）；不限制 null；不可能 -1。</summary>
    public int? RequiredBool
    {
        get
        {
            if (Condition != null) return ConditionDecoder.RequiredBool(Condition, Allowed);
            if (!Fact.IsBoolean) return null;
            bool has0 = Allowed.Contains(0), has1 = Allowed.Contains(1);
            return has0 && has1 ? null : has1 ? 1 : has0 ? 0 : -1;
        }
    }
}

/// <summary>需求的來源。</summary>
public enum RequirementSource
{
    /// <summary>觸發記錄的地點比對（種類、城鎮、設施…）。</summary>
    Place,

    /// <summary>前置表（必須已完成）。</summary>
    Prerequisite,

    /// <summary>禁止表（必須未完成）。</summary>
    Forbidden,

    Date,
    EncounterResult,
    TownSet,
    FlagSet,

    /// <summary>條件池 c0..c5 的一項。</summary>
    Pool,

    /// <summary>條件池 OR 子句。</summary>
    OrClause,

    /// <summary>腳本內走到某指令必經的分支決定（4.0／4.1）。</summary>
    ScriptGuard,
}

/// <summary>一條需求＝若干選項的 OR（只有一個選項時就是單純的 AND 項）。Alternatives 為空＝純描述（地點、日期）。</summary>
public sealed record Requirement(RequirementSource Source, string Text, IReadOnlyList<FactNeed> Alternatives)
{
    public bool IsDisjunction => Alternatives.Count > 1;
}

/// <summary>腳本裡的一條 5.0 效果。</summary>
public sealed record ScriptEffect(int Pc, EffectInfo Effect, bool ReachableInCore, bool ReachableInOriginal, IReadOnlyCollection<Decision> Guards);

/// <summary>腳本裡的一條條件判斷（4.0 或 4.1）。</summary>
public sealed record ScriptCondition(int Pc, string Code, ConditionInfo? Condition, int? RecordSeq, bool ReachableInCore);

/// <summary>腳本裡的一條特殊控制指令（6.1～6.6、帶改寫的 0.0）。</summary>
public sealed record ScriptControl(int Pc, string Code, int Arg, bool ReachableInCore, string Text);

/// <summary>
/// 事件依賴圖的節點：一筆觸發記錄（＝一個事件）＋它的腳本靜態摘要。
/// </summary>
public sealed class EventNode
{
    public required int Hero { get; init; }
    public required RawTrigger Trigger { get; init; }
    public int Seq => Trigger.Seq;
    public int EventNumber => Trigger.EventNumber;
    public required EventScript? Script { get; init; }

    /// <summary>Core 照跑的控制流（6.1 固定 1）。</summary>
    public required ScriptFlow? CoreFlow { get; init; }

    /// <summary>原版控制流（6.1 可能 0／1）。</summary>
    public required ScriptFlow? OriginalFlow { get; init; }

    /// <summary>觸發需求（全部要成立；每一條內部可能是 OR）。</summary>
    public required IReadOnlyList<Requirement> TriggerRequirements { get; init; }

    public required IReadOnlyList<ScriptEffect> Effects { get; init; }
    public required IReadOnlyList<ScriptCondition> Conditions { get; init; }
    public required IReadOnlyList<ScriptControl> Controls { get; init; }

    /// <summary>Core 的 EventCoverage 判定做不動的東西（空＝做得動）。</summary>
    public required IReadOnlyList<string> CoreBlockers { get; init; }

    /// <summary>地點的人話描述。</summary>
    public required string PlaceText { get; init; }

    /// <summary>腳本第一句台詞（截短，方便辨認）。</summary>
    public required string Label { get; init; }

    /// <summary>觸發記錄解得出來、腳本存在、Core 做得動：這個事件在 Core 裡會播。</summary>
    public bool PlayableInCore => Trigger.Problem == null && Script != null && CoreBlockers.Count == 0;

    public override string ToString() => $"E{EventNumber}";
}
