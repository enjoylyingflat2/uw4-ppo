# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 15:35 (UTC+8)
- **目前階段**：**階段 B2 前半（AI 專用 Chrome 切換＋同 Core 純舊 Bot 重測＋B1 副作用根治＋`StepMacro` 宏動作環境／Python Bridge／攻略劇本老師骨架完成）** → 下一輪進 **階段 B2 後半（打通新大陸滅雙霸宏動作 → 攻略劇本老師 32 種子 Colab 驗證 → 本機 Godot 錄影冒煙）**
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；最新遠端 `544b943f` 僅更新 `docs/reviews/core-audit/*.md`，`Uw4.Core`／資料零變動；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc3` 週剩 **74.7%**（5 小時剩 27.9%），不需換帳。

---

## 1. AI 專用 Chrome（埠 9333）與三支 Colab 切換驗證（R1 §8 ✅）

- **已切到 AI 專用 Chrome（`D:\ChromeAI`，`http://127.0.0.1:9333` 連線正常，`Chrome/158.0.8127.108`），舊 Chrome 可以關。**
- 三支 Colab 筆記本皆已於新 Chrome 開啟並完成兩輪 32 種子滿載實測（注意：新 Chrome 的 `authuser=0` 與 `authuser=1` 登入順序與舊 Chrome 互換）：

| 帳號 | 新 Chrome `authuser` | 筆記本 | 實測規格 | 目前狀態 |
|---|---|---|---|---|
| 躺平（`enjoylyingflat@gmail.com`） | `authuser=0` | `UW4_PPO_Acc1.ipynb` | **8 vCPU / 50.99 GB RAM**（225.83 GB 磁碟） | 已跑完兩輪 seeds 1..14（190.4s / 155.3s），已中斷刪除執行階段待機 |
| 陳品嘉（`chenpinchia@gmail.com`） | `authuser=2` | `UW4_PPO_Acc2.ipynb` | **8 vCPU / 50.99 GB RAM**（225.83 GB 磁碟） | 已跑完兩輪 seeds 15..28（163.2s / 159.0s），已中斷刪除執行階段待機 |
| 躺平2（`enjoylyingflat2@gmail.com`） | `authuser=1` | `UW4_PPO_Acc0.ipynb` | **2 vCPU / 12.67 GB RAM**（107.72 GB 磁碟） | 已跑完兩輪 seeds 29..32（340.2s / 333.7s），已中斷刪除執行階段待機 |

---

## 2. 同版本 Core（`74cc4ad8`）32 種子嚴格對照與副作用查核

### 2.1 三組同 Core 實測對照（伍丁，種子 `1..32`，`--fast --max-days 10000 --max-steps 600000`）

