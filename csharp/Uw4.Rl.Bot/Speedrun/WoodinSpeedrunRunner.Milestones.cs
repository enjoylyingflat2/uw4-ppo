using System.Collections.Generic;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>Milestone recorder (log only, no effect on play): ports, events, items, forces destroyed, phase changes.
/// Same kinds as the owner's in-game recorder, so a bot run can be compared line by line with artifacts/owner_run_1211.</summary>
public sealed partial class WoodinSpeedrunRunner
{
    private readonly List<string> _ms = new();
    private int _msEvents;
    private bool[]? _msItems;
    private bool[]? _msDead;
    private bool[]? _msWar;
    private int _msTown = -1;
    private int _msPhase = -1;

    public IReadOnlyList<string> Milestones => _ms;

    private void RecordMilestones()
    {
        if (W.Fleets.Length == 0 || W.PlayerFleetId >= W.Fleets.Length) return;
        long d = _bs.ElapsedDays;
        bool first = _msItems == null;
        _msItems ??= new bool[W.Items.Length];
        _msDead ??= new bool[W.Forces.Length];
        _msWar ??= new bool[W.Forces.Length];
        var played = _bs.Session.PlayedEvents;
        for (; _msEvents < played.Count; _msEvents++) if (!first) _ms.Add($"{d}\tevent\tE{played[_msEvents]}");
        for (int i = 0; i < _msItems.Length; i++)
            if (!_msItems[i] && (W.Items[i].Flags & 4) != 0)
            {
                _msItems[i] = true;
                if (!first) _ms.Add($"{d}\t{(i is >= 192 and <= 198 ? "proof" : "item")}\t#{i}");
            }
        for (int f = 0; f < _msDead.Length; f++)
            if (!_msDead[f] && W.Forces[f].CapitalTownId == 98)
            {
                _msDead[f] = true;
                if (!first) _ms.Add($"{d}\tforce\t#{f}");
            }
        for (int f = 0; f < _msWar.Length; f++)
            if (AtWar(f) != _msWar[f])
            {
                _msWar[f] = !_msWar[f];
                _ms.Add($"{d}\t{(_msWar[f] ? "war" : "peace")}\t#{f}");
            }
        if (_phase != _msPhase) { _msPhase = _phase; _ms.Add($"{d}\tphase\tP{_phase} gold={_bs.Gold}"); }
        int town = _bs.CurrentTown;
        if (town != _msTown)
        {
            _msTown = town;
            if (town != Uw4Constants.NO_TOWN) _ms.Add($"{d}\tport\t{_bs.TownName(town)}(#{town}) gold={_bs.Gold}");
        }
    }
}
