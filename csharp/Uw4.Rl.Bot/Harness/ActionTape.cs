using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Uw4.Core.Flow;
using Uw4.Data;

namespace Uw4.Bot.Harness;

/// <summary>
/// Phase 3.8 極輕量「動作與狀態雜湊錄製器」（供 Godot 試錄影片重播）：只在 <c>--record &lt;json 路徑&gt;</c> 時啟用，
/// 沒開時 BotSession.Tape 是 null，送動作的路徑只多一次 null 判斷。
/// <para>
/// 檔案格式（format＝"uw4-action-tape/1"，串流寫出，記憶體不隨步數成長）：
/// <c>{ "format", "save", "hero", "seed", "startRngState", "startTick", "startEpoch", "note", "events": [ … ], "end": { … } }</c>。
/// events 依序是：
/// <list type="bullet">
/// <item><c>{"t":"a","n":步號,"kind":"SailStep","args":{…},"ok":true}</c>：一個 PlayerAction（型別名與參數，照 System.Text.Json 序列化 record 的公開屬性）；</item>
/// <item><c>{"t":"y","n":步號,"yes":true,"ok":true}</c>：是／否回答（GameSession.AnswerYesNo）；</item>
/// <item>被拒的動作也記（ok=false 與 reason），重播時照樣送、照樣被拒即可對齊；</item>
/// <item><c>"goal"</c> 欄位：當下 AI 目標摘要（例：「GainShare：大海域 0 的勢力值要提高…」），只在和上一筆不同時寫出；</item>
/// <item><c>{"t":"h",…}</c>：World 輕量狀態雜湊——每 50 步、每次入港、每播過新事件各一筆：WorldTick、RngState、世界世代、金錢、
/// 玩家艦隊座標、已播事件數、經過天數，加上這些值的 FNV-1a 雜湊（重播比對用）。</item>
/// </list>
/// 注意：Bot 每送完一步會呼叫 GameSession.DismissAllDialogs()（只清畫面對話佇列、不改世界、不動亂數），重播端照做或略過都不影響世界狀態。
/// </para>
/// </summary>
public sealed class ActionTape : IDisposable
{
    private readonly StreamWriter _w;
    private bool _first = true;
    private bool _closed;
    private string _lastGoal = "";
    private int _lastArrival = -1;
    private int _lastEvents = -1;
    private int _lastHashStep = -1;
    private readonly JsonSerializerOptions _json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Path { get; }
    public int Actions { get; private set; }
    public int Hashes { get; private set; }

    /// <summary>每步當下的 AI 目標摘要（QuestPlayer.CurrentGoal 之類）；null＝不記。</summary>
    public Func<string>? GoalProvider { get; set; }

    private ActionTape(string path, StreamWriter w)
    {
        Path = path;
        _w = w;
    }

