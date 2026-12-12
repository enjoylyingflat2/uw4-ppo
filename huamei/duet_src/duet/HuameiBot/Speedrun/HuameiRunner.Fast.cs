namespace Uw4.Bot.Speedrun;

using System;
using Uw4.Core;

// claude line: fast flagship. Manual sailing reads only the flagship's sails; a type-7 three-master with
// all-lateen rig [13,13,13] averages ~41 days per port pair vs ~59 for the lateen junk (route matrices in
// uw4-ppo huamei/notes). Malacca (47) builds type 7 from day 0 and sits on the E141 leg, so no detour.
public sealed partial class HuameiRunner
{
    private static readonly int FastShip = EnvInt("HM_FASTSHIP", 0);          // 1 = build at Malacca before E141
    private static readonly int FastShipTown = EnvInt("HM_FAST_TOWN", 47);
    private static readonly int FastShipType = EnvInt("HM_FAST_TYPE", 7);
    private static readonly byte[] FastRig = { 13, 13, 13 };

    private int FastShipId(int type = -1) => ShipIds().FirstOrDefault(i => W.Ships[i].ShipTypeId == (type < 0 ? FastShipType : type), -1);
    private bool HaveFastFlag(int type = -1) => ShipIds().FirstOrDefault(-1) is int f && f >= 0 && W.Ships[f].ShipTypeId == (type < 0 ? FastShipType : type);
    private bool FastCap => FastShip == 1 && !HaveFastFlag();   // keep a fleet slot free until the fast flagship is in

    private RouteStep FastShipStep() => FastShipStepAt(FastShipTown, FastShipType);

    private RouteStep FastShipStepAt(int FastShipTown, int FastShipType, Func<bool>? skip = null) => new(
        $"{_bs.TownName(FastShipTown)}造 {FastShipType} 型快船當旗艦", () => HaveFastFlag(FastShipType) || (skip?.Invoke() ?? false), _ => FastShipTown,
        (here, o) =>
        {
            if (here != FastShipTown) return;
            int id = FastShipId(FastShipType);
            if (id < 0)
            {
                Note($"[FAST] d{_bs.ElapsedDays} buy type 7, ships {_bs.ShipCount}, gold {_bs.Gold:N0}");
                o.Add(NewOrder(here, OrderKind.BuyNewShip, $"buy type {FastShipType} (fast flagship)", targetShipId: FastShipType, reserveGold: 6_000));
                return;
            }
            var sh = W.Ships[id];
            if (!sh.SailConfig.Take(3).SequenceEqual(FastRig))
            {
                Note($"[FAST] d{_bs.ElapsedDays} rig #{id} [{string.Join(",", sh.SailConfig)}] -> 13,13,13");
                o.Add(NewOrder(here, OrderKind.RemodelShip, $"fast flagship sails #{id}", targetShipId: id, desiredSails: FastRig));
                return;
            }
            if (sh.SailorCount < R.Ships.RequiredCrew(sh))
            {
                o.Add(NewOrder(here, OrderKind.RecruitSailors, "crew fast flagship", allowTreatAll: true));
                return;
            }
            Note($"[FAST] d{_bs.ElapsedDays} appoint protagonist to #{id}");
            o.Add(NewOrder(here, OrderKind.AppointCaptain, $"flagship #{id}", targetShipId: id));
        },
        NeedGold: () => FastShipId(FastShipType) >= 0 ? 8_000 : 30_000);
}
