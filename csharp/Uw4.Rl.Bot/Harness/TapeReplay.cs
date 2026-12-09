using System.Security.Cryptography;
using System.Text.Json;
using Uw4.Core.Flow;

namespace Uw4.Bot.Harness;

/// <summary>
/// Phase 4.1：ActionTape（uw4-action-tape/1）的無頭重播驗證器。
/// 從帶子的起局設定（存檔名、種子）重開一局，依序重送每一筆動作（a）與是否回答（y），
/// 每遇到一筆狀態雜湊（h）就用和錄製端完全相同的公式（WorldTick、RngState、世界世代、金錢、艦隊座標、已播事件數的 FNV-1a）比對；
/// 最後比對 Core 的 EventEngine.EndingRequested 與帶子結尾記錄的是否一致，並回報整捲帶子的 SHA-256。
/// 重播端每送一步就 DismissAllDialogs()（和 BasePlayer 一樣，只清畫面對話佇列、不改世界）。
/// </summary>
public static class TapeReplay
{
    public sealed record Result(string Sha256, int Actions, int ActionMismatches, int Hashes, int HashMatches, string? FirstDiff,
        bool TapeEnding, bool ReplayEnding, long Days, string StopReason);

    public static string Sha256Of(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    public static Result Run(BotSession.GameData data, string path, Action<string>? progress = null)
    {
        string sha = Sha256Of(path);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 256 });
        JsonElement root = doc.RootElement;
        if (root.GetProperty("format").GetString() != "uw4-action-tape/1") throw new InvalidDataException("不是 uw4-action-tape/1 帶子");
        string save = root.GetProperty("save").GetString()!;
        uint seed = root.GetProperty("seed").GetUInt32();
        BotSession bs = BotSession.StartSave(data, save, seed);
        var live = new Uw4.Bot.Quest.LiveEventState(bs.Session);
        var types = typeof(PlayerAction).Assembly.GetTypes().Where(t => typeof(PlayerAction).IsAssignableFrom(t) && !t.IsAbstract).ToDictionary(t => t.Name);
        var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        int actions = 0, actionBad = 0, hashes = 0, hashOk = 0;
        string? first = null;
        if (root.TryGetProperty("startRngState", out JsonElement sr) && sr.GetUInt32() != bs.World.RngState)
            first = $"起局亂數不同：帶子 {sr.GetUInt32()}、重播 {bs.World.RngState}";
        foreach (JsonElement e in root.GetProperty("events").EnumerateArray())
        {
            string t = e.GetProperty("t").GetString()!;
            if (t == "a")
            {
                actions++;
                string kind = e.GetProperty("kind").GetString()!;
                if (!types.TryGetValue(kind, out Type? ty))
                {
                    first ??= $"第 {actions} 筆動作型別 {kind} 不存在";
                    actionBad++;
                    continue;
                }
                var action = (PlayerAction)e.GetProperty("args").Deserialize(ty, json)!;
                bool ok = bs.TrySubmit(action);
                bs.Session.DismissAllDialogs();
                if (ok != e.GetProperty("ok").GetBoolean())
                {
                    actionBad++;
                    first ??= $"第 {e.GetProperty("n").GetInt32()} 步 {kind}：帶子 ok={e.GetProperty("ok").GetBoolean()}、重播 ok={ok}（{bs.LastReject}）";
                }
            }
            else if (t == "y")
            {
                actions++;
                bool ok = bs.TryAnswer(e.GetProperty("yes").GetBoolean());
                bs.Session.DismissAllDialogs();
                if (ok != e.GetProperty("ok").GetBoolean())
                {
                    actionBad++;
                    first ??= $"第 {e.GetProperty("n").GetInt32()} 步 是否：帶子 ok={e.GetProperty("ok").GetBoolean()}、重播 ok={ok}";
                }
            }
            else if (t == "h")
            {
                hashes++;
                string want = e.GetProperty("hash").GetString()!;
                string got = ActionTape.StateHash(bs);
                if (want == got) hashOk++;
                else first ??= $"第 {e.GetProperty("n").GetInt32()} 步（{e.GetProperty("why").GetString()}）狀態雜湊不同：帶子 {want}、重播 {got}（第 {bs.ElapsedDays} 天）";
                if (hashes % 2000 == 0) progress?.Invoke($"  重播進度：雜湊 {hashOk}/{hashes}、動作 {actions}、第 {bs.ElapsedDays} 天");
            }
        }
        bool tapeEnding = false;
        string stop = "";
        if (root.TryGetProperty("end", out JsonElement end))
        {
            if (end.TryGetProperty("endingRequested", out JsonElement er)) tapeEnding = er.GetBoolean();
            if (end.TryGetProperty("stopReason", out JsonElement st)) stop = st.GetString() ?? "";
        }
        bool replayEnding;
        try { replayEnding = live.EndingRequested; }
        catch { replayEnding = false; }
        return new Result(sha, actions, actionBad, hashes, hashOk, first, tapeEnding, replayEnding, bs.ElapsedDays, stop);
    }
}
