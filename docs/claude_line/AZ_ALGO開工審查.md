**有兩庫權限和 .NET 10 SDK 就能直接開工找路，但在三個機器人和 Claude 共用同一套判分、合法操作與片尾驗收規則前，先別把最快一局列為正式成績。**

# 李華梅 A、B 版開工審查

2026-12-12，依 `uw4-algo` 主線 `5a37f5c` 和 `uw4-game` 鎖定版 `e63c7e7437531c3182a439eb2e4a905b3454ca9c` 審查。下文「遊戲」開頭的路徑都在後者。AW、AX、AT、AT2、AV、AY 指同名開頭的文件。引文是可直接貼用的建議，其中種子、計次、局內讀檔與同日排名是建議主人統一公布的裁決。

遊戲短路徑中，`Video/`、`Harness/`、`Nav/`、`Quest/` 從 `src/Uw4.Bot/` 算，`Flow/`、`Rules/`、`Events/`、`Persistence/`、`Text/` 從 `src/Uw4.Core/` 算，`VideoDriver.cs` 在 `src/Uw4.Godot.Verification/`。

README 第 97、104–107、112 行的建置、標題開局、送操作、寫帶、簽章、讀狀態和無頭重播入口，在指定版本都找得到，參數用法相符。這次只讀 Git 內容和程式，另比對資料檔原始位元組。已實測的兩種帶子與 Godot 短片結果直接採信，沒有重新編譯、跑局或跑 Colab，也沒有代替雲端帳號測權限。

派工前先看第 1、2、4、5 項，確認環境、合法操作、計分和 A 版計次。主人端先看第 3、10、12 項，確認完賽、版本和片尾。

## 擋住開工

### 1. 雲端要能取兩庫、建置和推分支，範例還要求兩庫並排

**問題**　只掛載 `uw4-algo` 的代理未必能抓第二庫。從演算法庫根目錄照貼會把遊戲放在裡面，範例預設卻往上一層找。遊戲庫即使允許讀取，若整棵目錄禁止寫入，建置也會失敗。只缺推分支權限會卡交件，仍能先做本地搜尋。

**證據**　README 85–115、119，`tools/video-tape-example/Gen.csproj` 4–9、同目錄 README 10–15。遊戲 `src/Directory.Build.props` 3–9、`Directory.Build.props` 3–11、`src/Uw4.Bot/Uw4.Bot.csproj` 11–19、`src/Uw4.Core/Uw4.Core.csproj` 7–16、`generated/Uw4.Data/Uw4.Data.csproj` 1–9。三個專案均在 Git 內，無頭路徑只引用本庫專案。`src/nuget.config` 2–6 的 `D:\Godot_C` 是主人機器的來源，`src/Uw4.Core.Tests/Uw4.Core.Tests.csproj` 9–13 才另需測試套件。`src/Uw4.Bot/Program.cs` 22–27、249–255 靠 `BRIEF.md` 找根目錄。

**建議貼到 README 第四節，取代原本的下載指令**

> 雲端環境請先備好 Git、.NET 10 SDK 和 gzip。三個帳號都要能讀兩庫，並能把自己的分支送回 `uw4-algo`。若執行期不能連 GitHub，請在環境準備階段放好兩份完整原始碼與 SDK。遊戲庫不用遠端寫權限，本地要能產生 `bin/`、`obj/`、`artifacts/`。保留 `BRIEF.md`、`generated/`、`data/`、`saves/` 和各層建置設定。只建 Bot，不必裝 Godot 或跑 Core 測試。
>
> 以下用 Bash，從 `uw4-algo` 根目錄開始。兩庫並排，已備好遊戲庫就略過 clone，確認版本和檔案換行一致。分支名換成自己分配到的名字。
>
> ```bash
> set -eu
> dotnet --list-sdks   # 要有 10.0.x
> git switch -c bot01/huamei-a
> algo="$PWD"
> cd ..
> git clone -c core.autocrlf=false --branch dot/tas-woodin https://github.com/enjoylyingflat2/uw4-game.git uw4-game
> cd uw4-game
> rev=e63c7e7437531c3182a439eb2e4a905b3454ca9c
> git checkout --detach "$rev"
> test "$(git rev-parse HEAD)" = "$rev"
> game="$PWD"
> dotnet build src/Uw4.Bot -c Release
> dotnet run --project tools/dot-tas-rng -c Release -- test
> demo="$algo/tools/video-tape-example"
> dotnet build "$demo/Gen.csproj" -c Release
> work=$(mktemp -d)
> dotnet "$demo/bin/Release/net10.0/Gen.dll" "$game" "$work/out.tape.jsonl" 3 3000 600
> dotnet run --project src/Uw4.Bot -c Release --no-build -- video-tape --replay "$work/out.tape.jsonl"
> cd "$algo"
> ```
>
> 看到 `PASS 5 fixtures`、短帶 6,651/6,651 相符、終點簽章相同且結束碼 0，就能接自己的演算法。這段只測介面，不能報 A 或 B 成績。若兩庫無法並排，只在自己分支調整範例的 `ProjectReference`。不要把遊戲庫或建置產物提交進來。

