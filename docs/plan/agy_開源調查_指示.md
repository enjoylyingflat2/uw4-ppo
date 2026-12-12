# agy 任務：找能突破目前上限的開源方法（額度重置後執行）

執行方式：`agy -p "$(cat docs/plan/agy_開源調查_指示.md)" --model gemini-4-neon-high --dangerously-skip-permissions --output-format json --print-timeout 0`
（acc2 週額度 12/13 15:26 重置，acc1 12/13 23:10，acc3 12/14 17:34）

## 背景
- 專案：大航海時代 4（伍丁）最快通關。Core 是決定性的 C# 模擬器（`D:\UW4_PPO_core`），Bot 是規則型（`csharp/Uw4.Rl.Bot`，分支 claude-best / claude-navfix）。
- 現況（32 種子）：無限錢 30/32 通關、最快 2,640 天；正常資金最快 4,206 天，通關率低。主人手玩無限錢約 2,000 天，認為極限更低。
- 每局約 10～40 萬步，PPO 端到端不實際。紅線：不能預看亂數（不讀 seed／RNG、不試擲、不存讀檔）。可以用所有內部資訊。
- 已有工具：階段快照 + 接續（`--resume`，分段基準）、Colab 大量跑局。
- 先讀：`docs/claude_line/README.md`、`E_Colab結果.md`、`docs/design/定案報告.md`。

## 要調查的（只做研究與評估，不寫程式）
1. 開源專案／論文：長時程、稀疏獎勵的策略遊戲或模擬器上，比規則 Bot 更強的方法。例如：
   - 分層 RL（options / HRL）、巨集動作 + 規劃；
   - 以模擬器做搜尋（MCTS、beam search、rollout 規劃，在不預看亂數的前提下）；
   - 從人類示範學（BC / DAgger / 逆強化學習）；
   - LLM 當高層規劃器 + 規則執行器；
   - 進化策略、參數搜尋（CMA-ES、Optuna）調規則 Bot 的參數；
   - 類似遊戲的速通 AI 專案（4X、經營、航海類）。
2. 對每個候選：能否套到我們這裡？要的算力（Colab 8 核、無 GPU 或少量 GPU）？預期能補哪一塊（路線、錢、海戰、新大陸戰爭）？風險？
3. 排名前 3 個，給具體的落地步驟（狀態、動作、獎勵、時間長度；怎麼接上現有的 Bot 與分段快照）。

## 交付
- `docs/claude_line/S_開源調查.md`（繁體中文），附連結。
- 最後一行 `STATUS: DONE|CONTINUE|NEED_OWNER`。
