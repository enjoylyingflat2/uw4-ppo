# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 16:00 (UTC+8)
- **目前階段**：**階段 B2 後半完成＋階段 C 訓練迴圈開跑驗證（老師 V1 32 種子基準＋ActionTape 0 偏差重播＋Godot 4.7.2 播片冒煙＋Masked BC／MaskablePPO 實跑全線貫通）** → 下一輪進 **階段 C 正式訓練（Colab 3 帳聯動：老師 V2 去早死加速＋多變體 BC 擴增＋MaskablePPO 規模化訓練衝破 3,650 天）**
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc3` 週剩 **68%**（高於 10%，依規則不換帳；5 小時剩 **5%**，將於 18:30 UTC+8 重置）。

---

## 1. AI 專用 Chrome（埠 9333）與三支 Colab 狀態（R1 §8 ✅）

- 三支 Colab 筆記本已於 AI 專用 Chrome（`D:\ChromeAI`，埠 `9333`）完成第三輪 32 種子滿載實測（`WoodinGuideTeacher` V1），並已全數**中斷連線並刪除執行階段**，零空燒算力：

| 帳號 | 新 Chrome `authuser` | 筆記本 | 實測規格 | 本輪實測（Teacher V1） |
|---|---|---|---|---|
| 躺平（`enjoylyingflat@gmail.com`） | `authuser=0` | `UW4_PPO_Acc1.ipynb` | **8 vCPU / 50.99 GB RAM** | seeds `1..14` 完成（157.8s），已刪除執行階段 |
| 陳品嘉（`chenpinchia@gmail.com`） | `authuser=2` | `UW4_PPO_Acc2.ipynb` | **8 vCPU / 50.99 GB RAM** | seeds `15..28` 完成（307.1s），已刪除執行階段 |
| 躺平2（`enjoylyingflat2@gmail.com`） | `authuser=1` | `UW4_PPO_Acc0.ipynb` | **2 vCPU / 12.67 GB RAM** | seeds `29..32` 完成（329.8s），已刪除執行階段 |

---

## 2. 同版本 Core（`74cc4ad8`）32 種子全系列對照（伍丁，種子 `1..32`，`--fast --max-days 10000 --max-steps 600000`）

| 指標 | ① 純舊 Bot（[JSON](file:///D:/UW4_PPO/data/baseline_oldbot_core74cc_woodin_32.json)） | ② 舊上層＋B1 積極手腳（[JSON](file:///D:/UW4_PPO/data/baseline_newexec_oldbrain_woodin_32.json)） | ③ 舊上層＋B1.5 修復手腳（[JSON](file:///D:/UW4_PPO/data/baseline_b15_fixedexec_oldbrain_woodin_32.json)） | ④ 攻略劇本老師 V1（`world_loop`，[JSON](file:///D:/UW4_PPO/data/baseline_teacher_woodin_32.json)） |
|---|---:|---:|---:|---:|
| **完賽率（≤10,000 天）** | 4 / 32（12.5%） | 5 / 32（15.6%） | 1 / 32（3.1%） | **3 / 32（9.4%）** |
| **集齊 7/7 霸者之證** | 4 / 32（12.5%） | 7 / 32（21.9%） | 2 / 32（6.3%） | **4 / 32（12.5%）** |
| **≥6/7 霸者之證** | 17 / 32（53.1%） | 12 / 32（37.5%） | 16 / 32（50.0%） | **10 / 32（31.3%）** |
| **≥5/7 霸者之證** | 21 / 32（65.6%） | 21 / 32（65.6%） | 26 / 32（81.3%） | 14 / 32（43.8%） |
| **通關天數（最快 / 中位 / 最慢）** | 6,722 / 7,044 / 8,611 天 | 8,043 / 8,618 / 9,666 天 | 7,096 天 | **6,299 / 6,326 / 9,252 天** |
| **海戰戰敗（GameOver）** | 1 | 4 | 1 | **1**（`s=31`） |
| **回到標題畫面** | 6 | 6 | 5 | 9（早中期斷糧為主） |
| **時間停止（卡選單）** | 0 | 1 | 1 | **0** |

### 關鍵數字解讀
- **通關速度全面刷新**：Teacher V1 最快 **`6,299 天`**（`s=23`）、中位數 **`6,326 天`**（`s=30`，另有 `s=2` 9,252 天），比純舊 Bot 最快（6,722 天）快 **423 天**、中位數（7,044 天）快 **718 天**，比 B1 中位數（8,618 天）快 **2,292 天**，且 **0 場時間停止**、**海戰戰敗維持 1 局**。
- **跨平台確定性再度驗證**：Linux Colab 與 Windows 本機在 `s=1`（10,000d / 7/7 / 915 macro steps）與 `s=2`（9,252d / 7/7 / 934 macro steps）100% 逐位一致。

---

## 3. 本輪根因修復與新增能力

### 3.1 診斷並根治 5 個核心瓶頸（全數嚴守紅線、`dotnet test` 5/5 全綠）
1. **`DeckMode.Battle` 航速暴跌 Bug**（[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)）：原 `RoomPriorityBattle` 將測量室（房型 3）、主桅操帆（15）、廚房（13）排到 9～14 順位，切戰鬥配艙後自動移動熄火、航速掉到 45～98 px/天導致大西洋無限緊急折返。修正為優先保留 `5, 3, 8, 7, 4, 15, 13, 19, 14, 16`，實測航速恢復至 250～399 px/天。
2. **怒氣港單趟解怒率過低**（[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)、[QuestPlayer.Campaign.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.Campaign.cs)）：查證 Core `PalaceRules.cs` 每次 20 袋解怒機率 21%；將 `PalaceMenu` 單趟解怒由 1 輪擴增至最多 6 輪（單趟成功率 21%→75.7%）、消除 `_angryTries` 雙重計數，並讓 `AngryDockOk` 放行 `FullInvestTownId`，使剛攻破的 10% 敵港可單趟「靠港解怒→5 輪買滿 100%」直接踢出對手。
3. **大洋續航保護與連射砲 `#5` 解鎖**（[PortManager.Refit.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Refit.cs)、[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)）：在 `BestRefit` 優先偏好「3 砲台連射砲 `#5`＋大洋續航 ≥ 26 天」，避免 4 砲台把物資倉擠死在 17 天續航；`ForcedRefitIntent=War` 時將解鎖連射砲的軍港軍事投資門檻降至 50 萬金。
4. **公會地圖順路預購＋消除 `RegionAccelerator` 跨海折返**（[QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs)、[RlMacroEnv.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/RlMacroEnv.cs)）：新增通用 `PrebuyGuildItems`（伍丁設 `#166` 巴斯拉地圖、`#164` 麻六甲地圖、`#161` 漢堡地圖，0 繞路順手買齊）；限定納哥普爾合約加速只在人在印度洋時亮起，消除先前 Action 12 跨海回拉 110+ 次的嚴重浪費。
5. **強化 `AttackFocusForce` 與 `WoodinGuideTeacher` 協同**（[RlMacroEnv.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/RlMacroEnv.cs)、[WoodinGuideTeacher.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/WoodinGuideTeacher.cs)）：新增 `PickAttackBuyoutGoal` 在攻城開缺口後立即飛去買斷 100%；硬仗區須 `rapid >= 3`（至少 3 艘連射砲 `#5`）才主動壓上，並消除跨海半路 `%5`/`%6` 插隊打斷長途攻港中繼。