## 會明顯影響成績或可比性

### 2. 最容易整局作廢的坑是自航，兩版都會踩到

**問題**　公開動作能送進遊戲、錄成帶、重播相符，仍可能是給測試程式用的捷徑。鎖定版已經有李華梅的實例，README 漏列這份最該先讀的資料。

**證據**　遊戲 `docs/dot-tas/LI_HUAMEI.md` 3、42–51。A-01～03 因四次自航被撤下，開局五人測量術都不到 120。`src/Uw4.Core/Flow/PierFlow.cs` 155–191、223–251 的 `SelectAutoSailTarget` 直接回傳目標，只有確認鍵走配員等檢查。`src/Uw4.Godot/Scripts/GameRoot.cs` 202 把選港交給航線圖。`src/Uw4.Bot/Video/VideoTape.cs` 99–110 只依公開動作型別解碼。另一例是 `Flow/NavalBattleFlow.cs` 307–313 可吃外指定的 `FramePhase`，遊戲畫面 `Scripts/Layers/OceanLayer.cs` 181–209 的正常推進沒填它。

**建議貼到 README 第二節**

> 兩版只收玩家在當下畫面按得出的操作。B 可以利用玩家按得出的漏洞，不能用測試入口跳過畫面檢查。先讀遊戲庫 `docs/dot-tas/LI_HUAMEI.md` 首段和 A-04、A-05。自航走碼頭出港 → 自動移動 → 必要時 `SwitchRouteMapArea` → `OpenRouteMapTownInfo(目的港)` → `ConfirmAutoSailMove`。確認後還留在選港畫面就是沒出發。禁止直接送 `SelectAutoSailTarget`，也不得指定 `SailStep.FramePhase` 改變海戰起始階段。可參照 `src/Uw4.Bot/Player/PortManager.cs` 1326–1382 的操作順序。遇到可疑捷徑，在 `findings.md` 附步號和對應按法，交主人統一判定。

### 3. 驗收指令只驗重播相符，短帶也能過

**問題**　少了結尾、漏簽、把 A/B、主角或天數填錯，都可能看見重播成功。試玩策略回傳 `TrialOpKind.Done` 只代表試玩流程走完。只看播過 E56 也可能早在劇情結束前停下。

**證據**　遊戲 `src/Uw4.Bot/Program.cs` 212–221 容許 `End == null`。`Video/TrialDriver.cs` 149–163、247–263 在任一方簽章缺漏時略過該項，沒有判定通關，也不比 `day/tick/n`。`src/Uw4.Core/Events/EventEngine.cs` 48、329–343、550–562 先記已播，劇情完成後才設完成位元。`data/event_all_triggers_3.json` 56–58、`data/event_all_scripts_3.json` 58 的 i207、`Flow/MainFlow.cs` 110–135 可確認終點。`src/Uw4.Bot/Quest/LiveEventState.cs` 47–71 和 `LiveEventRadar.cs` 115–126 可讀結局與持有狀態。

**建議貼到 SUBMISSION 第一節**

> 重播通過先列候選。每帶恰好一個 head、一串從 1 連號的 op、一個 end，實際筆數等於 `end.ops` 和摘要 `ops`。開頭有 `rs0/fs0`，一般操作每筆有 `rs/fs`。連續推骰段保留所有輸入和接受結果，只要求段尾當下的 `rs/fs`。結尾另有 `end.rs/end.fs`。不能因為無頭重播回傳 0 就省略這些欄位。
>
> 主人用同一套驗收程式從標題重播兩條線的候選，從實際狀態核對主角 3、七證 #148～154 各自首次持有的步號和日數、七證齊備、E54 完成、杭州 E56 完成及結局後回標題。可用 `(s.World.Items[id].Flags & DeckRules.PlayerHeldFlag) != 0`、`s.EventRecordState(56).Completed`、`new LiveEventState(s).EndingRequested` 和 `s.Pending.Screen == ScreenId.TitleView`。最末一筆停在完成這些條件的第一個等待點。`PlayedEvents` 出現 56、拿到七張圖、戰敗回標題都不算。片尾是否播完由主人看 Godot 成片確認，不用機器人另寫驗收框架。

### 4. 種子誰選、局內讀檔怎麼算、同一天誰贏要一次說清楚

**問題**　`20261124` 容易被當成固定種子。README 只說可存讀檔，若正式帶也能讀舊檔，就能讓遊戲日期倒退、骰子繼續走。`tick` 又可能被填成當日第幾刻。主人說只比天數，README 另有同日比刻，需明講採哪一種。