    /// <summary>開一捲錄影帶並寫入起局設定（存檔名、主角、種子、起始亂數狀態）。</summary>
    public static ActionTape Open(string path, BotSession bs, int hero, uint seed)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
        var tape = new ActionTape(path, w);
        World world = bs.World;
        var head = new Dictionary<string, object?>
        {
            ["format"] = "uw4-action-tape/1",
            ["save"] = bs.Label,
            ["hero"] = hero,
            ["seed"] = seed,
            ["startRngState"] = world.RngState,
            ["startTick"] = world.WorldTick,
            ["startEpoch"] = bs.Session.WorldEpoch,
            ["options"] = "GameOptions.Original",
            ["note"] = "BotSession.StartSave(save, seed)：WorldStore.Load(saves/<save>.json) → WorldStore.WithSeed(seed) → GameSession.StartGame(...)；之後依序重送 events 裡的 a／y。",
        };
        string headJson = JsonSerializer.Serialize(head, tape._json);
        w.Write(headJson[..^1]);
        w.Write(",\"events\":[");
        w.Write('\n');
        tape.Hash(bs, "開局");
        return tape;
    }

    private void Begin()
    {
        if (!_first) w(",\n");
        _first = false;
        void w(string s) => _w.Write(s);
    }

    private string? GoalIfChanged()
    {
        if (GoalProvider == null) return null;
        string g;
        try { g = GoalProvider() ?? ""; }
        catch { return null; }
        if (g == _lastGoal) return null;
        _lastGoal = g;
        return g;
    }

    /// <summary>記一個 PlayerAction（BotSession.TrySubmit 呼叫）。</summary>
    public void RecordAction(BotSession bs, PlayerAction action, bool ok, string? reason)
    {
        if (_closed) return;
        Actions++;
        var e = new Dictionary<string, object?>
        {
            ["t"] = "a",
            ["n"] = bs.Steps,
            ["kind"] = action.GetType().Name,
            ["args"] = JsonSerializer.SerializeToElement(action, action.GetType(), _json),
            ["ok"] = ok,
        };
        if (!ok) e["reason"] = reason;
        if (GoalIfChanged() is string g) e["goal"] = g;
        Begin();
        _w.Write(JsonSerializer.Serialize(e, _json));
        AfterStep(bs);
    }

    /// <summary>記一個是／否回答（BotSession.TryAnswer 呼叫）。</summary>
    public void RecordYesNo(BotSession bs, bool yes, bool ok, string? reason)
    {
        if (_closed) return;
        Actions++;
        var e = new Dictionary<string, object?> { ["t"] = "y", ["n"] = bs.Steps, ["yes"] = yes, ["ok"] = ok };
        if (!ok) e["reason"] = reason;
        if (GoalIfChanged() is string g) e["goal"] = g;
        Begin();
        _w.Write(JsonSerializer.Serialize(e, _json));
        AfterStep(bs);
    }

    /// <summary>每 50 步、每次入港、每播過新事件記一筆狀態雜湊。</summary>
    private void AfterStep(BotSession bs)
    {
        int events = bs.PlayedEventCount;
        if (bs.ArrivalSerial != _lastArrival)
        {
            _lastArrival = bs.ArrivalSerial;
            Hash(bs, $"入港 {SafeTown(bs)}");
        }
        else if (events != _lastEvents && events >= 0)
        {
            Hash(bs, "事件後");
        }
        else if (bs.Steps - _lastHashStep >= 50)
        {
            Hash(bs, "每 50 步");
        }
        if (events >= 0) _lastEvents = events;
    }

    private static string SafeTown(BotSession bs)
    {
        try { return bs.TownName(bs.CurrentTown); }
        catch { return bs.CurrentTown.ToString(); }
    }

    /// <summary>Phase 4.1：狀態雜湊的公式（錄製與 TapeReplay 重播共用同一份）。</summary>
    public static string StateHash(BotSession bs)
    {
        World w = bs.World;
        int x = 0, y = 0;
        try
        {
            Fleet f = bs.PlayerFleet;
            x = f.PosX;
            y = f.PosY;
        }
        catch { /* 換世界中 */ }
        ulong h = 1469598103934665603UL;
        void Mix(long v)
        {
            for (int i = 0; i < 8; i++)
            {
                h ^= (byte)(v >> (8 * i));
                h *= 1099511628211UL;
            }
        }
        Mix(w.WorldTick);
        Mix(w.RngState);
        Mix(bs.Session.WorldEpoch);
        Mix(bs.Gold);
        Mix(x);
        Mix(y);
        Mix(bs.PlayedEventCount);
        return h.ToString("x16");
    }

    /// <summary>寫一筆 World 輕量狀態雜湊。</summary>
    public void Hash(BotSession bs, string reason)
    {
        if (_closed) return;
        World w = bs.World;
        int x = 0, y = 0;
        try
        {
            Fleet f = bs.PlayerFleet;
            x = f.PosX;
            y = f.PosY;
        }
        catch { /* 換世界中 */ }
        int events = bs.PlayedEventCount;
        uint gold = bs.Gold;
        ulong h = 1469598103934665603UL;
        void Mix(long v)
        {
            for (int i = 0; i < 8; i++)
            {
                h ^= (byte)(v >> (8 * i));
                h *= 1099511628211UL;
            }
        }
        Mix(w.WorldTick);
        Mix(w.RngState);
        Mix(bs.Session.WorldEpoch);
        Mix(gold);
        Mix(x);
        Mix(y);
        Mix(events);
        var e = new Dictionary<string, object?>
        {
            ["t"] = "h",
            ["n"] = bs.Steps,
            ["why"] = reason,
            ["day"] = bs.ElapsedDays,
            ["tick"] = w.WorldTick,
            ["rng"] = w.RngState,
            ["epoch"] = bs.Session.WorldEpoch,
            ["gold"] = gold,
            ["x"] = x,
            ["y"] = y,
            ["town"] = bs.CurrentTown,
            ["events"] = events,
            ["hash"] = h.ToString("x16"),
        };
        Begin();
        _w.Write(JsonSerializer.Serialize(e, _json));
        Hashes++;
        _lastHashStep = bs.Steps;
    }

    /// <summary>收尾：最後一筆雜湊＋結束摘要（停止原因、步數、天數）。</summary>
    public void Close(BotSession bs, string stopReason)
    {
        if (_closed) return;
        Hash(bs, "局末");
        _closed = true;
        var end = new Dictionary<string, object?>
        {
            ["stopReason"] = stopReason,
            ["endingRequested"] = EndingOf(bs),
            ["steps"] = bs.Steps,
            ["days"] = bs.ElapsedDays,
            ["actions"] = Actions,
            ["hashes"] = Hashes,
        };
        _w.Write("\n],\"end\":");
        _w.Write(JsonSerializer.Serialize(end, _json));
        _w.Write("}\n");
        _w.Flush();
        _w.Dispose();
    }

    /// <summary>Core 的 EventEngine.EndingRequested（Phase 4.1：帶子結尾記下，重播時比對）。</summary>
    private static bool EndingOf(BotSession bs)
    {
        try { return new Uw4.Bot.Quest.LiveEventState(bs.Session).EndingRequested; }
        catch { return false; }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        try
        {
            _w.Write("\n],\"end\":{\"stopReason\":\"中斷（未正常收尾）\"}}\n");
            _w.Dispose();
        }
        catch { /* 盡力而為 */ }
    }
}
