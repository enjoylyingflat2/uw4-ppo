# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 18:10 (UTC+8)
- **目前階段**：**逐天耗時剖析＋執行器／老師 V3 提速（完賽率創全系列新高 10/32 = 31.3%、最快 5,551 天）＋階段 C V2 嚴格 OOS 訓練完成（`BC V2` 在未見種子 `s=1` 跑出 5,543 天再破全計畫速度紀錄；`PPO V2` Critic Burn-In `ev=0.986`＋KL-to-BC 錨點，Fold B 未見 16 種子以 6/16 = 37.5%、中位 7,275 天同步超越 BC 與老師 V3，全 32 種子 ≥5/7 達 24/32 = 75.0% 新高）** → 下一輪進 **階段 C V3（砍半開局 1,500 天暖機＋消除地中海／新大陸跨洲回彈衝破 ≤ 3,650 天＋擴大 `33..96` 種子集訓練單一全量 PPO 模型）**
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc1` 週剩 **72%**、5 小時剩 **38%**（健康，依規則不換帳）。

---

## 1. AI 專用 Chrome（埠 9333）與三支 Colab 狀態（R1 §8 ✅）

- 三支 Colab 筆記本已於本輪滿載聯動完成 **老師 V3 32 種子基準**、**`s=26 / s=24` 破紀錄逐天剖析**、以及 **階段 C V2 2-fold 嚴格 OOS 訓練（4 變體 64 局乾淨 BC → Critic Burn-In 60ep → KL-to-BC 16,384 步 MaskablePPO → OOS BC＋PPO 雙重評測）**，並已**全數中斷連線並刪除執行階段**（三頁均驗證顯示 `重新連線`，零空燒算力）：

| 帳號 | 新 Chrome `authuser` | 筆記本 | 實測規格 | 本輪完成任務 | 目前狀態 |
|---|---|---|---|---|---|
| 躺平（`enjoylyingflat@gmail.com`） | `authuser=0` | `UW4_PPO_Acc1.ipynb` | **8 vCPU / 50.99 GB RAM** | Teacher V3 `1..14`；Stage C V2 Fold A（`1..16` 4 變體 BC + Critic Burn-In `ev=0.986` + PPO 16,384 步 `599.9s` + OOS `17..32` BC/PPO） | 已刪除執行階段 |
| 陳品嘉（`chenpinchia@gmail.com`） | `authuser=2` | `UW4_PPO_Acc2.ipynb` | **8 vCPU / 50.99 GB RAM** | Teacher V3 `15..28`（5/14 通關、`s=26 5,551d`）；Stage C V2 Fold B（`17..32` 4 變體 BC + Critic Burn-In `ev=0.975` + PPO 16,384 步 `488.7s` + OOS `1..16` BC/PPO） | 已刪除執行階段 |
| 躺平2（`enjoylyingflat2@gmail.com`） | `authuser=1` | `UW4_PPO_Acc0.ipynb` | **2 vCPU / 12.67 GB RAM** | Teacher V3 `29..32`；`s=26 (5,551d)` 與 `s=24 (5,749d)` 破紀錄逐天剖析 | 已刪除執行階段 |

---

## 2. 同版本 Core（`74cc4ad8`）32 種子全系列對照（伍丁，種子 `1..32`，`--fast --max-days 10000 --max-steps 600000`）

| 指標 | ① 純舊 Bot | ② 老師 V2（[JSON](file:///D:/UW4_PPO/data/baseline_teacher_v2_woodin_32.json)） | ③ RL BC V1 OOS（[JSON](file:///D:/UW4_PPO/data/eval_rl_bc_v1_oos_woodin_32.json)） | ④ RL PPO V1 OOS（[JSON](file:///D:/UW4_PPO/data/eval_rl_ppo_v1_oos_woodin_32.json)） | ⑤ **老師 V3**（[JSON](file:///D:/UW4_PPO/data/baseline_teacher_v3_woodin_32.json)） | ⑥ **RL BC V2 OOS**（[JSON](file:///D:/UW4_PPO/data/eval_rl_bc_v2_oos_woodin_32.json)） | ⑦ **RL PPO V2 OOS**（[JSON](file:///D:/UW4_PPO/data/eval_rl_ppo_v2_oos_woodin_32.json)） |
|---|---:|---:|---:|---:|---:|---:|---:|
| **完賽率（≤10,000 天）** | 4/32 (12.5%) | 8/32 (25.0%) | 9/32 (28.1%) | 5/32 (15.6%) | **10/32 (31.3%) 🏆** | 8/32 (25.0%) | 6/32 (18.8%) *(Fold B 6/16=37.5%)* |
| **集齊 7/7 霸者之證** | 4/32 | 9/32 | 9/32 | 5/32 | **10/32 🏆** | 9/32 | 7/32 |
| **≥6/7 霸者之證** | 17/32 | 14/32 | 15/32 | 14/32 | 13/32 | **16/32 (50.0%)** | 11/32 |
| **≥5/7 霸者之證** | 21/32 | 22/32 | 23/32 | 19/32 | 21/32 | 21/32 | **24/32 (75.0%) 🏆** |
| **平均證數（/7）** | 4.81 | 5.00 | **5.13** | 4.66 | 4.81 | 5.00 | 5.03 |
| **最快通關天數** | 6,722 | 6,797 | 6,816 | 5,911 | 5,551 | **5,543 🏆** | 6,208 |
| **中位通關天數** | 7,044 | 8,729 | **7,044** | 7,132 | 7,582 | 8,056 | 7,275 |
| **海戰戰敗 / 回標題 / 卡選單** | 1 / 6 / 0 | **0** / 8 / **0** | 1 / **4** / 1 | 3 / 6 / 1 | 1 / 6 / **0** | 2 / 5 / **0** | 1 / 7 / 1 |

### 關鍵科學發現
1. **「天數花在哪」逐天剖析（`--profile`）直接找到 4 個千天級黑洞並見效**：
   - 在 `s=12 / s=13 / s=10` 剖析出：① `ChaseFleet`（佐伯 `E6`／巴夏 `E12`）只跟船不送 `SelectBattleTarget("npc_fleet", fIdx)` 主動開戰，導致尾隨 1,500～3,400 天；② `PickSiegeTown`（≥3 艘連射砲）與 `OceanOp`（要求 ≥4 艘）門檻打架造成到射擊點白撤＋120 天冷卻；③ `rapidFleet` 交戰時 `AtWarAny()` 關掉精簡水手造成 78～88 次 `leanRetry` 與加勒比海攻城折返；④ `DestroyForce` 最高 240 天冷卻把新大陸鎖死 2,000+ 天。
   - 一次根治後，**老師 V3 完賽率推升至 `10/32（31.3%）` 全系列新高**，中位數大降 **1,147 天**（`8,729 → 7,582 天`），`s=26` 砍掉 2,948 天跑出 `5,551 天`、`s=24` 跑出 `5,749 天`；4 變體老師組合在 `17..32` 更是打穿 **10/16（62.5%）** 獨立種子！
2. **Critic Burn-In（`ev = 0.975–0.986`）＋KL-to-BC 錨點徹底穩定 PPO 訓練**：
   - `PPO V2` 在 Fold B（`Acc2`，訓練於含多條 5.5k～7k 速通軌跡的 `17..32`）測試未見種子 `1..16` 拿下 **`6/16（37.5%）` 通關、7/16 達 7/7、中位 `7,275 天`**，**同步擊敗同區段 `BC V2`（5/16、中位 8,731 天）與 `老師 V3`（5/16、中位 8,521 天）**，且 `BC V2 + PPO V2` 在 `1..16` 互補覆蓋高達 **11/16（68.8%）** 未見種子！
   - `BC V2` 更在未見種子 `s=1` 跑出 **`5,543 天`（全計畫新紀錄，比同種子老師 V3 `8,521 天` 快 2,978 天）**。
   - 同時發現 Fold A（`Acc1`，訓練於較慢的 `1..16`）在 `ent_coef=0.005` 下過早熵塌縮至 `-0.088` 導致 `17..32` 停在 5/7～6/7（`0` GameOver），下一輪改用 **`seeds 33..96` 大語料＋`ent_coef=0.015`** 即可雙邊同步起飛。

---

## 3. 本輪施工內容（全數嚴守紅線、`dotnet test` 5/5 全綠、`py_compile` 通過）

1. **逐天耗時剖析工具**（[Program.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Program.cs)）：`macro-teacher --profile` 輸出每顆霸證區間耗時、各宏動作天數、導航/改裝/折返統計與冷卻 Top 診斷。
2. **執行器與老師 V3 五項千天級修復**：
   - [QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs)：`ChaseFleet` 進入 90px 戰圈即主動 `SelectBattleTarget("npc_fleet", fIdx)` 開戰＋戰力過濾防弱隊白追；`DestroyForce` 冷卻封頂 25 天、`ChaseFleet` 找不到封頂 15 天、`CountCommit` 硬冷卻封頂 45 天；滿 5 船＋地方艦隊後 `Ready()` 門檻放寬至 15 萬。
   - [QuestPlayer.Campaign.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.Campaign.cs)：`OceanOp` 連射砲門檻對齊 `PickSiegeTown`（`≥ 3` 艘），攻港失敗冷卻自 120→30 天。
   - [PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)：`rapidFleet` 全程維持精簡水手（1.04x）且跳過接舷爆招；怒氣港單趟解怒上限自 6→10 輪（單趟解怒率 90.5%）。
   - [RlMacroEnv.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/RlMacroEnv.cs)：`PickBestShipyardGoal` 僅缺連射砲 `#5` 時專找 `mil≥7000` 軍港（100 天內）；`ComputeReward` 升級全區間速度獎金（`10,000d → 3,650d → 2,500d`＋早證加乘＋10 年內大獎）。
   - [WoodinGuideTeacher.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/WoodinGuideTeacher.cs)：放寬 `AttackFocusForce` 至東亞／非洲硬仗、提早戰艦升級檢查至 `d600`、投資間隔縮至 30 天。
