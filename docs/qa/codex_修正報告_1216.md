# 12/16 Core 修正與重播驗證

**兩卷舊成績都要重跑。** gem01 首次分歧在 n=566，原因是手動轉帆進入死區。bot01 首次分歧在 n=27741，原因是電腦人物計謀經驗跨級後，舊版漏掉六次成長亂數。兩者都能先通過帶頭驗證。

- 遊戲倉庫 `D:\UW4_CLEAN`，分支 `fix/qa-1216`，起點 `be25eb02`，提交 `795c56f8bb0b`。未動 master、未 push。
- `git diff e63c7e74 be25eb02 -- src/Uw4.Core` 無差異。兩卷帶與本機資料指紋均為 `8f495a4803c97ec0fa1136b9`。本報告的原版位址均查自 `D:\UW4\emu\lab\decomp\decomp_typed.c`，規則書在 `D:\UW4_GAME\reference`。
- **驗收仍有一項未通過**，詳見下方資料包指紋檢查。沒有改動資料包、清單、考卷或原帶。

## 看片問題單

| 項目 | 結論 | 證據及處理 |
|---|---|---|
| 1　帆角停在 64～192 | Core bug，已修 | 一般海上和海戰的單次轉帆都走 `LinkedSailAngle`。舊 gem01 全卷有 29,180 筆 `TurnSail` 後角度在死區，這是操作數，非獨立航段數。 |
| 2　海戰帆一直轉 | 轉舵連動符合原版 | 0x004A1080 在主帆艙沒有空位時反向連動帆角。另有 AI 同刻連送帆向指令。修正第 1 項後仍然允許轉舵連動，未任意加上每 tick 操作上限。 |
| 3　倫敦出港三人同升 | **飄字跨航程顯示，出港沒有加這三筆經驗** | 逐步重播及原畫面元件重現如下。另查出僚艦船長、靜默升級、計謀等獨立的經驗錯誤。 |
| 4　海域委任沒選城市 | 帶中有選倫敦 | n=84281 選委任，n=84283 有 `SelectProxyTown TownId=0`。影片剪接或停留時間不在這次 Core 修改範圍。 |

### 帆向及同類輸入

- 0x004A33B0（`COceanScene::vf3_02`）每幀呼叫 0x004A5470，檢查左右鈕按下狀態後分別送 −4、+4。鍵盤 0x004A54E0（`vf2_19`）及 0x004A57B0（`vf2_18`）也進 0x004A5A20 → 0x004A1000。海戰共用這個海面迴圈，見 `w44_naval_deep_truth.md` 項目 5、`naval_battle.md` 第 1.0 節。輸入後先取低 8 位，64～127 加 129，128～192 加 127，再取低 8 位。例 60＋4 → 193、196−4 → 63。
- 0x004A4A70 → 0x004A4AF0 決定兩個實體按鈕是否停用。0x004BA770 檢查旗標位元 0（半開），0x004BB7F0(0) 找房型 0 的空位，找不到回傳 32。因此除自動移動外，半開且主帆艙沒有空位也鎖帆鈕。已同步畫面、滑鼠、`TurnSail` 和 `AdjustSailAngle` 的檢查。畫面規格 `ocean_scene.md` 第六節把 32 解作艦隊狀態，此處依反編譯的空艙查詢修正。
- 原版按鍵的下錨判斷只包住轉舵，帆鍵仍生效。舵鍵已對準時不再把下一次追舵速度翻倍。`HoldControls` 原先接受任意整數，現只接受 0、±4、±8。±8 是 `OceanLayer.Controls.cs` 第 88～90 行既有的滑鼠和鍵盤同向相加。保留原版鍵盤與實體帆鈕的區別。
- **仍待查證**。`NavalBattleFlow` 的 `SteerRudder`、`SteerToward` 及兩場景的步進 `Heading` 可以直接改指令舵向。0x004A1BD0 和 0x004A54E0 能證實下錨鎖住操舵輪和鍵盤，尚無法把所有合併步進、點海面和回放用指令都對應到同一個原版入口。此次未擴大攔截。零 tick 連發是否應受限也留給輸入時序另驗。

### 第 3 項逐筆還原

使用舊 Core 和 `TrialDriver.Replay` 從標題開始。取人物一律走 `World.GetPerson`，主角資料在 `PlayerPerson`。記錄經驗、等級、艙位、飄字序號和成長亂數堆疊。n=84425～84440 逐步核對規則簽章，流程與操作結果一路比到 n=86716。未改舊 Core 或補寫世界狀態。

