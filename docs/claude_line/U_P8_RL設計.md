# GPT 6.2 Sol：P8 RL 實驗設計（2026-12-11 晚）

（codex read-only 顧問輸出，原文保留；檔案連結是本機路徑）

我會先做 **P8 規則參數搜尋**，同時用同一個 C# 決策接點試 **模仿學習（BC）→ MaskablePPO**。兩天的 Colab 算力足以比較這兩條路，但我會押參數搜尋先贏。現有紀錄裡，#19 回購、卡在宣戰或收尾、反覆修船與改裝失敗，都曾單獨拖掉數百天。歷史上兩組有錢版同樣完成 21/25，P8 中位數卻是 865 天和 1,212 天。這些是舊版結果，正式比較要在目前的 `claude-navfix` 和同一版 Core 上重跑。 [O_新大陸有錢版.md:51](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/O_新大陸有錢版.md:51) · [P_有錢版對照主人.md:53](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/P_有錢版對照主人.md:53)

## Episode 與決策接點

每局從一個有效的 P8 起點快照開始，跑到**取得 #198 後第一次靠港進入 P9**。跨大西洋、存錢、#187 劇情鏈、戰後取證都計入 P8 天數。滅掉 F18/F19 是中途進度。評估直接讀 `PhaseDays[9] - PhaseDays[8]`，因為 `seg_bench.py` 的 `ok` 實際對應整局結局 `Gate4Ok`。另檢查快照內的 `phase == 8`，同一次靠港連升階段時，`_p8` 檔名也可能對應到已升完的 P9 狀態。 [H_分段基準.md:18](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/H_分段基準.md:18) · [WoodinSpeedrunRunner.Gate4.cs:96](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.Gate4.cs:96) · [seg_bench.py:36](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/tools/claude_line/seg_bench.py:36)

第一版把 hook 放在 `PlanPhase8NewWorld` 呼叫 `PlanPhase8V2` 的位置。跨洋、劇情鏈、緊急修船及必須重建的情況先沿用規則。策略每次選一批港內指令或一個航行任務，下個港內決策點再詢問。宣戰或投資可以在同港處理完後重評估，但同一個零天、零進展的失敗指令要暫時遮罩。這個接點保留了 `BeginVisit`、收據、導航與戰鬥控制，而且能直接量到策略省下的實際遊戲天數。 [WoodinSpeedrunRunner.Gate4.cs:177](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.Gate4.cs:177) · [WoodinSpeedrunRunner.Gate4.cs:385](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.Gate4.cs:385) · [WoodinSpeedrunRunner.cs:548](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.cs:548)

## 觀測與動作

觀測用固定長度向量，由 C# 產生全局特徵及每個候選槽的特徵。錢與帳單用對數或比例，未知值另加旗標。首版用最近幾次的結果提供短期記憶。

| 特徵 | 給策略的欄位 |
|---|---|
| 資金與我方艦隊 | 現金、扣除備用金後的可用額、金額／剩餘買股帳單、艦數、連射砲艦數、最低船體耐久、疲勞、船員充足度、補給後預估續航 |
| F18、F19 | 存活、交戰狀態、本據地、持股港數、總持股、已知海外據點、買到保底的估價；無法確認的艦隊數以估計值和未知旗標表示 |
| 各港口候選 | 航線估計天數、下一跳與補給餘裕、我方／F18／F19／空缺持股、每袋成本、能否一次補滿、是否本據地、船廠與公會、是否可進港 |
| 各獵艦候選與近期結果 | 最近目擊距離、目擊距今幾天、可見船型或戰力估計、同一航段折返次數、空追／撤退次數、上次投資後回購幅度、上次戰果與耗日 |

首版採玩家可取得的艦隊情報。`P8Rich` 的 `Threat()` 會掃描內部敵艦位置，航線圖則會隱藏部分艦隊，因此策略的觀測、候選排序與遮罩一起套用可見性，遠港守軍用最近目擊或未知值。評估仍保留原版規則作為主要對手，另跑同樣可見性限制的規則版，量出情報差異。估算獵艦的戰略價值時，可以用公開規則算「預估交戰點能覆蓋多少敵方持股」。Core 的海戰勝利扣股是對各交戰勢力逐一結算，範圍是環繞地圖的 `|dx|` 與 `|dy|` 分別不超過 3,333 px。 [WoodinSpeedrunRunner.P8Rich.cs:65](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.P8Rich.cs:65) · [Batch2ScreenBuilder.RouteMapTown.cs:51](/D:/UW4_PPO_core/src/Uw4.Core/Flow/Batch2ScreenBuilder.RouteMapTown.cs:51) · [NavalBattleRules.Loot.cs:329](/D:/UW4_PPO_core/src/Uw4.Core/Rules/NavalBattleRules.Loot.cs:329) · [NavalBattleRules.Loot.cs:368](/D:/UW4_PPO_core/src/Uw4.Core/Rules/NavalBattleRules.Loot.cs:368)

