using Uw4.Bot.Harness;
using Uw4.Core.Rules;
using Uw4.Core.Sailing;
using Uw4.Data;

namespace Uw4.Bot.Nav;

public sealed partial class SeaNavigator
{
    /// <summary>Diagnostic: UW4SR_SAIL_LOG=1 writes one [航速] line per day at sea (mode, speeds, sail trim, deck).</summary>
    internal static readonly bool SailLog = Environment.GetEnvironmentVariable("UW4SR_SAIL_LOG") == "1";

    private long _sailLogDay = -1;
    private int _sailLogX, _sailLogY, _trackX = -1, _trackY;
    private double _trackPx;

    /// <summary>
    /// SAIL_FIX: heading near the coast. Steering straight at the waypoint into the wind gives 36～105 px/day (Thrust's head-wind cut);
    /// a tack 30～90° off it often makes 150+ toward the waypoint. Pick the best velocity made good among headings whose next 48px are
    /// sea and that Core will not stop on the shore; keep the current tack while it is within 85% of the best (each turn costs ticks),
    /// and go straight when that is at least half the best (0.8 took fewer tacks: Luanda -> Cape Town 61 sea days, 0.5: 41).
    /// </summary>
    // UW4SR_COAST_DIRECT: go straight near the coast when the direct heading makes at least this share of the best tack (default 0.5).
    private static readonly double CoastDirect = double.TryParse(Environment.GetEnvironmentVariable("UW4SR_COAST_DIRECT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cd) ? cd : 0.5;

    private int CoastalHeading(int x, int y, int desired)
    {
        double direct = EstimateSpeed(desired, x, y), bestV = direct, lastV = -1;
        int best = desired;
        for (int off = -64; off <= 64; off += 8)
        {
            if (off == 0) continue;
            int h = (desired + off) & 255;
            int tx = x + Sail.Dir(h) * 48 / 256, ty = y - Sail.Dir((h + 64) & 255) * 48 / 256;
            if (!Map.LineClear((x, y), (tx, ty)) || !HeadingClear(x, y, h)) continue;
            double v = EstimateSpeed(h, x, y) * Math.Cos(off * Math.PI / 128);
            if (v > bestV)
            {
                bestV = v;
                best = h;
            }
            if (_lastChosen >= 0 && Math.Abs(SignedAngle(h - _lastChosen)) <= 4) lastV = Math.Max(lastV, v);
        }
        if (direct >= bestV * CoastDirect) return desired;
        if (lastV >= bestV * 0.85) best = _lastChosen;
        if (best != desired) TackChoices++;
        return best;
    }

    /// <summary>
    /// SAIL_FIX: is steering by hand from port <paramref name="from"/> to <paramref name="to"/> clearly faster than Core's auto-move?
    /// Auto-move: each route segment at SailingRules.AutoSailBudget (crew of the first three cabins + helm + surveyor, 4 px/tick at least,
    /// whatever the wind). By hand: the A* path at the best velocity made good on each 200px piece (any tack), times the share of it the
    /// bot really makes (rich s31: 0.8 in open water, 0.5 near the coast).
    /// </summary>
    public bool ManualFaster(int from, int to, out double autoDays, out double manualDays)
    {
        autoDays = manualDays = 0;
        SailingRules s = Sail;
        if (s.AutoSailPath(from, to) is not { Count: > 0 } routes) return false;
        var pts = new List<(int X, int Y)> { (W.TownStatics[from].SeaEntryX, W.TownStatics[from].SeaEntryY) };
        int at = from;
        foreach (SailRoute r in routes)
        {
            bool reversed = r.StartTownId != r.EndTownId && at == r.EndTownId;
            pts.AddRange(reversed ? r.Waypoints.Reverse() : r.Waypoints);
            at = reversed ? r.StartTownId : r.EndTownId;
            pts.Add((W.TownStatics[at].SeaEntryX, W.TownStatics[at].SeaEntryY));
        }
        double autoTicks = 0;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            double len = PassMap.PixelDistance(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y);
            autoTicks += len / Math.Max(4, s.AutoSailBudget(s.DirectionTo(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y), pts[i].X, pts[i].Y));
        }
        (int ex, int ey) = DockApproach(to);
        if (Map.FindPath(pts[0].X, pts[0].Y, ex, ey) is not { Count: > 0 } path) return false;
        path.Insert(0, pts[0]);
        double manualTicks = 0;
        for (int i = 0; i + 1 < path.Count; i++)
        {
            double len = PassMap.PixelDistance(path[i].X, path[i].Y, path[i + 1].X, path[i + 1].Y);
            int pieces = Math.Max(1, (int)Math.Ceiling(len / 200));
            int bearing = s.DirectionTo(path[i].X, path[i].Y, path[i + 1].X, path[i + 1].Y);
            for (int k = 0; k < pieces; k++)
            {
                int mx = path[i].X + (int)(PassMap.WrapDx(path[i + 1].X - path[i].X) * (k + 0.5) / pieces);
                int my = path[i].Y + (int)((path[i + 1].Y - path[i].Y) * (k + 0.5) / pieces);
                double pxTick = BestVmg(bearing, mx, my) / Uw4Constants.FINE_SCALE * (OpenWater(mx, my) ? 0.8 : 0.5);
                manualTicks += len / pieces / Math.Max(0.5, pxTick);
            }
        }
        autoDays = autoTicks / BotSession.TicksPerDay;
        manualDays = manualTicks / BotSession.TicksPerDay;
        return manualTicks < autoTicks * 0.9;
    }

    /// <summary>Inside Core's dock ring of the town (SailingRules.ScanNearbyPort: centre MapX/Y + 24 major / 16 other, radius offset + 16).</summary>
    private bool InDockRing(int town, int x, int y)
    {
        TownStatic st = W.TownStatics[town];
        int off = st.IsMajorPort ? 24 : 16;
        return PassMap.PixelDistance(x, y, st.MapX + off, st.MapY + off) <= off + 16;
    }

    /// <summary>px/day from a speed in fine px/tick.</summary>
    private static double PxDay(double finePerTick) => finePerTick / Uw4Constants.FINE_SCALE * BotSession.TicksPerDay;

    /// <summary>Best velocity made good toward bearing over headings within ±64 (fine px/tick, no land check).</summary>
    private double BestVmg(int bearing, int x, int y)
    {
        double best = 0;
        for (int off = -64; off <= 64; off += 4)
            best = Math.Max(best, EstimateSpeed((bearing + off) & 255, x, y) * Math.Cos(off * Math.PI / 128));
        return best;
    }

    private void LogSailDay(int x, int y)
    {
        if (_trackX >= 0) _trackPx += PassMap.PixelDistance(_trackX, _trackY, x, y);
        (_trackX, _trackY) = (x, y);
        if (_bs.ElapsedDays == _sailLogDay || _log.Count >= 60000) return;
        double track = _trackPx / Math.Max(1, _bs.ElapsedDays - _sailLogDay);
        _trackPx = 0;
        double moved = _sailLogDay >= 0 ? PassMap.PixelDistance(_sailLogX, _sailLogY, x, y) / Math.Max(1, _bs.ElapsedDays - _sailLogDay) : 0;
        _sailLogDay = _bs.ElapsedDays;
        (_sailLogX, _sailLogY) = (x, y);
        RuleBook rb = _q.For(W);
        SailingRules s = rb.Sailing;
        string dest = Destination?.TownId is int dt ? _bs.TownName(dt) : Destination != null ? $"({Destination.X},{Destination.Y})" : "-";
        string mode, speeds;
        if (s.AutoSailRoute is SailRoute route)
        {
            (int nx, int ny) = s.AutoNode(route, _bs.PlayerFleet.AutoSailWaypointIndex);
            int bearing = s.DirectionTo(x, y, nx, ny);
            mode = "A";
            speeds = $"auto {s.AutoSailBudget(bearing, x, y) * BotSession.TicksPerDay} manualVmg {PxDay(BestVmg(bearing, x, y)):F0} base {AutoBase(bearing, x, y)}";
        }
        else
        {
            int h = FlagHeading();
            int bearing = Destination != null ? s.DirectionTo(x, y, Destination.X, Destination.Y) : h;
            mode = "M";
            speeds = $"bestAtHeading {PxDay(EstimateSpeed(h, x, y)):F0} vmgToDest {PxDay(BestVmg(bearing, x, y)):F0} sail {W.PlayerFleetSailAngle}/{BestSailAngle(h, x, y)} half {(W.PlayerFleetNavControlFlags & 1)} open {(OpenWater(x, y) ? 1 : 0)} tackleg {(_tackHeading >= 0 ? 1 : 0)} unfreeze {(W.WorldTick < _unfreezeUntil ? 1 : 0)}";
        }
        _log.Add($"[航速] d{_bs.ElapsedDays} {mode} ({x},{y}) → {dest} moved {moved:F0} track {track:F0} {speeds} fat {_bs.PlayerFleet.Fatigue} sd {SailableDays()} deck {DeckSummary()}");
    }

    /// <summary>AutoSailBudget's sail term and mast count (budget = statSum × base / 400 / (masts + 2), at least 4 px/tick).</summary>
    private string AutoBase(int heading, int x, int y)
    {
        RuleBook rb = _q.For(W);
        long f = 0, m = 0, mz = 0, l = 0;
        int wsum = 0;
        for (int k = 0; k < _bs.PlayerFleet.ShipInstanceIds.Length; k++)
        {
            byte id = _bs.PlayerFleet.ShipInstanceIds[k];
            if (id == Uw4Constants.NO_SHIP) continue;
            int w = k == 0 ? 2 : 1;
            SailPower p = rb.Ships.SailPower(W.Ships[id]);
            f += p.Front * w; m += p.Main * w; mz += p.Mizzen * w; l += p.Lateen * w; wsum += w;
        }
        if (wsum == 0) return "-";
        int sq = (int)(f / wsum) + (int)(m / wsum), la = (int)(l / wsum) + (int)(mz / wsum);
        int d = (rb.Sailing.ConditionsAt(x, y).WindAngle - heading) & 255;
        int b = d is >= 96 and <= 160 ? la / 24 + sq / 40 : la / 16 + sq / 8;
        Ship flag = W.Ships[_bs.PlayerFleet.ShipInstanceIds[0]];
        int masts = Enumerable.Range(0, 3).Count(p => (flag.SailConfig[p] & 1) != 0);
        return $"{b}/m{masts}";
    }

    /// <summary>Flagship deck: filled/total of main-sail (0), surveyor (3), helm (4) cabins, and the auto-move crew stat sum.</summary>
    private string DeckSummary()
    {
        byte flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP) return "-";
        byte[] rooms = W.Ships[flagId].RoomTypes;
        int Count(int room, bool filled) => Enumerable.Range(0, Math.Min(rooms.Length, W.FlagshipCabinPersonIds.Length))
            .Count(k => rooms[k] == room && (!filled || W.FlagshipCabinPersonIds[k] != Uw4Constants.NO_PERSON));
        RuleBook rb = _q.For(W);
        int stat = 0;
        for (int k = 0; k < 3; k++) stat += rb.Ability.GetPersonStat(W.FlagshipCabinPersonIds[k], 2, 0, 0);
        stat += rb.Ability.GetRoleStat(6, 2, 0) + rb.Ability.GetRoleStat(4, 3, 0);
        string cabins = string.Join(",", Enumerable.Range(0, Math.Min(rooms.Length, W.FlagshipCabinPersonIds.Length))
            .Where(k => W.FlagshipCabinPersonIds[k] != Uw4Constants.NO_PERSON)
            .Select(k => $"{rooms[k]}:{W.FlagshipCabinPersonIds[k]}={rb.Ability.GetPersonStat(W.FlagshipCabinPersonIds[k], 2, 0, 0)}"));
        return $"sail{Count(0, true)}/{Count(0, false)} surv{Count(3, true)}/{Count(3, false)} helm{Count(4, true)}/{Count(4, false)} autoStat {stat} cabins {cabins}";
    }
}
