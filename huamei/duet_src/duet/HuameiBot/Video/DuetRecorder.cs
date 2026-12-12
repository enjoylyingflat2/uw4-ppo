using Uw4.Bot.Harness;
using Uw4.Core.Flow;

namespace Uw4.Bot.Video;

/// <summary>
/// duet：正式帶的唯一送出口。每筆照開發指南的順序：Execute → ObserveExternal 由 BotSession 記帳 → 填 Day → 簽章 → 寫帶。
/// Phase／Goal／Doing 由路線程式隨時更新，成為影片字卡。
/// </summary>
public sealed class DuetRecorder : IDisposable
{
    private readonly GameSession _s;
    private readonly TrialDriver _driver;
    private readonly TapeWriter _tw;
    public string Phase { get; set; } = "東亞開局";
    public string Goal { get; set; } = "目標：開局";
    public string Doing { get; set; } = "";
    public int Ops => _driver.Ops;
    public int SeaOps { get; private set; }

    public DuetRecorder(GameSession s, BotSession.GameData data, string path, uint seed, string commit, string source)
    {
        _s = s;
        _driver = new TrialDriver(s, new SessionExecutor(s), signEveryStep: false);
        var head = new TapeHead
        {
            Source = source, Hero = 3, Seed = seed, BotSeed = seed,
            DataFingerprint = VideoTape.DataFingerprint(data.Root, 3), Commit = commit,
            StartRuleSig = VideoTape.RuleSig(s), StartFlowSig = VideoTape.FlowSig(s),
            Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        };
        Fingerprint = head.DataFingerprint;
        _tw = new TapeWriter(path, head);
    }

    public string Fingerprint { get; }

    /// <summary>Doing 只用一次：下一筆沒有說明就用動作本身的字串，不會把上一句錯貼到別的操作。</summary>
    private string D(string fallback)
    {
        string d = string.IsNullOrWhiteSpace(Doing) ? fallback : Doing;
        Doing = "";
        return d;
    }

    private TapeRecord Put(TrialOp op)
    {
        TapeRecord r = _driver.Execute(op);
        r.Day = r.Tick / 48;
        r.RuleSig = _driver.SignNow();
        _tw.Write(r);
        return r;
    }

    public ActionResult Submit(PlayerAction a)
    {
        var r = Put(new TrialOp(TrialOpKind.Submit, a, false, Goal, D(a.ToString() ?? a.GetType().Name), Phase));
        return new ActionResult(r.Ok, r.Reason);
    }

    public (bool Camera, ActionResult? Result) SeaStep(PlayerAction a)
    {
        SeaOps++;
        var r = Put(new TrialOp(TrialOpKind.SeaStep, a, false, Goal, D("航行"), Phase, Sea: true));
        return r.K == "c" ? (true, null) : (false, new ActionResult(r.Ok, r.Reason));
    }

    public ActionResult Answer(bool yes)
    {
        var r = Put(new TrialOp(TrialOpKind.YesNo, null, yes, Goal, D(yes ? "回答是" : "回答否"), Phase));
        return new ActionResult(r.Ok, r.Reason);
    }

    public void Dismiss() => Put(new TrialOp(TrialOpKind.Dismiss, null, false, Goal, "看完對話", Phase));

    public void End(string stop, long days)
    {
        _tw.End(new TapeEnd { Stop = stop, Ops = _driver.Ops, Days = days, RuleSig = VideoTape.RuleSig(_s), FlowSig = VideoTape.FlowSig(_s) });
    }

    public void Dispose() => _tw.Dispose();
}