動作可用 **`Discrete(20)`**。每個槽附候選特徵及合法性遮罩，候選不足時留空，港口和艦隊的實際 ID 由 C# 保管。

| 槽 | 宏動作與執行方式 |
|---|---|
| 0 | 本次交由規則策略決定，供回歸驗證與部署降級 |
| 1–3 | 去三個候選買股港之一。`Depart` 經 `RouteNewWorldStep` 選航段，抵達再估價 |
| 4–5 | 攻兩個候選封鎖港之一。沿用 `BeginSiege` 加座標 `Depart`，太遠先靠近 |
| 6–8 | 獵三個候選目標之一。沿用 `BeginHunt` 加座標 `Depart`，允許由既有接敵流程宣戰 |
| 9–10 | 本港一次擠到目標並補空位，或小額分批買股。以 `ContractTown` 加 `InvestEco`／`InvestMil` 表達 |
| 11–14 | 對 F18 或 F19 發宣戰或停戰文書。沿用 `SendDeclareWar`／`SendTruce` 與公會合法性檢查 |
| 15–19 | 跑商籌資、赴船廠修理、重建／改裝、追海外據點、換港等候。沿用 `TradeSingleVisit`、`RepairAll`、`BuyNewShip`、`RemodelShip`、`Depart` 等既有指令與規劃器 |

遮罩管硬條件，例如公會文書的可選對象、備用金、軍投禁令、港口是否可進、攻港的交戰條件及出航補給。保留「哪個港先買」「此時打還是停戰」給策略。F19 非本據地的「一次擠到零並補滿」要做成獨立候選，因為只買掉幾個百分點，很可能在下一次靠港前就被買回。首版維持緊急修繕與重建的優先權，修理／重建槽只在可選時開放。 [PortOrder.cs:3](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/PortOrder.cs:3) · [WoodinSpeedrunRunner.P8V2.cs:63](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.P8V2.cs:63) · [WoodinSpeedrunRunner.P8V2.cs:222](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.P8V2.cs:222) · [WoodinSpeedrunRunner.P8Rich.cs:157](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.P8Rich.cs:157) · [NpcFleetRules.Tick.cs:687](/D:/UW4_PPO_core/src/Uw4.Core/Rules/NpcFleetRules.Tick.cs:687)

## 獎勵、訓練與接線

- **獎勵**　每步給 `-Δ遊戲日 / 5000 + Φ(s′) − Φ(s)`，以 `γ=1` 起跑。`Φ` 的小幅增量來自 F18/F19 已知總持股下降、滅亡與 #187／#180／#198 進度，上限可先設 0.2，真正終止時歸零。進 P9 加 `+1`，失敗補差額，讓早期全滅和耗到上限的未塑形總回報都是 `−1`。金錢、勝場和投資次數只記錄。沿用全局 8,000 天／400,000 步，再加 P8 最長 5,000 天；天數或步數耗盡是終止，Colab 逾時是截斷並另記。快照已帶入前段累積天數和步數，觀測應給剩餘預算。 [WoodinSpeedrunRunner.cs:251](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.cs:251) · [H_分段基準.md:79](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/H_分段基準.md:79)
- **學習**　用訓練快照記錄原版和 2–3 個搜尋得到的規則變體。老師標註**實際採用的候選槽**，以免 BC 只學會選槽 0。某個規則動作無法對映時，先量覆蓋率，再決定是否補候選。跑純 BC 當對照，再用 2 層 × 128 的 MLP、6–8 個環境、每環境 256 步／批次、`λ=0.95`、低學習率微調 MaskablePPO。初期用 BC 約束減少策略突然退化。現有 Python 可沿用 JSON-lines、遮罩交叉熵與 BC 權重初始化。`SubprocVecEnv` 直接呼叫環境的 `action_masks()`。 [uw4_env.py:82](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/python/uw4_env.py:82) · [train_ppo.py:54](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/python/train_ppo.py:54) · [train_ppo.py:160](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/python/train_ppo.py:160) · [MaskablePPO 官方文件](https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html)
- **C# 接線與紅線**　在 hook 注入 `IP8Policy`。訓練時由 Python 啟動 C# 訓練程序，C# harness 載入快照並在決策點送出 `{version, decision_id, obs, mask}`，Python 回 `{decision_id, action}`。正式速通反過來由 C# 啟動一個常駐 Python 推論程序，同一協定、固定權重、遮罩後取 argmax。先純讀建立候選，選定後才建立指令與更新追擊狀態。逾時或回覆非法就用該局當下的規則決策。快照、種子、RNG 狀態、快照路徑與含 RNG 的雜湊一律留在策略程序之外，正式入口從標題開始單一路徑前進。也要審查候選生成與回退路徑，尤其是以 `_cfg.Seed` 初始化、部分方法會隨機挑港的 `TradePlanner`，策略路徑採固定排序破同分。 [PhaseSnapshot.cs:38](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/PhaseSnapshot.cs:38) · [WoodinSpeedrunRunner.cs:176](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.cs:176) · [WoodinSpeedrunRunner.cs:217](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Speedrun/WoodinSpeedrunRunner.cs:217) · [TradePlanner.cs:614](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/csharp/Uw4.Rl.Bot/Player/TradePlanner.cs:614)