- n=84428 倫敦成交過一天，華梅交易 15156 → 15166、科魯羅 9213 → 9218，均未升級。n=84430～84436 三人經驗都不變。n=84433 手動出航 tick=46956，出港 tick 也重設為 46956，餘數 12，航程天數為 0。n=84436 首次步進至 46957。
- 整段飄字序號維持 51。前一筆 #51 是 n=83646 查理在龍捲風狀態得到航海 +50，6729 → 6779。下一筆 #52 是 n=86716 華梅。出港當下的 `FloatingNoticeRecent` 尚保留 #36～51，截圖由上到下的三個名字在這 16 筆裡僅出現一次連續匹配。

| 飄字 | 舊帶 n／世界 tick | 距出港天數 N | 哪一筆升級 |
|---|---|---:|---|
| #38 科魯羅 | 69743／36432 | 10 | 房型 20、職位 3，交易 3N−1＝29，7654 → 7683，Lv15 → 16 |
| #39 希恩 | 72074／37584 | 34 | 房型 1、職位 7，航海 2N＝68，10798 → 10866，Lv18 → 19 |
| #40 華梅 | 72409／37728 | 37 | 房型 5、職位 0，交易 4N−1＝147，11985 → 12132，Lv19 → 20 |

這三筆出港 tick 都是 35930。呼叫順序為 `Time/Batch4TickSubsystems.cs:41` → `AddVoyageExperience` → `GiveExperience` → `AddExpBothAndLevelUp` → `GrowStats`。同刻還有其他人升級，例如 n=72409 的 #41 行久。

將 n=84433 原有的 16 筆依序交給實際 `SmokeTextBoxes` 元件，第 41 格顯示 #38、39、40，遊戲 y=186、206、226，套用影片比例 1.25 和上欄 75 後是 307.5、332.5、357.5，符合 `q_163.png`。`w68_sea_lvup.md` 第 1 節說明每框隔 10 格、每框可見 24 格。這重現了補播舊佇列的結果。JSONL 未記畫面消費序號，無法認定當時是哪次跳段或快轉。現在新航程與換世界清除舊清單，進城清掉顯示框，同一航程多人升級仍會排隊。沒有調低經驗或刪掉真正的升級。

暫存追蹤工具與記錄在 `%TEMP%\uw4-qa1216-be25\LondonTrace`（保留舊 Core DLL、`Program.cs`、`gem01.log`）和 `NoticeTrace`。在該 Windows 環境可重現以下步驟。

```powershell
$qa = Join-Path $env:TEMP 'uw4-qa1216-be25'
$base = Join-Path $env:TEMP 'claude\s\217605993512\scratchpad'
$gem = Join-Path $base 'verify_gem01\run.tape.jsonl'
$bot = Join-Path $base 'bot01_finish\run.tape.jsonl'
dotnet run -c Release --project "$qa\LondonTrace" -- $gem
dotnet run -c Release --project "$qa\NoticeTrace" -- "$qa\LondonTrace\gem01.log"
```

## 經驗規則比對

| 路徑 | 原版證據 | 判定與處理 |
|---|---|---|
| 每三天航行經驗 | 0x004562E0、0x004BA920、0x004BB040、0x004BAC00，`trade.md` 第 8.4 節 | `WorldTick % 144 == 0`、在海上、未下錨、N=⌊(tick−出港 tick)/48⌋≥1。主角、艙序、未配艙者的基礎公式保留。長航線每次拿到的量增加，這點符合原版。 |
| 僚艦船長 | 0x00456862 之後的第二個迴圈，`decomp_typed.c` 198885～198898，0x0044CE90 → 0x004D9310 → 0x004B4AA0 | 漏算。第 2～5 艘的本勢力船長不參與未配艙抽骰，之後依船序另給航海 2N−1、交易 4N−2，合併一次判級。 |
| 一般成長與劇情成長 | 0x004B3C50、0x004B3C90、0x004B40F0、0x004B4280、0x004B42B0、0x004B42E0、0x004B4380 | 等級和上限保留。一般單筆每種經驗只判斷是否跨級，每種升級擲一輪六次。舊單項入口一律依等級差重複擲，已分開。劇情指令 13／14 保留每級一輪、靜默處理。 |
| 白鯨及擊沉 | 0x004B0DC0 → 0x004A6420 → 0x004B40F0，0x004ACFC0 → 0x004B4280，`w51_tow_flee_exp_diplo_truth.md` 第 2.2、3.2 節 | 白鯨額外 +100、僚艦船長與盟軍提督擊沉 +50 原本只改數值。原版末參數 0 關掉提示，但 0x004B3D40 仍成長、補體力。已改用靜默升級。 |
| 開戰甲板人員 | 0x004B1AC0 → 0x004A64A0(2,5,5) → 0x004B40F0，`w61_four_edge_rules.md` 第 3 節 | 航海和交易各 +5 合併為同一筆，避免各自跨級時發兩個通知。 |
| 計謀與旅館 | 0x0047B8C0、0x0047EF90、0x00483850、0x004CB190、0x004CB5A0、0x004CB990 → 0x004B42B0 | 計謀舊碼對非玩家人物只寫交易經驗，現在也走成長。旅館和計謀的未注入備援原本也直接寫值，正式 `RuleBook` 本來就有注入。兩者現在要求初始化 `Experience`，按原版傳提示旗標 1，由成員及場景決定是否顯示。 |
| 讀檔 | `SystemMenuFlow.cs:214–219` | 這是讀檔時的經驗取整，非新發經驗，未改。 |

