using Uw4.Bot.Harness;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Quest;

/// <summary>某港可用來衝大海域勢力值的投資機會。</summary>
public sealed record InfluenceOption(int Town, int FreePoints, double GoldPerPoint, double InfluencePerPoint, bool NeedContract, bool UseMilitary)
{
    /// <summary>每 1 點勢力值的成本（金）。</summary>
    public double GoldPerInfluence => GoldPerPoint / Math.Max(0.01, InfluencePerPoint);

    public double MaxInfluence => FreePoints * InfluencePerPoint;
}

/// <summary>
/// 大海域勢力值規劃（Phase 3.5 BuildInfluenceGoal）：Core 的公式（TownShareRules.ApplySideEffects）——玩家佔有率每增加 1 點，
/// 該港所在大海域的勢力值 ＋(經濟＋武裝＋1000)/2000；增加的佔有率只能來自「沒人佔的百分比」或交戰中的勢力（一般投資 apply_diplo＝false）。
/// 取得佔有率的方法：沒有佔有率時到王宮／總督府簽合約（一袋＝(經濟＋武裝)/4 金＝1 點）；有了之後交易所商業投資（一袋＝經濟/2）
/// 或王宮軍事投資（一袋＝武裝/2；拉斐爾再打折）。每次最多 20 袋、過 1 天。
/// 所以「每點勢力值的成本」＝每袋金額 ÷ (k/2000)，在目標海域挑成本最低、還有空額的港集中灌，而不是路過每港灑幾千塊。
/// 另外：遺跡首次發現、海上探索取得寶物、海戰勝利、公會委託也加勢力值（由其他葉子自然帶到）。
/// </summary>
public sealed class InfluencePlanner
{
    private readonly BotSession _bs;

    public InfluencePlanner(BotSession bs)
    {
        _bs = bs;
    }

    private World W => _bs.World;
    private RuleBook R => _bs.Queries.For(W);

    /// <summary>最近一次算投資金額的說明（日誌用）。</summary>
    public static string LastNote { get; private set; } = "";

    public int Current(int region) => region is >= 0 and < 7 ? W.Forces[W.PlayerForceId].SeaAreaInfluence[region] : 0;

    /// <summary>該海域勢力值最高的其他勢力（「第一名」條件用）。</summary>
    public int BestOther(int region)
    {
        int best = 0;
        for (int f = 0; f < Math.Min(24, W.Forces.Length); f++)
        {
            if (f == W.PlayerForceId || W.Forces[f].CapitalTownId == Uw4Constants.NO_TOWN) continue;
            best = Math.Max(best, W.Forces[f].SeaAreaInfluence[region]);
        }
        return best;
    }

    private int DiploState(int a, int b)
    {
        if (a == b) return 0;
        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        return hi < W.Forces[lo].DiplomaticStates.Length ? W.Forces[lo].DiplomaticStates[hi] : 0;
    }

    /// <summary>港 t 此刻能用投資拿到的佔有率點數（空額＋交戰勢力可擠的部分）與每點成本。不能投資回 null。</summary>
    public InfluenceOption? Option(int t)
    {
        if (t >= Uw4Constants.TOWN_COUNT || t >= W.Towns.Length || !TownQueries.IsActive(W, t)) return null;
        Town town = W.Towns[t];
        int me = W.PlayerForceId;
        int mine = 0, occupied = 0, squeeze = 0;
        bool emptySlot = false;
        foreach (TownForceShare s in town.ForceShares)
        {
            if (s.ForceId == Uw4Constants.NO_FORCE) { emptySlot = true; continue; }
            occupied += s.SharePercent;
            if (s.ForceId == me) { mine += s.SharePercent; continue; }
            if (s.SharePercent >= 100) return null; // 他方獨佔：合約、投資都不收
            if (DiploState(me, s.ForceId) == 2) squeeze += s.SharePercent;
        }
        if (mine == 0 && !emptySlot) return null;
        int free = Math.Max(0, 100 - occupied) + squeeze;
        free = Math.Min(free, 100 - mine);
        if (free <= 0) return null;
        bool exchange = (town.FacilityBitmask & (1u << 1)) != 0;
        bool palace = (town.FacilityBitmask & ((1u << 6) | (1u << 7))) != 0;
        double k = town.EconomyDev + town.MilitaryDev + 1000;
        double inf = k / 2000.0;
        if (mine == 0)
        {
            if (!palace) return null;
            // Phase 4.0：合約要「總佔有率 < 100」（PalaceRules.ExecuteContract 否則說 1343 沒有餘地）——交戰中勢力的份額只能投資擠、不能靠合約進場。
            // 3.9 把這種港當成可簽約，拉斐爾在休達「簽約」8 次、每次進總督府都被拒，海域 1 第一名永遠「沒有進展」。
            if (!Uw4.Bot.Player.Phase40Flags.P40Off && occupied >= 100) return null;
            return new InfluenceOption(t, free, Math.Max(1, R.Palace.MinContractFee(t)), inf, true, false);
        }
        double eco = exchange ? Math.Max(1, R.Investment.CalcInvestRange(t, 0)) : double.MaxValue;
        double mil = palace ? Math.Max(1, R.Palace.MilitaryStep(t)) : double.MaxValue;
        if (eco == double.MaxValue && mil == double.MaxValue) return null;
        bool useMil = mil < eco;
        return new InfluenceOption(t, free, useMil ? mil : eco, inf, false, useMil);
    }

