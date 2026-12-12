using System;
using System.Linq;
using Uw4.Bot.Graph;
using Uw4.Bot.Quest;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// Stage "quest": after the title opening, hand the game to the event-graph quest player (LiveEventRadar + HTN goals).
/// Every action still goes through BotSession → DuetRecorder, so the tape is the same single game.
/// </summary>
public sealed partial class HuameiRunner
{
    public QuestPlayer? Quest { get; private set; }

    private string RunQuest(DateTime deadline)
    {
        var k = new GameKnowledge(_data.DataDir, _data.SavesDir);
        var qp = Quest = new QuestPlayer(k, _bs, 3, (int)_cfg.Seed);
        _bs.FastMode = true;
        Func<string?>? inner = qp.Base.StepHook;
        long lastDay = -1;
        qp.Base.StepHook = () =>
        {
            if (_rec != null && _bs.Session.EventsEnabled) _rec.Goal = qp.CurrentGoal;
            long d = _bs.ElapsedDays;
            if (d != lastDay) { lastDay = d; UpdateProofs(); }
            return inner?.Invoke();
        };
        var r = qp.Base.Run(_cfg.MaxDays, _cfg.MaxSteps, deadline - DateTime.UtcNow);
        UpdateProofs();
        foreach (string l in qp.Log.Where(l => !l.StartsWith("[軌跡]"))) _log.Add(l);
        return $"{r.StopReason} (quest)";
    }
}
