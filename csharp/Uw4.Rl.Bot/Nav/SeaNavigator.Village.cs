using Uw4.Bot.Harness;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Core.Text;
using Uw4.Data;

namespace Uw4.Bot.Nav;

/// <summary>
/// Phase 4.0 突破點 4：長航段順路停靠補給村（七主角共用；資料全部來自 Core 的 SupplyVillageRules）。
/// Core：答「是」停靠時 SupplyVillageRules.BeginStop 把 PlayerFleetVoyageStartTick 歸零（連續航行天數歸零 → FleetDailyRules 每天「累了」的機率重算），
/// 「補給」把每船水糧直接設滿（物資倉庫 × 50）、id%3==0 的村能免費修船、偶數村能住宿（疲勞 0、壞血病／鼠患解除）。
/// 拉斐爾 3.9 種子 1 死在 (21642,12909)——盧安達→開普敦逆風南下 57 天疲勞 100，卡里比布村（#9，21600,12544）就在正中間。
/// </summary>
public sealed partial class SeaNavigator
{
    private SeaDestination? _villageResume;
    private int _villageTarget = -1;
    private uint _villageSince;
    private uint _villageNearSince;
    private bool _villageDocked;
    private readonly Dictionary<int, long> _villageVisited = new();
    private readonly Dictionary<int, long> _villageFailed = new();
    private long _villageCheckDay = -1;
    private int _villageExtends;
    private double _villageEstDays;

    /// <summary>補給村詢問停靠時：正在順路去補給村就停。</summary>
    public bool VillageDetourActive => _villageTarget >= 0;

    /// <summary>BasePlayer 的補給村選單呼叫：記下已停靠（出港後恢復原目的地）。</summary>
    public void OnVillageMenu()
    {
        if (_villageTarget >= 0 && !_villageDocked)
        {
            _villageDocked = true;
            _bs.P40.Add("village.stop");
        }
        else if (_villageTarget < 0) _bs.P40.Add("village.stop.other");
    }

    /// <summary>v11b docking fix (UW4SR_VILLAGE=1), and with AFRICA_FIX always for Kalibib (9 of 15 baseline stops gave up outside its dock ring).</summary>
    private static bool VillageFixFor(int village) => SpeedrunFlags.VillageFix || (SpeedrunFlags.AfricaFix && village == KalibibVillage);

    /// <summary>連續航行天數（Core：從 PlayerFleetVoyageStartTick 起算，每天 48 tick）。</summary>
    private int VoyageDays() => (int)((W.WorldTick - W.PlayerFleetVoyageStartTick) / (uint)BotSession.TicksPerDay);

