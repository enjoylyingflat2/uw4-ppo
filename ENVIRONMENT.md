# 環境、帳號與工具（2026-12-09 整理）

## 0. 誰當大腦、額度怎麼用（主人 12/09 定）

- **Neon（agy，`gemini-4-neon-high`）當大腦，有全部權限**，自己規劃、自己做。
- **設計已經定案**（`docs/design/定案報告.md`），**不用再開三方討論**，直接照定案往下做。
- 要不要叫幫手、叫誰，由 Neon 自己決定：
  - **Opus（走 API）**：分擔實作。用 `tools/opus.ps1`，**先把 API 額度用完**。
  - **GPT 6.2 Sol（codex）**：只做最後的 code review、方案找錯，不寫程式。
  - 能自己做的，盡量自己做。
- **不要用到 Claude 主帳號（Max）的額度**：主人平常都用它，現在只剩約 10%。Claude 桌面對話只當總機。
- 要登入 Colab、Google 或任何帳號，**先告訴主人**，由主人登入或處理。
- **Claude 總機的工作**（主人 12/09 定）：盯 Neon 有沒有卡住、有沒有繼續做；把訓練結果整理給主人看，判斷有沒有練歪、要不要補資料或追問 Neon。不替 Neon 做重活。

## 1. 本機

- i3-12100（4 核 8 執行緒）、16 GB RAM、**沒有獨立顯卡**、Windows 10，沒有 WSL。
- Python：系統 3.14.7；miniconda 在 `C:\ProgramData\miniconda3`。RL 用 conda 環境 `uw4-ppo`（Python 3.13，對齊 Colab 的 3.13.18）。不要動既有的 `uw4-re` 環境。
- 沒有 `gh` 指令；git 推送用 Git Credential Manager，已能推 `enjoylyingflat2` 的倉庫。
- 本機只做單局除錯、重播查證、小型測試。多種子比較、訓練一律上 Colab。

## 2. Antigravity（agy）：三支帳號輪替

- 指令：`agy`（1.5.26）。帳號用 `aisw`（`D:\aisw\aisw.exe`）管理，**agy 三支（acc1～3）和 Codex 兩支（chen、enjoy）都由它切換**；`aisw list` 可以看全部。
- **切帳號**：`D:\aisw\aisw.exe use antigravity acc3 --quiet --non-interactive`，或雙擊 `D:\aisw\換帳號.bat`。
  - 切換是**全機共用**的：同一時間只有一支是「目前帳號」。
  - 已經在跑的 agy 會沿用啟動時的帳號，**有 agy 正在工作時不要切**。
  - `switch.ps1` 裡重開 T3 Code、Paseo 的那段已經沒用了，主人已經刪掉這兩個程式。
- **查額度**（每支都要先切過去再查）：
  ```powershell
  $o = agy -p '/usage' --output-format json | Out-String | ConvertFrom-Json
  $o.command.data.groups[0].buckets   # id: gemini-weekly（週）／另一個是 5 小時；remaining_fraction 是剩餘比例
  ```
- **12/09 早上的額度**：

  | 帳號 | 週額度剩 | 週重置 |
  |---|---:|---|
  | acc1 | 90% | 12/13 23:10 |
  | acc2 | 60% | 12/13 15:26 |
  | acc3 | 94%（12/09 13:00 查） | 12/14 17:34 |

  目前全機帳號停在 **acc3**。
- **啟動方式**（Windows 不支援 `--mode auto`）：
  ```powershell
  agy -p <任務> --model gemini-4-neon-high --dangerously-skip-permissions --output-format json --print-timeout 0 --add-dir <其他資料夾>
  ```
  - 一律用 `gemini-4-neon-high`，不要 xhigh。
  - 接續上一輪：`agy -r <conversation id>`（id 在輸出的 json 裡）。
  - 任務最後一行約定 `STATUS: DONE|CONTINUE|NEED_OWNER`。
- **（12/09 下午改）agy 改連 AI 專用 Chrome，不再跳「允許遠端偵錯」視窗**：
  - 專用 Chrome：設定檔 `D:\ChromeAI`，偵錯埠 **9333**（主人原本的 Chrome 佔 9222，不要動）。捷徑「Chrome AI (Neon)」放在桌面和「啟動」資料夾，**開機登入 Windows 後自動開**。
  - agy 設定：`agy mcp add chrome -- npx -y chrome-devtools-mcp@latest --browserUrl=http://127.0.0.1:9333`。
  - 三個 Google 帳號在這個設定檔裡由主人登入一次；關機重開**不用再登入**（除非 Google 自己要求重新驗證）。
  - 連不上時：先看這個 Chrome 有沒有開（`http://127.0.0.1:9333/json/version`），沒開就點桌面捷徑。
  - 下面舊的 `--autoConnect` 說明留作紀錄，已不用。
