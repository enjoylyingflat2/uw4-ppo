# R0 開工前盤點報告（Neon，2026-12-09）

> 執行者：Neon（Gemini 4 Neon High）。本輪嚴格遵守「只盤點、不施工」原則：未寫產品程式、未開分支、未 commit／push、未呼叫 GPT 或 Opus（額外花費 US$0），也未動任何禁止目錄或他人分支。

---

## 1. 我讀懂的目標

本專案要為《大航海時代 IV》建立合規強化學習線，方法為「修好共用底層執行器 → 256 局多變體示範模仿（Masked BC）→ 老師合法前綴交棒（JSRL）→ 帶合法遮罩的 MaskablePPO」。
紅線只有一條：絕不預看主局未來亂數、不呼叫非玩家改世界函式；其餘唯讀內部資訊全部可用。
第一個里程碑是先打穿 **伍丁（主角 #5）**，在未見 32 驗證種子上通過 8 道防作弊驗收與 Godot 結局實拍，並穩定贏過純模仿（BC）與同執行器老師（Bot-p46），首輪目標中位數 **≤ 3,650 天（10 年內）**。
在 Dot A 的 `core-audit` 尚未定版前，先釘住一個基準 commit 推進與 Core 細節解耦的工程骨架，待 Core 定版後再切換基準並重跑驗收。
本機僅供單局除錯與小測，所有多種子壓測與訓練全部上 Google Colab High-RAM CPU 執行。

---

## 2. 環境實測結果

### 2.1 總表

