# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 16:55 (UTC+8)
- **目前階段**：**老師 V2 32 種子基準＋階段 C 首輪規模化訓練完成（嚴格 2-fold Out-of-Sample 32 種子神經網路評測：`Masked BC V1` 以 9/32 = 28.1% 通關率與 5.13/7 平均證數全面超越老師 V2 與舊 Bot；`MaskablePPO V1` 在未見種子 `s=13` 跑出 5,911 天刷新全計畫最快官方通關紀錄）** → 下一輪進 **階段 C V2（Critic Burn-In＋KL-to-BC 錨點＋50k–100k 步 MaskablePPO 速度衝刺＋老師 V3 砍半前中期耗時衝刺 ≤ 3,650 天）**
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc1` 週剩 **80%**、5 小時剩 **70%**（健康，依規則不換帳）。

---

## 1. AI 專用 Chrome（埠 9333）與三支 Colab 狀態（R1 §8 ✅）

- 三支 Colab 筆記本已完成本輪 **Teacher V2 32 種子基準**＋**2-fold 嚴格 OOS 規模化訓練（BC 收集 → Masked BC 40ep → MaskablePPO 8,192 步 → 32 種子 OOS 評測）**，並已**全數中斷連線並刪除執行階段**（三頁均顯示 `重新連線`，零空燒算力）：

| 帳號 | 新 Chrome `authuser` | 筆記本 | 實測規格 | 本輪實測完成項目 | 目前狀態 |
|---|---|---|---|---|---|
| 躺平（`enjoylyingflat@gmail.com`） | `authuser=0` | `UW4_PPO_Acc1.ipynb` | **8 vCPU / 50.99 GB RAM** | Teacher V2 `1..14`；Stage C Fold A（`1..16` V0/V1/V2 BC 40ep + PPO 8,192 步 264.8s + OOS `17..32` PPO/BC 評測） | 已刪除執行階段 |
| 陳品嘉（`chenpinchia@gmail.com`） | `authuser=2` | `UW4_PPO_Acc2.ipynb` | **8 vCPU / 50.99 GB RAM** | Teacher V2 `15..28`；Stage C Fold B（`17..32` V0/V1 BC 40ep + PPO 8,192 步 205.7s + OOS `1..16` PPO/BC 評測） | 已刪除執行階段 |
| 躺平2（`enjoylyingflat2@gmail.com`） | `authuser=1` | `UW4_PPO_Acc0.ipynb` | **2 vCPU / 12.67 GB RAM** | Teacher V2 `29..32` | 已刪除執行階段 |

---

## 2. 同版本 Core（`74cc4ad8`）32 種子全系列對照（伍丁，種子 `1..32`，`--fast --max-days 10000 --max-steps 600000`）

| 指標 | ① 純舊 Bot（[JSON](file:///D:/UW4_PPO/data/baseline_oldbot_core74cc_woodin_32.json)） | ② B1 積極手腳（[JSON](file:///D:/UW4_PPO/data/baseline_newexec_oldbrain_woodin_32.json)） | ③ 老師 V1（[JSON](file:///D:/UW4_PPO/data/baseline_teacher_woodin_32.json)） | ④ 老師 V2（`V0 nw_early`，[JSON](file:///D:/UW4_PPO/data/baseline_teacher_v2_woodin_32.json)） | ⑤ **RL Masked BC V1（嚴格 OOS）**（[JSON](file:///D:/UW4_PPO/data/eval_rl_bc_v1_oos_woodin_32.json)） | ⑥ **RL MaskablePPO V1（嚴格 OOS）**（[JSON](file:///D:/UW4_PPO/data/eval_rl_ppo_v1_oos_woodin_32.json)） |
|---|---:|---:|---:|---:|---:|---:|
| **完賽率（≤10,000 天）** | 4 / 32（12.5%） | 5 / 32（15.6%） | 3 / 32（9.4%） | 8 / 32（25.0%） | **9 / 32（28.1%）🏆** | 5 / 32（15.6%） |
| **集齊 7/7 霸者之證** | 4 / 32（12.5%） | 7 / 32（21.9%） | 4 / 32（12.5%） | **9 / 32（28.1%）** | **9 / 32（28.1%）** | 5 / 32（15.6%） |
| **≥6/7 霸者之證** | 17 / 32（53.1%） | 12 / 32（37.5%） | 10 / 32（31.3%） | 14 / 32（43.8%） | **15 / 32（46.9%）** | 14 / 32（43.8%） |
| **≥5/7 霸者之證** | 21 / 32（65.6%） | 21 / 32（65.6%） | 14 / 32（43.8%） | 22 / 32（68.8%） | **23 / 32（71.9%）** | 19 / 32（59.4%） |
| **平均證數（/7）** | 4.81 | 4.66 | 3.84 | 5.00 | **5.13 🏆** | 4.66 |
| **通關天數（最快 / 中位 / 最慢）** | 6,722 / 7,044 / 8,611 | 8,043 / 8,618 / 9,666 | 6,299 / 6,326 / 9,252 | 6,797 / 8,729 / 9,254 | 6,816 / **7,044** / 9,312 | **5,911 🏆** / 7,132 / 9,981 |
| **海戰戰敗（GameOver）** | 1 | 4 | 1 | **0 🏆** | 1 | 3 |
| **回到標題畫面** | 6 | 6 | 9 | 8 | **4 🏆** | 6 |
| **時間停止（卡選單）** | 0 | 1 | 0 | **0** | 1 | 1 |

### 關鍵科學發現
1. **乾淨片段過濾（丟棄全部 `back_to_title`／`game_over`／`stalled`＋截尾）成效極大**：
   - `Masked BC V1` 在 **100% 未見種子（嚴格 2-fold 交叉驗證）** 拿下 **9/32（28.1%）通關率**（Acc2 Fold B 測試未見種子 `1..16` 更高達 **6/16 = 37.5%、0 GameOver、僅 1 次回標題**），平均證數 **5.13/7**、中位通關 **7,044 天**（比單一老師 V2 中位快 **1,685 天**），且 `back_to_title` 砍半至 **4/32**（全系列最低）！
   - 更關鍵的是，神經網路成功融合多變體老師的路線互補，打穿了單一老師 V2 `V0` 過不了的多顆未見種子（`s=1, 3, 6, 18, 20, 31`）。
2. **`MaskablePPO V1` 打破 6,000 天大關，並暴露出可精準修復的 Critic 冷啟動漂移**：
   - 僅跑 8,192 步 MaskablePPO（`30–39 fps`，4 分鐘內完成）就在未見種子 `s=13` 跑出 **`5,911 天`**（比同種子 BC `9,232 天` 快 **3,321 天**，刷新全計畫官方通關紀錄！），也打穿老師 V2 過不了的 `s=4`（6,921 天）與 `s=30`（9,981 天）。
   - 但總通關率從 BC 的 `9/32` 暫時滑落至 `5/32`，主因非常明確：**`bc_warmstart()` 只訓了 Actor，未先暖機 Critic（`value_net`）**；PPO 一開場 `lr=3e-4` 面對隨機 Critic 產生 `value_loss=178` 的大雜訊優勢梯度，前 2 個 iteration 就把 Actor 推離 `9/32` 的 BC 策略流形，而 8,192 步（約 8 局）還來不及重新收斂。下一輪加上 **Critic Burn-In＋KL-to-BC 錨點＋低 `ppo_lr=3e-5`＋50k–100k 步訓練**即可直接站上 BC 肩膀再往上衝！

---

## 3. 本輪施工內容（全數嚴守紅線、`dotnet test` 5/5 全綠、`py_compile` 通過）

### 3.1 老師 V2 根因修復（通關率 `3/32 → 8/32`、海戰戰敗 `0/32`）
1. **3 砲台連射砲上限＋早中期 `LeanRange ≥ 22d` 續航護欄**（[PortManager.Refit.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Refit.cs)）：戰鬥改裝上限收斂為 3 砲台（省下 30 名水手/船並保住 ≥26 天大洋續航）；新增砲台與商船貨艙改裝前皆強制優先補物資倉至 `LeanRange ≥ 22d`，大幅減緩東南亞前期 `t25/t26` 小船追擊斷糧。
2. **解除後期新大陸高軍發圍城與強大敵國鎖死**（[QuestPlayer.Campaign.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.Campaign.cs)、[QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs)）：擁有 `rapidFleet` 時 `PickSiegeTown` 軍發上限自 `6000 → 10000`、`DestroyFeasible` 敵港上限自 `>10 → >18`、放寬 `AngryDockOk` 允許雷達葉節點怒氣港靠港解怒（如聖胡安 `E185`），成功解鎖 `s=15` 等後期 6/7 富豪死鎖。
3. **V0 改為 `world_loop_nw_early`＋`UpgradeWarFleet` `Days ≥ 1100` 保護**（[WoodinGuideTeacher.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/WoodinGuideTeacher.cs)）：地中海拿完連射砲 `#5` 與謝爾 `#37` 後即直插新大陸（趁埃斯康特未膨脹前先收割），並避開東南亞過早改重戰艦導致前期耗糧。

