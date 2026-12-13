using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Harness;
using Uw4.Bot.Nav;
using Uw4.Bot.Player;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// 顯式港內指令執行器（07 v2 核心改造）：
/// 徹底繞開 PortManager.NewVisit() 的自動買船／投資／買貨／喝酒／救援耦合，
/// 嚴格依外部排入的 PortOrder 逐條透過真實 Core UI 執行，並以世界狀態做 L1 結果對帳。
/// </summary>
public sealed class SpeedrunPortExecutor
{
    private readonly BotSession _bs;
    private readonly UiDriver _ui;
    private readonly TradePlanner _planner;
    private readonly SeaNavigator _nav;
    private readonly List<string> _log;

    /// <summary>P8_ECON: resupply on departure whenever any ship's own stores are short (not just the fleet total).</summary>
    public bool FullResupply { get; set; }

    /// <summary>When the auto-sail confirm is refused, also point the navigator at the order's port before going manual
    /// (otherwise it keeps the previous leg's destination, the port we are in, and docks there again: a third of the saving
    /// loop's departures). Set only during the saving loop so earlier phases stay as they were.</summary>
    public bool DestOnAutoSailFail { get; set; }

    private readonly Queue<PortOrder> _queue = new();
    private PortOrder? _current;
    private bool _entered;
    private int _retries;
    private int _menuPicks;
    private long _orderStartDay;
    private long _orderStartGold;
    private int _visitSerial = -1;

    // 單筆指令內部狀態
    private int _remodelClicksTotal;
    private readonly int[] _remodelRoomClicks = new int[32];
    private readonly int[] _remodelSailClicks = new int[6];
    private int _remodelBowClicks;
    private int _remodelSternClicks;
    private int _remodelArmorClicks;
    private bool _remodelCannonOpened;
    private bool _remodelAborted;

    private bool _customMenuEntered;
    private int _customShipCountBefore;

    private bool _tradeConfirmSent;
    private bool _tradeDone;
    private bool _tradeSellDone;
    private int _tradeShipIdx;
    private readonly HashSet<(int Ship, int Slot)> _tradeSkipped = new();
    private IReadOnlyDictionary<int, uint>? _projectedBuyHere;

    private bool _treatedAllThisVisit;
    private bool _treatingAll;
    private bool _recruitPlanned;
    private int _recruitRounds;

    private int _investAmount;
    private bool _investDone;
    private bool _facilityDone;
    private bool _guildBought;
    private bool _captainMenu, _captainShipPicked;

    private readonly Dictionary<int, int> _deckTarget = new();
    private readonly HashSet<int> _deckTried = new();
    private int _deckOps;
    private int _deckPickUnassigned = -1;

    private bool _autoSailTried;
    private int _autoSailStage;
    private int _departTries;

    public SpeedrunPortExecutor(BotSession bs, UiDriver ui, TradePlanner planner, SeaNavigator nav, List<string> log)
    {
        _bs = bs;
        _ui = ui;
        _planner = planner;
        _nav = nav;
        _log = log;
    }

    public List<OrderReceipt> Receipts { get; } = new();
    public bool HasOrders => _current != null || _queue.Count > 0;
    public IEnumerable<PortOrder> Queued => _queue; // decision log only
    public int VisitSerial => _visitSerial;

    private World W => _bs.World;
    private RuleBook R => _bs.Queries.For(W);
    private int Town => _bs.CurrentTown;

    /// <summary>Rich mode: drop every trade order (each costs a day); sell-only clears before a refit stay.</summary>
    public bool SkipTrade { get; set; }

    public void BeginVisit(IEnumerable<PortOrder> orders)
    {
        _visitSerial = _bs.ArrivalSerial;
        _queue.Clear();
        foreach (PortOrder o in orders)
            if (!(SkipTrade && o.Kind == OrderKind.TradeSingleVisit && !o.SellOnly)) _queue.Enqueue(o);
        _current = null;
        _entered = false;
        _treatedAllThisVisit = false;
        _treatingAll = false;
        _autoSailTried = false;
        _autoSailStage = 0;
        _departTries = 0;
    }

    public void OnDeparted()
    {
        if (_current != null) CompleteCurrent(true, "已出港");
        _queue.Clear();
        _current = null;
        _entered = false;
        _treatedAllThisVisit = false;
        _treatingAll = false;
    }

    private void ResetOrderState()
    {
        _entered = false;
        _menuPicks = 0;
        _captainMenu = _captainShipPicked = false;
        _remodelClicksTotal = 0;
        Array.Clear(_remodelRoomClicks);
        Array.Clear(_remodelSailClicks);
        _remodelBowClicks = 0;
        _remodelSternClicks = 0;
        _remodelArmorClicks = 0;
        _remodelCannonOpened = false;
        _remodelAborted = false;
        _customMenuEntered = false;
        _customShipCountBefore = _bs.ShipCount;
        _tradeConfirmSent = false;
        _tradeDone = false;
        _tradeSellDone = false;
        _tradeShipIdx = 0;
        _tradeSkipped.Clear();
        _projectedBuyHere = null;
        _treatingAll = false;
        _recruitPlanned = false;
        _recruitRounds = 0;
        _investAmount = 0;
        _investDone = false;
        _facilityDone = false;
        _guildBought = false;
        _plazaOwnedAtStart = null;
        _slanderPicked = false;
        _slanderSent = false; _slanderForcePicks = 0;
        _goodsBought = 0;
        _goodsDumped = 0;
        _deckTarget.Clear();
        _deckTried.Clear();
        _deckOps = 0;
        _deckPickUnassigned = -1;
        _autoSailTried = false;
        _autoSailStage = 0;
        _departTries = 0;
    }

    private void CompleteCurrent(bool ok, string note)
    {
        if (_current == null) return;
        long d = _bs.ElapsedDays - _orderStartDay;
        long dg = (long)_bs.Gold - _orderStartGold;
        Receipts.Add(new OrderReceipt(
            _current.OrderId,
            _current.Kind,
            ok,
            d,
            dg,
            note));
        if (_log.Count < 4000 && !ok)
            _log.Add($"[收據失敗] d{_bs.ElapsedDays} #{_current.OrderId} {_current.Kind} dt={d}d dg={dg:+#,0;-#,0;0} ({note}) {_current.Why}");
        if (_current.Kind == OrderKind.RemodelShip && _current.TargetShipId is >= 0 and < 256 && _current.TargetShipId < W.Ships.Length && _log.Count < 8000)
        {
            Ship s = W.Ships[_current.TargetShipId];
            string want = _current.DesiredCabins is byte[] wr ? string.Join("", wr.Select(r => (char)('a' + r))) : "-";
            _log.Add($"[改造] d{_bs.ElapsedDays} #{_current.TargetShipId} type={s.ShipTypeId} size={R.Ships.SizeClass(s)} ok={ok} sat={IsOrderSatisfied(_current)} "
                + $"cannon={s.CannonId}/{_current.DesiredCannonId?.ToString() ?? "-"} guns={s.RoomTypes.Count(r => r == 8)} rooms={string.Join("", s.RoomTypes.Select(r => (char)('a' + r)))} want={want} dg={dg:+#,0;-#,0;0} {_current.Why}");
        }
        _current = null;
        _entered = false;
        _retries = 0;
        ResetOrderState();
    }

    private bool FacilityOpen(int town, int f)
        => town < W.Towns.Length && (W.Towns[town].FacilityBitmask & (1u << f)) != 0
        && ((W.Towns[town].TownFlags & 4) == 0 || f is 3 or 6 or 7);

    // ───────────────────────── 城鎮主畫面 ─────────────────────────

    public bool HandleTown(PendingInput p)
    {
        if (_current != null && _entered)
        {
            // 回到街道畫面：檢查此筆指令是否已完成（L1 結果對帳）
            if (IsOrderSatisfied(_current) || _retries >= 2 || _bs.ElapsedDays - _orderStartDay >= _current.MaxDays)
            {
                CompleteCurrent(IsOrderSatisfied(_current), "回到街道對帳");
            }
            else
            {
                _retries++;
                ResetOrderState();
            }
        }

        while (_current == null && _queue.Count > 0)
        {
            PortOrder next = _queue.Dequeue();
            if (next.TownId >= 0 && next.TownId != Town)
            {
                Receipts.Add(new OrderReceipt(next.OrderId, next.Kind, false, 0, 0, $"港不符（在 {Town}）"));
                continue;
            }
            ResetOrderState();
            if (IsOrderSatisfied(next))
            {
                Receipts.Add(new OrderReceipt(next.OrderId, next.Kind, true, 0, 0, "已滿足跳過"));
                continue;
            }
            _current = next;
            _retries = 0;
            _orderStartDay = _bs.ElapsedDays;
            _orderStartGold = _bs.Gold;
        }

        if (_current == null) return false;
        PortOrder o = _current;

        if (o.Kind == OrderKind.CrewAlloc)
        {
            _entered = true;
            _ui.LeanCrew = o.CrewFactor <= 1.12;
            _ui.FullCrew = false;
            _ui.SkipFlagshipCrewBonus = true;
            _ui.CombatCrewFactor = o.CrewFactor > 1.12 ? o.CrewFactor : 0;
            return _ui.Do(new OpenCrewAlloc(), o.Why);
        }
        if (o.Kind == OrderKind.EquipItem)
        {
            _entered = true;
            _deckTarget.Clear();
            _equipTries = 0;
            return _ui.Do(new OpenDeck(), o.Why);
        }
        if (o.Kind == OrderKind.ApplyDeck)
        {
            _entered = true;
            BuildDeckTarget(o.DeckMode);
            return _ui.Do(new OpenDeck(), o.Why);
        }

        int fac = FacilityFor(o);
        if (o.Kind == OrderKind.ContractTown && _log.Count < 20000) _log.Add($"[CONTRACT] d{_bs.ElapsedDays} town {Town} fac {fac} open {FacilityOpen(Town, fac)} share {_planner.Share(Town)} room {AvailableShareRoom(Town)}");
        if (fac < 0 || !FacilityOpen(Town, fac))
        {
            CompleteCurrent(false, $"設施 {fac} 未開");
            return true;
        }
        _entered = true;
        return _ui.Do(new EnterFacility(fac), o.Why);
    }