| 實測項目 | 狀態 | 實測結果與關鍵數字 |
|---|---|---|
| **agy 三支帳號額度** | **通過** | 切帳號前已確認無其他 `agy` 行程（僅自身執行中），查完已切回 `acc3` 並驗證：<br>• `acc1`：週額度剩 **89.9%**（12/13 23:10 重置）、5h **100%**、3p 週 **100%**<br>• `acc2`：週額度剩 **60.2%**（12/13 15:26 重置）、5h **100%**、3p 週 **100%**<br>• `acc3`（目前作用中）：週額度剩 **91.9%**（12/14 17:34 重置）、5h **96.2%**、3p 週 **100%** |
| **Codex 與 Opus 幫手狀態** | **通過** | • `codex_rotate.py`（未耗額度）：`chen` 週已用 **15%**（12/14 重置，作用中）；`enjoy` 週已用 **98%**（12/10 重置）。<br>• `opus.ps1 -Check`（未呼叫模型）：Max 與 API 皆為 `loggedIn: true`，`tools/prefer_api` 存在，預設先走 API。 |
| **Chrome MCP 連線** | **通過** | 成功透過 `--autoConnect` 連上主人已登入之 Chrome，保留主人原分頁（Page 1），全程僅開新分頁實測並於測完關閉自開分頁。 |
| **Colab 三支帳號盤點** | **部分待主人** | `authuser=1`（主力 Pro）通過、`authuser=0`（輕量非高 RAM）確認完成；**`authuser=2`（第二支 Pro）開啟筆記本時跳出《Colab 服務條款》同意框，依規停手待主人點同意**；`authuser=3` 未登入（HTTP 401）。詳見下表 2.2。 |
| **Colab 主力（`authuser=1`）探針** | **通過** | 成功選取 **CPU＋大量 RAM** 並連線實測（單格總耗時 **16.4 秒**）：<br>• `nproc`：**8 vCPU**<br>• `free -g`：**50 GB RAM**（49 GB 可用；介面顯示 50.99 GB RAM／225.83 GB 磁碟）<br>• `python3 --version`：**Python 3.13.18**<br>• `dotnet`：**無（NO_DOTNET）**（符合預期，使用自含執行檔）<br>• `pip install -q sb3-contrib==2.9.2 gymnasium`：**安裝與匯入成功**（`gymnasium 1.4.0`、`stable_baselines3 2.9.2`、`sb3_contrib 2.9.2`、`torch 2.14.1+cpu`）<br>• 跑完已執行**「中斷連線並刪除執行階段」**並確認狀態轉為已中斷。 |
| **本機 Core 工作區（Worktree）** | **通過** | 已建立 `D:\UW4_PPO_core`（detached HEAD 指向 `origin/core-audit` `dd96b814`），工作區乾淨，未動 `D:\UW4_GAME` 的 `master` 或 `core-audit` 分支本身。 |
| **本機 `.NET` 編譯與伍丁單局實測** | **通過** | • 本機環境：`.NET SDK 10.0.404`、`Python 3.14.7`、已安裝 `D:\Godot\Godot.exe` 與 `Godot_console.exe`。<br>• `dotnet build src/Uw4.Bot/Uw4.Bot.csproj -c Release`：**通過**（0 警告 0 錯誤，**11.78 秒**；含 CLI 總耗時 12.14 秒）。<br>• 伍丁參數查證：`--heroes 5`（0..6 對應主角編號）。<br>• 短上限實跑（`quest --heroes 5 --max-days 300 --seed 101 --max-steps 30000 --minutes 3 --record ...`）：**通過**，300 天、7,148 步、證 0/7、必經 1/26，純模擬 **5 秒**（含載入資料 **6.79 秒**）。<br>• 動作帶獨立重播（`tape-replay`）：**通過**，7,148 筆動作 0 差異、雜湊 **166/166 一致（100%）**，耗時 **3.82 秒**。<br>• 既有無預檢測試（`fairness-smoke`）：**通過**，62,565 筆觸發觀測、6 筆隨機規則、2,328 設施檢查全過。 |
| **本機 `linux-x64` 自含發佈與打包大小** | **通過** | • `dotnet publish -c Release -r linux-x64 --self-contained true`：**通過**（**7.16 秒**），產出 **82.44 MB（86,448,025 bytes，196 檔）**。<br>• `data/`：**28.37 MB**；`saves/` 全量：**45.93 MB**（其中訓練真正需要的 `saves/newgame_*.json` 僅 **5.09 MB**）。<br>• Python `tar.xz`（preset=6）打包 `bot + data + 全 saves + BRIEF.md`：**27.31 MB（28,632,000 bytes）**，壓縮耗時 36.06 秒，以 9.5 MB 切分剛好 **4 段**（若僅含 `newgame_*.json` 仍約 3～4 段，上傳極輕量）。 |
| **本機 Python RL 套件** | **缺（預計自補）** | 本機 Python 3.14.7 尚未安裝 `numpy`、`torch`、`gymnasium`、`stable_baselines3`、`sb3_contrib`（均為 MISSING）。 |
| **舊包 `D:\UW4_GAME\artifacts\colab_pkg\`** | **部分可重用** | • **不可重用**：`uw4/bot/`（82.38 MB）、`uw4_colab.zip`（40.36 MB）、`split/part00..03`（28.63 MB）、`data/`、`saves/` 均為 Phase 4.4 舊 Core 快照，必須重打。<br>• **可改造重用**：`uw4/run_colab.sh`、`health/health.sh`（`xargs -P` 平行跑局＋`timeout` 保護＋自動 `tape-replay`）、`health/health_summary.py`（逐局停因與卡點彙整）、`health/ablation_1205/abl.py`（配對天數差與停因轉移統計），可直接改造成 T10 消融與 T12 驗收工具。 |

### 2.2 Colab 三支帳號 `authuser` 對照表

| `authuser` | 帳號名稱與信箱 | Colab 方案標示 | 能否選「CPU＋大量 RAM」 | 實測規格與備註 |
|---:|---|---|---|---|
| `0` | 躺平2 (`enjoylyingflat2@gmail.com`) | 「Colab」首頁（Pixel 附贈版，無 Pro 標章） | **否**（選單完全沒有「大量 RAM」開關；高階 GPU 全灰，僅 CPU / T4 / v5e-1 TPU） | 輕量驗證、重播檢查或跑非高需求腳本用。 |
| `1` | 躺平 (`enjoylyingflat@gmail.com`) | **「Colab Pro」首頁**（Google AI 合約） | **是（已實測連線）** | **主力帳號**：8 vCPU、50 GB RAM、225.83 GB 磁碟、Python 3.13.18，`sb3-contrib==2.9.2` 實裝通過。 |
| `2` | 陳品嘉 (`chenpinchia@gmail.com`) | **「Colab Pro」首頁**（Google AI 合約） | **待主人同意條款後確認**（預期可選） | 進入筆記本時跳出《Colab 服務條款》同意框，依規停手；同意後可當第二主力帳號。 |
| `3` | （未登入） | — | — | 回傳 HTTP 401 並要求重新登入，確認只有 0/1/2 三支帳號。 |

---

## 3. 缺口清單

| 類別 | 缺口內容 | 歸屬 | 具體補法／需求與預估時間 |
|---|---|---|---|
| **權限／帳號** | `authuser=2`（陳品嘉）尚未同意《Colab 服務條款》，無法開啟執行階段確認「大量 RAM」。 | **需要主人** | 用 Chrome 開啟 `https://colab.research.google.com/notebooks/pro.ipynb?authuser=2`，在跳出的《服務條款》視窗按「同意」，再點上方「執行階段 → 變更執行階段類型」確認「大量 RAM」開關可勾選。*（不擋開工，要用第二主力帳號前再按即可）* |
| **權限／續跑** | `authuser=1`（躺平）尚未授權 Colab 存取 Google Drive（`drive.mount` 首次執行需人工按 OAuth 同意）。 | **需要主人** | 待進入 T11（Colab 續跑測試）時，由我準備好掛載儲存格，請主人在 Chrome 彈窗點一次允許存取 Drive（建議統一存放在 `/MyDrive/UW4_PPO/`）。*（不擋 T01～T09 本機開發）* |
| **規則決定** | 定案報告第四節第 2～5 題尚未正式勾選（獨立亂數模擬前瞻是否進主榜、原版怪招套利口徑、盲測 48 vs 64 種子、主人是否親打一局伍丁）。 | **需要主人** | 見第 7 節精簡選項表，主人快速勾選即可。*（不擋開工，T14／盲測前定案即可）* |
| **Core 定版** | `uw4-game` 的 `core-audit` 七角驗收目前 4/7（伍丁已過、麗璐／華梅／杏太郎仍在跑），Core 尚未凍結打版號。 | **需要 Dot A** | ① 伍丁相關 Core 邏輯若在後續修正中有任何更動，請於 commit 訊息註明是否影響 `newgame_5.json`、船廠改艙、海戰或事件觸發；② 七角完成後在 `uw4-game` 打出正式 Core tag（例如 `core-v1`）通知我們切換 `D:\UW4_PPO_core` 重跑 8 閘門與 Bot-p46 基準。 |
| **老師與對決介面** | Dot B 的手寫演算法線（`D:\UW4_ALGO`）目前在系統研究期，尚未有可執行的對照 Bot。 | **需要 Dot B** | ① 目前不需要等 Dot B，我先用現有 Bot 升級出的 `Bot-p46` 當老師並對照；② 待我完成 T14 釋出 `exec-v1`（共用執行器與契約文件）後，請 Dot B 評估是否直接掛接同執行器，或待 Dot B 新 Bot 完工後提供動作帶／策略介面作升級老師與主賽對照。 |
| **本機工具** | 本機 Python（3.14.7）缺少 `numpy`、`gymnasium`、`torch`、`sb3-contrib==2.9.2`，無法在本機跑 Gym 骨架單元測與 JSONL 煙霧測。 | **我自己補** | 建立隔離虛擬環境（`D:\UW4_PPO\.venv`，若 Python 3.14 缺 `torch`/`sb3-contrib` 預編譯 wheel，改用本機另裝或 `uv` 拉 Python 3.13 對齊 Colab 的 3.13.18），鎖出 `requirements.lock`。預估 **0.5 小時**。 |
| **程式能力（已縮小）** | `core-audit`（`dd96b814`）已內建無亂數預檢的 `LiveEventState` 與 `fairness-smoke`，省去部分 T04 工時；但仍缺：`FastMode` 開關（`InvariantOracle` 仍每港做 762 KB JSON 往返）、雜湊 v2、100×8 局中亂數擾動＋靜態禁呼掃描、`BasePlayer` 暫停交棒、17/19 房型修復與甲板互換／海員一覽換裝、商船擴艙／戰艦去門檻、攻港遺跡外交原子化、`Discrete(52)`＋~250 維觀測、JSONL 常駐子程序、`tape-to-video` Godot 重播。 | **我自己補** | 依第 5 節重排後的 T01～T15 逐步實作（於 `D:\UW4_PPO` 獨立 C#＋Python 專案內施工）。前置到 T13 預估 **約 6～8 個工作天**（含 Colab 驗證）。 |
| **資料打包腳本** | `Uw4.Bot` 目前靠 `FindRoot()` 往上找 `BRIEF.md` 定位 `data/` 與 `saves/`，尚無 `--root` 參數，也缺一鍵打包分段腳本。 | **我自己補** | 在 `D:\UW4_PPO` 的 C# 執行器加入 `--root` 參數，並寫一支 Python 打包腳本（自動 `dotnet publish linux-x64`＋僅打包必要 `data/` 與 `newgame_*.json`＋`tar.xz` 9.5 MB 分段＋產出 SHA-256 清單）。預估 **0.5 天**（併入 T11）。 |

