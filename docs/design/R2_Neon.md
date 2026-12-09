# 《大航海時代 IV》強化學習最快通關提案：第二輪交叉審查（Neon／R2，2026-12-05）

> 本輪交叉審閱 [題目.md](file:///D:/UW4_GAME/artifacts/discuss_rl/題目.md)、[R1_Neon.md](file:///D:/UW4_GAME/artifacts/discuss_rl/R1_Neon.md)、[R1_Opus.md](file:///D:/UW4_GAME/artifacts/discuss_rl/R1_Opus.md) 與 [R1_Codex.md](file:///D:/UW4_GAME/artifacts/discuss_rl/R1_Codex.md)，並就爭議點實查 `src/` 與外部文獻。不改任何檔案；推估值一律標「推測」。

### 開頭先列 4 項 R2 實查自省與新證據

在評論兩家之前，先修正我自己 R1 的四個錯誤或遺漏：

1. **快照還原權限**：我 R1 主張 `StartGame(..., resumeFromSave: true) + EventEngine.Restore`，實查 [Uw4.Core.csproj:11](file:///D:/UW4_GAME/src/Uw4.Core/Uw4.Core.csproj#L11) 與 [GameSession.cs:228](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L228)，`EventEngine` 是 `internal` 且僅開放 `Uw4.Core.Tests`；即使改走官方 [SystemMenuFlow.cs:122-223](file:///D:/UW4_GAME/src/Uw4.Core/Flow/SystemMenuFlow.cs#L122-L223) 存讀檔，也會改 `SaveCount`、換 `WorldEpoch`、保留讀檔前 `RngState` 並呼叫 `RollLoadPrelude()`，且截斷 `pid ≥ 200` 經驗。
2. **零日折扣稅**：我 R1 用步級 `γ = 0.995` 配 `Discrete(40)`，一個 0 天切甲板動作會把未來價值 `V ≈ 1.0–1.5` 折掉 `0.005V`，在 `H = 12,000` 下相當於憑空扣 **60～90 遊戲天**；且 R1 塑形公式寫 `γ_eff` 卻配 SB3 固定 `γ`，會破壞策略不變性。
3. **未上艙換裝**：我 R1 推測需暫放空艙，實查 [DeckFlow.cs:428-475](file:///D:/UW4_GAME/src/Uw4.Core/Flow/DeckFlow.cs#L428-L475)，`DeckOpKind.Roster`（海員一覽，`L137-138`）已直接支援對 `CompanionPool()` 送 `PanelOpKind.EquipSlot`，不必暫放。
4. **新增禁呼與改艙費**：R1 漏封 [GameSession.cs:216-225](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L216-L225) 的 `ScriptWind`（可覆寫每日風向陣風）；另 R1 影片範例寫「改 5 貨艙 `-4,000 金`」有誤，實查 [ShipyardRules.cs:495-527](file:///D:/UW4_GAME/src/Uw4.Core/Rules/ShipyardRules.cs#L495-L527)，非砲台艙互換免費，拆砲台反而退半價差額。

---

## 1. 方法選擇

- **（1）同意誰的哪一點**
  - 同意 **Opus 與 Codex** 定調主線為「確定性底層執行器 ＋ Masked BC 暖啟動 ＋ `MaskablePPO`」，首版套件用 `sb3-contrib 2.9.2`（經查發布於 2026-10-26，亦為最後支援 Python 3.10 的版本；[sb3-contrib PyPI](https://pypi.org/project/sb3-contrib/2.9.2/)、[MaskablePPO 文件](https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html)）。
  - 同意 **Opus** 把 **Bot-p46（新執行器＋舊規則）** 單獨列為核心對照臂，避免把修底層的功勞算到 RL 頭上。
  - 同意 **Codex** 增加「小樣本純 RL 開局短課程消融」，實測示範到底省下多少探索。
  - 同意兩家把 Go-Explore 定位為訓練期卡點探索工具，不作正式主線。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 把 Go-Explore 簡化為「背單一種子、正式成績不能用」。原論文（[arXiv:2004.12919](https://arxiv.org/abs/2004.12919)／[Nature 2021](https://www.nature.com/articles/s41586-020-03157-9)）第二階段本就包含 robustification，會把探索軌跡蒸餾為無回滾策略；不當主線的真正理由是兩階段在 Colab CPU 成本偏高，且需把成果轉回合法前綴庫。
  - 反對 **Opus** 在第一輪把 CEM 黑箱調參並列為對照組。它只調 6～20 個旋鈕，影片說服力弱，不應在首輪稀釋算力；應如 Codex 所言，留作全局 PPO 停損後的備案。
  - 糾正 **Opus** 引文年份：JSRL（[arXiv:2204.02372](https://arxiv.org/abs/2204.02372)）預印本為 2022，正式刊登於 **ICML 2023**。
- **（3）另外兩家有而我漏掉的**
  - **Codex** 的純 RL 短課程開局消融。
  - **Opus** 在方法主線即明訂 **Bot-p46** 獨立臂（我 R1 第 12 題提了四根柱子，第 8 題五臂卻漏放）。
- **（4）修正後的最終立場**
  - 主線定案為「**修好執行器 ＋ 多變體天數加權 Masked BC → JSRL 課程 ＋ `MaskablePPO`（`sb3-contrib 2.9.2`）**」；若變長宏步造成 value 震盪，第二版切單檔 [CleanRL PPO](https://docs.cleanrl.dev/rl-algorithms/ppo/) 實作 SMDP 時間折扣。Go-Explore 僅作難關前綴生成器；補 1 組低成本純 RL 開局消融；CEM 僅作停損備案。

---

## 2. 底層執行器要先修什麼

- **（1）同意誰的哪一點**
  - 同意 **Codex** 為每個指令訂統一回傳契約（`outcome ∈ {done, partial, blocked, interrupted, failed, already_done}`、`reason`、`elapsed_ticks`、`accepted_steps`、`tape_first..last`、`state_delta`）與**冪等性**（連送兩次改 5 格回 `already_done`）。
  - 同意 **Codex** 查證伍丁起跑資源：[saves/README.md:22](file:///D:/UW4_GAME/saves/README.md#L22) 與 [event_all_scripts_5.json:39](file:///D:/UW4_GAME/data/event_all_scripts_5.json#L39) 證實開場前 7 萬金、E37 加 10 萬成 17 萬且收 #32–35；[newgame_5.json:17642-17648](file:///D:/UW4_GAME/saves/newgame_5.json#L17642-L17648) 三船貨艙確為 **5、4、1（共 10 格）**。
  - 同意 **Opus** 以結局閉包動態建立 `KeepInFleet(人)`，且只留隊到依賴事件完成。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 稱 `PortManager.Refit.cs` 現行改造門檻為 100 萬。實查 [PortManager.Refit.cs:62,236](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Refit.cs#L236)，`1,000,000` 是 `NoWarRefit` 的 Phase 3.9 退回值，現行 `WarRefitGold` 為 **60 萬（有地方艦隊）／80 萬（無）**；另「改艙免費」僅對 7/9/10 艙成立，[ShipyardRules.cs:511-527](file:///D:/UW4_GAME/src/Uw4.Core/Rules/ShipyardRules.cs#L511-L527) 顯示增砲台收全額差、**拆砲台退半價差**。
  - 反對 **Opus** 漏掉 `REFIT_SAIL`（追加帆）並把 `ProxyFleet`/`Subjugate` 降到 P2。追加帆每面僅 1,000 金、工期 2 天（`PortManager.Refit.cs:86,250-270`、`ShipyardRules.cs:450-476`），伍丁 2、3 號船開局 `sail_config` 都是 `[1,1,1]`（[newgame_5.json:20325,20404](file:///D:/UW4_GAME/saves/newgame_5.json#L20325)），提速性價比極高；而 `ProxyFleet` 在拉斐爾 p44 貢獻主力跑商 **5.2 倍**淨利（[gpt_audit_report.md:40](file:///D:/UW4_GAME/artifacts/audit/gpt_audit_report.md#L40)），放 P2 太晚。
  - 反對 **Opus** 將 `DeckPage` 完成條件寫成「`FlagshipCabinPersonIds` 等於該頁登錄內容」。[DeckRules.cs:391-424,497](file:///D:/UW4_GAME/src/Uw4.Core/Rules/DeckRules.cs#L391-L424) 顯示頁 0..2 未登錄前會觸發 `AutoArrange`（且填娛樂／單人房會合法擲骰），換船或缺人時 `UsePreset` 會跳過不符條件者；DoD 應改為核對實際結果符合 `AutoArrange`/`UsePreset` 且 `HeldPersonId == 236`。
  - 反對 **Codex** 把 `BuyCargo`/`SellCargo`/`Sail`/`Supply`/`Visit` 全升為 P0 交給上層策略決策。它們應是**執行器內部**原子函式，而非直接塞進 RL 動作空間；否則決策序列暴增。
  - 補充 **Codex** 對伍丁貨艙的漏算：Codex 只說「測 4 格船改 5 格」，但實查 [newgame_5.json:20258-20415](file:///D:/UW4_GAME/saves/newgame_5.json#L20258-L20415)，**3 號船「阿拉伯武裝輕快船」（#9）有 3 間兵員室＋2 間砲台、僅 1 格貨艙**，把 3 間兵員室換貨艙可 **0 金幣擴成 4 格**（拆 1 砲台變 5 格還退錢），三船合計可從 **10 格擴至 14～15 格**，不只有 4→5 一格空間。
- **（3）另外兩家有而我漏掉的**
  - **Codex**：`already_done` 冪等語意、統一回傳欄位、換船後重驗／重登錄配置頁、買到／穿上／生效三段核對（對應 [AbilityRules.cs:124-151](file:///D:/UW4_GAME/src/Uw4.Core/Rules/AbilityRules.cs#L124-L151)）。
  - 自查補入：`DeckOpKind.Roster` 可直接替未上艙同伴穿裝（取代 [PortManager.Deck.cs:248-254](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.Deck.cs#L248-L254) 的旗艦艙位限制）；[RemodelSession.cs:166-206](file:///D:/UW4_GAME/src/Uw4.Core/Rules/RemodelSession.cs#L166-L206) 確認伍丁唯一艙跳過禮拜室 18；[PortManager.cs:1396](file:///D:/UW4_GAME/src/Uw4.Bot/Player/PortManager.cs#L1396) 註解把 17 飼養室誤寫為參謀室（見 [deck_rooms.json:142-164](file:///D:/UW4_GAME/data/deck_rooms.json#L142-L164)）。
- **（4）修正後的最終立場**
  - 採「**內部原子層（16 指令，含冪等與標準回傳）＋上層宏按鈕**」兩層設計。P0 必做：甲板切頁／登錄／互換（匈牙利匹配＋確認手上無人）、`Roster` 全職位換裝（含測量／駕駛／砲術／觀察／劍術與舊武防替換）、商船擴艙（含 2/3 號船與拆砲退款、保留原船選項）、追加帆、戰艦改造、買船汰換、`KeepInFleet` 動態保護、跑商背包、簽約／投資；P1 必做：威壓（`el ≥ 200` 且持本區證，[SchemeRules.cs:257](file:///D:/UW4_GAME/src/Uw4.Core/Rules/SchemeRules.cs#L257)，名義勝率 `clamp((idx-250)/200,0,1)`，[SchemeRules.Settle.cs:157](file:///D:/UW4_GAME/src/Uw4.Core/Rules/SchemeRules.Settle.cs#L157)）、停戰／親善、攻港／獵艦、遺跡探索、地方艦隊（[ProxyFleetRules.cs:12-25,68](file:///D:/UW4_GAME/src/Uw4.Core/Rules/ProxyFleetRules.cs#L12-L25)）。導航、補給、選貨背包與海戰微操全交規則。

---

## 3. 環境介面

- **（1）同意誰的哪一點**
  - 同意兩家拆開 [BasePlayer.cs:113-131](file:///D:/UW4_GAME/src/Uw4.Bot/Player/BasePlayer.cs#L113-L131) 的 `Run()` 與私有 `OneStep()`，於靠港待機、宏動作完成／阻塞／逾時（45～60 天）、取證、關鍵劇情選單交回控制權。
  - 同意 **Opus** 把 **甲板配置模式** 設成 `MultiDiscrete` 平行副頭，並保留預留槽位。
  - 同意 **Codex** 在協議加 `decision_id` 防過期索引，並附候選詮釋資料（`action_key, eta_days, price, nominal_p, mask_reason`）。
  - 同意兩家用 `-Δd/H - εΔn + PBRS + terminal`（每日 48 tick，[Calendar.cs:43](file:///D:/UW4_GAME/src/Uw4.Core/Time/Calendar.cs#L43)），終局 `Φ = 0`（[Ng et al., 1999](https://people.eecs.berkeley.edu/~pabbeel/cs287-fa09/readings/NgHaradaRussell-shaping-ICML1999.pdf)），不把交易額／勝場／支線數納入獎勵。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 把 `Refit(3)` 也掛進 `MultiDiscrete([48, 4, 3])` 副頭。經查 `sb3-contrib 2.9.2`（[MaskablePPO 文件](https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html)），`MultiDiscrete` 遮罩是長度為各頭總和（`48+4+3=55`）的 1D 布林陣列，**各頭在給定狀態下條件獨立，無法做聯合資源遮罩**。頭 0 選 `BuyShip`／`Invest`、頭 2 選 `Refit(warship)` 時，個別夠錢但合併會超支！只有 **0 金幣、0 天** 的 `DeckMode` 適合做平行副頭；`Refit` 必須放回主頭。
  - 反對 **Codex** 首版直接做 `Discrete(96)` ＋逐列候選共享評分網路。`sb3-contrib` 預設 `MaskableActorCriticPolicy` 不支援逐列指標評分，須自寫 `Dict` 觀測與自訂 logits 頭，首版除錯成本高；且 96 槽在 1,536 局預算下探索過度稀釋，宜留到第二輪。
  - 反對 **Opus** 的 `Φ(s) = 0.3×持證 + 0.05×必經` 係數過大。伍丁唯一生產者必經有 26 個（[Dot_RESULT.md:21](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L21)），`Φ` 上界高達 **`3.4` > 通關獎勵 `+2.0`**，導致贏球最後一步單步獎勵反成 **`-1.4`**，對 GAE Critic 製造巨大負尖峰。
  - 反對 **Opus** 開訓就把訓練天數上限硬砍到 **4,000 天** 且設 `terminated=True`。p44 伍丁通關落在 5,902～10,422 天（[Dot_RESULT.md:58-72,114-115](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L58-L72)）；在還沒量出 Bot-p46 速度前硬砍 4,000 天，早期 rollout 可能 **0% 拿到 `+2.0`**！
  - 反對 **Codex** 首版硬綁 `γ = 1`，同時修正我 R1 的步級 `γ = 0.995`：`γ = 1` 在 300～1,200 步下回報變異大；但我 R1 的 `γ = 0.995` 會對 0 天動作課相當於 60～90 天的假折扣稅。
  - 反對 **Opus** 用 `Repair/Supply` 當唯一永開保底槽（滿血滿糧時會 0 日空轉），也反對把「90 天失敗 3 次封 60 天」藏進遮罩而不放進觀察（破壞馬可夫性）。
- **（3）另外兩家有而我漏掉的**
  - **Opus**：每主角固定名單 `Recruit` 槽、必滅勢力 `DestroyForce` 槽、失敗原因 one-hot、預留擴充槽（我 R1 單槽 `24`/`34` 太粗）。
  - **Codex**：`decision_id`、`action_key`、**OR 分支／劇情選項槽**（讓 AI 真能選 E12/E112、E228、E260–262）、獨立**遺跡探索槽**（補非洲勢力缺口）、過去 4 港折返歷史、以及單步操作跨過上限時保留原始 tick 並判超限。
- **（4）修正後的最終立場**
  - **動作空間**：語意固定 **`MultiDiscrete([52, 4])`**（依 [Huang & Ontañón, 2022](https://arxiv.org/abs/2006.14171) 遮罩，展平長度 56）。主頭 52 槽：7 區主線葉子、7 區撿證、7 區投資、1 結局、3 跑商檔位（1 趟／3 趟／籌到缺口）、6 固定招募名單、4 必滅勢力獵艦、3 攻港／遺跡探索／買圖裝、5 船艦改造（商船擴艙／追加帆／戰艦改造／買商船／買汰戰艦）、2 外交（威壓／停戰親善）、2 地方艦隊（新編／召回）、2 劇情 OR 選項（E12 vs E112 等）、1 保底推進（可獲利短商或安全 `Wait(1)`）、2 預留；副頭 4 選 1：`維持／航海／交易／戰鬥外交`（零金零日、自動同步裝備）。
  - **觀察空間**：固定 **~240 維 `Box(float32)`**，納入我 R1 七群組＋各槽剩餘冷卻、上次失敗原因、過去 4 港折返次數、承諾已耗日、遮罩副本。嚴禁 `seed` 與 `RngState`。
  - **獎勵與折扣**：`Φ(s) ∈ [0, 0.50]`（遠低於通關 `+2.0`），塑形係數嚴格等於訓練器 `γ`；因副頭已消掉主要 0 天步，首版 SB3 以 **`γ = 0.998` 對照 `γ = 1.0`** 做小消融，若 `explained_variance < 0.3` 改 CleanRL SMDP 時間折扣 `γ_d^{Δd_t}`（[Sutton et al., 1999](https://www.sciencedirect.com/science/article/pii/S0004370299000521)）。
  - **時限與截斷**：訓練上限採自適應退火 `H_train = max(4500, ceil(1.3 × 老師 P50))`；正式評估固定 12,000 天／600,000 步。嚴守 [Gymnasium 時限規範](https://gymnasium.farama.org/tutorials/gymnasium_basics/handling_time_limits/)：真正 `12,000 天／600,000 步` 設 `terminated=True`，牆鐘逾時與低於 12,000 的訓練提早切斷（若未進觀測）設 `truncated=True` 保留 bootstrapping。

---

## 4. 先驗知識和課程

- **（1）同意誰的哪一點**
  - 同意 **Opus** 的 **「AI 學會」三級證據標準**（模仿 → 配對超越老師 → 訓練種子反事實重播證明新打法），最能堵住誇大質疑。
  - 同意 **Opus** 主張 v1 課程優先用 **JSRL 合法前綴**而非快照。
  - 同意 **Codex** 在事件圖保留「記錄序號／當前腳本號／跳轉後腳本號」三元組，指出拉斐爾 E297 僅查說服標記與勢力、雅典 E50 的 #11 依賴在後續腳本；也同意 **E228 五題答題若用人寫答案，影片必須明講**。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 只用單一老師 **Bot-p46** 錄 64 種子示範。單一確定性規則的動作分布極窄，即使補 3 輪 DAgger（[Ross et al., 2011](https://proceedings.mlr.press/v15/ross11a.html)），仍會把策略鎖在 Bot-p46 的既有海域順序與資金習慣裡。
  - 反對 **Opus** 的 JSRL 晉級門檻硬寫「天數不輸老師才往前推」。在後段交棒帶，只要完賽率 ≥ 80% 且天數 ≤ 老師 × 1.05 就應前推，避免把 1,500 局耗在邊際收尾。
  - 反對 **Codex**「失敗局只取已確認有用的動作片段」缺少量化規則，容易變人工挑揀；須先寫死篩選條件（如前 600 天達首證或資金目標）。
- **（3）另外兩家有而我漏掉的**
  - **Opus** 的**反事實重播（counterfactual replay）**檢驗（訓練種子改回老師選擇，至少 3 個分歧點各省 ≥ 30 天才稱「發現新打法」）。
  - **Codex** 的事件三元組、拉斐爾 E297 跨腳本依賴細節，以及 E228 答題先驗揭露。
- **（4）修正後的最終立場**
  - **示範**：256 局＝Bot-p46（40%）＋ 8～12 種合規變體腳本（60%，打亂海域先後、改船與出航門檻），僅收合格完賽局與達標前 600 天片段，以天數加權 Masked BC（`label_smoothing = 0.05`）訓練；若偏航早死率 > 30% 補 1～2 輪 DAgger。
  - **課程**：v1 用 **JSRL 合法前綴**（`k = 75% → 50% → 25% → 0%`），全程混入 ≥ 20% 完整開局防遺忘，搭配非洲 E124、加勒比雙勢力、E12/E112 單區破局前綴；BC 切 PPO 先凍結 Actor 暖訓 Critic，弱 KL 退火歸零。
  - **誠實揭露**：結合我的「先驗／自學／禁語對照表」與 Opus 的「三級證據＋反事實重播」。

---

## 5. 環境驗收和作弊審查

- **（1）同意誰的哪一點**
  - 三家一致必測：雙盲 RNG 擾動不變性、擴充狀態雜湊 v2（補強 [ActionTape.cs:161-189](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/ActionTape.cs#L161-L189) 原僅 7 欄）、決定論＋Linux↔Windows 跨平台一致、腳本等價、合法隨機對照、漏洞紅隊、結局憑據。
  - 同意 **Codex** 將 `seed` 與 `RngState` 留在裁判側、不經協議傳給策略，並指出「前後簽章相同不足以證明沒偷看」。
  - 同意 **Opus** 增加**常數策略測試**與**評估起點強制拋錯測試**。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 把守衛 A（`TrySubmit/TryAnswer` 外查思考前後 `RngState`）當防偷看主力。實查 [LiveEventState.cs:83-124](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/LiveEventState.cs#L83-L124) 與 [EventEngine.Trigger.cs:18-42](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.Trigger.cs#L18-L42)，兩者都在 `finally` 原樣還原 `World.RngState`！守衛 A 與守衛 B（前後 World 雜湊）**完全抓不到「先偷擲再還原」**，只能抓漏還原的 bug；真正防線是 **RNG 擾動不變性＋靜態禁呼掃描＋純查詢探針**。
  - 反對 **Opus** 測試 D 把類別 0 條件簡化為「回傳 `p/1000`」。實查 [EventConditions.cs:55-60](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventConditions.cs#L55-L60)，`case 0` 擲 `Roll(1000)` 後回傳三值（`<p` 為 0、`==p` 為 1、`>p` 為 2）；若條件允許 `v=1` 或 `v=2`，`p/1000` 直接算錯，必須採我 R1 依 `Allowed(v)` 求和的精確公式。同時採納 Codex 提醒：實查 [event_all_scripts_5.json:42](file:///D:/UW4_GAME/data/event_all_scripts_5.json#L42)（E40 含三層巢狀 `class: 0`：`600 → 500 → 500`），多機率分支無法確定化簡時標「未知」。
  - 反對 **Codex** 把「取消直呼 `SelectBattleTarget`、展開複合 `SailStep`」當開訓前硬門檻。實查 [OceanFlow.cs:109-112,228-231](file:///D:/UW4_GAME/src/Uw4.Core/Flow/OceanFlow.cs#L228-L231)，`SelectBattleTarget` 仍重查 `BuildTargetOptions()`，皆為 Core 公開驗證入口；開訓前先共同凍結為雙方合法、同日平手並列 `accepted_steps` 與展開 `ticks`，不為介面改寫拖延開訓。
- **（3）另外兩家有而我漏掉的**
  - **Opus**：常數策略測試（各 8 局 0 通關且不卡死）、評估遇非 `newgame_N` 直接拋錯。
  - **Codex**：裁判／策略進程隔離、1 萬筆邊界 fuzz（越界、過期 `decision_id`、重複付款）。
  - 自查補抓：[GameSession.cs:216-225](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L216-L225) `ScriptWind` 與 [GameSession.cs:165-177](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L165-L177) `EventsBehindClosedSigns`（訓練／推論期一併禁用）。
- **（4）修正後的最終立場**
  - 定案 **8 道開訓前閘門**：① 決定論＋Linux↔Win 跨平台 8/8 一致；② 雜湊 v2；③ 腳本等價 8/8；④ 合法隨機 32–64 局（通關 ≤ 1/32）＋常數策略各 8 局；⑤ 1 萬筆邊界 fuzz＋9 項紅隊漏洞；⑥ 雙盲 RNG 擾動（100 局面 × 8 RNG 逐位元一致）；⑦ 靜態禁呼掃描（`EventsAtFacility`、`EventsBehindClosedSigns`、`StageSeaSituation`、`StageDeckEventSeed`、`StageSeaSearchSeed`、`BeginRngStep`、`ScriptWind`，[GameSession.cs:192-196,312-352](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L312-L352)）＋裁判隔離＋思考期守衛輔助；⑧ 結局憑據（七證＋`EndingRequested`＋官方 `End` cue，伍丁 E114／拉斐爾 E168，[EventEngine.cs:48,548-560](file:///D:/UW4_GAME/src/Uw4.Core/Events/EventEngine.cs#L48)）與 `newgame_N` 起點檢查。

---

## 6. Colab 算力計畫

- **（1）同意誰的哪一點**
  - 三家完全一致：**只用 High-RAM CPU（8 vCPU / 50 GB），不等 GPU**；預設 `n_envs = 7`（壓測 `6/7/8`）、PyTorch 限 1 執行緒；常駐 C# 子程序走 **JSON Lines**；發布 `.NET 10` `linux-x64` self-contained（[Microsoft 文件](https://learn.microsoft.com/en-us/dotnet/core/deploying/)），並預先確認 `libicu`/`libssl`/`zlib` 原生相依（不貿然開 `InvariantGlobalization`，免得影響中文比對）。
  - 同意 **Codex** 用 `experiment_id + batch_id` 去重、未完成 rollout 作廢、單機預算亦須成立，以及因應 [Colab FAQ](https://research.google.com/colaboratory/faq.html) 動態回收做原子檢查點。
  - 同意兩家「**中途起點 v1 先走合法操作前綴重播**」。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 把 19 秒 Bot 思考優化拖到 T12（限時 2 天）且猜瓶頸在雷達；也修正 **Codex** 稱「全省掉上限 2.19 倍」的前提。實查 [BasePlayer.cs:362-376](file:///D:/UW4_GAME/src/Uw4.Bot/Player/BasePlayer.cs#L362-L376) 與 [InvariantOracle.cs:44-76,152](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/InvariantOracle.cs#L44-L76)，現行每次入港與每 30 天**無條件**執行 `CheckRoundTrip`（~762 KB JSON **三次**序列化往返）與 `EventsBehindClosedSigns`（97 港 × 12 招牌呼叫 `EventsAtFacility`，**兼有 RNG 預檢污染**），且 [BotSession.cs:190,236-244](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs#L236-L244) 每步無條件字串插值。加 `FastMode` 關掉這三項不到 50 行、**半天就完成**；另純重播 16 秒本身還含 [TapeReplay.cs:54](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/TapeReplay.cs#L54) 的 19 萬次 `JsonElement.Deserialize`，Core 淨耗時更低於 16 秒（實際加速比仍須 profile 驗證）。
  - 撤回我 R1 的「`StartGame(resumeFromSave:true) + EventEngine.Restore` 直接載入」方案：除前述 `internal` 權限與 `SystemMenuFlow` 讀檔副作用外，[BotSession.cs:317](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs#L317) 的 `SnapshotWorld()` 也漏掉 `DeckPresets`（僅存檔時寫回，`SystemMenuFlow.cs:124`）與 `WorldRequests`（`L125`）。不改 Core、不用反射時：**嚴格等價**只能走前綴重播；**訓練期加速**則可用 `MemorySaveSlotStore` 走標題正常讀檔（合法、零反射，且換掉的 RNG 流反可當課程隨機化，但絕不宣稱與原前綴同 RNG 0 分歧）。
  - 反對 **Opus** 每 20 分鐘才存檔一次，改 **每 10 分鐘或每輪更新** 原子同步 Drive。
  - 提醒 **Opus** 不可直接包 [QuestRunner.cs:183](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/QuestRunner.cs#L183)（單執行緒堆疊開 256 MB），須獨立輕量 worker。
- **（3）另外兩家有而我漏掉的**
  - **Codex**：`experiment_id + batch_id` 去重、未完成 rollout 作廢、單機可成立預算、快照漏執行器暫態。
  - **Opus**：從單局 35 秒 vs 8 局 90 秒（~3.1×）推斷 8 vCPU 多為 4 實體核＋HT，避免誤估線性 7×。
- **（4）修正後的最終立場**
  - `FastMode` 提前至 **T03（限時 0.5 天）** 並做短 profile；常駐 `rl-worker` 預設 `n_envs = 7`、加 `--root` 參數（相容 [Program.cs:246-252](file:///D:/UW4_GAME/src/Uw4.Bot/Program.cs#L246-L252) `BRIEF.md`）；排程保守抓優化前 180–240、優化後 **300–450 完整局等值／帳號小時（推測）**；課程起點 v1 走前綴重播，必要時訓練期另開 `MemorySaveSlotStore` 合法讀檔池；每 10 分鐘原子同步 Drive；除非反傳佔 ≥ 25% 且實省 ≥ 15%，否則不用 GPU。

---

## 7. 訓練階段

- **（1）同意誰的哪一點**
  - 同意 **Opus** 把 **Bot-p46 消融** 設成獨立階段 0 閘門（先確認執行器不退步）。
  - 同意 **Codex** 編列 **2 次獨立隨機種子起跑** 驗可重現性。
  - 同意三家共識的最終保底備案：全局 PPO 停損時，縮小為「**開局經濟＋首次跨區出航時機**」，後段接凍結腳本。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 階段 0 門檻寫死「**首位測量員到任 ≤ 60 天**」。依 [gpt_algorithm_direction.md:49](file:///D:/UW4_GAME/artifacts/audit/gpt_algorithm_direction.md#L49) 與 [deck_rooms.json:30-35](file:///D:/UW4_GAME/data/deck_rooms.json#L30-L35)，伍丁與拉斐爾開場班底**無人測量術 ≥ 120**！在沒保證 60 天內必得測量員或測量裝前，把 ≤ 60 天當執行器過關門檻會誤殺；應改為「**取得合格測量員後 1 次靠港內即上任**」。
  - 反對 **Codex** 伍丁完整局預算僅給 **1,536 局（含雙起跑各 3 次驗證）**。扣除 `2 × 3 × 32 = 192` 驗證局，每個起跑只剩 **672 個訓練局**（推測約 15–20 萬宏步），在 7 海域長程問題裡極易在 Critic 剛收斂時就過早停損。
  - 反對 **Codex** 階段 5 把拉斐爾挑戰值訂在 `≥ 20/24、P50 ≤ 1,700 天`（同時修正我 R1 階段 4 直接壓 `P50 ≤ 2,800` 卻未分層）：首輪應以 **Opus 的十年內（≤ 3,650 天）** 為務實過關線，1,800／1,700 天放第二輪。
- **（3）另外兩家有而我漏掉的**
  - **Codex** 把雙隨機種子起跑正式寫進局數預算。
  - **Opus** 階段 0 退步時逐項消融原子指令的回退規則。
- **（4）修正後的最終立場**
  - **S0 驗收＋Bot-p46 消融**（~160 局）：8 道閘門全過；Bot-p46 完賽 ≥ p44，有合格測量員後 1 港內上任。
  - **S1 多變體示範＋Masked BC**（256 局，必要時＋1 輪 DAgger 64 局）：候選覆蓋 ≥ 95%（硬必要 100%），BC 完賽 ≥ Bot-p46 × 75%。
  - **S2 JSRL 短課程 PPO**（~400 完整局等值）：C1 終局 ≥ 95%，開局／單區瓶頸至少 2 項勝 BC。
  - **S3 伍丁完整局 R1**（**雙起跑各 1,500 局＝3,000 局**，每 256 局驗 32 種子）：必過＝完賽 ≥ Bot-p46 且 ≥ 16/32、顯著勝 BC；目標＝完賽 ≥ 20/32、**P50 ≤ 3,650 天**。連 3 次驗證無進步停損。
  - **S4 伍丁衝刺 R2**（視 S3 加碼 2,000～3,000 局＋Go-Explore 補前綴）：衝刺 **P50 ≤ 2,800 天**（1,800～2,500 留第二輪）。
  - **S5 拉斐爾移植**（獨立訓練 ~2,500 局＋雙角盲測）：首輪目標完賽 ≥ 50%、P50 ≤ 4,500 天；1,700 留第二輪。

---

## 8. 和 Dot 的公平比較

- **（1）同意誰的哪一點**
  - 三家一致：**必須共用同一套執行器、觀測、合法動作、雜湊 v2、RNG 隔離與裁判**；不碰 `cloud/independent-speedrun-20261205` 與 GitHub Actions。
  - 同意 **Opus 與 Codex** 釋出帶版本 tag 與 SHA-256 的 `uw4-runner` 套件與契約文件，由 Dot 自行整合進分支；主賽以同一 Linux 包重跑雙方凍結 commit，並用 Commit-Reveal 產生未見盲測種子。
  - 同意 **Codex** 用 **10,000 次配對 bootstrap** 估信賴區間，並單報共同完賽局天數差與失敗死因分布。
- **（2）反對誰的哪一點與理由**
  - **修正我 R1 與 Opus 的 Wilcoxon 檢定錯誤**：經查 [SciPy `wilcoxon` 文件](https://docs.scipy.org/doc/scipy/reference/generated/scipy.stats.wilcoxon.html)，標準 Wilcoxon 符號等級檢定**不能直接處理記為 `∞` 的未完賽局**（`inf - inf = NaN`，且 `∞` 無法合理排序絕對差值；硬代常數亦會扭曲等級）。因此 Wilcoxon **僅限用於「雙方共同完賽子集」**；全樣本必須改用 **McNemar 檢定（完賽率）＋精確配對符號檢定（exact sign test）＋10,000 次配對 bootstrap**。
  - **修正我 R1 五臂漏放 `Bot-p46`**：少了 `Bot-p46` 就無法拆開「修手腳」與「學策略」。
  - 反對 **Opus** 把「隔離快照＋獨立亂數前瞻」完全不給預設建議就丟給主人。應明確建議：**主榜雙禁模擬前瞻**（兩邊都只實作純介面 `IMacroPolicy.Choose(obs, mask)`），否則會變成單步推論打多步樹搜尋；獨立亂數前瞻另設**開放前瞻副榜**並加報推論秒數。
- **（3）另外兩家有而我漏掉的**
  - **Opus** 的 `Bot-p46` 獨立臂與「Colab 統跑＋Dot Actions 獨立複跑互驗」。
  - **Codex** 的 10,000 次配對 bootstrap 與三元序偶 `(未完賽位元, 遊戲天, 合法步數)`。
- **（4）修正後的最終立場**
  - 在獨立分支打包版號 tag `exec-v1`（`uw4-runner`、`IMacroPolicy`、`ArenaSpec.json` SHA-256）；**48 顆** Commit-Reveal 未見種子（排除全部歷史／開發／驗證／展示種子）跑 **五主臂（`Random-Legal`、`Bot-p46`、`BC-Only`、`Dot-Planner`、`RL-PPO`）＋ `p44` 歷史參考**；主賽雙禁模擬前瞻；報表涵蓋完賽率、未完賽排尾 P10/P50/P90（nearest-rank）、全樣本配對勝平負（sign test＋bootstrap）、共同完賽局 Wilcoxon、訓練 CPU 時數與單局推論時間。

---

## 9. 影片呈現

- **（1）同意誰的哪一點**
  - 同意兩家保留每次宏決策的機率、價值、實際結果與低階帶步號區間，供華梅解說。
  - 同意 **Opus** 同時展示 **最快局** 與 **中位數局縮時**，避免觀眾誤把極值當常態。
  - 同意兩家修補錄影鏈斷層：現行 `video-tape`（[Program.cs:189-219](file:///D:/UW4_GAME/src/Uw4.Bot/Program.cs#L189-L219)、[TrialDriver.cs:186-220](file:///D:/UW4_GAME/src/Uw4.Bot/Video/TrialDriver.cs#L186-L220)）從標題開局且寫死 `TrialPolicy`，須新增 `tape-to-video` 從同 `newgame_N` 起跑重送原局帶給 Godot [VideoDriver.cs:312-345](file:///D:/UW4_GAME/src/Uw4.Godot.Verification/VideoDriver.cs#L312-L345)，並人工確認 `eva/(10+hero)` 結局名單播完（`EventEngine.cs:556`）。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 決策日誌漏記「預估天數／現金變化（預期 vs 實際）」，少了「預估落空如何改判」的敘事張力。
  - 反對 **Codex** 在 48 顆盲測之外另開 **16 顆展示種子** 挑最快局。進化對照確實應鎖 **3～4 顆固定展示種子**（錄隨機→BC→早期→末期→Dot），但正片「最快一局」應**直接從凍結的 48 盲測種子挑最快合格局**，既省算力也免去「多抽一池」的質疑。
  - 自修 R1 錯誤：腳本字幕中的金額與天數一律由 Core 結算的 `state_delta` 自動帶入，禁止手填範例數字。
- **（3）另外兩家有而我漏掉的**
  - **Opus** 在決策日誌加入 **`teacher_action`（老師當下會選什麼）**，可自動撈出關鍵分歧鏡頭；以及並排中位數局縮時。
  - **Codex** 提醒核對 [GameSession.cs:183-186](file:///D:/UW4_GAME/src/Uw4.Core/Flow/GameSession.cs#L183-L186) 的 `PendingCues`/`AcknowledgeCues` 演出佇列。
- **（4）修正後的最終立場**
  - 鎖 3～4 顆展示種子錄階段進化；正片主打 **48 盲測最快合格局（明標中位數與完賽率）＋中位數局縮時＋1 局同種子 Dot vs PPO 分歧對照**；決策日誌欄位定為 `step, day, town, decision_id, top3_probs, value_pred, teacher_action, eta_days, actual_delta, gold_delta, tape_range`；開訓前即完成短帶 Godot 實拍至官方名單結束。

---

## 10. 前 15 個開工任務

- **（1）同意誰的哪一點**
  - 同意 **Opus** 把 **凍結基準與處理未提交 Phase 4.5** 放 T01！實查本機確有 [Phase45Flags.cs:1-24](file:///D:/UW4_GAME/src/Uw4.Bot/Player/Phase45Flags.cs#L1-L24)（[QuestPlayer.cs:630,956](file:///D:/UW4_GAME/src/Uw4.Bot/Quest/QuestPlayer.cs#L630)、`PortManager.Refit.cs:199`），設 `UW4BOT_P45OFF=1` 可退回 p44 行為。
  - 同意 **Opus** 的審查分工（Codex 主審作弊／統計／協議，Neon 主審策略／執行器語意／Core 邊界；關鍵閘門雙審）。
  - 同意 **Codex** 把裁判與結局憑據提前至前兩步。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 把 Bot 思考優化拖到 T12；`FastMode` 僅 0.5 天，放 T03 可讓後續全流程加速。
  - 反對 **Codex** 把原帶渲染放到 T15（我 R1 放 T13 也偏晚）；應在環境驗收完立刻跑通，落實 Opus 的早期端到端演練。
  - 反對 **Codex** 漏列 `FastMode` 與 `Bot-p46` 獨立消融任務。
- **（3）另外兩家有而我漏掉的**
  - **Opus** 的 T01 凍結基準與 `Bot-p46` 32 種子消融；**Codex** 的 `Dot adapter` 與盲測計分 fixture。
- **（4）修正後的最終立場**（全由 Opus 實作，估 7～10 工作天，推測）

| # | 任務 | 依賴 | 審查 | 完成條件（DoD） |
|---|---|---|---|---|
| **T01** | 凍結基準與 Phase 4.5 處置 | — | Codex | 決定基準 `2915115` 或封存 4.5、打 tag `rl-base`、重現伍丁 3 診斷種子 |
| **T02** | 凍結 `ArenaSpec` 與裁判／結局憑據 | T01 | 雙審 | 鎖 `MultiDiscrete([52,4])`、~240 維觀測、E114/E168 `End` cue、SHA-256 |
| **T03** | `FastMode` 效能優化＋短 profile | T01 | Codex | 關訓練期 `Oracle` 雙序列化／招牌掃描與 `Remember`；同帶 0 分歧並留前後秒數 |
| **T04** | 雜湊 v2 ＋ Linux↔Win 跨平台測試 | T01 | Codex | 涵蓋艙位／船貨／份額／勢力／事件進度；雙向重播 8/8 一致 |
| **T05** | `DeterministicEventProbe` 與禁呼掃描 | T02 | 雙審 | 不寫主局欄位、類別 0 精確名義機率、7 處禁呼 0 呼叫 |
| **T06** | 原子層 A：甲板頁／互換／`Roster` 換裝 | T02 | Neon | 冪等回傳、手上無人、取消率 < 5%、6+ 類裝備生效核對 |
| **T07** | 原子層 B：擴艙／加帆／戰艦改／買船 | T02 | Neon | 伍丁 2/3 號船擴艙（含拆砲退款）與拉斐爾 5 貨艙皆過 |
| **T08** | 原子層 C：跑商／投資／攻港／遺跡／外交／地方艦隊 | T05 | Neon | `KeepInFleet` 保護主線同伴；威壓名義勝率與各指令單元測全過 |
| **T09** | `BasePlayer` `StepMacro` 與 52×4 遮罩 | T06–T08 | 雙審 | 含 `decision_id`、冷卻入觀測、永不全空遮罩、無 `NaN/Inf` |
| **T10** | `Bot-p46` 32 種子對 `p44` 消融 | T09 | Neon | 完賽 ≥ p44、有合格測量員後 1 港內上任、單獨量出執行器省日 |
| **T11** | `rl-worker` JSONL ＋ Python 環境 | T09 | Codex | 7 env 連跑 50 局無洩漏、崩潰自動重啟、腳本等價 8/8 |
| **T12** | 8 道環境驗收閘門套件 | T04,T05,T11 | 雙審 | 單指令產出 Markdown 報告，100×8 RNG 擾動與紅隊全綠 |
| **T13** | 原帶 Godot 渲染冒煙（提前！） | T02,T12 | Neon | `tape-to-video` 同起跑回放至 `eva/(10+hero)` 名單結束、簽章吻合 |
| **T14** | `linux-x64` 打包、Colab 壓測與 `exec-v1` | T03,T11,T12 | Codex | 測 6/7/8 env 吞吐、故意斷線續跑一致；打 tag `exec-v1`＋Dot fixture |
| **T15** | 256 局多變體 BC → JSRL PPO 首輪雙起跑 | T10,T14 | 雙審 | 覆蓋率 ≥ 95%、交 32 驗證種子首份進度表與展示種子早期帶 |

---

## 11. 風險

- **（1）同意誰的哪一點**
  - 同意兩家把「**Bot-p46 已大幅變快，RL 增量偏小**」與「**反覆卡 6/7（尤以伍丁非洲 E124 2,000 勢力，純投資靜態上限 1,534 差 466 為最，[Dot_RESULT.md:25](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L25)）**」列為頭號風險。
  - 同意 **Codex** 點出「賺錢／改造／等待成癮」與「過擬合少數幸運前綴」。
- **（2）反對誰的哪一點與理由**
  - 反對 **Opus** 把「獎勵駭客」評為低機率。在變長宏動作與可選戰鬥的長時域裡，步級折扣稅、0 日刷槽或拖延避死屬**中高機率**，一旦發生會讓訓練回報上升而完賽率原地踏步。
  - 反對 **Codex** 風險表遺漏「隱性 RNG 洩漏」、「跨平台分歧」與「Colab 斷線／配額」。Dot 已因 RNG 預檢作廢全部歷史成績，這兩項是 P0 紅線風險，必須進常駐警報表。
- **（3）另外兩家有而我漏掉的**
  - **Codex**：過擬合課程前綴家族；以及「航行更快卻更早戰敗」（正是 Dot 首輪在 S101/S251 踩到的坑，[Dot_RESULT.md:62,68](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L62)）。
  - 自查新增：`sb3-contrib 2.9.2` 的 Python 3.10 支援終點造成 Colab 升級漂移（須鎖 `requirements.lock`）。
- **（4）修正後的最終立場**
  - 四大紅線級風險綁定自動警報：① 隱性 RNG 洩漏／禁呼（CI 與正式評估常駐雙盲擾動）；② Linux↔Win 重播分歧（T04 先擋，若浮點真有差則全線 Linux 錄播）；③ 6/7 卡證與候選缺口（同一阻塞 > 25% 或示範覆蓋 < 95% 立刻補槽）；④ RL 增量小／過擬合前綴（按前綴家族切驗證、維持 ≥ 20% 完整開局；若真贏不過 Bot-p46 亦誠實呈現對照結果）。

---

## 12. 題目漏了什麼／主人哪裡不切實際

- **（1）同意誰的哪一點**
  - 三家一致：**沒有真人樣本就不能宣稱「贏過 95% 真人」**。同意 **Codex** 的 60 組獨立配對 0 不利 → 單側 95% 上界 `1 - 0.05^(1/60) ≈ 4.87%`（[Dot_RESULT.md:95](file:///D:/UW4_GAME/artifacts/discuss_rl/資料/Dot_RESULT.md#L95) 用 59 套策略得 `4.95%` 同理）；同意 **Opus** 邀請主人親打 1 局錄影當人類標尺。
  - 同意 **Codex** 要求寫細**共同起跑**：`StartHero`（[BotSession.cs:61](file:///D:/UW4_GAME/src/Uw4.Bot/Harness/BotSession.cs#L61)）直接載 `newgame_N` vs `StartAtTitle`（[TitleFlow.cs:38-41](file:///D:/UW4_GAME/src/Uw4.Core/Flow/TitleFlow.cs#L38-L41)）在選新遊戲設 `NewGameRngSeed` 且拉斐爾另有開局技能選擇（[saves/README.md:17](file:///D:/UW4_GAME/saves/README.md#L17)），必須統一鎖定 `StartHero`。
  - 同意 **Opus** 指出 **14 分鐘牆鐘上限與硬體耦合**，正式規則應只認 12,000 天／600,000 步，牆鐘改作基礎設施防呆；也同意增補「Core 原版反常套利是否合法」條款。
- **（2）反對誰的哪一點與理由**
  - 反對 **Codex** 籠統寫「1,800／1,700 天可以當工程目標」而不拆輪次：應明確分「**第一輪 ≤ 3,650 天（十年內）**」與「**第二輪衝 1,800～2,500 天**」，避免首輪明明從 6,442 壓進 3,200 天卻被誤判失敗。
  - 反對 **Opus** 把「獨立亂數前瞻」留白不附推薦案：應附預設案減少主人負擔。
- **（3）另外兩家有而我漏掉的**
  - **Codex**：`StartHero` vs `StartAtTitle` 起局細節差異。
  - **Opus**：Core 原版反常機制裁定、14 分鐘牆鐘硬體耦合、以及確認「夜間暫停的舊進程不會再次寫入工作區」。
- **（4）修正後的最終立場**
  - 開工前請主人一次拍板 **4 件事**：① 基準 commit（`2915115` 或先封存 Phase 4.5）；② 模擬前瞻口徑（建議：**主榜雙禁，獨立亂數前瞻入副榜**）；③ 原版 Core 反常機制（建議：**依原版結算即合法，但影片標註**）；④ 目標與說法（建議：**首輪伍丁 P50 ≤ 3,650 天、二輪衝 1,800～2,500 天**；若無真人抽樣，影片改報「十年內完賽率／比原 Bot 快幾倍／對 Dot 與 Bot-p46 配對勝負」）。

---

## 表一：三家一致的事

| # | 共識項目 | 已收斂的定案 |
|---|---|---|
| 1 | 紅線與權限 | 不改 `Uw4.Core` 與 `generated/`；不碰 Dot 分支與 GitHub Actions；正式成績零預看主局亂數、零載檔回頭。 |
| 2 | 先做主角順序 | 先完整打穿伍丁 #5，驗證有效後再獨立訓練拉斐爾 #0，不平行搶算力。 |
| 3 | 主線方法 | 確定性底層執行器 ＋ Masked BC 暖啟動 ＋ `MaskablePPO`（首版 Gymnasium + `sb3-contrib 2.9.2`）；Go-Explore 僅用於訓練期補卡點起點。 |
| 4 | 先修底層手腳 | 開訓前先補甲板切頁／登錄／互換、全職位裝備、商船擴艙、改造去硬門檻、動態人員留隊保護。 |
| 5 | 拆開執行器功勞 | 必須設 **Bot-p46（新執行器＋舊規則）** 獨立對照臂，與 `p44`、`BC`、`PPO` 並排歸因。 |
| 6 | 決策點改造 | 拆開 `BasePlayer.Run()` 與私有 `OneStep()`，在港內待機、宏動作結束／阻塞／逾時、取證與關鍵選單暫停決策。 |
| 7 | 獎勵對齊榜單 | `-Δd/H - εΔn + PBRS + terminal`（終局 `Φ=0`），早死不比超時划算；交易額、勝場、支線數不進獎勵。 |
| 8 | 亂數隔離防線 | 必做雙盲 RNG 擾動不變性測試、純查詢名義機率探針、擴充雜湊 v2 與靜態禁呼掃描；`seed`/`RngState` 不進觀察。 |
| 9 | Colab 硬體與通訊 | 只用 High-RAM CPU（8 vCPU / 50 GB），不等 GPU；`n_envs = 7`（先測 6/7/8）；`.NET 10` `linux-x64` self-contained 常駐子程序 ＋ JSON Lines。 |
| 10 | 與 Dot 共用契約 | 共用執行器、觀測、合法動作、雜湊 v2 與裁判；透過版號 tag／發布包與 SHA-256 單向釋出；Commit-Reveal 未見盲測種子。 |
| 11 | 錄影鏈修補 | 不直接用寫死 `TrialPolicy` 的 `video-tape`；須從同 `newgame_N` 起跑重送原局帶給 Godot，並人工確認 `eva/(10+hero)` 名單播完。 |
| 12 | 「前 5%」限制 | 缺真人熟手樣本前不得宣稱贏過 95% 真人玩家；影片須誠實揭露內部資訊透視與先驗範圍。 |

---

## 表二：還談不攏的事（各家立場、你的理由）

| # | 爭議點 | Neon（R2 修正） | Opus（R1） | Codex（R1） | 我的理由與裁決建議 |
|---|---|---|---|---|---|
| 1 | **動作空間與網路** | `MultiDiscrete([52, 4])`（僅 `DeckMode` 放副頭、`Refit` 回主頭） | `MultiDiscrete([48, 4, 3])`（`DeckPage`＋`Refit` 皆副頭） | `Discrete(96)` ＋逐列候選共享評分網路 | `sb3-contrib` 的 `MultiDiscrete` 無法做跨頭聯合現金遮罩（Opus 會超支）；Codex 須改寫 policy 且 96 槽在首輪預算太稀釋。 |
| 2 | **折扣因子 `γ`** | 首版 `0.998` vs `1.0` 小消融；不穩切 CleanRL SMDP `γ_d^{Δd_t}` | 首版 `0.998`；不穩切 CleanRL `γ_d^{Δd_t}` | 首版 `γ = 1.0`；不穩再消融 `0.99` | 固定 `γ` 對 0 天步有假折扣稅（已靠副頭消除主因），`γ = 1` 則有長局高變異風險，直接做小消融讓實測說話。 |
| 3 | **訓練天數上限** | 自適應退火 `max(4500, 1.3 × 老師 P50)` | 一開始硬砍 `4,000` 天（`terminated`） | 維持 `12,000` 天 | p44 通關多在 5,900–10,400 天，未知 Bot-p46 速度前硬砍 4,000 天會讓初期 0% 拿到贏球獎勵；12,000 又太浪費算力。 |
| 4 | **塑形 `Φ(s)` 幅度** | `Φ ∈ [0, 0.50]` | `Φ` 上界達 `3.4`（大於通關 `+2.0`） | `Φ ∈ [0, 0.30]` | `Φ > 2.0` 會讓贏球最後一步獎勵變成 `-1.4`，衝擊 GAE Critic；宜控制在 `0.30–0.50`。 |
| 5 | **Bot 19 秒優化時機** | **T03（開訓前 0.5 天）** 關 `Oracle` 雙序列化／招牌掃描 | T12（執行器後、限時 2 天） | 半天短 profile（未入 15 任務表） | `InvariantOracle` 每次入港做 3 次 JSON 序列化並呼 `EventsAtFacility`（兼有合規風險），提前半天砍掉 ROI 最高。 |
| 6 | **示範多樣性** | 256 局＝Bot-p46（40%）＋ 8–12 種變體（60%） | 單一老師 Bot-p46 64 局 ＋ 3 輪 DAgger | 合規手寫 ＋ 少量人工指定路線 | 單一老師分布過窄易鎖死；多變體規則腳本零人工成本且能讓加權 BC 學到跨海域多樣性。 |
| 7 | **伍丁完整局訓練預算** | 雙起跑合計 **3,000 局**（R2 可加碼 2–3k） | 3,000–6,000 局（單主線） | 合計上限 **1,536 局**（含驗證，單起跑僅 ~672 訓練局） | 單起跑 672 局對 7 海域長程策略偏緊，容易提早誤判停損；`FastMode` 提速後雙帳號 3,000 局僅 ~4–7 小時（推測）。 |
| 8 | **首輪天數目標** | 首輪伍丁 **P50 ≤ 3,650**；拉斐爾 ≤ 4,500；1,800/1,700 放二輪 | 首輪伍丁 **P50 ≤ 3,650**；1,800 放二輪 | 伍丁挑戰 ≤ 1,800、拉斐爾挑戰 **≤ 1,700** | 1,800/1,700 是未實跑的路線推測，拉斐爾原版 10,709 天；拆成首輪過關線與二輪衝刺線才務實。 |
| 9 | **介面捷徑（`SailStep`／`SelectBattleTarget`）** | 雙方共用執行器先凍結合法，並列 `steps` 與 `ticks` | 未主張立即重寫 | `SailStep` 須逐步等價，`SelectBattleTarget` 改走選單 | Core 已在 `OceanFlow.cs:228-231` 完整重驗；兩邊同執行器即公平，不必為改寫輸入延誤開訓。 |
| 10 | **獨立亂數模擬前瞻** | **主榜雙禁**；獨立亂數前瞻入副榜 | 交主人裁定（未給預設案） | 僅禁主局亂數預檢（未明禁獨立亂數前瞻） | 主榜若允許 Dot 局中跑多步 Core 模擬而 RL 不跑，會變成「直覺 vs 算力搜尋」，建議主榜雙禁、副榜開放。 |
| 11 | **最快展示局挑選池** | 直接從 **48 盲測種子** 挑最快合格局（另鎖 3–4 顆進化種子） | 從 **64 盲測種子** 挑最快合格局 | 另開 **16 顆展示種子** 挑最快合格局 | 直接從凍結盲測池挑片省算力，且與正式分數同源，避免「另抽一池櫻桃採摘」質疑。 |
| 12 | **全樣本顯著性檢定** | 全樣本用 McNemar＋sign test＋bootstrap；Wilcoxon 僅限共同完賽局 | Wilcoxon 單側 `p < 0.05` | 10,000 次配對 bootstrap | `scipy.stats.wilcoxon` 無法直接對 `∞`（未完賽）做符號等級檢定，必須拆開處理。 |