**證據**　README 16、20–45，SUBMISSION 18–31，AX 250。遊戲 `src/Uw4.Core/Flow/TitleFlow.cs` 38–42、152–166，`SystemMenuFlow.cs` 207–221，`src/Uw4.Bot/Harness/BotSession.cs` 119–122、290–308，`saves/newgame_3.json` 7，`src/Uw4.Core/Time/Calendar.cs` 40–53。`Video/TrialDriver.cs` 187–189、249 和 `src/Uw4.Godot.Verification/VideoDriver.cs` 122–128 均支援帶頭種子。

**建議貼到 README 第二節，依主人這次交代，只比遊戲天數**

> A、B 和 Claude 線都可自行試選任意 `uint` 種子，各交自己最快的一局，不要求同一顆。`20261124` 只是範例。遊戲只透過 `HeadlessVideo.StartAtTitle(data, seed)` 指定起點，帶頭和摘要的 `seed` 填同一值。`botSeed` 只供策略記錄。從空白存檔槽按新遊戲，選李華梅，照畫面確認。搜尋時可存讀、回頭試，正式帶只能開一局，全程不載入舊檔、不重開、不拼帶。
>
> 李華梅從第 0 刻起算，`tick` 填結局回標題時的 `WorldTick` 總刻數，`days = tick / 48` 取整數，當日餘刻為 `tick % 48`。例，50,071 刻是 1,043 天又 7 刻。`ending_day` 同 `days`，`proofs_days` 也從第 0 天算。只比整天，同天並列，刻數供分析。操作數、算力、影片長度都不判勝負。

這段也要同步取代 README 第 16 行的「同一天再比遊戲刻」。若主人要保留原本的破同分規則，兩條線就都寫「先比天數，同天才比餘刻，同刻並列」。

### 5. A 版的 20 次規則，現在同一條帶可以算出不同答案

**問題**　「零天」可能包含同日航行了幾刻，也可能連看完對話都算一次。換港、換店、改目的名稱、剛好抽到寶、請酒補分、探索練人都會改變可選路線。只有開始步和結束步，查不到穿插在別段裡的第 21 次。

**證據**　README 38–41，SUBMISSION 54–56，AW 23–32，AX 243–250。AY 8–11 的 3,000 次點店主實際是 6,000 筆操作。遊戲 `src/Uw4.Bot/Video/TrialDriver.cs` 59–99、166–177 記的是每筆輸入與事後總刻。`docs/tas/dot_WO0_ROUTE_EVIDENCE.md` 49、55 有請酒與探索的零刻實例。

**建議貼到 A 版規則及計次表，以下灰區採同一套明確判例**

> A 只計正式帶上可主動重複、從發起到結算 `WorldTick` 不變的操作。一次點店主連同關對話算一次，請酒連同確認算一次，探索連同問答算一次。必要的翻頁、關對話、鏡頭推進不另計。失敗或取消若已消耗骰子或取得效果也要算。航行有過刻，即使沒跨日也不算零刻。
>
> 以實際動作和要達到的結果分組，整局累計。換港、換店、改字卡、隔天再試、穿插其他事都不歸零。例如為了 E105 出鯊魚點店主 12 次，再換港點 9 次，合計 21 次，違規。改為準備 E34 幽靈船才是另一個目的。同海域請酒補勢力算一組，不能每加 1 點就改名。反覆空搜練人算一組，不能按船員拆帳。為同一結果純推骰的不同閒聊方式合併算，真正請酒和閒聊分開算。
>
> 普通請酒、探索在上述限額內可用。A 禁止利用廣場獎品賣錢或取得任務圖，第一次中也一樣。意外領到一般獎品不得變賣或用它推進路線，記下步號。其他可疑漏洞先列 `findings.md`，未裁決前保留另一條不靠它的 A 路線。
>
> `a_compliance.csv` 一列一組，欄位用 `action,purpose_id,purpose,first_op,last_op,count,op_ids`。`op_ids` 以空格列出每次發起的步號，例 `"107 109 356"`。同組最多 20 個，表由正式帶產生，不能只靠自由填寫的 `goal` 判定。

### 6. A 版只交電腦能播的檔案，還證明不了人能照做

**問題**　標題指定種子是重播用選項。一般玩家開新局未必拿到同樣物價和骰序。就算只有幾次零刻動作，也可能靠人看不到的狀態逐格轉向。

**證據**　README 10、40–41、121，SUBMISSION 38–56 沒要求人讀操作表。遊戲 `src/Uw4.Core/Flow/TitleFlow.cs` 160–166 明列一般遊玩與指定種子的差別，`PlayerActions.cs` 81–105 可逐刻下令。AX 250、263 已建議人試按。

**建議貼到 SUBMISSION 的 A 版欄位**

