using Uw4.Bot.Graph;
using Uw4.Core.Events;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Harness;

/// <summary>不變量發現的嚴重度：P0＝Core 規則或資料壞了；P1＝可疑、需人工確認；Info＝純資訊。</summary>
public enum Severity { P0, P1, Info }

public sealed record InvariantFinding(Severity Severity, string Kind, string Message, int Step, long Day);

/// <summary>
/// 不變量檢查器：入港、每 30 遊戲天、局末各跑一次（呼叫端決定時機）。同一種發現同一則訊息只記一次。
/// 為什麼獨立成類別：Phase 4 搜尋分岔時每個分支都要跑同一套檢查，檢查不能和策略綁在一起。
/// </summary>
public sealed class InvariantOracle
{
    private readonly BotSession _bs;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private int _clockAnomaliesReported;

    public InvariantOracle(BotSession bs, int hero)
    {
        _bs = bs;
        _ = hero;
    }

    public List<InvariantFinding> Findings { get; } = new();

    public int Runs { get; private set; }

    /// <summary>「關閉招牌後的事件」中判為純資訊（別處仍有開放的候選港）的筆數。</summary>
    public SortedSet<string> ClosedSignInfo { get; } = new(StringComparer.Ordinal);

    private void Add(Severity sev, string kind, string message)
    {
        if (!_seen.Add(kind + "|" + message)) return;
        Findings.Add(new InvariantFinding(sev, kind, message, _bs.Steps, _bs.ElapsedDays));
    }

    public void Check(string when)
    {
        Runs++;
        World w = _bs.World;
        if (w.Fleets.Length == 0) return;
        CheckRoundTrip(w, when);
        CheckGold(w);
        CheckFleet(w);
        CheckZombieForces(w);
        CheckEvents();
        CheckClock();
    }

    // 1. World JSON 來回序列化完全一致
    private void CheckRoundTrip(World w, string when)
    {
        try
        {
            string a = w.ToJson();
            string b = World.FromJson(a).ToJson();
            if (a != b)
            {
                int i = 0;
                while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
                int from = Math.Max(0, i - 80);
                Add(Severity.P0, "存檔來回不一致", $"（{when}）第 {i} 字開始不同：…{Slice(a, from, 160)}…");
            }
        }
        catch (Exception ex)
        {
            Add(Severity.P0, "存檔來回當掉", $"（{when}）{ex.GetType().Name}: {ex.Message}");
        }
    }

    // 2. 全勢力金庫不超過原版上限（減成負數會以 uint 回繞成天文數字）
    private void CheckGold(World w)
    {
        for (int f = 0; f < w.Forces.Length; f++)
        {
            if (w.Forces[f].TreasuryGold > 99_999_999u)
                Add(Severity.P0, "金庫超過上限", $"勢力 {f}（{w.Forces[f].Name}）金庫 {w.Forces[f].TreasuryGold} > 99999999（疑似減成負數回繞）");
        }
    }

    // 3. 玩家艦隊編號、旗艦、水手／耐久／貨艙上限
    private void CheckFleet(World w)
    {
        if (w.PlayerFleetId >= w.Fleets.Length)
        {
            Add(Severity.P0, "玩家艦隊編號無效", $"PlayerFleetId {w.PlayerFleetId} ≥ 艦隊表 {w.Fleets.Length}");
            return;
        }
        byte[] ids = w.Fleets[w.PlayerFleetId].ShipInstanceIds;
        int flag = ids.Length > 0 ? ids[0] : Uw4Constants.NO_SHIP;
        if (flag == Uw4Constants.NO_SHIP || flag >= w.Ships.Length)
        {
            Add(Severity.P0, "旗艦無效", $"玩家艦隊 {w.PlayerFleetId} 的旗艦編號 {flag} 無效");
            return;
        }
        RuleBook rb = _bs.Queries.For(w);
        foreach (byte id in ids)
        {
            if (id == Uw4Constants.NO_SHIP || id >= w.Ships.Length) continue;
            Ship s = w.Ships[id];
            int maxCrew = rb.Ships.MaxCrewCapacity(s);
            if (s.SailorCount > maxCrew) Add(Severity.P0, "水手超過上限", $"船 {id}（{s.Name}）水手 {s.SailorCount} > 上限 {maxCrew}");
            if (s.MaxDurability > 0 && s.Durability > s.MaxDurability) Add(Severity.P0, "耐久超過上限", $"船 {id}（{s.Name}）耐久 {s.Durability} > 上限 {s.MaxDurability}");
            int rooms = s.RoomTypes.Count(r => r == Uw4Constants.CARGO_ROOM_TYPE);
            int used = s.CargoSlots.Count(c => c.CommodityId != Uw4Constants.NO_COMMODITY);
            if (used > Math.Max(rooms, 0) && used > 0 && rooms < s.CargoSlots.Length)
                Add(Severity.P1, "貨艙超過房間數", $"船 {id}（{s.Name}）載貨 {used} 格 > 貨艙房 {rooms} 間");
        }
    }

    // 4. 殭屍勢力（P0-1）：全世界 97 港佔有率總和 0，卻還有本據地
    private void CheckZombieForces(World w)
    {
        int forces = Math.Min(Uw4Constants.FORCE_COUNT, w.Forces.Length);
        var share = new int[forces];
        for (int t = 0; t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length; t++)
        {
            foreach (TownForceShare s in w.Towns[t].ForceShares)
            {
                if (s.ForceId < forces) share[s.ForceId] += s.SharePercent;
            }
        }
        for (int f = 0; f < forces; f++)
        {
            if (share[f] == 0 && w.Forces[f].CapitalTownId != Uw4Constants.NO_TOWN)
                Add(Severity.P0, "ZombieForce", $"勢力 {f}（{w.Forces[f].Name}）全世界佔有率 0，本據地仍是 {w.Forces[f].CapitalTownId}（{_bs.TownName(w.Forces[f].CapitalTownId)}）");
        }
    }

    // 5. 跳過／未決事件（不呼叫 EventsBehindClosedSigns：該方法會改動世界／碰 RNG，屬紅線禁止項）
    private void CheckEvents()
    {
        try
        {
            foreach (var e in _bs.Session.SkippedEvents) Add(Severity.P0, "SkippedEvent", $"事件 {e.EventNumber}：{e.Reason}");
            foreach (var e in _bs.Session.UndecidedEvents) Add(Severity.P0, "UndecidedEvent", $"事件 {e.EventNumber}：{e.Reason}");
        }
        catch (Exception ex)
        {
            Add(Severity.P0, "診斷查詢當掉", $"Skipped/Undecided → {ex.GetType().Name}: {ex.Message}");
        }
    }

    // 7. 同世代內 WorldTick 不可倒退（BotSession 每步追蹤，這裡轉成發現）
    private void CheckClock()
    {
        while (_clockAnomaliesReported < _bs.ClockAnomalies.Count)
        {
            Add(Severity.P0, "時鐘倒退", _bs.ClockAnomalies[_clockAnomaliesReported]);
            _clockAnomaliesReported++;
        }
    }

    /// <summary>機器人自己觀察到的異常（當掉、卡死、規則怪異），也收進同一張發現表。</summary>
    public void Report(Severity sev, string kind, string message) => Add(sev, kind, message);

    private static string Slice(string s, int from, int len) => from >= s.Length ? "" : s.Substring(from, Math.Min(len, s.Length - from));
}
