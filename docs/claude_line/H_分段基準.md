# H. 分段基準：階段快照、接續、分段跑分（分支 `claude-seg`）

## 為什麼要做

Bot 是混沌系統：前面任何一點小改動，後面海戰的時間點就整個改變，單局差 ±1,000 天。今天早上四個新打法單種子看起來有效，32 種子後都是持平或變差（見 E_Colab結果.md）。

分段基準的做法：先用同一版程式跑一批種子，在每個階段開始時存快照；之後要評估某一階段的改動（例如 P8 新大陸，`WoodinSpeedrunRunner.Gate4.cs`），就從**同一批階段起點**接著跑。上游的混沌被拿掉了，每局也比較短。

**只用在開發測試。** 最後展示的那一局照舊從頭一口氣跑完，不存讀檔。快照裡的 World 帶著 Core 存檔本來就有的 `RngState`，接續時原樣還原（等於讀檔），Bot 不讀它、不拿它預測任何事，也沒有回滾或重擲。

## 1. 存快照：`UW4SR_DUMP_PHASES=<資料夾>`

```bash
UW4SR_DUMP_PHASES=snaps UW4SR_KNIFE=1 ... \
  Uw4.Rl.Bot woodin-speedrun --root <遊戲根目錄> --gate 4 --seed 11 --max-days 8000 --max-steps 400000 --minutes 12
```

- 第一次進入每個階段（P1～P9）時寫一個檔：`snaps/s<種子>_p<階段>.json`（每個約 1.1 MB）。
- 存檔時間點：靠港、`UpdatePhase()` 剛把階段往上推之後，還沒排這個港的指令之前。
- 同一次靠港連升兩階（例如 P7→P8→P9）時，兩個檔內容一樣（裡面的 `phase` 是升完後的階段）。P3→P2 這種倒退後再進入的情況不會重寫。
- 檔案內容：
  - `world`：`WorldRequests.ToJson`（和 Core 存檔同格式，含委託表、WorldExtras、`RngState`）
  - `events`：`GameSession.ExportEventProgress()`（劇情進度）
  - `played`：已播事件清單（Bot 的 `Played(n)` 會讀；讀檔時 Core 會清掉，所以另外存）
  - `dialog`、`dialog_seq`：還沒按掉的對話（靠港訊息會留在佇列，之後每句要一步 `AdvanceDialog`）
  - `view`：Core 的畫面旗標（`FlowViewState` 的 bool／int 屬性；例如 `PlazaIntroShown`：廣場說明一局只出現一次，會多一步）
  - `bot`：Bot 各物件的所有一般欄位（runner、BotSession 計數與時鐘、UiDriver、SeaNavigator、TradePlanner 含它的 `Random` 內部狀態、CombatIntent、NavalBattleController、SpeedrunPortExecutor），用反射整批存
- 有開這個變數，原本那局的結果不變（s11 一樣 4,474 天、步數 123,962、日誌逐行相同）。

## 2. 接續：`--resume <快照>`

```bash
UW4SR_KNIFE=1 UW4SR_P8_FAST=1 ... \
  Uw4.Rl.Bot woodin-speedrun --root <遊戲根目錄> --gate 4 --resume snaps/s11_p8.json \
  --max-days 8000 --max-steps 400000 --minutes 12 [--until-phase 8] [--log-out r8.log]
```

- 種子從快照讀，不用給 `--seed`。
- 環境變數（`UW4SR_*`）照接續時的設定，只影響快照之後；快照之前的部分已經固定在檔案裡。
- `--until-phase N`：一進入比 N 大的階段就停（只量 P8 就用 `--until-phase 8`，P9 的雜訊不算進來）。
  「進入階段」的天數一律算「該階段第一次靠港」（和存快照同一點）。例如 s11 在海上 d4013 拿到 #198，d4016 靠港才算進 P9。
- 輸出的 `SPEEDRUN_JSON` 多了 `PhaseDays`：每個階段第一次進入的天數（-1＝沒進入）。

做法：用快照的 World 開新的 `GameSession`（`StartGame`，`resumeFromSave: true`、先不開事件），再用反射呼叫 Core 的 `EventEngine.Restore`（和讀檔同一個函式，但不跑讀檔的亂數前導，因為那會改 `RngState`），補回已播事件、對話佇列、畫面旗標，最後把 Bot 各物件的欄位寫回去。第一個港直接從「排指令」開始（存檔前已經做過靠港計數和 `UpdatePhase`）。

