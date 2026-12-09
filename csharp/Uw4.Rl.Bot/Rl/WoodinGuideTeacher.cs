namespace Uw4.Bot.Rl;

/// <summary>
/// 攻略劇本老師（純上層策略，只讀 MacroStepResult 的 obs 與 action_mask 挑選 0..12 槽位，不碰 World／seed）：
/// - 依據 data/wooding_route.json 的真實無回頭環球拓撲：
///   印度洋收 #88 米哈易爾 → 東南亞 (#4, 順收 #21 查理) → 東亞 (#5) → 非洲 (#2, 順購 #166) →
///   地中海 (#1, 亞力山卓收 #37 謝爾＋破巴夏) → 北海 (#0) → 新大陸 (#6, 滅埃斯康特／瑪爾德納德) →
///   印度洋 (#3, 已帶 #37 謝爾秒結) → 直奔巴斯拉 E114 破關。
/// </summary>
public sealed class WoodinGuideTeacher
{
    public sealed record VariantConfig(
        string Name,
        int[] RegionOrder,
        long EarlyTradeGoldTarget,
        long EarlyTradeMaxDay,
        long WarRefitGoldTarget,
        bool UseNagapurAccel);

    public static readonly VariantConfig[] Variants =
    [
        // V0：標準環球線（東亞線先拿易證＋養艦隊，西進收謝爾破巴夏與新大陸，最後回印度洋收尾進巴斯拉）
        new("world_loop",   [4, 5, 2, 1, 0, 6, 3], 120000, 180, 480000, true),
        // V1：速攻環球線（不刻意前期純跑商，直接推印度洋→東南亞→東亞）
        new("fast_loop",    [4, 5, 2, 1, 0, 6, 3],  80000,  90, 400000, true),
        // V2：無納哥普爾合約變體
        new("loop_noaccel", [4, 5, 2, 1, 0, 6, 3], 150000, 220, 520000, false),
        // V3：先北海再地中海（避開早期巴夏，先湊更高戰力）
        new("north_before_med", [4, 5, 2, 0, 1, 6, 3], 120000, 180, 480000, true),
        // V4：印度洋優先（先在印度洋拿前半段再東進）
        new("io_first",     [3, 4, 5, 2, 1, 0, 6], 120000, 180, 480000, true),
        // V5：西進非洲優先（先非洲→地中海→北海→東南亞→東亞→新大陸→印度洋）
        new("west_loop",    [2, 1, 0, 4, 5, 6, 3], 150000, 220, 450000, true),
    ];

    private readonly VariantConfig _cfg;
    private int _stepCount;
    private int _activeRegion = -1;
    private long _regionStartDay;
    private int _regionStartCerts;
    private long _lastFullInvestDay = -999;
    private readonly Dictionary<int, long> _regionCooldownUntil = new();

    public WoodinGuideTeacher(int variantIndex = 0)
    {
        _cfg = Variants[Math.Clamp(variantIndex, 0, Variants.Length - 1)];
    }

    public string VariantName => _cfg.Name;