## 操作帶與跨平台簽章

`be25eb02` 已經把 `src/Uw4.Bot` 拆出，遊戲分支的正式工具是 `src/Uw4.Replay`。`e63c7e74` 的 Bot 直接雜湊平台縮排，確有問題。此分支在本次修正前已將世界 JSON 的 CRLF 轉 LF，所以在這台 Windows 主機直接用分支起點驗舊 gem01 會從 n=0 就不同。現在保留 LF 作為所有新錄帶的格式，驗證時只在起點用 `rs0` 識別舊 CRLF，從第一步到終點固定用同一格式。同時接通命令列和 Godot 驗證端。沒有恢復已移走的 Bot，也沒有改其他倉庫的程式。

| 舊帶 | 舊 Core 配原換行 | 新 Core 首次偏差 |
|---|---|---|
| gem01 R2，seed 503110 | 152,588 步，終點 `f518d3112725bccc`。本次完整跑操作及流程比對、抽查規則簽章並驗終點。另有同 SHA-256 的 `run2.tape.jsonl` 官方逐筆報告 152,588／152,588。 | **n=566**，前 565 步一致。tick 513，`TurnSail(+4)`，60 → 舊 64／新 193。規則簽章 `6fafec4078397013` → `dda649d9978f82cb`，流程 `sa64` → `sa193`。 |
| bot01_finish，seed 503003 | 85,573 行含頭尾，85,571 筆操作逐筆重播一致，終點 `fe6a55452ffa1ffe`。帶頭 source 寫 bot02，這裡按指定路徑辨認。 | **n=27741**，前 27,740 步一致。tick 25488，`SailStep(1)`，流程尚同，規則簽章 `fc97fb83def563ae` → `6b946c2d3f0330fd`。首個流程差異為 n=28054。 |

bot01 透過成長亂數觀察器定位到 `DailySettleAsync → SettlePlanAsync → SettleBadMouth → AddTradeExp → GrowStats`。迪歐歌（人物 54、勢力 19）交易 18700 → 18770，越過 18750，Lv24 → 25。新版多出應有的六次成長亂數，智力／精神／運氣 87／80／78 → 88／81／79，步末亂數狀態 2908655218 → 1594288128。原版 0x004CB5A0 在 `LAB_004cb831` 後對施計人與對方首領呼叫 +70。這卷即使沒有用死區也會分歧。

### 舊帶怎麼驗

在 `D:\UW4_CLEAN` 使用前面定義的 `$gem`、`$bot`。`--first` 遇到差異即停止，結束碼 3，移除可跑整卷。新工具把結果寫到標準輸出。兩卷原帶與旁邊的 `selfreplay.txt` 都保持原樣。

```powershell
dotnet run --project src/Uw4.Replay -c Release -- video $gem --first
dotnet run --project src/Uw4.Replay -c Release -- video $bot --first
```

- 只因平台換行不同的舊帶可以直接驗，無需重簽。歷史成績要用原 Core、原資料和相容簽章，例如在獨立目錄以舊版 Core 搭配這次的 Replay。Windows 舊 `rs0` 是 `633e296a2416ce99`，LF 是 `6a230ce932dc01a7`。兩份兩步測試帶含終點都通過。將 CRLF 帶的第 2 筆換成 LF 簽章、破壞起始簽章或終點簽章都回傳 3。測試在 Windows 執行，Linux 路徑由既有 LF 錄帶對照，未另開 Linux 主機。
- 若要轉成 LF，先用對應舊 Core 完整驗過，再用相同初始值與操作在預設 `TrialDriver` 重播，另寫新帶，重算 `rs0`、每筆 `rs` 和終點 `rs`，核對結果及 `fs`。不能從舊雜湊反推新值，也不能改 JSONL 檔的行尾來重簽。規則已分歧的成績要從頭重跑策略。

