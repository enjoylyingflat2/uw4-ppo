# 《大航海時代 IV》強化學習最快通關提案（Neon／R1 獨立版，2026-12-05）

> **一句話定案**：**先修「手腳」與效能，再教「船長」學決策。** 本案採用「**修好的確定性原子執行器 ＋ 語意固定 `Discrete(40)` 動作空間 ＋ Masked BC 暖啟動 → JSRL 中途課程 ＋ SMDP 折扣 `MaskablePPO`**」，並以輕量 Go-Explore 補難關起點。所有訓練在 **Google Colab High-RAM CPU（8 vCPU / 50 GB）** 執行，不改 `Uw4.Core` 與 `generated/`，不碰 Dot 的分支與 GitHub Actions。

### 開工前查證原始碼發現的 4 個關鍵事實

| 發現 | 程式證據 | 對本案的影響 |
|---|---|---|
| **Bot 思考 19 秒的大頭是診斷檢查，不是策略計算** | [BasePlayer.cs:362-376](file:///D:/UW4_GAME/src/Uw4.Bot/Player/BasePlayer.cs#L362-L376)、[InvariantOracle.cs:49-76](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/InvariantOracle.cs#L49-L76)、[InvariantOracle.cs:152](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/InvariantOracle.cs#L152)、[GameSession.cs:165-177](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L165-L177) | 每次入港與每 30 天都做 762 KB `World` JSON 三次序列化往返，且掃全圖 97 港×12 招牌呼叫 `EventsAtFacility`。伍丁 S23 出港 648 次，估計浪費一半以上時間（推測），也解釋為何「不寫日誌一樣 35 秒」。 |
| **Core 內建甲板配置頁已把測量室放第一** | [DeckRules.cs:71-76](file:///D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs#L71-L76)、[DeckRules.cs:391-424](file:///D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs#L391-L424)、[DeckFlow.cs:151-154](file:///D:/UW4_GAME/src/Uw4.Core/Flow/DeckFlow.cs#L151-L154) | 頁 0（交易）原廠順序是「測量 3 → 主計 20 → 桅杆 0×3 → 舵輪 4 → 副官 6」；另 `AssignCabinPersonAsync` 支援拿起互換，Bot 全沒用。 |
| **亂數預看與造局面入口有 5 處須封鎖** | [LiveEventState.cs:83-128](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/LiveEventState.cs#L83-L128)、[EventEngine.Trigger.cs:18-42](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.Trigger.cs#L18-L42)、[GameSession.cs:192-196](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L192-L196)、[GameSession.cs:312-352](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L312-L352) | 除了 `Check/Evaluate`，Core 的 `EventsAtFacility` 也會暫存還原 `World.RngState`；另 `StageSeaSituation`、`StageDeckEventSeed`、`StageSeaSearchSeed`、`BeginRngStep` 是公開測試入口，正式局須靜態禁用。 |
| **現有批次執行器單執行緒堆疊開 256 MB** | [QuestRunner.cs:183](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/QuestRunner.cs#L183) | 上 Colab 多開 RL Worker 不可直接包 `QuestRunner`，須用獨立輕量常駐子程序。 |

---

## 1. 方法選擇

原版 Bot（Phase 4.4，`2915115`）在伍丁 8 種子只有 **2～3／8 通關**、最快 S23 為 **6,442 天**（見 [Dot_RESULT.md:45-48](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L45-L48)）。這是一個「長時域（150～650 次宏決策）、強前置依賴、終局回饋極度稀疏、只能用 CPU 模擬」的問題。各候選方法比較如下：

| 方法 | Colab CPU 樣本需求（推測） | 能否超越原 Bot | 影片能否誠實說「AI 學的」 | 本案定位 |
|---|---|---|---|---|
| **純 RL（從零 PPO）** | >50,000 局（算力不足） | 極難，幾乎拿不到首個通關獎勵 | 可以，但大概率永遠卡關 | **不採用** |
| **Masked BC ＋ JSRL 課程 ＋ `MaskablePPO`** | **3,000～7,000 完整局等值** | **高**（能跨過冷啟動並靠試錯壓縮天數） | **可以**（證明 PPO 贏過純模仿 BC） | **主線定案** |
| **搜尋加學習（AlphaZero／MuZero）** | 每局 250 步×32 分支 ≈ 800～3,200 秒／局 | 中高，但 Colab 跑不動 | 可以 | **首輪不採用** |
| **Go-Explore** | 1,000～3,000 短局分岔 | 很會解單點硬卡關（如非洲勢力 2,000） | 須說明僅用於**訓練期探索** | **輔助工具（建課程起點）** |
| **黑箱調參（CMA-ES／貝氏最佳化）** | 200～600 局 | 中，受限於既定規則骨架 | **弱**，易被觀眾質疑「只是調參數」 | **不當主線** |
| **離線 RL（CQL 等）** | 需大量多樣化軌跡（>2,000 局） | 中低，難超越資料包絡 | 可以 | **第二輪再評估** |

### 主線技術選型與依據
1. **分層 Options / SMDP 框架**：沿用 [Sutton 等 (1999)](https://www.sciencedirect.com/science/article/pii/S0004370299000521)，AI 只做「去哪、何時改船／切甲板／跑商／投資／開戰／威壓」的高階決策，低階轉舵與海戰微操交給執行器。NetHack（[Hambro 等, 2022](https://proceedings.mlr.press/v176/hambro22a.html)）、CivRealm（[arXiv:2401.10568](https://arxiv.org/abs/2401.10568)）與 AlphaStar（[Vinyals 等, 2019](https://doi.org/10.1038/s41586-019-1724-z)）都證實：複雜長程策略遊戲必須先降維＋示範起步，RL 才學得動。
2. **首版套件**：**Gymnasium ＋ Stable-Baselines3 / sb3-contrib `2.9.2`**（[SB3 PyPI](https://pypi.org/project/stable-baselines3/2.9.2/)、[sb3-contrib PyPI](https://pypi.org/project/sb3-contrib/2.9.2/)、[MaskablePPO 文件](https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html)）。內建無效動作遮罩（[Huang & Ontañón, 2022](https://arxiv.org/abs/2006.14171)）與 `SubprocVecEnv`，最利於快速除錯。
3. **第二版升級路徑**：若實測發現變長宏動作造成 `value loss` 震盪，直接改用單檔 **CleanRL PPO**（[PPO 文件](https://docs.cleanrl.dev/rl-algorithms/ppo/)）實作「依實際耗日打折」的 SMDP-GAE（見第 3 題）。
4. **為何能誠實說是「AI 自己學的」**：影片以**同執行器、同種子、同亂數口徑**做配對對照，只要證明 **`RL-PPO` 顯著優於 `純 BC 模仿` 與 `原腳本`**，就能清楚交代：「我們教它按按鈕與看規則，但更快的路線、改船與資金節奏，是 AI 跑了幾千局自己試錯學出來的。」

---

## 2. 底層執行器要先修什麼

**核心原則**：Dot 兩次實驗已證明「只改上層路線順序沒用，還多了戰敗」（[Dot_RESULT.md:74,110](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L74)）。原因就是 Gemini 指出的「換了船長，船員手腳還是壞的」。**執行器只負責「把按鈕按對、動作做完」，不寫死「什麼時候該按」的門檻。**

### 原子指令清單（共 12 項）

| 優先 | 原子指令 | 舊 Bot 缺口與 Core 依據 | 完成條件（DoD） | 何時按歸誰 |
|---|---|---|---|---|
| **P0** | `DECK_PAGE(p)` 切換配置頁 | Bot 從未送過 `DeckOpKind.Page`（[DeckFlow.cs:151-154](file:///D:/UW4_GAME/src/Uw4.Core/Flow/DeckFlow.cs#L151-L154)）。頁 0/1/2 未登錄會觸發 `AutoArrange`（[DeckRules.cs:424-507](file:///D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs#L424-L507)），注意 `L497` 填娛樂／單人房會合法擲骰。 | 送出真實 `OpenDeck→Page(p)→Leave`，31 艙狀態與 Core 一致；若遇海上偷懶事件自動送 `EventAdvance`。 | **RL** |
| **P0** | `DECK_ASSIGN(mode)` 互換配人 | [PortManager.cs:1413-1460](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.cs#L1413-L1460) 只補空艙、只准單向調升，取消率 98.6%（另 `L1396` 註解把房型 17 飼養室誤寫為參謀室，見 [deck_rooms.json:142-164](file:///D:/UW4_GAME/data/deck_rooms.json#L142-L164)）。 | 依 `mode`（航海／交易／戰鬥外交）用 **Hungarian 二分圖最大權重匹配**（≤31 艙×25 人，<0.1 ms），透過 `AssignCabinPersonAsync`（[DeckRules.cs:297-343](file:///D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs#L297-L343)）拿起互換，並可 `RegisterOpen→RegisterPage(3)` 存自訂頁。空窗取消率 < 5%。 | **RL 選 mode**、規則解匹配 |
| **P0** | `EQUIP_OPT(mode)` 全職位換裝 | [PortManager.Deck.cs:67-169](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Deck.cs#L67-L169) 只做說明力、會計、統率、主角空武防 4 類；且 `L143-151` 可選到未上艙同伴，但 `L249-254` 只能點旗艦艙位。 | 補齊**測量(3)、駕駛(0/4)、命中/砲術(8)、觀察(1)、劍術(7)**與主角舊武防升級替換；對未上艙同伴先暫放空艙穿完再還原（或實測一覽窗是否開放換裝，推測暫放最穩）。嚴守 [AbilityRules.cs:124-151](file:///D:/UW4_GAME/src/Uw4.Core/Rules/AbilityRules.cs#L124-L151) 生效條件。 | **RL 觸發**、規則配裝 |
| **P0** | `REFIT_CARGO(k)` 商船貨艙改造 | [PortManager.Refit.cs:101-102](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Refit.cs#L101-L102) 寫死 `SizeClass == 2`，沒有中型船改 5 貨艙跑商。 | 支援中／大型船把可改功能艙（7..10）改成 **k=4 或 5 格貨艙**（上限 5）、其餘填物資倉（≥2 間），保留已載貨與最低 14 天續航。費用依 [ShipyardRules.cs:495-520](file:///D:/UW4_GAME/src/Uw4.Core/Rules/ShipyardRules.cs#L495-L520)、工期依 `PrepDays`（`L450-476`，功能艙改動共 2 天）。 | **RL** |
| **P0** | `REFIT_WAR()` 戰艦改造 | 寫死 `WarRefitGold` 60／80 萬門檻與 120 天冷卻（[PortManager.Refit.cs:102,236](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Refit.cs#L102)）。 | 抽離硬門檻：只要錢夠付 `RemodelRawCost×1.3` 且保留安全水糧週轉金即可執行，升級砲台（2→4）、裝甲板（旗標 30 開二層裝甲）與本港最佳大砲（含連射砲 #5）。 | **RL** |
| **P0** | `BUY_SHIP(role)` 買船／汰換 | 寫死 2.6／3.4／4.5／6 萬與 40 萬門檻。 | 分 `merchant`（高貨艙性價比）與 `warship`（大型高耐久／砲位）；支援滿 5 艘時汰換最弱僚艦並自動搬貨、搬水手。 | **RL** |
| **P0** | `TRADE_RUN(mode)` 跑商 | [TradePlanner.cs:256-308](file:///D:/UW4_GAME/src/Uw4.Bot/Player/TradePlanner.cs#L256-L308) 只有單趟日利評分。 | 分「1 趟高日利」與「籌資模式（最多 3 趟或達下一必要缺口）」；下層用 [TradeCartRules.cs:102-144](file:///D:/UW4_GAME/src/Uw4.Core/Rules/TradeCartRules.cs#L102-L144) 配額算 0-1 背包，會計 ≥160 且邊際毛利為正才雙倍超買。 | **RL** |
| **P0** | `INVEST(region)` 簽約／投資 | 原先僅靠固定加權灌主攻區。 | 在指定大海區挑「**每金＋每航日換得勢力增量最高**」的港簽約或滿額商／軍投。增量公式 `trunc((Eco+Mil+1000)×Δshare/2000)`（[TownShareRules.cs:386-397](file:///D:/UW4_GAME/src/Uw4.Core/Rules/TownShareRules.cs#L386-L397)）。 | **RL** |
| **P1** | `REFIT_SAIL()` 追加帆 | 原本綁 15 萬門檻與 60 天冷卻（[PortManager.Refit.cs:86](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Refit.cs#L86)）。 | 替有空位船隻加頂帆／三角帆／船首船尾帆（`L250-270`），每項約 1,000 金、工期 2 天，換取顯著航速提升。 | **RL** |
| **P1** | `DIPLOMACY(kind)` 寄送文書 | 伍丁 S23 威壓 0 次（說明力只到 167，[winning_run_hero5_seed23_p44.md:23,125](file:///D:/UW4_GAME/artifacts/neon/winning_run_hero5_seed23_p44.md#L23)）。 | 威壓（kind=5）查 `el≥200` 與本區證（[SchemeRules.cs:247-259](file:///D:/UW4_GAME/src/Uw4.Core/Rules/SchemeRules.cs#L247-L259)），算**名義勝率** $P_{\text{win}}=\text{clamp}((\text{idx}-250)/200,0,1)$（[SchemeRules.Settle.cs:157](file:///D:/UW4_GAME/src/Uw4.Core/Rules/SchemeRules.Settle.cs#L157)）；停戰／親善用於解戰或補友好度。絕不試擲骰。 | **RL** |
| **P1** | `SIEGE`／`HUNT` 攻港與獵艦 | 攻港開城原主友好 `-50`、份額 `-12/n`、玩家 `+10%`（[NavalBattleRules.Siege.cs:94-116](file:///D:/UW4_GAME/src/Uw4.Core/Rules/NavalBattleRules.Siege.cs#L94-L116)）。 | 接受目標港或敵艦隊，航行接近開戰；戰場射距繞射與撤退交給 `NavalBattleController`，回報開城／勝利／撤退結果。 | **RL 決定何時打**、規則微操 |
| **P1** | `PROXY_FLEET(op)` 地方艦隊 | 原 Bot 會把主線必要同伴外派導致卡關（拉斐爾易安案）。 | 封裝編組（押金 10 萬、統率 ≥150，[ProxyFleetRules.cs:12-18,136-164](file:///D:/UW4_GAME/src/Uw4.Core/Rules/ProxyFleetRules.cs#L12-L18)）、解散退款（`L198-213`）與 4 種命令；內建**主線留隊名單保護**。 | **RL** |

### 明確交給規則、不讓 RL 學的底層安全層
- **航行與補給**：水糧補給計算、防餓死緊急靠港、補給村中繼、逆風搶風、碰岸改向、自動移動（[SeaNavigator.cs:285-310](file:///D:/UW4_GAME/src/Uw4.Bot/Nav/SeaNavigator.cs#L285-L310)、[RouteDistance.cs:45-84](file:///D:/UW4_GAME/src/Uw4.Bot/Nav/RouteDistance.cs#L45-L84)）。
- **海戰微操**：連射砲射程繞射、低耐久自動撤退、勝利慶祝甲板 `EventAdvance`。
- **純介面與確定最優對話**：一般對白跳過、海上治病道具使用、確定性送分題（例如伍丁 E228 五題答對免費拿蓮葉，省 10 萬金）。
- **P0 亂數隔離探針（`DeterministicEventProbe`）**：重寫 [LiveEventState.cs:83-128](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/LiveEventState.cs#L83-L128)，不暫寫主局 `CurrentTownId`/`NavigationFlags`；遇類別 0 機率條件字（[EventConditions.cs:55-60](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventConditions.cs#L55-L60)，`p = word & 0x3FF`，擲 `Roll(1000)`），**不擲骰**，改回傳精確名義機率：
  $$P(\text{word 通過}) = \sum_{v \in \{0,1,2\}} \mathbb{I}[\text{Allowed}(v)] \cdot \begin{cases} \frac{\text{clamp}(p,0,1000)}{1000}, & v=0 \\ \frac{\mathbb{I}[0 \le p < 1000]}{1000}, & v=1 \\ \frac{\text{clamp}(999-p,0,1000)}{1000}, & v=2 \end{cases}$$

---

## 3. 環境介面

### 3.1 決策點與單局決策數
將 [BasePlayer.cs:113-131](file:///D:/UW4_GAME/src/Uw4.Bot/Player/BasePlayer.cs#L113-L131) 封閉的 `Run()` 與私有 `OneStep()` 改造成可暫停的 `StepMacro(int actionId)`。以下 5 種情況交回控制權給 AI：
1. 靠港完成安全補給／修船後待機（`CanSave == true`）。
2. 上一個宏動作正常完成（買完船、投資完、觸發完事件、完成 1 趟跑商）。
3. 宏動作阻塞或逾時（單次宏動作上限 **45 遊戲天** 或遇到怒氣港、強敵逼退、目標事件失效）。
4. 取得霸者之證或完成必經事件節點。
5. 遇會改變主線分支或扣大筆金錢的劇情選單（其餘一般對話由規則自動通過）。

**單局決策數估算**：伍丁 S23 原版 6,442 天有 **536 次葉子選擇、648 次出港**（[winning_run_hero5_seed23_p44.md:17,29](file:///D:/UW4_GAME/artifacts/neon/winning_run_hero5_seed23_p44.md#L17)）。因此初期慢局約 **350～650 步／局**，壓縮到 1,500～3,000 天時約 **140～320 步／局**（推測，開訓前以腳本實測 P50／P95）；設每局宏步硬上限 **1,200 步** 防零日空轉。

### 3.2 觀察空間（固定 `Box(float32, shape=(196,))`）

| 群組 | 維度 | 具體欄位與正規化公式 |
|---|---:|---|
| **1. 時鐘與預算** | 8 | `day/12000`、`steps/600000`、`1-day/12000`、`1-steps/600000`、`sin(2π·doy/365)`、`cos(2π·doy/365)`、上步耗日 `Δd/60`、上步阻塞旗標（0/1） |
| **2. 位置與本港** | 18 | 所在大海區 one-hot(7)、經度 `sin/cos(2πx/40000)`(2)、緯度 `y/20000`(1)、本港設施開放位元（造船／交易／公會／王宮／酒館／遺跡, 6）、本港怒氣(1)、自動航行可用(1) |
| **3. 經濟與船隊** | 26 | `log1p(gold)/17`、下一必要支出缺口 `tanh(gap/3e5)`、`log1p(max(0,proxyNet))/15`、船數/5、總貨艙/25、空貨艙/25、物資倉/25、砲台總數/20、最低耐久比、疲勞/100、精簡續航/40、`log1p(warPower)/10`、平均砲階/5、有連射砲#5(1)、旗艦船級/2、地方艦隊數/6、本港經濟度/9999、本港武裝度/9999、本港我方份額/100、持貨估算毛利 `tanh(p/1e5)`、已開保護港數/5、近 60 天撤退次數/5、正在交戰勢力數/6、近 1 步動作類型(3) |
| **4. 甲板與人員** | 28 | 當前甲板模式 one-hot(4)、8 核心艙是否有人（艦長5/測量3/副官6/主計20/桅杆0/舵輪4/砲台8/木材13）、6 關鍵能力對門檻比（測量/120、會計/160、說明力/200、駕駛/100、命中/120、最高空閒統率/150）、尚有未穿有效裝備旗標（測/駕/砲/外交會計, 4）、6 個主角關鍵同伴狀態（在主艦隊=1、外派=-1、未收=0；伍丁含謝爾#37/乙鳳#28/傑拿斯#7等；拉斐爾含弗利奧#9/克莉絲汀娜#10/阿爾加迪斯#11/阿爾#20/易安#24/格爾哈特等） |
| **5. 七大海區進度** | 56 | 7 區 × 8 欄：已持證(1)、已有證情報(1)、信物進度 `0/0.5/1`(1)、子樹必經完成比(1)、我方勢力 `min(inf/2500,1.5)`(1)、相對該區第一名比值 `tanh(inf/max1)`(1)、關鍵勢力存活比例(1)、開局型純投資剩餘可推勢力/2000(1) |
| **6. 外交與分支** | 16 | 文書空槽/3、最短待結算剩餘日/12、最高威壓名義勝率(1)、關鍵敵對勢力狀態（巴夏#9、瑪爾德納德#18、埃斯康特#19、杏太郎等, 8）、關鍵互斥分支位元（如 E12/E112、E228、E260-262, 5） |
| **7. 動作預估摘要** | 44 | 對應槽位 `0..21`（22 個航線／海域／結局槽）各 2 維：`min(estDays/60, 2)` 與 `就緒度或名義機率 [0,1]` |

**嚴格禁止進入觀察**：遊戲 `seed`、`World.RngState`、任何未來擲骰結果。所有特徵搭配 `np.clip(..., -5, 5)` 與線上 `RunningMeanStd` 正規化（僅正規化連續欄，位元欄維持 `0/1`）。

### 3.3 語意固定動作空間：`Discrete(40)`
因為 `MaskablePPO` 預設是 MLP 前饋網路，**絕不做每步重排的動態清單**。每個編號從第 1 步到第 1,200 步、從伍丁到拉斐爾都代表完全相同的意義：

| 槽位 | 數量 | 固定語意 | 遮罩開啟條件（硬前提） |
|---|---:|---|---|
| `0..6` | 7 | 推進大海區 $r \in \{0..6\}$ 主線最高優先確定葉子（事件／遺跡／道具，不含純投資） | 該區證未齊且有至少 1 個確定前置已滿足之可行葉子 |
| `7..13` | 7 | 出海探索撿取大海區 $r$ 的霸者之證 | 該證情報位元已設且尚未持有 |
| `14..20` | 7 | 提升大海區 $r$ 勢力（最划算簽約／投資一輪） | 該區仍有勢力門檻缺口、有可投港且現金足夠 |
| `21` | 1 | 直奔結局港觸發官方結局（伍丁巴斯拉 E114／拉斐爾里斯本 E168） | 已持有全部 7/7 霸者之證 |
| `22` | 1 | 短線跑商 1 趟（高淨日利） | 有至少 1 條合法可獲利航線（**保底不死鎖槽**） |
| `23` | 1 | 籌資跑商模式（最多 3 趟或達下一必要支出） | 同上且目前現金低於下一必要支出 |
| `24` | 1 | 就近招募最近關鍵／測量／提督同伴（≤20 航日） | 20 航日內有確定條件成立之招募事件 |
| `25..27` | 3 | 甲板互換配置＋同步換裝（`25` 航海／自動、`26` 交易／會計、`27` 戰鬥／外交） | 同港同日未切過同一模式，且實際配置會改變 |
| `28` | 1 | 商船改造（改 4–5 貨艙＋保留 ≥2 物資倉與續航） | 在造船港、有可增貨艙之中／大型船且錢夠 |
| `29` | 1 | 追加帆改造（低價提速） | 在造船港、有船可追加帆且錢夠 |
| `30` | 1 | 戰艦改造（砲台＋裝甲＋本港最佳大砲） | 在造船港、有大型船且改造可提升戰力／砲階且錢夠 |
| `31` | 1 | 買商船（擴貨艙／補船隊） | 在造船港、現金夠買標準商船 |
| `32` | 1 | 買／汰換大型戰艦 | 在造船港、有更強大型船且現金夠 |
| `33` | 1 | 攻港開城（目標區獨佔港或高勢力缺口港） | 我方有戰艦、存在可攻敵港且非停戰 |
| `34` | 1 | 獵殺目標勢力艦隊（滅勢力／戰後事件如 E6、E12） | 存在主線所需之存活敵艦隊 |
| `35` | 1 | 寄威壓文書（名義勝率最高目標） | `el ≥ 200`、持該區證、有文書空槽、名義勝率 > 0 |
| `36` | 1 | 寄停戰／親善文書 | 有文書空槽、有交戰或待修好目標 |
| `37` | 1 | 新編地方艦隊（自動排除主線保護同伴） | 現役 < 6、現金 ≥ 10 萬、有統率 ≥ 150 空閒同伴與船 |
| `38` | 1 | 召回／解散地方艦隊 | 現役 ≥ 1（優先卡住主線或停港艦隊） |
| `39` | 1 | 採買關鍵遺跡地圖／跨門檻裝備（≤25 航日） | 存在可買且缺的必要地圖或跨門檻裝備 |

### 3.4 遮罩、獎勵、折扣與終止條件
- **無效動作遮罩**：$\pi_\theta(a|s) = \frac{m_a \exp(z_a)}{\sum_j m_j \exp(z_j)}$（無效槽 logit 設 $-10^8$）。若 `sum(mask)==0`，強制開啟槽 `22`（或安全補給待機）防崩潰。**零日防刷規則**：同一港同一天內，非耗日動作（`25..27`、`37`、`38`）各最多按 1 次。
- **獎勵函數（嚴格對齊榜單）**：令 $H=12{,}000$ 天、$S_{\max}=600{,}000$ 步、$\Delta d_t=(tick_{t+1}-tick_t)/48$（[Calendar.cs:43](file:///D:/UW4_GAME/src/Uw4.Core/Time/Calendar.cs#L43)）、$\Delta u_t$ 為本宏步合法玩家步數：
  $$r_t = -\frac{\Delta d_t}{H} - 10^{-3}\frac{\Delta u_t}{S_{\max}} + \Big(\gamma_{\text{eff}}\Phi(s_{t+1}) - \Phi(s_t)\Big) + r_{\text{term}}$$
  - **潛在函數 $\Phi(s) \in [0, 0.90]$**（終局固定 $\Phi(s_{\text{term}})=0$，依 [Ng 等 (1999)](https://people.eecs.berkeley.edu/~pabbeel/cs287-fa09/readings/NgHaradaRussell-shaping-ICML1999.pdf) 保持最優策略不變，來回刷狀態淨值為 0）：
    $$\Phi(s) = 0.08 N_{\text{proof}} + 0.02 N_{\text{info}} + 0.14 \frac{N_{\text{must}}}{N_{\text{must}}^{\text{tot}}} + 0.06 \frac{1}{|\mathcal{R}|}\sum_{r \in \mathcal{R}} \min\!\left(\frac{I_r}{I_r^{\text{req}}}, 1\right)$$
    **不放入**交易額、勝場、支線劇情數或裝備件數，避免刷分。
  - **終局項 $r_{\text{term}}$**：正式通關（7/7＋`EndingRequested`＋官方 `End` cue，見 [EventEngine.cs:548-559](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.cs#L548-L559)）給 **`+2.0`**；達 12,000 天上限給 **`-0.5`**；GameOver／回標題／卡死補扣剩餘天數 **`-(H - d_{t+1})/H - 0.6`**（杜絕提早自殺）。

| 結局情境 | 累計天數扣分 | 終局項 | 總回報（不含微步數） | 排序是否對齊榜單 |
|---|---:|---:|---:|---|
| 1,800 天正式通關 | -0.150 | +2.000 | **+1.850** | 第 1（最快） |
| 6,442 天正式通關（原 p44） | -0.537 | +2.000 | **+1.463** | 第 2 |
| 11,900 天壓線通關 | -0.992 | +2.000 | **+1.008** | 第 3 |
| 12,000 天未完賽 | -1.000 | -0.500 | **-1.500** | 第 4（勝過早死） |
| 第 500 天海戰戰敗 | -0.042 | -1.558 | **-1.600** | 第 5（最差，無法自殺刷分） |

- **折扣因子**：針對 Gemini 指出的 $\gamma=1$ 震盪風險，首版 SB3 用步級 **`γ = 0.995`（對照 `0.99`）**、`gae_lambda = 0.95`（[Schulman 等, 2016](https://arxiv.org/abs/1506.02438)）。若第二版切 CleanRL，改為 **SMDP 時間感知折扣** $\gamma_{\text{eff}} = \gamma_d^{\Delta d_t}$，取 $\gamma_d = 0.9997$（1,000 天折 0.74、6,000 天折 0.165），徹底消除「0 天切甲板 vs 40 天跨洋」折扣失衡。
- **終止 vs 截斷**（依 [Gymnasium 時限文件](https://gymnasium.farama.org/tutorials/gymnasium_basics/handling_time_limits/)）：正式結局、GameOver、12,000 天與 600,000 步（因觀測已含剩餘比例，屬有限時域 MDP）皆設 `terminated=True`；**僅 14 分鐘牆鐘逾時或程序重啟**設 `truncated=True`。

---

## 4. 先驗知識和課程

### 4.1 多樣化示範（避免被 2～3/8 舊 Bot 鎖死）
不能只模仿原版 6,442 天慢腳本，示範由 3 類混合（共 256 局）：
1. **修好執行器的新基準腳本**（約 40%）：用上甲板互換、5 貨艙與全職位裝備（推測完賽率可先升至 5～6/8）。
2. **8～12 種規則變體腳本**（約 60%）：刻意打亂主攻海域順序（如先西非 vs 先北海 vs 先東亞）、開局改貨艙與改戰艦資金門檻（15/30/60 萬）、威壓積極度，讓示範涵蓋不同打法。
3. **天數加權 Masked BC**：只收合格完賽局（外加少量前 1,500 天表現佳的片段），用 Masked Cross-Entropy 搭 `label_smoothing = 0.05` 與樣本權重 $w_i = \exp(-3.0 \cdot T_i / H)$，讓快的局權重更高、同時避免 logit 過尖銳。

### 4.2 四階段課程與 JSRL 交棒
結合 **Jump-Start RL（JSRL）**（[Uchendu 等, ICML 2023](https://arxiv.org/abs/2204.02372)），先讓 AI 從離終點近的局面學會「收尾與破關」，再逐步拉長回開局：

| 課程 | 起點來源 | 訓練目標 | 初期／中期／末期抽樣比 |
|---|---|---|---|
| **C1 終局收尾** | 6/7 或 7/7 證安全點快照 | 不亂繞、200 天內回巴斯拉／里斯本播結局 | 30% → 10% → 0% |
| **C2 單區破關** | 非洲（E124 缺 466 勢力）、加勒比雙勢力、地中海 E12/E112 | 學會攻港＋遺跡＋投資湊滿 2,000 勢力與選分支 | 30% → 25% → 5% |
| **C3 開局衝刺** | `newgame_5` 跑前 600 天（截斷計首證＋資金＋船隊潛在分） | 學會第 1 年改 5 貨艙、切測量／主計甲板、買圖出航 | 20% → 25% → 5% |
| **C4 完整開局** | 正式 `newgame_5`（或 `newgame_0`）跑到底 | 全局跨區承諾與完整通關 | 20% → 40% → **90%（最終 100%）** |

**BC 切 PPO 防鎖死／防崩潰 4 機制**：① 凍結 Actor 先暖訓 Critic 3 個 epoch；② `ent_coef` 採 `0.02 → 0.005` 退火留足探索；③ 弱 KL 錨定至 BC 策略（前 20% 步 $\beta_{\text{KL}}=0.05 \to 0$ 歸零）；④ 若偏離後早死率 > 50%，補 1 輪 **DAgger**（[Ross 等, 2011](https://proceedings.mlr.press/v15/ross11a.html)）。

### 4.3 影片誠實揭露清單

| 面向 | 人類先驗給了什麼 | AI 自己學到了什麼 | 影片禁止的誇大說法 |
|---|---|---|---|
| 操作技能 | 開船導航、海戰繞射、買貨背包、甲板二分圖換人 | **何時**切換模式、**何時**改貨艙或改戰艦 | 禁說「AI 從畫面像素學會開船打砲」 |
| 劇情知識 | 靜態事件依賴圖、必經前置、答題正確選項 | **先去哪個海域**、先解哪條 OR 分支、何時留錢 | 禁說「AI 自己看懂劇情文字推理」 |
| 起步示範 | 修好後多變體腳本的 256 局宏決策 | 透過試錯**超越純模仿 BC 與原腳本**的路線與節奏 | 禁隱藏 BC 暖啟動與課程，須並排畫出 BC 成績 |
| 資訊權限 | 可唯讀遊戲內部狀態（含跨港物價、敵艦位置、名義機率） | 在**不知道未來骰果**下平衡風險與耗時 | 禁宣稱「和人類完全相同視野」 |

---

## 5. 環境驗收和作弊審查

開訓前必須 100% 通過以下 6 道自動化閘門（寫進獨立驗證指令，**任一失敗不得開訓**）：

| 閘門 | 測試方法 | 通過標準 | 對應程式 |
|---|---|---|---|
| **1. 決定論與跨端一致** | 同種子（伍丁 5、23、101）同動作序列，測：新程序重跑、1 env vs 7 env 平行、Windows vs Colab Linux self-contained。 | 接受結果 100% 一致、擴充雜湊 **0 分歧**。（註：[DeckChatterRules.cs:101](file:///D:/UW4_GAME/src/Uw4.Core/Rules/DeckChatterRules.cs#L101) `ScreenRandom` 僅影響動畫格，不碰世界亂數。） | [TapeReplay.cs:25-95](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/TapeReplay.cs#L25-L95) |
| **2. 擴充狀態雜湊** | 補強 [ActionTape.cs:161-189](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/ActionTape.cs#L161-L189) 原僅 7 欄的 FNV-1a，加入：31 艙人選、船隻耐久／貨艙／水手／砲種、97 港玩家份額、7 區勢力、七證持有與情報、`ExportEventProgress()`。 | 每 50 步、每次事件後與局末全欄雜湊 100% 吻合。 | [GameSession.cs:240](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L240) |
| **3. 腳本等價** | 原 `quest` 直跑 vs 經 `Uw4MacroEnv` 送同腳本決策（伍丁 5、23、101、173）。另測關閉 RNG 預檢後的新基準。 | 同口徑下天數差 = **0**、證數與結局 100% 相同。 | [QuestRunner.cs:199-217](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/QuestRunner.cs#L199-L217) |
| **4. 合法隨機對照** | 32 局在 `mask==1` 槽位均勻抽樣（上限 12,000 天／600,000 步）。 | **0 次當機／卡死**（P0=0）、≥80% 局成功靠港交易、**正式通關 ≤ 1／32（預期 0／32）**。若隨機常通關代表宏動作偷做上層規劃，必須拆細。 | 環境包裝層 |
| **5. 漏洞紅隊（9 項）** | 刻意送：買賣循環、同港零日連切甲板、反覆進出設施、拆貨艙丟貨、第 100 天自殺、僅七證無結局、僅結局無七證、快照起跑冒充正式局、局中存讀檔（`EpochChanges>0`）。 | 循環類淨獎勵 **≤ 0**；自殺總分 **< 超時總分**；後 4 項非法局 **100% 被稽核器淘汰**。 | 獎勵與稽核層 |
| **6. 亂數隔離與靜態掃描** | **① 雙盲 RNG 擾動測試**：複製同主局 `World`，把副本 `RngState` 改成 10 個不同值，分別建構 `obs` 與 `mask`。<br>**② 旁支查詢開關測試**：查詢開／關／倒序後送同帶。<br>**③ 靜態掃描**：搜策略與環境專案原始碼。 | ① 10 份 `obs` 與 `mask` **位元級 100% 完全相同**。<br>② 主局 `World.RngState` **0 差異**。<br>③ **0 次呼叫** `StageSeaSituation`、`StageDeckEventSeed`、`StageSeaSearchSeed`、`BeginRngStep`、`EventsAtFacility`，且 0 次反射寫入 `World.*`。 | [GameSession.cs:192,312-352](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L312-L352)、[EventEngine.Trigger.cs:18](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.Trigger.cs#L18) |

**介面捷徑口徑凍結**：[OceanFlow.cs:109-112](file:///D:/UW4_GAME/src/Uw4.Core/Flow/OceanFlow.cs#L109-L112) 的複合 `SailStep(ticks, heading)` 與直呼 `SelectBattleTarget` 均屬 Core 公開接受入口，建議與 Dot 共同凍結為「雙方皆合法」，同日平手時同時列報 `submitted_actions` 與展開後總 `ticks`。

---

## 6. Colab 算力計畫

### 6.1 Bot 思考 19 秒值不值得先優化？**非常值得，ROI 全案最高！**
不改 Core，只改 `Uw4.Bot` 層不到 150 行加一個訓練期 `FastMode` 旗標，即可打掉 4 個已定位的純浪費開銷：

| 效能瓶頸 | 程式位置 | 實查浪費量（以伍丁 S23 計） | 優化做法 | 估計省時（推測） |
|---|---|---|---|---:|
| JSON 雙向來回檢查 | [InvariantOracle.cs:49,58-76](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/InvariantOracle.cs#L49) | 入港 648 次＋每 30 天 ≈ 700 次×762 KB×3 ≈ **1.6 GB JSON** | 訓練期關閉，僅驗收／抽檢開啟 | **6～10 秒** |
| 全圖關閉招牌掃描 | [InvariantOracle.cs:152](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/InvariantOracle.cs#L152)、[GameSession.cs:165-177](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L165-L177) | ~700 次×97 港×~6 招牌×299 記錄 ≈ **1.2 億次 `Check`** | 訓練期關閉 | **4～7 秒** |
| 每步字串插值記帳 | [BotSession.cs:236-244](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs#L236-L244) | 193,282 步無條件 `action.ToString()` 進兩條 Queue | `FastMode` 關閉，異常重跑才開 | **1～2 秒** |
| 反射呼叫事件檢查 | [LiveEventState.cs:83-128](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/LiveEventState.cs#L83-L128) | 每次裝箱＋`MethodInfo.Invoke` | 換編譯委派＋同 tick 結果快取 | **1～2 秒** |

另註：純重播測得的 16 秒本身還包含 `TapeReplay` 每步 193,282 次 `JsonElement.Deserialize`（[TapeReplay.cs:54](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/TapeReplay.cs#L54)）。因此優化後本機 i3 單局**推測可從 35 秒壓到 12～18 秒（快 2～3 倍）**！花 1 天實作，整個訓練期可省下數十小時 Colab 算力。

### 6.2 環境數、IPC、中途存檔與吞吐目標
- **部署與 IPC**：發布 `.NET 10` `linux-x64` self-contained 執行檔（[Microsoft 文件](https://learn.microsoft.com/en-us/dotnet/core/deploying/)），新增 `--root <path>` 參數免除 [Program.cs:246-252](file:///D:/UW4_GAME/src/Uw4.Bot/Program.cs#L246-L252) 尋找 `BRIEF.md` 的限制。每個環境一個常駐 C# 子程序，stdin/stdout 傳 **JSON Lines**（`reset` / `step` / `snapshot` / `close`），每局 250 步×~3 KB ≈ **0.75 MB**，IPC 開銷極低（推測 < 2%）。
- **每台開幾個環境**：8 vCPU / 50 GB RAM 優先壓測 `n_envs = 6, 7, 8, 12`，主推薦 **`n_envs = 7`**（留 1 核給 Python / PyTorch `torch.set_num_threads(1)` 與系統）。單子程序 RAM 推測 180～300 MB，7 個僅 ~2 GB，遠低於 50 GB 上限。因 SB3 `SubprocVecEnv` 是**逐宏步同步、各 env 獨立 auto-reset**，單一 12,000 天長局不會卡住整個 batch。
- **中途存檔（要！但有嚴格閘門）**：僅在 `GameSession.CanSave == true`（[GameSession.cs:364-370](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L364-L370)）存下 160～240 個課程起點（`World.ToJson()` ＋ `ExportEventProgress()`），以 `StartGame(..., resumeFromSave: true)`（`L115-117`）＋ `EventEngine.Restore`（[EventEngine.cs:184](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.cs#L184)）載入。**前提**：須通過「快照續推 == 開局前綴重播續推」0 分歧驗證，不符則退回前綴重播。

| 情境 | 單帳號吞吐（完整局等值／小時） | 雙帳號合計 | 備註 |
|---|---:|---:|---|
| 優化前（純採樣 320 局/hr 扣訓練評估） | 180～240 | 360～480 | 依題目實測 8 局 90 秒 |
| **優化後（推測快 2 倍）** | **360～480** | **720～960** | 完整局平均 ~15–20 秒/env |
| 優化後短課程（C1/C2/C3） | 1,000～1,500 短局 | 2,000～3,000 短局 | 單局僅完整局 10%～35% 長度 |

### 6.3 斷線續跑與 GPU 決策
- **斷線續跑**：Colab VM 壽命動態回收（[Colab FAQ](https://research.google.com/colaboratory/faq.html)）。訓練寫入本地 `/content/run`，每 **10 分鐘或 20,000 宏步**以「先寫 `.tmp` 再 `os.replace`」原子同步到 Google Drive：`model.zip`（含 optimizer）、`obs_rms.npz`、`curriculum_state.json`、`go_explore.sqlite`、`eval_history.csv`。重連執行 `--resume latest` 無縫續跑。
- **雙帳號分工**：帳號 A 跑主線 PPO 訓練；帳號 B 跑獨立第二隨機種子／消融實驗，並定時拉取最新 checkpoint 跑固定 32 種子驗證與重播錄帶。
- **GPU 要不要用？不要等！** 模擬器只吃 CPU；策略網路 `pi=[256,256], vf=[256,256]` 總參數僅約 **24.3 萬**（輸入 196、輸出 40）。每次 PPO 更新（`n_steps=2048, batch=256, epochs=4`）在 CPU 僅需 **~0.3～0.8 秒（推測）**，不到總耗時 2%。直接用 High-RAM CPU 開跑，有免費順手分到 T4 且不砍 CPU 核數才開，絕不卡在 GPU 分配中。

---

## 7. 訓練階段

採「**先打穿伍丁 #5，驗證成功再移植拉斐爾 #0**」。固定切分 **訓練種子池**（5001～5999）、**驗證種子池**（固定 32 顆，例如 6001～6032，只看指標不回傳梯度）與 **盲測種子池**（凍結後由 commit-reveal 產生 48 顆）。

| 階段 | 局數預算（完整局等值） | 估計宏步數 | 雙帳號時數（優化後／前） | 成功門檻（32 驗證種子） | 停損條件 |
|---|---:|---:|---:|---|---|
| **0. 驗收與基準** | 120 | ~3.5 萬 | 0.2／0.4 hr | 6 道環境閘門全過；鎖定新執行器腳本基準 | 任一閘門失敗即停修 |
| **1. 示範與 Masked BC** | 256 | ~7 萬 | 0.4／0.8 hr | BC 完賽率 ≥ 新腳本 70%，首證日 ≤ 新腳本 +20% | 候選覆蓋率 < 90% 先補動作 |
| **2. 短課程 JSRL-PPO** | ~350（1,200 短局） | ~18 萬 | 0.6／1.2 hr | C1 ≥ 95% 完賽；C2 達標率比 BC +15% 或省日 ≥ 15% | 連 3 輪無升 → 查獎勵／遮罩 |
| **3. 伍丁完整局 R1** | 3,000 | ~75 萬 | 3.5／7.5 hr | **完賽 ≥ 60%（20/32）**、顯著勝 BC 與原 p44、**P50 ≤ 4,000 天**、最快 < 3,500 天 | 連 3 次驗證（1,152 局）Δ完賽 < 2% 且 Δ日 < 100 |
| **4. 伍丁衝刺 R2（+Go-Explore）** | 4,000 | ~90 萬 | 4.5／10 hr | **完賽 ≥ 75%（24/32）**、**P50 ≤ 2,800 天**（衝刺 ≤ 2,200 天） | 同上或過擬合訓練種子 |
| **5. 拉斐爾移植＋雙角盲測** | 2,500＋480 盲測 | ~70 萬 | 4.0／8.5 hr | 拉斐爾完賽 ≥ 50%、**P50 ≤ 4,500 天**、最快 < 3,500 天；雙角盲測與重播 100% 一致 | 連 3 輪無升 → 啟用備案 |

### 失敗診斷與備案決策樹
1. **偏離示範就早死**（前期戰敗／斷糧 > 30%）→ 補 1 輪 DAgger，並檢查底層安全層撤退與補給線。
2. **集體卡在同一張證**（例：非洲 E124 2,000 勢力）→ 用 Go-Explore 按 `(7證位元, 大海區, 資金分桶)` 存狀態庫分岔試跑，補進 C2 課程並查是否缺原子指令。
3. **Entropy 急降至 < 0.05 提前鎖死** → 調高 `ent_coef` 至 `0.03`，放寬 `clip_range` 至 `0.25`，重試不同種子。
4. **兩次診斷後全局 PPO 仍贏不過新腳本（最終保底備案）** → 縮小學習範圍為「**前 800 天開局經濟＋首次跨區出航與改船決策器（~40 步／局）**」，後半段接凍結腳本。題目更短、訊號更密，仍能用配對盲測誠實量化「AI 學到的省日貢獻」。

**PPO 首輪建議超參數**：`lr = 1e-4`（線性退火至 `2e-5`）、`n_steps = 512`（×7 env = `3,584` 步／輪）、`batch_size = 256`、`n_epochs = 4`、`gamma = 0.995`、`gae_lambda = 0.95`、`clip_range = 0.2`、`vf_coef = 0.5`、`max_grad_norm = 0.5`、`ent_coef = 0.02 → 0.005`、`target_kl = 0.03`。

---

## 8. 和 Dot 的公平比較

**一定要共用同一套修好的執行器、觀測介面、合法動作與亂數隔離口徑！** 若不共用，「同一艘船、兩種船長」的影片命題就會破功——觀眾無法分辨誰贏在演算法、誰贏在「會改 5 貨艙」。

### 不干擾 GitHub 分支與 Actions 的協作方式
我們嚴格**不碰** `cloud/independent-speedrun-20261205`，也**不啟用**任何 GitHub Actions。做法如下：
1. 在我方獨立分支（`rl/speedrun-env`）新增隔離命名空間 `Uw4.Bot.Arena`（待建新檔）：
   - `ISpeedrunPolicy.cs`：單一純介面 `int SelectAction(in ArenaObs obs, ReadOnlySpan<bool> mask)`（策略端**完全拿不到** `GameSession`、`World` 或 `RngState`！）。
   - `ArenaSpec.json`：鎖定 40 槽語意、196 維特徵順序、12,000 天／600,000 步／14 分鐘上限與 SHA-256 契約指紋。
   - `AtomicExecutor.cs`：共用原子執行器與確定性事件探針。
   - `ArenaAudit.cs`：動作帶錄製、擴充雜湊、RNG 隔離與結局憑據檢查。
2. 驗收通過後由**主人核准合進 `main`**（或打包為版號快照），Dot 自行決定何時 `merge main` 接上 `ISpeedrunPolicy`。若 Dot 另有不走 40 槽的自由規劃器，則列為「開放上層副榜」，**正式主榜一律用同執行器組**。

### 五臂盲測矩陣與計分口徑
- **五臂**：`p44-orig`（原版基準，註明舊／新 RNG 口徑）、`Random-Legal`（合法隨機）、`BC-Only`（純模仿）、`Dot-Planner`（傳統演算法）、`RL-PPO`（學習策略）。
- **防偷看盲測種子（Commit-Reveal）**：雙方先凍結 commit hash，再由主人公布一組隨機鹽值 `salt`，用 `SHA256(salt + ":" + hero + ":" + i)` 產生 **48 個伍丁**＋**48 個拉斐爾**未見種子，排除歷史診斷與保留種子（`1..8, 23, 101, 137, 149, 173, 197, 223, 251, 277, 307, 331, 359, 383, 409, 431, 457, 487`）及全部訓練／驗證種子。
- **排序與報表**（完全對齊 [Dot_OBJECTIVES.md:7](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_OBJECTIVES.md#L7)）：① 合格完賽率；② 含未完賽（排最後記 $\infty$）的 P10／P50／P90（nearest-rank）；③ 同種子配對勝／平／敗與 Wilcoxon 檢定；④ 另透明列報 **訓練 CPU 時數** 與 **單局推論時間**。

---

## 9. 影片呈現

### 9.1 訓練過程必記資料
1. **固定 3 顆展示種子進化帶**：開訓前先鎖定（1 簡單、1 中等、1 舊 Bot 卡死），保存「隨機 → 純 BC → 早期 PPO → 末期 PPO → Dot」各階段完整動作帶。
2. **訓練曲線 CSV**：累計局數、累計宏步、累計 CPU 小時、32 驗證種子完賽率、P10/P50/P90 天數、首證日、平均改貨艙日、首次測量員上任日、entropy、value loss。
3. **「華梅解說」決策日誌（JSONL）**：每次宏決策必記欄位如下：

| 欄位 | 範例 | 影片用途 |
|---|---|---|
| `step` / `day` / `town` | `14 / 38 / 巴斯拉` | 對齊畫面時間軸與字幕 |
| `top3_actions` | `[{28:"改5貨艙", p:0.54}, {22:"跑商", p:0.31}, {0:"推主線", p:0.10}]` | 右下角顯示 **AI 思考機率條**，拍出「猶豫與取捨」 |
| `value_pred` | `+1.79`（換算預估 ~2,520 天通關） | 顯示 AI 對這局勝算的即時信心曲線 |
| `actual_days` / `gold_delta` | `+2 天 / -4,000 金` | 對照「預期 vs 實際後果」，拍出預估落空如何改判 |
| `tape_op_start..end` | `1042..1089` | 自動剪輯定位（關鍵決策停頓 2 秒、跨洋 16–32× 快轉） |

### 9.2 怎麼挑最好的一局與錄影鏈修補
- **挑片口徑（不櫻桃採摘）**：在 **48 顆盲測種子**中，只篩選同時滿足 `7/7 證 + EndingRequested + 官方 End cue + 單一世代 + 獨立重播 100% 一致` 的合格原局帶，按「最少遊戲天 → 最少合法步數」挑出展示局。畫面明確標示「**48 盲測最快：X 天（全體中位數：Y 天，完賽率 Z%）**」。
- **修補錄影鏈斷層**：現有 `video-tape`（[Program.cs:189-219](file:///D:/UW4_GAME/src/Uw4.Bot/Program.cs#L189-L219)、[TrialDriver.cs:186-220](file:///D:/UW4_GAME/src/Uw4.Bot/Video/TrialDriver.cs#L186-L220)）從標題開局且寫死休達 `TrialPolicy`，不能直接播 `uw4-action-tape/1`。須新增 `tape-to-video` 工具：從**相同 `newgame_N` 開局模式**重送已驗證的原局動作帶，輸出 `video.tape.jsonl` 給 Godot [VideoDriver.cs:312-345](file:///D:/UW4_GAME/src/Uw4.Godot.Verification/VideoDriver.cs#L312-L345) 逐筆核對 `RuleSig／FlowSig`，**並實際人工檢視成片確認官方結局名單動畫 `eva/(10+hero)`（[EventEngine.cs:556](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.cs#L556)）完整播完**。

---

## 10. 前 15 個開工任務

實作由 **Opus** 負責，設計與審查由 **Neon／Codex** 交叉把關。預估總前置開發約 **6～9 工作天（推測）** 即可開訓。

| ID | 任務內容 | 審查 | 依賴 | 估時 | 完成條件（DoD） |
|---|---|---|---|---:|---|
| **T01** | 凍結 `ArenaSpec.json`、`ISpeedrunPolicy` 與版本／資料 SHA-256 指紋 | Neon+Codex | — | 0.5d | 40 槽語意、196 維欄位、上限、操作口徑定稿並簽核 |
| **T02** | 實作 `FastMode` 效能優化（關訓練期 `Oracle` 雙序列化與招牌掃描、`Remember` 字串配置） | Codex | T01 | 0.5d | 伍丁 S23 同動作帶重播 0 分歧，本機單局時間實測下降並留數據 |
| **T03** | 實作 `DeterministicEventProbe` 取代 `LiveEventState` 反射暫寫與擲骰 | Neon+Codex | T01 | 1.0d | 不寫主局欄位、不呼 `EventsAtFacility`、類別 0 回傳精確名義機率 |
| **T04** | 擴充 `ActionTape.StateHash` ＋作弊稽核器（靜態禁呼掃描＋雙盲 RNG 擾動測） | Codex | T03 | 0.5d | 涵蓋艙位／船況／份額／勢力／事件進度；故意注入偷看骰子能被抓出 |
| **T05** | 原子指令 A：甲板頁切換＋Hungarian 互換配置＋全職位換裝（修未上艙穿裝） | Neon | T01 | 1.0d | 取消率 < 5%、開局有測量員即刻上任、無效裝備自動卸換 |
| **T06** | 原子指令 B：中／大型船 5 貨艙改造、追加帆、戰艦改造、買船去門檻化 | Codex | T01 | 1.0d | 伍丁與拉斐爾實測能成功改出 5 貨艙中型船與 4 砲台連射砲戰艦 |
| **T07** | 原子指令 C：跑商背包／投資／威壓（名義勝率）／攻港獵艦／地方艦隊保護 | Neon | T03 | 1.0d | 謝爾、易安等主線必要人不會被誤外派；各指令單元測試全過 |
| **T08** | 改造 `BasePlayer` 支援 `StepMacro()` ＋196 維觀測與 `Discrete(40)` 遮罩 | Neon+Codex | T05–T07 | 1.0d | 零日防刷生效、無 `NaN/Inf`、永不出現全 0 遮罩 |
| **T09** | C# 常駐子程序 `rl-worker`（JSONL）＋Python `Uw4MacroEnv` | Codex | T08 | 0.5d | 連續跑 50 局無記憶體洩漏、子程序崩潰可自動重啟 |
| **T10** | 執行 6 道環境驗收閘門（決定論、等價、32 局隨機、9 項漏洞、RNG 隔離） | Neon+Codex | T04, T09 | 0.5d | 驗收報告全綠；產出新執行器腳本基準成績 |
| **T11** | 建立 `CanSave` 安全點快照庫（C1/C2 課程起點）與一致性測試 | Codex | T09 | 0.5d | 快照續推 vs 前綴重播雜湊 100% 一致（不符改前綴快取） |
| **T12** | 打包 `linux-x64` self-contained ＋Colab 雙帳號壓測（`n_envs=6/7/8/12`）與斷線續跑 | Neon | T02, T09 | 0.5d | 實測 `libicu` 等相依正常、拔線重連 `--resume latest` 無縫續跑 |
| **T13** | 端到端錄影鏈冒煙測試（`tape-to-video` → Godot 播到結局名單） | Neon | T10 | 0.5d | 實際渲染出至少 1 段含官方結局名單的驗證短片 |
| **T14** | 蒐集 256 局多變體腳本示範＋訓練加權 Masked BC 並評估 32 驗證種子 | Neon+Codex | T10, T12 | 0.5d | 候選覆蓋率 ≥ 90%，BC 完賽率達新腳本 70% 以上 |
| **T15** | 啟動階段 2 短課程 JSRL ＋階段 3 伍丁 `MaskablePPO` 首輪訓練 | Neon+Codex | T11, T14 | 1.0d | 產出首份 32 驗證種子進度報告與 3 展示種子早期動作帶 |

---

## 11. 風險與早期預警

| 風險 | 嚴重度 | 機率 | 最早出現的警訊指標 | 提早處置對策 |
|---|---|---|---|---|
| **修好執行器後新腳本已很快，PPO 贏不過它** | 高 | **高** | 階段 3 跑 1,500 局後 PPO 仍落後新腳本或純 BC | 檢查動作是否太死板、拉高探索；若真的打不贏也誠實拍成「規則 vs RL」對照結果（同樣具看點）。 |
| **非洲 E124 2,000 勢力等硬瓶頸卡死** | 高 | **高** | 失敗局 > 40% 停在 5/7 或 6/7 且卡非洲（純投資上限僅 1,534，差 466，[Dot_RESULT.md:25](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L25)） | 確認執行器涵蓋遺跡、攻港、發展度提升與海戰戰果，並開 C2 專屬非洲破局課程。 |
| **宏動作偷偷代做上層規劃** | 高 | 中 | 隨機對照通關率 > 5% 或首證率 > 50% | 立刻拆細該宏動作、移除隱藏的目標評分啟發式。 |
| **隱性 RNG 洩漏或跨平台分歧** | 極高 | 中 | 雙盲 RNG 擾動測出 `obs/mask` 差 1 bit，或 Windows／Linux 雜湊不同 | T04/T10 強制攔截；任何改動合併前重跑雙盲測試。 |
| **BC 切 PPO 崩潰或鎖死** | 中 | 高 | 第 1 次 PPO 更新後完賽率腰斬，或 entropy < 0.05 | Critic 先暖訓 3 epoch、BC 加 label smoothing、`β_KL` 退火。 |
| **變長宏步造成 Value Loss 震盪** | 中 | 中 | 連續 5 輪 `explained_variance < 0.2` | 改用 CleanRL 時間感知折扣 $\gamma_d^{\Delta d_t}$，調整獎勵縮放。 |
| **Colab 限速／斷線／Drive I/O 卡頓** | 中 | 高 | 吞吐掉 > 40% 或未滿 2 小時回收 | 先寫本地 `/content` 再背景同步 Drive、每 10 分鐘原子存檔、雙帳錯峰。 |
| **錄影管線拖到最後才炸** | 中 | 中 | 無頭通關但 Godot 重播在中途分歧 | **T13 在開訓前就跑通**，不等訓練完才測。 |

---

## 12. 題目漏了什麼／哪裡不切實際（直白說）

1. **「前 5%」沒有真人樣本就不能說贏過 95% 真人玩家**：以 59 套獨立策略全勝推算的單側 95% 上界 $1 - 0.05^{1/59} = 4.95\%$（[Dot_RESULT.md:95](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L95)），**只代表在「我們定義的 59 套 AI 策略母體」裡前 5%**。要說贏真人，至少要補幾局真人熟手（例如主人自己）在**同版 Core**上的實跑當標尺。
2. **首輪就期待 RL 追上「熟手 1,300～2,500 天」過於樂觀**：原 Bot 伍丁 6,442 天且完賽率不到四成。題目同時提了「不超過 10 年（3,650 天）」與「熟手 1,300～2,500 天」，兩者差了快一倍。務實的節奏是：**第一輪先把伍丁壓到 60%+ 完賽、中位數 ≤ 3,500～4,000 天（十年內）**；第二輪再靠 SMDP 客製網路、細化經濟動作與更多算力衝刺 1,800～2,500 天。
3. **拉斐爾 #0 的難度被低估，不應與伍丁平行搶算力**：伍丁開局 17 萬、3 船、10 貨艙；拉斐爾只有 3 萬、2 貨艙，還多了雅典 E50 先行、跨洋送禮與易安／克莉絲汀娜／阿爾留隊依賴（[gpt_algorithm_direction.md:39-47](file:///D:/UW4_GAME/artifacts/audit/gpt_algorithm_direction.md#L39-L47)）。務必先把伍丁完整跑通並確認 RL 有效，再移植拉斐爾。
4. **漏了「修好執行器」的歸因拆帳**：若直接拿舊 Bot（6,442 天）跟「新執行器＋RL（假設 2,800 天）」比，觀眾會以為 3,642 天全是 RL 學的——其實可能 **2,000 天來自修甲板／5 貨艙，1,642 天才是 RL 學的（推測）**。影片必須完整列出 **「舊 Bot → 新執行器腳本 → 純 BC → RL」** 四根柱子。
5. **漏了「全圖內部資訊」在人機對比時的觀感風險**：允許讀跨港即時物價、視野外敵艦與寶物精確座標，在 **RL vs Dot** 完全公平；但若拿來跟「主人自己玩幾年通關」並排，懂遊戲的觀眾會指出 AI 開了透視。影片開場必須大方講清楚資訊規則。
6. **漏了工作區版本漂移與 Linux 相依風險**：目前本機 `Uw4.Bot` 已經有 Phase 4.5 的未凍結改動（例如 [QuestPlayer.cs:630,956](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/QuestPlayer.cs#L630)、[PortManager.Refit.cs:199](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Refit.cs#L199)），與題目寫的 Phase 4.4（`2915115`）不同。開工第一步必須先切乾淨基準分支並鎖定 `data/`、`saves/` 雜湊；同時先在 Colab 驗證 `.NET 10` self-contained 所需的 `libicu`／`libssl`／`zlib` 相依。

---

### 參考文獻與工具連結
- Stable-Baselines3 `2.9.2`：https://pypi.org/project/stable-baselines3/2.9.2/
- sb3-contrib `2.9.2`：https://pypi.org/project/sb3-contrib/2.9.2/ ｜ MaskablePPO 文件：https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html
- CleanRL PPO：https://docs.cleanrl.dev/rl-algorithms/ppo/ ｜ Gymnasium 時限處理：https://gymnasium.farama.org/tutorials/gymnasium_basics/handling_time_limits/
- Schulman et al. (2017) PPO：https://arxiv.org/abs/1707.06347 ｜ GAE (2016)：https://arxiv.org/abs/1506.02438
- Huang & Ontañón (2022) Invalid Action Masking：https://arxiv.org/abs/2006.14171
- Sutton, Precup & Singh (1999) Options / SMDP：https://www.sciencedirect.com/science/article/pii/S0004370299000521
- Ng, Harada & Russell (1999) 潛在函數塑形：https://people.eecs.berkeley.edu/~pabbeel/cs287-fa09/readings/NgHaradaRussell-shaping-ICML1999.pdf
- Uchendu et al. (2023) Jump-Start RL：https://arxiv.org/abs/2204.02372
- Ross, Gordon & Bagnell (2011) DAgger：https://proceedings.mlr.press/v15/ross11a.html
- Ecoffet et al. (2021) Go-Explore：https://www.nature.com/articles/s41586-020-03157-9
- .NET 自含式部署：https://learn.microsoft.com/en-us/dotnet/core/deploying/ ｜ Colab FAQ：https://research.google.com/colaboratory/faq.html