> A 的「照做」以同版、同種子、同開局選項為前提。主人提供能設定該種子後讓人接手的起點。預看過骰子的影片標「指定種子、AI 預先規劃」，一般隨機開局不保證重現。A 交一份可由帶子自動整理的 `a_steps.md`，按路段寫「看到什麼 → 按什麼或按住多久 → 看到什麼就停」，附對應步號，重複動作合併寫。不能叫玩家讀記憶體、等某個亂數值或交給腳本逐格代按。主人先抽最難的轉向、限時往返、機率事件照表試按。只靠逐格代按才能成功的路線改列 B 候選。

### 7. 快照會漏狀態，遊戲選單讀檔還會換掉後續骰序

**問題**　直接把 `BotSession.SnapshotWorld()` 當整局複製，可能丟掉公會委託、劇情日期和目前等玩家回答的問題。休達 30 天、倫敦借藥都靠日期。舊筆記說從存檔照做就一樣，套在遊戲選單上會出錯。

**證據**　README 108，AV 133、172，AX 159、216。遊戲 `src/Uw4.Bot/Harness/BotSession.cs` 313–317 只做 `World` 本身的 JSON 來回。`src/Uw4.Core/Persistence/WorldRequests.cs` 89–94、`WorldStore.cs` 35–43、`Events/EventProgress.cs` 7–48、`Flow/GameSession.cs` 120–122、245、369–376。`StartGame` 收 `EventStateSnapshot`，匯出的是 `EventProgress`，兩者不同。`Events/EventEngine.cs` 128–155、184–203 顯示前者會重設暫存變數，沒給狀態甚至會關掉劇情。`Flow/SystemMenuFlow.cs` 123–133、207–221 顯示存檔加次數，讀檔保留讀取前的骰子，還會額外耗骰。

**建議取代 README 108**

> 可靠的分岔點先存「遊戲版本、種子、到第 N 步為止的完整輸入和該步簽章」。資料 `BotSession.GameData.Load(gameRoot)` 載入一次。每個候選各建一局 `StartAtTitle`，用 `new TrialDriver(s, new SessionExecutor(s), signEveryStep: false)`，逐筆 `Replay(record, checkpoint: false)` 重送共同前段，檢查 `K/Ok`。到第 N 步比 `SignNow()` 和 `VideoTape.FlowSig(s)`，相符再試新操作。搜尋器自己的狀態和 A 的累計次數也要跟著分岔。先在長串推骰後、街道空閒時記下步號和簽章，優先算好骰序，減少要重送前段的候選。
>
> 要把狀態存成字串供查帳，可用 `WorldRequests.ToJson(s.World)` 搭 `WorldStore.FromJsonChecked(json)`，事件另用 `s.ExportEventProgress()?.ToJson()` 搭 `EventProgress.FromJson(json)`。這兩份不能直接還原任意等待中的畫面。`CanSave` 只說遊戲允許存檔。要測正常存讀可看 `src/Uw4.Core.Tests/Unit/SaveEventProgressTests.cs` 40–59，功能選單 0 存、1 讀，再選槽、依提示回答。它會改骰序，不可拿來代替精確分岔。
>
> 需要大量分岔時，向主人回報希望共用工具支援的停點和實測耗時。真正能省掉前段的還原方式，要把同一串後續輸入跟從標題重播的結果比過，包括骰子、日期變數、委託、下一個選單和實得物品。有差就退回重播，不准補寫欄位。正式帶一律從標題重新產生。

### 8. 伍丁帶的 4 秒不能拿來估李華梅正式帶，更不能每個候選都跑一次完整驗收

**問題**　關掉逐步簽章仍有幾種不同成本。正式無頭重播就算沒存推骰段中的規則簽章，還是逐筆計算。長帶還要整捲放進記憶體。

**證據**　AW 163、176 與 AY 8–12 分別是不同格式。遊戲 `src/Uw4.Bot/Video/TrialDriver.cs` 104、143–145、166–177、247–263，`VideoTape.cs` 35–48、193–215。每次 `RuleSig` 都把世界和事件轉成文字再算簽章。伍丁已出現 993,430 筆輸入（`dot_WO0_ROUTE_EVIDENCE.md` 162）。

**建議貼到搜尋說明**

> 伍丁 `tape-replay` 的 224,740 步約 4 秒，平均約 18 微秒／步。李華梅短帶 `video-tape --replay` 的 6,651 步 14.7 秒，平均約 2.2 毫秒／步。這是兩次整段平均，含固定開銷，不能當單步保證。先分別量重送一段、試一個候選、正式重播的耗時和記憶體。`Execute` 關閉逐步規則簽章仍會算流程簽章。重送舊輸入才可用 `Replay(..., checkpoint: false)` 省下兩者。只對入選路線產正式帶，完整重播照跑。帶子太長就回報步數、檔案大小和卡住位置，交主人處理工具，勿刪輸入。