    public int ChooseAction(MacroStepResult state)
    {
        _stepCount++;
        bool[] mask = state.ActionMask;
        float[] obs = state.Obs;

        // 1. 集齊 7/7 霸證：最高優先直奔結局港（E113 → 巴斯拉 E114）
        if (mask[(int)MacroAction.RushEndingPort])
            return (int)MacroAction.RushEndingPort;

        bool hasMikhail = obs[61] > 0.5f;

        // 2. 開局先在印度洋跑商＋收米哈易爾 #88（只要 #88 還沒入隊就優先推進印度洋，最多到第 360 天）
        if (!hasMikhail && state.Days < 360 && mask[(int)MacroAction.FocusRegion3])
        {
            if (state.Gold < 40000 && state.Days < 120) return (int)MacroAction.TradeMerchant;
            TrackRegion(3, state);
            return (int)MacroAction.FocusRegion3;
        }

        // 3. 資金極短缺時先做一趟純商船跑商
        if (state.Days < _cfg.EarlyTradeMaxDay && state.Gold < _cfg.EarlyTradeGoldTarget && state.Certs == 0)
            return (int)MacroAction.TradeMerchant;

        // 4. 區域加速器（納哥普爾破產合約／順路索法拉 #166 地圖，環境已嚴格檢查可執行性與冷卻）
        if (_cfg.UseNagapurAccel && mask[(int)MacroAction.RegionAccelerator])
            return (int)MacroAction.RegionAccelerator;

        // 5. 戰艦升級：已有 5 艘船且存款達標，主力戰艦不足 4 艘或連射砲 #5 不足 3 艘 → 優先前往高武裝軍港改滿（環境已帶 90 天冷卻）
        float shipRatio = obs[50];
        float rapidRatio = obs[55];
        float warshipRatio = obs[56];
        bool needWarship = warshipRatio < 0.79f && state.Gold >= _cfg.WarRefitGoldTarget;
        bool needRapid = rapidRatio < 0.59f && state.Gold >= Math.Max(_cfg.WarRefitGoldTarget, 550000);
        if (mask[(int)MacroAction.UpgradeWarFleet] && shipRatio >= 0.99f && (needWarship || needRapid))
            return (int)MacroAction.UpgradeWarFleet;

        int remainingRegions = 0;
        for (int r = 0; r < 7; r++)
            if (mask[r]) remainingRegions++;

        // 6. 停滯偵測：還有多個未完海域時，同一主攻大海域超過 550 天未增霸證 → 暫時冷卻 150 天並輪換下一區
        if (_activeRegion >= 0)
        {
            if (state.Certs > _regionStartCerts || !mask[_activeRegion])
            {
                _activeRegion = -1;
            }
            else if (remainingRegions > 1 && state.Days - _regionStartDay >= 550)
            {
                _regionCooldownUntil[_activeRegion] = state.Days + 150;
                _activeRegion = -1;
            }
        }

        // 7. 依環球路線順序挑第一個未完且不在冷卻的大海域
        int nextRegion = -1;
        foreach (int r in _cfg.RegionOrder)
        {
            if (r is >= 0 and < 7 && mask[r] && (!_regionCooldownUntil.TryGetValue(r, out long until) || state.Days >= until))
            {
                nextRegion = r;
                break;
            }
        }
        if (nextRegion < 0)
        {
            foreach (int r in _cfg.RegionOrder)
                if (r is >= 0 and < 7 && mask[r]) { nextRegion = r; break; }
        }

        if (nextRegion >= 0)
        {
            TrackRegion(nextRegion, state);

            bool inTargetRegion = obs[35 + nextRegion] > 0.5f;
            // 硬仗區（地中海 1 巴夏、新大陸 6 埃斯康特／瑪爾德納德）：必須連射砲 #5 ≥ 3 艘且戰力足才主動壓上 AttackFocusForce，避免未成形硬撞巴夏送頭
            float myPower = obs[52] * 5000f;
            float myInf = obs[14 + nextRegion] * 3000f;
            bool rapidReady = rapidRatio >= 0.59f;
            bool hardWarRegion = (nextRegion == 1 && obs[58] > 0.5f && rapidReady)
                || (nextRegion == 6 && (obs[59] > 0.5f || obs[60] > 0.5f) && rapidReady);
            if (inTargetRegion && hardWarRegion && state.FocusRegion == nextRegion && myPower >= 2400f && mask[(int)MacroAction.AttackFocusForce])
                return (int)MacroAction.AttackFocusForce;

            // 人已在該區、勢力值未達 2000 且現金寬裕 → 每 45 天做一次單趟買滿投資加速（不在跨海半路插隊打斷中繼）
            if (inTargetRegion && state.FocusRegion == nextRegion && myInf < 2000f && state.Gold >= 250000
                && state.Days - _lastFullInvestDay >= 45 && mask[(int)MacroAction.FullInvestFocusRegion])
            {
                _lastFullInvestDay = state.Days;
                return (int)MacroAction.FullInvestFocusRegion;
            }

            return nextRegion;
        }

        int fallback = Array.IndexOf(mask, true);
        return fallback >= 0 ? fallback : (int)MacroAction.TradeMerchant;
    }

    private void TrackRegion(int r, MacroStepResult state)
    {
        if (_activeRegion != r)
        {
            _activeRegion = r;
            _regionStartDay = state.Days;
            _regionStartCerts = state.Certs;
        }
    }
}
