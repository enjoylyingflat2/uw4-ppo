using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Uw4.Core.Flow;
using Uw4.Core.Persistence;
using Uw4.Data;

namespace Uw4.Bot.Video;

/// <summary>
/// 任務 W 的逐步操作帶（JSONL，format＝"uw4-video-tape/1"）：第一行是檔頭，之後每行一筆操作，最後一行是結尾。
/// <para>
/// 每筆操作記：序號、種類（a＝PlayerAction、y＝是／否、d＝看完一則對話、c＝海上鏡頭推進）、動作型別與參數、
/// 海上步是否先試過鏡頭（cam）、接受與否／拒絕原因、AI 目標與動作說明、片段標記、操作後的規則簽章與流程簽章。
/// 規則簽章＝SHA-256（WorldRequests.ToJson(World)＋ExportEventProgress() 的 JSON）；
/// 流程簽章＝世界世代、Pending 種類／畫面／選項、對話佇列（數量與第一則序號）、等待推進、已播事件數、舵位、航向、海戰幀相位。
/// </para>
/// 與 Phase 3.8 的 <c>Harness.ActionTape</c>（quest／survive 的 --record，JSON 單檔）並存、互不影響。
/// </summary>
public static class VideoTape
{
    public const string Format = "uw4-video-tape/1";

    public static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ───────────────────────── 簽章 ─────────────────────────

    /// <summary>規則簽章：世界存檔 JSON（含委託表、WorldExtras）＋事件進度，SHA-256 前 16 個十六進位字。</summary>
    public static string RuleSig(GameSession s)
    {
        using var sha = SHA256.Create();
        byte[] world = Encoding.UTF8.GetBytes(WorldRequests.ToJson(s.World));
        sha.TransformBlock(world, 0, world.Length, null, 0);
        byte[] sep = { (byte)'|' };
        sha.TransformBlock(sep, 0, 1, null, 0);
        string ev;
        try { ev = JsonSerializer.Serialize(s.ExportEventProgress(), Json); }
        catch (Exception ex) { ev = "!" + ex.GetType().Name; }
        byte[] evb = Encoding.UTF8.GetBytes(ev);
        sha.TransformFinalBlock(evb, 0, evb.Length);
        return Convert.ToHexString(sha.Hash!, 0, 8).ToLowerInvariant();
    }

    /// <summary>流程簽章（可讀字串；不含動畫格、粒子、已消費的演出時間）。</summary>
    public static string FlowSig(GameSession s)
    {
        var sb = new StringBuilder();
        sb.Append('e').Append(s.WorldEpoch);
        PendingInput? p = null;
        try { p = s.Pending; } catch { /* 流程停住 */ }
        if (p == null) sb.Append("|p?");
        else
        {
            sb.Append("|p").Append(p.Kind).Append('/').Append(p.Screen);
            if (p.MenuOptions is { } m) sb.Append("|m").Append(m.Count).Append(':').Append(string.Join(",", m.Where(o => o.Enabled).Select(o => o.Index)));
            if (p.MsgId is int id) sb.Append("|q").Append(id);
        }
        try
        {
            ScreenState scr = s.Screen;
            sb.Append("|t").Append(scr.TopScreen).Append('/').Append(scr.BaseScreen);
            sb.Append("|dq").Append(scr.Dialogs.Count);
            if (scr.Dialogs.Count > 0) sb.Append('#').Append(scr.Dialogs[0].Line.Seq);
            sb.Append("|aw").Append(scr.AwaitsAdvance ? 1 : 0);
            if (scr.Ocean is { } o) sb.Append("|r").Append(o.Rudder?.ToString() ?? "-").Append("|h").Append(o.Heading).Append("|sa").Append(o.SailAngle);
        }
        catch (Exception ex) { sb.Append("|scr!").Append(ex.GetType().Name); }
        sb.Append("|ev").Append(s.PlayedEvents.Count);
        sb.Append("|bp").Append(s.BattleFramePhase);
        return sb.ToString();
    }

    /// <summary>資料指紋：data/ 頂層所有檔＋saves/newgame_N.json（依檔名排序）的 SHA-256。兩端各自算，比對檔頭。</summary>
    public static string DataFingerprint(string root, int hero)
    {
        using var sha = SHA256.Create();
        var files = Directory.GetFiles(Path.Combine(root, "data")).OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        files.Add(Path.Combine(root, "saves", $"newgame_{hero}.json"));
        foreach (string f in files)
        {
            byte[] name = Encoding.UTF8.GetBytes(Path.GetFileName(f) + "\0");
            sha.TransformBlock(name, 0, name.Length, null, 0);
            byte[] b = File.ReadAllBytes(f);
            sha.TransformBlock(b, 0, b.Length, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!, 0, 12).ToLowerInvariant();
    }

    // ───────────────────────── 動作序列化 ─────────────────────────

    private static readonly Lazy<Dictionary<string, Type>> ActionTypes = new(() =>
        typeof(PlayerAction).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(PlayerAction).IsAssignableFrom(t) && t.IsPublic)
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First()));

    public static JsonElement ArgsOf(PlayerAction a) => JsonSerializer.SerializeToElement(a, a.GetType(), Json);

    public static PlayerAction ActionFrom(string kind, JsonElement args)
    {
        if (!ActionTypes.Value.TryGetValue(kind, out Type? t)) throw new InvalidDataException($"操作帶裡有不在白名單的動作型別 {kind}");
        return (PlayerAction)(JsonSerializer.Deserialize(args.GetRawText(), t, Json) ?? throw new InvalidDataException($"無法還原 {kind}"));
    }
}