---

## 4. 對策略的意見

### 4.1 對任務書第 2 節五點策略的逐點回應

1. **R0 只盤點不施工**：**完全同意**。這輪盤點已經挖出三個關鍵現場事實——`core-audit` 的 `dd96b814` 已內建無亂數預檢的 `LiveEventState`＋`FairnessSmoke`（省去重複造輪子）、`authuser=2` 卡在服務條款同意框、以及 Colab 主力是 Python 3.13.18 且可直裝 `sb3-contrib==2.9.2`——都直接改變了後續施工細節。
2. **不等 Dot A，釘住 `dd96b814` 先做解耦部分**：**同意，但建議把可先做的範圍稍微擴大到 T01～T13 的「骨架與介面驗收」**，只把「正式凍結基準數據（T10 正式版）、大規模 3,000 局訓練（T15 正式版）與對外 `exec-v1` 交付（T14 正式版）」押在 Core 定版（或確認伍丁線不再動 Core）之後。理由：伍丁本身已在 `core-audit` 通過七角驗收（E114 通關帶 verified），剩下麗璐／華梅／杏太郎的 Core 修正多屬特定劇本與少數共用邊界，不會推翻我們的執行器架構；提早把 T05～T13 在 `dd96b814` 上跑成全綠，等 Core 定版只需花半天 rebase＋重跑 8 閘門即可立刻開練，總時程最短。
3. **程式放哪（不動 Core、只推 `UW4_PPO`）**：**完全同意**，具體專案結構方案見下方 4.3。
4. **重活上 Colab，本機只做單局除錯與小測**：**完全同意**。本機 300 天實跑僅 5 秒，適合單元測與單局 debug；但完整 32 種子消融與數千局訓練必須交給 Colab 8 vCPU／50 GB RAM（且主力帳已實測穩定）。
5. **第一個目標鎖定 Milestone 1（伍丁）**：**完全同意**。伍丁在 `core-audit` 已驗證通關、開局經濟相對寬裕，最能快速驗證整個 RL 管線（BC → JSRL → MaskablePPO）與 Godot 錄影鏈。