## 3. 分段跑分：`tools/claude_line/seg_bench.py`（Colab／Linux）

```bash
python tools/claude_line/seg_bench.py --bot /content/uw4/bot --root /content/uw4 \
  --snaps /content/snaps --phase 8 --out /content/drive/MyDrive/seg/p8_fast.jsonl \
  --env UW4SR_KNIFE=1 UW4SR_P8_FAST=1 --until-phase 8 [--workers 8]
```

- 把 `--snaps` 裡所有 `s*_p8.json` 平行跑完，每個種子寫一行 jsonl：
  `seed, phase, start（階段開始天）, end（下一階段開始天，沒到是 -1）, final（最後天數）, ok（通關）, fail, stop, env, sec`
- `--out` 裡已有的種子會跳過，Colab 斷線後同一行指令再跑一次就好。
- 比較兩個版本：同一批快照、各跑一次，按種子配對比 `end - start`。

建議流程：用目前的基準版（例如 knife）跑 32 或更多種子並開 `UW4SR_DUMP_PHASES`，把快照資料夾放到 Drive；之後每個 P8 改動都只跑 `--phase 8 --until-phase 8`。

## 4. s11 完全一致檢查（本機）

設定 `UW4SR_KITE=none UW4SR_VILLAGE=0 UW4SR_WAF11=0 UW4SR_KNIFE=1`，`--gate 4 --max-days 8000 --max-steps 400000`。

| 跑法 | 天數 | 步數 | #198／#195 | 各階段開始天 |
|---|---:|---:|---|---|
| 一口氣跑完（有存快照） | 4,474 | 123,962 | d4013／d4415 | 0, 274, 302, 951, 1504, 1547, 2407, 2564, 3073, 4016 |
| 從 P1～P9 任一快照接續（9 次） | 4,474 | 123,962 | d4013／d4415 | 同上 |

九個快照接續的 `SPEEDRUN_JSON` 除了 `Sec`（牆鐘秒數）以外每個欄位都一樣；P8 接續後的日誌和原本那局 P8 之後的日誌逐行相同。從 P8 接續約 12 秒（整局約 27 秒）。

另一個種子：s6（`KNIFE=1 P8_FAST=1`，4,956 天、156,212 步）從 P4、P8 快照接續，也是除 `Sec` 外完全一樣。

除錯過程（第一版只差在步數，天數已經一樣）：

1. 只存 World＋劇情進度＋Bot 欄位：步數少 2。原因是靠港時 Core 留在對話佇列裡的訊息（「大約能夠航行 20 天」、「廣場上聚集了一群人」），新 session 沒有，之後少按兩次對話。→ 存 `dialog`。
2. P1～P7 接續步數多 1：Core 的 `PlazaIntroShown`（廣場說明一局只顯示一次）是 session 狀態、不在 World 裡，新 session 會再顯示一次。→ 存 `view`。

## 5. 限制

- 只在「進入階段的那個港」存快照，不能從任意時間點接續。
- 依賴 Core 和 .NET 的內部名稱（反射）：`GameSession.EventEngine`、`EventEngine.Restore`、`GameSession._ctx`／`_view`、`Conversation._nextSeq`、`System.Random` 的 `_impl._prng`。Core 改名時接續會直接丟例外（不會悄悄算錯）。
- 快照要用同一版 Core 讀（World JSON 格式）。Bot 程式改了也能讀：新加的欄位保留初始值，刪掉的欄位忽略；欄位改型別會丟例外。
- Core 裡其他沒存的 session 狀態（規則物件內部暫存等）目前只在 s11 的 9 個階段和 s6 的 P4、P8 驗證過完全一致；其他種子沒有逐一驗證。要確認某個種子，跑一次一口氣版和一次接續版比 `SPEEDRUN_JSON` 就好。
- 接續版的 `--log-out` 只有快照之後的日誌；日誌 4,000 行上限從 0 重新算（只影響日誌，不影響決策）。
- `Docks`、`Steps` 等計數照快照延續，`MaxSteps`／`MaxDays` 也照總數算。