| 指標 | ① 純舊 Bot（Core `74cc4ad8`，[JSON](file:///D:/UW4_PPO/data/baseline_oldbot_core74cc_woodin_32.json)） | ② 舊上層＋B1 積極手腳（[JSON](file:///D:/UW4_PPO/data/baseline_newexec_oldbrain_woodin_32.json)） | ③ 舊上層＋B1.5 修復手腳（[JSON](file:///D:/UW4_PPO/data/baseline_b15_fixedexec_oldbrain_woodin_32.json)） |
|---|---:|---:|---:|
| **與階段 A (`413aa36c`) 差異** | **0 / 32（100% 逐位一致）** | — | — |
| **完賽率（≤10,000 天）** | **4 / 32（12.5%）** | **5 / 32（15.6%）** | 1 / 32（3.1%） |
| **集齊 7/7 霸者之證** | 4 / 32（12.5%） | **7 / 32（21.9%）** | 2 / 32（6.3%） |
| **≥6/7 霸者之證** | **17 / 32（53.1%）** | 12 / 32（37.5%） | 16 / 32（50.0%） |
| **≥5/7 霸者之證** | 21 / 32（65.6%） | 21 / 32（65.6%） | **26 / 32（81.3%）** |
| **通關天數（最快 / 中位 / 最慢）** | 6,722 / 7,044 / 8,611 天 | 8,043 / 8,618 / 9,666 天 | 7,096 天 |
| **海戰戰敗（GameOver）** | **1** | 4 | **1**（早死已根除） |
| **回到標題畫面** | 6 | 6 | **5** |
| **時間停止（卡選單）** | 0 | 1（`s=20` 解怒迴圈） | 1（`s=12` 事件對話框） |
| **最高現金中位數** | 237 萬金 | **240 萬金**（最大 1,318 萬） | 117 萬金（最大 1,183 萬） |

### 2.2 總機三點追查結論與修復
1. **Core 差異排除（追查點 1）**：`git log 413aa36c..544b943f` 僅改文件，`74cc4ad8` 重跑純舊 Bot 32 種子與 `413aa36c` **32/32 天數與步數 100% 逐位一致**，確認 B1 差異全來自手腳改動。
2. **B1 副作用根因與修復（追查點 2）**：
   - 本機精準重現 `s=10`（1,202 天、28,077 步）與 `s=21`（1,199 天、32,498 步）確認兩局皆因：① 被動靠港 `PortTask.Invest` 改成單趟 5 輪吃光餘錢買到 100%＋`Auto` 預設 `WarRefitGold` 過早降為 30/45 萬，抽乾早中期資金並提前惹怒地方勢力；② 在杭州灣內角 `(33397, 6614)` 撤退時 `LandDistance = 16px` 懲罰不夠重而反覆撞岸被來島家圍殺。
   - **已修正**（[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)、[PortManager.Refit.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Refit.cs)、[NavalBattleController.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/NavalBattleController.cs)）：被動投資與 `Auto` 改戰艦恢復保守門檻（將單趟 100% 買滿 `FullInvestTownId / AggressiveFullInvest` 與低門檻 `WarRefitGoldOverride` 留作**上層顯式原語**）；補上 `PalaceMenu` 解除怒氣次數上限（`_angryTries < 5`，根治 `s=20`）；海戰撤退對 `land < 48px` 重罰 `×0.05` 避免死胡同撞岸。
   - B1.5 32 種子驗證海戰戰敗從 4 降回 **1**、`≥5/7` 霸證從 65.6% 升至 **81.3%**；同時證明「舊上層無法自行協調前期保守與後期積極」，必須由宏動作層接手。
3. **7/7 霸證未通關查因（追查點 3）**：
   - 本機精準重現 `s=30`（10,000 天、394,227 步）：第 4,454 天就拿齊前 6 證，但舊上層在新大陸冷卻卡死整整 **5,522 天**，直到第 **9,976 天**才拿第 7 證並觸發 `E113`、正在直奔巴斯拉 `E114`（差 44.4 天）卻撞上 10,000 天上限；`s=16` 則是返航巴斯拉途中遇敵陣亡。
   - 已於宏動作層建立 **`MacroAction.RushEndingPort`（動作 11）**：一旦集齊 7/7 霸證即為**唯一合法解遮罩動作**，強制切 `DeckMode.Sail`、壓掉一切非結局工作，若 `E113` 未播先靠最近港觸發，隨即直衝巴斯拉（`#38`）播 `E114`。

---

## 3. 階段 B2 已完成項目（宏動作環境＋Python Bridge＋攻略劇本老師骨架）

1. **`BasePlayer.StepOnce()` 與 `QuestPlayer` 非侵入式宏動作掛鉤**：[BasePlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/BasePlayer.cs)、[QuestPlayer.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Quest/QuestPlayer.cs)。
2. **平坦離散宏動作環境 `RlMacroEnv`（`Discrete(13)`、`Box(64)` 唯讀觀測、合法動作遮罩）**：[MacroTypes.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/MacroTypes.cs)、[RlMacroEnv.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/RlMacroEnv.cs)。
   - 動作 0..6 對應 7 大海域推進、7 商船跑商、8 改戰艦、9 單趟買滿投資、10 主動攻港滅勢力、11 集齊 7/7 霸證直奔結局港、12 區域加速器（納哥普爾合約／索法拉 `#166`）。
   - 嚴守紅線：觀測僅讀玩家介面可見狀態，紅線靜態掃描已涵蓋 `Player/`、`Quest/`、`Rl/` 全部通過。
   - 伍丁自動鎖定 `KeepInFleet = {#88 米哈易爾, #37 謝爾, #21 查理}`。
3. **攻略劇本老師 `WoodinGuideTeacher`（6 組環球拓撲與門檻變體）**：[WoodinGuideTeacher.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Rl/WoodinGuideTeacher.cs)。
   - 依 `wooding_route.json` 跨海域相依設計單一環球無回頭拓撲：**印度洋收 `#88` → 東南亞（順收 `#21`）→ 東亞 → 非洲（順購 `#166`）→ 地中海（亞力山卓收 `#37`＋破巴夏）→ 北海 → 新大陸 → 印度洋（已帶 `#37` 收尾）→ 巴斯拉 `E114`**。
   - 本機初版冒煙（種子 5、種子 14）：皆以 **0 死亡、0 當機穩定推進至 6/7 霸證**（單局 35–40 秒），僅差最後一證新大陸雙霸。
4. **`macro-teacher` / `macro-bridge` CLI 與 Python `Gymnasium` 包裝**：[Program.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Program.cs)、[python/uw4_env.py](file:///D:/UW4_PPO/python/uw4_env.py)。
   - `dotnet test` **5 / 5 全過（0 警告 0 失敗）**：含紅線掃描、亂按遮罩 15 步不當機、老師重播 0 偏差。
   - `conda uw4-ppo` 下以 `sb3_contrib.common.wrappers.ActionMasker` 串接 `Uw4MacroEnv` 本機冒煙一次通過（`obs=(64,)`、`action_mask=(13,)`）。

---

## 4. 卡點與下一步（階段 B2 後半）

- **目前卡點**：**無**；剩餘主要效能瓶頸已鎖定在 **新大陸雙霸（埃斯康特 `#19`／瑪爾德納德 `#18`）的攻港滅勢力速度**（目前老師已穩過前 6 證，卡在 6/7）。
- **下一輪施工計畫**：
  1. **強化 `AttackFocusForce`（動作 10）對新大陸／地中海 100% 獨佔敵港的連續攻港開城＋單趟買滿 100%＋清艦破本據地保底流程**，本機快測種子 5／14 打穿 7/7 並把天數壓往 ≤ 3,650 天。
  2. **上三支 AI Chrome Colab 跑「攻略劇本老師」32 種子基準（含多變體比較）**，把完整數字與純舊 Bot（4/32、7,044 天）並列寫進 `PROGRESS.md`。
  3. **挑一條最快老師通關帶做 `tape-replay` 驗證＋本機 Godot 錄影冒煙**，確認整條訓練→回放→錄影管線暢通，接著進階段 C（Masked BC → JSRL → MaskablePPO）。
