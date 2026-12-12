# duet：李華梅 A 版（duet/huamei-a）

狀態：**未完賽**。第一張證（東亞霸者之證 #153）已經拿到：種子 6 第 452 天，帶子自重播 7652/7652 一致。

## 環境（12/12 照 docs/DEV_GUIDE.md 第一節）
- 遊戲倉庫 e63c7e7437531c3182a439eb2e4a905b3454ca9c，稀疏抓取 105 MB。
- `dot-tas-rng test`：PASS 5 fixtures。
- 範例帶：data fingerprint 8f495a4803c97ec0fa1136b9，無頭自重播 6651/6651 筆一致、終點簽章相同（17.9 秒），結束碼 0。
- 規則依據：uw4-algo main 145c5c9。

## 里程碑：第一張證（12/12）
- 路線不是看種子排的：同一套規則在種子 1～8 全部拿到 #153，第 452～601 天（1:491、2:458、3:477、4:473、5:565、6:452、7:601、8:501）。
- 錄帶：種子 6，第 452 天拿到 #153，`runs/a_ea_s6_d452/`（帶子、無頭自重播 7652/7652、終點簽章相同、遊戲 e63c7e7）。
- 重現：`HM_INVEST_LAST=1 HM_ECON_GOLD=80000 dotnet duet/HuameiBot/bin/Release/net10.0/HuameiBot.dll run --game ../uw4-game --seed 6 --stage route --max-days 455 --minutes 48 --tape run.tape.jsonl`
- 順序：開局在杭州公會由華梅（副官室）寄停戰信 → 跑商到 8 萬 → E141 → 卡利亥特買 #171 → 大阪／澳門 E278～E282 → E277、遺跡 18、E96 → 改物資艙往北海道、科爾夫 E305 拿 #179 → 投資到東亞第一 → 杭州 E108 拿 #186 → E109 合成 #160 → 海上探索 #153。
- 投資：每點佔有率值（商業＋武裝發展＋1000）／2000 勢力；挑每金最划算的東亞港，商業、武裝取便宜的一種，只投還有空間的點數。

## 12/12 晚：快帆測試
- 手航只看旗艦的帆（SailingRules.CalcShipRawSpeed）。旗艦兩桅改成全三角帆 [13,13,0]（6,000 金、幾天），同一套路線東亞證提早約 90 天：種子 1～8 第 358～441 天（1:381、2:358、3:383、4:375、5:441、6:378、7:381、8:366）。尚未錄帶。

## 下一步
縮短劇情段的航程（卡利亥特來回最長），再做其他六張證、E54／E56、回標題；A 版計數表 a_compliance.csv 和送件資料夾。

## 賺錢引擎 v2（12/12，`HM_ABACUS=1`）
- 先跑商到 6 萬 → 大阪公會買紀伊國屋的算盤 #112（約 2 萬）→ 甲板人員畫面裝給 #13（會計 133+39）。
- 旗艦加主計室 20：它是唯一艙，只能從已有的唯一艙格（12..19）輪替過去（Core `CycleUniqueRoom`），一般艙格點不出來；這裡犧牲單人房 12。
- #13 坐主計室（會計 ≥160）→ 超過配額可用雙倍價續買到庫存上限，25 格貨艙跑東亞短線。
- 結果（存到 40 萬的天數）：舊版種子 6 約第 280 天；新版種子 1–8 第 195–245 天（種子 6 第 215 天，d144→d201 每天約 4,700 金）。
- `HM_SCAN=<檔>`：在杭州第一次上街時列出所有港口特產、買價、全世界最高賣價（研究用，停在 scan）。

## 海域衝第一：分散投資小港（12/12，`HM_LOTUS=1`）
- 每點佔有率給勢力值 (商業+武裝+1000)/2000，一點的價錢是發展度/2：小港每萬金換到的勢力值是大港的 3–5 倍（`HM_SCAN` 另寫 `.inv.tsv`）。每港上限是可佔的份額。
- `Campaign(海域, 門檻, 終點港)`：每到一港就挑「這次能買到的勢力值 ÷（航程＋選單時間）」最高的港，沒合約先簽約再投資，直到海域第一（多 `HM_CAMP_MARGIN`=30）。
- 用在印度洋蓮葉 #177：京城公會買黑琉璃碗 #142 → 卡利亥特酒館喝酒認識委奈治爾 → 第二次送碗 → 印度洋第一 → 進酒館。
- 結果（`HM_ABACUS=1 HM_LOTUS=1 HM_ECON_GOLD=500000`）：種子 1–8 全部拿到蓮葉（第 438–655 天），東亞證第 647–837 天；印度洋第一約花 40 萬金。

## 程式（duet/HuameiBot）
- Claude 線（uw4-ppo）Bot 分支的拷貝＋華梅路線；`Video/` 原樣取自遊戲倉庫 e63c7e7，另加 `DuetRecorder`。
- 所有操作經 `BotSession.TrySubmit/TryAnswer/DismissDialog`：給 `--tape` 時全部改走同一個 `TrialDriver.Execute`（海上步用 `SeaStep`，鏡頭先推進），每筆補規則簽章後寫帶；不給就直接送（搜尋用，行為相同）。
- 自航只走碼頭「自動移動 → SwitchRouteMapArea → OpenRouteMapTownInfo → ConfirmAutoSailMove」，不送 `SelectAutoSailTarget`、不指定 `FramePhase`。

```bash
dotnet build duet/HuameiBot -c Release            # 遊戲倉庫放在 uw4-algo 旁邊
dotnet duet/HuameiBot/bin/Release/net10.0/HuameiBot.dll run --game ../uw4-game --seed 1 --max-days 60 --tape /tmp/a.tape.jsonl
```

驗證（12/12）：種子 1 跑 60 天錄帶 1,027 筆，遊戲倉庫 `video-tape --replay` 1027/1027 一致、終點簽章相同；同種子搜尋模式結果相同（金 75,239）。