### 9. 錄帶順序照抄範例，日數和字幕都可能錯

**問題**　範例先寫日數再通知策略，跨日那一步可能慢一筆。另有些現成 Bot 會自己送操作，不會自動進影片帶。主角名字欄已修好，試玩策略寫入的台詞仍有拉斐爾和里斯本。

**證據**　`tools/video-tape-example/Program.cs` 20–22、25–42、48–51。遊戲 `src/Uw4.Bot/Video/TrialPolicy.cs` 70–92、181–199、251–256，`Harness/BotSession.cs` 75–97、186–221、251–259，`Video/TrialOp.cs` 6–31。`src/Uw4.Godot.Verification/VideoDriver.cs` 348–349、379–381、500–538 另讀帶頭和字幕。AY 33–45 是修正前的紀錄。

**建議貼到範例 README**

> 正式局只經同一個 `TrialDriver` 送操作。標題選新遊戲、李華梅、決定，預設依次是 `ChooseMenuItem(1)`、`ChooseMenuItem(3)`、`ChooseMenuItem(0)`。劇情等翻頁送 `AdvanceDialog`，一般對話用 `Dismiss`，是非題用 `YesNo`，海上需先推鏡頭時用 `SeaStep`。既有 Bot 的 `TrySubmit/TryAnswer` 會直接操作，別在錄帶外另送一次。
>
> 每筆先 `r = driver.Execute(op)`，再 `policy.Observe(op, r.Ok, r.Reason)`。自寫策略若沒代記，改呼叫 `bs.ObserveExternal(op.Kind.ToString(), r.Ok, r.Reason)`，兩者擇一。最後才填 `r.Day = bs.ElapsedDays`、補該筆簽章並寫帶。正式局也可直接依操作後的 `r.Tick / 48` 填日數。只沿用範例的錄製方式，主角名、目的港、目標和停止原因都由自己的路線產生。

### 10. 三個分支可能鎖同一版，卻交出不同資料指紋或錯版號

**問題**　範例把 `06e47e74` 寫死，摘要範本又把中文註解塞進版號。同一份 JSON 換行變了就會換指紋。無頭重播不查這兩欄，Godot 對資料不同也只警告。更新 main 不會自動更新各分支，更不會同步 Claude 線。

**證據**　README 85–91、119–123，範例 `Program.cs` 15–17，SUBMISSION 22–23。遊戲 `src/Uw4.Bot/Video/VideoTape.cs` 80–95 讀 `data/` 第一層所有檔案和 `saves/newgame_3.json` 的原始位元組。`Program.cs` 234–246 內建版號也只取短碼。`src/Uw4.Godot.Verification/VideoDriver.cs` 132–157。用同一算法比對 132 檔，Git 原檔是 `8f495a4803c97ec0fa1136b9`，目前 Windows 檔案是 `1c2b69506dedbb4c444f6391`。有 128 檔只差換行，`git ls-files --eol -- saves/newgame_3.json` 顯示 `i/lf w/crlf`。`git diff --stat 06e47e74 e63c7e74` 只差李華梅文件和 Godot 驅動器，舊實測仍可參考。

**建議貼到 README 版本段和 SUBMISSION**

> 兩條線共用本輪的規則版本、遊戲完整 commit、主角及資料指紋。正式產帶和驗收都用乾淨目錄，第一次 checkout 前設 `core.autocrlf=false`，不要把輸出寫進 `data/`。本輪李華梅的 `VideoTape.DataFingerprint(gameRoot, 3)` 應為 `8f495a4803c97ec0fa1136b9`。若不同先核對換行和額外檔，勿手改帶頭。
>
> 帶頭 `commit` 和摘要 `game_repo_commit` 都填遊戲庫 `git rev-parse HEAD` 得到的 40 碼純字串，`data_fingerprint` 照抄實算的帶頭 `data`。另記 `rules_commit` 為本輪指定的 `uw4-algo` 規則提交。主人換版時同步通知三分支與 Claude，註明哪一輪起生效。舊作留舊榜，轉新榜須在新版從標題重送輸入、重產帶並重新驗收。只在同輪、同主角、同 A 或 B 組內排名。

### 11. 交的是 gzip，重播器只收解開的文字檔

**問題**　直接傳 `.gz` 進重播器會失敗。把輸出檔取名 `.gz` 也不會自動壓縮。程式還會在帶子旁邊寫檔，若該處唯讀會在最後一步失敗。

**證據**　SUBMISSION 38–43，遊戲 `src/Uw4.Bot/Video/VideoTape.cs` 175–190、196–214 用文字讀寫。`Program.cs` 212–221 另寫 `.selfreplay.txt`。Godot `VideoDriver.cs` 125 共用 `TapeFile.Load`。`docs/tas/dot_replays_README.md` 3、13–14 的伍丁帶連結與指令也只在遊戲庫的原位置有效。

