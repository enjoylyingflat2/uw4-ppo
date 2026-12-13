# Claude 線：李華梅速通的程式

知識、標準、方向都在倉庫根目錄的 [`kb/`](../kb/README.md)（和 uw4-algo 同一份）。這裡只放程式與資料。

遊戲本體用本機 `D:/UW4_PPO_dottas`（uw4-game commit e63c7e74）。

| 位置 | 內容 |
|---|---|
| `duet_src/duet/HuameiBot/` | 整局 bot（Duet 寫的手寫路線 bot，Claude 線修改）。路線清單在 `Speedrun/HuameiRunner.RouteB.cs`；導航 `Nav/`；海戰 `Player/NavalBattleController.cs`；存檔與續跑 `Speedrun/PhaseSnapshot.cs` |
| `Beam/seg_search.py`、`seg_beam.py` | 在存檔上逐段分岔搜尋 |
| `Order/order.py` | 依事件依賴排七證順序（只算純航行），讀 `notes/route_ticks_o10.json`（快船）與 `notes/route_ticks_junk*.json`（中國帆船）航程矩陣 |
| `Planner/`、`Route/` | 船速公式＋風場的最短時間航線、全球航程矩陣 |
| `SailLab/` | 各船型、帆裝的航速表（依 Core 改裝限制） |
| `Validate/` | 在真 Core 上驗證規劃與開局資料（讀 `notes/*_day0.*`） |
| `notes/clear_s6_d2933.log` | 現行最快通關（2,933 天）的完整記錄，含每日帳 |

## 跑法

```
cd duet_src/duet/HuameiBot && dotnet build -c Release -p:Uw4GameRoot=D:/UW4_PPO_dottas
UW4SR_SAIL_FIX=1 UW4SR_NAV_FIX=1 UW4SR_AFRICA_FIX=1 HM_EARLY=16,12,19 HM_CEUTA_WAIT=0 HM_FREEZE_ALL=0 \
  dotnet bin/Release/net10.0/HuameiBot.dll run --game D:/UW4_PPO_dottas --seed 6 --stage route --max-days 4500 --max-steps 30000000 --minutes 8 --log run.log
```

常用開關：`HM_DAYLOG=1`（每日帳）、`HM_ORDER_LOG=1`（每次靠港的指令）、`HM_DUMP_AT`／`HM_RESUME`（存檔與續跑）、`HM_WAIT_AT`／`HM_STOP_AT`（分岔）、`HM_ITEMPROBE`（開局寶物位置）。
