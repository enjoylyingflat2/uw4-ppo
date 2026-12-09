# UW4 最快通關｜Codex 第二輪提案

**先做伍丁。讓合規手寫策略、純模仿、PPO 和 Dot 使用同一個執行器，再用未見種子量出策略差異。** 首版用合法前綴做交棒課程，以固定語意的單頭動作訓練 MaskablePPO。開訓前先用一條合規全通帶驗證裁判和錄影。伍丁全局跑通並完成成效判讀後，再移植拉斐爾。

程式查證依本機 `1783418` 與可見工作樹，Bot 層已有未提交改動。本文沒有執行新版、重播或訓練。下列局數、吞吐與速度門檻是開工規格或估算。歷史紀錄只供診斷，Dot 已撤銷用過主局亂數預檢的 5,902 天與 199 段劇情。 [Dot 結果](</D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md>) · [Dot 修正聲明](</D:/UW4_GAME/artifacts/discuss_rl/資料/Gemini_審查與Dot回覆.md>)

## 1. 方法選擇

1. **同意** Opus 用 BC 暖機、老師先走一段再交棒，並用新執行器上的手寫老師拆帳。也同意 Neon 把低階操作留給共用規則。現有 Bot 已在 `Evaluate` 呼叫 `Choose`，候選排序有事件優先級和固定加減分。這是可替換的策略層，但原本選出的每個目標仍須對得到新介面的合法候選。 [QuestPlayer.cs:589](/D:/UW4_GAME/src/Uw4.Bot/Quest/QuestPlayer.cs:589) · [QuestPlayer.cs:619](/D:/UW4_GAME/src/Uw4.Bot/Quest/QuestPlayer.cs:619) · [QuestPlayer.cs:903](/D:/UW4_GAME/src/Uw4.Bot/Quest/QuestPlayer.cs:903)
2. **反對** Neon 用其他遊戲的論文推定 UW4 需要 3,000～7,000 局，也反對 Opus 先判定 Go-Explore 遇到未見種子必敗。Go-Explore 原論文包含處理隨機性的做法。CivRealm 則顯示小任務能學、完整遊戲仍難。Dot 的兩次重排只淘汰了那兩種優先規則，證明不了搜尋本身無效。 [Go-Explore](https://arxiv.org/abs/2004.12919) · [CivRealm](https://arxiv.org/abs/2401.10568)
3. **R1 漏掉** Opus 把交棒當成回傳控制權的明確邊界，也把交叉熵模仿後的自動調參留作具體對照。Neon 則提出對固定難關留多條可返回的前綴。我原本列了短課程，沒說清楚何時用哪一種。
4. **最終立場** 先做合法老師 → 遮罩 BC → JSRL → 完整開局 MaskablePPO。純 RL 只跑短開局消融。單證卡關才建前綴庫，簡單靜態估價可產生候選，首版不做廣分支搜尋或學世界模型。全局停損後可用 CEM 調少量權重，影片稱為自動調參。PyPI 已確認 SB3 和 `sb3-contrib` 都有 2.9.2，兩者要求 Python ≥3.10，Colab 冒煙通過後鎖實際安裝版本。 [JSRL](https://proceedings.mlr.press/v202/uchendu23a.html) · [PPO](https://arxiv.org/abs/1707.06347) · [SB3](https://pypi.org/project/stable-baselines3/2.9.2/) · [sb3-contrib](https://pypi.org/project/sb3-contrib/2.9.2/) · [CEM 作者教程](https://research.utwente.nl/en/publications/a-tutorial-on-the-cross-entropy-method/)

## 2. 底層執行器先修什麼

1. **同意** Neon 先修甲板、配裝和商用改造，也同意 Opus 把主線人物留隊做成共用約束。Core 已有配置頁。交易頁未登錄時優先排測量室，登錄後則按當前旗艦房型和人物資格重新套用。Bot 現有路徑主要是補空艙，改造規劃也先篩大型船。 [DeckRules.cs:71](/D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs:71) · [DeckRules.cs:391](/D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs:391) · [PortManager.cs:1431](/D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.cs:1431) · [PortManager.Refit.cs:101](/D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Refit.cs:101)
2. **反對** Opus 用艙位陣列等於登錄值、核心職位填得更多來判斷切頁成功。換船可改變對應格，同一戰鬥配置也可能犧牲交易職位。也反對 Neon 優先把未配置的人暫塞空艙再穿裝。Core 的甲板「一覽」會列出可配艙的同伴，包含未上艙者，並接受選人換裝。應先驗這條既有路徑。 [DeckRules.cs:153](/D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs:153) · [DeckRules.cs:402](/D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs:402) · [DeckFlow.cs:137](/D:/UW4_GAME/src/Uw4.Core/Flow/DeckFlow.cs:137) · [DeckFlow.cs:428](/D:/UW4_GAME/src/Uw4.Core/Flow/DeckFlow.cs:428)
3. **R1 漏掉** Neon 指出的自動配艙可能在合法按頁後擲骰，以及 Opus 把「登錄自訂頁」做成可重用操作的提議。可用帶資格限制的最大權重指派產生目標，再檢查實際按鍵順序能否交換到位。換下來的人會留在手上，局部成功也要回報真實艙位。 [DeckRules.cs:297](/D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs:297) · [DeckRules.cs:497](/D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs:497) · [線性指派問題](https://docs.scipy.org/doc/scipy/reference/generated/scipy.optimize.linear_sum_assignment.html)
4. **最終立場** 每條指令帶目標 ID，回報完成、部分完成、阻塞、中斷或失敗，以及耗日、接受步數、狀態差和帶號。已結算的部分保留，重送同一改造目標若已達成就回報完成，避免再付款。

| 優先 | 指令 | 完成條件與決策權 |
|---|---|---|
| P0 | 切頁、登錄、指定人員、互換 | 核對頁面、房型、人物及手上無人。規則處理合法手序，策略選配置與時機。 |
| P0 | 買裝、穿脫、替換、招募 | 核對持有、實穿、有效能力和人物是否在主艦隊。策略選購買或招募，規則配裝與保護仍有依賴的人。 |
| P0 | 買船、換旗艦、改貨艙／帆／戰艦 | 核對型號、交付地點、船況、貨物、扣款及工期。策略可維持現況。伍丁開局已是 5／4／1 貨艙，四改五先比較回本。 [開局存檔](/D:/UW4_GAME/saves/newgame_5.json) · [RemodelSession.cs:187](/D:/UW4_GAME/src/Uw4.Core/Rules/RemodelSession.cs:187) · [ShipyardRules.cs:559](/D:/UW4_GAME/src/Uw4.Core/Rules/ShipyardRules.cs:559) |
| P0 | 買賣貨、單腿跑商、航行、補給、維修 | 買賣核對實結算與留貨格，航行核對指定目的地。策略選航線與是否續跑，規則管舵、海況和緊急補給。自動航行另核對兩職位、航路、份額、水糧。 [TradeCartRules.cs:420](/D:/UW4_GAME/src/Uw4.Core/Rules/TradeCartRules.cs:420) · [PierFlow.cs:222](/D:/UW4_GAME/src/Uw4.Core/Flow/PierFlow.cs:222) |
| P0 | 訪設施、事件選項、海搜、返航 | 抵港、事件完成、取得指定物品各自核對。策略選前置與有代價的分支，規則處理普通對話。 |
| P1 | 簽約、商／軍投、攻港、獵艦 | 核對份額、區域勢力、開城、戰果與滅亡各項。策略選對象與開戰時機，規則打仗及緊急撤退。 [InvestmentRules.cs:59](/D:/UW4_GAME/src/Uw4.Core/Rules/InvestmentRules.cs:59) · [NavalBattleRules.Siege.cs:94](/D:/UW4_GAME/src/Uw4.Core/Rules/NavalBattleRules.Siege.cs:94) |
| P1 | 威壓、停戰、地方艦隊成立與召回 | 核對寄件、回信、結果及編組。威壓有本區證和說明力門檻，地方艦隊另核對提督、船、保證金。策略選是否做，規則辦理。 [SchemeRules.cs:246](/D:/UW4_GAME/src/Uw4.Core/Rules/SchemeRules.cs:246) · [ProxyFleetRules.cs:68](/D:/UW4_GAME/src/Uw4.Core/Rules/ProxyFleetRules.cs:68) |

## 3. 環境介面

1. **同意** Neon 固定槽位語意，也同意 Opus 讓港內安全點成為主要決策點。開場結束、宏動作完成、遇到阻塞、取證、重大分支或承諾被打斷時交回。首輪預估正常局 150～400 次、慢局可超過 600 次，先以老師量 P50／P95。45 日是檢查承諾的預設期限，遇到必須先完成的合法輸入就等下一個可交棒點。 `Run()` 目前包整局，`OneStep()` 私有。 [BasePlayer.cs:113](/D:/UW4_GAME/src/Uw4.Bot/Player/BasePlayer.cs:113)
2. **反對** Opus 首版 `MultiDiscrete([48,4,3])`。套件為各維獨立取樣、獨立遮罩，不能直接排除跨維組合。例如改造先用掉投資現金，兩項各自合法，合做卻執行不了。也反對 Neon 在全空時硬開交易，因為交易可能確實無路。收回我 R1 起步就用 96 槽、自訂候選評分網路的建議。 [MaskablePPO 分布原始碼](https://raw.githubusercontent.com/Stable-Baselines-Team/stable-baselines3-contrib/v2.9.2/sb3_contrib/common/maskable/distributions.py)
3. **R1 漏掉** Neon 用歷史局的葉子選擇和出港量校準步數，也漏了 Opus 用「距上次取證」「近 90 天淨日利」觀察停滯。兩者都加進首版量測。觀察另含時鐘與剩餘額度、所在港與天候、船況和職位、資金缺口、七區證與信物、人物留隊、文書等待，以及候選價格、航日、缺口和名義機率。
4. **最終立場** 用 `Discrete(56)` 起步。0–5 為補給、修理、撤離、繼續、等一日、結局返航。6–19 每區兩個前置欄，保留有意義的替代路徑。20–26 每區取證，27–33 每區勢力操作，34–39 為招募與甲板，40–47 為交易、採買及船裝，48–55 為戰役、外交、地方艦隊及劇情選項。欄位用途固定，目標 ID 與參數隨觀察公開。只遮確定不能開始的動作。逐步核對 `decision_id`，全空且仍可操作算環境錯誤。並行環境實作自己的 `action_masks()`，驗證用支援遮罩的評估入口。 [MaskablePPO 官方文件](https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html) · [動作遮罩論文](https://arxiv.org/abs/2006.14171)

獎勵首版用 `γ=1`、`λ=0.95`。每步扣 `Δ整日/H + ε×Δ合法步`，按累積 tick 轉整日後相減，`ε=1/[H(S+1)]`，`H`、`S` 為該課程的日／步上限。加上 `Φ(s')−Φ(s)`，潛勢只含持證和必要進度，真正局末歸零。成功加 2，正式失敗補差使扣除塑形後的總回報固定為 −1，免得靠早死省分。單局回報可提供學習訊號，模型放行仍看完賽率和配對成績。Neon 的步級折扣會讓同一趟跨洋因切成幾步而改變價值，原表的未折扣合計也不能用來保證早死劣於跑到上限。若訓練不穩，先做固定折扣消融。要試按耗日折扣，須同步修改回報、GAE 和截斷 bootstrap。正式日／步上限是有剩餘量觀察的終止，外部牆鐘是截斷，程序崩潰且拿不到可信最後觀測時丟棄受損樣本。 [Calendar.cs:43](/D:/UW4_GAME/src/Uw4.Core/Time/Calendar.cs:43) · [潛勢塑形](https://people.eecs.berkeley.edu/~pabbeel/cs287-fa09/readings/NgHaradaRussell-shaping-ICML1999.pdf) · [GAE](https://arxiv.org/abs/1506.02438) · [SB3 回報原始碼](https://raw.githubusercontent.com/DLR-RM/stable-baselines3/v2.9.2/stable_baselines3/common/buffers.py) · [Gymnasium 時限](https://gymnasium.farama.org/tutorials/gymnasium_basics/handling_time_limits/)

## 4. 先驗知識與課程

1. **同意** Neon 用多種合法示範覆蓋區域順序、投資和改船時機，也同意 Opus 用老師實走的前綴交棒。保留伍丁非洲攻港與遺跡的破局課、地中海 E12／E112 的替代分支、E226 的謝爾留隊，以及七證後返航課。 [伍丁觸發資料](/D:/UW4_GAME/data/event_all_triggers_5.json) · [伍丁劇本](/D:/UW4_GAME/data/event_all_scripts_5.json)
2. **反對** Neon 以全通局為主要收錄條件，也反對 Opus 預排三輪各 64 局 DAgger。只收順局容易把便宜而幸運的打法當成老師偏好，固定補標局數也可能浪費在執行器尚有缺口的情境。另反對把老師第 95 百分位的決策數直接當交棒點，短局可能在交棒前已完賽。
3. **R1 漏掉** Neon 把開局、單區、收尾及全局設定成不同抽樣比例，Opus 提出用老師選擇做事後反事實重播。前者補了難度銜接，後者能解釋某一個合法選擇的後果。我不採用固定「三處各省 30 天」作門檻，因為分歧之後的事件與反應也會一起變。
4. **最終立場** 示範收成功、昂貴但能解題、以及偏航後恢復的片段，按種子和前綴家族分組。交棒從實際 6/7、單證硬門檻和早期資金點取樣，首批保留 20% 真開局，末期升到 100%。老師在模型常到達、且原候選可執行的訓練狀態補標一輪。影片說清事件圖、全圖觀測、答題與微操先驗。PPO 達到配對門檻才可說試錯學出的策略有增益。 [JSRL](https://proceedings.mlr.press/v202/uchendu23a.html) · [DAgger](https://proceedings.mlr.press/v15/ross11a.html)

## 5. 環境驗收與作弊審查

1. **同意** Neon 封鎖 `StageSeaSituation`、兩種 `Stage*Seed` 和 `BeginRngStep`，也同意 Opus 加入查詢期間零寫入守衛。`LiveEventState.Check/Evaluate` 會求值後還原 RNG，設施預檢同樣先 `Check` 再還原。單看前後雜湊會漏過這條資訊路徑。 [LiveEventState.cs:83](/D:/UW4_GAME/src/Uw4.Bot/Quest/LiveEventState.cs:83) · [EventEngine.Trigger.cs:18](/D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.Trigger.cs:18) · [GameSession.cs:192](/D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs:192) · [GameSession.cs:312](/D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs:312)
2. **反對** Opus 把含類別 0 的條件池直接解成 `p/1000`。Core 會分辨小於、等於、大於，還有結果群組與短路 OR。Neon 的單條均勻骰公式適合作名義估計，Core 實際從 15 位元值做 `% n`，也無法把整個條件池當成獨立同分布的精確機率。解析不全就回未知，實際結算由 Core 處理。 [EventConditions.cs:49](/D:/UW4_GAME/src/Uw4.Core/Events/EventConditions.cs:49) · [EventEngine.Trigger.cs:120](/D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.Trigger.cs:120) · [GameRng.cs:69](/D:/UW4_GAME/src/Uw4.Core/Original/GameRng.cs:69)
3. **R1 漏掉** Opus 的雙向跨平台重播門檻，以及 Neon 指出的公開 `SelectBattleTarget` 是考卷路徑。Core 能接受它，也確實共用若干選敵攔截，但直接送出可能省去正常選單動作。同日要比步數，合法性和步數必須一起驗。 [NavalBattleFlow.Declare.cs:92](/D:/UW4_GAME/src/Uw4.Core/Flow/NavalBattleFlow.Declare.cs:92) · [OceanFlow.cs:184](/D:/UW4_GAME/src/Uw4.Core/Flow/OceanFlow.cs:184)
4. **最終立場** 正式選敵走正常選單。複合 `SailStep` 要與玩家輸入逐步對照，能在插播處停下、可正規化計步才開放。現有 `Steps` 連拒絕也會加，裁判另算規格定義的合法步。現有帶的舊雜湊與 `EndingRequested` 可做回歸，新驗收還要獨立取得七證、官方 cue 與世界世代。 [OceanFlow.cs:109](/D:/UW4_GAME/src/Uw4.Core/Flow/OceanFlow.cs:109) · [BotSession.cs:186](/D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs:186) · [ActionTape.cs:161](/D:/UW4_GAME/src/Uw4.Bot/Harness/ActionTape.cs:161) · [TapeReplay.cs:74](/D:/UW4_GAME/src/Uw4.Bot/Harness/TapeReplay.cs:74)

| 開訓閘門 | 通過標準 |
|---|---|
| 決定論 | 8 卷帶在新程序、單開及平行重播，開始、宏邊界、結尾的規則與事件進度簽章零差。Windows／Linux 雙向驗證報首個分歧。若只有凍結 Linux 可一致，正式裁判用該 Linux，錄影端仍須獨立過第 9 題。 |
| 腳本等價 | 同一合規腳本直跑與經環境各 8 局，正規化操作與接受結果逐筆一致。容器路徑、時間戳等中繼資料不參與等價判定。 |
| 隨機及常數對照 | 32 局合法隨機，加每類代表性常數策略，零當機或流程卡死。每項 P0 有陽性案例。隨機通關偏高時查巨集代做了哪些決策，通關率本身不裁定漏洞。 |
| 亂數隔離 | 100 個離線局面各替換 8 個 RNG 值，觀察、候選、遮罩、評分及固定策略亂數下的選擇逐位元一致。查詢換序不改主局。策略程序拿不到 seed、未來排程、帶或快照。靜態與執行期檢查均零禁用呼叫。 |
| 漏洞與完賽 | 一萬筆邊界或故障案例，包含買賣刷分、零日循環、過期索引、重複扣款、載檔、跨上限及假結局。零錯誤放行。必有一條合規伍丁全通帶，七證、E114 的 `Begin→End`、旗標、世代及重播全部吻合。 |

## 6. Colab 算力與續跑

1. **同意** Neon 和 Opus 先走 CPU、以 7 個環境起跑。Neon 指出了可量測的診斷成本。入港及週期檢查會做 JSON 往返，關閉招牌診斷會掃設施。批次 `QuestRunner` 還指定 256 MiB 執行緒堆疊大小，這個數字不能當常駐記憶體。 [BasePlayer.cs:362](/D:/UW4_GAME/src/Uw4.Bot/Player/BasePlayer.cs:362) · [InvariantOracle.cs:44](/D:/UW4_GAME/src/Uw4.Bot/Harness/InvariantOracle.cs:44) · [InvariantOracle.cs:149](/D:/UW4_GAME/src/Uw4.Bot/Harness/InvariantOracle.cs:149) · [QuestRunner.cs:183](/D:/UW4_GAME/src/Uw4.Bot/Quest/QuestRunner.cs:183)
2. **反對** Neon 在剖析前宣稱 19 秒大多可回收、能到 12～18 秒，也反對 Opus 先定每小時至少 300 完整局等值。8 局／90 秒是約 320 局／小時的既有量測換算，還沒有估到訓練、IPC、驗證和慢 worker 的等候。向量環境會自動重開單局，仍有逐批等待。 [SB3 向量環境](https://stable-baselines3.readthedocs.io/en/master/guide/vec_envs.html)
3. **R1 漏掉** Neon 提出的逐步字串配置與堆疊檢查，以及 Opus 先隔離 Linux／Windows 分歧的排序。也應把 Colab 首日實際可用資源記下來。官方說資源不保證，並禁止用多帳號繞過用量限制。單帳號預算先成立，第二帳號有獨立可用配額時再做獨立起跑或驗證。 [BotSession.cs:236](/D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs:236) · [Colab FAQ](https://research.google.com/colaboratory/faq.html)
4. **最終立場** 用 .NET 10 `linux-x64` 自含包和常駐 C# 子程序跑 JSONL。隨包帶資源、資料、開局和事件狀態指紋。6／7／8 個環境跑同負載，報局等值、宏步／秒、RSS 和最慢宏步 P95。暫按每帳號小時 120～240 局等值排程。半天剖析事件掃描、導航、序列化及診斷，固定負載提升 ≥20% 且同帶不變才合入。保留合規守衛。先跑 CPU，反向傳播達整輪 25% 才測可用 GPU。 [Program.cs:246](/D:/UW4_GAME/src/Uw4.Bot/Program.cs:246) · [.NET 發布文件](https://learn.microsoft.com/en-us/dotnet/core/deploying/)

課程先重走合法前綴。`CanSave` 的含義包括港內及部分正常航海待機，`SnapshotWorld()` 只複製世界。快照若要加速，先限港內，驗 10 個狀態各 5 條相同後綴，連同事件進度、等待點及執行器暫態逐步零差才啟用。每次更新作本機檢查點，10 分鐘內上傳已完成的一份。保存權重、優化器、正規化、訓練 RNG、課程與種子游標。Drive 用版本目錄與校驗後的 manifest，重連選最後完整版本，作廢未提交的 rollout，以批次 ID 去重。 [BotSession.cs:317](/D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs:317) · [GameSession.cs:240](/D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs:240) · [GameSession.cs:364](/D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs:364)

## 7. 訓練階段與停損

1. **同意** Neon 把首證日和各課程成功率列為早期訊號，也同意 Opus 讓新舊執行器共用老師規則做小樣本消融。
2. **反對** Opus 全局第一版就用 4,000 天封頂。現有合規新基準還沒實測，過早封頂會把能走完但仍慢的策略全部併入失敗。也反對先承諾 Neon 的 3,000＋4,000 完整局。先做兩次獨立起跑，觀察通關與卡點是否真正移動。
3. **R1 漏掉** Neon 的開局、單證、收尾各自有停損入口，以及 Opus 課程卡住時能縮小老師交棒範圍。補上「後段由固定腳本接手」的明確實驗組，前段效果可延伸量到全局天數。
4. **最終立場** 以下局數是上限。短局與回放用實測 CPU 時間折成完整局等值。PPO 起步用 7×256 宏步、batch 128、4 epochs、學習率 `3e-4`、entropy `0.01`。先跑通固定設定，再做單項消融。 [MaskablePPO 參數](https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html)

| 階段 | 預算 | 放行與停損 |
|---|---:|---|
| 0 裁判與老師 | 128 局等值 | 第 5 題全過，有全通帶。用 32 個診斷配對看新執行器效果，失敗先修最早共同卡點。 |
| 1 示範與 BC | 144 局等值 | 16 個獨立短情境至少 12 個達標，老師選擇可表達 ≥98%，必要動作覆蓋 100%。缺必要動作先補介面。 |
| 2 交棒 PPO | 384 局等值 | 開局、單證、收尾三題至少兩題在 24 個獨立短情境勝過 BC 的成功率或天數。某帶停滯就拆卡點，必要時只補一輪標註。 |
| 3 伍丁全局 | 1,536 局等值，含驗證 | 兩次起跑，各三次以 32 種子檢查。技術門檻 ≥12/32 且完賽率不低於手寫老師。連三次完賽與主要卡點均未改善，轉前 800 天開局經濟和首次跨區出航。 |
| 4 凍結盲測 | 416 局等值 | 48 種子 × 4 組，預留最多 192 次重播和 32 局展示。完成率與配對量完才決定影片能下哪一級結論。 |
| 5 拉斐爾 | 另編預算 | 先做 24 顆開發種子，走通人物、送禮、科爾夫與王宮鏈。能完整訓練後用至少 24 顆新種子驗證。 |

伍丁首輪上限 2,608 局等值，約 11～22 帳號小時，另計開發、渲染和 VM 等候。**12/32 是技術放行。** 下一道成果門檻是驗證組至少 24/32 在 3,650 天內合格。伍丁 1,800 天、拉斐爾 1,700 天保留為後續速度挑戰，連同全樣本完賽率呈現。

## 8. 和 Dot 公平比較

1. **同意** Neon 和 Opus 共用執行器、遮罩、候選、觀測與裁判。採 Opus 的版號交接方式。Opus 在 RL 工作區產出包、schema、雜湊與診斷測例，Dot 自行接進自己的分支。RL 執行留在 Colab，Dot 可用它自己的 Actions 複核。 [Dot 榜單規格](</D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_OBJECTIVES.md>)
2. **反對** Neon 的五組配置把合法隨機放進主盲測，卻漏掉同執行器手寫老師。也反對 Opus 以共同完賽的 Wilcoxon 單獨支持整體勝出。共同完賽已經篩掉死亡或卡關，天數差還可能不對稱。檢定條件有疑問就保留配對結果和區間。 [Wilcoxon 官方說明](https://stat.ethz.ch/R-manual/R-devel/library/stats/html/wilcox.test.html)
3. **R1 漏掉** Neon 提議替不能接共用槽位的 Dot 規劃器保留開放展示。Opus 則明確要求把舊 Bot 到新執行器的差異量出來。前者留研究彈性，後者放到第 7 題的合法消融，以免同時換 RNG 口徑、執行器和策略。
4. **最終立場** 主盲測四組為合規手寫老師、Dot、純 BC、PPO。先鎖版本、推論模式、CPU 資源、12,000 日及 600,000 合法步。保管人先承諾規格、排序種子清單及 nonce 的 SHA-256，凍結後才揭露給裁判。排除已使用的歷史、開發、驗證及展示種子。每組每種子一次，正式決策只用確定條件、名義機率及靜態估價。只確認 VM 等外部故障時，依預先公布規則在同版本重跑同一種子。策略逾時留在分母。

先報全樣本完賽率，再報未完賽置底的 P10／P50／P90。分位落在未完賽就寫「未達」。同種子完賽優先、少日優先、同日比合法步，雙雙未完賽另列。報配對勝平負、共同完賽天數差、失敗原因、訓練 CPU 小時及推論時間。以整對種子重抽估區間。四組跑在同一套凍結裁判上，Dot 若用不同工具箱的成績可單獨展示。

## 9. 影片呈現

1. **同意** Neon 和 Opus 從凍結盲測挑最快合格原局，並報分母、中位數及完賽率。我改掉 R1 從另一組 16 顆展示種子選主片的提議，主片直接對應正式結果。
2. **反對** Neon 把 value 預測直接換算成通關天數。值函數混合成功機率、塑形、折扣及剩餘回報，`+1.79` 無法單獨推出 ETA。可展示候選分數、實際選擇及結果。Opus 把 Godot 播原帶寫成已有直通能力也過早。現有 `video-tape` 從標題起跑並用 `TrialPolicy` 產帶，Godot `VideoDriver` 的重播入口也固定先載標題。 [TrialDriver.cs:186](/D:/UW4_GAME/src/Uw4.Bot/Video/TrialDriver.cs:186) · [VideoDriver.cs:109](/D:/UW4_GAME/src/Uw4.Godot.Verification/VideoDriver.cs:109)
3. **R1 漏掉** Neon 點名 `RuleSig／FlowSig` 可定位畫面重播差異，Opus 則要求同時保留中位局。若全體中位數未達，就照樣顯示未達，再用一局配對中雙方都通關的樣本解說，標明挑選規則。
4. **最終立場** 固定 4 顆展示種子留隨機、BC、早期與末期帶。訓練收完賽率、首證日、最終日、牆鐘、宏步和失敗原因。每次決策收候選、遮罩原因、概率、估價、實際耗日／現金及帶號。正式片選 48 局中通過獨立重播的最少天數，平手依合法步及預先固定的種子順序。首週拿合法老師帶做 `newgame_N` 同起點轉帶，逐筆重送並核對簽章。Core 的 `6.5` 會發出結局動畫 cue 與 `End`，成片仍須檢查動畫實際播完，包含畫面端回報。 [EventEngine.cs:548](/D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.cs:548) · [VideoDriver.cs:312](/D:/UW4_GAME/src/Uw4.Godot.Verification/VideoDriver.cs:312) · [EventPresenter.cs:322](/D:/UW4_GAME/src/Uw4.Godot/Scripts/Layers/EventPresenter.cs:322) · [EventPresenter.cs:625](/D:/UW4_GAME/src/Uw4.Godot/Scripts/Layers/EventPresenter.cs:625)

## 10. 前 15 個開工任務

1. **同意** Opus 第一週先驗續跑和錄影，也同意 Neon 在開訓前驗一次官方名單。先把現有帶與正式憑據的缺口證明出來。
2. **反對** Neon 把效能改寫排在亂數隔離之前。應先知道查詢是否影響候選，才有可靠的效能對照。也反對 Opus 讓正式片管線等到 PPO。可用合規老師帶先驗證完整流程。
3. **R1 漏掉** Opus 對半途故障的續跑驗收，以及 Neon 明列「注入一個違規預檢，驗證守衛能抓到」。這兩項加入放行條件。
4. **最終立場** Opus 實作下表，Codex 審裁判、介面和統計，Neon 審遊戲行為及畫面。`A–B` 表示包含區間內的任務。

| # | 任務 | 依賴 | 完成條件 | 審查 |
|---:|---|---|---|---|
| 1 | 凍結版本與契約 | 無 | 鎖開局、資料、操作口徑、上限、歷史診斷版 | Codex |
| 2 | 裁判與結局憑據 | 1 | 七證、官方 `Begin→End`、同世代及反例判定正確 | Neon |
| 3 | 亂數隔離 | 1 | 100×8 擾動零差，注入違規預檢必被抓到 | Codex |
| 4 | Bot 暫停與交棒 | 1、3 | 每個決策只吃一條命令，拒絕過期 ID，回報部分結果 | Codex |
| 5 | 甲板與人員 | 4 | 空艙、互換、換船及有資格和無資格人物案例全過 | Neon |
| 6 | 裝備及招募 | 5 | 未上艙同伴可經合法介面裝備，主線人物保護生效 | Neon |
| 7 | 造船與改造 | 4 | 4→5 格、有五格、載貨限制、費用及工期都可查 | Neon |
| 8 | 航行、補給、交易 | 4、7 | 三次往返對帳，手／自動航行與插播可重現 | Codex |
| 9 | 勢力與戰役 | 4、8 | 投資、開城、戰果、威壓回信及召回各有陽性帶 | Neon |
| 10 | 候選及相同輸入規格 | 3、5–9 | 七條證鏈可達，替代取法可選，必要動作覆蓋 100% | Neon |
| 11 | Linux／Colab 接線 | 4、10 | 1 與 7 環境跑通，6／7／8 壓測，斷線續跑不重複計批 | Codex |
| 12 | 驗收與基準 | 2、3、10、11 | 第 5 題全過，產出一條原開局全通帶與消融結果 | Codex |
| 13 | 小規模 BC／PPO | 11、12 | 保存純 BC、固定驗證組與可重現的 PPO 更新 | Codex |
| 14 | Dot 交接與盲測包 | 1、2、10、12 | 同診斷輸入得到相同觀測及裁判結果，種子承諾測例通過 | Codex |
| 15 | 原帶轉片及官方片尾 | 2、12 | 同開局渲染，逐步簽章和成片最後名單均核對 | Neon |

第 2 項可先並行驗舊帶與假結局。第 15 項用合規老師帶，首輪全局訓練開始前完成端到端演練。

## 11. 風險與預警

1. **同意** Neon 把長期卡在非洲列為高風險，也同意 Opus 把「下層修好後老師已很快」列為學習線的主要檢驗。伍丁非洲 1,534 是固定起始發展度且不反覆易手的試算。若模型一直灌投資，先查有沒有攻港、遺跡及改變發展度的候選。舊 Bot 也已有發展度投資分支，可查它出現與可負擔的條件。 [Dot 非洲試算](</D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md>) · [TownShareRules.cs:386](/D:/UW4_GAME/src/Uw4.Core/Rules/TownShareRules.cs:386) · [QuestPlayer.cs:441](/D:/UW4_GAME/src/Uw4.Bot/Quest/QuestPlayer.cs:441)
2. **反對** Neon 只見熵下降就加熵係數或放寬 clip。合法選項本來就會隨局面變少。先按可選數和局面比較，再看 BC→PPO 更新後是否增加早死或重複動作。也反對 Opus 把獎勵鑽漏洞列為低風險，牆鐘、死亡和有限時域的邊界在程式驗收前都未證實。
3. **R1 漏掉** Neon 的「隨機策略也走得太好」診斷，以及 Opus 對共同引擎跨平台分歧的備案。前者要求人工看巨集是否已替策略鋪完整路線，後者要求先找到第一筆分歧，再決定是否凍結同平台裁判。
4. **最終立場** 每次驗證留未完賽帶，以**最早可採取的合法動作**定位卡點。同一阻塞佔未完賽逾 25% 時先修候選並重跑小樣本。拿同種子比較首次戰敗前的資金、船況及撤離選擇。若課程進步、真開局持平，提高真開局比例並換前綴家族。若回報變好但全體完賽或首證不動，先凍結模型查循環和截斷。若兩次獨立起跑仍落後老師，縮小控制範圍，照實呈現可重現的增益。

## 12. 題目還缺什麼

1. **同意** Neon 和 Opus 指出「前 5%」缺比較母體、兩個主角要分開驗，也同意揭露全圖內部資訊。對真人的比較要事前說明版本、角色、種子、視野和熟手抽樣方式。
2. **反對** 把 59 個任意手寫變體的全勝當成廣義玩法百分位，也反對用主人單局或 1,300～2,500 天的路線估算推出能力排名。59 個獨立且按預定母體抽樣的配對、零次對 Bot 不利，才給約 4.95% 的單側 95% 精確上界。反覆用同一玩家或同一策略要處理群聚。主人錄一局仍很有價值，可當同規則的熟手實例。 [精確二項區間](https://stat.ethz.ch/R-manual/R-devel/library/stats/html/binom.test.html) · [熟手路線估算](/D:/UW4_GAME/artifacts/audit/gpt_optimal_plan.md)
3. **R1 漏掉** Opus 把 Core 可接受的循環、套利與正式分類提出討論，Neon 則把工作樹版本漂移和人機觀測差異一起提到開工前。我補上的裁定方式是先凍結玩家輸入規格。正常可觸發且符合題目紅線的經濟玩法依約計分，若發現靠介面捷徑或漏洞才成立，在揭種前核對，並對所有參賽策略一致處理。
4. **最終立場** 共同起跑鎖定 `StartHero` 的存檔、事件狀態、非零 seed 注入時點和第零步簽章。從標題按「新遊戲」有另外一段起局 RNG 流程。伍丁存檔開場前是七萬，十七萬是開場後預算。主賽就按凍結的輸入契約和合法前綴走完整局。獨立亂數的搜尋若將來要展示，可以另立同口徑實驗，正式排名先按題目的確定條件與名義機率。驗收按角色查 E114／E168，結尾當下仍持七證，遊戲內最快一局及學習貢獻各自交出可重現證據。 [BotSession.cs:60](/D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs:60) · [TitleFlow.cs:35](/D:/UW4_GAME/src/Uw4.Core/Flow/TitleFlow.cs:35) · [EventEngine.cs:48](/D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.cs:48) · [開局存檔說明](/D:/UW4_GAME/saves/README.md)

## 三家一致的事

| 議題 | 共識 |
|---|---|
| 正式目標 | 同開局、用正常玩家操作、結尾持七證、官方結局走完、能獨立重播。以遊戲日競速，伍丁先做。 |
| 紅線 | Core 與 `generated/` 凍結。禁止試主局骰、挑亂數、重擲與載檔回頭。正式種子雙方未見。 |
| 學習路線 | 合法示範暖機，宏動作上學高階策略，底層保留規則。純從零全局 RL 和廣分支搜尋延後。 |
| 執行器 | 先補甲板、配裝、船與交易等能力，再量策略增益。取證與結局需用實際狀態驗證。 |
| 評測 | 同一執行器、觀測、合法動作和裁判，保留純 BC 對照。未完賽計入分布，歷史污染成績退出正式榜。 |
| 資源與交接 | Colab CPU 起步。Opus 實作，Neon／Codex 審查。Dot 自行管理分支與 Actions。 |
| 影片與排名 | 留決策資料和原局帶，交代示範、內部觀測、手寫技能與挑局範圍。「前 5%」需要事前定義母體。 |

## 還談不攏的事（各家立場、我的理由）

| 爭點 | Neon R1 | Opus R1 | Codex R2 與理由 |
|---|---|---|---|
| 動作編碼 | 固定 40 槽 | 48×4×3 多頭 | 固定 56 槽單頭。可保留替代路徑，聯合合法性可由一張遮罩表達。 |
| 折扣及失敗分 | `γ=.995`，早死比撐到上限低分，後續考慮按日折扣 | `γ=.998`，value 不穩再按日折扣 | `γ=1` 起步，所有正式失敗同分。避免決策切分影響同一航程的價值。穩定性由消融和正式分布判讀。 |
| 課程與調度 | 早建快照庫，多示範，卡關再擴 Go-Explore | 老師實走交棒，固定三輪 DAgger，後續驗快照 | 合法前綴起步，節點交棒，逢偏航缺標才補。快照等價與吞吐兩關都過才付維護成本。 |
| 優化時程 | 效能先做，預估快 2～3 倍 | 執行器後限時兩天，目標牆鐘省 30% | 亂數與同帶回歸先到位，半天剖析後只合入可重現的提升。 |
| 首輪規模與速度 | 3,000 全局起步，R1 20/32、P50 ≤4,000 天 | 全局 3,000～6,000，首輪 24/32、P50 ≤3,650 天 | 1,536 局等值含驗證先判斷能否學，再挑戰 24/32 都在十年內。擴算力由實測增益決定。 |
| Core 公開捷徑與前瞻 | 複合航行、直接選敵可列合法 | 獨立亂數前瞻請主人定；兩邊禁主局預看 | 選敵走正常選單，複合航行須驗等價及公平計步。主賽按靜態估價與名義機率。 |
| 盲測組別 | 48 顆、五組含隨機及 p44 | 64 顆、五組含 p44 和新老師 | 48 顆四組同執行器。舊 Bot 與隨機供診斷和消融，主賽保留能量出學習貢獻的三個對照。 |
| 成片與數字 | 48 局最快，value 想換算 ETA | 64 局最快，加中位局縮時 | 48 局最快合規原帶。中位數如實報，另用配對代表局解說。ETA 用候選估價，value 保留作訓練診斷。 |