    /// <summary>海上每一步：要不要順路去補給村／停靠完要不要回原目的地。</summary>
    private void VillageDetour(int x, int y)
    {
        if (Phase40Flags.NoVillage || Destination == null) return;
        if (SuppressVillageDetour && _villageTarget < 0) return;
        if (_villageTarget >= 0)
        {
            bool ours = Destination.Why.StartsWith("補給村順路", StringComparison.Ordinal);
            if (!ours)
            {
                // 別人（緊急改道、主線）改了目的地：放棄順路，不恢復。
                _villageTarget = -1;
                _villageResume = null;
                _villageNearSince = 0;
                _villageDocked = false;
                return;
            }
            double since = (W.WorldTick - _villageSince) / (double)BotSession.TicksPerDay;
            double distSpot = PassMap.PixelDistance(x, y, Destination.X, Destination.Y);
            bool fix = VillageFixFor(_villageTarget);
            // v11b（第 24 節）：23/24 座沿岸補給村的停靠海格距村心 25.3px（Core 停靠圈 32px）；舊的 dist<24 在距村心 33~49px 就成立，
            // 再用「總繞行時間 since>1.5」判放棄 → 卡里比布 #9 停靠圈外 1.6px 放棄回開普敦餓死。改成真正到停靠海格（<10px）或進 Core 停靠圈才起算 1.5 天。
            bool near;
            double nearDays = 0;
            if (fix)
            {
                SupplyVillage? tv = _q.For(W).Villages.Village(_villageTarget);
                near = distSpot < 10 || (tv != null && _q.For(W).Villages.Distance2(tv) < SupplyVillageRules.DockDistance2);
                if (!near) _villageNearSince = 0;
                else if (_villageNearSince == 0) _villageNearSince = W.WorldTick;
                if (_villageNearSince != 0) nearDays = (W.WorldTick - _villageNearSince) / (double)BotSession.TicksPerDay;
            }
            else
            {
                near = distSpot < 24;
                nearDays = since;
            }
            // Phase 4.1：逾時改成「估計航程 ×1.8＋2」（至少 12 天）；逾時時若村子比原目的地近、水糧撐得到村子就繼續去村子（最多延 2 次）——
            // 4.0 麗璐第 2265 天逆風南下往卡里比布，12 天沒到就放棄、掉頭回開普敦（還要 17 天、只剩 8 天水糧）→ 第 2315 天斷糧。
            double limit = Phase41Flags.NoStarveFix ? 12 : Math.Max(12, _villageEstDays * 1.8 + 2);
            if (!_villageDocked && since > limit && !near && !Phase41Flags.NoStarveFix && _villageExtends < 2 && _villageResume?.TownId is int rt)
            {
                double spd = Math.Max(20, Math.Max(PixelsPerDay, LongPixelsPerDay * 0.8));
                double toVillage = distSpot * 1.3 / spd + 1;
                if ((fix && distSpot < 80 && SailableDays() >= 2) || (toVillage < EstimateDays(x, y, rt) && SailableDays() >= toVillage * 1.15)
                    || (SpeedrunFlags.AfricaFix && _villageTarget == KalibibVillage && toVillage + 1 <= StarveReach()))
                {
                    _villageExtends++;
                    _villageSince = W.WorldTick;
                    _villageEstDays = fix ? Math.Max(2, toVillage) : toVillage;
                    _bs.P41.Add("village.extend");
                    if (_log.Count < 20000) _log.Add($"[補給村] 第 {_bs.ElapsedDays} 天 去村 #{_villageTarget} 逾時但村子較近（約 {toVillage:F0} 天、可航行 {SailableDays()} 天）→ 繼續去村子（第 {_villageExtends} 次延長）");
                    return;
                }
            }
            if (_villageDocked || since > limit || (near && nearDays > 1.5 && VoyageDays() > 1))
            {
                SeaDestination? back = _villageResume;
                int id = _villageTarget;
                _villageVisited[id] = _bs.ElapsedDays;
                _villageTarget = -1;
                _villageResume = null;
                _villageNearSince = 0;
                bool docked = _villageDocked;
                _villageDocked = false;
                if (fix && !docked)
                {
                    // 沒停成：這座村 180 天內不再選；剩餘水糧撐不到原目的港就改停最近港，不硬衝餓死。
                    // AFRICA_FIX: Kalibib is the only refill on the Cape leg; a missed stop must not shut it for half a year.
                    if (!(SpeedrunFlags.AfricaFix && id == KalibibVillage)) _villageFailed[id] = _bs.ElapsedDays + 180;
                    if (back?.TownId is int bt0 && SailableDays() < EstimateDays(x, y, bt0) + 2)
                    {
                        int safeAlt = NearestKnownTown(x, y);
                        if (safeAlt >= 0 && safeAlt != bt0 && EstimateDays(x, y, safeAlt) < EstimateDays(x, y, bt0))
                        {
                            if (_log.Count < 20000) _log.Add($"[補給村] 第 {_bs.ElapsedDays} 天 沒停成（冷卻180天）村 #{id}，可航行 {SailableDays()} 天不足到 {_bs.TownName(bt0)} → 改停最近港 {_bs.TownName(safeAlt)}");
                            SetDestination(SeaDestination.Town(W, safeAlt, "緊急：補給村放棄改最近港"));
                            return;
                        }
                    }
                }
                if (_log.Count < 20000) _log.Add($"[補給村] 第 {_bs.ElapsedDays} 天 {(docked ? "停靠完" : "沒停成（放棄）")} 村 #{id} → 回原目的地 {(back?.TownId is int bt ? _bs.TownName(bt) : "?")}（疲勞 {_bs.PlayerFleet.Fatigue}、可航行 {SailableDays()} 天）");
                if (back != null) SetDestination(back);
            }
            return;
        }
        bool villageQuest = !Phase42Flags.NoEscape42 && Destination.TownId == null && Destination.Why.Contains("補給村");
        if ((Destination.TownId is not int && !villageQuest) || Destination.Why.StartsWith("緊急", StringComparison.Ordinal) || _bs.ElapsedDays == _villageCheckDay) return;
        _villageCheckDay = _bs.ElapsedDays;
        int fat = _bs.PlayerFleet.Fatigue;
        int status = W.PlayerFleetStatus;
        int voyage = VoyageDays();
        int tx0 = Destination.TownId is int destId ? W.TownStatics[destId].SeaEntryX : Destination.X;
        int ty0 = Destination.TownId is int destId2 ? W.TownStatics[destId2].SeaEntryY : Destination.Y;
        double direct = PassMap.PixelDistance(x, y, tx0, ty0);
        double speed = Math.Max(20, Math.Max(PixelsPerDay, LongPixelsPerDay * 0.9));
        double remain = Destination.TownId is int destId3 ? EstimateDays(x, y, destId3) : direct * 1.35 / speed;
        bool ailing = status is 0 or 1 or 23;
        bool want = fat >= 40 || ailing || (voyage >= 12 && remain >= 5) || (fat >= 25 && remain >= 10)
            || (!Uw4.Bot.Player.Phase43Flags.NoCommit43 && remain >= 5 && SailableDays() < remain * 1.25)
            || (villageQuest && (SailableDays() < remain * 1.2 || remain >= 15))
            // AFRICA_FIX: a long African leg always takes the free refill on the way (Luanda -> Cape Town passes Kalibib).
            || (SpeedrunFlags.AfricaFix && remain >= 10 && AfricaLeg());
        if (!want) return;
        string destLabel = Destination.TownId is int dl ? _bs.TownName(dl) : Destination.Why;
        int best = -1;
        (int X, int Y) bestSpot = default;
        double bestCost = double.MaxValue;
        foreach (SupplyVillage v in _q.For(W).Villages.Villages)
        {
            if (_villageVisited.TryGetValue(v.Id, out long vd) && _bs.ElapsedDays - vd < 20) continue;
            if (_villageFailed.TryGetValue(v.Id, out long failUntil) && _bs.ElapsedDays < failUntil) continue;
            int cx = v.X + 16, cy = v.Y + 16;
            if (villageQuest && PassMap.PixelDistance(cx, cy, tx0, ty0) < 80) continue;
            (int X, int Y) spot;
            if (Map.LevelAtPixel(cx, cy) > 0 && (!VillageFixFor(v.Id)
                || !Sail.IsBlocked(cx * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2, cy * Uw4Constants.FINE_SCALE + Uw4Constants.FINE_SCALE / 2)))
                spot = (cx, cy);
            else if (Map.NearestSea(cx, cy, 2) is (int tx, int ty))
            {
                spot = (tx * PassMap.Tile + PassMap.Tile / 2, ty * PassMap.Tile + PassMap.Tile / 2);
                if (PassMap.PixelDistance(spot.X, spot.Y, cx, cy) > 28) continue;
            }
            else continue;
            double dv = PassMap.PixelDistance(x, y, spot.X, spot.Y);
            if (dv < 40 || dv > direct * 0.9) continue;
            double dd = PassMap.PixelDistance(spot.X, spot.Y, tx0, ty0);
            if (dv + dd > direct * 1.2 + 300) continue;
            if (dv * 1.4 / speed + 1 > SailableDays() - 1) continue;
            double cost = dv + dd;
            if (cost < bestCost)
            {
                bestCost = cost;
                best = v.Id;
                bestSpot = spot;
            }
        }
        if (best < 0) return;
        _villageResume = Destination;
        _villageTarget = best;
        _villageSince = W.WorldTick;
        _villageNearSince = 0;
        _villageExtends = 0;
        _villageEstDays = PassMap.PixelDistance(x, y, bestSpot.X, bestSpot.Y) * 1.4 / speed + 1;
        _villageDocked = false;
        _bs.P40.Add("village.divert");
        string name = _q.For(W).Villages.VillageName(best);
        if (_log.Count < 20000) _log.Add($"[補給村] 第 {_bs.ElapsedDays} 天 ({x},{y}) 往 {destLabel} 還要約 {remain:F0} 天、連續航行 {voyage} 天、疲勞 {fat}、狀態 {status} → 順路停靠補給村 {name}#{best}（繞 {bestCost - direct:F0} 像素）");
        _bs.P40.Note($"第 {_bs.ElapsedDays} 天 順路停靠補給村 {name}#{best}（往 {destLabel}、疲勞 {fat}、連續航行 {voyage} 天）");
        SetDestination(new SeaDestination(null, bestSpot.X, bestSpot.Y, $"補給村順路：{name}"));
    }
}