**建議貼到 SUBMISSION 第一節**

> 先寫完並關閉 `run.tape.jsonl`，用 `gzip -c run.tape.jsonl > run.tape.jsonl.gz` 壓縮。交件前從實際要交的壓縮檔解回可寫目錄做最後一次驗收。以下 Bash 接在兩庫已下載、遊戲版號已鎖定的步驟後，從交件資料夾執行，`game` 是遊戲庫絕對路徑。
>
> ```bash
> set -eu
> work=$(mktemp -d)
> gzip -dc run.tape.jsonl.gz > "$work/run.tape.jsonl"
> dotnet run --project "$game/src/Uw4.Bot" -c Release -- video-tape --replay "$work/run.tape.jsonl"
> cp "$work/run.tape.selfreplay.txt" headless_replay.txt
> ```
>
> `headless_replay.txt` 收上述程式產生的報告。結束碼須為 0、`total`、`matched` 和摘要 `ops` 相等、`first_diff=none`、`end_ok=True`。主人用同一份解開的 JSONL 播 Godot。想看伍丁舊例，從遊戲庫的 `docs/dot-tas/replays/README.md` 找旁邊的 `.gz`，在遊戲庫根目錄執行該文件的命令。伍丁的 `uw4-action-tape/1` 才用 `tape-replay`，不要改檔名充當影片帶。

### 12. 主人端有兩道播放上限，短片通過仍可能錄不到完整片尾

**問題**　整片預設上限 40,000 格，30 fps 約 22 分鐘。另一個限制更容易漏掉。畫面連續 900 格還在忙，驅動器會繼續取下一筆。若正好已到帶尾，可能只留 75 格就退出。拉高整片上限也無法單獨解決這件事。

**證據**　遊戲 `src/Uw4.Godot.Verification/VideoDriver.cs` 103–110、116–120、187–223、249–277、595–602、635–681。結果 JSON 的 `exitCode` 在最後改判前已經寫出，重播模式 `days` 也可能是空值。`assets/eva/013.json` 8 的 `last_frame` 為 4439，`src/Uw4.Godot/Scripts/Layers/EventPresenter.cs` 39、164、259、331–352 以 4,440 × 0.033 秒播放，原速約 146.5 秒。AY 8–13 只到第 9 天。這是靜態查到的風險，尚未用完整片尾實播。

**建議貼到主人端驗收說明**

> 主人用含驗證程式的 Godot 4.7.2 .NET Debug 播放。用 `--uw4-video-out` 指定本次專用的空目錄，驅動器會先刪除同名的測試存檔子目錄。按全帶長度提高 `--uw4-video-max-frames`，保留 `--uw4-video-sig every` 逐步簽章。先拿李華梅結局測片尾，確認名單播完、回標題才退出。若 900 格逾時造成提前收尾，由主人端維護者讓帶尾等到片尾播放完成，超時明確報錯。機器人不用改錄影器，也不要塞假操作拖時間。
>
> 收件先看實際程序結束碼 0，再查 `result_*.json` 的 `hero=3`、`proofsHeld=7`、`matched=compared=tapeOps=ops`、`firstDiff=null`、`endSigOk=true`、`unexpectedOps=0`，尾簽章對上無頭報告，快轉筆數對上 `dice_ops`。用重播世界時計排名。若無頭通過但畫面被截，先列「待補錄」，分清錄影工具問題和操作帶偏差再處理。

### 13. 舊紅線和人類「最快路線」會把搜尋帶回慢路

**問題**　README 已提醒人類通常慢，卻仍把 A 寫成「照正常攻略玩法」、把 70 步叫做「最快」。照這些文字限制搜尋，會直接砍掉預看、分岔、提早出海、停戰和跨區威壓。70 步只數攻略列了幾件事，沒有量過完賽天數。

**證據**　README 10、51–57、69、125–135。禁止預看或要求多種子的文字仍在 `docs/reference/A_機制公式.md` 4、433，`AO_卡丁車RL參考.md` 42–45，`S_開源調查.md` 47、69，AT 45–49、170，AT2 26–35、64。`PLAYBOOK.md` 1–9、31、99、148–151、203、222，`guides/3_華梅.md` 37、47、97、337–339，`docs/reference/L_主人經驗.md` 4、13–21、29–33。遊戲 `data/event_all_triggers_3.json` 110 的 E108 有二選一條件，另見 `docs/dot-tas/LI_HUAMEI.md` 27。

**建議貼到 README 最前面及上述舊文件頁首**

> 本輪規則以 README 第二節為準，必交項目以 SUBMISSION 第一節為準。舊文的禁止看骰、禁止副本試跑、多種子盲測、十年合格線、等算力與指定演算法全部作廢。舊文提及的本機檔、Colab、其他倉庫和過往分工都不是開工前提。
>
> A 限制的是玩家能不能照做，路線完全自由。人類玩法通常慢，照抄就很難超過人類。攻略 105 步與 70 步只供查線索。不要預設先賺兩年、存 200 萬、湊五艘大船、每港買滿、先打來島或只准滅國。先看遊戲真正要求什麼，拿實際完賽天數挑最快的一局。顧問的 1,680／1,080 天也不是下限或達標線。