### 3.2 ActionTape 0 偏差重播＋本機 Godot 4.7.2 播片冒煙（R1 §3 ✅）
- **通關帶 0 偏差驗證**：以 `macro-teacher --record` 錄下 `seed 2` 通關帶（9,252 天、7/7 證、E114），經 `Uw4.Rl.Bot tape-replay` 驗證：**338,633 筆動作 0 不一致、7,426 / 7,426 狀態雜湊 100% 一致**（SHA-256 `b9e77714...`，耗時 22 秒）。
- **本機 Godot 4.7.2 播片冒煙**：執行 `D:\Godot_C\Godot_v4.7.2-stable_mono_win64_console.exe --path D:\UW4_GAME\src\Uw4.Godot -- --uw4-mode video-replay ...`（`headless.tape.jsonl`、8x、fast、逐步簽章），成功開窗算繪並自動收尾（意外來源 `0`、逐步簽章比對 `27/27` 100% 一致），確認播片錄影管線暢通。

### 3.3 階段 C 小規模訓練迴圈實跑打通（Masked BC → MaskablePPO ✅）
- 新增 `macro-bc` 軌跡收集子命令（[Program.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Program.cs)）、多執行緒資料收集器（[python/collect_bc.py](file:///D:/UW4_PPO/python/collect_bc.py)）與兩階段訓練腳本（[python/train_ppo.py](file:///D:/UW4_PPO/python/train_ppo.py)）。
- **本機小規模端對端煙霧實跑全部通過**：
  - `collect_bc.py` 收集 `seeds 1,2,5` 共 **2,793 筆 `(obs[64], mask[13], action, weight)`** 存入 `artifacts/bc_smoke.npz`（49s）。
  - `train_ppo.py` 執行 **Masked BC 暖啟動 25 epochs**：loss **`1.3346 → 0.1711`**、masked accuracy **`61.4% → 94.1%`**，權重直接無縫載入 `sb3_contrib.MaskablePPO`。
  - 接著執行 **MaskablePPO（2× `SubprocVecEnv`、256 步）**：吞吐 **20 macro-steps/s**（12.8s 完成，`approx_kl=0.0419`、`loss=0.00769`、0 NaN、0 當機），產出 `bc_warmstart.zip` 與 `ppo_latest.zip`。

---

## 4. 卡點與下一步（階段 C 正式訓練＋邊練邊修老師）

- **目前卡點**：**無**；剩餘主要提分機會明確：
  1. Teacher V1 的 `back_to_title` 9 局（多為前中期跨海斷糧或東亞早攻）與 6 局富豪 `6/7`（`s=15` 1,069 萬金、`s=20` 2,068 萬金），以及 `s=1` 7/7 差 34 天通關。
  2. RL 訓練迴圈已完全暢通，可直接上三支 Colab 進行 **「邊練 PPO、邊修老師」** 迭代。
- **下一輪施工計畫**：
  1. **快修老師 V2 的兩個高槓桿點**（約 15 分鐘）：① 調查 `s=6` (d651) / `s=14` (d1279) / `s=17` (d1605) 早期回標題原因，加入前期續航與保守護欄，把 9 局早死救回；② 優化新大陸「先拿空額橋頭堡（伯南布哥/卡恩內/牙買加）再開戰」避免過早封鎖加勒比海補給，目標把 32 種子通關率拉上 ≥ 30–50%、最快推向 ≤ 4,500 天。
  2. **在 3 支 AI Chrome Colab 上正式開跑階段 C（Masked BC 擴增＋MaskablePPO 規模化訓練）**：用多變體老師（V0..V5）收集 100+ 局通關／高證軌跡做 Masked BC 暖啟動，並在 2 支 8-vCPU Colab Pro（各 8 env ≈ 65–75 macro-steps/s）展開首輪 20k–50k 步 MaskablePPO 訓練，搭配固定 32 種子驗證集追蹤通關率與中位天數是否超越老師 V2 與純舊 Bot。
