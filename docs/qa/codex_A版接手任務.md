# Codex 接手任務：在新版 Core 上重跑李華梅 A 版（12/16，主人交辦）

你接手 gem01 線（原本由 agy 主控，現在 agy 額度用完）。主人要的是：**在修好的新版 Core 上，把李華梅 A 版重跑、盡量推到最快，正式交件並通過官方無頭重播。** 交件後就停，主人之後會安排 B 版。

## 先讀

1. `D:\UW4_ALGO\README.md`（A 版規則、「本輪遊戲版本」：uw4-game `release/core-1216` commit `f65a9713`）。
2. `D:\UW4_PPO\docs\qa\codex_修正報告_1216.md`（你上一輪修 Core 的報告：帆角死區沒了、經驗修正、LF 簽章）。
3. `D:\UW4_ALGO\_gem\docs\huamei\gem01\brain_handoff.md`、`EXPERIMENTS.md`、`git -C D:\UW4_ALGO\_gem log`：agy 做到哪裡（舊 Core 上的冠軍是種子 503110 D1854+37，已移舊榜）。
4. `D:\UW4_ALGO\_gem\brain\16_三線比較_Gemini.md`（三條線的優缺點與合併清單）。

## 環境

- 程式：`D:\UW4_ALGO\_gem\src\Gem01Runner`（C# 規則引擎，`r2` 子指令從標題跑到結局，`--seed`、`--notape`、`--sign`），工作樹是 `D:\UW4_ALGO\_gem`（uw4-algo 分支 `gem01/huamei-a`）。
- 開發與錄影用遊戲：`D:\UW4_REPLAY`（分支 `gem01/video`，已合進新版 Core）。建置 Gem01Runner 時 `-p:Uw4GameDir=` 指向它。
- 官方乾淨驗收版：`C:\Users\Pinchia\AppData\Local\Temp\claude\s\217605993512\scratchpad\rel1216`（就是 f65a9713，不要改）。正式交件一定用它做 `dotnet run --project src/Uw4.Bot -c Release -- video-tape --replay <帶>`，要 0 差異、回到標題。
- 本機最多同時跑 2 個；大量種子掃描可以去 Colab（AI Chrome 9333、authuser=1「躺平」，agy 之前的打包與做法在 `worklog/gem01/colab_pkg/` 和交接檔裡）；Colab 用不了就本機小量掃。

## 要做的

1. 看 agy 最後推到哪裡（git log、交接檔），從那裡接著做，不要重做。
2. 讓引擎在新版 Core 上能跑完：沒有帆角死區了（`TurnSail` 落進 64～192 會跳到另一邊，`HoldControls` 帆鍵每幀只能 −8／−4／0／4／8），手航和海戰調帆要改；經驗與亂數也變了。
3. 先在 503110、503003 等跑完，再挑最快的種子；有餘力再照 brain/16 的清單壓天數。
4. 正式交件：照 `D:\UW4_ALGO\docs\SUBMISSION.md` 做 `submissions/<日期>_A_<刻數>_gem01_r2/`，game_repo_commit 寫 `f65a9713691fa784f2ab7332ec59044dd190a08a`，官方無頭重播 0 差異。
5. 更新 `docs/huamei/gem01/brain_handoff.md`、`EXPERIMENTS.md`（繁體中文），在 `D:\UW4_ALGO\_gem` 提交並 `git push`（只推 gem01/huamei-a，不 force）。commit 結尾加 `Co-Authored-By: GPT-6.3 Astra (Codex)`。

## 規則（硬限制）

- A 版紅線：不能預看骰子、不能改記憶體、不能改 Core、不能用測試入口；所有狀態變更都走正常玩家操作。同一零刻動作為同一目的整局 ≤20 次（細節見 README）。
- 不印任何 API key 或 token；刪檔改成搬到 `D:\待刪\`。
- 額度用完前，先把進度提交推送，並在交接檔寫清楚下一步。