### 14. 勢力、證的位置和事件前置有互相衝突的說法

**問題**　把劇情前的 398 當成接手後的東亞勢力，會低估補分成本。一直換種子賭證的位置、強制多停一港、把攻略寫的操作當硬條件，都可能白花時間。

**證據**　AW 38、42、135–141 與 AX 38、87、155、227–235，`docs/HERO_STARTING_STATES.md` 44，`guides/3_華梅.md` 18、32、54、106，`docs/UW4_GAME_REFERENCE.md` 40–41、145–146。遊戲 `saves/newgame_3.json` 15953–15961，`data/event_all_scripts_3.json` 37 的 i70–72，`src/Uw4.Core/Events/EventWorldEffects.cs` 462–465、`Rules/TownShareRules.cs` 448–460。`Flow/TitleFlow.cs` 152–169 只見重算物價，沒看到重抽七證。遊戲 `src/Uw4.Bot/Program.cs` 44–53、`Quest/LiveEventRadar.cs` 49–60、819–836 可查前置與缺項。

**建議貼到 AW 第 2 節，並從 README 連到這段**

> 398 是李家劇情前的東亞勢力。E35 扣杭州 40、10 和沂州 5 點股，依公式推算剩 175，請在開場結束、首次可操作的杭州街道讀 `s.World.Forces[s.World.PlayerForceId].SeaAreaInfluence[5]` 確認。七證位置先讀該局 `s.World.Items[148..155]` 各件的 `PosX/PosY`，取得情報後才可搜。不要假定換種子一定換位置。
>
> 從遊戲庫執行 `dotnet run --project src/Uw4.Bot -c Release -- deps 3 56`，末碼可改成 108、105、34、93。先找前置，再對 `data/event_all_triggers_3.json` 的地點、禁止條件、條件分組和 `or_clauses`，最後看 `data/event_all_scripts_3.json` 同一 `event_number` 的分支與實得結果。這份華梅表的前置編號從 0 算，E56 的 `[53]` 指 E54。七證齊可先直接回杭州試 E54 → E56，不必預排 E55 或多停別港。
>
> 想查目前缺什麼，在新遊戲已啟動後建 `var radar = new LiveEventRadar(new GameKnowledge(data.DataDir, data.SavesDir), bs, 3);`，查 `radar.ExplainUnmet(radar.Graph.ByEvent[108])`。對照 `s.EventScans`、`s.SkippedEvents`、`s.UndecidedEvents` 和 `s.EventRecordState(108).Completed`。靜態依賴和雷達只供找線索。休達從 E106 出港記日，回程 E93 看日期差 ≤30 和旗標 33，不能只看「播過 E93」。

### 15. 骰序工具能用，但不會自己預測李華梅的劇情

**問題**　複製到 `docs/tas/` 的說明寫「在此目錄執行」，該處沒有專案。伍丁的港口耗骰數只適用當時的選單、獎池和流行。把現在的下一骰當成出港或靠港那一骰，會挑錯候選。

**證據**　`docs/tas/dot_tools_dot-tas-rng_README.md` 3–17。遊戲 `tools/dot-tas-rng/Program.cs` 3–29、43–65，`src/Uw4.Core/Original/GameRng.cs` 51–74、`Flow/GameSession.cs` 54–82，`Events/EventConditions.cs` 55–60、`EventTriggerSpec.cs` 30–43，`data/event_all_triggers_3.json` 36、107。

**建議貼到 README 工具段**

> 從遊戲根目錄執行 `dotnet run --project tools/dot-tas-rng -c Release -- treat 2388204828 stocked`。這只是示例。把數字換成廣場選單當下的 `s.World.RngState` 十進位值。`prize` 試店主抽獎，`treat` 依有獎池、空池、同類流行選 `stocked/empty/trend`，真正請酒問句再讀一次，用 `pay` 驗。中途出獎、遇劇情或換港重算。批量搜尋可在自己分支用工具第 3–4 行的算式算局部變數，別在遊戲世界上直接呼叫 `NextRand`，它會動到骰子。
>
> 劇情另驗。E105 在小海域 15 出港掃描，需 E263 完成、E264 和 E265 未完成、人物 25 和 20 在隊，擲 1,000 得 0～70。E34 在小海域 19 答應靠港、換成鎮上畫面前掃描，需 E298 完成、E29 未完成，擲 1,000 得 0～100。從能改操作的位置分岔，連同中間進出設施、航行與事件一起重送，看是否真的觸發並拿到後續物品。不要因攻略寫「一定手航」就刪掉其他能走到同一檢查點的候選。

