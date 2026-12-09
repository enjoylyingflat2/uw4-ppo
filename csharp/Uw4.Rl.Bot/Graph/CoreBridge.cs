using System.Collections;
using System.Reflection;
using Uw4.Core.Events;

namespace Uw4.Bot.Graph;

/// <summary>
/// 一筆觸發記錄（Core 的 EventTriggerRecord＋TriggerSpec 原樣搬出來的唯讀副本）。
/// Seq＝記錄全域序號（前置表、禁止表、4.1 用的編號），EventNumber＝資料表原本的事件編號（＝Seq＋1）。
/// </summary>
public sealed record RawTrigger(
    int Seq,
    int EventNumber,
    int Group,
    int IndexInGroup,
    int TriggerParam,
    int SubCondType,
    int FacilityCode,
    int DateMode,
    uint DateWord,
    uint? ResultWord,
    uint[]? TownSet,
    IReadOnlyList<(int Bit, uint Word)> FlagSets,
    IReadOnlyList<int> Required,
    IReadOnlyList<int> Forbidden,
    IReadOnlyList<(int Group, int PoolIndex)> PoolTerms,
    IReadOnlyList<IReadOnlyList<(int Group, int PoolIndex)>> OrClauses,
    bool LockAfterRun,
    bool EdgeMarkAfterRun,
    string? Problem);

/// <summary>
/// 讀 Uw4.Core 內部（internal）資料的唯一入口。Core 的 InternalsVisibleTo 只開給測試，而本專案不得修改 Core，
/// 所以用反射取「同一份」已解碼的觸發記錄（TriggerSpec.Decode 的結果），不自己重寫解碼器：
/// 這樣 Core 的解碼一改，這裡的圖就跟著改，語意永遠同步。找不到成員就直接丟例外（不靜默退回猜測）。
/// </summary>
public static class CoreBridge
{
    private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>某劇本全部觸發記錄（依資料表順序；索引＝記錄全域序號）。</summary>
    public static IReadOnlyList<RawTrigger> Records(HeroEventData hero)
    {
        object records = Prop(hero, "Records");
        var list = new List<RawTrigger>();
        int seq = 0;
        foreach (object rec in (IEnumerable)records)
        {
            object spec = Prop(rec, "Spec");
            var orClauses = new List<IReadOnlyList<(int, int)>>();
            foreach (object clause in (IEnumerable)Prop(spec, "OrClauses"))
            {
                orClauses.Add(((IReadOnlyList<(int, int)>)Prop(clause, "Terms")).ToList());
            }
            list.Add(new RawTrigger(
                seq++,
                (int)Prop(rec, "EventNumber"),
                (int)Prop(rec, "Group"),
                (int)Prop(rec, "IndexInGroup"),
                (int)Prop(spec, "TriggerParam"),
                (int)Prop(spec, "SubCondType"),
                (int)Prop(spec, "FacilityCode"),
                (int)Prop(spec, "DateMode"),
                (uint)Prop(spec, "DateWord"),
                (uint?)PropOrNull(spec, "ResultWord"),
                (uint[]?)PropOrNull(spec, "TownSet"),
                ((IReadOnlyList<(int, uint)>)Prop(spec, "FlagSets")).ToList(),
                ((IReadOnlyList<int>)Prop(spec, "Required")).ToList(),
                ((IReadOnlyList<int>)Prop(spec, "Forbidden")).ToList(),
                ((IReadOnlyList<(int, int)>)Prop(spec, "PoolTerms")).ToList(),
                orClauses,
                (bool)Prop(spec, "LockAfterRun"),
                (bool)Prop(spec, "EdgeMarkAfterRun"),
                (string?)PropOrNull(spec, "Problem")));
        }
        return list;
    }

    /// <summary>EventEngine 裡寫死的七位主角正式結局事件（private static readonly int[] HegemonyEndings）。</summary>
    public static int[] HegemonyEndings()
    {
        Type engine = typeof(EventLibrary).Assembly.GetType("Uw4.Core.Events.EventEngine", throwOnError: true)!;
        FieldInfo field = engine.GetField("HegemonyEndings", Stat) ?? throw new MissingFieldException("EventEngine.HegemonyEndings");
        return ((int[])field.GetValue(null)!).ToArray();
    }

    /// <summary>Core 的改世界效果字支援表（EventWorldEffects.Supports，internal static）。</summary>
    public static bool EffectSupported(uint word)
    {
        Type effects = typeof(EventLibrary).Assembly.GetType("Uw4.Core.Events.EventWorldEffects", throwOnError: true)!;
        MethodInfo m = effects.GetMethod("Supports", Stat) ?? throw new MissingMethodException("EventWorldEffects.Supports");
        return (bool)m.Invoke(null, new object[] { word })!;
    }

    private static object Prop(object o, string name)
        => PropOrNull(o, name) ?? throw new InvalidOperationException($"{o.GetType().Name}.{name} 是 null");

    private static object? PropOrNull(object o, string name)
    {
        PropertyInfo p = o.GetType().GetProperty(name, Inst) ?? throw new MissingMemberException(o.GetType().FullName, name);
        return p.GetValue(o);
    }
}
