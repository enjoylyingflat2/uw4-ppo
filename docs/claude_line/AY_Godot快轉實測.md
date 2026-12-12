# AY｜Godot 推骰快轉：真畫面實測

2026-12-12，Claude 在本機實測 Dot 的 `dot/tas-woodin` 06e47e74。

## 測法

- 用新寫的小工具產生一捲 `uw4-video-tape/1` 測試帶：
  - 從標題開李華梅（主角 3）新局，種子 20261124；
  - 開場 48 步；
  - 在杭州廣場點珍品店店主 3,000 次，連同對話共 6,000 步，全部標 `phase: "推骰"`，段尾記規則簽章；
  - 之後用現成的試玩策略正常玩 600 步，出港航行到第 9 天。全帶共 6,651 步。
- 無頭自重播（`Uw4.Bot video-tape --replay`）：6,651/6,651 一致，終點簽章相同，14.7 秒。
- Godot 4.7.2 mono（Windows、Debug、含驗證程式）的有畫面重播加錄影：

```
Godot_v4.7.2-stable_mono_win64_console.exe --path src/Uw4.Godot --write-movie hm_ff.avi --fixed-fps 30 --disable-vsync -- --uw4-mode video-replay --uw4-video-tape hm_ff.tape.jsonl --uw4-video-out <out> --uw4-video-sea-speed 4
```

## 結果：快轉可用

| 項目 | 結果 |
|---|---|
| 起始簽章 | 相同 |
| 比對 | 6,651/6,651，firstDiff 無，結束碼 0 |
| 意外來源操作 | 0（host 呼叫 7,037＝driver 呼叫 7,037） |
| 推骰段 | 1 段、6,000 步，**只用 1 格畫面**，段尾簽章一致 |
| 全片 | 3,160 格＝105 秒影片，實際執行 31.8 秒 |
| 畫面 | 標題、開場、杭州街道、廣場、交易所、出港、海上航行都正常 |
| 檔案 | 640×480 MJPEG AVI 約 2.1 MB／秒；轉 1280×960 H.264 後 105 秒約 28 MB |

截圖與影片都在本機：
- `D:/UW4_PPO/artifacts/claude_line/huamei_ff_test.mp4`；
- `C:/Users/Pinchia/AppData/Local/Temp/claude/s/217605993512/scratchpad/dottas/godot_out/`。

## 要請 Dot 修的兩個字卡問題（不影響重播正確性）

1. **重播模式的主角名字錯。** `VideoDriver.cs:157` 寫的是 `_hud.Hero = _hero == 0 ? "拉斐爾" : $"主角 {_hero}"`。
   - `_hero` 來自 `--uw4-hero`，預設是 0。重播模式沒用帶子檔頭的 `Head.Hero`，所以李華梅的帶子字卡顯示「拉斐爾」。
   - 而且只有主角 0 有名字，其他主角都顯示「主角 N」。
   - 建議：重播時改用 `_tape.Head.Hero`，七位主角都對照正確名字。
2. **重播模式的霸者之證永遠顯示 0/7。** `VideoDriver.cs:510` 只有試玩模式（`_policy != null`）才更新證物數。
   - 建議：重播時直接讀世界裡該主角的七件證物有沒有持有。李華梅是 #148～#154，伍丁是 #192～#198。

## 給剪片用的小建議（不急）

- 推骰那 1 格，字卡的「動作」顯示的是段內最後一筆的說明（看完對話）。`timeline` 已經記了「推骰快轉：6,000 筆操作」。
- 剪片 AI 讀 `result_*.json` 的 `timeline` 就夠了。如果字卡也想直接顯示「推骰快轉 N 筆」，可以在快轉那格改寫動作欄。
