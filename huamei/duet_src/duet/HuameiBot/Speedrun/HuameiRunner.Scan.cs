using System.Text;
using Uw4.Core.Rules;
using Uw4.Data;
using Uw4.Core.Flow;

namespace Uw4.Bot.Speedrun;

/// <summary>HM_SCAN=1: at the first Hangzhou street, dump every port's specialties (buy price, full supply, restock
/// cadence, best sell price elsewhere) so the money plan is computed from data instead of guessed.</summary>
public sealed partial class HuameiRunner
{
    private static readonly int[] RsEvery = { 0, 1, 5, 8, 17 }, RsOdd = { 2, 3, 4, 11, 14 }, RsEven = { 7, 9, 12, 15, 16, 18 }, RsQ = { 6, 10, 13 };

    private void ScanSpecialties(string path)
    {
        RuleBook r = R;
        var sb = new StringBuilder();
        sb.AppendLine("town\tname\tsea\teco\tmil\tfee\tmyshare\tslot\tcid\tgrade\tbuy\tfull\tstock\tperYear\tbestSell\tbestTown\tbestSea\tmargin\tyearValue");
        for (int t = 0; t < Uw4Constants.TOWN_COUNT; t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            var town = W.Towns[t];
            var st = W.TownStatics[t];
            for (int slot = 0; slot < 5; slot++)
            {
                int grade = r.Specialty.GetSpecialtyGrade(t, slot);
                int cid = r.Specialty.GetSpecialtyCommodity(t, slot, true);
                if (grade >= Uw4Constants.NO_SLOT || cid == Uw4Constants.NO_COMMODITY) continue;
                uint buy = r.Prices.GetBuyPrice(t, cid, grade);
                int full = (st.SpecialtySlots[slot].BaseSupply * (town.EconomyDev / 50 + 100) / 100) & 255;
                int cat = W.Commodities[cid].CategoryId;
                int perYear = RsEvery.Contains(cat) ? 12 : RsOdd.Contains(cat) || RsEven.Contains(cat) ? 6 : RsQ.Contains(cat) ? 4 : 0;
                uint best = 0; int bestT = -1;
                for (int u = 0; u < Uw4Constants.TOWN_COUNT; u++)
                {
                    if (u == t || !TownQueries.IsActive(W, u)) continue;
                    uint p = r.Prices.GetSellPrice(u, cid, grade);
                    if (p > best) { best = p; bestT = u; }
                }
                long margin = (long)best - buy;
                sb.AppendLine(string.Join('\t', t, _bs.TownName(t), st.SeaAreaId, town.EconomyDev, town.MilitaryDev, _planner.ContractFee(t), _planner.Share(t),
                    slot, cid, grade, buy, full, town.SpecialtySlots[slot].Stock, perYear, best, bestT >= 0 ? _bs.TownName(bestT) : "-",
                    bestT >= 0 ? W.TownStatics[bestT].SeaAreaId : -1, margin, margin * full * perYear));
            }
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        var sb3 = new StringBuilder("town\tname\tregion\teco\tmil\tecoStep\tmilStep\tk\tinfPer10k\tshares\n");
        for (int t = 0; t < Uw4Constants.TOWN_COUNT; t++)
        {
            if (!TownQueries.IsActive(W, t)) continue;
            var town = W.Towns[t];
            int se = _planner.InvestStep(t);
            int sm = SpeedrunGuards.IsMilitaryInvestForbidden(t) ? 0 : R.Palace.MilitaryStep(t);
            double k = (town.EconomyDev + town.MilitaryDev + 1000) / 2000.0;
            int step = sm > 0 ? Math.Min(se, sm) : se;
            sb3.AppendLine(string.Join('\t', t, _bs.TownName(t), TownQueries.RegionOf(W, t), town.EconomyDev, town.MilitaryDev, se, sm, k.ToString("F2"),
                step > 0 ? (k * 10000.0 / step).ToString("F1") : "-",
                string.Join(",", town.ForceShares.Where(f => f.ForceId != Uw4Constants.NO_FORCE).Select(f => $"{f.ForceId}:{f.SharePercent}"))));
        }
        File.WriteAllText(path + ".inv.tsv", sb3.ToString(), new UTF8Encoding(false));
        var sb2 = new StringBuilder();
        foreach (int room in new[] { 20, 3, 4, 6 })
            sb2.AppendLine($"room {room}: " + string.Join(", ", r.Deck.RankCandidates(room).Select(pid => $"#{pid} acc={r.Ability.CalcAccountingCap(pid)}")));
        sb2.AppendLine($"hero acc={r.Ability.CalcAccountingCap((int)W.ProtagonistId)} purser={r.Crew.FindFlagshipRolePerson(Uw4Constants.PURSER_FLEET_ROLE)}");
        // sell price of each traded commodity in every sea area (max over towns in the area)
        sb2.AppendLine("cid\t" + string.Join('\t', Enumerable.Range(0, 21)));
        for (int c = 0; c < W.Commodities.Length; c++)
        {
            var best = new uint[21];
            for (int u = 0; u < Uw4Constants.TOWN_COUNT; u++)
            {
                if (!TownQueries.IsActive(W, u)) continue;
                int sa = W.TownStatics[u].SeaAreaId;
                if (sa < 0 || sa > 20) continue;
                best[sa] = Math.Max(best[sa], r.Prices.GetSellPrice(u, c, 5));
            }
            sb2.AppendLine(c + "\t" + string.Join('\t', best));
        }
        File.WriteAllText(path + ".sea.tsv", sb2.ToString(), new UTF8Encoding(false));
    }
}