### 4.2 Core 未定版前：哪些 T 任務先做、哪些等？

| 分類 | 任務編號 | 理由與處理方式 |
|---|---|---|
| **立刻可做（與 Core 細節高度解耦）** | **T01（暫定基準）**、**T02（FastMode）**、**T03（雜湊 v2＋跨平台）**、**T04（裁判＋亂數隔離＋禁呼掃描）**、**T05（StepMacro 交棒）**、**T11（JSONL 常駐子程序＋Colab 打包與續跑）** | 這些屬於基礎設施、協定、防作弊閘門與雲端管線，幾乎只依賴 `GameSession`／`World` 公開介面，與個別主角修 Bug 無關。 |
| **可先在 `dd96b814` 實作並跑冒煙（Core 定版後重驗即可）** | **T06～T08（三大原子執行器）**、**T09（52 槽＋250 維觀測）**、**T12（8 道驗收框架）**、**T13（`tape-to-video` Godot 錄影冒煙）** | 伍丁已於 `core-audit` 通過驗收，這批功能在 `dd96b814` 上即可開發、跑通全部單元測與 1 條老師帶實拍結局；Core 定版後只需切換 `D:\UW4_PPO_core` 版本號重跑自動化驗證（若有反射欄位改名再微調，預估 ≤ 0.5 天）。 |
| **可先做小規模冒煙，但「正式凍結數據與大規模算力」等 Core 定版（或主人拍板以 `dd96b814` 跑伍丁首輪）** | **T10（Bot-p46 32 種子正式消融）**、**T14（`exec-v1` 正式交付＋256 局示範與 BC）**、**T15（3,000 局雙起跑 PPO）** | Core 一旦變動，所有種子的 RNG 軌跡與示範動作帶都會位移，在 Core 仍在變動時把 256 局示範＋3,000 局 PPO 全跑完會有重跑風險。不過若 Dot A 預估還需要超過 1 週才定版，可在 T13 綠燈後先跑 **1 組小規模 64 局 BC＋短程 JSRL 冒煙**驗證訓練迴圈能收斂，不燒完整預算。 |