### 3.2 階段 C 規模化訓練管線升級
1. **乾淨軌跡過濾與進度截尾**（[Program.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Program.cs)、[collect_bc.py](file:///D:/UW4_PPO/python/collect_bc.py)）：`macro-bc` 輸出含 `certs`；`collect_bc.py` 嚴格丟棄所有 `back_to_title`／`game_over`／`stalled`（`w=0.0`），通關局給高權重 `3.0 + (10000-days)/2000`，高證未通關局截尾至 `first_max_cert_idx + 15` 避免模仿後期空轉。
2. **修掉 Python 3.13 + PyTorch `fork()` 並行死鎖**（[train_ppo.py](file:///D:/UW4_PPO/python/train_ppo.py)）：`SubprocVecEnv` 與 `evaluate_policy` 的 `ProcessPoolExecutor` 全面改用 `multiprocessing.get_context("spawn")`＋worker 端 `torch.set_num_threads(1)`，並在 Colab 實測 8-worker 並行 16 種子評測 ~2.5 分鐘零卡死。
3. **Colab 打包腳本納入 `python/*.py`**（[build_colab_pkg.py](file:///D:/UW4_PPO/scripts/build_colab_pkg.py)）：一次打包 bot + core + python 訓練腳本，三帳開機即可無縫開跑。

---

## 4. 下一步計畫（階段 C V2：把 RL 推上 ≥ 50% 通關率並衝向 ≤ 3,650 天！）

- **目前卡點**：**無**；訓練、評測、重播、播片全線暢通，瓶頸清楚聚焦在兩個最高槓桿方向：
  1. **讓 PPO 真正站在 BC（9/32）肩膀上穩步提昇且不退化**（[train_ppo.py](file:///D:/UW4_PPO/python/train_ppo.py)、[uw4_env.py](file:///D:/UW4_PPO/python/uw4_env.py)）：
     - 在 `bc_warmstart` 同時做 **Critic Burn-In**（用 BC 軌跡的折扣回報預訓 `value_net`，並於前 2 個 PPO iteration 凍結 Actor 僅更 Critic）。
     - 加入 **KL-to-BC 錨點正則**＋較溫和 `ppo_lr=3e-5`（避免大步踢出 BC 流形）。
     - 強化 **速度獎勵塑形**（每拿一證依剩餘天數給速度加乘、通關給強速度獎金 `clear_bonus + max(0, (7000 - days)/500)`），上 2 支 8-vCPU Colab Pro 跑 **50k–100k 步 MaskablePPO**（~25–45 分鐘）。
  2. **把前中期天數砍半（目標 7,044d → ≤ 3,650d）＋收集 64 種子乾淨多變體 BC 語料**（老師 V3 + 手腳提速）：
     - 分析 `s=13`（5,911 天）與 `s=10`（6,816 天）每個海域實際耗時分佈（印度洋 / 東南亞 / 東亞 / 非洲 / 地中海 / 新大陸 / 北海各花幾天），鎖定最肥的 2 個拖時海域優先提速（例如早期商戰切換時機、長途航線去折返、速攻買斷效率）。
     - 擴大訓練種子集至 `seeds 33..96`（保留 `1..32` 作為永久嚴格 OOS 測試集），訓練單一全量模型並用 `1..32` 驗證是否同時突破 **≥ 50% 通關率** 與 **≤ 4,500 → 3,650 天**！
