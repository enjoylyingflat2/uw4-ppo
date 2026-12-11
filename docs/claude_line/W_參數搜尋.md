# W. P8 規則參數搜尋（Optuna）

日期：2026-12-11　分支：`claude-opt`（從 `claude-p8f` 開）　Core：core-audit b0c033d
依據：`V_GPT顧問_總評.md`、`S_開源調查.md` §1、`U_P8_RL設計.md`「最簡單的替代方案」都建議先做 P8 規則的參數搜尋，再考慮 BC／PPO。

## 1. 做了什麼

- P8 規則裡 15 個寫死的數字改成環境變數 `UW4SR_P8P_<名稱>`（`csharp/Uw4.Rl.Bot/Player/SpeedrunFlags.cs`），**預設值就是原本的數字**，沒設環境變數時行為完全不變（第 4 節驗證過）。
- 另外兩個既有旗標 `UW4SR_SAVE_GOLD`、`UW4SR_SAVE_MAXDAYS`（存錢期）一起搜。
- `tools/claude_line/optuna_p8.py`：Colab 用的搜尋腳本（Optuna TPE，可選 CMA-ES）。
- 只用在開發的分段基準（快照接續）；策略本身不讀亂數、不讀種子、不存讀檔。正式展示那局照舊從標題一路跑，只是帶一組固定的環境變數。

## 2. 參數表

| 名稱（`UW4SR_P8P_…`） | 預設 | 搜尋範圍 | 用在哪裡（`csharp/Uw4.Rl.Bot/`） | 意思 |
|---|---:|---|---|---|
| `RICH_ON` | 1,000,000 | 300k–3M（每 50k） | `Speedrun/…P8Rich.cs:66` | 手上有這麼多錢就走有錢版（`P8Rich`） |
| `RICH_OFF` | 300,000 | 50k–1M（每 50k，不超過 `RICH_ON`） | `…P8Rich.cs:66` | 有錢版掉到這以下才退回一般 V2 |
| `RICH_RAPID` | 2 | 1–4 | `…P8Rich.cs:101`、`…Gate4.cs:995` | 有錢版幾艘連射艦就算能打；也是「不為重建繞去船廠」的門檻 |
| `REBUILD_SHIPS` | 4 | 3–5 | `…Gate4.cs:983`、`:995` | 船數少於這個就重建（買船）；有錢版要這麼多艘才繼續打 |
| `HEALTHY_HULL` | 0.80 | 0.50–0.95 | `…P8Rich.cs:101`、`…P8V2.cs:80` | 最低船體比例到這以上才去獵艦、攻港 |
| `GUARD_DIST` | 400 | 0–1000（每 50） | `…P8Rich.cs:121` | 敵艦隊離港口這麼近（px）就算「有人守」：排最後、本據地不擠 |
| `HUNT_RATIO` | 2.0 | 1.0–3.0 | `…P8Rich.cs:105`、`…P8V2.cs:142`、`…Gate4.cs:179` | 獵艦目標的戰力上限（敵／我）；風箏戰力上限＝這個＋0.2 |
| `FINISH_RATIO` | 3.0 | 2.0–4.5 | `…P8Rich.cs:190-191`、`…P8V2.cs:142` | 收尾獵艦（各港都到保留量）的戰力上限；風箏上限＝這個＋0.2 |
| `DECLARE_DIST` | 1800 | 800–3000（每 100） | `…P8Rich.cs:146` | 有錢版：找艦隊碰面宣戰的搜尋半徑（px） |
| `FINISH_DIST` | 2600 | 1200–4000（每 100） | `…P8Rich.cs:192` | 有錢版：收尾獵艦的搜尋半徑（px） |
| `DRY_HUNTS` | 2 | 1–5 | `…P8Rich.cs:104`、`…P8V2.cs:84` | 同一港出發連續幾次獵艦都沒打到，就換地方 |
| `ENGAGE` | 1.8 | 1.0–2.5 | `Player/NavalBattleController.cs:193,200,422` | P8／P9（純連射風箏）非風箏情況下迎戰要的戰力優勢；其他階段固定 1.8 |
| `RETREAT_HULL` | 0.4 | 0.2–0.6 | `Player/NavalBattleController.cs:226` | P8／P9 旗艦船體低於這個就撤退；其他階段固定 0.4 |
| `FB_MISSES` | 2 | 1–4 | `…P8Rich.cs:59` | 有界回退：同一目標連續幾次沒進展就禁用 |
| `FB_BAN` | 60 | 10–240（每 10） | `…P8Rich.cs:61` | 禁用幾天 |
| `UW4SR_SAVE_GOLD`（既有） | 0（或 `--base-env` 的值） | 0–3M（每 250k，0＝不存錢） | `Speedrun/…Save.cs:44` | 出發去新大陸前，北海存錢到這個金額 |
| `UW4SR_SAVE_MAXDAYS`（既有） | 900 | 100–900（每 50） | `…Save.cs:44` | 存錢最多幾天 |

