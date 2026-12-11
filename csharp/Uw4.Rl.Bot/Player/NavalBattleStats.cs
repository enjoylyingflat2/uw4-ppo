using System.Reflection;
using Uw4.Bot.Harness;
using Uw4.Core.Flow;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>Naval battle counters for SPEEDRUN_JSON (siege battles are counted apart and not in the outcome columns).</summary>
public sealed class NavalBattleStats
{
    public int Fought { get; set; }
    public int Won { get; set; }
    /// <summary>Enemy flagship panicked and left the field (Core result code 3: no victory settlement, no -2% shares).</summary>
    public int EnemyFled { get; set; }
    public int Retreated { get; set; }
    public int Lost { get; set; }
    public int Sieges { get; set; }
    public int OurSunk { get; set; }
    /// <summary>Our ships taken by boarding (sailors 0); surrendered ships come back after the battle and are counted apart.</summary>
    public int OurCaptured { get; set; }
    public int OurSurrendered { get; set; }
    public int EnemySunk { get; set; }
    /// <summary>Battles in which one of our ships touched an enemy ship (contact = boarding/ram check range).</summary>
    public int BoardingBattles { get; set; }
    public int ContactFrames { get; set; }
    /// <summary>Hull points our ships lost (sunk ships count their whole remaining hull).</summary>
    public int HullLost { get; set; }
    public long Frames { get; set; }

    internal void Add(NavalBattleStats b)
    {
        Fought += b.Fought; Won += b.Won; EnemyFled += b.EnemyFled; Retreated += b.Retreated; Lost += b.Lost; Sieges += b.Sieges;
        OurSunk += b.OurSunk; OurCaptured += b.OurCaptured; OurSurrendered += b.OurSurrendered; EnemySunk += b.EnemySunk;
        BoardingBattles += b.BoardingBattles; ContactFrames += b.ContactFrames; HullLost += b.HullLost; Frames += b.Frames;
    }
}

/// <summary>
/// Watches every battle frame through Core's RuleContext.BattleStepObserver (read-only: ship states and positions) and
/// classifies the battle when the runner sees the battle screen close. Outcome from the last frame
/// (NavalBattleRules.Loop.cs StepAfterContact): our flagship sunk/taken = lost; an enemy flagship sunk or taken = won
/// (Retreat.cs CheckFlagshipSunkOutcome, Contact.cs CheckCaptures); an enemy flagship in state 6 = fled; no enemy left = won;
/// otherwise the boundary ended it (Retreat.cs CheckBoundary) = retreated.
/// </summary>
public sealed class NavalBattleTracker
{
    private readonly BotSession _bs;
    private readonly int[] _state = new int[20], _side = new int[4], _dur = new int[20], _startDur = new int[20], _sailors = new int[20], _ship = new int[20], _type = new int[5];
    private bool _open, _siege, _contact;
    private int _contactFrames;
    private long _frames;

    public NavalBattleTracker(BotSession bs) => _bs = bs;

    public NavalBattleStats Total { get; } = new();
    public SortedDictionary<int, NavalBattleStats> ByPhase { get; } = new();

    /// <summary>Hooks Observe into the session's rule context (GameSession keeps it private; same reflection as PhaseSnapshot).</summary>
    public void Attach(GameSession s)
    {
        object ctx = typeof(GameSession).GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(s)!;
        ((RuleContext)ctx).BattleStepObserver = Observe;
    }

    private void Observe()
    {
        World w = _bs.World;
        if (!_open)
        {
            _open = true;
            _siege = w.UnderFireTownId != Uw4Constants.NO_TOWN;
            _contact = false;
            _contactFrames = 0;
            _frames = 0;
            for (int i = 0; i < 20; i++) _startDur[i] = w.MobileShips[i].ShipSlot == Uw4Constants.NO_SHIP ? 0 : w.MobileShips[i].Durability;
            for (int i = 0; i < 5; i++) _type[i] = w.MobileShips[i].ShipSlot < w.Ships.Length ? w.Ships[w.MobileShips[i].ShipSlot].ShipTypeId : -1;
        }
        _frames++;
        for (int p = 0; p < 4; p++) _side[p] = w.BattleParticipantSlots[p].Side;
        bool touch = false;
        for (int i = 0; i < 20; i++)
        {
            MobileShip ms = w.MobileShips[i];
            _ship[i] = ms.ShipSlot;
            _state[i] = ms.BattleState;
            _dur[i] = ms.Durability;
            _sailors[i] = ms.SailorCount;
            if (i >= 5 || !Alive(ms)) continue;
            for (int j = 5; j < 20 && !touch; j++)
            {
                if (_side[j / 5] is not (2 or 3) || !Alive(w.MobileShips[j])) continue;
                MobileShip e = w.MobileShips[j];
                if (NavalBattleRules.ShipsInContact(e.FinePosX - ms.FinePosX, e.FinePosY - ms.FinePosY, Code(ms.ShipSlot), Code(e.ShipSlot))) touch = true;
            }
        }
        if (touch) { _contact = true; _contactFrames++; }
    }

