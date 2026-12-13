using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

// claude line: remove a house by squeezing its shares (stay at war; commercial/military investment beyond the
// free shares comes out of an at-war owner). Core CheckLostTown: a force whose share hits 0 in a town is checked;
// 0 towns left -> dissolve; 1 town left and treasury < 1000 -> sell-ship rescue, else dissolve. The capital keeps
// a floor = active fleet count (%). HM_SQUEEZE=<force> inserts the step after the first econ step and turns truce off.
public sealed partial class HuameiRunner
{
    private static readonly int SqueezeForce = EnvInt("HM_SQUEEZE", -1);
    private static readonly int SqueezeKeep = EnvInt("HM_SQUEEZE_KEEP", 6_000);

    private int ShareOf(int town, int force) => W.Towns[town].ForceShares.Where(s => s.ForceId == force).Sum(s => (int)s.SharePercent);
    private bool ForceGone(int force) => W.Forces[force].CapitalTownId == Uw4Constants.NO_TOWN;
    private int[] ForceTowns(int force) => Enumerable.Range(0, Math.Min(W.Towns.Length, 97)).Where(t => ShareOf(t, force) > 0).ToArray();
    private int SqueezeFloor(int force, int town) => W.Forces[force].CapitalTownId == town ? HouseFleets(force).Count() : 0;

    private string SqueezeState(int force)
        => ForceGone(force) ? $"F{force} DISSOLVED" :
           $"F{force} treasury {W.Forces[force].TreasuryGold:N0} cap T{W.Forces[force].CapitalTownId} fleets {HouseFleets(force).Count()} towns {string.Join(" ", ForceTowns(force).Select(t => $"T{t}:{ShareOf(t, force)}(me{_planner.Share(t)})"))} war={AtWar(force)}";

    private RouteStep SqueezeStep(int force) => new(
        $"擠股移除勢力 #{force}", () => ForceGone(force) || ForceTowns(force).All(t => ShareOf(t, force) <= SqueezeFloor(force, t)),
        here =>
        {
            var towns = ForceTowns(force).Where(t => ShareOf(t, force) > SqueezeFloor(force, t)).ToArray();
            if (towns.Length == 0) return -1;
            if (_bs.Gold < SqueezeKeep + 20_000) return -1;   // trade first
            return towns.OrderBy(t => t == W.Forces[force].CapitalTownId ? 1 : 0).ThenBy(t => _planner.Share(t) > 0 ? 0 : 1).First();
        },
        (here, o) =>
        {
            Note($"[SQZ] d{_bs.ElapsedDays} at {_bs.TownName(here)} gold {_bs.Gold:N0} | {SqueezeState(force)}");
            if (ShareOf(here, force) <= SqueezeFloor(force, here)) return;
            if (_planner.Share(here) <= 0)
            {
                o.Add(NewOrder(here, OrderKind.ContractTown, $"squeeze open {_bs.TownName(here)}", maxBags: ContractBags, reserveGold: SqueezeKeep));
                return;
            }
            var pl = InvestPlan(here, Math.Max(0, (long)_bs.Gold - SqueezeKeep));
            if (pl.Eco > 0) o.Add(NewOrder(here, OrderKind.InvestEco, $"squeeze F{force}", maxBags: pl.Eco, reserveGold: SqueezeKeep));
            if (pl.Mil > 0) o.Add(NewOrder(here, OrderKind.InvestMil, $"squeeze F{force}", maxBags: pl.Mil, reserveGold: SqueezeKeep));
        },
        Live: true, Econ: false);

    private long _sqzLastMonth = -1;
    private void SqueezeMonthly()
    {
        if (_inTitle) return;
        long m = _bs.ElapsedDays / 5;
        if (m == _sqzLastMonth) return;
        _sqzLastMonth = m;
        {
            var hp = W.GetPerson((int)W.ProtagonistId);
            foreach (int hf in new[] { 4, 19, 12, 16 })
                if (!Gone(hf) && (AtWar(hf) || _houseSqueezed.Contains(hf) || _openNeeded.Contains(hf)))
                    Note($"[HSHARE] d{_bs.ElapsedDays} #{hf} war {AtWar(hf)} " + string.Join(" ", HouseTownsB(hf).Select(t => $"T{t}:me{ShareOf(t, 3)}/h{ShareOf(t, hf)}/u{Unoccupied(t)}")));
            if (_bs.ElapsedDays < 6 && Environment.GetEnvironmentVariable("HM_ITEMPROBE") is { Length: > 0 } ip)
                foreach (int iid in ip.Split(',').Select(int.Parse)) Note($"[ITEMP] #{iid} home {W.Items[iid].HomeTownId} flags {W.Items[iid].Flags}");
            if (_bs.ElapsedDays < 6 || Played(263) && !Played(264)) Note($"[ITEM4] d{_bs.ElapsedDays} home {W.Items[4].HomeTownId} flags {W.Items[4].Flags} fin {W.Commodities[21].TradeFlags} sevy {W.Persons[25].ForceId}/{W.Persons[25].State} al {W.Persons[20].ForceId}/{W.Persons[20].State} aboard {R.Crew.IsPlayerFleetMember(25)}/{R.Crew.IsPlayerFleetMember(20)} alFleets [{string.Join(",", Enumerable.Range(0, W.Fleets.Length).Where(i => W.Fleets[i].CommanderPersonId == 20).Select(i => $"{i}:{W.Fleets[i].NavigationFlags}"))}] alShips [{string.Join(",", Enumerable.Range(0, W.Ships.Length).Where(i => W.Ships[i].CaptainPersonId == 20))}] cabins [{string.Join(",", W.FlagshipCabinPersonIds)}]");
            Note($"[MET] d{_bs.ElapsedDays} " + string.Join(" ", new[] { 4, 12, 16, 19 }.Select(f => $"#{f}:{(W.Forces[f].LeaderPersonId < 235 ? W.GetPerson(W.Forces[f].LeaderPersonId).TalkMark : -1)}/{W.Forces[f].TreasuryGold / 1000}k/" + string.Join(",", HouseTownsB(f).Select(t => ShareOf(t, f))))));
            Note($"[LV-M] d{_bs.ElapsedDays} hero sea {AbilityRules.ExpLevel(hp.SeaExp)} trade {AbilityRules.ExpLevel(hp.TradeExp)} scheme {R.Ability.GetPersonStat((int)W.ProtagonistId, 8, 19, 0)} #13 scheme {R.Ability.GetPersonStat(13, 8, 19, 0)} gold {_bs.Gold:N0}");
        }
        if (SqueezeForce < 0) return;
        Note($"[SQZ-M] d{_bs.ElapsedDays} {SqueezeState(SqueezeForce)} | me gold {_bs.Gold:N0} eaInf {Influence(5)}");
    }
}
