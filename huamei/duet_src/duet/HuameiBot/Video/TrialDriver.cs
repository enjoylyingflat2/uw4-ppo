using Uw4.Bot.Harness;
using Uw4.Core.Flow;
using Uw4.Core.Persistence;
using Uw4.Data;

namespace Uw4.Bot.Video;

/// <summary>
/// 操作的實際送出者：無頭直接對 GameSession，Godot 走 SessionHost（送完會刷新畫面）。
/// 試錄與重播都只透過這四個入口碰 Core，所以「誰送了什麼」可以完整稽核。
/// </summary>
public interface ITrialExecutor
{
    ActionResult Submit(PlayerAction action);
    ActionResult Answer(bool yes);
    void Dismiss();
    bool AdvanceCamera();
}

/// <summary>無頭送出者。</summary>
public sealed class SessionExecutor(GameSession session) : ITrialExecutor
{
    public ActionResult Submit(PlayerAction action) => session.Submit(action);
    public ActionResult Answer(bool yes) => session.AnswerYesNo(yes);
    public void Dismiss() => session.DismissDialog();
    public bool AdvanceCamera() => session.AdvanceOceanCamera();
}

/// <summary>一筆重播比對的結果。</summary>
public sealed record ReplayCheck(int N, bool RuleOk, bool FlowOk, bool ResultOk, string? Detail);

/// <summary>
/// 單一驅動器：Live（策略提出一筆 → 送出 → 記帶）與 Replay（帶子取一筆 → 送出 → 比對簽章）共用同一個執行入口。
/// 每呼叫一次只處理一筆操作，控制權立刻還給呼叫者（Godot 就能在操作之間畫畫面）。
/// </summary>
public sealed class TrialDriver
{
    private readonly GameSession _session;
    private readonly ITrialExecutor _exec;
    private readonly bool _signEveryStep;

    public TrialDriver(GameSession session, ITrialExecutor exec, bool signEveryStep = true)
    {
        _session = session;
        _exec = exec;
        _signEveryStep = signEveryStep;
    }

    public int Ops { get; private set; }

    /// <summary>上一筆操作後的規則簽章（逐步簽章關閉時為 null）。</summary>
    public string? LastRuleSig { get; private set; }

    public string? LastFlowSig { get; private set; }

    /// <summary>執行一筆操作並組成帶子紀錄（不含簽章以外的比對）。</summary>
    public TapeRecord Execute(TrialOp op)
    {
        var r = new TapeRecord { N = ++Ops, Phase = op.Phase, Goal = op.Goal, Doing = op.Doing, Sea = op.Sea ? true : null };
        switch (op.Kind)
        {
            case TrialOpKind.Submit:
                {
                    ActionResult res = _exec.Submit(op.Action!);
                    r.K = "a";
                    r.Act = op.Action!.GetType().Name;
                    r.Args = VideoTape.ArgsOf(op.Action);
                    r.Ok = res.Accepted;
                    r.Reason = res.Accepted ? null : res.Reason;
                    break;
                }
            case TrialOpKind.YesNo:
                {
                    ActionResult res = _exec.Answer(op.Yes);
                    r.K = "y";
                    r.Yes = op.Yes;
                    r.Ok = res.Accepted;
                    r.Reason = res.Accepted ? null : res.Reason;
                    break;
                }
            case TrialOpKind.Dismiss:
                _exec.Dismiss();
                r.K = "d";
                break;
            case TrialOpKind.SeaStep:
                if (_exec.AdvanceCamera())
                {
                    r.K = "c";
                }
                else
                {
                    ActionResult res = _exec.Submit(op.Action!);
                    r.K = "a";
                    r.Cam = true;
                    r.Act = op.Action!.GetType().Name;
                    r.Args = VideoTape.ArgsOf(op.Action);
                    r.Ok = res.Accepted;
                    r.Reason = res.Accepted ? null : res.Reason;
                }
                break;
            default:
                throw new InvalidOperationException($"不能執行 {op.Kind}");
        }
        Stamp(r);
        return r;
    }

