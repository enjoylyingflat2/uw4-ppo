using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

// claude line, B money engine (TAS): PlazaRules.ShopTalk gives a stored item of the town on rand(10000)==0 and costs no
// game time; the guild buys it at base/10*8 and puts it back on this town's shelf. Hangzhou stores #23, #94 (50,000), #170:
// keep the first two gifts that are not #94, then every gift is #94 (40,000 each). HM_FARM_GOLD=<target gold> at day 0.
public sealed partial class HuameiRunner
{
    private static readonly int FarmGold = EnvInt("HM_FARM_GOLD", 0);
    private static readonly int FarmTown = EnvInt("HM_FARM_TOWN", 54);
    private static readonly int FarmItem = EnvInt("HM_FARM_ITEM", 94);
    private int _farmSold;

    private RouteStep FarmStep() => new($"廣場刷錢到 {FarmGold:N0}", () => _bs.Gold >= FarmGold, _ => FarmTown,
        (here, o) =>
        {
            if (here != FarmTown) return;
            _port.PlazaGiftItems.Clear();
            for (int i = 0; i < W.Items.Length; i++)
                if (W.Items[i].HomeTownId == here || (W.Items[i].Flags & 4) != 0 && W.Items[i].HomeTownId == 98 && i == FarmItem) _port.PlazaGiftItems.Add(i);
            _port.PlazaGiftItems.Add(FarmItem);
            Note($"[FARM] d{_bs.ElapsedDays} tick {W.WorldTick} gold {_bs.Gold:N0} talks {_port.PlazaTalks} set [{string.Join(",", _port.PlazaGiftItems)}]");
            // one planning call queues many farm/sell pairs (the route re-plans only a few times per arrival)
            long need = FarmGold - _bs.Gold;
            int pairs = (int)Math.Clamp(need / 40_000 + 3, 1, 200);
            if (OwnsItem(FarmItem)) o.Add(NewOrder(here, OrderKind.GuildSellItem, $"sell #{FarmItem}", targetItemId: FarmItem));
            for (int k = 0; k < pairs; k++)
            {
                o.Add(NewOrder(here, OrderKind.PlazaFarm, "plaza talk until gift"));
                o.Add(NewOrder(here, OrderKind.GuildSellItem, $"sell #{FarmItem}", targetItemId: FarmItem));
            }
        });

    private static readonly int TreatEa = EnvInt("HM_TREAT_EA", 0);
    private static readonly int TreatOffsetEnv = EnvInt("HM_TREAT_C", 1);

    /// <summary>B influence engine: treat-all at a tavern until region influence reaches target (no game time).</summary>
    private RouteStep TreatStep(string name, int region, int target, int town) => new(name, () => Influence(region) >= target, _ => town,
        (here, o) =>
        {
            if (here != town) return;
            Note($"[TREAT] d{_bs.ElapsedDays} {_bs.TownName(here)} region {region} inf {Influence(region)} -> {target} gold {_bs.Gold:N0} treats {_port.TreatCount} hits {_port.TreatHits} drinks {_port.DrinkCount}");
            _port.TreatOffset = TreatOffsetEnv;
            for (int k = 0; k < Math.Max(1, target - Influence(region) + 2); k++)
            {
                o.Add(NewOrder(here, OrderKind.PlazaBurn, "plaza: line up the treat roll"));
                o.Add(NewOrder(here, OrderKind.TreatFarm, $"treat to {target}", maxGold: target, reserveGold: 20_000));
            }
        });

    private void FarmCountSale()
    {
        if (FarmGold > 0 && !OwnsItem(FarmItem) && _farmLastOwned) _farmSold++;
        _farmLastOwned = OwnsItem(FarmItem);
    }
    private bool _farmLastOwned;
}