### 4.3 程式放哪的具體方案

**核心原則**：`D:\UW4_PPO_core`（`uw4-game` 的 `origin/core-audit`）維持**唯讀、不改任何一行**；所有我們新寫或修改的 C# 執行器、RL 環境、Python 訓練與 Colab 腳本，**全部放在 `D:\UW4_PPO` 並只推這個倉庫**。

```text
D:\UW4_PPO_core\                  # 唯讀 git worktree（origin/core-audit 釘版，目前 dd96b814）
                                  # Core 定版後改切至正式 tag（或轉為 git submodule）

D:\UW4_PPO\                       # 唯一可寫、可 commit／push 的倉庫（branch: main / feat/*）
├── CORE_PIN.json                 # 記錄鎖定的 uw4-game commit SHA 與 data/saves SHA-256
├── csharp\
│   ├── Uw4.Rl.sln
│   ├── Uw4.Rl.Bot\               # 從 dd96b814 的 src/Uw4.Bot 拷貝起家並升級：
│   │                             #   FastMode、雜湊 v2、裁判、原子執行器、Discrete(52)、JSONL server、tape-to-video
│   │                             #   ProjectReference 指向 $(Uw4CoreRoot)\src\Uw4.Core\Uw4.Core.csproj
│   │                             #   與 $(Uw4CoreRoot)\generated\Uw4.Data\Uw4.Data.csproj（預設 ..\..\UW4_PPO_core）
│   └── Uw4.Rl.Tests\             # 8 道閘門、禁呼靜態掃描、100x8 亂數擾動、原子執行器單元測
├── python\
│   ├── uw4_rl\                   # Gymnasium env（JSONL IPC）、觀測正規化、BC、JSRL、MaskablePPO、決策日誌
│   ├── tests\                    # Python 端協定／遮罩／續跑單元測
│   └── requirements.lock         # 對齊 Colab Python 3.13.18 鎖定版號
├── scripts\                      # build_colab_pkg.py（publish+tar.xz分段）、run_gates.ps1、health/ablation 統計
└── colab\                        # 冒煙、7 環境訓練＋Drive 原子續跑、32 種子評估筆記本
```

**此方案的優勢**：
1. 絕對符合紅線：不改 `Uw4.Core`、不在 `D:\UW4_GAME` 開分支、不碰 `core-audit` 或 Dot 分支、所有變更 100% 在 `D:\UW4_PPO` 版控與推送。
2. 已經實證可行：`Uw4.Bot.csproj` 只引用 `Uw4.Core` 與 `Uw4.Data` 兩個專案，跨資料夾 `ProjectReference` 零耦合；`dotnet publish -r linux-x64 --self-contained true` 會直接把相依的 Core DLL 編進單一發布目錄，上 Colab 完全不用搬整個倉庫。
3. 交付 `exec-v1` 給 Dot B 時，只要在 `UW4_PPO` 打 tag `exec-v1` 並附上 `CORE_PIN.json` 與契約文件即可，完全零干擾。

---

## 5. 調整後的施工計畫（T01～T15 新分工重排）

依新授權：**Neon（我）為主導大腦＋主力實作＋Colab 操作**；**Opus（API，約剩 US$26）** 用於獨立封裝、演算法密集型子模組分擔（嚴控 3～4 次精準派工，絕不讓它做發散式大海撈針以防爆預算落回 Max）；**GPT 6.2 Sol（Codex，`chen` 帳週剩 85%）** 嚴格只做關鍵閘門的 **read-only 審查與找漏洞**，不寫程式。