- **agy 操作瀏覽器（12/09 實測成功）**：
  - agy 命令列版**沒有內建的瀏覽器工具**（已向 agy 確認；內建的 `search_web` 只能拿搜尋摘要）。**操作網頁只能靠 MCP 伺服器 `chrome`（chrome-devtools-mcp）**，有 33 個工具：`new_page`、`navigate_page`、`click`、`fill`、`upload_file`、`take_snapshot` 等。
  - 設定是 `agy mcp add chrome -- npx -y chrome-devtools-mcp@latest --autoConnect`：**直接連主人平常那個已登入三個 Google 帳號的 Chrome**，不用另開設定檔，也不用重新登入。
  - 前提：主人的 Chrome（158 版）已在 `chrome://inspect/#remote-debugging` 打開遠端偵錯。如果哪天連不上，先請主人確認這個開關還開著、Chrome 有在執行。
  - 主人平常用火狐，這個 Chrome 是專門給 AI 用的。**不要關掉主人已開的分頁**，自己開新分頁做事。
  - 實測：連上後開 Colab，顯示已登入 Google，花 41 秒。
  - 三支 Colab 用網址的 `authuser=0/1/2` 切換，一支 agy 可以輪流操作。也可以用 Colab 的檔案面板上傳打包好的分段檔（`upload_file`）。
- 用 agy 的好處：吃 Gemini 額度，不吃 Claude 額度。重的研究、整理、審查盡量交給它。

## 3. Codex（GPT）：兩支帳號

- 只做分析、審查、定方向，**不寫程式**。
- **（主人 12/09 晚）當顧問可以多用**：計畫、策略、報告交給主人之前，Neon 可以先跟 GPT 討論或請它抓問題。不寫程式就不太耗額度。
- 指令：`codex exec --skip-git-repo-check -s read-only "<任務>"`。預設模型 `gpt-6.2-sol`、effort high（`~/.codex/config.toml`）。
- 帳號輪替：
  - `python D:\aisw\codex_rotate.py`：看各帳號額度，不花額度。
  - `python D:\aisw\codex_rotate.py --ensure`：額度不夠就自動換下一支。
  - 也可以用 `D:\aisw\切換Codex帳號.bat`、`D:\aisw\查Codex帳號.bat`。
- 12/08 的紀錄：
  - `chen`：每週已用 15%，12/14 重置；
  - `enjoy`：每週已用 98%，12/10 重置。

## 4. Claude（Opus）幫手與 API 備援