/// <summary>操作帶的一筆操作（讀寫共用）。</summary>
public sealed class TapeRecord
{
    [JsonPropertyName("t")] public string T { get; set; } = "op";
    [JsonPropertyName("n")] public int N { get; set; }
    /// <summary>a＝PlayerAction、y＝是／否、d＝看完一則對話、c＝海上鏡頭推進。</summary>
    [JsonPropertyName("k")] public string K { get; set; } = "a";
    [JsonPropertyName("act")] public string? Act { get; set; }
    [JsonPropertyName("args")] public JsonElement? Args { get; set; }
    [JsonPropertyName("yes")] public bool? Yes { get; set; }
    /// <summary>海上步：送動作前先試過鏡頭推進且沒有推進（true＝試過）。</summary>
    [JsonPropertyName("cam")] public bool? Cam { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; } = true;
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("sea")] public bool? Sea { get; set; }
    [JsonPropertyName("phase")] public string Phase { get; set; } = "";
    [JsonPropertyName("goal")] public string Goal { get; set; } = "";
    [JsonPropertyName("doing")] public string Doing { get; set; } = "";
    [JsonPropertyName("tick")] public uint Tick { get; set; }
    [JsonPropertyName("day")] public long Day { get; set; }
    [JsonPropertyName("gold")] public uint Gold { get; set; }
    /// <summary>操作後的規則簽章（關閉逐步簽章時為 null）。</summary>
    [JsonPropertyName("rs")] public string? RuleSig { get; set; }
    /// <summary>操作後的流程簽章。</summary>
    [JsonPropertyName("fs")] public string? FlowSig { get; set; }
}

/// <summary>檔頭。</summary>
public sealed class TapeHead
{
    [JsonPropertyName("t")] public string T { get; set; } = "head";
    [JsonPropertyName("format")] public string Format { get; set; } = VideoTape.Format;
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("hero")] public int Hero { get; set; }
    [JsonPropertyName("seed")] public uint Seed { get; set; }
    [JsonPropertyName("botSeed")] public uint BotSeed { get; set; }
    [JsonPropertyName("start")] public string Start { get; set; } = "StartAtTitle（標題→新遊戲；GameOptions.Original with NewGameRngSeed＝seed；記憶體設定與存檔槽）";
    [JsonPropertyName("data")] public string DataFingerprint { get; set; } = "";
    [JsonPropertyName("commit")] public string Commit { get; set; } = "";
    [JsonPropertyName("rs0")] public string StartRuleSig { get; set; } = "";
    [JsonPropertyName("fs0")] public string StartFlowSig { get; set; } = "";
    [JsonPropertyName("created")] public string Created { get; set; } = "";
}

/// <summary>結尾。</summary>
public sealed class TapeEnd
{
    [JsonPropertyName("t")] public string T { get; set; } = "end";
    [JsonPropertyName("stop")] public string Stop { get; set; } = "";
    [JsonPropertyName("ops")] public int Ops { get; set; }
    [JsonPropertyName("days")] public long Days { get; set; }
    [JsonPropertyName("rs")] public string RuleSig { get; set; } = "";
    [JsonPropertyName("fs")] public string FlowSig { get; set; } = "";
    [JsonPropertyName("sale")] public string? Sale { get; set; }
}

/// <summary>串流寫出操作帶。</summary>
public sealed class TapeWriter : IDisposable
{
    private readonly StreamWriter _w;

    public TapeWriter(string path, TapeHead head)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _w = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
        _w.WriteLine(JsonSerializer.Serialize(head, VideoTape.Json));
    }

    public void Write(TapeRecord r) => _w.WriteLine(JsonSerializer.Serialize(r, VideoTape.Json));

    public void End(TapeEnd e)
    {
        _w.WriteLine(JsonSerializer.Serialize(e, VideoTape.Json));
        _w.Flush();
    }

    public void Dispose() => _w.Dispose();
}

/// <summary>讀回整捲操作帶。</summary>
public sealed record TapeFile(TapeHead Head, IReadOnlyList<TapeRecord> Ops, TapeEnd? End)
{
    public static TapeFile Load(string path)
    {
        TapeHead? head = null;
        TapeEnd? end = null;
        var ops = new List<TapeRecord>();
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode? node = JsonNode.Parse(line);
            string t = node?["t"]?.GetValue<string>() ?? "";
            switch (t)
            {
                case "head": head = JsonSerializer.Deserialize<TapeHead>(line, VideoTape.Json); break;
                case "end": end = JsonSerializer.Deserialize<TapeEnd>(line, VideoTape.Json); break;
                default: ops.Add(JsonSerializer.Deserialize<TapeRecord>(line, VideoTape.Json)!); break;
            }
        }
        if (head == null || head.Format != VideoTape.Format) throw new InvalidDataException($"{path} 不是 {VideoTape.Format} 操作帶");
        return new TapeFile(head, ops, end);
    }
}
