using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Core.Flow;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>R30 fleet doctrine (default off): keep 5 ships and enough supply rooms for long legs. Inserted before Depart.</summary>
public sealed partial class WoodinSpeedrunRunner
{
    private int _lastDoctrineDay = -999;

    private void EnqueueFleetDoctrine(int town, List<PortOrder> orders)
    {
        if (!SpeedrunFlags.Fleet5 && SpeedrunFlags.SupplyDays <= 0) return;
        if (_phase < SpeedrunFlags.FleetPhase) return;
        if ((W.Towns[town].FacilityBitmask & (1u << 2)) == 0) return;
        if (_bs.ElapsedDays - _lastDoctrineDay < 20) return;
        if (orders.Any(o => o.Kind is OrderKind.RemodelShip or OrderKind.BuyNewShip or OrderKind.BuyCustomShip)) return;

        var add = new List<PortOrder>();
        long est = _bs.Gold;
        bool bought = false;
        if (SpeedrunFlags.Fleet5 && _bs.ShipCount < 5 && est >= SpeedrunFlags.Fleet5Gold)
        {
            add.Add(NewOrder(town, OrderKind.BuyNewShip, $"R30 fleet5 buy (ships={_bs.ShipCount})", targetShipId: SpeedrunFlags.Fleet5Type,
                reserveGold: SpeedrunFlags.Fleet5Gold / 2));
            bought = true;
            est -= 150000;
        }

        if (SpeedrunFlags.Fleet5 && est >= SpeedrunFlags.Fleet5Gold / 2)
        {
            foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
            {
                if (sid == Uw4Constants.NO_SHIP || sid >= W.Ships.Length) continue;
                Ship sh = W.Ships[sid];
                if (sh.CannonId < 5 && sh.RoomTypes.Count(r => r == 8) >= 3)
                {
                    add.Add(NewOrder(town, OrderKind.RemodelShip, $"R30 cannon#5 #{sid}", targetShipId: sid, desiredCannonId: 5, maxDays: 15));
                    est -= 70000;
                }
            }
        }

        bool refit = false;
        if (SpeedrunFlags.SupplyDays > 0)
        {
            int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
            int needCap = (int)Math.Ceiling(SpeedrunFlags.SupplyDays * req * 1.2 / 5.0); // days = cap/2*10/crew
            int deficitRooms = (int)Math.Ceiling((needCap - R.Pier.SupplyCapacity()) / 100.0);
            if (deficitRooms > 0)
            {
                var ships = _bs.PlayerFleet.ShipInstanceIds
                    .Where(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length)
                    .OrderByDescending(id => W.Ships[id].RoomTypes.Count(r => r is 10 or 21 or 22))
                    .ToList();
                foreach (byte sid in ships)
                {
                    if (deficitRooms <= 0) break;
                    Ship sh = W.Ships[sid];
                    byte[] rooms = (byte[])sh.RoomTypes.Clone();
                    int changed = 0;
                    for (int i = 0; i < rooms.Length && deficitRooms > 0; i++)
                        if (rooms[i] is 21 or 22) { rooms[i] = 9; changed++; deficitRooms--; }
                    int cargo = rooms.Count(r => r == 10);
                    for (int i = rooms.Length - 1; i >= 0 && deficitRooms > 0 && cargo > SpeedrunFlags.CargoKeep; i--)
                        if (rooms[i] == 10) { rooms[i] = 9; changed++; deficitRooms--; cargo--; }
                    if (changed == 0) continue;
                    add.Add(NewOrder(town, OrderKind.RemodelShip, $"R30 supply refit #{sid} +{changed}", targetShipId: sid, desiredCabins: rooms, maxDays: 15));
                    refit = true;
                }
            }
        }

        if (add.Count == 0) return;
        _lastDoctrineDay = (int)_bs.ElapsedDays;
        if (bought || refit)
        {
            add.Add(NewOrder(town, OrderKind.RecruitSailors, "R30 crew after fleet change", allowTreatAll: true, crewFactor: 1.15));
            add.Add(NewOrder(town, OrderKind.CrewAlloc, "R30 crew alloc", crewFactor: 1.15));
        }
        if (refit) add.Insert(0, NewOrder(town, OrderKind.TradeSingleVisit, "R30 sell cargo before supply refit", destinationTownId: town, reserveGold: 0, sellOnly: true));
        int at = orders.FindIndex(o => o.Kind is OrderKind.Depart or OrderKind.TradeSingleVisit);
        if (at < 0) at = orders.Count;
        orders.InsertRange(at, add);
        _log.Add($"[R30艦隊] d{_bs.ElapsedDays} {_bs.TownName(town)} P{_phase} ships={_bs.ShipCount} gold={_bs.Gold} supCap={R.Pier.SupplyCapacity()} add={string.Join(",", add.Select(o => o.Why))}");
    }
}