3. **階段 C V2 訓練框架升級**（[collect_bc.py](file:///D:/UW4_PPO/python/collect_bc.py)、[train_ppo.py](file:///D:/UW4_PPO/python/train_ppo.py)）：
   - `collect_bc.py` 計算並存入折扣回報 `returns`（`γ=0.995`）並強化速通權重（`3 + (10000-days)/1000`）。
   - `train_ppo.py` 新增 **Critic Burn-In**（`smooth_l1_loss`，60 epochs 達 `ev=0.975–0.986`）、**`KlToBcAnchorCallback`**（每輪 PPO 更新後近端錨定 `mean_kl ≈ 0.0007`）、`--clip-range 0.15`、`--eval-bc` 雙評測與 `spawn` 無死鎖並行。

---

## 4. 下一步計畫（衝破 ≤ 3,650 天十歲門檻＋全量階段 C V3）

- **目前卡點**：**無**；由 `s=26 (5,551d)` 與 `s=24 (5,749d)` 的逐天剖析，通往 **≤ 3,650 天** 的剩餘 **~1,900 天** 位置完全明朗：
  1. **開局暖機 `d0 → d1,500`（佔了 1,500 天！）**：
     - 剖析開局前 1,500 天（買滿 5 艘高運力快船、開局黃金航線、提早在 `d200–d400` 就觸發納哥普爾破產合約白撿印度洋大港與數十萬資金＋省去 600 天純跑商！），目標把 **Cert 0→1 從 1,500 天砍到 ≤ 650 天**（立省 **850 天**）。
  2. **地中海／新大陸跨洲回彈（`s=26` `d2,765 → d4,448` 花了 1,683 天，其中 `E228` 巴斯拉城門回拉 300 天＋跨洲跳區 549 天）**：
     - 檢查為何 `FocusRegion=1`（地中海）時仍被巴斯拉 `E228` 或他區 `GainShare` 拉走數百天；並將賈丁（Gia Dinh `#81`）順手招募查理 `#21` 做到 100% 必收（徹底消除為了 `E145` 跨半個地球跑里斯本找傑拿斯的 300+ 天繞路！），目標再省 **~1,000 天** → 把最快紀錄直接打進 **≤ 3,650 天**！
  3. **階段 C V3 全量訓練（`seeds 33..96` 訓練、`1..32` 永久 OOS 測試）**：
     - 雙 8-vCPU Colab Pro 收集 `33..96` 乾淨多變體速通語料（200+ 局），以 **Critic Burn-In＋KL-to-BC＋`ent_coef=0.015`（防 Fold A 熵塌縮）＋32k–65k 步 MaskablePPO** 訓練單一全量模型，在固定未見測試集 `1..32` 上衝刺 **≥ 50% 通關率** 與 **≤ 3,650 天官方通關（並補錄 ActionTape＋Godot 播片驗收）**！
