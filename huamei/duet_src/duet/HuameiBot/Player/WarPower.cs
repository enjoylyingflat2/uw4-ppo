using Uw4.Bot.Harness;
using Uw4.Core.Rules;
using Uw4.Core.Text;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>
/// Phase 3.9 戰力估計（七主角共用；全部照 Core 公式算，不讀劇本）：
/// <list type="bullet">
/// <item>船的「戰力」＝(耐久＋2×水手) × 火力係數。火力係數＝√(砲彈威力 ÷ 7)，夾在 0.7～2.2。
/// 砲彈威力照 NavalBattleRules.FireShipGunAt／EmitShell：大砲基礎威力（battle_tables 散彈 1、曲射 2、加農曲射 3、加農 4、重加農／連射 5）
/// × 舷側倍率（3×砲台數＋1）÷ 2。參考值 7＝曲射 2 砲台（電腦艦隊與 Bot 開局常見的配置）。
/// 砲彈打中扣的耐久就是這個威力，所以「4 砲台重加農」(32) 打大船三四發就沉，「2 砲台曲射」(7) 要十幾發——
/// Phase 3.8 的「耐久＋2×水手」完全沒算火力，改造後的戰艦會被嚴重低估。開根號是因為火力只決定「打沉對方要多久」、水手與耐久決定「撐多久」。</item>
/// <item>電腦艦隊的船多半是範本（ShipInstanceIds ≥ 100，BattleData.NpcShips），海上時 MobileShips 沒值（Phase 3.8 只好用 220×船數估）。
/// 這裡照 NavalBattleRules.InitNpcMobileShipStats 算：耐久＝範本最大耐久；水手＝必要＋(容量−必要)×勢力首領十項能力和÷600＋2（亂數 5−rand(6) 取平均）。
/// 只讀資料、不動亂數。</item>
/// </list>
/// </summary>
public sealed class WarPower
{
    private readonly BotSession _bs;

    /// <summary>參考砲彈威力（曲射 2 砲台）。</summary>
    public const double RefShell = 7.0;

    public WarPower(BotSession bs)
    {
        _bs = bs;
    }

    private World W => _bs.World;

    private RuleBook R => _bs.Queries.For(W);

    private BattleData Battle => _bs.Data.Texts.Battle;

    /// <summary>對照實驗：UW4BOT_OLDPOWER=1 改回 Phase 3.8 的「耐久＋2×水手」（不算火力、電腦範本艦用 220×船數）。</summary>
    public static readonly bool OldPower = Environment.GetEnvironmentVariable("UW4BOT_OLDPOWER") == "1" || Phase39Flags.P39Off;

    /// <summary>大砲在海戰的基礎威力（battle_tables.json cannon_specs）。</summary>
    public int CannonBasePower(int cannonId)
    {
        foreach (BattleCannonSpec c in Battle.CannonSpecs) if (c.CannonId == cannonId) return c.BasePower;
        return 1;
    }

    /// <summary>舷側一發的砲彈威力：基礎威力 × (3×砲台數＋1) ÷ 2。</summary>
    public double Shell(int cannonId, byte[] rooms)
    {
        int g = rooms.Count(r => r == 8);
        return Math.Max(0.5, CannonBasePower(cannonId) * (Battle.BroadsideGunRoomMul * g + Battle.BroadsideGunRoomBase) / 2.0);
    }

    public static double FireFactor(double shell) => OldPower ? 1.0 : Math.Clamp(Math.Sqrt(shell / RefShell), 0.7, 2.2);

    public static double Rate(double durability, double sailors, double shell) => (durability + 2.0 * sailors) * FireFactor(shell);

    /// <summary>玩家的一艘船（目前耐久與水手）。</summary>
    public double PlayerShip(Ship s) => Rate(s.Durability, s.SailorCount, Shell(s.CannonId, s.RoomTypes));

    /// <summary>玩家的一艘船「滿耐久＋水手 n 人」時的戰力（規劃用）。</summary>
    public double PlayerShipAt(Ship s, int sailors) => Rate(R.Ships.MaxDurability(s), sailors, Shell(s.CannonId, s.RoomTypes));

    public double MyPower() => _bs.PlayerShips.Sum(PlayerShip);

    /// <summary>某勢力首領的十項能力和（電腦艦隊水手公式用；沒有首領時用 450＝300＋rand(300) 的平均）。</summary>
    private int LeaderStatSum(int force, int commander)
    {
        int pid = force is >= 0 and < 24 && _bs.Data.Texts.ForceLeaderPersonIds.TryGetValue(force, out int lid) ? lid : commander;
        if (pid == Uw4Constants.NO_PERSON || pid >= W.Persons.Length) return 450;
        if (_statCache.TryGetValue(pid, out (long Day, int Sum) c) && _bs.ElapsedDays - c.Day < 60) return c.Sum;
        int sum = 0;
        try { for (int s = 0; s < 10; s++) sum += R.Ability.GetPersonStat(pid, s, 5, 0); }
        catch { sum = 450; }
        _statCache[pid] = (_bs.ElapsedDays, sum);
        return sum;
    }

    private readonly Dictionary<int, (long, int)> _statCache = new();

