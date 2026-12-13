using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Uw4.Bot.Harness;
using Uw4.Core;
using Uw4.Core.Dialogue;
using Uw4.Core.Events;
using Uw4.Core.Flow;
using Uw4.Core.Persistence;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// Development-only phase snapshots (UW4SR_DUMP_PHASES / --resume): the World as Core saves it (RngState included, restored
/// as-is, never read for decisions), the event progress, the played-event list, and every plain field of the bot objects,
/// so a resumed run continues exactly like the continuous one. Benchmark fixtures only; the showcase run never loads.
/// </summary>
internal static class PhaseSnapshot
{
    private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly JsonSerializerOptions Opt = new() { IncludeFields = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    // object references, logs and hooks: rebuilt by the runner, not state
    private static readonly HashSet<Type> SkipTypes = new()
    {
        typeof(BotSession), typeof(UiDriver), typeof(Nav.SeaNavigator), typeof(Player.TradePlanner), typeof(Player.CombatIntent),
        typeof(Player.NavalBattleController), typeof(Player.NavalBattleTracker), typeof(SpeedrunPortExecutor), typeof(BotSession.GameData), typeof(SpeedrunConfig),
        typeof(CoreQueries), typeof(GameSession), typeof(Player.WarPower), typeof(Video.TapeWriter), typeof(ActionTape), typeof(List<string>), typeof(Queue<string>), typeof(DecisionLog),
    };

    public static void Write(string path, int seed, int phase, long day, GameSession s, IReadOnlyDictionary<string, object> objects)
    {
        var bot = new JsonObject();
        foreach (var (name, o) in objects) bot[name] = Capture(o);
        var root = new JsonObject
        {
            ["seed"] = seed,
            ["phase"] = phase,
            ["day"] = day,
            ["events"] = s.ExportEventProgress()!.ToJson(),
            ["played"] = JsonSerializer.SerializeToNode(s.PlayedEvents.ToArray()),
            ["dialog"] = JsonSerializer.SerializeToNode(s.Screen.DialogQueue.ToArray()), // arrival lines not yet dismissed (cost AdvanceDialog steps)
            ["dialog_seq"] = (long)NextSeq(Talk(s)).GetValue(Talk(s))!,
            ["view"] = CaptureView(s),
            ["bot"] = bot,
            ["world"] = WorldRequests.ToJson(s.World),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, root.ToJsonString(), new UTF8Encoding(false));
    }

    public static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))!.AsObject();

    /// <summary>New session on the saved world, then the event engine restored like a slot load (without the load's RNG prelude).</summary>
    public static GameSession StartSession(JsonObject snap, BotSession.GameData data)
    {
        World world = WorldStore.FromJsonChecked(snap["world"]!.GetValue<string>());
        GameSession s = GameSession.StartGame(world, data.Texts, GameOptions.Original, new MemorySaveSlotStore(),
            new FileWorldSource(data.SavesDir), data.Library, eventState: null, resumeFromSave: true);
        EventProgress progress = EventProgress.FromJson(snap["events"]!.GetValue<string>())!;
        object engine = typeof(GameSession).GetProperty("EventEngine", Inst)!.GetValue(s)!;
        engine.GetType().GetMethod("Restore")!.Invoke(engine, new object[] { progress });
        ((List<int>)s.PlayedEvents).AddRange(snap["played"]!.Deserialize<int[]>()!);
        Conversation talk = Talk(s);
        ((List<DialogLine>)talk.DisplayQueue).AddRange(snap["dialog"]!.Deserialize<DialogLine[]>()!);
        NextSeq(talk).SetValue(talk, snap["dialog_seq"]!.GetValue<long>());
        object view = View(s);
        foreach (PropertyInfo p in ViewProps(view)) p.SetValue(view, snap["view"]![p.Name].Deserialize(p.PropertyType));
        return s;
    }

    // Core's session-level screen flags (e.g. PlazaIntroShown: the plaza tip shows once per session and costs a dialog step)
    private static object View(GameSession s) => typeof(GameSession).GetField("_view", Inst)!.GetValue(s)!;

    private static IEnumerable<PropertyInfo> ViewProps(object view) => view.GetType().GetProperties(Inst)
        .Where(p => p.CanWrite && p.GetIndexParameters().Length == 0 && (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is { IsPrimitive: true } or { IsEnum: true });

    private static JsonObject CaptureView(GameSession s)
    {
        object view = View(s);
        var j = new JsonObject();
        foreach (PropertyInfo p in ViewProps(view)) j[p.Name] = JsonSerializer.SerializeToNode(p.GetValue(view), p.PropertyType);
        return j;
    }

    private static Conversation Talk(GameSession s)
    {
        object ctx = typeof(GameSession).GetField("_ctx", Inst)!.GetValue(s)!;
        return (Conversation)ctx.GetType().GetProperty("Talk")!.GetValue(ctx)!;
    }

    private static FieldInfo NextSeq(Conversation talk) => typeof(Conversation).GetField("_nextSeq", Inst)!;

    public static void Apply(JsonObject snap, IReadOnlyDictionary<string, object> objects)
    {
        var bot = snap["bot"]!.AsObject();
        foreach (var (name, o) in objects) Apply(o, bot[name]!.AsObject());
    }

    private static IEnumerable<FieldInfo> Fields(object o)
        => o.GetType().GetFields(Inst).Where(f => !SkipTypes.Contains(f.FieldType) && !typeof(Delegate).IsAssignableFrom(f.FieldType));

    private static JsonObject Capture(object o)
    {
        var j = new JsonObject();
        foreach (FieldInfo f in Fields(o))
        {
            object? v = f.GetValue(o);
            // tuple-keyed dictionaries cannot be JSON keys: stored as a list of key/value pairs (goods tries/pauses changed resumed runs)
            if (TupleKeyed(f.FieldType))
            {
                try { j[f.Name] = JsonSerializer.SerializeToNode(PairsOf(v), PairListType(f.FieldType), Opt); } catch (Exception) { }
                continue;
            }
            // route steps hold lambdas (Huamei runner): a field that does not serialize is left out and rebuilt on resume
            try { j[f.Name] = v is Random r ? CaptureRandom(r) : JsonSerializer.SerializeToNode(v, f.FieldType, Opt); }
            catch (Exception) { }
        }
        return j;
    }

    private static void Apply(object o, JsonObject j)
    {
        foreach (FieldInfo f in Fields(o))
        {
            if (!j.ContainsKey(f.Name)) continue; // field added after the dump: keep its initial value
            if (TupleKeyed(f.FieldType))
            {
                try
                {
                    if (f.GetValue(o) is System.Collections.IDictionary d && j[f.Name].Deserialize(PairListType(f.FieldType), Opt) is System.Collections.IEnumerable pairs)
                    {
                        d.Clear();
                        foreach (object kv in pairs) d[kv.GetType().GetProperty("Key")!.GetValue(kv)!] = kv.GetType().GetProperty("Value")!.GetValue(kv);
                    }
                }
                catch (Exception) { }
                continue;
            }
            try
            {
                if (f.FieldType == typeof(Random)) RestoreRandom((Random)f.GetValue(o)!, j[f.Name]!.AsObject());
                else if (!f.IsInitOnly) f.SetValue(o, j[f.Name].Deserialize(f.FieldType, Opt));
                else if (f.GetValue(o) is System.Collections.IList or System.Collections.IDictionary or System.Collections.IEnumerable && j[f.Name].Deserialize(f.FieldType, Opt) is object nv)
                    CopyInto(f.GetValue(o)!, nv);
            }
            catch (Exception) { }
        }
    }

    private static bool TupleKeyed(Type t) => t.IsGenericType && typeof(System.Collections.IDictionary).IsAssignableFrom(t)
        && t.GetGenericArguments()[0].Name.StartsWith("ValueTuple", StringComparison.Ordinal);
    private static Type PairListType(Type dict) => typeof(List<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(dict.GetGenericArguments()));
    private static object? PairsOf(object? dict)
    {
        if (dict == null) return null;
        var list = (System.Collections.IList)Activator.CreateInstance(PairListType(dict.GetType()))!;
        foreach (object kv in (System.Collections.IEnumerable)dict) list.Add(kv);
        return list;
    }

    /// <summary>readonly collections: clear and refill the existing instance (HashSet, List, Dictionary).</summary>
    private static void CopyInto(object target, object source)
    {
        var t = target.GetType();
        t.GetMethod("Clear")?.Invoke(target, null);
        if (target is System.Collections.IDictionary td && source is System.Collections.IDictionary sd)
        {
            foreach (System.Collections.DictionaryEntry e in sd) td[e.Key] = e.Value;
            return;
        }
        var add = t.GetMethod("Add", new[] { t.IsGenericType ? t.GetGenericArguments()[0] : typeof(object) });
        if (add == null || source is not System.Collections.IEnumerable se) return;
        foreach (object? x in se) add.Invoke(target, new[] { x });
    }

    // System.Random(seed) keeps its Knuth state in _impl._prng { _seedArray, _inext, _inextp }
    private static (object Impl, FieldInfo Prng) RandomState(Random r)
    {
        object impl = typeof(Random).GetField("_impl", Inst)!.GetValue(r)!;
        return (impl, impl.GetType().GetField("_prng", Inst)!);
    }

    private static JsonObject CaptureRandom(Random r)
    {
        var (impl, prngField) = RandomState(r);
        object prng = prngField.GetValue(impl)!;
        var j = new JsonObject();
        foreach (FieldInfo f in prng.GetType().GetFields(Inst)) j[f.Name] = JsonSerializer.SerializeToNode(f.GetValue(prng), f.FieldType);
        return j;
    }

    private static void RestoreRandom(Random r, JsonObject j)
    {
        var (impl, prngField) = RandomState(r);
        object prng = prngField.GetValue(impl)!; // boxed struct copy
        foreach (FieldInfo f in prng.GetType().GetFields(Inst)) f.SetValue(prng, j[f.Name].Deserialize(f.FieldType));
        prngField.SetValue(impl, prng);
    }
}