    private static bool Alive(MobileShip ms) => ms.ShipSlot != Uw4Constants.NO_SHIP && ms.BattleState is not (4 or 5 or 6);

    private int Code(int shipSlot)
    {
        var texts = _bs.Data.Texts;
        int type = shipSlot < 100 ? _bs.World.Ships[shipSlot].ShipTypeId : shipSlot - 100 < texts.Battle.NpcShips.Count ? texts.Battle.NpcShips[shipSlot - 100].ShipTypeId : 40;
        var r2 = texts.Battle.HitRadius2BySizeClass;
        return texts.ShipSizeClass.TryGetValue(type, out int sc) && sc < r2.Count ? r2[sc] : 121;
    }

    /// <summary>Battle screen closed: classify the last frame, add to the totals, return a log line (null if no frame was seen).</summary>
    public string? Finish(int phase)
    {
        if (!_open) return null;
        _open = false;
        var b = new NavalBattleStats { Frames = _frames };
        string outcome;
        bool Enemy(int i) => _side[i / 5] is 2 or 3 && _ship[i] != Uw4Constants.NO_SHIP;
        if (_siege) { b.Sieges = 1; outcome = "siege"; }
        else
        {
            b.Fought = 1;
            bool anyEnemy = Enumerable.Range(5, 15).Any(i => Enemy(i) && _state[i] is not (4 or 5 or 6));
            if (_state[0] is 4 or 5 || _ship[0] == Uw4Constants.NO_SHIP) { b.Lost = 1; outcome = "lost"; }
            else if (Enumerable.Range(1, 3).Any(p => Enemy(p * 5) && _state[p * 5] is 4 or 5) || !anyEnemy) { b.Won = 1; outcome = "won"; }
            else if (Enumerable.Range(1, 3).Any(p => Enemy(p * 5) && _state[p * 5] == 6)) { b.EnemyFled = 1; outcome = "fled"; }
            else { b.Retreated = 1; outcome = "retreat"; }
        }
        var lostTypes = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            if (_ship[i] == Uw4Constants.NO_SHIP || _side[0] != 0) continue;
            if (_state[i] == 5) { b.OurSunk++; lostTypes.Add($"沉#{i}型{_type[i]}"); }
            else if (_state[i] == 4 && _sailors[i] == 0) { b.OurCaptured++; lostTypes.Add($"俘#{i}型{_type[i]}"); }
            else if (_state[i] == 4) b.OurSurrendered++;
            b.HullLost += Math.Max(0, _startDur[i] - (_state[i] == 5 ? 0 : _dur[i]));
        }
        for (int i = 5; i < 20; i++) if (Enemy(i) && _state[i] == 5) b.EnemySunk++;
        b.ContactFrames = _contactFrames;
        b.BoardingBattles = _contact ? 1 : 0;
        Total.Add(b);
        if (!ByPhase.TryGetValue(phase, out NavalBattleStats? ps)) ByPhase[phase] = ps = new NavalBattleStats();
        ps.Add(b);
        return $"[海戰結果] d{_bs.ElapsedDays} P{phase} {outcome} 幀 {_frames}｜我沉 {b.OurSunk} 被俘 {b.OurCaptured} 投降 {b.OurSurrendered} 耐久損 {b.HullLost}｜敵沉 {b.EnemySunk}｜接觸幀 {_contactFrames}{(lostTypes.Count > 0 ? "｜" + string.Join(" ", lostTypes) : "")}";
    }
}
