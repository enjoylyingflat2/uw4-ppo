# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 23:52 (UTC+8)
- **目前階段**：**R2 施工第 3 輪（Step 2B：V6.1c / V7 完整 32 種子頭對頭對照 ＋ 開局 5 船 × 25 貨艙實裝與 V6.2f 淨化）完成！** 單變因實證 **方案 B（`#25`）全面勝過方案 A（通關 8/32 vs 5/32、7/7 翻倍 10 vs 5、最快 -673d、中位 -1,081d）**；同時完成 Day-0 連買 2 艘 `#25`＋25 貨艙（水手 -104 人、波斯灣 73 天淨賺 +22 萬）、7,000 軍港就地裝 `#5`（地中海 `#193` 1,993d→94d）、圍城疲勞保命，並依 V6.2e 實測立即回退有害的 `autoSailOceanBridge` 與硬切葉兩行，保留乾淨 **V6.2f**（`dotnet test` 5/5 全過、0 警告）。
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc1`（總機於 acc3 429 後切入，週 75%、5 小時 100%）。
- **三支 Colab 狀態**：**全部已中斷連線並刪除執行階段**（Page 1 `Acc2`、Page 2 `Acc1`、Page 3 `Acc0` 均驗證回復 `重新連線` ✅）。

---

## 1. 本輪關鍵實驗數據（32 種子完整控變對照）

| 版本／變體 | 檔案 | 通關數 | `7/7` | `≥6/7` | `GO` | 回標題 | 超時 | 最快 | 成功中位 |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **V5.6 v0（目前最優基準）** | [baseline_teacher_v56_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v56_woodin_32.json) | **12/32 (37.5%)** | 12 | **19/32** | 2 | 6 | 12 | **5,569d** | **7,343d** |
| **V6.1c v6（方案 A）** | [baseline_teacher_v61c_v6_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v61c_v6_woodin_32.json) | 5/32 (15.6%) | 5 | 8/32 | **0** | **3** | 24 | 7,637d | 8,718d |
| **V6.1c v7（方案 B `#25`）** | [baseline_teacher_v61c_v7_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v61c_v7_woodin_32.json) | **8/32 (25.0%)** | **10/32** | **14/32** | 3 | **3** | 18 | **6,964d** | **7,637d** |
| **V6.2e v7（含洋橋激進版，已回退兩行）** | [baseline_teacher_v62e_v7_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v62e_v7_woodin_32.json) | 3/32 (9.4%) | 4/32 | 14/32 | 1 | 9 | 19 | 7,459d | 8,554d |

---

## 2. V6.2f 已落地並保留的精準修復（均已過 5/5 單元測試）

1. **真正 Day-0 5 船 × 25 貨艙雪球**（[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs#L1525-L1538)、[PortManager.Refit.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Refit.cs#L291-L310)、[QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs#L1562-L1578)）：
   - 修正買船後未清 `_shipBuyMenuSeen`，讓巴斯拉 Day 0 同趟連買 2 艘 `#25` 直達 5 船；
   - Day 0 湊滿 5 船前不先讓 `Quest` 燒掉 6.1 萬巴斯拉投資金；
   - 早期和平期拆低階砲台（含修正伍丁 3 號船自帶 `eq=212` 裝甲誤判）→ **Day 30 全隊 25/25 貨艙＋3 物資倉、必要水手 362→258（-104 人）、Day 41–114 波斯灣 73 天淨賺 +22 萬金！**
2. **站進 7,000 軍港就地裝滿連射砲 `#5`**（[PortManager.Refit.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Refit.cs#L117-L130)、[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs#L2375-L2380)）：
   - 根治 `s=13` 帶著 `#4` 砲進地中海對巴夏連逃 30 次（1,634 天）的慘劇，地中海 `#193` 實測壓到 **94 天**！
3. **圍城疲勞／水糧保命撤退＋停掉窮兵非洲 `A10` 空轉**（[NavalBattleController.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/NavalBattleController.cs#L541-L547)、[WoodinGuideTeacher.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/WoodinGuideTeacher.cs#L153-L157)）。
4. **嚴格單變因紀律 — 立即回退 V6.2e 兩項有害改動**：`autoSailOceanBridge`（繞過 1.5× 續航護欄讓回標題暴增 3→9）與 `QuestPlayer` 硬 `continue;` 均已回退。

---

## 3. 下一輪計畫（R2 Step 2C：單變因驗收 V6.2f ＋ 斬斷開局 160 天亂簽合約與 7/7 布利斯特斷橋！）

1. **先驗證乾淨 V6.2f（32 種子 `v7` vs `v0`）**：確認撤掉 `V6.2e` 兩項有害改動後，V6.2f 是否立刻把回標題壓回 ≤3 並超越 `V6.1c v7 (8/32)`，同時定位 `V5.6 v0 (12/32)` → `V6.0 v0 (9/32)` 的單一退步點。
2. **交接點 1 真正達標（Day 0 → Day 220 現金 ≥ 45 萬 → 第 1 證 `#196` ≤ 650 天！）**：
   - 針對本輪抓出的 **Day 121–312 浪費 160 天＋7.7 萬金在印度 6 小港亂簽 20% 合約與漫遊索法拉**：開局前 220 天鎖定波斯灣↔哥亞／錫蘭高毛利迴圈、過路港只簽 1%（不花 7.7 萬買 20% 小港），把 25 格貨艙的 `+3,000 金/天` 真正滾成 **45～50 萬現金**直衝東南亞，一口氣買穿大港勢力值（告別德爾納特 400 天 `DevSteps` 刷月結！）。
3. **修補 `7/7` 終局「布利斯特 → 哈瓦那 (80 天)」航線斷橋**：當 `SafePath` 因單一敵獨佔港（南特）被迫繞大西洋時，允許跨過該單港直飛射程內下一個非敵獨佔港（里斯本／塞爾維亞），把所有 `7/7 day_limit`（如 `V6.1c v7 s=15, 16`、`V6.2e v7 s=13`）全部兌現為真實通關！
