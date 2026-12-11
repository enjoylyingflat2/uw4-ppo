# 雲端實驗（Claude 雲端容器，2026-12-10 起）

不佔主人電腦，全部在 Claude 的雲端容器跑（4 核、15 GB、Linux、.NET SDK 10.0.115）。

## 環境與重現

- Core：`uw4-game` `core-audit` 最新 `85d58a6`。跟 `CORE_PIN.json` 的 `7423cbdd` 比，Core／data／saves 只差兩行註解，行為相同。
- 建置：`dotnet build csharp/Uw4.Rl.Bot/Uw4.Rl.Bot.csproj -c Release -p:Uw4CoreRoot=<uw4-game checkout>`
- 單局：`Uw4.Rl.Bot woodin-speedrun --root <uw4-game> --gate 4 --seed N --max-days 8000 --max-steps 400000 --minutes 12`

## 這個分支的程式改動（預設值全部等於 v10f）

- `Player/Tun.cs`：環境變數 `UW4T_<名稱>` 覆寫數值門檻，沒設就用原本的寫死值。24 個門檻已改成可調，清單見 `scripts/patch_tun.py`。
  已驗證預設值下 s11 = 4,595 天、s02 = 5,277 天，步數與證物日期逐一相同。
- `UW4T_ABORT_NO192_DAY=N`：第 N 天還沒拿到 `#192` 就提早結束（FailCode `Abort192`），只用來加快掃描。
- `UW4T_P0_DEPART_GOLD`、`UW4T_P0_MAX_INDIA_DAY`：P0 的兩個命令列參數也可用環境變數改預設。

## 結果

### 基準（v10f，種子 1–32，8,000 天）：跟 Colab 第 28 輪逐局一致

10/32 通關，最快 4,595（s11），中位 5,600.5，GO 1，回標題 5。`results/baseline_v10f_s1-32.json`

### 種子掃描（v10f，種子 33–170）

- **s37 = 4,466 天**（`#192` d2,731、`#198` d4,117），比 s11 快 129 天，是目前最快的一局。
- 其餘 137 個種子沒有在 4,800 天內通關。`#192` 在 3,000 天前拿到的只有 s37、s105、s139、s118、s68，後四局都卡在 P8。
- 快局很少（約 1/140），所以接著改做參數搜尋。

### 參數搜尋（進行中）

每組只改一個門檻，種子 1–32、上限 6,000 天、4,200 天沒 `#192` 提早結束。
同條件基準：6,000 天內通關 7 局，最快 4,595，中位 5,377，capMean 6,257（未通關記 6,500）。
用 `python3 scripts/score.py "results/ps_*.jsonl" 6000` 彙整。

## 12/11 更新

- 單一門檻搜尋（種子 101..132）跑完 26 組；前三名（`G1B_FAT_IDLE=50`、`G1B_SEA_MIL_GOLD=70000`、`G1B_SEA_ECO_GOLD=35000`）在 133..196 的 64 個新種子複驗都沒贏過基準（基準 6/64 通關，候選 4、2、4）。單調一個門檻已在雜訊以下。
- 第 29 輪（錢 vs 路線）見 `docs/study/03_實驗紀錄.md` §29，原始結果在 `artifacts/r29/`。
