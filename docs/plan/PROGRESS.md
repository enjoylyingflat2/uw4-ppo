# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 22:45 (UTC+8)
- **目前階段**：**R2 正式開工第 1 輪完成！補齊主人第十節補充查證（商投 vs 軍投省 12%～33%、亞丁搶回後改軍投省 ~25%+、交易迴圈配額成長 +40%～55%）；完成 V6.0 執行器結構修補、4 次單變因消融實證與三支 Colab 並行 80 局完整基準（含全新未見種子 `101..116` 實測 `43.8%` 通關、`87.5% ≥5/7`！），全數 5/5 單元測試通過。**
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc3`（已於本輪開頭健康確認，無需切帳）。
- **三支 Colab 狀態**：**全部已中斷連線並刪除執行階段**（Page 1 `Acc2`、Page 2 `Acc1`、Page 3 `Acc0` 均已逐一實測確認按鈕文字回復 `重新連線` ✅）。

---

## 1. 本輪完成事項

1. **補齊主人第十節補充（Core 原始碼實算入庫）**：
   - 更新 [06_審查回覆.md](file:///D:/UW4_PPO/docs/study/06_審查回覆.md) 第九節、[01_系統.md](file:///D:/UW4_PPO/docs/study/01_系統.md) 第 6 節與 [02_伍丁速通計畫.md](file:///D:/UW4_PPO/docs/study/02_伍丁速通計畫.md) 第 1 節：
     - 驗證 `InvestmentRules.cs`（商投 `Eco/2`）與 `PalaceRules.cs`（軍投 `Mil/2`，僅拉斐爾 ×0.8、伍丁 ×1.0）給的佔有率、立即勢力與月底發展基數完全相同；
     - 實算亞丁 `#39` 搶回後因 `Mil(2900) << Eco(3800+)` 改軍投可省 ~25%+；
     - 實算波斯灣 3 港投資滿 100%＋商發升級解鎖 `#62 麝香`／`#12 蜂蜜` 後單趟淨利由 `~19k → ~26–30k (+40%～55%)`。
2. **R2 Step 1 施工＋4 次嚴格單變因消融實證**（詳見 [03_實驗紀錄.md](file:///D:/UW4_PPO/docs/study/03_實驗紀錄.md) 第 4 節）：
   - **✅ 保留落地的結構升級（V6.0）**：
     - [TradePlanner.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/TradePlanner.cs) ＋ [QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs)：`FocusRegion` 鎖區護欄（消滅新大陸跨大西洋回逃綠角）。
     - [PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)：`StarveGate` 海面座標走真實海路錨點（**根治原版跨蘇伊士陸橋把攻港艦隊送進波斯灣死胡同的隱藏 Bug**！）、`PlanFleetUpgrade` 賣船前複驗預算（根治賣中買小 31 次循環）、零繞路公會核心寶物自動買（`#94/#112/#89/#92/#124/#81` 買完同港自動裝備）、專對自有 `#54 杭州` 獨佔＋多輪軍投衝武裝 7,000（絕不投塞爾維亞，嚴守納哥普爾滅前亞丁／索哥德拉防線）、安全排序 `PreferMilitaryShareInvest`（`Mil+500 ≤ Eco`）。
     - [PortManager.Refit.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Refit.cs)：中大型商船擴艙保底 3 間物資倉。
     - [QuestPlayer.Campaign.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.Campaign.cs)：`PickSiegeTown` 弱火力攻高防城保護。
     - [WoodinGuideTeacher.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/WoodinGuideTeacher.cs)：新增 `Variant 6 (v6_speedrun)`（提早離印度洋、關納哥普爾破產、提早備戰與快轉）。
   - **❌ 經實測抓出根因並果斷撤回的三項嘗試**（全數寫入 [03_實驗紀錄.md](file:///D:/UW4_PPO/docs/study/03_實驗紀錄.md)）：
     - 全三桅翻橫帆 `[15,15,15]` → Core `ShipRules.cs:103-110` 會將手動逆風縱帆力 `Lateen` 大砍 **-67%**，導致麻六甲頂風與海戰撤退被庫恩連抓；
     - 海上 `CheckEmergency` 加 `+5` 疲勞緩衝 → 會稀釋攻城／卡礁求生底線致疲勞 100 回標題；
     - 開局改買中型 `#25` → 在現有 `PlanWarRefit` 只改 `SizeClass==2` 架構下反而拖慢東南亞戰力並增加二次換船成本。

---

## 2. 本輪三支 Colab 並行 80 局基準結果（Core `74cc4ad8`）

| 版本／測試集 | 檔案 | 通關數 | `≥6/7` | `≥5/7` | 戰敗 (`GO`) | 回標題 | 超時 | 最快 | 成功局中位 |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **V5.6 v0（`1..32` 基準）** | [baseline_teacher_v56_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v56_woodin_32.json) | **12/32 (37.5%)** | **19/32** | **23/32** | 2 | 6 | 12 | **5,569d** | 7,343.0d |
| **V6.0 v0（`1..32`）** | [baseline_teacher_v60_v0_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v60_v0_woodin_32.json) | 9/32 (28.1%) | 13/32 | 21/32 | **1** | 7 | 14 | 6,957d | 8,438.0d |
| **V6.0 v6_speedrun（`1..32`）** | [baseline_teacher_v60_v6_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v60_v6_woodin_32.json) | 8/32 (25.0%) | 14/32 | 18/32 | 2 | **5** | 17 | 5,622d | **7,174.5d** |
| **V6.0 v6_speedrun（未見 `101..116`）** | [baseline_teacher_v60_v6_unseen_16.json](file:///D:/UW4_PPO/data/baseline_teacher_v60_v6_unseen_16.json) | **7/16 (43.8%)** | **9/16** | **14/16 (87.5%)** | **1** | **2** | 6 | 7,542d | 7,803.0d |

- **歷史單局最快紀錄**：`BC V2`（13a，2-fold OOS）`seed=1` **`5,543 天`**。

---

## 3. 下一輪（R2 Step 2）施工計畫

1. **解剖並打通 `day_limit` 千萬金卡 `6/7` 瓶頸**（如 `v6 s=1` 2,558 萬金、`s=2` 2,477 萬金、`s=110` 982 萬金）：檢查 `PickSiegeTown` `milLimit=2200` 是否過嚴卡住中後期攻港，並把「杭州武裝 7,000 解鎖連射砲 `#5` → 提早 2,000 天拿連射砲」與地中海 `E12`（結果碼 0 擊敗 `#44`）徹底接順。
2. **實作 `04_差距與設計.md` 核心 RL 升級**：
   - `GameSession.StartAtTitle` 起跑對齊 Godot `VideoTape` 錄影鏈；
   - 精簡為 **13 維就緒遮罩動作空間**（解開 `FormProxyFleet` 與無效動作遮罩）；
   - `train_ppo.py` 改採**真實天數折扣 `γ^(Δdays/30)`**，並用三支 Colab（兩支 8 核跑長時 Stage C V4 MaskablePPO＋一支 2 核跑 `101..132` 持續評估）向 **≤ 3,650 天** 推進！
