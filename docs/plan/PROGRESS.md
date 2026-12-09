# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-09 15:08 (UTC+8)
- **目前階段**：**階段 B1（底層執行器手腳修復＋舊上層×新手腳 32 種子對照量測）完成** → 下一輪進 **階段 B2（`StepMacro` 宏動作環境＋攻略劇本老師 32 種子驗證＋Godot 錄影冒煙）**
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc3` 週剩 **80.9%**（5 小時剩 52.7%），不需換帳。

---

## 1. 已完成項目與驗收數字

### 階段 A（全部完成 ✅）

| 項目 | 狀態 | 驗收數字與產出 |
|---|---|---|
| **A1. Core 換最新版＋精簡骨架＋FastMode** | ✅ 完成 | • `D:\UW4_PPO_core` 對齊 `origin/core-audit`（階段 B1 再追新至 `74cc4ad8`），移除過度工程化的雜湊 v2（保留標準 `tape-replay`）。<br>• `FastMode`（`--fast`）實測提速 **~29%**，動作帶 SHA-256 **逐位元 100% 一致**。<br>• [scripts/build_colab_pkg.py](file:///D:/UW4_PPO/scripts/build_colab_pkg.py) 打包 `linux-x64` 自含執行檔＋`data/`＋7 個 `newgame_*.json`：**27.07 MB（3 段 9.5 MB）**。 |
| **A2. 本機 conda `uw4-ppo`（Python 3.13）** | ✅ 完成 | • 建於 `C:\Users\Pinchia\.conda\envs\uw4-ppo`（未動 `uw4-re`），鎖定 [python/requirements.lock](file:///D:/UW4_PPO/python/requirements.lock)（Python 3.13.16、torch 2.15.0+cpu、gymnasium 1.4.0、SB3 / sb3-contrib 2.9.2）。 |
| **A3. 三支 Colab 全開（最大 CPU＋RAM）** | ✅ 完成 | • `authuser=1`（`UW4_PPO_Acc1.ipynb`，8 vCPU／50.99 GB RAM）、`authuser=2`（`UW4_PPO_Acc2.ipynb`，8 vCPU／50.99 GB RAM）、`authuser=0`（`UW4_PPO_Acc0.ipynb`，2 vCPU／12.67 GB RAM），合計 **18 vCPU／114 GB RAM**。 |
| **A4. 舊 Bot 伍丁 32 種子基準** | ✅ 完成 | • 原始資料已補齊 ASCII `stop_kind` 與 `summary`（嚴格 UTF-8 無 BOM）：[data/baseline_oldbot_woodin_32.json](file:///D:/UW4_PPO/data/baseline_oldbot_woodin_32.json)。<br>• 完賽 **4 / 32（12.5%）**（6,722 / 6,769 / 7,320 / 8,611 天，中位 **7,044 天**，≤3,650 天 **0/32**）。 |
| **A5. 伍丁路線表（Core 實碼驗證）** | ✅ 完成 | • [data/wooding_route.json](file:///D:/UW4_PPO/data/wooding_route.json) 與 [data/wooding_route.md](file:///D:/UW4_PPO/data/wooding_route.md)。確認必留主隊 `#88` 米哈易爾、`#37` 謝爾、`#21` 查理；索法拉 `#34` 預購 `#166`；新大陸 `E88` 硬性要求消滅埃斯康特 `#19` 與瑪爾德納德 `#18`。 |
| **A6. 老師方案定案** | ✅ 完成 | • 採納「攻略劇本老師＋多順序變體」接於修好的執行器之上，再用 Masked BC → JSRL → MaskablePPO 讓 AI 自主超越老師。 |

### 階段 B1：底層執行器手腳修復＋舊上層×新手腳 32 種子對照（完成 ✅）

1. **Core 追新與紅線清零**：
   - `D:\UW4_PPO_core` 追至最新 `origin/core-audit` `74cc4ad8`並更新 [CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)。
   - 移除 [InvariantOracle.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Harness/InvariantOracle.cs) 內殘留的禁止呼叫 `EventsBehindClosedSigns()`；新增 [ExecutorTests.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Tests/ExecutorTests.cs)（含紅線靜態掃描、商船改艙＋回放 0 偏差、4 種甲板模式驗證），`dotnet test` **4/4 全過（0 警告 0 錯誤）**。