沒放進去的：
- 攻港放棄 35 天、獵艦放棄 45 天（`Gate1B.cs:237,355`）：`Gate1B.cs` 是前段 Gate 共用的檔案，另一條線（`claude-rich2`）在改前段，這次不碰，避免衝突。之後要搜再加。
- 一般 V2（沒錢版）的獵艦半徑 1200／1800／2600（`P8V2.cs:149,170`）：沒錢版很少用到，先只開有錢版的。
- 為了控制維度，兩個風箏上限綁在獵艦戰力上限 +0.2（原本就是 2.0／2.2、3.0／3.2）。

## 3. 在 Colab 跑

需要：Linux 版 Bot（和 `cl_colab.py` 用的同一個建置目錄）、遊戲根目錄 `/content/uw4`、P8 快照放在 Drive（舊 Core 的快照在 b0c033d 上可以直接讀，見 `T_新大陸改裝與回退.md`）。腳本缺 optuna 會自己 `pip install`。

建議分兩個 study（不同 `--study` 名稱，同一個 DB 檔）：

```bash
# A. 快照原本的錢（主榜），連存錢期一起搜
python tools/claude_line/optuna_p8.py --bot /content/uw4/bot --root /content/uw4 \
  --snaps /content/drive/MyDrive/uw4_cl/snaps_p8 --train 17 --holdout 8 --trials 80 --workers 8 \
  --db /content/drive/MyDrive/uw4_cl/optuna/p8.db --study p8 \
  --base-env "UW4SR_KITE=none UW4SR_VILLAGE=0 UW4SR_WAF11=0 UW4SR_KNIFE=1 UW4SR_P8_V2=1 UW4SR_NAV_FIX=1"

# B. 有錢版（接續時給 250 萬），不搜存錢期
python tools/claude_line/optuna_p8.py --bot /content/uw4/bot --root /content/uw4 \
  --snaps /content/drive/MyDrive/uw4_cl/snaps_p8 --train 17 --holdout 8 --trials 80 --workers 8 \
  --db /content/drive/MyDrive/uw4_cl/optuna/p8.db --study p8rich --no-save \
  --base-env "UW4SR_KITE=none UW4SR_VILLAGE=0 UW4SR_WAF11=0 UW4SR_KNIFE=1 UW4SR_P8_V2=1 UW4SR_NAV_FIX=1 UW4SR_RESUME_GOLD=2500000"
```

