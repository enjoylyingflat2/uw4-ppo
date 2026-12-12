using System.Collections.Generic;
using System.Linq;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_DECISION_LOG hooks (DecisionLog.cs). Read-only: every hook returns at once when the env is unset, and none of them
/// touches game state, so normal runs are unchanged.
///   port planning (one call per visit): PORT = the non-war orders, WAR = guild war/truce letters or a hunt/siege set up here,
///     ROUTE = the departure (new=0 when its rule text repeats the previous departure's: one plan sailed over several legs);
///   at sea: ROUTE = destination changed (new target town or new reason), WAR = hunt/siege started or ended;
///   in battle: WAR = engage/avoid and every later switch (retreat, re-engage); BATTLE = one row per battle, exec = steps.
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private readonly DecisionLog? _dl = DecisionLog.Open();
    private string _dlRule = "", _dlAlts = "";   // planner branch (LogPort) and candidate lists of this planning call
    private string _dlPortSig = "", _dlRouteWhy = "", _dlSeaSig = "";
    private int _dlVisit = -1;
    private (int Hunt, int Siege) _dlCombat = (-1, Uw4Constants.NO_TOWN);
    private bool _dlBattle;
    private bool? _dlFight;
    private long _dlBattleDay;
    private int _dlBattleSteps, _dlBattleWon;
    private string _dlBattleKind = "";

    private void DlRow(string cls, bool isNew, string rule, string chosen, string alts, int exec)
    {
        int cur = _bs.CurrentTown;
        int t = cur != Uw4Constants.NO_TOWN ? cur : (int)W.PlayerFleetDepartureTownId;
        int region = t >= 0 && t < W.TownStatics.Length ? TownQueries.RegionOf(W, t) : -1;
        string where = cur != Uw4Constants.NO_TOWN ? $"{_bs.TownName(cur)}({cur})" : "sea";
        _dl!.Row(_bs.ElapsedDays, _phase, region, cls, isNew, rule, chosen, alts, exec,
            $"{_bs.Gold}\t{_bs.ShipCount}\t{CountRapidGunShips()}\t{_nav.MinHullRatio() * 100:F0}\t{_nav.SailableDays()}\t{where}");
    }

    private string DlDest(int town, int x, int y) => town >= 0 ? $"{_bs.TownName(town)}({town})" : $"({x},{y})";

    /// <summary>Hunt or siege target changed since the last check; what = the new target or the one given up.</summary>
    private bool DlCombatChanged(out string what, out string rule)
    {
        var now = (_combat.HuntFleet, _combat.SiegeTown);
        var was = _dlCombat;
        _dlCombat = now;
        what = rule = "";
        if (now == was) return false;
        if (now.HuntFleet >= 0 && now.HuntFleet != was.Hunt)
            what = $"hunt fleet#{now.HuntFleet} f{(now.HuntFleet < W.Fleets.Length ? _nav.War.FleetForceOf(W.Fleets[now.HuntFleet]) : -1)}";
        else if (now.SiegeTown != Uw4Constants.NO_TOWN && now.SiegeTown != was.Siege)
            what = $"siege {DlDest(now.SiegeTown, 0, 0)}";
        else
            what = was.Hunt >= 0 ? $"end hunt fleet#{was.Hunt}" : $"end siege {DlDest(was.Siege, 0, 0)}";
        rule = _combat.Active ? _combat.Why : _nav.Destination?.Why ?? "";
        return true;
    }

    private void DlBeforePlan()
    {
        if (_dl == null) return;
        _dlRule = _dlAlts = "";
        _dlCombat = (_combat.HuntFleet, _combat.SiegeTown);
    }

    private void DlAfterPlan()
    {
        if (_dl == null) return;
        List<PortOrder> q = _port.Queued.ToList();
        bool replan = _dlVisit == _bs.ArrivalSerial;
        _dlVisit = _bs.ArrivalSerial;
        string sig = string.Join("|", q.Select(o => $"{o.Kind}:{o.Why}"));
        replan = replan && sig == _dlPortSig; // same plan again in the same visit: execution, not a new decision
        _dlPortSig = sig;
        string tag = _dlRule == "" ? $"P{_phase} planner" : _dlRule;
        static bool War(OrderKind k) => k is OrderKind.SendDeclareWar or OrderKind.SendTruce;
        static string Desc(IEnumerable<PortOrder> os) => string.Join("; ", os.Select(o => $"{o.Kind}({o.Why})"));
        var port = q.Where(o => o.Kind != OrderKind.Depart && !War(o.Kind)).ToList();
        var war = q.Where(o => War(o.Kind)).ToList();
        PortOrder? dep = q.LastOrDefault(o => o.Kind == OrderKind.Depart);
        if (port.Count > 0) DlRow("PORT", !replan, tag, Desc(port), "", port.Count);
        if (war.Count > 0) DlRow("WAR", !replan, tag, Desc(war), "", war.Count);
        if (DlCombatChanged(out string what, out string rule))
            DlRow("WAR", !replan, rule, what, _dlAlts, dep != null ? 1 : 0); // the departure is this hunt/siege's first execution
        else if (dep != null)
        {
            bool same = replan || dep.Why == _dlRouteWhy;
            _dlRouteWhy = dep.Why;
            DlRow("ROUTE", !same, $"{dep.Why} | {tag}", DlDest(dep.DestinationTownId, dep.DestX, dep.DestY), _dlAlts, 1);
        }
    }

    private string DlSeaSig() => _nav.Destination is { } d ? $"{d.TownId}|{d.Why}" : "";

    private void DlDeparted()
    {
        if (_dl == null) return;
        _dlSeaSig = DlSeaSig(); // the departure's own destination was logged by the port plan
        // SAIL: the day the fleet actually left (ROUTE rows are written at planning, before the in-port days); not a decision,
        // not in DECISION_SUMMARY. Leg times = next PORT row day - SAIL day.
        int from = (int)W.PlayerFleetDepartureTownId;
        DlRow("SAIL", false, "departed", from >= 0 && from < W.TownStatics.Length ? DlDest(from, 0, 0) : "-", "", 0);
    }

    private void DlAfterSeaStep()
    {
        if (_dl == null) return;
        string sig = DlSeaSig();
        bool rerouted = sig != "" && sig != _dlSeaSig;
        if (sig != "") _dlSeaSig = sig;
        if (DlCombatChanged(out string what, out string rule)) { DlRow("WAR", true, rule, what, "", 1); return; }
        // new=0: back on the port's own leg after a detour, or a chase point / firing spot of the running hunt or siege
        if (rerouted && _nav.Destination is { } d)
            DlRow("ROUTE", d.Why != _dlRouteWhy && !(d.TownId == null && _combat.Active), $"sea: {d.Why}", DlDest(d.TownId ?? -1, d.X, d.Y), "", 1);
    }

    private void DlBattleStart()
    {
        if (_dl == null) return;
        _dlBattle = true;
        _dlBattleDay = _bs.ElapsedDays;
        _dlBattleSteps = 0;
        _dlFight = null;
        _dlBattleWon = _battleStats.Total.Won;
        _dlBattleKind = _combat.SiegeTown != Uw4Constants.NO_TOWN ? $"siege {DlDest(_combat.SiegeTown, 0, 0)}"
            : _combat.HuntFleet >= 0 ? $"hunt fleet#{_combat.HuntFleet}" : "encounter";
    }

    /// <summary>After each battle step: a new engage/avoid choice of NavalBattleController is a WAR decision (rule = its log line).</summary>
    private void DlBattleStep(int logMark)
    {
        if (!_dlBattle) return;
        _dlBattleSteps++;
        bool? f = _battle.Fight;
        if (f == null || f == _dlFight) return;
        string what = _dlFight == null ? (f.Value ? "engage" : "avoid") : (f.Value ? "re-engage" : "retreat");
        _dlFight = f;
        string rule = what;
        for (int i = _log.Count - 1; i >= logMark && i >= 0; i--)
            if (_log[i].StartsWith("[海戰] ")) { rule = _log[i]; break; }
        DlRow("WAR", true, rule, $"{what} ({_dlBattleKind})", "engage|avoid", 1);
    }

    private void DlBattleEnd()
    {
        if (!_dlBattle) return;
        _dlBattle = false;
        bool won = _battleStats.Total.Won > _dlBattleWon;
        DlRow("BATTLE", true, _dlBattleKind, $"{(won ? "won" : "not won")} d{_dlBattleDay}-{_bs.ElapsedDays} fight={_dlFight?.ToString() ?? "-"}", "", _dlBattleSteps);
    }
}