## 兩天的取樣與驗收

本機紀錄有一筆 P8 接續約 **12 秒**，整局約 27 秒。Colab 先以 **20–60 秒／局**排程，拿 24–32 個混合難度的快照，在每台 8 worker 的條件下量 `sec` 的 P50、P90 和實際每小時完局數。兩台理想吞吐是 **960–2,880 局／小時**，48 小時約 **4.6–13.8 萬局**，這是滿載上限。首輪 PPO 只配 **5,000–10,000 局總量**。若實測每局有 150–350 個策略決策，約是 **75 萬–350 萬筆 transition**；真正獨立的起點仍只有百餘個。用規則動作走過新 hook 做回歸，並抽幾個不同來源的快照與連續跑法核對，因為現有文件的逐欄一致驗證集中在少數種子。 [H_分段基準.md:61](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/H_分段基準.md:61) · [H_分段基準.md:79](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/H_分段基準.md:79) · [seg_bench.py:36](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/tools/claude_line/seg_bench.py:36)

把約 270 個有效起點依**原始種子與快照來源**分組，再依起始資金、港口區域及艦隊狀況分層，分成約 **170／50／50**。先前用來挑規則的那批種子全留在開發側。同一種子的其他階段與重複快照跟著同組。驗證集挑模型和參數，封存測試只跑凍結版。主指標是 **P8 完成率與配對平均封頂天數**，未完賽計 5,000 天，另報兩者都完賽時的配對中位差及按種子重抽樣的信賴區間。我會把「完成率持平或上升、封頂天數至少改善 10%」設為試驗門檻，再用 20–30 個新種子從標題各跑一次兩組，檢查 P8 及整局結局。主榜使用快照原本的金庫，固定導航與戰鬥旗標。舊 `NAV_FIX` 的整局 A/B 曾從 15/32 變成 8/32，這也說明要把執行器旗標和策略改動分開比較。 [O_新大陸有錢版.md:57](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/O_新大陸有錢版.md:57) · [Q_導航浪費.md:121](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/Q_導航浪費.md:121)

**最簡單的替代方案**是先做約 **1,200 局**的共用快照搜尋。用 24 組設定各跑同樣的 24 個訓練起點，前 6 組再跑同一批 64 個起點，最後帶前兩名進驗證。優先搜四件事：F19 開戰金額相對帳單的比例、守港／回購風險在港口排序的權重、收尾獵艦的戰力比與距離、連續無進展後改道或重整的門檻。低維隨機搜尋足夠起步，再視排序穩定度用 CEM 微調。搜尋發生在離線 episode 之間，最後上場的是一套固定參數。

**兩天內，我預期參數搜尋有機會拿到大部分可取得的改善；BC→MaskablePPO 有機會改善港口與獵艦選擇，但我不會預期它能穩定贏過調過參數的規則。** 如果第一輪的失敗仍集中在同一航段折返或改裝後連射艦數沒增加，應先把這些執行結果用收據量清楚。否則額外訓練主要會教模型繞開少數已見過的故障。這次只完成檔案查閱與實驗設計，未修改檔案或執行 Colab 跑分。 [O_新大陸有錢版.md:83](/D:/UW4_PPO/.claude/worktrees/agent-ac7949330be23f398/docs/claude_line/O_新大陸有錢版.md:83)