2. **執行器手腳能力升級（嚴守「怎麼做」與上層策略分離，不寫死攻打對象與劇本順序）**：
   - **甲板與全職位換裝**（[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)、[PortManager.Deck.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Deck.cs)、[PortManager.Proxy.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Proxy.cs)）：
     - 修復 `RoomPriority40` 房型錯誤（`17` 飼養室 → `19` 參謀室）。
     - 新增 `DeckMode`（`Default / Sail / Trade / Battle`）純運算最佳配艙 `ComputeOptimalDeck`（零 RNG），改寫 `DeckStep` 支援實質抓起／互換／退回未配置，自動把弱員換下、高能力者上任。
     - 擴充 `EquipPlan` 涵蓋測量員／外交官／主計長／舵手／砲手／突擊隊長／地方艦隊統率 ≥ 150／主角武防；`EquipStep` 改走 `DeckOpKind.Roster`（海員一覽）解決非旗艦艙位夥伴「不在旗艦艙位上」無法換裝問題。
     - 新增 `ExtraProtectedCompanions`（`KeepInFleet` 介面），上層可鎖定必留主隊夥伴不被派出當地方艦隊或召回順序誤動。
   - **商船擴艙、加帆、戰艦門檻與單趟 100% 投資**（[PortManager.Refit.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.Refit.cs)、[PortManager.cs](file:///D:/UW4_PPO/csharp/Uw4.Rl.Bot/Player/PortManager.cs)）：
     - 新增 `RefitIntent`（`Auto / MerchantCargo / SailsOnly / War`）、`ForcedRefitIntent`、`WarRefitGoldOverride`、`WarRefitKeepOverride`。
     - 納入萬用追加艙 `21/22` 並嚴守 Core `RemodelSession.CycleRoom` 規則（中型格 24 與大型格 30 不可改砲台 `8`）。
     - 新增冪等 `PlanMerchantCargoRefit`：第 2–4 天即可 0 金把伍丁 3 號船兵員室與萬用艙擴滿貨艙（貨艙 10 → 14+），並放寬追加帆門檻（15 萬 → 3 萬）與預設戰艦門檻（80/60 萬 → 45/30 萬）。
     - 實測抓出並即時修補一隻執行器 bug：初版 `Auto` 商船擴艙誤把已改裝的 3 砲台裝甲戰艦降級拆倉回商船；已補上戰艦與物資倉庫保護（`Auto` 不動 ≥3 砲台／已裝甲／已戰艦改造船，且不拆既有物資倉）。
     - 升級 `ExchangeMenu` 單趟投資上限（原本 1 輪 20%／上限 80% → 最多 5 輪單趟買到 **100%**，並以 `ObtainableSharePoints` 納入交戰中敵方佔有率以配合攻港開城後立刻吃滿）。
3. **UTF-8 編碼修正**：
   - 已確認並補齊 [data/baseline_oldbot_woodin_32.json](file:///D:/UW4_PPO/data/baseline_oldbot_woodin_32.json) 為純 UTF-8（無 BOM）且每筆皆含可讀 ASCII `stop_kind` 與頂層 `summary`；本次新基準 [data/baseline_newexec_oldbrain_woodin_32.json](file:///D:/UW4_PPO/data/baseline_newexec_oldbrain_woodin_32.json) 採同一嚴格 UTF-8 格式。

---

## 2. 階段 B1 消融對照：純舊 Bot vs 舊 Bot 上層＋新手腳（32 種子，伍丁）

三支 Colab 同步並行跑完種子 `1..32`（`--fast --max-days 10000 --max-steps 600000`，總牆鐘僅 **4.7 分鐘**：ACC1 160.3s、ACC2 258.6s、ACC0 281.3s），對照結果如下：

| 指標 | 舊 Bot 基準（階段 A，Core `413aa36c`） | 舊上層＋新手腳（階段 B1，Core `74cc4ad8`） | 變化 |
|---|---:|---:|---|
| **完賽率（≤10,000 天）** | **4 / 32（12.5%）** | **5 / 32（15.6%）** | +1 局（+3.1 pp） |
| **集齊 7/7 霸者之證** | **4 / 32（12.5%）** | **7 / 32（21.9%）** | **+3 局（+9.4 pp）**（`s=16`、`s=30` 已 7/7 證、必經 25/26 僅差回港播結局） |
| **≥5/7 霸證比例** | 21 / 32（65.6%） | 21 / 32（65.6%） | 持平 |
| **10 年內（≤3,650 天）完賽** | 0 / 32（0%） | 0 / 32（0%） | 單修手腳無法打破上層慢逛瓶頸 |
| **通關天數（最快 / 中位 / 最慢）** | 6,722 / 7,044 / 8,611 天 | 8,043 / 8,618 / 9,666 天 | 舊上層不懂路線規劃，手腳變富後仍在六大海域來回切換 |
| **最高現金（中位 / 最大）** | 未統計（多局長期缺錢） | **240 萬 / 1,318 萬金**（10 局 ≥ 400 萬、3 局 ≥ 1,100 萬） | 經濟能力大幅躍升 |
| **停止原因分佈** | `clear` 4、`day_limit` 21、`back_to_title` 6、`game_over` 1 | `clear` 5、`day_limit` 16、`back_to_title` 6、`game_over` 4、`other` 1 | `day_limit` 減 5 局；回標題持平 6 局 |

**關鍵診斷結論**：
1. **手腳已大幅變強**：開局第 2–4 天即能 0 金擴滿貨艙、30 天內加帆、全職位自動換裝與單趟 100% 投資，讓多局資金輕鬆滾上 **400 萬～1,318 萬金**，集齊 7/7 霸證局數從 4 局升至 **7 局（+75%）**；且全 32 種子近千萬步中，新甲板／新裝備／新改艙／單趟投資 **0 次卡選單**。
2. **純修手腳的上限已清楚量出**：即使手握 1,100 萬現金，舊 Bot 上層（`QuestPlayer` HTN）仍會跨六大海域無序切換、盲目 `SeaSearch` 千餘次、且不懂在「前期純商船避戰」與「湊足資金改滿戰艦再決戰」之間做戰略切換（造成 3 局早期海戰戰敗與 16 局卡 10,000 天）。因此下一階段（B2）直接上 **宏動作層＋攻略劇本老師** 接管「去哪裡、先做什麼、何時改戰艦／宣戰攻港滅勢力」，收益將立竿見影。
3. **附帶抓出的舊程式小 bug（B2 順手補 1 行）**：`s=20` 在杭州因舊版 `PalaceMenu`「解除怒氣軍事投資」在佔有率達 100% 後未設輪數上限而原地循環觸發 `時間停止`，B2 補上單次靠港上限（如最多 3 輪）即可根治。

---

## 3. Colab 目前狀態

| 帳號 | 筆記本 | 規格 | 目前狀態 |
|---|---|---|---|
| `authuser=1`（躺平） | `UW4_PPO_Acc1.ipynb` | 8 vCPU / 50.99 GB RAM | 已跑完 B1 seeds 1..14（160.3s），已中斷刪除執行階段待機 |
| `authuser=2`（陳品嘉） | `UW4_PPO_Acc2.ipynb` | 8 vCPU / 50.99 GB RAM | 已跑完 B1 seeds 15..28（258.6s），已中斷刪除執行階段待機 |
| `authuser=0`（躺平2） | `UW4_PPO_Acc0.ipynb` | 2 vCPU / 12.67 GB RAM | 已跑完 B1 seeds 29..32（281.3s），已中斷刪除執行階段待機 |

---

## 4. 卡點與下一步（階段 B2）

- **目前卡點**：**無**。
- **下一輪（階段 B2）施工計畫**：
  1. **補 1 行 `PalaceMenu` 解除怒氣投資上限保護**（防 `s=20` 類原地重複投資），並補齊攻港滅勢力與納哥普爾合約的執行器原語（「怎麼攻港開城後立刻投資買滿＋清敵艦破本據地」，不把打誰／何時打寫死在執行器）。
  2. **拆 `BasePlayer.StepMacro` ＋ 建立精簡平坦 `Discrete` 宏動作空間與唯讀觀測（不含任何 `seed`/`RngState`）＋ `Uw4.Rl.Bridge`（JSON-lines IPC）＋ Python `Gymnasium` 環境**。
  3. **實作 `wooding_route.json` 驅動的「攻略劇本老師」**（含 `KeepInFleet = {88, 37, 21}`、商戰模式切換、區域推進順序與 6～8 組順序／門檻變體）。
  4. **三支 Colab 跑「攻略劇本老師」32 種子基準**，把數字寫入 `PROGRESS.md` 與舊 Bot（4/32、7,044 天）及 B1（5/32、8,618 天）並列比較，並挑一條老師通關帶做 **本機 Godot 錄影冒煙**（確認整套「手腳＋上層＋回放＋錄影」管線暢通）。