- 幫手：`claude -p "<任務>" --model claude-opus-5-5 --effort high --dangerously-skip-permissions`。
- **包裝腳本：`powershell -NoProfile -File D:\UW4_PPO\tools\opus.ps1 "<任務>"`**（從 `D:\UW4_GAME\artifacts\neon\` 複製過來的同一支）。
  - 旁邊有 `tools\prefer_api` 這個檔，所以**先走 API**，API 回「credit balance is too low」才改走 Max。
  - 主人要求先把 API 額度用完，**不要刪 `prefer_api`**。
  - `-Check` 可以看兩邊的登入狀態，`-ApiOnly` 只走 API。
- **額度順序（主人 12/09 定）**：這週 Max 消耗太快，**12/11（週五）前一律加 `-ApiOnly`**；之後恢復預設（先 API、沒錢再 Max）。API 和 Max 都不能用時，Neon 自己做（吃 agy 額度）；agy 額度低就用 `aisw` 切到剩最多的帳號。
- **API 金鑰在使用者層環境變數 `NEON_OPUS_API_KEY`，不要印出來。** 12/09 主人看到約剩 **US$26**。
- 坑：桌面 App 會把 `CLAUDE*`、`ANTHROPIC*` 變數傳給所有子程序，API 請求會被記到 Max 組織、回「Credit balance is too low」。走 API 要先清光這些變數，再用獨立的 `CLAUDE_CONFIG_DIR`。`opus.ps1` 已經處理好。
- 費用參考：Neon 一輪大型審查曾花約 60 美元 API，大量呼叫前先估。

## 5. Colab：三支 Pro 帳號

- 主人已在 Chrome 登入三個 Google 帳號。網址用 `authuser=N` 切換：
  - `authuser=1`「躺平」：**正牌 Colab Pro**，可選「CPU＋大量 RAM」（實測 8 vCPU、50 GB）。**跑局主力。**
  - `authuser=0`「平2」：Pixel 附贈的 Pro。之前看到只有 2 vCPU、12 GB；Pixel 版只是搶不到好 GPU。
  - 第三支：主人說也是正牌 Pro，authuser 編號**還沒確認**。
- **主人 12/09 補充**：我們不用 GPU，所以三支都**直接選最多 CPU、最多 RAM**；額度用不完，**三支可以同時跑**。每支開自己的視窗或分頁，在右上角（或用 `authuser=N`）切到該帳號。每支實際拿到幾核、多少 RAM，以實測為準。
- 模擬器只吃 CPU，GPU 幫不上跑局。PPO 的神經網路很小，CPU 也能訓練。
- **Colab CLI**（`google-colab-cli`）不支援 Windows，所以用瀏覽器操作。
- **上傳打包**：
  - 在本機打包成 linux-x64 自含執行檔（不用另裝 .NET），連同 data、saves 一起上傳。
  - 要用 Python 的 zipfile 壓縮：Windows 內建壓縮會寫入反斜線路徑。
  - Chrome 上傳工具一次最多約 10 MB，所以切成 tar.xz 分段，在 Colab 用 `cat part0* | tar xJ` 解開。
  - 舊包和腳本在 `D:\UW4_GAME\artifacts\colab_pkg\`，是 Phase 4.4 的舊 Core，**Core 定版後要重打**。
- Colab 抓不了私人 GitHub 倉庫（需要 token，Claude 不能代輸），所以用上傳的。

## 6. 主程式（Core）怎麼取得

- **一律用 `core-audit` 的最新版**（主人 12/09 定）：Dot A 一直在修，最新版修好的東西多，主程式就以它為準。不要長期釘在舊 commit；每次開工、打 Colab 包、跑正式比較前先 `fetch`，換到最新版再重跑相關驗收。報告和動作帶要記下用的是哪個 commit。
- 倉庫 `enjoylyingflat2/uw4-game`，Dot A 在 `core-audit` 分支修，**還沒定版**。七角驗收 4/7（伍丁、拉斐爾、蒂雅、赫德拉姆已通關；麗璐、華梅、杏太郎還在跑）。
- 本機 `D:\UW4_GAME`：master 是乾淨的舊版。要拿最新 Core：
  ```powershell
  git -C D:\UW4_GAME fetch origin
  git -C D:\UW4_GAME worktree add D:\UW4_PPO_core origin/core-audit
  ```
  或直接讀 `git show origin/core-audit:<路徑>`。
- 跑 Bot、重播、測試（在 uw4-game 的 checkout 裡）：
  ```
  dotnet run --project src/Uw4.Bot -c Release -- quest --heroes 3 --max-days 300 --seed 101 --max-steps 30000 --minutes 3 --out <out.md> --logdir <dir> --record <tape.json>
  dotnet run --project src/Uw4.Bot -c Release -- tape-replay <tape.json>
  dotnet test src/Uw4.Core.Tests/Uw4.Core.Tests.csproj -c Release
  ```
- 精簡版原始碼 ZIP（不含圖檔音效，已確認能編譯）：`D:\UW4_GAME\artifacts\dot_upload\`，是 12/09 `5428524b` 的快照。

## 7. 強化學習的現況

- 設計定案：`docs/design/定案報告.md`（Neon、GPT、Opus 三方兩輪討論後定案）。
  - 模仿（Masked BC，256 局示範）→ 交棒課程（JSRL）→ MaskablePPO（Gymnasium＋Stable-Baselines3／sb3-contrib 2.9.2）。
  - AI 在大決策點選巨集動作，每局約 150～400 次決策。
  - 先打通伍丁（主角 5），首輪目標中位數 ≤ 3,650 天。
- **12/07 以前的半成品（拆開 `BasePlayer` 的 `StepMacro`、Phase 4.5～4.7 的 Bot 修改）已經刪了**，要從定案報告重新開始做。
- 示範（老師）可以先用現有 Bot。Dot B 的新手寫 Bot 做好後，再換成更強的老師。
