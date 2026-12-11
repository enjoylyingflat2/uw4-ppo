# Claude 線（2026-12-11 起）

主人授權 Claude（Max 額度）走一條獨立路線，和 Duet（main）、Dot 平行比較。

## 文件
- A_機制公式：勢力值、投資、貿易、信件、航行時間公式（附 Core 出處）
- B_劇情條件圖＋woodin_chain.json：七證依賴圖
- E_Colab結果：所有 32 種子與分段基準結果（最新結論看這裡）
- 分支上的筆記：C（KNIFE 等）、D（P8_FAST）、F（寶物鏈）、G（P8 經濟）、H（分段快照）、I（P8 V2）

## 分支（都已推上 GitHub）
claude-line（KNIFE、START_GOLD）→ claude-p8（P8_FAST）→ claude-p8b（P8_ECON）；claude-seg（快照/接續）→ claude-seg-econ → claude-p8c（P8_V2、RESUME_GOLD）。claude-money／claude-combo：寶物鏈，變差不採用。

## 工具
- tools/claude_line/travel_floor.py：純航程下限（約 800 天）
- tools/claude_line/cdp.mjs、colab_exec.py：控制 AI Chrome（9333）裡的 Colab，在新儲存格執行程式
- tools/claude_line/cl_colab.py：Colab 多種子批次（CL_SEEDS=a,b）；seg_bench.py（在 claude-seg 分支）：分段基準

## 目前結論
1. 確定有效：只有 KNIFE（新大陸答題），32 種子 12/32、最快 4,474。
2. Bot 很混沌，整局比較雜訊 ±1,000 天；改用分段快照（同一批 P8 起點）比較。
3. P8 新大陸是最大黑洞：原本只有 14/25 打得完、中位數約 2,000 天；進 P8 時有錢可到 21/25、約 1,100 天。根因是錢＋艦隊戰力（我方約 2,000 對 #19 主艦隊 4,000～8,000）。
4. 下一步：進 P8 前的錢與艦隊（造船／連射艦數量），以及海戰本身（適合當 PPO 子問題：短局、獎勵清楚）。

## 2026-12-11 晚上更新
- **最佳分支：`claude-best`**（= claude-p8n＋claude-save＋claude-rich）。旗標：
  - 正常資金：`UW4SR_KNIFE=1 UW4SR_P8_V2=1 UW4SR_SAVE_GOLD=1500000 UW4SR_SAVE_MAXDAYS=600 UW4SR_NAV_FIX=1`
  - 無限錢：`UW4SR_START_GOLD=99990000 UW4SR_RICH=1 UW4SR_KNIFE=1 UW4SR_P8_V2=1 UW4SR_NAV_FIX=1`
- 新筆記：J 海戰、K 收買壞話、L 主人經驗、M 貿易最佳化、N 存錢期、O 新大陸速攻（P8Rich）、P 無限錢對照主人、Q 導航浪費（各自在分支上）。
- 舊 Core（7423cbd）整局 32 種子：claude-p8n＋存 150 萬 15/32 通關、通關中位數 5,246（knife 12/32、5,912）。
- 本機 Core 已更新到 core-audit b0c033d；新 Core 結果不同（s11 正常版在 d4127 回標題），基準要重量。