    /// <summary>電腦範本船（ship slot ≥ 100）的（耐久、估計水手、砲彈威力）。</summary>
    public (int Dur, int Crew, double Shell)? Template(int shipSlot, int statSum)
    {
        int idx = shipSlot - 100;
        if (idx < 0 || idx >= Battle.NpcShips.Count) return null;
        NpcShipTemplate t = Battle.NpcShips[idx];
        if (t.ShipTypeId >= 34) return null; // 海怪另計
        byte[] sail = t.SailConfig is { Length: 3 } ? t.SailConfig : (Battle.ShipTypeSailConfigs.TryGetValue(t.ShipTypeId, out byte[]? sc) ? sc : new byte[3]);
        var tmp = new Ship { ShipTypeId = t.ShipTypeId, EquipmentFlags = t.EquipmentFlags, SailConfig = sail, RoomTypes = t.RoomTypes };
        try
        {
            int dur = R.Ships.MaxDurability(tmp);
            int req = R.Ships.RequiredCrew(tmp);
            int max = R.Ships.MaxCrewCapacity(tmp);
            int crew = Math.Min(max, req + (max - req) * statSum / 600 + 2);
            return (dur, crew, Shell(t.CannonId, t.RoomTypes));
        }
        catch { return null; }
    }

    /// <summary>
    /// 電腦（或其他）艦隊的戰力：參戰槽有值（MobileShips）就用實際耐久／水手；範本船照 InitNpcMobileShipStats 估；
    /// 真船（slot &lt; 100）用船上的耐久、水手。Phase 3.8 口徑（UW4BOT_OLDPOWER=1）：只看 MobileShips，沒值回 0。
    /// </summary>
    public double FleetPower(Fleet f)
    {
        if (OldPower)
        {
            double p0 = 0;
            foreach (byte id in f.MobileShipIds)
            {
                if (id >= W.MobileShips.Length) continue;
                MobileShip ms = W.MobileShips[id];
                if (ms.ShipSlot == Uw4Constants.NO_SHIP) continue;
                p0 += ms.Durability + 2.0 * ms.SailorCount;
            }
            return p0;
        }
        int force = FleetForceOf(f);
        int stat = -1;
        double p = 0;
        for (int k = 0; k < f.ShipInstanceIds.Length; k++)
        {
            int slot = f.ShipInstanceIds[k];
            if (slot == Uw4Constants.NO_SHIP) continue;
            int mid = k < f.MobileShipIds.Length ? f.MobileShipIds[k] : Uw4Constants.NO_MOBILE_SHIP;
            MobileShip? ms = mid < W.MobileShips.Length && W.MobileShips[mid].ShipSlot == slot ? W.MobileShips[mid] : null;
            if (slot < 100)
            {
                if (slot >= W.Ships.Length) continue;
                Ship s = W.Ships[slot];
                int dur = ms?.Durability ?? s.Durability;
                int crew = ms?.SailorCount ?? s.SailorCount;
                p += Rate(dur, crew, Shell(s.CannonId, s.RoomTypes));
                continue;
            }
            if (stat < 0) stat = LeaderStatSum(force, f.CommanderPersonId);
            if (Template(slot, stat) is not (int d, int c, double sh))
            {
                p += ms != null ? ms.Durability + 2.0 * ms.SailorCount : 220;
                continue;
            }
            if (ms != null && (ms.Durability > 0 || ms.SailorCount > 0)) p += Rate(ms.Durability, ms.SailorCount, sh);
            else p += Rate(d, c, sh);
        }
        return p;
    }

    /// <summary>海戰畫面上一艘船的戰力（BattleShipView 有耐久、水手、ShipSlot）。</summary>
    public double ViewShip(int shipSlot, int durability, int sailors)
    {
        if (OldPower) return durability + 2.0 * sailors;
        double shell = RefShell;
        if (shipSlot >= 0 && shipSlot < 100 && shipSlot < W.Ships.Length) shell = Shell(W.Ships[shipSlot].CannonId, W.Ships[shipSlot].RoomTypes);
        else if (shipSlot >= 100 && shipSlot - 100 < Battle.NpcShips.Count) shell = Shell(Battle.NpcShips[shipSlot - 100].CannonId, Battle.NpcShips[shipSlot - 100].RoomTypes);
        return Rate(durability, sailors, shell);
    }

    /// <summary>艦隊所屬勢力（照 Core FleetQueries：由司令推算）。</summary>
    public int FleetForceOf(Fleet f)
    {
        int c = f.CommanderPersonId;
        if (c >= Uw4Constants.NO_PERSON || c >= W.Persons.Length) return Uw4Constants.NO_FORCE;
        if (c == (int)W.ProtagonistId) return W.PlayerPerson.ForceId;
        return W.Persons[c].ForceId;
    }

    /// <summary>
    /// 決戰形態下（每船水手帶到 crew 人、滿耐久）全艦隊的戰力——用來判斷「募滿戰鬥水手之後打不打得過」。
    /// </summary>
    public double PotentialPower(Func<Ship, int> crewOf) => _bs.PlayerShips.Sum(s => PlayerShipAt(s, crewOf(s)));

