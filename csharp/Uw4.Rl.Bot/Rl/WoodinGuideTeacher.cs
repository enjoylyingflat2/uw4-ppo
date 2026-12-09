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
        // V0：提早滅新大陸環球線（地中海裝滿連射砲 #5＋收謝爾後立刻打新大陸，趁埃斯康特城防未滿先滅雙雄，再拿北海回印度洋收尾）
        new("world_loop_nw_early", [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true),
        // V1：原環球線（先北海再新大陸）
        new("world_loop_ns_first", [4, 5, 2, 1, 0, 6, 3], 120000, 180, 500000, true),
        // V2：速攻環球線（前期少純跑商、直推東南亞→東亞）
        new("fast_loop",           [4, 5, 2, 1, 6, 0, 3],  80000,  90, 480000, true),
        // V3：先北海再地中海（先湊滿戰力與資金再碰巴夏）
        new("north_before_med",    [4, 5, 2, 0, 1, 6, 3], 120000, 180, 520000, true),
        // V4：無納哥普爾合約變體
        new("loop_noaccel",        [4, 5, 2, 1, 6, 0, 3], 150000, 220, 520000, false),
        // V5：西進非洲優先（先非洲→地中海→新大陸→北海→東南亞→東亞→印度洋）
        new("west_loop",           [2, 1, 6, 0, 4, 5, 3], 150000, 220, 500000, true),
        // V6：R2 速通節奏（收米哈易爾＋5 船＋22 萬金即提早離印度洋帶著買股本錢衝東南亞、關納哥普爾破產省 10 萬＋100 天、提早杭州連射砲備戰、320 天快轉）
        new("v6_speedrun",         [4, 5, 2, 1, 6, 0, 3], 120000, 180, 420000, false),
        // V7：R2 方案 B 開局（#25 快速 5 船滾雪球＋24 萬無縫換大船＋同 V6 速通節奏，公平頭對頭對照！）
        new("v7_scheme_b",         [4, 5, 2, 1, 6, 0, 3], 120000, 180, 420000, false),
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
    public bool UseSchemeB => _cfg.Name == "v7_scheme_b";

    public int ChooseAction(MacroStepResult state)
    {
        _stepCount++;
        bool[] mask = state.ActionMask;
        float[] obs = state.Obs;

        // 1. 集齊 7/7 霸證：最高優先直奔結局港（E113 → 巴斯拉 E114）
        if (mask[(int)MacroAction.RushEndingPort])
            return (int)MacroAction.RushEndingPort;

        bool hasMikhail = obs[61] > 0.5f;

        bool isV6 = _cfg.Name is "v6_speedrun" or "v7_scheme_b";
        // 2. 開局先在印度洋跑商、收米哈易爾（E243）與初期湊船暖機；V6/V7 湊齊米哈易爾＋5 船＋30 萬現金（一口氣買穿東南亞 2,000 勢力！）或滿 300 天即出航東南亞！
        bool earlyIndianStay = isV6
            ? state.Days < 300 && !(hasMikhail && obs[50] >= 0.99f && state.Gold >= 300000 && state.Days >= 150)
            : state.Days < 360;
        if (earlyIndianStay && mask[(int)MacroAction.FocusRegion3])
        {
            if (state.Gold < 40000 && state.Days < 120) return (int)MacroAction.TradeMerchant;
            TrackRegion(3, state);
            return (int)MacroAction.FocusRegion3;
        }

        // 3. 資金極短缺時先做一趟純商船跑商
        if (state.Days < _cfg.EarlyTradeMaxDay && state.Gold < _cfg.EarlyTradeGoldTarget && state.Certs == 0)
            return (int)MacroAction.TradeMerchant;

        // 4. 關鍵主線夥伴直取（嘉定查理 #21 免去 391 天里斯本繞路；亞力山卓謝爾 #37 秒解地中海＋印度洋）
        if (mask[(int)MacroAction.RecruitKeyCompanion])
            return (int)MacroAction.RecruitKeyCompanion;

        // 5. 區域加速器（納哥普爾破產合約連貫執行＋順路索法拉 #166 地圖）
        if (_cfg.UseNagapurAccel && mask[(int)MacroAction.RegionAccelerator])
            return (int)MacroAction.RegionAccelerator;

        // 6. 全帆提速：湊滿 5 艘船且缺帆 ≥ 3 面、續航充裕 → 立刻進船廠加滿追加帆＋全帆甲板提速
        if (mask[(int)MacroAction.FastSailSprint] && obs[50] >= 0.99f && obs[65] >= 0.55f && obs[66] >= 0.2f && state.Gold >= 80000)
            return (int)MacroAction.FastSailSprint;

        // 7. 主動籌組地方艦隊（上限 3 支，僅和平期／前 5 證時做，避免干擾終局決戰）
        if (mask[(int)MacroAction.FormProxyFleet] && obs[54] < 0.59f && state.Certs < 5 && obs[70] < 0.5f)
            return (int)MacroAction.FormProxyFleet;

        // 8. 戰艦升級：第 600 天後已有 5 艘船且存款達標，主力戰艦不足 4 艘或連射砲 #5 不足 3 艘 → 前往高武裝軍港改滿
        float shipRatio = obs[50];
        float rapidRatio = obs[55];
        float warshipRatio = obs[56];
        bool needWarship = warshipRatio < 0.79f && state.Gold >= _cfg.WarRefitGoldTarget;
        bool needRapid = rapidRatio < 0.59f && state.Gold >= Math.Max(_cfg.WarRefitGoldTarget, 550000);
        long warStartDay = isV6 ? 450 : 600;
        if (state.Days >= warStartDay && mask[(int)MacroAction.UpgradeWarFleet] && shipRatio >= 0.99f && (needWarship || needRapid))
            return (int)MacroAction.UpgradeWarFleet;

        int remainingRegions = 0;
        for (int r = 0; r < 7; r++)
            if (mask[r]) remainingRegions++;

        // 6. 停滯偵測：還有多個未完海域時，同一主攻大海域超過 450 天未增霸證 → 暫時冷卻 100 天並輪換下一區
        if (_activeRegion >= 0)
        {
            if (state.Certs > _regionStartCerts || !mask[_activeRegion])
            {
                _activeRegion = -1;
            }
            else if (remainingRegions > 1 && state.Days - _regionStartDay >= (isV6 ? 500 : 450))
            {
                _regionCooldownUntil[_activeRegion] = state.Days + 100;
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
            // 硬仗區（地中海 1 巴夏、新大陸 6 埃斯康特／瑪爾德納德，或東亞 5／非洲 2 勢力值仍不足且已配連射砲）：主動壓上 AttackFocusForce 攻城＋單趟買斷 100%！
            float myPower = obs[52] * 5000f;
            float myInf = obs[14 + nextRegion] * 3000f;
            bool rapidReady = rapidRatio >= 0.59f;
            bool hardWarRegion = (nextRegion == 1 && obs[58] > 0.5f && rapidReady)
                || (nextRegion == 6 && (obs[59] > 0.5f || obs[60] > 0.5f) && rapidReady)
                || (nextRegion == 2 && myInf < 2000f && rapidReady && state.Gold >= 350000);
            if (inTargetRegion && hardWarRegion && state.FocusRegion == nextRegion && myPower >= 2200f && mask[(int)MacroAction.AttackFocusForce])
                return (int)MacroAction.AttackFocusForce;

            // 人已在該區、勢力值未達 2000 且現金寬裕 → 每 30 天做一次單趟買滿投資加速（不在跨海半路插隊打斷中繼）
            if (inTargetRegion && state.FocusRegion == nextRegion && myInf < 2000f && state.Gold >= 200000
                && state.Days - _lastFullInvestDay >= 30 && mask[(int)MacroAction.FullInvestFocusRegion])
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