## 修改位置

以下行號為本次提交後的位置，Core 相對於 `src/Uw4.Core/`。

| 檔案與行號 | 修改 |
|---|---|
| `Flow/OceanFlow.cs` 151、214–226、603–621，`Flow/NavalBattleFlow.cs` 276，`Flow/NavalBattleFlow.Victory.cs` 254–257，`Flow/PlayerActions.cs` 97 | 單次與持續操帆、下錨、追舵和輸入檢查 |
| `Sailing/SailingRules.cs` 142–145、231，`Flow/Batch2ScreenBuilder.cs` 304，`Rules/RuleContext.cs` 66–72，`Flow/FlowContext.cs` 70–74 | 帆鈕鎖定條件、出航與換世界清除舊通知 |
| `Rules/ExperienceRules.cs` 70–78、125–128、185–195、290，`Events/EventWorldEffects.cs` 255–256 | 單筆與逐級成長分流、僚艦船長 |
| `Rules/NavalBattleRules.cs` 617、625，`Flow/NavalBattleFlow.Victory.cs` 127，`Rules/NavalBattleRules.Entry.cs` 166–167 | 靜默成長、開戰雙經驗 |
| `Rules/InnGuildRules.cs` 30、323，`Rules/SchemeRules.cs` 45、194–195 | 經驗與升級共用入口 |
| `src/Uw4.Godot/Scripts/Layers/OceanLayer.cs` 104、268，`OceanLayer.Controls.cs` 98、112 | 清除殘留飄字，滑鼠遵守帆鈕鎖定 |
| `src/Uw4.Replay/VideoTape.cs` 36–43，`TrialDriver.cs` 41–50、178–183、194–211，`Program.cs` 26–32，`src/Uw4.Godot.Verification/VideoDriver.cs` 120、123、439，`README.md` 32 | LF 與舊 CRLF 驗證、首次偏差停播 |
| `src/Uw4.Core.Tests/Rules/VoyageExperienceTests.cs` 17–73，`Unit/CoreAuditGap3Tests.cs` 277、332–351，`Unit/W44NavalFeedbackTests.cs` 361–424，`Unit/W61EdgeRulesTests.cs` 449–467 | 船長、跨級、飄字、敵方計謀、雙場景操帆和開戰經驗 |

## 驗證與放行

- `dotnet build src/Uw4.slnx -c Release` 與 `dotnet build src/Uw4.Godot -c Debug` 均為 0 警告、0 錯誤。Debug 包含 Godot 驗證程式。
- `dotnet test src/Uw4.Core.Tests -c Release --no-build` 最終 共 10,564 項，通過 10,563，失敗 1，略過 0。新增的 10 項測試均通過。
- `ManifestIntegrityTests.AllPackFilesKeepTheirFingerprints` 報 602 個檔案與 `PACK_MANIFEST.json` 不一致。逐檔以記憶體將 LF 還原 CRLF，602 個 SHA-1 全部符合。這些檔案與清單相對 `be25eb02` 都未更動。保留這個失敗，未跳過或放寬測試，未重寫資料包。放行前需由維護者統一原始包清單和 Git 換行政策，並重驗資料指紋。
- 兩卷帶在新版逐筆比到首次偏差，另以追蹤器送完整卷操作，兩卷都沒有沿原帶抵達結局。分歧後的輸入已不對應畫面，不能用後面的結果衡量成績。未重錄整部影片。

## 給其他 AI 線的更新說明

1. 將 Core、Replay 和錄影端一起對齊本提交。若仍維護 `e63c7e74` 的 `Uw4.Bot/Video/VideoTape.cs` 副本，請改用 `Uw4.Replay` 或同步 LF 簽章及整卷固定格式的驗證方式。自行初始化 `InnRules`、`SchemeRules` 的測試程式也要提供 `Experience`。
2. 重新生成各線的航路、舵帆策略、航行時間估算與測速基準。單次 ±4 不能停進 64～192，半開時帆鈕可被鎖住。不要沿用舊死區節省比例推估新版成績。
3. 計謀 NPC、僚艦船長、跨級成長及戰鬥獎勵都可能改變後續亂數、能力和時程。即使不使用死區，也要從標題按舊 seed 重跑，重建依賴舊亂數或世界狀態的檢查點與訓練資料。保留舊成績供歷史對照，兩卷指定帶均不得直接列入新版排名。
4. 新帶完整驗到終點，再錄影抽看委任選城、倫敦出港與連續操帆。回放若仍走其他分支，需一併同步飄字清除，否則舊畫面問題可能重現。