    /// <summary>大砲基礎射程（battle_tables cannon_specs：#1 曲射與 #5 連射＝98，其餘 70）。</summary>
    public int CannonRange(int cannonId)
    {
        foreach (BattleCannonSpec c in Battle.CannonSpecs) if (c.CannonId == cannonId) return c.BaseRange;
        return 70;
    }

    /// <summary>我方已裝連射砲 #5（射程 98、基礎威力 5）的大型主力艦數（與海戰 kiteDominant 口徑一致：大型船 ≥ 3 砲台，避免 2 砲台誤判可風箏壓制）。</summary>
    public int RapidGunShips() => _bs.PlayerShips.Count(s => s.CannonId == 5 && R.Ships.SizeClass(s) == 2 && s.RoomTypes.Count(r => r == 8) >= 3);

    /// <summary>大砲是否屬於「具威脅的長程重砲」（射程 ≥ 90 且基礎威力 ≥ 4，即只有 #5 連射砲；威力僅 2 的雜魚 #1 曲射砲打不動裝甲戰列艦）。</summary>
    public bool IsDangerousLongRange(int cannonId) => CannonRange(cannonId) >= 90 && CannonBasePower(cannonId) >= 4;

    /// <summary>某艦隊內是否有具威脅的長程重砲（#5 連射砲；全遊戲 107 種 NPC 船範本 0 艘裝 #5）。</summary>
    public bool FleetHasDangerousLongRange(Fleet f)
    {
        for (int k = 0; k < f.ShipInstanceIds.Length; k++)
        {
            int slot = f.ShipInstanceIds[k];
            if (slot == Uw4Constants.NO_SHIP) continue;
            int cid = slot < 100 && slot < W.Ships.Length ? W.Ships[slot].CannonId
                : slot >= 100 && slot - 100 < Battle.NpcShips.Count ? Battle.NpcShips[slot - 100].CannonId : -1;
            if (cid >= 0 && IsDangerousLongRange(cid)) return true;
        }
        return false;
    }

    /// <summary>某勢力所有現役艦隊中是否有具威脅的長程重砲（避免雜魚商船裝威力 2 的 #1 曲射砲就讓全隊 #5 連射砲不敢出擊）。</summary>
    public bool ForceHasDangerousLongRange(int force)
    {
        for (int i = 0; i < W.Fleets.Length; i++)
        {
            if (i == W.PlayerFleetId) continue;
            Fleet f = W.Fleets[i];
            if ((f.NavigationFlags & 1) != 0 || FleetForceOf(f) != force) continue;
            if (FleetHasDangerousLongRange(f)) return true;
        }
        return false;
    }

    /// <summary>我方對這支艦隊是否具備「連射砲 #5 射程 98 無傷風箏壓制力」。</summary>
    public bool HasRapidKiteAgainst(Fleet target)
    {
        if (Phase41Flags.NoRapidKite) return false;
        int flag = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flag == Uw4Constants.NO_SHIP || flag >= W.Ships.Length) return false;
        Ship fs = W.Ships[flag];
        return fs.CannonId == 5 && fs.RoomTypes.Count(r => r == 8) >= 3 && RapidGunShips() >= 3 && !FleetHasDangerousLongRange(target);
    }

    /// <summary>決戰形態補滿水手與耐久後的艦隊潛在戰力（避免在平時精簡水手狀態下誤判自己打不過、進不了決戰形態）。</summary>
    public double PotentialWarPower()
    {
        int days = Math.Max(1, PortManager.WarFormDays);
        return PotentialPower(s =>
        {
            int cap = R.Ships.MaxCrewCapacity(s);
            int sup = s.RoomTypes.Count(r => r == 9);
            int war = Math.Min(cap, Math.Max(R.Ships.RequiredCrew(s), sup * 100 / 2 * 10 / days));
            return Math.Max(s.SailorCount, war);
        });
    }

    /// <summary>
    /// Phase 4.1b/e 戰略評估戰力（供宣戰／攻港／消滅可行性判斷，解決精簡水手雞生蛋死鎖）：
    /// 若我方 ≥ 4 艘大型戰艦裝連射砲 #5（≥ 3 砲台）且目標勢力沒有具威脅長程重砲（威力 ≥ 4 且射程 ≥ 90），無傷放風箏點殺旗艦可擊潰任何白刃水手艦隊；
    /// 前期未裝滿 #5 時嚴格用目前戰力 cur，避免精簡水手冒進宣戰被攔截戰敗。
    /// </summary>
    public double StrategicPower(int targetForce = -1)
    {
        double cur = MyPower();
        if (Phase41Flags.NoRapidKite) return cur;
        int flag = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flag != Uw4Constants.NO_SHIP && flag < W.Ships.Length && W.Ships[flag].CannonId == 5
            && W.Ships[flag].RoomTypes.Count(r => r == 8) >= 3 && RapidGunShips() >= (Phase42Flags.NoRapid42 ? 4 : 3)
            && (targetForce < 0 || !ForceHasDangerousLongRange(targetForce)))
        {
            return Math.Max(cur, 11000.0);
        }
        return cur;
    }
}