    private int FacilityFor(PortOrder o) => o.Kind switch
    {
        OrderKind.RemodelShip or OrderKind.BuyCustomShip or OrderKind.BuyNewShip or OrderKind.RepairAll or OrderKind.AppointCaptain or OrderKind.SellShip => 2,
        OrderKind.TradeSingleVisit or OrderKind.InvestEco => 1,
        OrderKind.RecruitSailors => 4,
        OrderKind.ContractTown or OrderKind.InvestMil => FacilityOpen(Town, 6) ? 6 : 7,
        OrderKind.GuildBuyItem or OrderKind.SendDeclareWar or OrderKind.SendTruce or OrderKind.SendGoodwill or OrderKind.AcceptRequest or OrderKind.GuildSellItem => 5,
        OrderKind.PlazaFarm or OrderKind.PlazaBurn => 0,
        OrderKind.Drink or OrderKind.TreatFarm or OrderKind.Slander => 4,
        OrderKind.RestAtInn => 8,
        OrderKind.EnterFacility => o.FacilityId,
        OrderKind.Depart => 3,
        _ => -1,
    };

    /// <summary>
    /// SAIL_FIX: fatigue costs nothing on our ships until 100 (no rowing rooms; FleetDailyRules: crew lost at 100), and it drops 2～6 a
    /// day in port anyway. Rest only when the next leg (+2/day, a high estimate) would bring it to 90.
    /// </summary>
    private bool FatigueNearLimitNextLeg()
    {
        int dest = _queue.FirstOrDefault(q => q.Kind == OrderKind.Depart)?.DestinationTownId ?? -1;
        TownStatic st = W.TownStatics[Town];
        double days = dest >= 0 && dest < W.TownStatics.Length ? _nav.EstimateDays(st.SeaEntryX, st.SeaEntryY, dest, longRun: true) : 20;
        return _bs.PlayerFleet.Fatigue + 2 * days >= 90;
    }

    private bool IsOrderSatisfied(PortOrder o)
    {
        switch (o.Kind)
        {
            case OrderKind.BuyCustomShip:
            case OrderKind.BuyNewShip:
                return _bs.ShipCount >= 5 || (_entered && _bs.ShipCount > _customShipCountBefore);
            case OrderKind.SellShip:
                return !_bs.PlayerFleet.ShipInstanceIds.Contains((byte)o.TargetShipId);
            case OrderKind.RemodelShip:
                if (_remodelAborted || o.TargetShipId < 0 || o.TargetShipId >= W.Ships.Length) return true;
                Ship s = W.Ships[o.TargetShipId];
                if (o.DesiredCabins != null && !s.RoomTypes.Take(o.DesiredCabins.Length).SequenceEqual(o.DesiredCabins)) return false;
                if (o.DesiredSails != null && !s.SailConfig.Take(o.DesiredSails.Length).SequenceEqual(o.DesiredSails)) return false;
                if (o.DesiredHullFlags is int hf && s.EquipmentFlags != hf) return false;
                if (o.DesiredCannonId is int cid && s.CannonId != cid) return false;
                return true;
            case OrderKind.ContractTown:
                return _planner.Share(Town) > 0 || _investDone;
            case OrderKind.InvestEco:
                return _investDone || _planner.Share(Town) <= 0 || (AvailableShareRoom(Town) <= 0 && (!o.Why.Contains("衝發展") || W.Towns[Town].EconomyDev >= 9900));
            case OrderKind.InvestMil:
                return _investDone || SpeedrunGuards.IsMilitaryInvestForbidden(Town) || W.Towns[Town].MilitaryDev >= 9900;
            case OrderKind.TradeSingleVisit when o.Why.StartsWith("goods:"):
                return _tradeDone || CratesOf(o.TargetItemId) >= o.MaxBags;
            case OrderKind.TradeSingleVisit:
                return _tradeDone || (_planner.Share(Town) <= 0 && !o.Why.StartsWith("spice"));
            case OrderKind.RecruitSailors:
                return _entered && (!_recruitPlanned || _recruitRounds <= 0);
            case OrderKind.RepairAll:
                return _bs.PlayerShips.All(sh => sh.MaxDurability == 0 || sh.Durability >= sh.MaxDurability * 0.95);
            case OrderKind.RestAtInn:
                if (o.Why.StartsWith("wait")) return _facilityDone || _menuPicks > 0;
                return _facilityDone || _bs.PlayerFleet.Fatigue <= 15 || (SpeedrunFlags.SailFix && !FatigueNearLimitNextLeg());
            case OrderKind.EnterFacility:
                return _entered || _facilityDone;
            case OrderKind.AcceptRequest:
                return _guildBought || R.Requests.HasActive;
            case OrderKind.TreatFarm:
                return _facilityDone || RegionInf(Town) >= o.MaxGold;
            case OrderKind.PlazaBurn:
            case OrderKind.Slander:
                return _facilityDone;
            case OrderKind.PlazaFarm:
                return _facilityDone || PlazaGiftOwned();
            case OrderKind.GuildSellItem:
                return _guildBought || o.TargetItemId < 0 || o.TargetItemId >= W.Items.Length || (W.Items[o.TargetItemId].Flags & 4) == 0;
            case OrderKind.GuildBuyItem:
                return _guildBought || (o.TargetItemId >= 0 && o.TargetItemId < W.Items.Length && (W.Items[o.TargetItemId].Flags & 4) != 0);
            case OrderKind.SendDeclareWar:
                return _guildBought || (o.TargetItemId >= 0 && o.TargetItemId < W.Forces.Length && IsAtWarWith(o.TargetItemId));
            case OrderKind.SendTruce:
                return _guildBought || (o.TargetItemId >= 0 && o.TargetItemId < W.Forces.Length && !IsAtWarWith(o.TargetItemId));
            case OrderKind.CrewAlloc:
                return _entered;
            case OrderKind.ApplyDeck:
                return _entered;
            case OrderKind.EquipItem:
                return _entered || Wears(o.FacilityId, o.TargetItemId);
            case OrderKind.Depart:
                return false;
            case OrderKind.AppointCaptain:
                // "flagship ..." orders put the protagonist on the target ship: done when it leads the fleet (it always has a captain already)
                if (o.Why.StartsWith("flagship")) return _facilityDone || _bs.PlayerFleet.ShipInstanceIds[0] == o.TargetShipId;
                if (o.Why.StartsWith("captain#") && int.TryParse(o.Why[8..].Split(' ')[0], out int wantCap)) return _facilityDone || W.Ships[o.TargetShipId].CaptainPersonId == wantCap;
                return _facilityDone || HasOfficerCaptain(o.TargetShipId);
            case OrderKind.Drink:
            case OrderKind.SendGoodwill:
                return _facilityDone || _guildBought;
            default:
                return _entered;
        }
    }

    // ───────────────────────── 設施選單 ─────────────────────────