| 新順序 | 原編號 | 任務名稱 | 執行場所 | 主做 | 協作／審查 | 預估工時 | 與 Core 定版關係 |
|---:|---|---|---|---|---|---:|---|
| 1 | **T01** | 建立 `UW4_PPO` 專案骨架、釘住 `dd96b814`、`CORE_PIN.json` 與本地 Python venv | 本機 | Neon | — | 0.5 天 | 先釘暫定版；定版後重釘 |
| 2 | **T02** | `FastMode` 開關（關 `InvariantOracle` 序列化與每步字串記帳）＋同帶 0 分歧與耗時實測 | 本機 | Neon | — | 0.5 天 | 完全解耦 |
| 3 | **T03** | 防偽雜湊 v2（補齊船艙／貨／市佔／勢力／七證／事件）＋ Win↔Linux 8 局互播 | 本機＋Colab | Neon | — | 0.5 天 | 完全解耦 |
| 4 | **T04** | 強化防作弊閘門：裁判（七證＋`EndingRequested`＋E114/E168 `End` cue＋單世代）、100×8 局中亂數擾動、靜態＋執行期 7 處禁呼掃描與反證注入（承接 `dd96b814` 既有 `LiveEventState`/`FairnessSmoke`） | 本機 | Neon | **GPT 審查 #1**（防作弊與漏洞） | 1.0 天 | 完全解耦 |
| 5 | **T05** | `BasePlayer` 拆解 `StepMacro` 暫停交棒、`decision_id` 與私有狀態可重建驗證 | 本機 | Neon | — | 1.0 天 | 高度解耦 |
| 6 | **T11a** | **提前打通** JSONL 常駐子程序骨架 ＋ `build_colab_pkg.py` ＋ Colab 6/7/8 環境吞吐壓測 ＋ Drive 10 分鐘原子續跑（先用簡化 dummy policy 測通雲端管線） | 本機＋Colab | Neon | — | 1.0 天 | 完全解耦（提前拆雷） |
| 7 | **T06** | 原子執行器 A：甲板切頁／登錄／互換／純計算最優配艙（修 17/19 房型錯誤）＋海員一覽全 6 職位換裝 | 本機 | **Opus (API #1)** 或 Neon | Neon 實測驗收 | 1.0 天 | 伍丁可先做 |
| 8 | **T07** | 原子執行器 B：去 60/80 萬門檻、中大船改 4–5 貨艙（含伍丁 3 號船擴艙實測）、加帆、買船與冪等扣款 | 本機 | Neon | — | 0.5 天 | 伍丁可先做 |
| 9 | **T08** | 原子執行器 C：跑商三檔、投資、攻港開城、獵艦、遺跡探索、威壓（純名義勝率）、停戰、地方艦隊＋`KeepInFleet` 保護 | 本機 | **Opus (API #2)** | Neon 實測驗收 | 1.0 天 | 伍丁可先做 |
| 10 | **T09** | 組裝 `Discrete(52)` 宏執行器＋~250 維唯讀觀測＋零日防刷＋全空遮罩報 P0＋老師動作覆蓋率 ≥ 95% | 本機 | Neon | **GPT 審查 #2**（契約、遮罩與觀測合規） | 1.0 天 | 伍丁可先做 |
| 11 | **T11b** | 將正式 `Discrete(52)` 環境接上 Colab 7 環境與 Python Gymnasium 管線，重跑壓測與斷線續跑 | Colab（`authuser=1`） | Neon | — | 0.5 天 | 伍丁可先做 |
| 12 | **T12** | 一鍵跑完開訓前 **8 道環境驗收閘門**（含合法隨機 32～64 局、紅隊邊界測、100×8 擾動、禁呼掃描） | 本機＋Colab | Neon | **GPT 審查 #3**（8 閘門驗收報告覆核） | 0.5 天 | Core 定版後必重跑一次 |
| 13 | **T13** | 實作 `tape-to-video`，用 T12 產出的合規伍丁老師帶在本機 Godot 實拍完官方結局名單 `eva/15` | 本機（`D:\Godot`） | Neon | — | 0.5～1.0 天 | 伍丁可先做 |
| 14 | **T10** | 跑 `Bot-p46`（新執行器＋舊規則）32 固定驗證種子消融，量出修底層省的天數並凍結基準 | Colab（`authuser=1`） | Neon | — | 0.5 天 | 建議等 Core 定版（可先跑預演版） |
| 15 | **T14** | 產出 `exec-v1` tag 交接包 ＋ 在 Colab 蒐集 256 局多變體示範並訓練天數加權 Masked BC | Colab（`authuser=1`＋視需 `2`） | Neon（PyTorch 訓練腳本可由 **Opus API #3** 分擔） | — | 1.0 天 | 等 Core 定版後產正式示範 |
| 16 | **T15** | 里程碑 1 衝刺：伍丁 JSRL 短課程（S2，~400 局）→ 完整局 MaskablePPO 雙起跑（S3，3,000 局）＋純 RL 開局小消融＋學習曲線與決策日誌 | Colab（`authuser=1`＋`2`） | Neon | **GPT 審查 #4**（訓練數據、收斂與停損判讀） | 2～4 天（視 `FastMode` 實測吞吐） | 等 Core 定版後正式開訓 |

### Opus（API）與 GPT（Codex）呼叫時機與預估花費

| 工具 | 呼叫時機 | 預估次數與花費／額度 | 管控原則 |
|---|---|---|---|
| **Opus（`tools/opus.ps1 -ApiOnly`）** | ① T06（甲板切頁／互換／海員一覽換裝模組）<br>② T08（攻港／遺跡／外交／地方艦隊原子執行器）<br>③ T14/T15（Python Masked BC ＋ JSRL ＋ MaskablePPO 續跑訓練腳本） | 3 次精準單模組派工，每次限明確介面與單測，預估 **US$4～7／次**，總計 **US$12～21**（控制在 US$26 API 餘額內，留緩衝絕不回退吃 Max）。 | 呼叫一律加 `-ApiOnly`（防止 API 用完靜默退回消耗主人剩 10% 的 Max）；每次派工前由我先定好檔案介面與測試規格，避免 Opus 反覆掃全倉燒 token。 |
| **GPT 6.2 Sol（`codex exec -s read-only`）** | ① T04 防作弊／禁呼掃描審查<br>② T09 動作空間與觀測合規審查<br>③ T12 8 道閘門驗收總審<br>④ T15 首輪訓練結果與停損審查 | 4 次唯讀審查，使用 `chen` 帳號（目前週僅用 15%，12/14 重置），**US$0 現金花費**，預估總計消耗 `chen` 週額度約 25～35%。 | 嚴格只用 `-s read-only` 做審查與找錯，絕不讓它寫程式；只餵精簡 diff 與關鍵報表以省額度。 |

---

## 6. 風險（定案第 11 題之外，本輪盤點新發現）

1. **`LiveEventState` 透過反射讀 `Uw4.Core` 私有欄位，在 `core-audit` 持續修改期可能脆斷**：
   - 實查 `dd96b814` 發現 `LiveEventState` 反射讀取 `GameSession._flowContext`、`EventEngine._states` 等 10 多個 `internal/private` 欄位。如果 Dot A 在 `core-audit` 重構內部欄位名稱，我們的編譯會過但執行期拋 `MissingFieldException`。
   - **對策**：把所有反射存取集中封裝在單一橋接類並加上啟動自檢測試，每次更新 `D:\UW4_PPO_core` 第一步就跑自檢。
2. **本機 Python（3.14.7）與 Colab Python（3.13.18）版本落差**：
   - Colab 主力實測為 Python 3.13.18，`sb3-contrib==2.9.2` 與 `torch 2.14.1+cpu` 已有現成 wheel 可秒裝；但本機是較新的 Python 3.14.7 且目前未裝任何 RL 套件，若 PyTorch／Gymnasium 尚未提供 Windows py314 wheel，本機直接 `pip install` 會編譯失敗。
   - **對策**：本機開發虛擬環境改用 Python 3.13（對齊 Colab），避免版本飄移。
3. **Colab 瀏覽器無人值守續跑的兩道人工門檻（Drive OAuth 與 `authuser=2` 條款）**：
   - `drive.mount` 首次掛載會跳 Google 授權彈窗，AI 按規矩不能代點；若續跑設計強綁 Drive 卻沒提前完成一次授權，會在 T11 卡關。此外 `authuser=2` 目前也卡在《Colab 服務條款》。
   - **對策**：趁 T11 之前請主人一次性完成 `authuser=1` 的 Drive 授權與 `authuser=2` 的條款同意；同時筆記本內加上「無 Drive 時自動降級存本地 `/content/ckpt`＋提示」的保護。
4. **`opus.ps1` 預設在 API 用完後會自動退回 Max 帳號**：
   - 實查 `tools/opus.ps1` 第 65～71 行：當 `prefer_api` 存在且 API 回 `credit balance is too low` 時，腳本會**自動改走 Max 訂閱**！但主人明定不要動到剩 10% 的 Claude Max 額度。
   - **對策**：往後呼叫 Opus 一律明確加上 **`-ApiOnly`** 參數，寧可因餘額不足回報停手，也絕不誤吃 Max。
5. **在 `core-audit` 未定版前若過早跑大規模示範與訓練，會白燒算力**：
   - Core 改動會導致相同種子軌跡完全位移，舊動作帶無法重播、示範資料作廢。
   - **對策**：如第 4.2 節切分，未定版前只跑小規模冒煙（≤ 64 局）驗證管線與收斂性；完整的 256 局 BC＋3,000 局雙起跑 PPO 鎖在 Core 定版（或確認伍丁線不再變動）後再啟動。
6. **Chrome 遠端偵錯開關與暫用筆記本累積**：
   - 若重開機或 Chrome 更新，遠端偵錯設定可能關閉導致 MCP 斷連；另每次用 `#create=true` 開新筆記本會在主力 Drive 留一份 `UntitledN.ipynb`（本輪探針已在 `authuser=1` Drive 留下 1 份 `Untitled1.ipynb`）。
   - **對策**：T11 起改用**固定的一兩份命名筆記本**（例如 `UW4_PPO_Train.ipynb`、`UW4_PPO_Eval.ipynb`）重複開啟，不再每次新建檔案。

---

## 7. 要問主人的問題

> 技術架構、專案切法、工具調度與本機環境補齊全部由我自行決定，不打擾主人。以下只列**需要主人動手點同意**或**影響正式比賽口徑拍板**的項目；**全都不擋 R1（T01～T09）立即開工**。

### A. 需要主人動手（兩件事，任一時機點完即可）

1. **【要用第二支 Colab Pro 前】同意 `authuser=2`（陳品嘉）的《Colab 服務條款》**：
   - **做法**：在 AI 專用的 Chrome 開啟 `https://colab.research.google.com/notebooks/pro.ipynb?authuser=2` → 在彈出的條款視窗點**「同意」** → 順手點選單「執行階段 → 變更執行階段類型」確認有「大量 RAM」開關即可關分頁。
   - **建議**：若只想先靠主力 `authuser=1` 單帳跑（已實測 8 vCPU／50 GB 通過），這項可以延後；若希望 T14／T15 雙主力並行加速，建議近期先按一次。
2. **【T11 上雲端續跑前】授權 `authuser=1`（躺平）Colab 掛載 Google Drive**：
   - **做法**：屆時我會在主力帳號開好正式訓練筆記本並執行 `drive.mount('/content/drive')`，請主人在 Chrome 彈出的 Google 授權視窗點一次允許，並同意我們在 Drive 建立 `/MyDrive/UW4_PPO/` 放斷線續跑存檔。
   - **建議**：**同意授權並開 `/MyDrive/UW4_PPO/`**（否則斷線無法自動續跑）。

### B. 需要主人快速勾選（定案報告第四節剩餘 4 題，不擋開工）

| 題號 | 問題 | 選項與建議 |
|---|---|---|
| **Q1**（原題 2） | 正式主榜是否允許「用獨立新骰子在副本上模擬試跑（前瞻搜尋）」？ | **A（建議）**：主榜禁用模擬試跑，只准確定公式＋名義機率；若 Dot 要跑前瞻搜尋另列開放副榜。<br>B：主榜允許獨立新骰子試跑。 |
| **Q2**（原題 3） | 原版遊戲規則允許、但像「鑽漏洞／反常套利」的打法算不算合法？ | **A（建議）**：完全走合法操作就計分，影片特別標示給觀眾看（介面異常除外）。<br>B：發現即由主人裁示雙方同步禁用。 |
| **Q3**（原題 4） | 最終正式盲測要跑 48 顆還是 64 顆未見種子？ | **A（建議）**：先採 **48 顆**，若 Colab 算力充裕再加開至 64 顆。<br>B：直接鎖定 64 顆。 |
| **Q4**（原題 5） | 主人是否願意抽空自己打 1 局伍丁錄影當影片「真人標尺」？ | **A（建議）**：視主人有空就錄 1 局（完全不擋開工），對外不宣稱「打敗 95% 真人」。<br>B：不錄真人局，純比五組 AI／演算法數據。 |

STATUS: DONE
