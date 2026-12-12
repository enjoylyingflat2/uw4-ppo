namespace Uw4.Bot.Speedrun;

// claude line: long-haul spice run. Asian spices sell 5-23x in Europe (Malacca cinnamon ~411 -> London ~9,460).
// Without shares the quota is a trial buy of 1, so the purser overbuy (accounting >= 160: abacus #112 on #13 in
// purser room 20, Duet's HM_ABACUS) is what makes the run possible: double price up to the town's stock.
// HM_SPICE=1 inserts the run right after the abacus is equipped. HM_SPICE_SELL = sell town (default 0 London).
public sealed partial class HuameiRunner
{
    private static readonly int Spice = EnvInt("HM_SPICE", 0);
    private static readonly int SpiceSell = EnvInt("HM_SPICE_SELL", 0);
    private static readonly int[] SpiceBuy = (Environment.GetEnvironmentVariable("HM_SPICE_BUY") ?? "47,42")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
    private int _spiceStage;
    private long _spiceGold0 = -1, _spiceDay0;

    private bool IsSpiceOrder(PortOrder o) => o.Why.StartsWith("spice");

    private List<RouteStep> SpiceSteps()
    {
        var steps = new List<RouteStep>();
        for (int k = 0; k < SpiceBuy.Length; k++)
        {
            int idx = k, town = SpiceBuy[k];
            steps.Add(new($"香料：{_bs.TownName(town)}買滿（往{_bs.TownName(SpiceSell)}）", () => _spiceStage > idx, _ => town,
                (here, o) =>
                {
                    if (here != town) return;
                    if (_spiceGold0 < 0) { _spiceGold0 = _bs.Gold + CargoValueAt(SpiceSell); _spiceDay0 = _bs.ElapsedDays; }
                    Note($"[SPICE] d{_bs.ElapsedDays} {_bs.TownName(here)} buy for {_bs.TownName(SpiceSell)}: gold {_bs.Gold:N0} cap {_planner.CargoCapacity()} purser={_planner.PurserOverbuy(here)} offers {string.Join(" ", _planner.OffersAt(here).Select(of => $"{of.CommodityId}g{of.Grade}:{of.Price}x{of.Quota}{(of.Double ? "D" : "")}->{_planner.SellPrice(SpiceSell, of.CommodityId, of.Grade)}"))}");
                    if (_planner.Share(here) <= 0) o.Add(NewOrder(here, OrderKind.ContractTown, $"spice open {_bs.TownName(here)}", maxBags: 1, reserveGold: 8_000));
                    o.Add(NewOrder(here, OrderKind.TradeSingleVisit, $"spice buy for {SpiceSell}", destinationTownId: SpiceSell, reserveGold: 8_000));
                    _spiceStage = idx + 1;
                }));
        }
        steps.Add(new($"香料：{_bs.TownName(SpiceSell)}賣掉", () => _spiceStage > SpiceBuy.Length, _ => SpiceSell,
            (here, o) =>
            {
                if (here != SpiceSell) return;
                Note($"[SPICE] d{_bs.ElapsedDays} arrive {_bs.TownName(here)}: gold {_bs.Gold:N0} cargo {string.Join(" ", _planner.HeldCargo().Select(c => $"{c.Cid}g{c.Grade}@{c.Cost}->{_planner.SellPrice(here, c.Cid, c.Grade)}"))}");
                if (_planner.Share(here) <= 0) o.Add(NewOrder(here, OrderKind.ContractTown, $"spice open {_bs.TownName(here)}", maxBags: 1, reserveGold: 0));
                o.Add(NewOrder(here, OrderKind.TradeSingleVisit, "spice sell", destinationTownId: -1, sellOnly: true, reserveGold: 0));
                _spiceStage = SpiceBuy.Length + 1;
            }));
        steps.Add(new("香料：結算", () => _spiceStage > SpiceBuy.Length + 1, here => here,
            (here, o) =>
            {
                Note($"[SPICE] d{_bs.ElapsedDays} result: gold {_bs.Gold:N0} (start {_spiceGold0:N0} on d{_spiceDay0}) -> +{_bs.Gold - _spiceGold0:N0} in {_bs.ElapsedDays - _spiceDay0} days");
                _spiceStage = SpiceBuy.Length + 2;
            }));
        return steps;
    }

    private long CargoValueAt(int town) => 0;
}
