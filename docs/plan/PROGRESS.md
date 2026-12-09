# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 23:29 (UTC+8)
- **目前階段**：**R2 施工第 2 輪（Step 2A 深度診斷與四大千天級死鎖根治）完成！採納總機建議暫緩 PPO，先徹底拆解「千萬金卡 6/7」瓶頸，一口氣揪出並修補四大結構死鎖（`ChaseFleet` 跨洋蓋港 4,000 天死鎖、吉阿丁漏收查理 `#21` 450 天里斯本繞路、千萬金 `rapid=0`、以及 `SafePath` 怒氣港＋`StarveGate` 歐氏直線折返），並實裝完整 `#25` 方案 B 測試架構（`Variant 7: v7_scheme_b`），全數 5/5 單元測試通過。**
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc3`（穩定運作，未切帳）。
- **三支 Colab 狀態**：**全部已中斷連線並刪除執行階段**（Page 1 `Acc2`、Page 2 `Acc1`、Page 3 `Acc0` 均實測驗證回復 `重新連線` ✅）。

---

## 1. 本輪關鍵發現與程式碼修補（V6.1c）

| 問題根因（實測日誌抓出） | 影響規模 | 落地修補（已過 5/5 單元測試） |
|---|---|---|
| **`ChaseFleet` 跨洋蓋港死鎖**（[QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs#L1740-L1765)） | `v6 s=1` 卡 **+3,998 天**、`v6 s=2` 卡 **+3,520 天**、`v6 s=13` 連敗 27 次（+1,200 天） | 跨海轉港中（`Nav.Destination.TownId != null`）絕不再用 130 天外敵艦海面座標蓋掉中繼港；敵艦進 12 天圈才切海上直追；補給改道冷卻封頂 25 天（不再 240 天）。 |
| **漏收查理 `#21` 引發里斯本 `E145` 繞路**（[QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs#L1480-L1485)） | `v6 s=2` 從杭州繞去里斯本再折返耗 **447 天** | 伍丁停靠吉阿丁 `#81` 自動進交易所收查理 `#21`、停靠亞力山卓 `#25` 自動進酒館收謝爾 `#37`。 |
| **千萬金卻 `rapid=0`**（[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs#L198-L220)） | `v6 s=2` 抱 2,477 萬金到第 10,000 天零連射砲 | 三層連射砲 7,000 解鎖：① 首選杭州 `#54`（26 萬買斷 100%＋18.8 萬衝 7,000）；② 任一自有獨佔船廠（40 萬、`Mil≥3500`）；③ 80 萬保底任一非敵獨佔 `Mil≥4500` 船廠。 |
| **`SafePath` 怒氣港＋`StarveGate` 歐氏直線折返**（[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs#L2058-L2145)、[TradePlanner.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/TradePlanner.cs#L549)） | `v61 v0 s=32` 在 `倫敦↔布魯日` 連繞 2,647 步；`v61b v6 s=1` 在 `盧安達↔聖多美` 折返 8,596 天 | `SafePath` 僅排除 `!AngryBlocked(t)`（絕不剪斷開普敦等暫時黑名單樞紐，全封死時自動備援），並把 `StarveGate` 備援距離全面改為真實海路錨點 `_planner.Days(t, anchorTown)`。 |
| **`#25` 開局方案 B 完整架構對照**（[WoodinGuideTeacher.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/WoodinGuideTeacher.cs)、[RlMacroEnv.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/RlMacroEnv.cs)） | 首次讓 Day 0 開局正確啟用 `#25`＋24 萬零冷卻無縫換大船（`Variant 7: v7_scheme_b`） | 同步修正 `milLimit`（戰力 ≥1,200 回復 5,500，僅 <1,200 弱商隊鎖 2,400 防撞京城）。 |

---

## 2. 本輪基準與關鍵戰略結論

- **Colab `V6.1b v6 (1..32)`**（修正 `SafePath` 黑名單切斷開普敦前的紀錄）：[baseline_teacher_v61b_v6_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v61b_v6_woodin_32.json)（`6/32`、最快 `5,840d (s=24)`；診斷出 `s=1, 3, 4` 的 `盧安達↔聖多美` 8,596 天折返，已於 V6.1c 修正）。
- **目前凍結最優回歸基線**：`V5.6 v0`（`12/32`, `min 5,569d`, `med 7,343d`）；歷史單局最快仍為 `BC V2 s=1` `5,543d`。
- **核心洞察**：本機實測證實，只要開局仍走通用 `TradePlanner` 漫遊印度洋、中期仍讓 `QuestPlayer` 跨洲亂切他區 `GainShare`、新大陸仍無地理順序掃港，**光修小洞最多停在 5,500～7,500 天，跨不過 3,650 天！**

---

## 3. 下一輪（R2 Step 2B：三大交接點直衝 ≤ 3,650 天規則基線！）

嚴格照 [04_差距與設計.md](file:///D:/UW4_PPO/docs/study/04_差距與設計.md) Step 2 **三大交接點**逐段硬測，未達標絕不硬開 PPO：
1. **交接點 1（Day 0 → Day 250 印度洋專職開局迴圈）**：實作專屬近港高利跑商模式（`巴斯拉↔荷姆玆↔馬斯喀特` → 滿持股＋5 船後直切 `哥亞／錫蘭`），搭配開局 `#25`（方案 B）vs `#26`（方案 A）實測 Day 250 存款目標 **≥ 50 萬金**（把第 1 證從 1,200 天砍到 **≤ 600 天**！）。
2. **交接點 2（Day 250 → Day 1,800 東南亞→東亞→杭州 7,000 連射砲 `#5`）**：在 `QuestPlayer` 加上嚴格單區鎖定（不跨洲撿他區 `GainShare`）＋ 強化杭州獨佔武裝 7,000 接軌 3 砲台連射砲 `#5`，目標 **Day ≤ 1,400 持 2 證＋滿配連射砲 `#5`**。
3. **交接點 3（Day 1,800 → ≤ 3,650 非洲→地中海 `E12`→新大陸地理掃港→北海→印度洋 `E114`）**：實作地中海 `E12` 優先狙擊巴夏 `#44`（結果碼 0 1 戰掉油燈）＋ 新大陸 `#18/#19` 依最近未佔港順序掃蕩＋同靠港買斷，於三支 Colab 跑滿 32 種子驗收！