    /// <summary>目標海域的投資機會（依每點勢力值成本排序）。</summary>
    public List<InfluenceOption> Options(int region)
    {
        var list = new List<InfluenceOption>();
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t) || TownQueries.RegionOf(W, t) != region) continue;
            if (Option(t) is InfluenceOption o) list.Add(o);
        }
        return list.OrderBy(o => o.GoldPerInfluence).ToList();
    }

    /// <summary>
    /// Phase 4.1e 獨佔區靠發展度衝勢力值（TownEconomyRules.cs:560）：月底發展度每增加 totalGain，
    /// 該港大海域勢力值＋(佔有率×totalGain)÷2000。當整個海域已被我方 100% 獨佔（Options 空了，例：非洲 1289＜2000）時，
    /// 投資商業／武裝推高發展度，就能用現金直接把勢力值推過 2000！（發展度越低的港每點越便宜，100% 獨佔港單價再減半）。
    /// </summary>
    public List<(int Town, bool UseMil, int Dev, long StepGold)> DevOptions(int region)
    {
        var list = new List<(int Town, bool UseMil, int Dev, long StepGold)>();
        int me = W.PlayerForceId;
        for (int t = 0; t < Math.Min(Uw4Constants.TOWN_COUNT, W.Towns.Length); t++)
        {
            if (!TownQueries.IsActive(W, t) || TownQueries.RegionOf(W, t) != region) continue;
            Town town = W.Towns[t];
            if ((town.TownFlags & 4) != 0) continue; // 怒氣港不靠
            int mine = town.ForceShares.Where(s => s.ForceId == me).Sum(s => s.SharePercent);
            if (mine < 50) continue;
            bool exchange = (town.FacilityBitmask & (1u << 1)) != 0;
            bool palace = (town.FacilityBitmask & ((1u << 6) | (1u << 7))) != 0;
            bool canEco = exchange && town.EconomyDev < 8500 && town.EconomyInvestAccum < 250000;
            bool canMil = palace && town.MilitaryDev < 8500 && town.MilitaryInvestAccum < 250000;
            if (!canEco && !canMil) continue;
            bool useMil = canMil && (!canEco || town.MilitaryDev < town.EconomyDev);
            int dev = useMil ? town.MilitaryDev : town.EconomyDev;
            long step = useMil ? Math.Max(1, R.Palace.MilitaryStep(t)) : Math.Max(1, (int)R.Investment.CalcInvestRange(t, 0));
            list.Add((t, useMil, dev, step));
        }
        return list.OrderBy(x => x.Dev).ThenBy(x => x.StepGold).ToList();
    }

    /// <summary>在已獨佔／高佔有率港投資商業或武裝以拉升月底發展度與大海域勢力值。</summary>
    public void DevSteps(int town, string why, Func<long> budget, List<QuestPortStep> steps)
    {
        Town t = W.Towns[town];
        if ((t.TownFlags & 4) != 0) return;
        int mine = t.ForceShares.Where(s => s.ForceId == W.PlayerForceId).Sum(s => s.SharePercent);
        if (mine < 50) return;
        int palace = (t.FacilityBitmask & (1u << 6)) != 0 ? 6 : (t.FacilityBitmask & (1u << 7)) != 0 ? 7 : -1;
        bool exchange = (t.FacilityBitmask & (1u << 1)) != 0;
        if (exchange && t.EconomyDev < 8500 && t.EconomyInvestAccum < 250000)
        {
            steps.Add(new QuestPortStep(QuestStepKind.InvestEco, 1, "商業發展衝勢力值：" + why, ItemId: 2001)
            {
                AmountNow = () =>
                {
                    if (W.Towns[town].EconomyInvestAccum >= 250000) return 0;
                    int s = Math.Max(1, (int)R.Investment.CalcInvestRange(town, 0));
                    int bags = (int)Math.Min(20, budget() / s);
                    return bags <= 0 ? 0 : bags * s;
                }
            });
        }
        if (palace >= 0 && t.MilitaryDev < 8500 && t.MilitaryInvestAccum < 250000)
        {
            steps.Add(new QuestPortStep(QuestStepKind.InvestMil, palace, "軍事發展衝勢力值：" + why, ItemId: 2002)
            {
                AmountNow = () =>
                {
                    if (W.Towns[town].MilitaryInvestAccum >= 250000) return 0;
                    int s = Math.Max(1, R.Palace.MilitaryStep(town));
                    int bags = (int)Math.Min(20, budget() / s);
                    return bags <= 0 ? 0 : bags * s;
                }
            });
        }
    }

    /// <summary>補足 need 點勢力值估計要花多少（照便宜的先買）；海域的空額不夠時回傳能買到的部分與總額。</summary>
    public (long Gold, double Reachable) Estimate(int region, int need)
    {
        double got = 0;
        long gold = 0;
        foreach (InfluenceOption o in Options(region))
        {
            if (got >= need) break;
            double take = Math.Min(o.MaxInfluence, need - got);
            gold += (long)(take * o.GoldPerInfluence);
            got += take;
        }
        return (gold, got);
    }

    /// <summary>
    /// 本港的主線投資步驟：沒有佔有率先簽約（一次最多 20 袋），之後重複「軍事或商業投資」直到空額用完或預算花完（每一步到時再算金額）。
    /// </summary>
    public void Steps(int town, string why, Func<long> budget, List<QuestPortStep> steps, int maxActions = 8)
    {
        InfluenceOption? o = Option(town);
        if (o == null) return;
        Town t = W.Towns[town];
        int palace = (t.FacilityBitmask & (1u << 6)) != 0 ? 6 : (t.FacilityBitmask & (1u << 7)) != 0 ? 7 : -1;
        int actions = Math.Min(maxActions, (o.FreePoints + 19) / 20 + (o.NeedContract ? 1 : 0));
        for (int i = 0; i < actions; i++)
        {
            int idx = i;
            Func<QuestStepKind, int> amountNow = kind =>
            {
                InfluenceOption? cur = Option(town);
                if (cur == null) { LastNote = "Option=null"; return 0; }
                long b = budget();
                int stepGold = kind switch
                {
                    QuestStepKind.Contract => cur.NeedContract ? (int)cur.GoldPerPoint : 0,
                    QuestStepKind.InvestMil => cur.NeedContract ? 0 : Math.Max(1, R.Palace.MilitaryStep(town)),
                    _ => cur.NeedContract ? 0 : Math.Max(1, (int)R.Investment.CalcInvestRange(town, 0)),
                };
                if (stepGold <= 0) { LastNote = $"{kind} 不適用（NeedContract={cur.NeedContract}）"; return 0; }
                int bags = (int)Math.Min(Math.Min(20, cur.FreePoints), b / stepGold);
                LastNote = $"{kind} 空額 {cur.FreePoints}、預算 {b}、一袋 {stepGold} → {bags} 袋";
                return bags <= 0 ? 0 : bags * stepGold;
            };
            if (o.NeedContract && i == 0)
            {
                if (palace >= 0) steps.Add(new QuestPortStep(QuestStepKind.Contract, palace, "簽約取得佔有率（衝勢力值）：" + why, ItemId: 1000 + idx) { AmountNow = () => amountNow(QuestStepKind.Contract) });
                continue;
            }
            // 簽約後才知道能不能投資（簽約那一步之後 Option 會變成投資）；兩種都排，到時金額為 0 的會被略過。
            bool mil = o.NeedContract ? (palace >= 0 && R.Palace.MilitaryStep(town) < R.Investment.CalcInvestRange(town, 0)) : o.UseMilitary;
            if (mil && palace >= 0)
                steps.Add(new QuestPortStep(QuestStepKind.InvestMil, palace, "軍事投資衝勢力值：" + why, ItemId: 1000 + idx) { AmountNow = () => amountNow(QuestStepKind.InvestMil) });
            else if ((t.FacilityBitmask & 2u) != 0)
                steps.Add(new QuestPortStep(QuestStepKind.InvestEco, 1, "商業投資衝勢力值：" + why, ItemId: 1000 + idx) { AmountNow = () => amountNow(QuestStepKind.InvestEco) });
        }
    }
}