### 16. 三個分支沒有固定交件位置，只報分支名也找不回當時的作品

**問題**　分支只有一個例名，資料夾只含日期、組別和天數。同日提交、完賽天數一樣的兩次修訂可能蓋掉上一局。只給會移動的分支名，主人可能抓錯帶，事後也難以找回當時的演算法。

**證據**　README 4、75–81、119–123，SUBMISSION 8–10、31–32、43。AW 171–182 仍寫由 Claude 實作。正式成績和分段實驗也沒有分開存放的說明。

**建議貼到 README 第五節**

> 三台各用自己的代號，例如 `bot01`、`bot02`、`bot03`，從同一份規則開 `<代號>/huamei-a` 或 `<代號>/huamei-b`，兩組都做就分開交。演算法原始碼與依賴留在自己分支。共用規則、資料更正交主人更新 main 並同步 Claude 線。只有分段成果時標「未完賽」，附最後達成的事件、總刻和下一個卡點，不填正式成績。
>
> 正式作品放 `submissions/20261215_B_50071_bot01_r1/`，依次是日期、組別、總刻、作者、修訂號。交件訊息列倉庫、分支、已推送的完整交件 commit 和資料夾。重現指令從抓這兩個倉庫的指定版本開始，依序建置、解壓、重播。重現指重播已交的最快局，不用重跑整輪搜尋。主人按交件 commit 驗收，通過再決定採用哪些成果。main 只放共用需求和資料。

## 小問題

### 17. 地圖與航線本來就有，缺的是從舊檔名指回現成入口

**問題**　`ports.json`、`route_px.json`、`influence_towns.json` 並未隨兩庫交付。照舊筆記找會浪費時間。原始海圖和 Bot 加工後的地圖用相反的 0、2，也容易讀反。

**證據**　`docs/reference/A_機制公式.md` 6、158、373、396–400、461–471，`docs/UW4_GAME_REFERENCE.md` 62、76–82。兩庫 `git ls-tree -r --name-only` 均無上述三檔。遊戲 `src/Uw4.Core/Sailing/SeaChart.cs` 5–21、`Text/GameTexts.cs` 269–275，`src/Uw4.Bot/Nav/PassMap.cs` 6–11、31–47、74、138，`RouteDistance.cs` 8–34。

**建議取代舊文第 6 行，README 第三節加上資料索引連結**

> 資料入口看本庫 `docs/UW4_GAME_REFERENCE.md` 第三節。舊筆記的三份衍生表未附，不必等。遊戲庫 `data/town_statics.json` 看港口出海點，`supply_villages.json` 看村，`sail_routes.json` 看自航連線，`climate_zones.bin` 和 `ocean_currents.bin` 看風帶、洋流。估港距用 `RouteDistance.Pixels(s.World, data.Texts.SailRoutes, a, b)`，沒有連線時會回傳直線的 1.5 倍，不代表能自航。手動繞陸可用 `PassMap.Shared(bs.Queries.For(s.World).Sailing).FindPath(x1,y1,x2,y2)`，輸入世界像素。`world_cellclass.bin` 每格 16 像素，2,500 × 1,250 格，東西相接，0 海、1 沿岸、2 陸。`PassMap.Level` 則是 0 陸、1 近岸、2 開闊水面。最後用實際靠港總刻選路。

### 18. 推骰紀錄同時寫「建議」和「必寫」，字卡也要求過重

**問題**　同一份資料可能要做兩次。點一次店主可能有兩筆輸入，額外消耗的亂數又是另一個數字。快轉時觀眾根本看不到每一筆台詞。範例若拿來試 A 的零次推骰，空清單取最後一筆就會失敗。

**證據**　README 121–122，SUBMISSION 8、45–52、84–88。遊戲 `src/Uw4.Godot.Verification/VideoDriver.cs` 359–381、410–413 顯示整段筆數與最後目標。`tools/video-tape-example/Program.cs` 28–39 的 `seg[^1]` 沒檢查空清單。

**建議貼到 SUBMISSION，取代第 84 行的必寫字樣**

> `dice_log.csv` 兩版都選交，可由帶子按連續推骰段匯出。`ops` 是全部 op 筆數，`dice_ops` 是 `phase` 恰為「推骰」的 op 筆數，含關對話。另列的「點擊次數」只算實際點擊，不能拿來當抽獎命中次數。每筆仍有 `phase/goal/doing`，可套用繁中句型。重複航行可沿用同一目標，推骰段末寫清要換到什麼結果。出獎、實收、正式劇情、航行和交戰保留正常畫面。只對入選帶整理字幕。
>
> 範例只示範有點擊的測試帶。要試 0 次時略過整段推骰和段尾簽章。若要求點擊但未進廣場或被拒，回報畫面與步號並停止該次測試。
