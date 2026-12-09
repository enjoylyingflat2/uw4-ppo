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
        bool UseNagapurAccel,
        bool UseSchemeB = false,
        bool UseContractThrottle = false,
        bool UseFastOpeningV58 = false,
        bool EarlyLeaveIndia = false,
        int RegionStallDays = 450,
        bool FastEarlyIndia = false,
        bool AggressiveSails = false,
        int FullInvestCooldownDays = 30,
        bool FastPortOps = false,
        bool FastEconomyReady = false,
        bool TavernTreatAll = false);

    public static readonly VariantConfig[] Variants =
    [
        // V0：V5.7d 基準（12/32, GO=0）
        new("world_loop_nw_early",  [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true),
        // V1：原環球線（先北海再新大陸）
        new("world_loop_ns_first",  [4, 5, 2, 1, 0, 6, 3], 120000, 180, 500000, true),
        // V2：速攻環球線（前期少純跑商、直推東南亞→東亞）
        new("fast_loop",            [4, 5, 2, 1, 6, 0, 3],  80000,  90, 480000, true),
        // V3：先北海再地中海（先湊滿戰力與資金再碰巴夏）
        new("north_before_med",     [4, 5, 2, 0, 1, 6, 3], 120000, 180, 520000, true),
        // V4：無納哥普爾合約變體
        new("loop_noaccel",         [4, 5, 2, 1, 6, 0, 3], 150000, 220, 520000, false),
        // V5：西進非洲優先（先非洲→地中海→新大陸→北海→東南亞→東亞→印度洋）
        new("west_loop",            [2, 1, 6, 0, 4, 5, 3], 150000, 220, 500000, true),
        // V6：純單變因方案 B（Day-0 5 艘 #25 × 25 貨艙＋240k 汰換大船）
        new("v57c_scheme_b",        [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: true),
        // V7：方案 B ＋ 開局小港節流
        new("v57c_scheme_b_throt",  [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: true, UseContractThrottle: true),
        // V8：V0 ＋ 開局小港節流
        new("v57c_v0_throt",        [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, UseContractThrottle: true),
        // V9：V5.8a 融合（保留 V0 強大船隊＋免費滿貨艙拆低階砲台省水手＋解除 WantInvest/Ready 左右手互卡）
        new("v58a_hybrid",          [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseFastOpeningV58: true),
        // V10：V5.8b 融合＋解除印度洋 360 天硬鎖（收完米哈易爾＋5 船＋≥14 萬即刻東進東南亞衝第 1 證！）
        new("v58b_hybrid_early_sea",[4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseFastOpeningV58: true, EarlyLeaveIndia: true),
        // V11：V5.9 王炸單變因 1（純 V5.7d V0 冠軍底＋EarlyLeaveIndia，不含 V5.8 副作用！）
        new("v59_v0_early_india",   [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, EarlyLeaveIndia: true),
        // V12：V5.9 王炸單變因 2（純方案 B 6,764d 最佳中位數底＋EarlyLeaveIndia！）
        new("v59_scheme_b_early_india", [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: true, EarlyLeaveIndia: true),
        // V13：V5.11 實驗變體（已證偽 RegionStallDays=900，改回 450 與 V0 對齊）
        new("v511_v0_singleloop",       [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, EarlyLeaveIndia: false, RegionStallDays: 450),
        // V14：V5.11 方案 B ＋ 修正版 160d 提早進東南亞（第 1 證史低 med=1,063d, min=766d！回退 900→450）
        new("v511_schemeb_fastloop",    [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: true, EarlyLeaveIndia: true, RegionStallDays: 450, FastEarlyIndia: true),
        // V15：V5.12 單變因 1（v510b_v0 12/32 冠軍底 ＋ 解除全帆提速 22 天續航誤鎖）
        new("v512_v0_fastsail",         [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, AggressiveSails: true),
        // V16：V5.12 單變因 2（乾淨方案 B ＋ 修復哥亞倒車乒乓球的 FastEarlyIndia ＋ 全帆提速 ＋ 經濟保護）
        new("v512_schemeb_clean",       [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: true, EarlyLeaveIndia: true, FastEarlyIndia: true, AggressiveSails: true),
        // V17：V5.12 單變因 3（v510b_v0 冠軍底 ＋ 全帆提速 ＋ 650 天單區耐心減跨洲折返）
        new("v512_v0_fastsail_650",     [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, RegionStallDays: 650, AggressiveSails: true),
        // V18：V5.13 刀 1（純單變因：老師 FullInvestFocusRegion 強制插隊冷卻 30d → 150d，大砍 86 趟／1,001 天插隊又保留關鍵買斷）
        new("v513_v18_fullinv150",      [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, FullInvestCooldownDays: 150),
        // V19：V5.13 刀 2（純單變因：FastPortOps — 酒館「請喝酒」2.5 倍募兵 0 天耗時 ＋ 富足非跑商略過 TradeBuy）
        new("v513_v19_fastport",        [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, FastPortOps: true),
        // V20：V5.13 三刀合體（刀 1 投資冷卻 150d ＋ 刀 2 快閃港內作業 ＋ 刀 3 鬆綁中後期 EconomyTarget 跑商）
        new("v513_v20_combo",           [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, FullInvestCooldownDays: 150, FastPortOps: true, FastEconomyReady: true),
        // V21：V5.14 純單變因 1（純酒館「請喝酒」0 天換 2.5 倍募兵速度，零交易抽乾風險！）
        new("v514_v21_treatonly",       [4, 5, 2, 1, 6, 0, 3], 120000, 180, 520000, true, UseSchemeB: false, TavernTreatAll: true),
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
    public bool UseSchemeB => _cfg.UseSchemeB;
    public bool UseContractThrottle => _cfg.UseContractThrottle;
    public bool UseFastOpeningV58 => _cfg.UseFastOpeningV58;
    public bool FastPortOps => _cfg.FastPortOps;
    public bool FastEconomyReady => _cfg.FastEconomyReady;
    public bool TavernTreatAll => _cfg.TavernTreatAll;

    public int ChooseAction(MacroStepResult state)
    {
        _stepCount++;
        bool[] mask = state.ActionMask;
        float[] obs = state.Obs;

        // 1. 集齊 7/7 霸證：最高優先直奔結局港（E113 → 巴斯拉 E114）
        if (mask[(int)MacroAction.RushEndingPort])
            return (int)MacroAction.RushEndingPort;

        bool hasMikhail = obs[61] > 0.5f;

        // 2. 開局先在印度洋跑商、收米哈易爾（E243）與初期湊船暖機：
        // - 預設固定至第 360 天；
        // - EarlyLeaveIndia：收齊米哈易爾＋5 船＋≥14 萬金（或滿 300 天）東進東南亞；
        // - FastEarlyIndia (V5.11 手術 C)：修復買滿 25 格貨艙後現金短暫 <14 萬漏判，收齊米哈易爾＋5 船＋(現金 ≥8 萬或滿 155 天)（最晚 210 天）即刻用 45 天長續航商船隊東進東南亞！
        bool stayIndia = _cfg.FastEarlyIndia
            ? (state.Days < 210 && (!hasMikhail || obs[50] < 0.99f || (state.Gold < 80000 && state.Days < 155)))
            : _cfg.EarlyLeaveIndia
                ? (state.Days < 300 && (!hasMikhail || obs[50] < 0.99f || state.Gold < 140000))
                : (state.Days < 360);
        if (stayIndia && mask[(int)MacroAction.FocusRegion3])
        {
            if (state.Gold < 40000 && state.Days < 120) return (int)MacroAction.TradeMerchant;
            TrackRegion(3, state);
            return (int)MacroAction.FocusRegion3;
        }

        // 3. 資金極短缺時先做一趟純商船跑商
        // V5.12 修正：FastEarlyIndia 已經湊齊米哈易爾＋5 船準備東進東南亞後，不再因中繼港簽約／買貨現金暫時 <12 萬就觸發 TradeMerchant 倒車回波斯灣！
        long earlyTradeGate = _cfg.FastEarlyIndia ? 45000 : _cfg.EarlyTradeGoldTarget;
        if (state.Days < _cfg.EarlyTradeMaxDay && state.Gold < earlyTradeGate && state.Certs == 0)
            return (int)MacroAction.TradeMerchant;

        // 4. 關鍵主線夥伴直取（嘉定查理 #21 免去 391 天里斯本繞路；亞力山卓謝爾 #37 秒解地中海＋印度洋）
        if (mask[(int)MacroAction.RecruitKeyCompanion])
            return (int)MacroAction.RecruitKeyCompanion;

        // 5. 區域加速器（納哥普爾破產合約連貫執行＋順路索法拉 #166 地圖）
        if (_cfg.UseNagapurAccel && mask[(int)MacroAction.RegionAccelerator])
            return (int)MacroAction.RegionAccelerator;

        // 6. 全帆提速：湊滿船且缺帆 ≥ 3 面 → 立刻進船廠加滿追加帆＋全帆甲板提速
        // V5.12 AggressiveSails：底層 CountMissingSails() 已逐帆檢查不跌破 20 天續航，放寬門檻（≥4 船、續航 ≥14 天、金 ≥6 萬），解鎖 v0 大船全程 +25~35% 航速！
        bool sailReady = _cfg.AggressiveSails
            ? (obs[50] >= 0.79f && obs[65] >= 0.35f && obs[66] >= 0.2f && state.Gold >= 60000)
            : (obs[50] >= 0.99f && obs[65] >= 0.55f && obs[66] >= 0.2f && state.Gold >= 80000);
        if (mask[(int)MacroAction.FastSailSprint] && sailReady)
            return (int)MacroAction.FastSailSprint;

        // 7. 主動籌組地方艦隊（上限 3 支，僅和平期／前 5 證時做，避免干擾終局決戰）
        if (mask[(int)MacroAction.FormProxyFleet] && obs[54] < 0.59f && state.Certs < 5 && obs[70] < 0.5f)
            return (int)MacroAction.FormProxyFleet;

        // 8. 戰艦升級：第 600 天後已有 5 艘船且存款達標，主力戰艦不足 4 艘或連射砲 #5 不足 3 艘（或旗艦漏裝 #5）→ 前往高武裝軍港改滿
        float shipRatio = obs[50];
        float rapidRatio = obs[55];
        float warshipRatio = obs[56];
        bool needWarship = warshipRatio < 0.79f && state.Gold >= _cfg.WarRefitGoldTarget;
        bool needRapid = rapidRatio < 0.59f && state.Gold >= Math.Max(_cfg.WarRefitGoldTarget, 550000);
        if (state.Days >= 600 && mask[(int)MacroAction.UpgradeWarFleet] && shipRatio >= 0.99f && (needWarship || needRapid))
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
            else if (remainingRegions > 1 && state.Days - _regionStartDay >= _cfg.RegionStallDays)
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
                || (nextRegion is 2 or 5 && myInf < 2000f && rapidReady);
            if (inTargetRegion && hardWarRegion && state.FocusRegion == nextRegion && myPower >= 2200f && mask[(int)MacroAction.AttackFocusForce])
                return (int)MacroAction.AttackFocusForce;

            // 人已在該區、勢力值未達 2000 且現金寬裕 → 依冷卻決定是否發單趟買滿投資加速（不在跨海半路插隊打斷中繼）
            if (inTargetRegion && state.FocusRegion == nextRegion && myInf < 2000f && state.Gold >= 200000
                && state.Days - _lastFullInvestDay >= _cfg.FullInvestCooldownDays && mask[(int)MacroAction.FullInvestFocusRegion])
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
