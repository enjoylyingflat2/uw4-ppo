# UW4_PPO 施工進度（Neon 維護）

- **更新時間**：2026-12-10 01:30 (UTC+8)
- **目前階段**：**R2 施工第 5 輪（Step 2D：`V5.7d` 追平 12/32 零戰敗 ＋ 未見種子 `101..116` 解謎 ＋ `EarlyLeaveIndia` 純單變因突破）完成！**
  - **`V5.7d v0`**（[baseline_teacher_v57d_v0_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v57d_v0_woodin_32.json)）：正式追平 `V5.6` 最高通關紀錄 **`12/32 (37.5%)`**，同時達成 **`GO = 0`（零海戰戰敗）**與史上最低超時 **`10` 局**！
  - **未見種子 `101..116` 實測解謎**（[baseline_teacher_v57d_v0_unseen_16.json](file:///D:/UW4_PPO/data/baseline_teacher_v57d_v0_unseen_16.json)）：`1/16` 通關但高達 **`9/16 (56.3%)` 衝到 `≥6/7`**、幾乎零暴斃（僅 `1 title, 1 GO`），13/16 卡在 10,000 天上限——徹底證實沒有對 `1..32` 過擬合，而是整體節奏貼近 10,000 天臨界線。
  - **純單變因大突破 (`v9` vs `v10`)**：解除老師印度洋 360 天硬鎖（`EarlyLeaveIndia`：收齊米哈易爾＋5 船＋≥14 萬即刻東進）單獨讓通關從 **`3/32 → 8/32 (+5 局)`**、`7/7` 從 **`3 → 9`**、最快 **`-1,083 天`**，且 **`GO = 0, title = 3`**（全專案最低死亡率）！
  - **三個方向徹底證偽**：`OpeningContractThrottle`（`v7: 6/32`, `v8: 5/32`）與 `FastOpeningV58` 停被動投資/拆砲（`v9: 3/32`）皆造成超時暴增，確定不再走「前期省投資」路線。
- **使用 Core commit**：`74cc4ad811c44da8f1a50d8e64bea7d22b667535`（`origin/core-audit`，`D:\UW4_PPO_core` 唯讀 worktree；[CORE_PIN.json](file:///D:/UW4_PPO/CORE_PIN.json)）
- **目前 agy 額度**：`acc1`（運作順暢；`acc3` 約 01:30 重置 5 小時額度備用）。
- **三支 Colab 狀態**：**全部已中斷連線並刪除執行階段**（驗證 Page 1 `Acc2`、Page 2 `Acc1`、Page 3 `Acc0` 均回復 `重新連線` ✅）。

---

## 1. 本輪 6 組 Colab 單變因對照表（Core `74cc4ad8`）

| 版本／變體 | 種子集 | 檔案 | 通關數 | `7/7` | `≥6/7` | `GO` | 回標題 | 超時 | 時間停止 | 最快 | 通關中位 |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **`V5.6 v0`（舊冠軍）** | `1..32` | [baseline_teacher_v56_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v56_woodin_32.json) | **12/32** | 12 | **19** | 2 | 6 | 12 | 0 | 5,569d | **7,343d** |
| **`V5.7_clean v0`** | `1..32` | [baseline_teacher_v57_v0_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v57_v0_woodin_32.json) | 11/32 | 11 | 15 | **0** | 9 | 12 | 0 | **5,101d** | 7,747d |
| **`V5.7d v0`（新基準！）** | `1..32` | [baseline_teacher_v57d_v0_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v57d_v0_woodin_32.json) | **12/32** | 12 | 16 | **0** | 8 | **10** | 2 | 6,414d | 7,613.5d |
| `V5.7d v0`（未見） | `101..116` | [baseline_teacher_v57d_v0_unseen_16.json](file:///D:/UW4_PPO/data/baseline_teacher_v57d_v0_unseen_16.json) | 1/16 | 1 | **9/16** | 1 | **1** | 13 | 0 | 9,596d | 9,596d |
| `V5.7d v7`（方案B+節流） | `1..32` | [baseline_teacher_v57d_v7_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v57d_v7_woodin_32.json) | 6/32 | 6 | 12 | 2 | 4 | 17 | 3 | 6,813d | 8,995.5d |
| `V5.7d v8`（v0+節流） | `1..32` | [baseline_teacher_v57d_v8_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v57d_v8_woodin_32.json) | 5/32 | 5 | 13 | 1 | 4 | 21 | 1 | 5,509d | 8,076d |
| `V5.8a v9`（v0+拆砲停被投） | `1..32` | [baseline_teacher_v58a_v9_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v58a_v9_woodin_32.json) | 3/32 | 3 | 15 | 1 | **4** | 24 | 0 | 8,375d | 8,641d |
| **`V5.8b v10`（v9+EarlyLeaveIndia）** | `1..32` | [baseline_teacher_v58b_v10_woodin_32.json](file:///D:/UW4_PPO/data/baseline_teacher_v58b_v10_woodin_32.json) | **8/32 (+5!)** | **9/32** | **17** | **0** | **3!!** | 21 | 0 | 7,292d | 8,397d |

詳見 [03_實驗紀錄.md](file:///D:/UW4_PPO/docs/study/03_實驗紀錄.md) 第 8 節。

---

## 2. 下一輪計畫（R2 Step 2E：直衝 `15+/32` 並猛壓開局與非洲 2,000 天瓶頸！）

1. **純單變因王炸組合：`V5.7d v0` + `EarlyLeaveIndia`（不混入任何已證偽的停投資/拆砲！）+ `EventBackView` 連彈住旅館修補**：
   - `EarlyLeaveIndia` 在 `v9 → v10` 單獨帶來 +5 局通關、-1,083d、0 GO、3 title；
   - `EventBackView` 連彈修補（進碼頭連彈 ≥3 次自動住旅館推進月結）可直接救回 `V5.7d v0` 的 2 局時間停止（`s=11, s=21`）；
   - 在 Page 1 (`1..32`) 與 Page 3 (`101..116`) 同步驗證是否正式突破 `V5.6 (12/32)` 並把未見種子 8 局 `6/7 超時` 轉正通關！
2. **單變因驗證「非洲加速（砍掉 849–1,505 天黑洞）」**：
   - 針對本輪 `s=1 / s=3` 剖面抓出的兩大時間黑洞：① 東南亞/印度洋期提早繞西去非洲索法拉買 `#166` 地圖（浪費 104 天）；② 非洲勢力值（`376–542d`）與索法拉遺跡（`192–293d`）重複來回，設計純淨的「按路線順序預購 `#166`＋非洲一趟買滿大港」在 Page 2 同步跑 32 種子對照。
3. **一旦規則老師在 `1..32` 突破 `15+/32` 且中位數顯著壓進 `< 6,500 天`、未見種子穩定通關，隨即重啟 Stage C PPO 訓練**（用高勝率速通軌跡做 Masked BC 暖啟動，告別零正樣本！）。