    /// <summary>照帶子上的一筆重送（不問策略）。</summary>
    public TapeRecord Replay(TapeRecord src, bool? checkpoint = null)
    {
        var r = new TapeRecord { N = ++Ops, K = src.K, Act = src.Act, Args = src.Args, Yes = src.Yes, Cam = src.Cam, Sea = src.Sea, Phase = src.Phase, Goal = src.Goal, Doing = src.Doing };
        switch (src.K)
        {
            case "a":
                {
                    if (src.Cam == true && _exec.AdvanceCamera())
                    {
                        // 原帶這一步鏡頭沒有推進，重播卻推進了：記成 c，比對時會抓到偏差。
                        r.K = "c";
                        break;
                    }
                    ActionResult res = _exec.Submit(VideoTape.ActionFrom(src.Act!, src.Args!.Value));
                    r.Ok = res.Accepted;
                    r.Reason = res.Accepted ? null : res.Reason;
                    break;
                }
            case "y":
                {
                    ActionResult res = _exec.Answer(src.Yes == true);
                    r.Ok = res.Accepted;
                    r.Reason = res.Accepted ? null : res.Reason;
                    break;
                }
            case "d":
                _exec.Dismiss();
                break;
            case "c":
                r.Ok = _exec.AdvanceCamera();
                break;
            default:
                throw new InvalidDataException($"未知的操作種類 {src.K}");
        }
        // null 保留原節奏；快轉段中不取畫面/簽章，段尾強制核對。
        if (checkpoint != false) Stamp(r, forceRuleSig: checkpoint == true);
        return r;
    }

    /// <summary>重播一筆後和原帶比：規則簽章、流程簽章、接受與否、實際種類。</summary>
    public static ReplayCheck Compare(TapeRecord expected, TapeRecord actual)
    {
        bool ruleOk = expected.RuleSig == null || actual.RuleSig == null || expected.RuleSig == actual.RuleSig;
        bool flowOk = expected.FlowSig == null || actual.FlowSig == null || expected.FlowSig == actual.FlowSig;
        bool resOk = expected.K == actual.K && expected.Ok == actual.Ok;
        string? detail = null;
        if (!ruleOk || !flowOk || !resOk)
        {
            var parts = new List<string>();
            if (!resOk) parts.Add($"結果 期望 {expected.K}/ok={expected.Ok} 實際 {actual.K}/ok={actual.Ok}（{actual.Reason}）");
            if (!ruleOk) parts.Add($"規則簽章 期望 {expected.RuleSig} 實際 {actual.RuleSig}（tick {expected.Tick}→{actual.Tick}，金 {expected.Gold}→{actual.Gold}）");
            if (!flowOk) parts.Add($"流程簽章 期望 [{expected.FlowSig}] 實際 [{actual.FlowSig}]");
            detail = string.Join("；", parts);
        }
        return new ReplayCheck(expected.N, ruleOk, flowOk, resOk, detail);
    }

    private void Stamp(TapeRecord r, bool forceRuleSig = false)
    {
        World w = _session.World;
        r.Tick = w.WorldTick;
        r.Gold = w.PlayerForceId < w.Forces.Length ? w.Forces[w.PlayerForceId].TreasuryGold : 0;
        LastFlowSig = VideoTape.FlowSig(_session);
        r.FlowSig = LastFlowSig;
        if (_signEveryStep || forceRuleSig)
        {
            LastRuleSig = VideoTape.RuleSig(_session);
            r.RuleSig = LastRuleSig;
        }
    }

    /// <summary>立刻重算目前的規則簽章（逐步簽章關閉時，關鍵點與局末用）。</summary>
    public string SignNow() => LastRuleSig = VideoTape.RuleSig(_session);
}

/// <summary>無頭端：從標題開局、跑試錄策略產帶、再用同一套驅動器自重播。</summary>
public static class HeadlessVideo
{
    public static GameSession StartAtTitle(BotSession.GameData data, uint seed)
        => GameSession.StartAtTitle(data.Texts, Uw4.Core.GameOptions.Original with { NewGameRngSeed = seed }, new MemorySaveSlotStore(),
            new FileWorldSource(data.SavesDir), data.Library);

