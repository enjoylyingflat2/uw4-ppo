# Codex 任務：修《大航海時代4》重製版的 Core bug（12/16，主人交辦）

你是這次的修正工程師。主人看 AI 速通影片時抓到幾個異常，總機已經初步查證，整理在 `D:\UW4_PPO\docs\qa\主人看片問題單.md`，請先完整讀它。主人的原則：**有 bug 就不能放出去，所有異常都要查清楚；重製版跟原版不一致就要修。**

## 工作環境

- 遊戲倉庫：`D:\UW4_CLEAN`，已切到新分支 `fix/qa-1216`（從 origin/master `be25eb02` 開出）。所有修改都在這個分支上做、提交在這個分支。**不要動 master、不要 push**（總機會幫你推這個分支）。
- Core 原始碼：`D:\UW4_CLEAN\src\Uw4.Core`。目前所有 AI 線使用的官方 Core 是 `e63c7e74`，和這個 master 的 Core 完全相同。
- 原版查證：
  - 反編譯：`D:\UW4\emu\lab\decomp\decomp_typed.c`（用 grep 找常數或函式位址）。
  - 原版模擬器：`C:\Users\Pinchia\.conda\envs\uw4-re\python.exe -X utf8 D:\UW4\emu\lab\oracle.py help`（decomp／call／run／newgame）。
  - 規則書（Core 依此寫成）：`D:\UW4_GAME\reference\rules\*.md`、`D:\UW4_GAME\reference\screens\`。
- 官方重播器：`dotnet run --project src/Uw4.Bot -c Release -- video-tape --replay <tape.jsonl>`，結果寫在 `<tape>.selfreplay.txt`。
- 可用的操作帶：
  - gem01 冠軍帶（Windows 簽章，152,588 步，使用了帆角死區）：`C:\Users\Pinchia\AppData\Local\Temp\claude\s\217605993512\scratchpad\verify_gem01\run.tape.jsonl`
  - bot01 完賽帶（Linux 簽章，85,573 行）：`C:\Users\Pinchia\AppData\Local\Temp\claude\s\217605993512\scratchpad\bot01_finish\run.tape.jsonl`

## 要做的事

1. **第 1 條：帆角死區（已確認是重製版 bug）**
   原版帆向鈕／按鍵 `COceanScene` 0x004A5470、vf2_19 → 0x004A5A20 → 0x004A1000，每次都把「落進 64～192」的帆角跳到另一邊；重製版 `TurnSail` 直接加偏移（`Flow/OceanFlow.cs:149-151`、`Flow/NavalBattleFlow.cs:275-276`）。請再用反編譯確認一次（包括海戰場景的帆向鈕走哪條路），然後修成和原版一致。

2. **第 3 條：升級太頻繁（查證中）**
   主人覺得等級升得太頻繁，尤其 gem01 冠軍帶第 978 天離開倫敦時，科魯羅、希恩、華梅三人同時「LvUP」（操作帶 n≈84430～84436，那一刻不是每 3 天的航海經驗時點）。請寫一個小工具（放在分支裡的 `tools/` 或暫存資料夾都可以，不要改 Core 的行為）重播該帶到那一步前後，找出是哪一筆經驗、從哪段程式加的，再對照原版判斷對不對。也請整體看一下經驗與升級的規則（`Rules/ExperienceRules.cs` 的每 3 天航海經驗、各處直接加經驗卻沒走升級判定的地方）有沒有和原版不一致。

3. **簽章跨平台不一致（已確認）**
   `src/Uw4.Bot/Video/VideoTape.cs` 的 `RuleSig` 把 `WorldRequests.ToJson(s.World)` 的文字直接雜湊；縮排 JSON 用 `Environment.NewLine`，所以同一個遊戲狀態在 Windows（CRLF）和 Linux（LF）簽出不同的簽章，Windows 錄的帶在 Linux 驗不過，反之亦然。請修成跨平台一致（例如雜湊前統一換行）。注意：這會讓舊帶的簽章全部改變，請在報告裡寫清楚舊帶怎麼重新簽或怎麼驗。

4. **順便找同類問題**：有沒有其他「玩家操作直接改世界狀態、跳過原版檢查」的地方（和第 1 條同類型），有就列出來；確認是 bug 的一起修，不確定的寫進報告。

5. **驗證**：建置通過；有測試就跑測試；用上面兩卷帶重播，說明修正前後哪些帶會在哪一步開始不同、為什麼（第 1 條修了以後，用了死區的帶一定會分歧，這是預期的）。

## 交付

- 在 `fix/qa-1216` 上提交（commit 訊息用英文，結尾加 `Co-Authored-By: GPT-6.3 Astra (Codex)`）。
- 寫一份報告 `D:\UW4_PPO\docs\qa\codex_修正報告_1216.md`（繁體中文），包含：每一條問題的結論（bug／不是 bug）、原版證據（函式位址或規則書段落）、改了哪些檔哪幾行、驗證結果、**給其他 AI 線的更新說明**（Core 改了什麼、哪些舊成績和帶受影響、要重跑什麼）。
- 第 2 條追到的結果，也更新回 `主人看片問題單.md` 的第 3 條。