- **目標（越小越好）**：訓練快照的 min(P8 天數, 5000) 平均。P8 天數＝`PhaseDays[9] − PhaseDays[8]`，沒進 P9 算 5000。每次接續給「快照日＋5000 天」的上限（`--max-days`），每個快照的預算一樣。
- **快照分組**：只收 `phase == 8` 的檔，按種子排序後用固定亂數（種子 0）洗牌，前 `--train` 個當訓練、接著 `--holdout` 個當保留組。每次跑都是同一個分法。
- **第 0 個 trial 一定是目前的預設值**（基準）。之後 TPE（multivariate，前 10 個隨機）。`--sampler cmaes` 改用 CMA-ES（從預設值出發，會自動裝 `cmaes`）。
- **斷線續跑**：DB 在 Drive，腳本在本機暫存資料夾開一份副本，每個 trial 跑完就複製回 Drive。斷線後同一行指令再跑一次，會接著跑到總共 `--trials` 個完成的 trial；斷線時跑到一半的 trial 標成失敗。study 會記下 `--base-env`、訓練種子和參數清單，換了設定卻用同一個 study 名稱會直接停下來，要換 `--study`。
- **一個 DB 一台機器**：SQLite 不適合兩台 Colab 同時寫。兩台就用不同 `--db` 檔名。
- **最後**：拿最好的 trial 和預設值各跑一次保留組，印出每個種子的對照、平均和進 P9 的數量，並寫到 Drive 的 `<study>_holdout.json`。印出的 `best env:` 那行可以直接貼到之後的整局驗證（`cl_colab.py <variant> <bot> KEY=VAL…`）。
- **時間估計**：本機每個快照接續 15–30 秒；Colab 慢 2–3 倍，17 個快照、8 個 worker 一個 trial 約 2–4 分鐘，80 個 trial 約 3–5 小時。
- 每個 trial 的各種子天數存在 trial 的 `user_attrs["days"]`，可用 `optuna.load_study(...).trials_dataframe()` 看。

注意：同一批快照調參數，容易調到「剛好搭上某幾個種子戰爭時序」的組合。保留組是第一道檢查；真的要換預設，還要用新種子從標題跑整局（`U_P8_RL設計.md` 建議 20–30 個）。

## 4. 行為完全不變的檢查（本機）

同一份程式改前（`claude-p8f` 9701c55）、改後（沒設任何 `UW4SR_P8P_*`）各跑一次：

| 跑法 | 旗標 | 改前 | 改後 |
|---|---|---|---|
| s1 P8 快照接續（`--until-phase 8`） | `KITE=none VILLAGE=0 WAF11=0 KNIFE=1 P8_V2=1 NAV_FIX=1 RESUME_GOLD=2500000` | 4,787 天、144,609 步，P8 921 天 | 相同 |
| s11 整局（有錢開局） | 同上但 `START_GOLD=99990000 RICH=1`、不給 RESUME_GOLD | 2,917 天正式結局、67,979 步 | 相同 |

兩個 `SPEEDRUN_JSON` 除了 `Sec` 以外完全一樣，兩份日誌（890 行、1,009 行）md5 也一樣。
另外冒煙測試的第 0 個 trial 是把預設值**明寫成環境變數**跑的，s6 783 天、s24 848 天，和 `T_新大陸改裝與回退.md` 的數字一樣，表示環境變數讀進來的值和寫死的值一致。

## 5. 冒煙測試（本機，一次一兩個程序）

快照 s6、s24（訓練）、s11（保留），`RESUME_GOLD=2500000`，3 個 trial：

| trial | s6 | s24 | 平均 | 備註 |
|---|---:|---:|---:|---|
| 0（預設） | 783 | 848 | 816 | |
| 1（隨機） | 855 | 813 | 834 | 存錢 100 萬／400 天、獵艦上限 2.27 等 |
| 2（隨機，第二次執行續跑） | 755 | 844 | 800 | 回退 3 次／禁 240 天、重建到 5 艘等 |

- 第 0 個 trial 跑完印出保留組對照（s11：預設 669、最佳＝預設 669）。
- 再用 `--trials 3` 跑一次：讀到既有 study，只補跑 1 個 trial（trial 2），DB 有複製回去。
- 兩個種子、三個 trial 只是確認流程能跑，數字沒有意義（單種子雜訊 ±140 天）。

## 6. 測試

`dotnet test csharp/Uw4.Rl.Tests`：12 個通過 10、失敗 2（Gate3_Seed17、Gate4_Seed11），和改前一樣（這兩個是 Core 更新造成的，見 `T_新大陸改裝與回退.md`）。