    /// <summary>產生操作帶；回傳結束原因。</summary>
    public static (string Stop, TrialPolicy Policy, int Ops, long Days) Record(BotSession.GameData data, int hero, uint seed, uint botSeed, string outPath, int maxOps, Action<string> say, string commit)
    {
        GameSession s = StartAtTitle(data, seed);
        BotSession bs = BotSession.Attach(s, data, $"title→newgame_{hero}");
        var log = new List<string>();
        var policy = new TrialPolicy(bs, hero, log);
        var driver = new TrialDriver(s, new SessionExecutor(s));
        var head = new TapeHead
        {
            Source = "headless（Uw4.Bot video-tape）",
            Hero = hero,
            Seed = seed,
            BotSeed = botSeed,
            DataFingerprint = VideoTape.DataFingerprint(data.Root, hero),
            Commit = commit,
            StartRuleSig = VideoTape.RuleSig(s),
            StartFlowSig = VideoTape.FlowSig(s),
            Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        };
        string stop = "達到操作上限";
        using (var tape = new TapeWriter(outPath, head))
        {
            for (int i = 0; i < maxOps; i++)
            {
                TrialOp op = policy.Next();
                if (op.Kind == TrialOpKind.Done)
                {
                    stop = "劇本完成";
                    break;
                }
                TapeRecord r = driver.Execute(op);
                r.Day = bs.ElapsedDays;
                tape.Write(r);
                policy.Observe(op, r.Ok, r.Reason);
                if (i % 500 == 0) say($"  #{r.N} {r.Phase}｜{r.Doing}");
            }
            tape.End(new TapeEnd
            {
                Stop = stop,
                Ops = driver.Ops,
                Days = bs.ElapsedDays,
                RuleSig = VideoTape.RuleSig(s),
                FlowSig = VideoTape.FlowSig(s),
                Sale = policy.Sale is { } sale ? $"{sale.Before}→{sale.After}" : null,
            });
        }
        log.Add($"[事件] 已播 {string.Join(",", s.PlayedEvents)}");
        foreach (var sk in s.SkippedEvents) log.Add($"[事件略過] {sk.EventNumber}：{sk.Reason}");
        foreach (var ud in s.UndecidedEvents) log.Add($"[事件未定] {ud.EventNumber}：{ud.Reason}");
        log.Add($"[掃描] 最後 20 次：{string.Join(" ", s.EventScans.TakeLast(20))}");
        File.WriteAllLines(Path.ChangeExtension(outPath, ".log"), log);
        return (stop, policy, driver.Ops, bs.ElapsedDays);
    }

    /// <summary>無頭自重播：同一啟動方式，逐筆重送並比對。</summary>
    public static (int Total, int Matched, ReplayCheck? First, string EndRule, string EndFlow) Replay(BotSession.GameData data, TapeFile tape)
    {
        GameSession s = StartAtTitle(data, tape.Head.Seed);
        var driver = new TrialDriver(s, new SessionExecutor(s));
        ReplayCheck? first = null;
        int matched = 0;
        string rs0 = VideoTape.RuleSig(s), fs0 = VideoTape.FlowSig(s);
        if (rs0 != tape.Head.StartRuleSig || fs0 != tape.Head.StartFlowSig)
            first = new ReplayCheck(0, rs0 == tape.Head.StartRuleSig, fs0 == tape.Head.StartFlowSig, true, $"起始簽章不同：{rs0}/{fs0}");
        foreach (TapeRecord src in tape.Ops)
        {
            TapeRecord got = driver.Replay(src);
            ReplayCheck c = TrialDriver.Compare(src, got);
            if (c.Detail == null) matched++;
            else first ??= c;
        }
        return (tape.Ops.Count, matched, first, VideoTape.RuleSig(s), VideoTape.FlowSig(s));
    }
}