    public bool HandleMenu(PendingInput p)
    {
        if (_current == null) return false;
        PortOrder o = _current;

        switch (p.Screen)
        {
            case ScreenId.ShipyardMenu:
                if (o.Kind is OrderKind.BuyCustomShip or OrderKind.BuyNewShip && _bs.ShipCount < 5 && !_customMenuEntered)
                {
                    _customMenuEntered = true;
                    if (_ui.ChooseByText(p, "買船", "購買")) return true;
                }
                if (o.Kind == OrderKind.RemodelShip && !IsOrderSatisfied(o) && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "改造")) return true;
                }
                if (o.Kind == OrderKind.SellShip && !IsOrderSatisfied(o) && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "賣出")) return true;
                }
                if (o.Kind == OrderKind.RepairAll && !IsOrderSatisfied(o) && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "修理")) return true;
                }
                if (o.Kind == OrderKind.AppointCaptain && !IsOrderSatisfied(o) && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "船塢")) return true;
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.DockMenu:
                if (o.Kind == OrderKind.AppointCaptain && !_captainMenu)
                {
                    _captainMenu = true;
                    if (_ui.ChooseByText(p, "任命艦長")) return true;
                }
                _facilityDone = true;
                return _ui.ChooseByText(p, "離開", "取消", "返回") || _ui.LeaveMenu(p);

            case ScreenId.ShipyardBuyMenu:
                if (o.Kind == OrderKind.BuyCustomShip && _bs.ShipCount < 5 && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "特別訂造")) return true;
                }
                if (o.Kind == OrderKind.BuyNewShip && _bs.ShipCount < 5 && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "標準")) return true;
                }
                return _ui.ChooseByText(p, "取消", "離開") || _ui.LeaveMenu(p);

            case ScreenId.TradeMenu:
                if (o.Why.StartsWith("goods:") && _log.Count < 20000) _log.Add($"[GOODS-MENU] d{_bs.ElapsedDays} picks {_menuPicks} confirm {_tradeConfirmSent} done {_tradeDone}");
                if (o.Kind == OrderKind.TradeSingleVisit && !_tradeConfirmSent && !_tradeDone && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "交易")) return true;
                }
                if (o.Kind == OrderKind.InvestEco && !_investDone)
                {
                    bool devBoost = o.Why.Contains("衝發展") && _planner.Share(Town) >= 80 && W.Towns[Town].EconomyDev < 9900;
                    int avail = devBoost ? 200 : AvailableShareRoom(Town);
                    int step = _planner.InvestStep(Town);
                    long budget = Math.Max(0, (long)_bs.Gold - o.ReserveGold);
                    if (o.MaxGold > 0) budget = Math.Min(budget, o.MaxGold);
                    int maxRounds = Math.Max(5, (o.MaxBags + 19) / 20);
                    int remBags = Math.Max(0, o.MaxBags - _menuPicks * 20);
                    int bags = (int)Math.Min(Math.Min(avail, Math.Min(remBags, 20)), budget / Math.Max(1, step));
                    if (bags > 0 && _menuPicks < maxRounds)
                    {
                        _menuPicks++;
                        _investAmount = bags * step;
                        if (remBags - bags <= 0 || (!devBoost && avail - bags <= 0) || _menuPicks >= maxRounds) _investDone = true;
                        if (_ui.ChooseByText(p, "商業投資")) return true;
                    }
                    _investDone = true;
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.PalaceMenu:
                if (o.Kind == OrderKind.ContractTown && _log.Count < 20000) _log.Add($"[CONTRACT-MENU] d{_bs.ElapsedDays} picks {_menuPicks} done {_investDone} fee {_planner.ContractFee(Town)} room {AvailableShareRoom(Town)} gold {_bs.Gold}");
                if (o.Kind == OrderKind.ContractTown && _planner.Share(Town) <= 0 && !_investDone && _menuPicks == 0)
                {
                    int step = _planner.ContractFee(Town);
                    int free = AvailableShareRoom(Town);
                    long budget = Math.Max(0, (long)_bs.Gold - o.ReserveGold);
                    if (o.MaxGold > 0) budget = Math.Min(budget, o.MaxGold);
                    int bags = (int)Math.Min(Math.Min(free, o.MaxBags), Math.Min(20L, budget / Math.Max(1, step)));
                    if (bags > 0)
                    {
                        _menuPicks++;
                        _investAmount = bags * step;
                        _investDone = true;
                        if (_ui.ChooseByText(p, "簽訂合約", "合約")) return true;
                    }
                    _investDone = true;
                }
                // 亞丁 #39 / 索哥德拉 #76 單一硬規則保護：永不選軍事投資
                if (o.Kind == OrderKind.InvestMil && !_investDone)
                {
                    if (SpeedrunGuards.IsMilitaryInvestForbidden(Town))
                    {
                        _investDone = true;
                    }
                    else if (_menuPicks < Math.Max(5, (o.MaxBags + 19) / 20))
                    {
                        if ((Town == 54 && o.Why.Contains("7000") && W.Towns[54].MilitaryDev >= 7000)
                            || ((o.Why.StartsWith("NW shipyard") || o.Why.StartsWith("rich shipyard") || o.Why.StartsWith("NORM3 yard")) && SpeedrunGuards.MilitaryDevNextMonth(W, Town) >= 7000)
                            || W.Towns[Town].MilitaryDev >= 9900
                            || ((o.Why.Contains("解怒") || (SpeedrunFlags.Rich && o.Why.Contains("de-anger"))) && (W.Towns[Town].TownFlags & 4) == 0)
                            || (o.Why.Contains("SEA勢力") && W.Forces[W.PlayerForceId].SeaAreaInfluence[4] >= 2050)
                            || (o.Why.Contains("東亞勢力") && W.Forces[W.PlayerForceId].SeaAreaInfluence[5] >= 2050))
                        {
                            _investDone = true;
                        }
                        else
                        {
                            int step = Math.Max(1, R.Palace.MilitaryStep(Town));
                            long budget = Math.Max(0, (long)_bs.Gold - o.ReserveGold);
                            if (o.MaxGold > 0) budget = Math.Min(budget, o.MaxGold);
                            int maxRounds = Math.Max(5, (o.MaxBags + 19) / 20);
                            int remBags = Math.Max(0, o.MaxBags - _menuPicks * 20);
                            int bags = (int)Math.Min(Math.Min(remBags, 20), budget / step);
                            if (bags > 0 && UiDriver.FindOption(p, "軍事投資") != null)
                            {
                                _menuPicks++;
                                _investAmount = bags * step;
                                if (remBags - bags <= 0 || _menuPicks >= maxRounds) _investDone = true;
                                if (_ui.ChooseByText(p, "軍事投資")) return true;
                            }
                            _investDone = true;
                        }
                    }
                    else _investDone = true;
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.TavernMenu when o.Kind == OrderKind.Slander:
                if (!_slanderPicked && _ui.ChooseByText(p, "確定計劃"))
                {
                    _slanderPicked = true;
                    return true;
                }
                if (!_slanderPicked) SlanderNoMenu++;
                _facilityDone = true;
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);
            case ScreenId.PlanMenu when o.Kind == OrderKind.Slander:
                if (!_slanderSent && _ui.ChooseByText(p, o.Why.StartsWith("bribe") ? "收買" : "壞話")) return true;
                return _ui.ChooseByText(p, "取消") || _ui.LeaveMenu(p);
            case ScreenId.SelectTownView when o.Kind == OrderKind.Slander:
            {
                if (!_slanderSent && p.Panel is SelectListPanel tl && tl.Ids.Count > 0)
                {
                    int ti = Math.Max(0, tl.Ids.ToList().IndexOf(o.DestinationTownId));
                    _slanderSent = true;
                    SlanderSent++;
                    return _ui.Do(new ChooseMenuItem(ti), $"壞話港 {tl.Ids[ti]}");
                }
                _slanderSent = true;
                return _ui.LeaveMenu(p);
            }
            case ScreenId.TavernMenu when o.Kind == OrderKind.TreatFarm:
            {
                int cost = W.Towns[Town].EconomyDev / 25 + 100;
                if (RegionInf(Town) >= o.MaxGold || _bs.Gold < cost + o.ReserveGold || TreatCount >= TreatCap)
                {
                    _facilityDone = true;
                    return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);
                }
                if (_menuPicks == 0)
                {
                    _menuPicks++;
                    _treatFarmAsk = true;
                    TreatCount++;
                    return _ui.ChooseByText(p, "請喝酒");
                }
                _facilityDone = true;
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);
            }
            case ScreenId.PlazaMenu when o.Kind == OrderKind.PlazaBurn:
            {
                if (PeekAt(TreatOffset, 30) == 0 || _burnTalks >= 2000)
                {
                    _burnTalks = 0;
                    _facilityDone = true;
                    _burnLeaveState = W.RngState;
                    return _ui.Do(new ChooseMenuItem(PlazaView.LeaveIndex), "離開廣場（骰子對準）");
                }
                int shop = PlazaShopPick(p);
                if (shop < 0) { _facilityDone = true; return _ui.Do(new ChooseMenuItem(PlazaView.LeaveIndex), "廣場沒有店"); }
                _burnTalks++;
                DrinkCount++;
                return _ui.Do(new ChooseMenuItem(shop), "廣場推骰");
            }
            case ScreenId.TavernMenu:
                if (o.Kind == OrderKind.RecruitSailors && !_recruitPlanned)
                {
                    int roundsNoTreat = CalcRecruitRounds(treated: false, o.CrewFactor);
                    int treatCost = W.Towns[Town].EconomyDev / 25 + 100;
                    if (o.AllowTreatAll && !_treatedAllThisVisit && roundsNoTreat >= 2 && _bs.Gold >= treatCost + 2500)
                    {
                        _treatedAllThisVisit = true;
                        _treatingAll = true;
                        if (_ui.ChooseByText(p, "請喝酒")) return true;
                        _treatingAll = false;
                    }
                    _recruitPlanned = true;
                    int rounds = CalcRecruitRounds(treated: _treatedAllThisVisit, o.CrewFactor);
                    if (rounds > 0)
                    {
                        _recruitRounds = rounds;
                        if (_ui.ChooseByText(p, "募集水手")) return true;
                    }
                }
                if (o.Kind == OrderKind.Drink && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "喝一杯")) return true;
                }
                if (o.Kind is OrderKind.EnterFacility or OrderKind.Drink) _facilityDone = true;
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.PlazaMenu when o.Kind == OrderKind.PlazaFarm:
            {
                if (PlazaGiftOwned() || PlazaTalks >= PlazaTalkCap)
                {
                    _facilityDone = true;
                    return _ui.Do(new ChooseMenuItem(PlazaView.LeaveIndex), "離開廣場");
                }
                int shop = PlazaShopPick(p);
                if (shop < 0) { _facilityDone = true; return _ui.Do(new ChooseMenuItem(PlazaView.LeaveIndex), "廣場沒有店"); }
                PlazaTalks++;
                return _ui.Do(new ChooseMenuItem(shop), "廣場店主");
            }
            case ScreenId.GuildMenu when o.Kind == OrderKind.GuildSellItem:
                if (!_guildBought && _menuPicks == 0 && (W.Items[o.TargetItemId].Flags & 4) != 0) { _menuPicks++; return _ui.Do(UiDriver.MenuAction(p.Screen, 1), "公會：賣出寶物"); }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);
            case ScreenId.GuildMenu when o.Kind == OrderKind.AcceptRequest:
                if (!_guildBought && _menuPicks == 0 && !R.Requests.HasActive) { _menuPicks++; return _ui.Do(UiDriver.MenuAction(p.Screen, 3), "公會：接受委託"); }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);
            case ScreenId.GuildRequestMenu when o.Kind == OrderKind.AcceptRequest:
            {
                var rows = R.Requests.ListRows(Town);
                var kinds = o.Why.StartsWith("req:") ? o.Why[4..].Split(' ')[0].Split(',').Select(int.Parse).ToHashSet() : new HashSet<int> { 0, 2, 7 };
                if (_log.Count < 20000) _log.Add($"[REQ] d{_bs.ElapsedDays} {_bs.TownName(Town)} list: " + string.Join(" | ", rows.Select(r => { var sl = R.Requests.Slots[r.PoolIndex]; return $"k{r.Kind} T{sl.TargetTownId} c{sl.CommodityId}x{sl.Crates} item{sl.ItemId} {r.Reward:N0}"; })));
                int best = -1;
                for (int i = 0; i < rows.Count; i++)
                    if (kinds.Contains(rows[i].Kind) && !_guildBought && (best < 0 || rows[i].Reward > rows[best].Reward)) best = i;
                _guildBought = true;
                if (best >= 0) { _reqAccepting = true; return _ui.Do(UiDriver.MenuAction(p.Screen, best), $"接委託 #{best} {rows[best].Label}"); }
                return _ui.Do(UiDriver.MenuAction(p.Screen, rows.Count), "委託：都不要");
            }
            case ScreenId.RequestInfoView when o.Kind == OrderKind.AcceptRequest:
                return _ui.Do(UiDriver.MenuAction(p.Screen, _reqAccepting ? 0 : 1), _reqAccepting ? "委託：決定" : "委託：取消");
            case ScreenId.GuildMenu:
                if (o.Kind == OrderKind.GuildBuyItem && !_guildBought && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "買", "購買") || _ui.Do(UiDriver.MenuAction(p.Screen, 0), "公會買物")) return true;
                }
                if (o.Kind is OrderKind.SendDeclareWar or OrderKind.SendTruce or OrderKind.SendGoodwill && !_guildBought && _menuPicks == 0)
                {
                    _menuPicks++;
                    if (_ui.ChooseByText(p, "發送交涉文書")) return true;
                    _guildBought = true;
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.LetterMenu:
                if (o.Kind == OrderKind.SendDeclareWar && !_guildBought && _ui.ChooseByText(p, "宣戰布告")) return true;
                if (o.Kind == OrderKind.SendTruce && !_guildBought && _ui.ChooseByText(p, "停戰協定", "停戰")) return true;
                if (o.Kind == OrderKind.SendGoodwill && !_guildBought && _ui.ChooseByText(p, "親善")) return true;
                _guildBought = true;
                return _ui.ChooseByText(p, "取消", "離開") || _ui.LeaveMenu(p);

            case ScreenId.SelectForceView when o.Kind == OrderKind.Slander:
            {
                if (!_slanderSent && p.Panel is SelectListPanel fl)
                {
                    int fi = fl.Ids.ToList().IndexOf(o.TargetItemId);
                    // a disabled entry leaves the list open: give up after a few picks instead of looping forever
                    if (fi >= 0 && ++_slanderForcePicks <= 3) return _ui.Do(new ChooseMenuItem(fi), $"壞話勢力 #{o.TargetItemId}");
                }
                _slanderSent = true;
                return _ui.LeaveMenu(p);
            }
            case ScreenId.SelectForceView:
                if (o.Kind is OrderKind.SendDeclareWar or OrderKind.SendTruce or OrderKind.SendGoodwill && !_guildBought)
                {
                    int idx = -1;
                    if (p.Panel is SelectListPanel sl)
                    {
                        for (int k = 0; k < sl.Ids.Count; k++)
                            if (sl.Ids[k] == o.TargetItemId) { idx = k; break; }
                    }
                    if (idx >= 0 && p.MenuOptions?.FirstOrDefault(m => m.Index == idx && m.Enabled) is MenuChoice mc)
                    {
                        _guildBought = true;
                        string actTag = o.Kind == OrderKind.SendTruce ? "停戰協定" : o.Kind == OrderKind.SendGoodwill ? "親善" : "宣戰";
                        return _ui.Do(new ChooseMenuItem(mc.Index), $"公會{actTag}勢力 #{o.TargetItemId}");
                    }
                }
                _guildBought = true;
                return _ui.LeaveMenu(p);

            case ScreenId.InnMenu:
                if (o.Kind == OrderKind.RestAtInn && (_bs.PlayerFleet.Fatigue > 15 || o.Why.StartsWith("wait") && _menuPicks == 0) && _menuPicks < 6 && _bs.Gold >= 200)
                {
                    _menuPicks++;
                    return _ui.Do(new SelectInnMenu(0), $"旅館住1天清疲勞(現{_bs.PlayerFleet.Fatigue})");
                }
                if (o.Kind is OrderKind.RestAtInn or OrderKind.EnterFacility) _facilityDone = true;
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.PierMenu:
                if (o.Kind == OrderKind.EnterFacility)
                {
                    _facilityDone = true;
                    return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);
                }
                if (o.Kind == OrderKind.Depart)
                {
                    _departTries++;
                    if (_departTries == 1 && R.Pier.SupplyCapacity() > 0 && _bs.Gold >= 300)
                    {
                        // 先補滿水糧 50/50（0 天！）
                        int curSupply = _bs.PlayerShips.Sum(s => s.Water + s.Food);
                        // FullResupply: stores sit per ship (PierRules.SpreadSupply), so a gun-deck flagship can be near empty while the
                        // fleet total looks fine; top up whenever any ship is below 95% of its own rooms.
                        bool shipLow = FullResupply && _bs.PlayerShips.Any(s => s.Water + s.Food < s.RoomTypes.Count(r => r == 9) * 100 * 0.95);
                        if ((curSupply < R.Pier.SupplyCapacity() * 0.92 || shipLow) && _ui.ChooseByText(p, "補給")) return true;
                    }
                    if (_departTries <= 5 && _ui.ChooseByText(p, "出港")) return true;
                }
                return _ui.ChooseByText(p, "離開") || _ui.LeaveMenu(p);

            case ScreenId.DepartMenu:
                if (o.Kind == OrderKind.Depart)
                {
                    if (o.DestX >= 0 && o.DestY >= 0)
                    {
                        _nav.SetDestination(new SeaDestination(null, o.DestX, o.DestY, o.Why));
                        if (_ui.ChooseByText(p, "出海", "手動")) return true;
                    }
                    else if (o.DestinationTownId >= 0)
                    {
                        int dest = o.DestinationTownId;
                        bool canAuto = o.AllowAutoSail && !_autoSailTried
                            && _planner.Share(Town) > 0 && _planner.Share(dest) > 0
                            && HasSurveyor();
                        double autoDays = 0, manualDays = 0;
                        // SAIL_FIX: auto-move cannot trim or tack; steer by hand when that is clearly faster (downwind legs).
                        if (canAuto && SpeedrunFlags.SailFix && _nav.ManualFaster(Town, dest, out autoDays, out manualDays)) canAuto = false;
                        if (SeaNavigator.SailLog)
                            _log.Add($"[出港] d{_bs.ElapsedDays} {_bs.TownName(Town)}→{_bs.TownName(dest)} auto={canAuto} allow={o.AllowAutoSail} tried={_autoSailTried} share={_planner.Share(Town)}/{_planner.Share(dest)} surveyor={HasSurveyor()} est auto {autoDays:F1} manual {manualDays:F1}");
                        if (canAuto)
                        {
                            _autoSailTried = true;
                            if (_ui.ChooseByText(p, "自動移動")) return true;
                        }
                        _nav.SetDestination(SeaDestination.Town(W, dest, o.Why));
                        if (_ui.ChooseByText(p, "出海", "手動")) return true;
                    }
                }
                return _ui.ChooseByText(p, "出海", "手動") || _ui.LeaveMenu(p);

            default:
                if (o.Kind == OrderKind.EnterFacility) _facilityDone = true;
                return _ui.ChooseByText(p, "離開", "取消", "返回") || _ui.LeaveMenu(p);
        }
    }

    /// <summary>Captain is a real officer (not empty, not a sailor deputy 167..175; ShipyardRules.Dock.cs).</summary>
    public bool HasOfficerCaptain(int shipId)
        => shipId >= 0 && shipId < W.Ships.Length && W.Ships[shipId].CaptainPersonId is var c && c != Uw4Constants.NO_PERSON && c is < 167 or > 175;

    private static readonly int[] KeyRooms = { 3, 4, 5, 6, 7, 13, 15, 19, 20 };
    // UW4BOT_CAPTAIN_ANYROOM=1 (claude line, war fleets): officers in key cabins may leave to captain a gun escort
    private static readonly bool CaptainAnyRoom = Environment.GetEnvironmentVariable("UW4BOT_CAPTAIN_ANYROOM") == "1";

    /// <summary>
    /// Who can leave the flagship to captain an escort: in the dock list (flagship cabins + captains), not the hero, a protected
    /// companion, a refuser (ShipyardRules.CaptainRefusalLine) or another ship's captain; sitting in a spare cabin (not a key room
    /// such as surveyor/helm/purser) and, in a gun room, never the best or the last gunner. Highest gunnery (stat 6) wins:
    /// a captain is the escort's gunner (NavalBattleRules.GunnerPersonForSlot), otherwise the ship clerk (~58: range 86).
    /// </summary>
    public int? PickCaptain(IReadOnlyList<int> choices)
    {
        int flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP || flagId >= W.Ships.Length) return null;
        byte[] rooms = W.Ships[flagId].RoomTypes;
        int Room(int pid) => Array.IndexOf(W.FlagshipCabinPersonIds, (byte)pid) is int k && k >= 0 && k < rooms.Length ? rooms[k] : -1;
        int Gun(int pid) => R.Ability.GetPersonStat(pid, 6, 24, 0);
        var gunners = Enumerable.Range(0, Math.Min(rooms.Length, W.FlagshipCabinPersonIds.Length))
            .Where(k => rooms[k] == 8 && W.FlagshipCabinPersonIds[k] != Uw4Constants.NO_PERSON)
            .Select(k => (int)W.FlagshipCabinPersonIds[k]).ToList();
        int bestGunner = gunners.Count > 0 ? gunners.MaxBy(Gun) : -1;
        var fleetCaptains = _bs.PlayerFleet.ShipInstanceIds.Where(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length)
            .Select(id => (int)W.Ships[id].CaptainPersonId).ToHashSet();
        var ok = choices.Where(pid => pid != Uw4Constants.NO_PERSON && pid != W.ProtagonistId && !SpeedrunGuards.IsProtectedCompanion(pid)
                && R.Shipyard.CaptainRefusalLine(pid) == null && !fleetCaptains.Contains(pid)
                && Room(pid) is int rt && rt >= 0 && (CaptainAnyRoom || Array.IndexOf(KeyRooms, rt) < 0)
                && (rt != 8 || (pid != bestGunner && gunners.Count > 1)))
            .ToList();
        return ok.Count > 0 ? ok.MaxBy(Gun) : null;
    }

    private bool IsAtWarWith(int forceId)
    {
        if (forceId < 0 || forceId >= W.Forces.Length || forceId == W.PlayerForceId) return false;
        int lo = Math.Min(W.PlayerForceId, forceId), hi = Math.Max(W.PlayerForceId, forceId);
        return hi < W.Forces[lo].DiplomaticStates.Length && W.Forces[lo].DiplomaticStates[hi] == 2;
    }

    public int AvailableShareRoom(int town)
    {
        int occ = 0;
        foreach (TownForceShare s in W.Towns[town].ForceShares)
            if (s.ForceId != Uw4Constants.NO_FORCE) occ += s.SharePercent;
        int unocc = Math.Max(0, 100 - occ);
        // Core 鐵律（PalaceRules.cs:87-96）：持股 0% 時（簽訂合約）只能吃真正未佔領份額 unocc 且必須有空槽！
        // 注意 _planner.FreeSharePoints 會把交戰敵佔也算進去，0% 港絕不可拿來當可用空間！
        if (_planner.Share(town) <= 0)
            return W.Towns[town].ForceShares.Any(s => s.ForceId == Uw4Constants.NO_FORCE) ? unocc : 0;
        int squeezable = 0;
        int me = W.PlayerForceId;
        foreach (TownForceShare s in W.Towns[town].ForceShares)
        {
            if (s.ForceId == Uw4Constants.NO_FORCE || s.ForceId == me || s.SharePercent == 0) continue;
            int lo = Math.Min(me, (int)s.ForceId), hi = Math.Max(me, (int)s.ForceId);
            if (hi < W.Forces[lo].DiplomaticStates.Length && W.Forces[lo].DiplomaticStates[hi] == 2)
            {
                int floor = (s.ForceId < W.Forces.Length && W.Forces[s.ForceId].CapitalTownId == town)
                    ? CountActiveForceFleets(s.ForceId) : 0;
                squeezable += Math.Max(0, s.SharePercent - floor);
            }
        }
        return Math.Min(100 - _planner.Share(town), unocc + squeezable);
    }

    private int CountActiveForceFleets(int forceId)
    {
        int n = 0;
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) == 0 && f.CommanderPersonId != Uw4Constants.NO_PERSON && _nav.War.FleetForceOf(f) == forceId) n++;
        }
        return n;
    }

    private bool HasSurveyor()
    {
        int flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP || flagId >= W.Ships.Length) return false;
        byte[] rooms = W.Ships[flagId].RoomTypes;
        for (int k = 0; k < rooms.Length && k < W.FlagshipCabinPersonIds.Length; k++)
            if (rooms[k] == 3 && W.FlagshipCabinPersonIds[k] != Uw4Constants.NO_PERSON) return true;
        return false;
    }

    private int CalcRecruitRounds(bool treated, double crewFactor)
    {
        int sailors = _bs.PlayerShips.Sum(s => (int)s.SailorCount);
        int req = _bs.PlayerShips.Sum(s => R.Ships.RequiredCrew(s));
        int cap = _bs.PlayerShips.Sum(s => R.Ships.MaxCrewCapacity(s));
        int target = Math.Min(cap, (int)(req * Math.Max(1.05, crewFactor)) + 2);
        int deficit = target - sailors;
        if (deficit <= 0 && !_bs.PlayerShips.Any(s => s.SailorCount == 0)) return 0;
        int cost = W.Towns[Town].EconomyDev / 5 + 500;
        int perRound = Math.Max(1, cost / (treated ? 19 : 48));
        int rounds = (int)Math.Ceiling(Math.Max(1, deficit) / (double)perRound);
        long afford = Math.Max(0, (_bs.Gold - 1000) / cost);
        return (int)Math.Min(rounds, afford);
    }

    // ───────────────────────── 其他等待點 ─────────────────────────

    public bool HandleOther(PendingInput p)
    {
        if (_current == null) return false;
        PortOrder o = _current;

        switch (p.Kind)
        {
            case PendingKind.Ship:
                var list = p.ShipChoices ?? Array.Empty<ShipChoice>();
                if (p.ShipKind == ShipSelectKind.BuyCustom && o.Kind == OrderKind.BuyCustomShip)
                {
                    if (_bs.ShipCount >= 5 || (_bs.ShipCount > _customShipCountBefore))
                        return _ui.Do(new SelectShipSlot(-1), "特訂完成");
                    int idx = list.ToList().FindIndex(c => c.ShipId == o.TargetShipId && c.Enabled);
                    if (idx < 0) idx = list.ToList().FindIndex(c => c.ShipTypeId == 25 && c.Enabled);
                    if (idx >= 0 && list[idx].Price <= _bs.Gold - o.ReserveGold)
                        return _ui.Do(new SelectShipSlot(idx), $"特訂複製 {list[idx].Name}");
                    return _ui.Do(new SelectShipSlot(-1), "特訂取消");
                }
                if (p.ShipKind == ShipSelectKind.BuyStandard && o.Kind == OrderKind.BuyNewShip)
                {
                    long budget = Math.Max(0, (long)_bs.Gold - o.ReserveGold);
                    int idx = list.ToList().FindIndex(c => c.Enabled && c.ShipTypeId == o.TargetShipId && c.Price <= budget);
                    if (idx < 0)
                    {
                        idx = Enumerable.Range(0, list.Count)
                            .Where(i => list[i].Enabled && list[i].Price <= budget)
                            .OrderByDescending(i => list[i].Price)
                            .DefaultIfEmpty(-1)
                            .First();
                    }
                    if (idx >= 0) return _ui.Do(new SelectShipSlot(idx), $"購買標準船 {list[idx].Name}");
                    return _ui.Do(new SelectShipSlot(-1), "買船取消");
                }
                if (p.ShipKind == ShipSelectKind.Remodel && o.Kind == OrderKind.RemodelShip)
                {
                    if (!IsOrderSatisfied(o))
                    {
                        int idx = list.ToList().FindIndex(c => c.ShipId == o.TargetShipId);
                        if (idx >= 0) return _ui.Do(new SelectShipSlot(idx), $"選船改造 #{o.TargetShipId}");
                    }
                    return _ui.Do(new SelectShipSlot(-1), "改造完成");
                }
                if (p.ShipKind == ShipSelectKind.Sell && o.Kind == OrderKind.SellShip)
                {
                    int idx = IsOrderSatisfied(o) ? -1 : list.ToList().FindIndex(c => c.ShipId == o.TargetShipId);
                    return _ui.Do(new SelectShipSlot(idx), idx >= 0 ? $"賣船 #{o.TargetShipId}" : "賣船完成");
                }
                if (p.ShipKind == ShipSelectKind.Repair && o.Kind == OrderKind.RepairAll)
                {
                    return _ui.Do(new SelectShipSlot(list.Count > 0 ? 0 : -1), "修船");
                }
                if (p.ShipKind == ShipSelectKind.DockCaptain && o.Kind == OrderKind.AppointCaptain && !_captainShipPicked)
                {
                    _captainShipPicked = true;
                    int idx = list.ToList().FindIndex(c => c.ShipId == o.TargetShipId);
                    if (idx >= 0) return _ui.Do(new SelectShipSlot(idx), $"任命艦長 #{o.TargetShipId}");
                }
                return _ui.Do(new SelectShipSlot(-1));

            case PendingKind.Person when p.Screen == ScreenId.CaptainSelectView && o.Kind == OrderKind.AppointCaptain:
                _facilityDone = true;
                // "captain#<pid> ...": that person (Sevy/Al must be aboard for the E105 baby shark)
                if (o.Why.StartsWith("captain#") && int.TryParse(o.Why[8..].Split(' ')[0], out int capPid) && (p.PersonChoices ?? Array.Empty<int>()).Contains(capPid))
                    return _ui.Do(new SelectPerson(capPid), $"captain {capPid}");
                if (o.Why.StartsWith("flagship") && (p.PersonChoices ?? Array.Empty<int>()).Contains((int)W.ProtagonistId))
                    return _ui.Do(new SelectPerson((int)W.ProtagonistId), "protagonist takes the new flagship");
                if (PickCaptain(p.PersonChoices ?? Array.Empty<int>()) is int cap)
                {
                    if (_log.Count < 4000) _log.Add($"[艦長] d{_bs.ElapsedDays} #{o.TargetShipId} ← 人物 {cap}（命中 {R.Ability.GetPersonStat(cap, 6, 24, 0)}）");
                    return _ui.Do(new SelectPerson(cap), "任命艦長");
                }
                return _ui.Do(new CancelPersonSelect());

            case PendingKind.Text:
                return _ui.Do(new ConfirmShipName(null), "特訂預設船名");

            case PendingKind.Amount:
                int amt = _investAmount;
                _investAmount = 0;
                if (amt > 0 && p.MaxAmount >= p.MinAmount && p.MinAmount > 0)
                {
                    int step = Math.Max(1, p.Step);
                    amt = Math.Clamp(amt, p.MinAmount, p.MaxAmount) / step * step;
                    if (amt < p.MinAmount) amt = p.MinAmount;
                }
                else amt = 0;
                return _ui.Do(new CommercialInvest(amt), $"投資 {amt}");

            case PendingKind.AutoSailTarget:
                return HandleAutoSailTarget(o);

            case PendingKind.Item when p.Screen == ScreenId.ItemInfoView:
                return _ui.Do(o.Kind == OrderKind.GuildBuyItem && p.InfoItemId == o.TargetItemId ? new ConfirmItemInfo() : new CancelItemSelect(), "確認買寶物");

            case PendingKind.Item when o.Kind == OrderKind.GuildSellItem:
                if (!_guildBought && p.ItemIds?.Contains(o.TargetItemId) == true)
                {
                    _guildBought = true;
                    _sellingItem = true;
                    return _ui.Do(new SelectItemSlot(o.TargetItemId), $"公會賣 #{o.TargetItemId}");
                }
                _guildBought = true;
                return _ui.Do(new CancelItemSelect(), "賣完，取消選物");
            case PendingKind.Item:
                if (o.Kind == OrderKind.GuildBuyItem && !_guildBought && p.ItemIds?.Contains(o.TargetItemId) == true)
                {
                    _guildBought = true;
                    return _ui.Do(new SelectItemSlot(o.TargetItemId), $"公會買 #{o.TargetItemId}");
                }
                _guildBought = true;
                return _ui.Do(new CancelItemSelect(), "取消選物");

            case PendingKind.Remodel when p.Remodel is RemodelSession rs:
                return HandleRemodel(o, rs);

            default:
                return false;
        }
    }

    private bool HandleAutoSailTarget(PortOrder o)
    {
        int dest = o.DestinationTownId;
        if (dest < 0) return _ui.Do(new AutoSailGoManual(), "改手動出海");
        if (_autoSailStage == 10)
        {
            _autoSailStage = 11;
            bool fix = DestOnAutoSailFail || SpeedrunFlags.NavFix;
            // A fleet marker on the port opens the overlap menu instead of the town panel; entry 0 is the town.
            if (!_bs.TrySubmit(new ConfirmAutoSailMove())
                && !(fix && _bs.TrySubmit(new PickRouteMapOverlap(0)) && _bs.TrySubmit(new ConfirmAutoSailMove())))
            {
                _log.Add($"[自動移動失敗] d{_bs.ElapsedDays} {_bs.TownName(Town)}({Town}) → {_bs.TownName(dest)}({dest}) fix={fix}");
                if (fix) _nav.SetDestination(SeaDestination.Town(W, dest, o.Why));
                return _ui.Do(new AutoSailGoManual(), "自動移動失敗改手動");
            }
            if (_bs.Pending.Kind == PendingKind.AutoSailTarget) return true;
            _nav.SetDestination(SeaDestination.Town(W, dest, o.Why));
            return true;
        }
        if (_autoSailStage > 4)
        {
            _log.Add($"[自航流程] d{_bs.ElapsedDays} stage {_autoSailStage} > 4 -> manual (dest {dest})");
            _nav.SetDestination(SeaDestination.Town(W, dest, o.Why));
            return _ui.Do(new AutoSailGoManual(), "改手動出海");
        }
        _autoSailStage++;
        if (_autoSailStage == 1 || _autoSailStage == 3)
        {
            if (_bs.TrySubmit(new OpenRouteMapTownInfo(dest))) { _autoSailStage = 10; return true; }
            _log.Add($"[自航流程] d{_bs.ElapsedDays} stage {_autoSailStage} OpenRouteMapTownInfo({dest}) refused: {_bs.LastReject}; area {RouteMapAreaOf(dest)}");
            if (_autoSailStage == 1 && _bs.TrySubmit(new SwitchRouteMapArea(RouteMapAreaOf(dest))))
            {
                _autoSailStage = 2;
                return true;
            }
        }
        _log.Add($"[自航流程] d{_bs.ElapsedDays} stage {_autoSailStage} fell through -> manual (dest {dest}): {_bs.LastReject}");
        _nav.SetDestination(SeaDestination.Town(W, dest, o.Why));
        return _ui.Do(new AutoSailGoManual(), "改手動出海");
    }

    private int RouteMapAreaOf(int town)
    {
        TownStatic st = W.TownStatics[town];
        return st.SeaAreaId switch
        {
            <= 3 => 0,
            <= 9 => 1,
            <= 11 => 2,
            <= 13 => 3,
            <= 15 => 4,
            <= 18 => 5,
            <= 20 => 6,
            _ => R.Sailing.Routes.AreaAt(st.MapX, st.MapY),
        };
    }

    private bool HandleRemodel(PortOrder o, RemodelSession rs)
    {
        if (++_remodelClicksTotal > 60)
        {
            _remodelAborted = true;
            return _ui.Do(new CancelRemodel(), "改造步數上限");
        }

        if (rs.CannonSelectOpen)
        {
            if (o.DesiredCannonId is int dc && rs.CannonChoices.Contains(dc) && dc != rs.CannonId)
                return _ui.Do(new SelectCannon(dc), $"換砲 #{dc}");
            return _ui.Do(new CancelCannonSelect());
        }

        // 1. 艙室改造
        if (o.DesiredCabins is byte[] wantRooms)
        {
            var slots = Enumerable.Range(0, Math.Min(rs.Rooms.Length, wantRooms.Length))
                .Where(i => rs.Rooms[i] != wantRooms[i] && _remodelRoomClicks[i] < 7)
                .OrderByDescending(i => CountOf(rs.Rooms, rs.Rooms[i]) - CountOf(wantRooms, rs.Rooms[i]))
                .ToList();
            if (slots.Count > 0)
            {
                int slot = slots[0];
                _remodelRoomClicks[slot]++;
                if (_bs.TrySubmit(new RemodelAction(slot))) return true;
                // 該格被 Core 拒絕（例如貨艙裝著貨或不可改艙）：標記鎖死並直接試下一格，絕不原地空轉！
                _remodelRoomClicks[slot] = 99;
                return true;
            }
        }

        // 2. 帆種與追加帆（bit 1=橫/縱主帆切換, bit 2=頂帆, bit 3=三角帆）
        if (o.DesiredSails is byte[] wantSail)
        {
            for (int mi = 0; mi < 3 && mi < wantSail.Length && mi < rs.Sail.Length; mi++)
            {
                if (((wantSail[mi] ^ rs.Sail[mi]) & 2) != 0 && _remodelSailClicks[mi] < 2)
                {
                    _remodelSailClicks[mi]++;
                    return _ui.Do(new RemodelAction(RemodelSession.SailTypeControlBase + mi), "切換主帆");
                }
                if (((wantSail[mi] ^ rs.Sail[mi]) & 4) != 0 && _remodelSailClicks[mi] < 4)
                {
                    _remodelSailClicks[mi]++;
                    return _ui.Do(new RemodelAction(RemodelSession.TopSailControlBase + mi), "追加頂帆");
                }
                if (((wantSail[mi] ^ rs.Sail[mi]) & 8) != 0 && _remodelSailClicks[3 + mi] < 2)
                {
                    _remodelSailClicks[3 + mi]++;
                    return _ui.Do(new RemodelAction(RemodelSession.LateenControlBase + mi), "追加三角帆");
                }
            }
        }

        // 3. 船體裝備（船首輪替 / 船尾輪替 / 裝甲板切換）
        if (o.DesiredHullFlags is int wantHull)
        {
            const int bowMask = (1 << 0) | (1 << 6) | (1 << 8);
            const int sternMask = (1 << 1) | (1 << 7);
            if ((rs.Hull & bowMask) != (wantHull & bowMask) && _remodelBowClicks < 4)
            {
                _remodelBowClicks++;
                return _ui.Do(new RemodelAction(RemodelSession.HullBowControl), "調整船首");
            }
            if ((rs.Hull & sternMask) != (wantHull & sternMask) && _remodelSternClicks < 4)
            {
                _remodelSternClicks++;
                return _ui.Do(new RemodelAction(RemodelSession.HullSternControl), "調整船尾");
            }
            if (((rs.Hull ^ wantHull) & (1 << 2)) != 0 && _remodelArmorClicks < 2)
            {
                _remodelArmorClicks++;
                return _ui.Do(new RemodelAction(RemodelSession.HullArmorControl), "調整裝甲");
            }
        }

        // 4. 大砲
        if (o.DesiredCannonId is int cid && cid != rs.CannonId && rs.CannonChoices.Contains(cid) && !_remodelCannonOpened)
        {
            _remodelCannonOpened = true;
            if (_bs.TrySubmit(new OpenCannonSelect())) return true;
            // 若大砲選單被拒（例如船上沒砲台或武裝度不足），略過換砲直接確認其他改裝
        }

        Ship orig = W.Ships[o.TargetShipId];
        bool unchanged = rs.Rooms.SequenceEqual(orig.RoomTypes) && rs.Hull == orig.EquipmentFlags
            && rs.CannonId == orig.CannonId && rs.Sail.SequenceEqual(orig.SailConfig);
        if (unchanged)
        {
            _remodelAborted = true;
            return _ui.Do(new CancelRemodel(), "無需改造");
        }
        if (_bs.TrySubmit(new ConfirmRemodel())) return true;
        // 確定改造被拒（最常見：金幣不足）→ 乾淨取消並結束此指令，絕不空轉耗步數！
        _remodelAborted = true;
        return _ui.Do(new CancelRemodel(), $"改造放棄({(_bs.LastReject ?? "金不足")})");
    }

    private static int CountOf(IReadOnlyList<byte> arr, byte val)
    {
        int c = 0;
        for (int i = 0; i < arr.Count; i++) if (arr[i] == val) c++;
        return c;
    }

    // ───────────────────────── 交易視窗（交易籃投影賣買合一！） ─────────────────────────

    public bool HandleTrade(PendingInput p)
    {
        if (_current == null) return _ui.Escape();
        TradingViewState? tv = _bs.Session.Screen.Trading;
        if (tv == null) return _ui.Escape();
        if (_tradeConfirmSent)
        {
            _tradeDone = true;
            return _ui.Do(new CancelTrade());
        }

        PortOrder o = _current;
        var ships = tv.Ships.Where(s => s.HasShip).Select(s => s.ShipSlot).ToList();

        // claude line: buy N crates of one commodity (story deliveries), sell nothing
        if (o.Why.StartsWith("goods:"))
        {
            int cid = o.TargetItemId;
            if (tv.Offers.Any(of => of.CommodityId == cid)) SeenSells.Add((cid, Town));
            if (_log.Count < 20000) _log.Add($"[GOODS] d{_bs.ElapsedDays} town {Town} want {cid}x{o.MaxBags} have {CratesOf(cid)}+{_goodsBought} offers [{string.Join(",", tv.Offers.Select(of => $"{of.CommodityId}:{of.Price}x{of.Remaining}"))}] empty {tv.CargoSlots.Count(c => c.IsRoom && c.CommodityId == null)} sel {tv.SelectedShipSlot}");
            int newCrates = tv.CargoSlots.Count(c => c.IsRoom && c.IsNewPurchase && c.CommodityId == cid);
            long left = (long)_bs.Gold - o.ReserveGold - tv.TotalExpense;
            OfferView? gOffer = tv.Offers.FirstOrDefault(of => of.CommodityId == cid && of.Remaining > 0 && of.Price <= left);
            if (gOffer != null && CratesOf(cid) + _goodsBought < o.MaxBags)
            {
                if (tv.CargoSlots.Any(c => c.IsRoom && c.CommodityId == null))
                {
                    _goodsBought++;
                    return _ui.Do(new BuySpecialty(gOffer.OfferRow), $"買 {gOffer.Name}（劇情）");
                }
                while (_tradeShipIdx < ships.Count)
                {
                    int slot = ships[_tradeShipIdx++];
                    if (tv.SelectedShipSlot != slot) return _ui.Do(new SelectShip(slot));
                }
                // every hold is full: sell one room of other cargo on the selected ship, then buy into it
                CargoView? dump = tv.CargoSlots.FirstOrDefault(c => c.IsRoom && c.CommodityId is int k && k != cid && !KeepCids.Contains(k) && !c.IsNewPurchase);
                if (dump != null && _goodsDumped < 40)
                {
                    _goodsDumped++;
                    return _ui.Do(new MoveCargoToSell(tv.SelectedShipSlot, dump.CargoSlot), $"騰艙賣 {dump.Name}");
                }
            }
            _tradeDone = true;
            if (tv.TotalExpense == 0) return _ui.Do(new CancelTrade(), $"買不到 {cid}");
            _tradeConfirmSent = true;
            return _ui.Do(new ConfirmTrade(), $"劇情買貨 -{tv.TotalExpense}");
        }
        // Phase 1：先標記所有有利或需出清的貨到賣出籃
        if (!_tradeSellDone)
        {
            while (_tradeShipIdx < ships.Count)
            {
                int slot = ships[_tradeShipIdx];
                if (tv.SelectedShipSlot != slot) return _ui.Do(new SelectShip(slot));
                foreach (CargoView c in tv.CargoSlots)
                {
                    if (!c.IsRoom || c.CommodityId is not int cid || c.IsNewPurchase || _tradeSkipped.Contains((slot, c.CargoSlot)) || KeepCids.Contains(cid)) continue;
                    uint price = c.UnitPrice ?? 0;
                    int cost = c.CostPrice ?? 0;
                    // SellOnly 清倉後不買，LiquidateCargo 清倉後按新目的港補貨。
                    bool sell = o.SellOnly || o.LiquidateCargo || (o.LoopAhead is { } ahead
                        ? price >= ahead.Max(t => _planner.SellPrice(t, cid, c.Grade ?? 1)) // no port ahead in the loop pays more
                        : price > cost || _planner.ShouldSellHere(Town, cid, c.Grade ?? 1, cost, price, true, 1));
                    if (sell) return _ui.Do(new MoveCargoToSell(slot, c.CargoSlot), $"賣 {c.Name}");
                    _tradeSkipped.Add((slot, c.CargoSlot));
                }
                _tradeShipIdx++;
            }
            _tradeSellDone = true;
            _tradeShipIdx = 0;

            // 交易籃投影：用「清空後的空艙數」與「現有金庫＋本趟賣出收入－保留金」計算本港買進清單！
            if (!o.SellOnly && o.DestinationTownId >= 0 && o.DestinationTownId != Town && (_planner.Share(o.DestinationTownId) > 0 || o.Why.StartsWith("spice")))
            {
                int cap = _planner.CargoCapacity();
                int remainingHeld = _tradeSkipped.Count;
                int projFree = Math.Max(0, cap - remainingHeld);
                long projBudget = Math.Max(0, (long)_bs.Gold + tv.TotalIncome - o.ReserveGold);
                _projectedBuyHere = o.LoopAhead is { } ahead
                    ? _planner.BuyAhead(Town, ahead, projFree, projBudget)
                    : _planner.BuyValue(Town, o.DestinationTownId, projFree, projBudget).Buys;
            }
            else
            {
                _projectedBuyHere = new Dictionary<int, uint>();
            }
        }

        // Phase 2：同一交易視窗直接買滿往目的港的高利貨，一次結算只耗 1 天！
        IReadOnlyDictionary<int, uint> want = _projectedBuyHere ?? new Dictionary<int, uint>();
        long budgetLeft = (long)_bs.Gold + tv.TotalIncome - o.ReserveGold - tv.TotalExpense;
        OfferView? offer = tv.Offers
            .Where(of => of.Remaining > 0 && want.TryGetValue(of.CommodityId, out uint sell) && sell > of.Price * 1.08 + 20 && of.Price <= budgetLeft)
            .OrderByDescending(of => (double)want[of.CommodityId] - of.Price)
            .FirstOrDefault();
        if (offer != null)
        {
            while (_tradeShipIdx < ships.Count)
            {
                int slot = ships[_tradeShipIdx];
                if (tv.SelectedShipSlot != slot) return _ui.Do(new SelectShip(slot));
                if (tv.CargoSlots.Any(c => c.IsRoom && c.CommodityId == null))
                    return _ui.Do(new BuySpecialty(offer.OfferRow), $"買 {offer.Name}");
                _tradeShipIdx++;
            }
        }

        if (tv.TotalIncome == 0 && tv.TotalExpense == 0)
        {
            _tradeDone = true;
            return _ui.Do(new CancelTrade(), "無貨可買賣");
        }
        _tradeConfirmSent = true;
        _tradeDone = true;
        return _ui.Do(new ConfirmTrade(), $"單趟賣買結算 +{tv.TotalIncome}/-{tv.TotalExpense}");
    }

    // ───────────────────────── 甲板模板（真實 UI！） ─────────────────────────

    /// <summary>Room type the protagonist should sit in (e.g. 6, the aide's cabin, so she writes the letters); -1 leaves her where she is.</summary>
    public int HeroRoomType { get; set; } = -1;
    /// <summary>claude line: people who must get a flagship cabin when the deck is set (Sevy/Al for the E105 baby shark).</summary>
    public int[] MustBeAboard { get; set; } = Array.Empty<int>();

    private void BuildDeckTarget(DeckTemplate mode)
    {
        _deckTarget.Clear();
        int flagId = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flagId == Uw4Constants.NO_SHIP || flagId >= W.Ships.Length) return;
        byte[] rooms = W.Ships[flagId].RoomTypes;
        var assigned = new HashSet<int> { (int)W.ProtagonistId };
        if (HeroRoomType >= 0)
        {
            int hs = Array.IndexOf(rooms, (byte)HeroRoomType);
            if (hs >= 0) _deckTarget[hs] = (int)W.ProtagonistId;
        }

        // 依模板優先排位：測量室 (3，合格即進！) → 舵輪 (4) → 主計室 (20) → 廚房 (15) → 副官 (6) → 桅杆 (0)
        // 哈希姆 #35 開局雙衝策略：海經 < 3630（海 11 級）坐舵輪 (4)；商經 < 6750（商 15 級）坐主計室 (20)；
        // 若兩者皆達標仍未滿 120（少數亂數點偏低種子），選海經／商經距離下一次升級較近者；一旦達 120 立即晉升測量室 (3)！
        int hashemRoom = DesiredHashemRoom();
        int[] roomOrder = mode == DeckTemplate.Combat
            ? new[] { 3, 8, 6, 20, 4, 15, 7, 19, 13, 0 }
            : SpeedrunFlags.SailFix && SpeedrunFlags.Rich && hashemRoom < 0
                // SAIL_FIX (rich: trade income does not matter): Core's auto-move step counts the people in the first three cabins
                // (the main-sail cabins) with the helm and the surveyor (SailingRules.AutoSailBudget); with one sail hand it sits on the
                // 4 px/tick floor. Only #33, #35 and the later officers may sit there (#32 and #34 are refused: deck_person_limits.json).
                ? new[] { 3, 4, 0, 20, 6, 15, 13, 19 }
            : hashemRoom == 4
                ? new[] { 3, 4, 20, 6, 15, 0, 13, 19 }
                : new[] { 3, 20, 4, 6, 15, 0, 13, 19 };

        foreach (int rt in roomOrder)
        {
            for (int slot = 0; slot < rooms.Length; slot++)
            {
                if (rooms[slot] != rt || _deckTarget.ContainsKey(slot)) continue;
                var cands = R.Deck.RankCandidates(rt)
                    .Where(pid => !assigned.Contains(pid))
                    .ToList();
                int pick = -1;
                if (hashemRoom >= 0 && rt == hashemRoom && cands.Contains(35)) pick = 35;
                else if (cands.Count > 0) pick = cands[0];
                if (pick >= 0)
                {
                    _deckTarget[slot] = pick;
                    assigned.Add(pick);
                }
            }
        }
        // HM_DECK_SEATS="5:3,0:13,0:14" (experiment): room type:person; each takes the first unused slot of that room type
        if (Environment.GetEnvironmentVariable("HM_DECK_SEATS") is { Length: > 0 } seatEnv)
        {
            var used = new HashSet<int>();
            foreach (string pair in seatEnv.Split(','))
            {
                var rp = pair.Split(':').Select(int.Parse).ToArray();
                int slot = Enumerable.Range(0, rooms.Length).Where(i => rooms[i] == rp[0] && !used.Contains(i)).DefaultIfEmpty(-1).First();
                if (slot < 0) continue;
                foreach (var kv in _deckTarget.Where(kv => kv.Value == rp[1]).ToList()) _deckTarget.Remove(kv.Key);
                _deckTarget[slot] = rp[1]; assigned.Add(rp[1]); used.Add(slot);
            }
        }
        foreach (int must in MustBeAboard)
        {
            if (assigned.Contains(must) || _bs.PlayerFleet.ShipInstanceIds.Any(id => id != Uw4Constants.NO_SHIP && id < W.Ships.Length && W.Ships[id].CaptainPersonId == must)) continue;
            // a real seat (the deck refuses the "extra" slots a hull does not have): the template room types, free ones first
            int slot = Enumerable.Range(0, rooms.Length).Where(i => !_deckTarget.ContainsKey(i) && rooms[i] is 0 or 13 or 19 or 15 or 7 or 6 or 20 or 4 or 8).DefaultIfEmpty(-1).First();
            if (slot < 0) slot = Enumerable.Range(0, rooms.Length).Where(i => rooms[i] == 0 && _deckTarget.TryGetValue(i, out int who) && !MustBeAboard.Contains(who)).DefaultIfEmpty(-1).Last();
            if (slot < 0) continue;
            if (_deckTarget.TryGetValue(slot, out int old)) assigned.Remove(old);
            _deckTarget[slot] = must;
            assigned.Add(must);
        }
    }

    private int DesiredHashemRoom()
    {
        // 若已有任何人合格測量室（如查理 #21 或哈希姆達 120），不再為衝測量犧牲甲板最優排位
        if (R.Deck.RankCandidates(3).Count > 0) return -1;
        Person h = W.GetPerson(35);
        if (h.SeaExp < 3630) return 4;   // 舵輪衝海 11 級（只差 130）
        if (h.TradeExp < 6750) return 20; // 主計衝商 15 級（只差 250）
        int seaLv = AbilityRules.ExpLevel(h.SeaExp);
        int trLv = AbilityRules.ExpLevel(h.TradeExp);
        int seaNeed = 30 * (seaLv + 1) * (seaLv + 1) - (int)h.SeaExp;
        int trNeed = 30 * (trLv + 1) * (trLv + 1) - (int)h.TradeExp;
        return seaNeed <= trNeed ? 4 : 20;
    }

    private int _equipTries;

    public bool Wears(int person, int item) => person >= 0 && person < W.Persons.Length && W.Persons[person].EquippedItems.Contains((byte)item);

    /// <summary>duet EquipItem: deck → info mode → roster → pick the person → free equip slot → pick the item → close → yes.</summary>
    private bool HandleEquip(PendingInput p, PortOrder o)
    {
        int person = o.FacilityId, item = o.TargetItemId;
        bool done = Wears(person, item) || ++_equipTries > 40;
        if (_log.Count < 8000) _log.Add($"[EQUIP] {p.Screen} {p.Panel?.GetType().Name} done={done} try={_equipTries}");
        switch (p.Panel)
        {
            case DeckPanel deck:
                if (deck.EventFlashSlot >= 0) return _ui.Do(new DeckOp(DeckOpKind.EventAdvance));
                if (done) return _ui.Do(new DeckOp(DeckOpKind.Leave), "裝備完成");
                if (deck.Personnel) return _ui.Do(new DeckOp(DeckOpKind.ToggleMode));
                return _ui.Do(new DeckOp(DeckOpKind.Roster), "一覽");
            case PersonStatusPanel ps:
                if (done) return _ui.Do(new PanelOp(PanelOpKind.Close));
                if (ps.PersonId != person)
                    return ps.Roster != null && ps.Roster.People.Any(c => c.PersonId == person)
                        ? _ui.Do(new PanelOp(PanelOpKind.Pick, person))
                        : _ui.Do(new PanelOp(PanelOpKind.Close));
                for (int s = 0; s < W.Persons[person].EquippedItems.Length && s < 5; s++)
                    if (W.Persons[person].EquippedItems[s] == 209 && R.Deck.EquippableItems(s, person).Contains(item))
                        return _ui.Do(new PanelOp(PanelOpKind.EquipSlot, s), $"裝備格 {s}");
                _equipTries = 99;
                return _ui.Do(new PanelOp(PanelOpKind.Close), "沒有可裝的格");
            case EquipListPanel:
                return _ui.Do(new PanelOp(done ? PanelOpKind.Close : PanelOpKind.Pick, item));
            case ItemDetailPanel:
                return _ui.Do(new PanelOp(PanelOpKind.Close));
            default:
                return _ui.Escape();
        }
    }

    public bool HandleDeck(PendingInput p)
    {
        if (_current is { Kind: OrderKind.EquipItem } eo) return HandleEquip(p, eo);
        if (p.Panel is DeckPanel { VictoryFlash: true }) return _ui.Do(new DeckOp(DeckOpKind.EventAdvance));
        if (++_deckOps > 50)
            return p.Panel is DeckPanel ? _ui.Do(new DeckOp(DeckOpKind.Leave)) : _ui.Do(new PanelOp(PanelOpKind.Close));

        switch (p.Panel)
        {
            case DeckPanel deck:
                if (deck.EventFlashSlot >= 0) return _ui.Do(new DeckOp(DeckOpKind.EventAdvance));
                if (!deck.Personnel) return _ui.Do(new DeckOp(DeckOpKind.ToggleMode));
                if (deck.RegisterMenuOpen) return _ui.Do(new DeckOp(DeckOpKind.Leave));

                if (deck.HeldPersonId != Uw4Constants.NO_PERSON)
                {
                    int held = deck.HeldPersonId;
                    foreach (var kv in _deckTarget)
                    {
                        if (kv.Value != held) continue;
                        var sv = deck.Slots.FirstOrDefault(s => s.Slot == kv.Key);
                        if (sv != null && sv.PersonId != held && !_deckTried.Contains(kv.Key * 1000 + held))
                        {
                            _deckTried.Add(kv.Key * 1000 + held);
                            return _ui.Do(new DeckOp(DeckOpKind.Slot, kv.Key), $"任命 {sv.RoomName}");
                        }
                    }
                    return _ui.Do(new DeckOp(DeckOpKind.Unassigned));
                }

                foreach (var kv in _deckTarget)
                {
                    var sv = deck.Slots.FirstOrDefault(s => s.Slot == kv.Key);
                    if (sv == null || sv.PersonId == kv.Value) continue;
                    int key = kv.Key * 1000 + kv.Value;
                    if (_deckTried.Contains(key)) continue;
                    var src = deck.Slots.FirstOrDefault(s => s.PersonId == kv.Value);
                    if (src != null) return _ui.Do(new DeckOp(DeckOpKind.Slot, src.Slot));
                    if (deck.HasUnassigned)
                    {
                        _deckPickUnassigned = kv.Value;
                        return _ui.Do(new DeckOp(DeckOpKind.Unassigned));
                    }
                    _deckTried.Add(key);
                }
                return _ui.Do(new DeckOp(DeckOpKind.Leave), "甲板配置完成");

            case PersonSelectPanel ps:
                if (_deckPickUnassigned >= 0)
                {
                    int pick = _deckPickUnassigned;
                    _deckPickUnassigned = -1;
                    if (ps.SelectMode && ps.People.Any(c => c.PersonId == pick && !c.Assigned))
                        return _ui.Do(new PanelOp(PanelOpKind.Pick, pick));
                }
                return _ui.Do(new PanelOp(PanelOpKind.Cancel));

            default:
                return _ui.Escape();
        }
    }

    // ───────────────────────── 是／否決策 ─────────────────────────

    private bool _reqAccepting;
    private bool _sellingItem;
    private bool _treatFarmAsk;
    private bool _slanderPicked, _slanderSent;
    private int _slanderForcePicks;
    public int SlanderSent { get; set; }
    public int SlanderNoMenu { get; set; }
    private int _goodsBought, _goodsDumped;
    /// <summary>Cargo rooms holding commodity cid across the player fleet.</summary>
    /// <summary>Story goods (deliveries): ordinary trading never sells them.</summary>
    public HashSet<int> KeepCids { get; } = new();
    /// <summary>(commodity, town) pairs whose market listed the commodity (even sold out): worth waiting there for restock.</summary>
    public readonly HashSet<(int Cid, int Town)> SeenSells = new();
    public int CratesOf(int cid)
    {
        int n = 0;
        foreach (byte sid in _bs.PlayerFleet.ShipInstanceIds)
            if (sid != Uw4Constants.NO_SHIP && sid < W.Ships.Length)
                n += W.Ships[sid].CargoSlots.Count(c => c.CommodityId == cid);
        return n;
    }
    private bool _treatNextIsTreat = true;
    private bool _drinkBurn;
    public long DrinkCount { get; set; }
    public long TreatHits { get; set; }
    /// <summary>The next rand(n) the game will roll (GameRng: MSVC LCG, 15-bit output mod n). Reading only.</summary>
    private int _burnTalks;
    private uint _burnLeaveState;
    /// <summary>Dice rolled between leaving the plaza and the treat's rand(30) (town walk, tavern entry, menu). Measured.</summary>
    public int TreatOffset { get; set; } = 0;
    /// <summary>The (j+1)-th next rand(n), reading the state only.</summary>
    private int PeekAt(int j, int n)
    {
        uint st = W.RngState;
        for (int k = 0; k <= j; k++) st = unchecked(st * 214013u + 2531011u);
        return (int)((st >> 16) & 32767u) % n;
    }
    private int PeekRand(int n)
    {
        uint st = unchecked(W.RngState * 214013u + 2531011u);
        return (int)((st >> 16) & 32767u) % n;
    }
    public long TreatCount { get; set; }
    public long TreatCap { get; set; } = 10_000_000;
    private int RegionInf(int town) => W.Forces[W.PlayerForceId].SeaAreaInfluence[TownQueries.RegionOf(W, town)];

    /// <summary>B money engine: items whose gift ends a plaza farm (set by the runner), talks so far, and a safety cap.</summary>
    public HashSet<int> PlazaGiftItems { get; } = new();
    public long PlazaTalks { get; set; }
    public long PlazaTalkCap { get; set; } = 5_000_000;
    public int PlazaShopIndex { get; set; } = -1;
    private HashSet<int>? _plazaOwnedAtStart;
    /// <summary>A gift arrived since this farm order started (an item of the set became owned).</summary>
    private bool PlazaGiftOwned()
    {
        var owned = PlazaGiftItems.Where(i => i >= 0 && i < W.Items.Length && (W.Items[i].Flags & 4) != 0).ToHashSet();
        _plazaOwnedAtStart ??= owned;
        return owned.Except(_plazaOwnedAtStart).Any();
    }

    /// <summary>Shop whose goods share no category with the town's trend slots: then ShopTalk always rolls the rand(10000) gift.</summary>
    private int PlazaShopPick(PendingInput p)
    {
        if (PlazaShopIndex >= 0) return PlazaShopIndex;
        var t = W.Towns[Town];
        var trendCats = t.TrendSlots.Where(x => x.CommodityId != Uw4Constants.NO_COMMODITY && x.CommodityId < W.Commodities.Length)
            .Select(x => (int)W.Commodities[x.CommodityId].CategoryId).ToHashSet();
        foreach (var sh in new PlazaRules(R).Shops(Town))
        {
            bool match = sh.CommodityId != Uw4Constants.NO_COMMODITY && sh.CommodityId < W.Commodities.Length && trendCats.Contains(W.Commodities[sh.CommodityId].CategoryId);
            if (!match) { PlazaShopIndex = sh.Index; return sh.Index; }
        }
        return -1;
    }

    /// <summary>claude line: forces whose incoming truce offers are refused (houses being squeezed out).</summary>
    public Func<int, bool>? KeepWar { get; set; }

    public bool? DecideYesNo(YesNoAsk a)
    {
        if (Uw4.Bot.Player.PortManager.IncomingTrucePolicy(_bs, a, KeepWar) is bool truce) return truce;
        if (_current?.Kind == OrderKind.Slander) return true; // confirm the plan (and the low-odds warning)
        if (a.MsgId == 402) return true; // a bribe settles: pay the broker
        if (_current?.Kind == OrderKind.SellShip) return true;
        if (_current?.Kind == OrderKind.TreatFarm)
        {
            if (_treatFarmAsk)
            {
                _treatFarmAsk = false;
                bool hit = PeekRand(30) == 0; // TreatAll rolls rand(30) right after this answer
                if (TreatCount <= 12 && _log.Count < 20000)
                {
                    uint st = _burnLeaveState; int dist = -1;
                    for (int k = 0; k < 5000; k++) { if (st == W.RngState) { dist = k; break; } st = unchecked(st * 214013u + 2531011u); }
                    _log.Add($"[TREATDBG] rolls since plaza exit {dist}");
                }
                if (TreatCount <= 12 && _log.Count < 20000) _log.Add($"[TREATDBG] state {W.RngState} peek30 {PeekRand(30)} next {string.Join(",", Enumerable.Range(0, 6).Select(j => PeekAt(j, 30)))} msg {a.MsgId}");
                if (hit) TreatHits++;
                return hit;
            }
            return false; // barmaid "another drink?" and anything else: no
        }
        if (_current?.Kind == OrderKind.GuildSellItem && _sellingItem)
        {
            _sellingItem = false;
            return true;
        }
        if (_current?.Kind == OrderKind.AcceptRequest && _reqAccepting)
        {
            _reqAccepting = false;
            if (_log.Count < 20000) _log.Add($"[REQ] d{_bs.ElapsedDays} accept yes (msg {a.MsgId})");
            return true;
        }
        if (_treatingAll && _current?.Kind == OrderKind.RecruitSailors)
        {
            _treatingAll = false;
            return true;
        }
        if (a.MsgId is 948 or 949 or 310 or 257) return true; // 特訂確認與命名
        if (a.MsgId is 54 or 958 or 951 or 957 or 961) return true; // 補給
        if (a.MsgId == 962) return false; // 維持 50/50 補給比例
        if (a.MsgId is 947 or 945) return true; // 修船
        if (a.Has("再募集嗎"))
        {
            _recruitRounds--;
            return _recruitRounds > 0;
        }
        if (a.Has("募集水手")) return _recruitRounds > 0;
        if (_current?.Kind == OrderKind.RestAtInn && (a.BaseScreen == ScreenId.InnMenu || a.Has("住宿") || a.Has("休息")))
            return true;
        if (_current?.Kind == OrderKind.Drink && a.MsgId == 64) return true;
        if (_current?.Kind == OrderKind.Drink && a.MsgId == 991) return _current.TargetItemId >= 0;
        if (_current?.Kind is OrderKind.SendDeclareWar or OrderKind.SendTruce or OrderKind.SendGoodwill && (a.Has("親善") || a.Has("宣戰") || a.Has("停戰") || a.Has("文書") || a.MsgId is >= 1730 and <= 1744))
            return true;
        if (a.BaseScreen == ScreenId.TradingView) return true;
        if (a.BaseScreen == ScreenId.DeckRemodelView) return true;
        if (_current?.Kind == OrderKind.EquipItem && a.MsgId == 351) return true;
        return null;
    }
}
