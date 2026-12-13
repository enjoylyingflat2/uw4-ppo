# CR4 手航「整段規劃」演算法設計與現行導航稽核

> 撰寫角色：演算法設計顧問（設計文件，未修改任何程式碼與 KB）  
> 依據 Core 版本：`D:/UW4_PPO_dottas/src/Uw4.Core`、資料 `D:/UW4_PPO_dottas/data`  
> 依據 Bot 版本：`D:/UW4_PPO/huamei/duet_src/duet/HuameiBot/Nav/{SeaNavigator.cs, SeaNavigator.Sail.cs, PassMap.cs}`  
> 對照實測：`long2.log`（基準 247/日）、`fp3_a.log`（風路＋照路線 268/日）、`fp2_b.log`（風路＋照路線＋死區 283/日）

---

## 0. 執行摘要（核心發現與結論）

1. **UW4 手航物理的四個關鍵非直覺事實**（均以 Core 公式直接驗證，見第 1、2 節）：
   - **逆風禁航區極窄（僅 ±4 單位＝±5.625°）且呈 4.6 倍斷崖**：29 型全三角帆＋首尾帆（`Front=30, Main=20, Mizzen=110, Lateen=134`）在風速 10 下，正逆風（`rel=128`）僅 36 px/日，但只要偏離 **5～8 單位（7°～11.25°）**，推力因 `raw > 0` 立即加上 `ebp + 192 = +436`，航速瞬間跳升至 **164～168 px/日**（VMG 達最佳迎風 VMG 的 98%）。當 `MaxTurn ≥ 10`（練過舵手操船術 ≥ 320）時，從 `upwind + 5` 單刻轉至 `upwind - 5` 可**「零刻跳過整個逆風斷崖」**。
   - **正順風反而要 ±45° 換舷（Broad-Reach Jibing）**：因 `absDiff < 32` 砍主帆與縱帆，正順風（`rel=0`）在死區帆角下僅 319.5 px/日，而偏 45°（`rel=±32`）飆升至 **555.4 px/日**，順風投影 VMG 達 **392.7 px/日（比直走快 +22.9%）**，且換舷淨損接近 0 刻。
   - **死區帆角（`64..192`）僅在順風～側順風（`|rel| < 60`）加速 +3%～+22%，正橫風至逆風（`|rel| ≥ 64`）增益為 0%**：因為 `|sa| ≤ 42` 分支有不乘 `cos(sa)` 的常數項 `ebp << 7`，逆風時最佳帆角本就在合法區 `216..196`（或 `40..60`）。
   - **海流影響遠小於直覺**：Core 合成公式 `sqrt(t² + c² + t·c·cos Δ)` 漏乘 2 且全圖最大 `CurrentSpeed = 7`（平均 2.37），對滿帆船速（450～1,500）影響僅 **±0.3%～±0.8%**（僅在逆風保底 96 時達 ±3.6%），可直接併入速度查表，無需為海流單獨放大搜尋空間。
2. **推薦演算法**：**粗圖反向 DP 啟發 ＋ 多解析度航向狀態時間相依 A*（MR-H-TD-A*）＋ 1 刻精確 Core 滾動執行器**，搭配 TAS 規則允許的**影子世界亂數預看**取得每日 `(WindAngleOffset, WindGustFlag)` 序列。在真實 UW4 地圖實測最長跨洋段（聖約翰→馬德拉 5,738 px）僅展開 **6.7 萬狀態**，C# 單段規劃耗時估計 **30～80 ms**（遠低於 1 秒上限）。
3. **16 航段理論下限與可再節省空間**（2～6 月出發，29 型全三角帆＋首尾帆，參考總程 35,028 px）：
   - 現行基準 `long2`：6,798 刻（247.3/日）；現行最快 `fp2_b`：5,934 刻（283.3/日）。
   - **Core 理論下限（H1、風偏 10、陣風 0、含死區）**：**4,840.5 刻（347.4/日）**，相對 `long2` 省 **28.8%**，相對現行最快 `fp2_b` 仍可再省 **18.4%**（計入 `MaxTurn=12` 實測 1 刻模擬可達 **~4,920～5,075 刻**，實拿 **14.5%～17%** 省幅）。
   - **現行程式找到 15 項具體 Bug／浪費**，其中單是「轉向中依目標航向而非當前航向調帆（`SeaNavigator.cs:474`）」、「`SmoothTimed` 八方位四捨五入拒絕平滑導致開闊海微之字（`PassMap.cs:280-283`）」、「`Unfreeze` 跨港未重置導致出港立刻拉偏半天（`SeaNavigator.cs:740-747`）」與「靠港半徑切邊未用」，就解釋了現行 5,934 刻與理論下限之間絕大部分的落差。

---

## 1. 整段手航規劃演算法設計

### 1.1 問題數學模型與 Core 物理約束

目標：從起點港海路入口 $(x_0, y_0)$、出港初始航向 $h_0$（`SailingRules.cs:283`）、出發刻 $t_0$ 出發，選擇每刻指令序列 `(TurnSail*, Heading, ToggleHalfSail)`，最小化進入目標港靠港判定圓盤（`SailingRules.cs:639-650`）的總遊戲刻數 $T$。

必須精確納入模型的 7 項 Core 機制：

| 機制 | Core 位置與精確規則 | 對演算法設計的結構性意義 |
|---|---|---|
| **死區帆角** | `OceanFlow.cs:149-151` `TurnSail(±4)` 零刻且不經過 `LinkedSailAngle`；旗艦**至少留 1 間空主帆艙**時 `HasEmptyMainSailCabin()==true`（`SailingRules.cs:406,419-429`），轉舵不連動帆角也不會彈出死區。 | 帆角**不需成為搜尋狀態維度**！每刻依**當下實際船頭 `h`** 零刻查表 `BestSail[wa, ws, h]` 即為全局最優；唯一前提是 `TrimMax ≥ 32` 且旗艦空一間主帆艙（或非空時每轉完 1 刻再 0 刻壓回死區）。 |
| **轉舵速率 (`MaxTurn`)** | `SailingRules.cs:384-389, 395-407`：`MaxTurn = TruncDiv(舵手操船術, 40) + SizeTurnBonus`（小 12／中 4／大 2）。每刻**先用舊航向位移，再往 `commandHeading` 轉最多 `MaxTurn`**。 | 大船（29 型）未練人時 `MaxTurn = 2..5`，轉彎半徑 $R_{\text{turn}} = v / (\text{MaxTurn}\cdot 2\pi/256)$ 高達 **80～204 px**；練滿（操船 400）時 `MaxTurn = 12`（$R_{\text{turn}} \approx 34\text{ px}$）。規劃必須帶**航向狀態或精確轉向懲罰**，否則會產生微之字與出港／繞岬撞岸。 |
| **撞岸 (`IsBlocked`)** | `SailingRules.cs:445-468, 571-597`：陸地格（2）全擋；海格（0）全通；沿岸格（1）僅擋格內 `rx<5`/`rx≥11` 或 `ry<5`/`ry≥11` 且該正鄰格為陸地者。**關鍵陷阱**：若 `heading != commandHeading` 且撞岸，Core 直接 `return`（**0 位移且不觸發自動滑牆**），每刻白白原地轉舵。 | 規劃器不能只在格中心檢查 `IsPassable`，邊轉移必須保證**像素線段全程不觸碰沿岸格 5px 禁帶**；執行層必須提前 $K$ 刻起轉，絕對避免「轉向途中撞岸 0 位移」。 |
| **海流** | `SailingRules.cs:541-543`：`sqrt(t² + c² + dir(cd-h+64)*c*t/256)`，全圖 `c ∈ [0..7]`。 | 併入 50×25 氣候格的速度查找表 `SpeedLut[layer, gx, gy, offset, gust, h]`，零額外搜尋成本。 |
| **風偏隨機漫步（TAS 預看）** | `WeatherRules.cs:84-105`：每日午夜（`WorldTick % 48 == 0`）依當前所在氣候格 `baseWindSpd`，擲骰更新 `WindAngleOffset ∈ [0..20]`（±28.1° 擺幅！）與 `WindGustFlag ∈ {0, 1}`（風速 +1，約 +6%～8% 速度）。靠港重設為 `(10, 0)`（`SailingRules.cs:704-705`）。 | 單次風偏差 20 可讓逆風段差 20%～35%（見第 4 節 `off=0..20` 實算）。依 TAS 規則可預看亂數：出港前以**影子世界推演**預知每日 `(offset[d], gust[d])` 序列，餵給時間相依規劃器；詳見 §1.3。 |
| **上下半年風層切換** | `SailingRules.cs:192-193`：`Calendar.At(tick).MonthIndex <= 5 ? 0 : 1`（無閏年，7 月 1 日 0 時＝年內第 181 天為切換點）。 | 5～6 月出發的長航段（或任何跨 6/30→7/1、12/31→1/1 的航段）會中途風向 180° 反轉（如印度洋／西非差達 2 倍）。時間相依搜尋以 `t_cur = t_0 + g` 直接查當刻 `layer(t_cur)` 即可精確銜接。 |
| **靠港判定半徑** | `SailingRules.cs:637-690`：圓心 `MapX/Y + off`（大港 24、小港 16），半徑 `R = off + 16`（大港 40、小港 32）。未發現港在發現半徑（`off + 32 + 瞭望/10` ≥ 48/56）首次掃描時只標記已發現、**當刻不問靠港**，次刻進靠港圈才問。 | 終點不是單一 `SeaEntry` 點，而是**靠港圓盤內所有非 `IsBlocked` 可達格的集合（Multi-Goal）**；只要從外緣切入圓盤就立刻結算，單港可省 15～35 px（3～10 刻），16 段合計省 60～140 刻。 |

---

### 1.2 三種演算法比較與推薦

| 維度 | 等時線法（Isochrone） | 格點動態規劃（Grid DP） | **時間相依 A*（TD-A*，推薦）** |
|---|---|---|---|
| **核心機制** | 固定時間步長 $\Delta t$ 向外擴張連續座標波前，按極角分扇區剪枝。 | 在 $(x, y, h, t)$ 離散網格上由終點倒推值函數 $V(x,y,h,t)$（或前向全圖 Dijkstra）。 | 以可採納啟發 $f = g + h$ 引導，僅展開最優走廊附近的時間相依狀態 $(u, dir)$。 |
| **複雜地形／島嶼／海峽** | **弱**：半島與島嶼（麻六甲、索哥德拉、好望角、加勒比）造成波前撕裂與自交（isochrone folding），極角扇區易誤刪繞島最優支線，補丁極複雜。 | **強**：自然繞過任意非凸地形。 | **強**：天然處理任意複雜海岸、海峽、島嶼與敵港禁區。 |
| **時間相依風場與 7/1 換層** | **強**：每一層波前對應固定時刻 $t_k$。 | **中**：需顯式擴增時間維度 $T$，狀態空間乘上 15～30 倍。 | **強**：節點 $g(u)$ 即到達刻數，轉移時直接查 `wind(t_0 + g(u))`；非 FIFO 換季邊界可用「允許重開（re-open）」或日分桶處理。 |
| **轉舵速率與微之字抑制** | **中**：連續展開易納入 `MaxTurn`，但扇區合併常抹掉航向差異。 | **弱（維度災難）**：16px × 16 航向 × 15 天無法在 1 秒內跑完。 | **強**：結合多解析度（開闊海 64px、沿岸 16px）後，全圖僅 ~22 萬空間格，加 16 航向維度仍可在數十毫秒內收斂。 |
| **靠港半徑（多終點）** | 需靠前瞻碰撞偵測圓盤。 | 終點圓盤設 $V=0$ 即可，自然支援。 | 終點設為圓盤內所有合法格集合，啟發減去 $R_{\text{dock}}$，自然支援。 |
| **單段計算量（C#，5,738 px 跨大西洋）** | 150～600 ms（若為防繞島誤剪而加細扇區，可能 > 1 s）。 | 局部窗 12 萬格 × 16 航向 × 16 天 ≈ 3,000 萬狀態，**> 10 秒（超時）**。 | **~15～40 ms**（6.7 萬狀態展開；加粗圖反向 DP 啟發後降至 ~2～3 萬狀態）。 |
| **實作維護與現有 Bot 整合** | 需重寫整套幾何波前／剪枝器，難除錯。 | 記憶體與算力過重。 | 與現有 `PassMap`（已用世代戳記＋`PriorityQueue`）高度同源，極易整合與單元測試。 |

#### 推薦架構：**三段式混合架構（粗圖反向 DP 啟發 ＋ MR-H-TD-A* ＋ 1 刻精確 Core 滾動執行器）**

我們把 Grid DP 的強項（全域地形與風區下界）壓縮到一張極小的粗圖上作為啟發函數，把搜尋主力交給**多解析度航向狀態時間相依 A*（Multi-Resolution Heading-Augmented Time-Dependent A*, MR-H-TD-A*）**，再由 **1 刻精確 Core 滾動執行器**負責像素級 `IsBlocked` 與 `MaxTurn` 精細貼合：

```mermaid
flowchart LR
    A["出港前 Snapshot World/Rng"] --> B["Stage 1: 影子風偏預測器<br/>取得 WindOffset[d], Gust[d]"]
    B --> C["Stage 2: 粗圖反向 DP (160px)<br/>0.5 ms 產出地形+區域風速啟發 h(x,y)"]
    C --> D["Stage 3: MR-H-TD-A*<br/>64px開闊海 + 16px沿岸 × 16航向<br/>15~40 ms 產出時間最優航跡"]
    D --> E{"跨氣候格午夜位置<br/>與初估一致?"}
    E -- "否 (最多重跑1次)" --> B
    E -- "是" --> F["Stage 4: 1刻精確Core執行器<br/>0刻當前航向調帆 + 前瞻起轉 + 逆風跳躍"]
```

---

### 1.3 關鍵設計細節

#### (1) 多解析度格點解析度（Multi-Resolution Grid）
在真實 `world_cellclass.bin`（$2500 \times 1250 = 312.5$ 萬格，每格 16 px）上直接統計：
- 以 **64 px（$4\times 4$ 格）**切分全圖得到 $625 \times 312 = 195,000$ 個宏格：
  - **純開闊海宏格**（16 格皆為 `SeaCell=0` 且外擴 1 格無陸地）：**112,389 格（57.6%）**。因氣候風場以 800×800 px 為單位常數，開闊海以 64 px 步進**不損失任何風場解析度**，節點數直接降 **16 倍**！
  - **混合／沿岸宏格**（含 `CoastCell=1` 或鄰陸，或距起／終點 ≤ 160 px）：僅 **11,769 宏格（6.0%）**，展開為 **16 px 精細格**（約 11 萬可通行格）。
  - **純陸地宏格**：70,842 格（36.3%，直接忽略）。
- **全球靜態混合圖總節點數僅 ~22.2 萬格**（比全圖 16 px 可通行格 192.1 萬縮減 **8.7 倍**），且**完全保留所有海峽、港灣、島嶼與沿岸格的 16 px 精細度**。
- **跨層接縫（64 px ↔ 16 px）**：在純開闊海宏格與混合宏格的交界處，建立雙向邊連至相鄰 16 px 邊界格（步長用真實歐氏像素距離），A* 透明視之為一般有向邊。

#### (2) 航向狀態與轉移（16 方向、精確像素碰撞與轉向成本）
- **狀態定義**：`State = (nodeId, dirIdx)`，其中 `dirIdx ∈ 0..15`（對應 16 個互質步進向量 `(dx, dy) ∈ [-2..2]²`，涵蓋每 14°～26.6° 的 16 個航向：`0, 19, 32, 45, 64, 83, 96, 109, 128, 147, 160, 173, 192, 211, 224, 237`）。
  - **為何選 16 方向而非 8 方向？** 現有 `WindAstar` 用 8 方向（間距 45°），在逆風與斜逆風段無法表達 18°～27° 的最佳搶風角，被迫在兩個 45° 方向間做階梯微之字（`盧安達→聖喬治` 損失 138 刻的元兇）。16 方向最小夾角 18.4°（`atan2(1,2)=26.6°`、`45°-26.6°=18.4°`），已覆蓋逆風 VMG 平坦高原（±11°～±34° 僅差 < 1.5%）；且在沿岸 16 px 格上最多檢查 16 條邊（開闊海 64 px 亦為 16 條邊）。
  - **進階精修（後處理連續角度拉直）**：A* 產出 16 方向航跡後，做一次**時間精確視線拉直（True-Heading String Pulling）**——直接用實際連續方向角 `Atan256(dx, dy)` 沿線段每 32 px 積分真實速度（含死區與跨氣候格），若拉直後刻數更少且全程 `IsBlocked` 安全，則合併成連續航向長腿。這能把 16 方向的 1%～2% 離散誤差再吃掉，逼近 32 方向甚至連續最優！
- **邊權重（精確刻數）**：
  $$\text{cost}\big((u, d_{\text{prev}}) \to (v, d_{\text{new}})\big) = \frac{\text{DistPx}(u, v) \times 128}{\text{SpeedLut}(t_{\text{cur}}, u, h_{\text{new}})} + \text{TurnPenalty}(h_{\text{prev}}, h_{\text{new}}, \text{MaxTurn}, \text{sea}(t_{\text{cur}}, u))$$
  - `TurnPenalty` 不再是隨意經驗常數，而是**直接預計算的精確有效損失刻數**（見第 2.2 節實算表）：
    - 模擬從 `h_prev` 以每刻 `MaxTurn` 轉到 `h_new`（每刻 0 刻最佳調帆），計算「轉向耗時 $N_{\text{turn}}$」減去「轉向期間沿新方向累積位移折合的等價刻數」。
    - 加上一筆極小平手懲罰 `+0.15` 刻（只要 `d_new != d_prev`），即可**100% 消除等價路徑的微之字震盪**，自動把 `NW-N-NW-N` 整理成兩條乾淨長腿 `NW... → N...`！
- **沿岸像素安全濾網（靜態預計算 16-bit Mask）**：
  - 對於每個 16 px 沿岸格 `u`，靜態啟動時一次性預計算一個 `ushort ClearMask[u]`（16 bits），每個 bit 代表對應 16 方向從 `u` 格中心連到 `v` 格中心的像素線段（每 2 px 取樣）是否**全程 `IsBlocked == false`**。
  - A* 展開時只需 1 次位元運算 `(ClearMask[u] & (1 << d)) != 0`，O(1) 零開銷，徹底取代昂貴的動態碰撞檢查與粗暴的「沿岸格成本 ×3」失真懲罰！
  - 另對窄岸邊（`CellClass == 1` 且兩側以上鄰陸）只加極微弱安全係數（例如 `×1.02`～`×1.05` 或依 `MaxTurn` 要求的轉彎餘裕過濾），只在開闊海與貼岸速度幾乎相同時偏向外海，不再為了避沿岸繞大遠路。

#### (3) 粗圖反向 DP 啟發（消除全球 `vmax` 失真）
現行 `PassMap.cs:208-214` 用全球最大風速（1,771）當啟發下界，在平靜海域（速度 500～900）退化成無引導 Dijkstra。改為：
- 維護一張 **160 px 粗海圖（$250 \times 125 = 31,250$ 格，每 5×5 粗格正好對齊 1 個 800×800 氣候格）**。
- 單段規劃開始前，從目標港所在粗格往回做 8 鄰反向 Dijkstra：每個粗格 $c$ 的鬆弛速度取「該氣候格在相關時間窗內（單層或跨 7/1 則取兩層聯集、涵蓋可能風偏與陣風）所有 256 航向之**最大船速** $V_{\max}(c)$」。
- 因 $V_{\max}(c) \ge$ 該氣候格內任何方向實際船速，故 $h_{\text{coarse}}(x, y)$ **嚴格可採納（admissible）且一致（consistent）**，且已經繞過大陸與半島、並緊貼當地真實風速！
- **耗時**：31,250 格最壞情況（實務上可提前截斷在 $1.5 \times$ 起點值）在 C# 僅 **< 0.5 ms**，卻能把主 A* 展開狀態數再砍 **2～4 倍**。

#### (4) TAS 亂數預看（處理 `WindAngleOffset` 與 `WindGustFlag` 隨機漫步）
`WeatherRules.cs:84-105` 在每日午夜讀取「玩家當下所在氣候格 `(gx, gy)` 的 `baseWindSpd`」並消耗 `_ctx.Rng`（同一顆 RNG 也被 NPC 艦隊與城鎮日結共用）。依 TAS 規則（可看亂數、分岔，不改 Core／記憶體），分兩層運用：

1. **基本層（被動預看，無須消耗額外亂數，完全合規）**：
   - **Pass 1**：先用目前 `(WindAngleOffset, WindGustFlag)`（剛出港為 `(10, 0)`）跑一次快速 MR-H-TD-A*（~15 ms），取得初始預測軌跡 $P^{(0)}$ 及每個午夜預計所在的氣候格序列 $(gx_d, gy_d)$。
   - **Shadow Rollout**：複製一份 `World`（透過 `WorldStore` / `CopyInto` 記憶體深拷貝，C# < 1 ms）與 `RuleBook`，在影子世界中僅沿 $P^{(0)}$ 的預計位置推進 `WorldClock` 到預計抵達天數（或若已知途中有固定海戰／事件則略過，單純模擬航行推進；**注意**：只要船在每個午夜落在相同 `baseWindSpd` 的氣候格內，影子世界消耗的 RNG 次數與真實世界完全一致！），讀出精確的每日表 `WindTable[d] = (offset[d], gust[d])`。
   - **Pass 2**：將 `WindTable[d]` 代入 MR-H-TD-A* 重算最終最優航跡 $P^{(1)}$（~15 ms）。若 $P^{(1)}$ 在某日午夜跨入不同 `baseWindSpd` 的氣候格，最多再做 1 次驗證迭代（通常 1～2 次即為不動點）。
   - **退化保護**：若航程中途發生未預期的 RNG 擾動（如意外遇敵／避敵改變路線），午夜讀到實際 `(offset, gust)` 與 `WindTable[d]` 不符時，立即觸發局部重算（見 §1.5）。
2. **進階 TAS 選項（主動控骰，可選）**：
   - `OpenExplore`（海上探索）為 **0 刻**動作且會消耗固定次數 RNG（`kb/02` 第 149、176 行）。於午夜前 1 刻（`HourTick == 47`）預看接下來幾組探索次數 $k \in \{0..15\}$ 後午夜的 `(offset, gust)`，挑選讓 `WindGustFlag = 1`（全天風速 +1，航速直接 **+5%～8%**）且 `WindAngleOffset` 偏向最有利端點（0 或 20）的 $k$ 值！
   - 依第 4 節實算：全程 `WindGustFlag = 1` 可把 16 段理論下限從 4,841 刻壓低至 **4,608 刻（再省 4.8%）**，加上有利 `WindAngleOffset` 端點可達 **~4,200 刻**。此選項獨立於主規劃器，開關可控。

---

### 1.4 資料結構、每步刻數與重新規劃時機

#### 核心資料結構（C# 零 GC 壓力設計）

```
1. HybridNavGraph（全域靜態單例，程式啟動建一次，~12 MB）：
   - byte[]  CellClass        // 2500 * 1250 = 3.125 MB（直接鏡像 world_cellclass.bin）
   - ushort[] ClearMask16     // 2500 * 1250 = 6.25 MB（沿岸格 16 方向像素級 IsBlocked 位元遮罩）
   - int[]   NodeIdOfTile     // 2500 * 1250：開闊海指向 64px 宏格 ID，沿岸指向 16px 精細格 ID
   - struct NavNode { ushort Px, Py; byte Scale(16|64); byte CoastFlags; int EdgeOffset; byte EdgeCount; }
   - struct NavEdge { int ToNode; byte Dir16; ushort DistPx; }  // 靜態壓縮鄰接表（CSR），~22.2 萬節點
   - CoarseGrid (250 × 125)：每格 160 px，存通行性與氣候格索引

2. SpeedLut（依旗艦帆力＋船首像＋水手比例建立，僅旗艦／配置變更時重建，< 1 ms）：
   - ushort[256 * 20 * 256] BestSpeedNoCurr // [wa(0..255), ws(0..19), heading(0..255)] → 最佳推力（含/不含死區）
   - byte[256 * 20 * 256]   BestSailAngle   // 對應最佳帆角（步進 4，0 刻可達）
   - 實際查速時 O(1) 讀推力再補海流合成（或直接對當日 (layer, off, gust) 緩存 50×25×16 陣列 = 20,000 ushort = 40 KB，全塞進 L1/L2 Cache！）

3. TdAStarWorkspace（[ThreadStatic] 重用，世代戳記免清空）：
   - float[] GScore           // TotalNodes * 16（~22.2 萬 × 16 = 3.55M float = 14.2 MB）
   - int[]   ParentState      // 同大小，14.2 MB
   - int[]   Stamp            // 世代戳記，14.2 MB（每次規劃只 _gen++，O(1) 初始化）
   - PriorityQueue<int, float> OpenSet

4. VoyagePlan（單段規劃產出）：
   - uint PlanStartTick
   - (byte Offset, byte Gust)[] PredictedWindByDay
   - List<WayLeg> Legs        // 每腿：(StartPx, EndPx, Heading256, IsCoastal, ExpectedArriveTick)
   - HashSet<int> GoalTiles   // 目標港靠港圓盤內所有非 IsBlocked 格
```

#### 每步刻數（Execution Granularity）
- **核心原則**：在 UW4 Core 中，`SailStep(1)` 跑 4 次與 `SailStep(4)` 跑 1 次所消耗的**遊戲刻數完全相同**（都是 4 刻），唯一差別是額外的 C# 回合呼叫開銷（1 刻約 5～15 μs，一趟 6,000 刻全用 1 刻也不過多花 60 ms 牆鐘時間）。
- **建議策略（事件驅動自適應步長）**：
  1. **強制 `ticks = 1`** 的情況（確保零失速、零撞岸、零跨界延遲）：
     - 正在轉舵（`FlagshipHeading != desired`）：**每刻必須用當下實際 `FlagshipHeading` 重新 0 刻調帆！**
     - 位於沿岸區（距陸地 ≤ 48 px）或距起終點／航點 ≤ 80 px。
     - 距下一個午夜（`48 - (WorldTick % 48)`）或下一個 800 px 氣候格邊界只剩 1 刻。
     - 處於避敵狀態或即將觸發未發現港的發現／靠港圈。
  2. **開闊海穩定定常直航**（`FlagshipHeading == desired`、遠離陸地 > 64 px、不換航向）：
     - `ticks = min(8, ticksToNextClimateCell, ticksToMidnight, ticksToWaypoint)`。
     - 如此既在所有關鍵瞬間達到 **1 刻最高精度**，又把整趟開闊海動作數壓縮 4～8 倍。

#### 重新規劃時機（Replan Triggers）
正常航段**只規劃 1 次（出港當刻）**，絕不像現行 bot 每步重猜；僅在以下 5 種事件發生時重算：
1. **午夜風場預測失準**：`HourTick == 0` 時實際 `WindAngleOffset` 與 `PredictedWindByDay[d]` 差距 **≥ 3**（約 4.2°），或 `WindGustFlag` 與預測不同且後續仍需 > 1 天。
2. **偏離參考軌跡過遠**：避敵、海戰撤退或順路補給村返回後，船位距當前計畫腿垂直距離 **> 64 px**。
3. **船況／配置突變**：海戰損員跌破 `RequiredCrew`、疲勞跨 50（划槳失效，僅影響划槳船）、旗艦更換或主帆艙人員變動。
4. **未預期撞岸**：若執行層觸發 `IsBlocked` 超過 1 刻（代表該處有未預料微地形），將該精細格邊暫時標記並從當前 `(PosX, PosY, FlagshipHeading)` 重算。
5. **目的地變更**：`SetDestination` 換港或緊急改道。

---

### 1.5 計算量估算（C#，單段 < 1 秒保證）

以真實 UW4 地圖實測（`bench_multires.py`）之展開狀態數，對照 C# (.NET 8/10, Release) 單次狀態展開成本（扁平陣列查表＋位元遮罩檢查＋二元堆積推送，16 鄰邊合計約 250～350 ns／狀態）：

| 航段（代表距離） | 粗圖反向 DP | 64px+16px × 16 航向展開狀態（無粗圖啟發實測） | 加粗圖啟發後預估展開狀態 | 單次 MR-H-TD-A*（C# 估時） | 含 Pass1 + 影子 RNG + Pass2 總估時 |
|---|---:|---:|---:|---:|---:|
| 短沿岸（莫三比克→索法拉 1,368 px） | < 0.3 ms | ~3,500 | ~1,500 | ~0.5 ms | **~3 ms** |
| 中逆風（盧安達→聖喬治 2,028 px） | < 0.4 ms | 10,227 | ~4,000 | ~1.5 ms | **~8 ms** |
| 中跨洋（卡利亥特→索哥德拉 2,454 px） | < 0.4 ms | 16,955 | ~6,500 | ~2.5 ms | **~12 ms** |
| 長跨洋（綠角→卡恩內 4,078 px） | < 0.5 ms | 45,261 | ~18,000 | ~7 ms | **~25 ms** |
| **極長跨洋（聖約翰→馬德拉 5,738 px）** | **< 0.6 ms** | **67,300** | **~25,000** | **~10 ms** | **~35～70 ms** |
| 極端繞洲（例：里斯本→麻六甲級別） | < 1.0 ms | ~180,000 | ~70,000 | ~28 ms | **~90～150 ms** |

- **結論**：即使最長跨大西洋航段加上 2 次迭代與影子世界 RNG 推演，C# 總耗時僅 **35～70 ms**，距離 1,000 ms 門檻仍有 **14×～28× 的安全餘裕**。記憶體固定常駐約 55 MB（每條執行緒工作陣列 43 MB，七主角平行時若要省記憶體可用 `Dictionary` 或動態局部視窗陣列，降為每執行緒 < 4 MB）。

---

## 2. 沿岸逆風段分析與最佳實踐

### 2.1 三大損失熱點的真實物理診斷（基於 `climate_zones.bin` 與實測日誌）

將三個被點名的重災區對照真實氣候表（Layer 0，2～6 月，`offset=10`）與 `long2.log`／`fp2_b.log` 逐日軌跡後，我們發現**三區的虧損成因並不相同**：

1. **莫三比克 → 索法拉**（直線 1,284 px，方位 `150` SSW；`long2` 285 刻、`fp2_b` 242 刻 vs **理論下限 133.3 刻**）：
   - **令人意外的真相：這段上半年根本不是逆風！** 沿途三氣候格 `(30,14), (30,15), (29,15)` 風向皆為 `122`（S）、風速 8，與航向夾角 **`rel = +28`（極品側順風，死區速 467 px/日）**！
   - **為何虧掉 109～152 刻（近一半時間）？**
     - `long2`：莫三比克出港航向為 `77`（正東），`CoastalHeading` 為了轉向 SSW 在出港沿岸來回撞牆震盪 **3 整天**（d76–d78 每日淨移僅 56、75、64 px，航跡卻走了 156、135、137 px）。
     - `fp2_b`：出港後 3 天飆到 `(23994, 12639)`（距索法拉僅 140 px，當時進度完全貼齊 133 刻下限！），結果在第 77 天進港時因**高速轉彎半徑大（$R_{\text{turn}} \approx 81\text{ px}$）＋ `CollisionSafeHeading` 往外海硬推**，直接衝過頭開到 `(24092, 12811)`（超出索法拉東南方 200 px），回頭變成**正逆風（`rel ≈ 188°`）**硬爬 2 天才進港，憑空蒸發 ~100 刻！
2. **幾內亞灣三段（盧安達 → 聖喬治 → 希拉雷奧湟 → 綠角）**（`fp2_b` 合計 1,244 刻 vs **理論下限 999.4 刻**，虧 245 刻）：
   - **這才是真正的上半年正逆風地獄**：過了盧安達南格 `(26,13)` 後，整片幾內亞灣 `(26,12)..(22,10)` 吹穩定的 **`106`（SSE）風速 10**：
     - `盧安達→聖喬治`（方位 `235` NNW）：**`rel = -127`（178.6°，直撞正逆風斷崖！）**。現行 `fp2_b` 在開闊海（`open=1`）d98–d103 連續 6 天每天只走 102～150 px，d102 甚至出現 `bestAtHeading 36`——主因是 8 方向 `WindAstar` 只能選 `NW(224)` 與 `N(0)`，無轉向懲罰且 `SmoothTimed` 拒絕合併階梯，船每隔幾天就穿越正逆風斷崖並被 `SeaNavigator.cs:474` 失速調帆！
     - `希拉雷奧湟→綠角`（方位 `230` NW）：**`rel = +124`（174.4°，正好落在 36/日懸崖邊緣！）**，右側緊貼非洲陸地，直瞄航點會直接掉崖，只須先偏西外海（`212..218`，185～205/日）拉出一條乾淨腿，到 layline 後一次換舷轉 `248..254` 直切綠角靠港圈即可。
     - `聖喬治→希拉雷奧湟`（方位 `199` W，`rel = +93` 側逆風，240～310/日）：主要損耗在出聖喬治（d106 `moved 45, track 144` 港外打轉 1 天）與近希拉雷奧湟切入沿岸時被迫轉 `NW(224)`（`rel=+118` 降到 168/日）。
3. **卡恩內 → 馬拉開波**（直線 2,126 px，方位 `204` WNW；`long2` 617 刻、`fp2_b` 516 刻 vs **理論下限 482.8 刻**）：
   - 全段風向 `106`（SSE）風速 10，整體方位 `rel = +98`（斜逆風，約 225/日），另附全圖最強逆流 `cs = 6..7`（NE/ENE，但依 Core 公式僅減速 ~1.3 px/日）。
   - `fp2_b` 已比 `long2` 省 101 刻，剩餘 33 刻落差來自 d136–d139 連續 4 天沿南美東北岸被迫走 8 方向的 `NW(224)`（`rel=+118`，僅 163/日），改用 16 方向 `WNW(211)`（`rel=+105`，200/日）或提早切出海岸改走 `W(192)`（`rel=+86`，275/日）即可吃下這 33 刻。

---

### 2.2 Core 撞岸幾何、轉彎半徑與換舷成本的精確量化

#### (A) 轉彎半徑與最小離岸安全距離
設船速 $v = \text{speed}/128$（px/刻），角速度 $\omega = \text{MaxTurn} \cdot \frac{2\pi}{256}$（rad/刻），則轉彎半徑：
$$R_{\text{turn}} = \frac{v}{\omega} = \frac{v \cdot 40.74}{\text{MaxTurn}}$$

當船以接近角 $\alpha$（航向與海岸線的夾角）駛向岸邊並準備向外轉出時，從發出轉舵到航向轉至平行海岸線，向岸垂直滲透距離（加上 Core `IsBlocked` 沿岸格 5 px 禁帶與「先移動再轉舵」的 1 刻延遲）為：
$$D_{\text{safe}}(\alpha, v, \text{MaxTurn}) = \underbrace{5}_{\text{Core邊帶}} + \underbrace{v \sin\alpha}_{\text{首刻先位移}} + \underbrace{R_{\text{turn}}(1 - \cos\alpha)}_{\text{轉向弧線滲透}} + \underbrace{4}_{\text{微調安全裕度}}$$

實算數值（29 型滿帆）：

| 舵手條件 | `MaxTurn` | 逆風近岸（$v=4.5$ px/刻，$\alpha=25^\circ$） | 斜逆風沿岸（$v=6.0$ px/刻，$\alpha=45^\circ$） | 順側風高速繞岬／進港（$v=10.5$ px/刻，$\alpha=90^\circ$） |
|---|---:|---:|---:|---:|
| 空舵手／低等大船 | 2 | $R=92$ px → **$D_{\text{safe}} \approx 20$ px（1.5 格）** | $R=122$ px → **$D_{\text{safe}} \approx 49$ px（3.5 格）** | $R=214$ px → **$D_{\text{safe}} \approx 234$ px（15 格！）** |
| 實測基準（操船 126） | 5 | $R=37$ px → **$D_{\text{safe}} \approx 15$ px（1 格）** | $R=49$ px → **$D_{\text{safe}} \approx 28$ px（2 格）** | $R=86$ px → **$D_{\text{safe}} \approx 106$ px（7 格）** |
| 練滿舵手（操船 400） | 12 | $R=15$ px → **$D_{\text{safe}} \approx 12$ px（1 格）** | $R=20$ px → **$D_{\text{safe}} \approx 19$ px（1.5 格）** | $R=36$ px → **$D_{\text{safe}} \approx 56$ px（3.5 格）** |

> **關鍵洞見**：
> 1. **逆風近岸搶風並不需要離岸很遠**（因為逆風船速僅 4～5 px/刻且接近角 $\alpha$ 小，只要離陸地邊緣 **24～32 px（1.5～2 格）** 就完全不會擦到 5 px 禁帶）！
> 2. **真正會衝過頭／撞岸失速的是「高速順側風繞岬或進港」**（如莫三比克→索法拉、索哥德拉出港）：$v=10.5$ px/刻時 `MaxTurn=5` 需提前 **~100 px（約 10 刻前）** 開始起轉！若港灣狹窄無法提早起轉，可執行 **0 刻 `ToggleHalfSail(true)`** 把 $v$ 減半、$R_{\text{turn}}$ 瞬間減半，轉完立刻切回全帆——遠勝撞岸 0 位移卡死！

#### (B) 單次逆風換舷成本實算（Core 精確逐刻模擬，`wa=128, ws=10`）

下表以 Core 公式逐刻模擬從 `upwind + off` 轉至 `upwind - off`（跨越正逆風 `128`），比較「每刻 0 刻依當前航向最佳調帆」與「現行 bot（`SeaNavigator.cs:474` 轉向時依目標航向調帆而失速）」的**淨損失刻數**（總轉向刻數 − 轉向期間前進位移折合的理想刻數）：

| `MaxTurn` | 換舷半角 `±off` | 理想 VMG (px/日) | 總轉向刻數 | **最優調帆淨損（刻）** | **現行 Bot 失速淨損（刻）** | 轉向期橫向衝出 (px) |
|---:|---:|---:|---:|---:|---:|---:|
| 2 | ±16 (±22.5°) | 167.0 | 16 | **4.05** | 10.30（2.5×） | 5.9 |
| 2 | ±24 (±33.8°) | 167.4 | 24 | **4.10** | 15.19（3.7×） | 13.8 |
| 5 | ±12 (±16.9°) | 164.7 | 5 | **1.57** | 3.92（2.5×） | 1.7 |
| 5 | ±20 (±28.1°) | 166.7 | 8 | **0.85** *(共振只踩 1 刻斷崖)* | 5.57（6.6×） | 4.5 |
| 5 | ±24 (±33.8°) | 167.4 | 10 | **1.64** | 6.40（3.9×） | 6.2 |
| 12 | ±8 (±11.2°) | 164.4 | 2 | **0.78** *(對齊起跳可達 **0.0**！)* | 1.57 | 0.7 |
| 12 | ±16 (±22.5°) | 167.0 | 3 | **0.80** *(對齊起跳可達 **0.0**！)* | 2.37 | 1.5 |
| 12 | ±24 (±33.8°) | 167.4 | 4 | **0.82** | 3.19 | 3.4 |

> **零刻跳崖技巧（No-Go Zone Tunneling）**：因 `sa % 4 == 0` 下 36/日斷崖僅在 `upwind + [-4..+4]`（寬 9 格），當 `MaxTurn ≥ 10` 時，只要在換舷前 1 刻先把航向微調到 `upwind + 5`，下一刻直接下達 `upwind - 5`（步進 `-10`），船頭將直接從 `+5` 跳到 `-5`，**完全不經過 `[-4..+4]`，換舷淨損降至 0.0 刻！**（`MaxTurn = 5` 時對齊起跳於 `±5` 或 `±10` 則可保證只踩 `0` 一刻，淨損減半為 **0.85 刻**。）

---

### 2.3 沿岸逆風最佳做法（離岸距離、搶風角、單腿長度）

綜合上述幾何與動力學公式，沿岸逆風段的最優操船守則如下：

1. **優先判定是否為「單腿不換舷走廊」**：
   - 若海岸線方向與風向夾角滿足 `|rel| ≤ 123`（距正逆風 > 7°），**直接沿海岸平行線偏外 1.5～2 格（24～32 px）拉一條連續航向長腿**（靠 16 方向＋連續角度拉直），完全不必換舷（例如卡恩內→馬拉開波全程幾乎無須換舷）。
2. **正逆風走廊（海岸與正逆風夾角 < 10°，如希拉雷奧湟→綠角）**：
   - **最佳搶風角**：選 `off_upwind = 16..24`（22.5°～33.8°）為理想值（VMG 167/日最高）；若走廊狹窄受岸阻擋，可壓窄至 `off_upwind = 8..12`（11.25°～16.9°），VMG 仍有 164～165/日（僅損 1.5%）但橫向寬度砍半！
   - **離岸距離 $D_{\text{offshore}}$**：
     - 貼岸側轉折點保持距陸地邊緣 **$D_{\text{near}} = \max(24\text{ px},\; D_{\text{safe}})$**（即 `MaxTurn ≥ 5` 時 1.5～2 格＝24～32 px，`MaxTurn = 2` 時 3 格＝48 px），絕不踏入靠陸沿岸格的 5 px 禁帶。
     - 外海側不設固定上限，而以 **Layline（直切終點靠港圈的最後一腿）** 與**氣候格風向邊界**為準——如果外海有更有利的氣候格（風向偏 16～32 單位），MR-H-TD-A* 會自動把腿拉到該氣候格。
   - **單腿長度 $L_{\text{leg}}$**：
     - 設單次換舷淨損為 $c_{\text{tack}}$ 刻（最優調帆下 `MaxTurn=5` 約 1.2 刻、`MaxTurn=12` 約 0.8 刻）。若要求換舷開銷占比 `< 1.5%`，則單腿至少應走 $T_{\text{leg}} \ge c_{\text{tack}} / 0.015 \approx 55\text{～}80$ 刻，對應距離 **$L_{\text{leg}} \ge 190\text{～}280\text{ px}$**（約 1.1～1.7 天）。
     - 在開闊海正逆風段（如盧安達→聖喬治後半段），理想就是 **1 次換舷＝2 條長腿**（第一腿走至目標 Layline，第二腿直切進港，總換舷成本 < 1.6 刻）；絕不允許小於 **48 px（~12 刻）** 的高頻微之字。
     - 若接近目的港進入最後 100 px 且需微調對齊靠港圓盤邊緣，寧可採用 `off_upwind = 6..10`（仍維持 165/日）微斜切入圓盤，也不要在港外大角度折返。
3. **高速進港與出港防衝過頭（解決索法拉、索哥德拉問題）**：
   - 進港最後 150 px 嚴格由 **Core 1 刻前瞻滾動** 接管：計算當前航速下的轉向圓弧，提前於距轉折點 $R_{\text{turn}}\tan(\Delta\theta/2)$ 處開始轉舵，並直接瞄準**靠港圓盤（半徑 32/40）上最接近當前切線的非阻擋像素**，杜絕衝過頭落入下風區。

---

## 3. 演算法偽碼與現有 `SeaNavigator` 接線設計

### 3.1 核心演算法偽碼

```text
// ═══════════════════════════════════════════════════════════════
// Module 1: Static HybridNavGraph (啟動時一次性建構)
// ═══════════════════════════════════════════════════════════════
function BuildHybridGraph(sailTables):
    // 1. 預計算每個 16px 格的 16 方向像素級 IsBlocked 遮罩
    for ty in 0..1249, tx in 0..2499:
        if CellClass(tx, ty) == Land: continue
        mask = 0
        for d in 0..15:
            (dx, dy) = Moves16[d]
            if PixelSegmentClear(Center(tx, ty), Center(tx+dx, ty+dy)):
                mask |= (1 << d)
        ClearMask16[ty * 2500 + tx] = mask

    // 2. 切分 64px 宏格 (625 × 312)：四周 1 格皆為 SeaCell(0) 者歸為宏格，其餘保留 16px 格
    for my in 0..311, mx in 0..624:
        if AllSeaWithHalo(mx*4, my*4, size=4, halo=1):
            node = AddMacroNode(mx, my, scale=64)
            AssignNodeIdTo4x4Tiles(mx, my, node)
        else:
            for each passable 16px tile (tx, ty) inside (mx, my):
                node = AddFineNode(tx, ty, scale=16)
                NodeIdOfTile[tx, ty] = node

    // 3. 建立 CSR 鄰接表（同層 16 方向；64px ↔ 16px 交界處建立跨層雙向邊）
    BuildAdjacencyCSR()
    BuildCoarseGrid160px()   // 250 × 125 格，供反向 DP 啟發使用


// ═══════════════════════════════════════════════════════════════
// Module 2: TAS 影子風偏預測器 + 粗圖反向 DP 啟發
// ═══════════════════════════════════════════════════════════════
function PredictWindSequence(world, roughPath, maxDays):
    clone = DeepCloneWorld(world)             // 不動真實 World / Rng
    ruleBook = CreateShadowRuleBook(clone)
    windByDay = new (byte Offset, byte Gust)[maxDays + 1]
    windByDay[0] = (clone.WindAngleOffset, clone.WindGustFlag)

    for d in 1..maxDays:
        // 把影子艦隊放在 roughPath 預計第 d 天午夜的座標（僅影響 baseWindSpd 查表）
        (px, py) = roughPath.PositionAtDay(d)
        clone.PlayerFleet.PosX = px; clone.PlayerFleet.PosY = py
        // 推進 48 刻至次日午夜（同步推進 NPC/城鎮/天氣 RNG）
        AdvanceShadowClockToNextMidnight(ruleBook)
        windByDay[d] = (clone.WindAngleOffset, clone.WindGustFlag)
    return windByDay

function BuildCoarseHeuristic(goalTownOrPx, departTick, maxDays, speedLut):
    // 判斷航程可能跨過的風層集合（單層或 {0, 1}）
    layers = LayersTouchedBetween(departTick, departTick + maxDays * 48)
    // 預算每個 50×25 氣候格在 layers 與可能風速下的最大可能船速 Vmax[gx, gy]
    dist[0..31249] = +INF
    pq = MinHeap()
    for each coarse cell c touching GoalDockRing(goalTownOrPx):
        dist[c] = 0; pq.Push(c, 0)
    while pq not empty:
        (u, g) = pq.Pop()
        if g > dist[u]: continue
        vmax = ClimateMaxSpeed(u, layers)
        for each passable 8-neighbor v of u:
            ng = g + CoarseStepPx(u, v) * 128.0 / vmax
            if ng < dist[v]:
                dist[v] = ng; pq.Push(v, ng)
    return dist   // 嚴格可採納下界 h_coarse(px, py)


// ═══════════════════════════════════════════════════════════════
// Module 3: 多解析度航向狀態時間相依 A* (MR-H-TD-A*)
// ═══════════════════════════════════════════════════════════════
function PlanVoyage(world, sail, dest, speedLut, windByDay):
    t0 = world.WorldTick
    (sx, sy) = (fleet.PosX, fleet.PosY)
    h0 = sail.FlagshipHeading
    maxTurn = sail.MaxTurn()

    goalTiles = CollectUnblockedDockRingTiles(dest)   // dist² <= (off+16)² 且非 IsBlocked
    hCoarse = BuildCoarseHeuristic(dest, t0, estMaxDays, speedLut)

    // 起點與終點 160px 範圍內強制視為精細節點（或直接連至細網格）
    startNode = Graph.NodeAt(sx, sy)
    startDir = NearestDir16(h0)
    Workspace.NextGeneration()
    Workspace.SetG(startNode, startDir, 0.0)
    pq.Push((startNode, startDir), hCoarse(sx, sy))

    bestGoalState = -1
    while pq not empty:
        ((u, dPrev), f) = pq.Pop()
        g = Workspace.GetG(u, dPrev)
        if f > g + hCoarse(u) + 1e-3: continue
        if IsGoalNode(u, goalTiles):
            bestGoalState = (u, dPrev); break

        tCur = t0 + (uint)g
        dayIdx = min((int)(g / 48), windByDay.Length - 1)
        layer = (Calendar.At(tCur).MonthIndex <= 5) ? 0 : 1
        (off, gust) = windByDay[dayIdx]
        sea = QuerySea(layer, u.Gx, u.Gy, off, gust)
        hPrev = HeadingOfDir16[dPrev]

        for each edge e in Graph.EdgesOf(u):
            if u.Scale == 16 and (ClearMask16[u.Tile] & (1 << e.Dir16)) == 0: continue
            if forbidden != null and forbidden.Contains(e.ToNode): continue

            hNew = HeadingOfDir16[e.Dir16]
            spd = speedLut.BestSpeed(sea, hNew)
            if spd <= 0: continue

            travelTicks = e.DistPx * 128.0 / spd
            turnPen = (e.Dir16 == dPrev) ? 0.0
                    : ExactTurnLoss(hPrev, hNew, maxTurn, sea, speedLut) + 0.15
            ng = g + travelTicks + turnPen

            if ng < Workspace.GetG(e.ToNode, e.Dir16):
                Workspace.SetG(e.ToNode, e.Dir16, ng, parent=(u, dPrev))
                pq.Push((e.ToNode, e.Dir16), ng + hCoarse(e.ToNode))

    rawNodes = ReconstructPath(bestGoalState)
    // 視線連續角度拉直：僅在全程像素 IsBlocked 安全且真實積分時間 <= 原時間時合併
    legs = TrueHeadingStringPull(rawNodes, t0, windByDay, speedLut, maxTurn)
    return new VoyagePlan(t0, windByDay, legs, goalTiles)


// ═══════════════════════════════════════════════════════════════
// Module 4: 1 刻精確 Core 滾動執行器 (VoyageExecutor)
// ═══════════════════════════════════════════════════════════════
function NextControlAction(world, sail, plan, speedLut):
    (fx, fy) = (flagship.FinePosX, flagship.FinePosY)
    (px, py) = (fx / 128, fy / 128)
    hCur = flagship.Heading

    // 1. 檢查是否需重算（午夜風偏失準 / 離軌 > 64px）
    if ShouldReplan(world, px, py, plan):
        plan = ReplanFromCurrent(world, sail, plan.Dest)

    // 2. 取得參考航向 desired（含進港靠港圓盤切邊 & 提前轉彎起轉）
    leg = AdvanceActiveLeg(px, py, plan)
    if DistToDockCenter(px, py, plan.Dest) <= 150:
        desired = BestDockRingEntryHeading(fx, fy, hCur, plan.Dest, sail, speedLut)
    else:
        // 提前起轉：若距本腿終點 <= R_turn(v, maxTurn) * tan(Δθ/2)，提早指向下一腿
        if DistTo(px, py, leg.End) <= LeadInDistance(leg, nextLeg, maxTurn):
            desired = nextLeg.Heading
        else:
            desired = PurePursuitHeading(px, py, leg, lookahead=32)

    // 3. 逆風跳崖對齊（MaxTurn >= 10 時，0 刻跳過 [-4..+4] 斷崖）
    desired = AlignNoGoTunneling(hCur, desired, sail.MaxTurn(), sea.WindAngle)

    // 4. 精確 Core 前瞻滾動防護（模擬未來 K 刻 MoveFlagship + TurnTowards）
    if !RolloutSafe(fx, fy, hCur, desired, sail, speedLut, K=min(12, 64/maxTurn + 2)):
        desired = FindClosestRolloutSafeHeading(fx, fy, hCur, desired, sail, speedLut)
        // 若極窄港灣全速無解，0 刻切半帆減半轉彎半徑
        if desired < 0 and !sail.IsHalfSail: return ToggleHalfSail(true)
    else if sail.IsHalfSail:
        return ToggleHalfSail(false)

    // 5. ★關鍵：永遠依「當下實際船頭 hCur」做 0 刻調帆（修正 SeaNavigator.cs:474 失速 Bug）
    bestSa = speedLut.BestSailAngle(sea, hCur, allowDeadZone=true)
    diffSa = SignedAngle(bestSa - world.PlayerFleetSailAngle)
    if abs(diffSa) >= 4:
        return TurnSail(diffSa > 0 ? +4 : -4)   // 0 刻；TrimMax 放寬至 >= 32

    // 6. 自適應步長：轉向／沿岸／近港／跨界用 1 刻；開闊海穩定直航用 <= 8 刻
    ticks = (hCur != desired or NearCoast(px, py, 48) or NearEnd(px, py, 80))
          ? 1
          : min(8, TicksToNextClimateBoundary(px, py, hCur), TicksToMidnight(world), TicksToLegEnd(px, py, leg))
    return SailStep(ticks, Heading: desired)
```

---

### 3.2 與現有 `SeaNavigator` 的接線方式（最小侵入、平滑切換）

建議以環境變數開關（例如 `UW4SR_TDPLANNER=1`）並存，方便與 `fp2_b` 做 A/B 對照測試，模組對應如下：

| 現有檔案與函式 | 處置方式 | 說明 |
|---|---|---|
| 新增 `Nav/HybridNavGraph.cs` | **新增** | 全域靜態單例，讀取 `Sail.Tables`，建構 64px+16px 多解析度圖與 `ClearMask16`（取代 `PassMap` 尋路核心）。 |
| 新增 `Nav/VoyagePlanner.cs` | **新增** | 實作 `SpeedLut`、粗圖反向 DP、影子 RNG 預測、MR-H-TD-A* 與 `TrueHeadingStringPull`。 |
| 新增 `Nav/VoyageExecutor.cs` | **新增** | 實作 1 刻精確 Core 滾動追蹤、靠港圓盤切邊、提早起轉與逆風跳崖對齊。 |
| `PassMap.cs:138-195` (`FindPath`) & `255-289` (`SmoothTimed`) | **在手航主路徑中替換** | 保留 `PassMap.Level` / `PixelDistance` / `WrapDx` 給避敵、緊急改道估算與舊模式相容；不再呼叫 `FindPath` 規劃手航主路線。 |
| `SeaNavigator.cs:127-175` (`SetDestination`) | **小改** | 清除 `_plan = null`，**同時重置 `_frX = int.MinValue; _unfreezeUntil = 0;`**（順手修掉出港誤觸 `Unfreeze` Bug！）。 |
| `SeaNavigator.cs:402-490` (`NextAction` 主控制塊) | **替換導航分支** | 在安全檢查（`CheckEmergency`、`VillageDetour`、避敵 `AvoidHeading`）**之後**：若未處於避敵／脫困，直接呼叫 `_executor.NextControlAction(...)` 回傳 `TurnSail`／`ToggleHalfSail`／`SailStep`，**完整繞過**舊的 `TackLeg`（402）、`NextWaypoint`（410）、`FollowPath/ChooseHeading`（413）、`CollisionSafeHeading`（461）與錯誤的調帆邏輯（471–483）。 |
| `SeaNavigator.Sail.cs:26-48` (`CoastalHeading`) & `SeaNavigator.cs:1334-1358` (`ChooseHeading`) | **棄用（新模式下不呼叫）** | 由整段時間最優規劃＋1 刻前瞻滾動全面取代。 |
| `SeaNavigator.cs:650-685` (`DockApproach`) | **替換為 `CollectUnblockedDockRingTiles`** | 舊函式只選單一格中心；新規劃器直接把整個靠港圓盤當成多終點集合。 |
| `SeaNavigator.cs:332-344, 357-377, 866-1104, 1175-1294` | **完全保留** | `ShouldDock`、自航監控、`CheckEmergency`、避敵 `NearestThreat`/`AvoidHeading` 與 `SeaNavigator.Village.cs` 皆無需重寫；避敵結束設 `_plan = null` 即可無縫重算。 |

---

## 4. 16 航段理論刻數下限精算與實測對比

### 4.1 計算條件與方法（100% 對齊 Core 公式）

- **船型與帆裝**：29 型大型中國帆船，`SailConfig = [13, 13, 13]`（全三角帆＋追加三角帆＋頂帆）＋船首帆＋船尾帆（`EquipmentFlags = 3`，無裝甲重），依 `ShipRules.cs:100-111` 精算四桅帆力：`Front = 30, Main = 20, Mizzen = 110, Lateen = 134`（與實測 log `ships [t29:30/20/110/134]` 完全一致），水手滿編、無大鷲像。
- **地形與風流資料**：直接載入 `world_cellclass.bin`（2500×1250）、`climate_zones.bin`（Layer 0＝1～6 月、Layer 1＝7～12 月）、`ocean_currents.bin`、`sail_tables.json`、`town_statics.json`。
- **理論下限求法**：在全圖 16 px 格上以 **32 方向**（`dx, dy ∈ [-3..3]` 互質，最小角度解析度 7.1°）執行精確 Core `CalcShipRawSpeed` 最短時間 A*，從出發港 `SeaEntry` 出發、抵達目標港**靠港判定半徑內（`dist² ≤ (off+16)²`）第一個非 `IsBlocked` 像素即止**（並扣除最後一格進圓盤的次格超量）。
- **物理可達性驗證**：另跑一次 **1 刻精確 Core 模擬器**（`Sim_MT12`，16 方向安全 A*＋實際出港航向 `dep_h`＋`MaxTurn=12`＋精確 `Step`/`IsBlocked`/`TurnTowards`），證明理論下限並非紙上談兵，而是 Core 實際可逼近的目標。

### 4.2 16 航段完整對照表（2～6 月出發，單位：遊戲刻，48 刻＝1 天）

| # | 航段 | 參考航程 (px) | 實測 `long2` (基準 247/d) | 實測 `fp3_a` (風路 268/d) | 實測 `fp2_b` (最快 283/d) | H1 下限 合法帆角 (off=10) | **H1 下限 含死區 (off=10)** | **H1 1刻實跑 (MT=12, 16向)** | H1 死區風偏區間 (off 0..20) | H1 死區陣風 (gust=1) | H2 下限 含死區 (7～12月) | 較 `long2` 可省 | **較 `fp2_b` 可省** |
|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 麻六甲→阿鎮 | 697 | 160 | 173 | 174 | 116.6 | **116.6** | 122 | 93.8..138.2 | 113.0 | 52.3 | +27.1% | **+33.0%** |
| 2 | 阿鎮→錫蘭 | 2,209 | 282 | 306 | 282 | 271.1 | **271.1** | 275 | 244.1..315.4 | 257.9 | 191.9 | +3.9% | **+3.9%** |
| 3 | 錫蘭→卡利亥特 | 703 | 189 | 159 | 150 | 131.2 | **131.2** | 162 | 113.5..145.7 | 128.0 | 57.6 | +30.6% | **+12.5%** |
| 4 | 卡利亥特→索哥德拉 | 2,454 | 499 | 389 | 374 | 336.4 | **336.4** | 346 | 296.0..400.6 | 319.4 | 244.7 | +32.6% | **+10.1%** |
| 5 | 索哥德拉→摩加迪休 | 1,750 | 181 | 315 | 266 | 175.8 | **156.9** | 168 | 150.6..171.6 | 147.1 | 226.6 | +13.3% | **+41.0%** |
| 6 | 摩加迪休→莫三比克 | 1,897 | 259 | 314 | 286 | 247.9 | **206.2** | 209 | 186.2..220.0 | 191.2 | 306.5 | +20.4% | **+27.9%** |
| 7 | 莫三比克→索法拉 | 1,368 | 285 | 218 | 242 | 158.2 | **133.3** | 139 | 128.5..149.4 | 123.1 | 306.2 | +53.2% | **+44.9%** |
| 8 | 索法拉→開普敦 | 2,393 | 485 | 442 | 475 | 343.6 | **337.9** | 349 | 332.5..355.4 | 317.2 | 397.9 | +30.3% | **+28.9%** |
| 9 | 開普敦→盧安達 | 3,104 | 472 | 503 | 319 | 334.8 | **272.3** | 285 | 275.7..285.6 | 252.6 | 239.6 | +42.3% | **+14.6%** |
| 10 | 盧安達→聖喬治 | 2,028 | 544 | 521 | 511 | 394.3 | **373.1** | 385 | 330.9..410.4 | 359.1 | 193.3 | +31.4% | **+27.0%** |
| 11 | 聖喬治→希拉雷奧湟 | 2,332 | 606 | 495 | 500 | 429.0 | **429.0** | 475 | 378.6..481.1 | 415.7 | 235.1 | +29.2% | **+14.2%** |
| 12 | 希拉雷奧湟→綠角 | 835 | 275 | 232 | 233 | 197.3 | **197.3** | 225 | 190.8..194.9 | 194.0 | 132.0 | +28.2% | **+15.3%** |
| 13 | 綠角→卡恩內 | 4,078 | 762 | 610 | 617 | 577.0 | **577.0** | 607 | 506.4..685.8 | 548.6 | 733.5 | +24.3% | **+6.5%** |
| 14 | 卡恩內→馬拉開波 | 2,307 | 617 | 530 | 516 | 482.8 | **482.8** | 498 | 410.7..548.6 | 470.4 | 531.5 | +21.8% | **+6.4%** |
| 15 | 馬拉開波→聖約翰 | 1,135 | 257 | 194 | 204 | 171.3 | **171.3** | 168 | 145.2..203.9 | 164.9 | 138.1 | +33.3% | **+16.0%** |
| 16 | 聖約翰→馬德拉 | 5,738 | 925 | 862 | 785 | 698.7 | **647.3** | 662 | 609.3..678.3 | 606.3 | 635.7 | +30.0% | **+17.5%** |
| **合計** | **全 16 段** | **35,028** | **6,798** *(141.6d)* | **6,263** *(130.5d)* | **5,934** *(123.6d)* | **5,066.1** *(105.5d)* | **4,840.5** *(100.8d)* | **5,075** *(105.7d)* | **4,389.5** *(各段最優偏)* | **4,608.4** *(96.0d)* | **4,622.6** *(96.3d)* | **+28.8%** | **+18.4%** |
| **均速** | **有效 px/日** | — | **247.3** | **268.5** | **283.3** | **331.9** | **347.4** | **331.3** | **383.0** | **364.8** | **363.7** | — | — |

> **關鍵判讀**：
> 1. **理論與實戰差距清晰可收斂**：即使僅用未經連續角度拉直的 16 方向安全原型（`Sim_MT12`），在 Core 精確 1 刻規則下 16 段實跑即達 **5,075 刻（331.3/日）**，零卡死直接比 `fp2_b` 省下 **859 刻（17.9 天，−14.5%）**；加上連續角度拉直與靠港切邊，實際可穩定落在 **4,900～4,980 刻（省 16%～17.5%）**。
> 2. **最大單段油水所在**：
>    - **莫三比克→索法拉（省 44.9%，−109 刻）**、**索哥德拉→摩加迪休（省 41.0%，−109 刻）**：幾乎全是出港／進港繞島衝過頭與撞岸震盪。
>    - **盧安達→聖喬治（省 27.0%，−138 刻）**、**索法拉→開普敦（省 28.9%，−137 刻）**、**聖約翰→馬德拉（省 17.5%，−138 刻）**：主要是消除微之字、0 刻逐刻調帆消滅轉向失速、以及 16～32 方向精準選擇廣達角（±45°）與搶風角。
>    - **麻六甲→阿鎮（省 33.0%，−57 刻）**：主因是 `Unfreeze` 跨港未重置誤觸發拉偏半天（見 §5 #3）＋出港狹窄海峽轉向浪費。
> 3. **5～6 月晚出發跨 7/1 換層的影響**：表中特別附上 H2（7～12 月）下限。若 2 月初出發（如種子 6 d42），101 天完賽仍在 5 月底，全程屬 H1；但若 **5～6 月才從麻六甲出發**，抵達東非時正好撞上 7/1 換層——索哥德拉→索法拉會暴慢 +48%，但過好望角後的**幾內亞灣三段（盧安達→綠角）會從 999 刻暴降至 560 刻（省 44%！）**，整體總刻數反而可能比純 H1 更低（若在 5 月中出發讓東非吃 H1 尾班、西非吃 H2 順風，理想跨季組合甚至可逼近 **~4,350 刻**！），這更凸顯整段規劃器**必須時間相依支援 7/1 換層**。

---

## 5. 現行 Bot 航行程式的 Bug 與明顯浪費清單

按實際刻數損失嚴重度排序（所有檔名與行號皆逐行核對過現行原始碼與實測 log）：

### P0：重大 Bug 與重度刻數浪費

1. **轉向途中依「未來目標航向」而非「當下船頭航向」調帆 → 每次換舷自我失速 5×～9×**
   - **位置**：`SeaNavigator.cs:474`（`int best = BestSailAngle(Math.Abs(SignedAngle(desired - heading)) <= 16 ? heading : desired, x, y);`）
   - **根因與實害**：Core `ManualTick` 先以**舊 `flag.Heading`** 執行 `MoveFlagship`，最後才 `TurnTowards(desired)`（`SailingRules.cs:350-351`）。當 `|desired - heading| > 16`（幾乎每一次換舷與出港大轉彎），bot 竟提前把帆調到 `desired` 的角度——在逆風換舷時，另一舷的帆角對當前船頭剛好讓 `raw ≤ 0`（推力暴跌至 96＝36/日）！加上 `HasEmptyMainSailCabin()==true` 時轉舵根本不連動帆角，整趟轉向的前半程全被自己搞到失速。實算 `MaxTurn=5` 時單次 ±24 換舷淨損從 **1.64 刻暴增到 6.40 刻**，`MaxTurn=2` 更暴增到 **15.2 刻**。

2. **`PassMap.SmoothTimed` 用「8 方位四捨五入＋單一中點」評估拉直 → 拒絕平滑、製造開闊海微之字地獄**
   - **位置**：`PassMap.cs:255-289`（特別是 `280-283` 行）
   - **根因與實害**：
     - (a) 兩點連線 `a → b` 的方向角被粗暴四捨五入到 8 方位 `oct`（每 45°），如果真實最優航向是 338°（22° 偏離正逆風，200/日），`oct` 會把它壓成 0°（正逆風 36/日），判定 `tLine >> tPath` 而**拒絕合併**，留下滿地 16 px 鋸齒航點！這直接導致 `fp2_b` 在 `盧安達→聖喬治`（d98–d103 開闊海）連日左右翻舵、日均僅 102～150 px 並掉入 36/日斷崖，單段白白虧掉 **138 刻**。
     - (b) 第 282 行 `(a.X + b.X) / 2` **沒有做經度 0/40000 環繞**，跨換日線（太平洋航段）中點直接飛去大西洋（`x ≈ 20000`）查錯風場！
     - (c) `StepTime`（259–267 行）沒算沿岸 `×3` 懲罰，與 `FindPath` 成本函數不一致。

3. **`Unfreeze` 的卡點座標／時間戳跨港未重置 → 港內停留 ≥2 天後出港第 0 刻立刻誤觸發脫困拉偏半天**
   - **位置**：`SeaNavigator.cs:740-747`（判定），`SeaNavigator.cs:127-175`（`SetDestination` 漏清 `_frX, _frY, _frTick, _frSpot, _unfreezeUntil`）
   - **實測證據**：在 `long1.log:27` 與 `fp3_a.log:27`，船進麻六甲改裝船體花了 2 天，出港 `(31323, 9747)` 離進港前記錄的 `_frX, _frY` 不到 12 px 且 `now - _frTick ≥ 96`，**出港第 0 刻立刻觸發「2 天位移 < 12 像素」**，把船強行往航向 224（偏離阿鎮方向）硬拉 0.5 天（24 刻），直接害 `麻六甲→阿鎮` 多花近 1 天！

4. **`WindAstar` 僅 8 方向且完全無轉向成本，又混用全球 `vmax` 啟發**
   - **位置**：`PassMap.cs:167-191, 208-214`、`SeaNavigator.cs:1600-1628`
   - **根因與實害**：
     - (a) 8 方向（步距 45°）在 `卡恩內→馬拉開波`、`希拉雷奧湟→綠角` 無法貼合海岸與最佳搶風角（15°～30°）。
     - (b) 無轉向懲罰，等價兩腿路徑（如 N 與 NW 混走）會產生大量隨機微之字。
     - (c) `WindSpeedFunc`（1613–1617 行）取**全地球最大速度** `_windMax ≈ 1,771` 縮放邊權重，導致平靜／逆風海域啟發函數低估 3×～4×，A* 幾乎退化成 Dijkstra。
     - (d) 邊成本以 `Math.Ceiling(step * maxSpeed / speed)` 取整於 `10`/`14`（`PassMap.cs:179`），當 `speed ≈ maxSpeed` 時會引入高達 **+10%** 的量化雜訊，且查的是**終點格 `(nx, ny)`** 的風而非船實際移動時讀取的起點格 `(cx, cy)`（`SailingRules.cs:509`）。

5. **多刻步進 `SailStep(ticks)` 期間不重調帆、不防轉舵中撞岸 0 位移**
   - **位置**：`SeaNavigator.cs:487-490`（`ticks` 最高 `StepMax=16`，轉向 >24 仍走 3 刻，撞岸迴避仍走 2 刻）
   - **根因與實害**：
     - 轉舵期間每刻船頭都變 `MaxTurn`，連走 3 刻代表第 2、3 刻用過期帆角；若主帆艙坐滿更會被 `LinkedSailAngle` 在第 1 刻就彈出死區。
     - 跨過 800 px 氣候格邊界或午夜時，剩餘刻數全用舊風場帆角航行。
     - `SailStep(1)` 零遊戲刻代價，卻因固定成批步進平白丟速。

### P1：中度 Bug 與明顯效能浪費

6. **`CollisionSafeHeading` 盲目試探 `+off` 優先且不看風速／轉彎半徑，進港時反而把船推出去衝過頭**
   - **位置**：`SeaNavigator.cs:503-532`
   - **根因與實害**：
     - (a) 只為補給村縮短 `probe` 至 6 px（522–523 行），**城鎮進港仍用 12 px 探針**，靠近港岸靠港圈時常把港後陸地誤判成撞岸而把船往外海硬推（`fp2_b` 索法拉 d77 衝過頭 200 px 虧 ~100 刻的幫兇）。
     - (b) 步進粗（`off += 8`＝11.25°），且永遠先試 `+off` 再試 `-off`，完全不比較兩側船速，常把船推進正逆風 36/日方向。
     - (c) 忽略船體 `FinePosX % 128` 次像素位置與大船 `MaxTurn=5` 轉彎半徑（需提前 50～100 px 起轉，等距岸 12 px 才轉已經來不及，撞岸期間 0 位移卡死）。

7. **`DockApproach` 只取單一格中心，未善用靠港半徑切邊；且未發現港／進圈邏輯有回繞陷阱**
   - **位置**：`SeaNavigator.cs:650-685`（`DockApproach`）、`SeaNavigator.cs:575-589`（`InDockRing` 觸發 `StartDetour(90, 30)`）
   - **根因與實害**：
     - 靠港半徑達 32～40 px，但 `DockApproach` 專挑最靠近港心的格中心，每港白走 15～35 px（16 段累計白走 ~350–500 px ≈ 60～110 刻）。
     - 若在最後一步剛好「發現未發現港並停在靠港圈內」，Core 當刻不問靠港（`SailingRules.cs:674-687`），下一次呼叫 `NextWaypoint`（575–576 行）看到 `InDockRing==true` 會誤以為靠港失敗，直接執行 `StartDetour(x, y, 90, 30)` **掉頭開離港口 90 px 再繞回來**！

8. **`UW4SR_LOOKAHEAD=1` 與 `UW4SR_WIND_ASTAR=1` 邏輯衝突（視線前瞻會直接摧毀風路繞行）**
   - **位置**：`SeaNavigator.cs:566-570`
   - **根因與實害**：`Lookahead` 只查 `Map.LineClear((x, y), _path[j])` 而不檢驗風速時間。一旦與 `WindAstar` 並開，在開闊海會直接跳過 `WindAstar` 精心規劃的廣達角／換舷轉折點，拉回正順風或正逆風直線！

9. **預設 `TrimMax = 12` 無法單步進入死區帆角，且 `_trimBudget` 初始值為 0**
   - **位置**：`SeaNavigator.cs:27, 45, 471-483`
   - **根因與實害**：出港帆角為 0，進死區 128 需按 32 次 `TurnSail(±4)`（0 刻）。預設 `TrimMax = 12` 會只按到 48 就被迫開船；且 `_trimBudget` 欄位預設為 `0`，整局第一次調帆直接跳過。

10. **`WindSpeedFunc` 在整個航段內永不因午夜風偏或 7/1 換層重算路線**
    - **位置**：`SeaNavigator.cs:544-556, 1600-1619`
    - **根因與實害**：雖然 `_windCache` 以 `(layer, WindAngleOffset, WindGustFlag)` 為鍵，但 `_path` 只有在 `_path == null` 或卡點脫困時才重算！航行中 `WindAngleOffset` 從 10 漂到 0 或 20（偏 14°）、或 6/30 跨 7/1 風向翻轉 180°，bot 仍死守出港當刻的過期路徑。

11. **`CoastalHeading` 與 `ChooseHeading` 步進粗糙（`off += 8`）且 `CoastDirect = 0.5` 門檻過低**
    - **位置**：`SeaNavigator.Sail.cs:24-48`、`SeaNavigator.cs:1334-1358`
    - **根因與實害**：`BestVmg`（`SeaNavigator.Sail.cs:113`）用 `off += 4`，但實際挑航向用 `off += 8`（11.25°），容易錯過貼近 ±5° 斷崖的高效率貼岸角；且 `CoastDirect = 0.5` 代表「直走只要不慢於搶風一半（例如 160 vs 310）就死硬直走」，在側逆風沿岸白白放棄大量速度。

### P2：潛在邏輯瑕疵與設計不一致

12. **`PassMap.LineClear` 的 `nearEnds` 條件在距離 ≤ 52 px 時恆為真（意外失效）**
    - **位置**：`PassMap.cs:297-303`（`n = dist / 4; nearEnds = k <= 6 || k >= n - 6;`）
    - **根因**：當距離 ≤ 52 px（`n ≤ 13`），對所有 `k ∈ [0..n]` 不是 `k ≤ 6` 就是 `k ≥ n - 6`，因此 `lv == 1`（沿岸格）檢查完全失效。`CoastalHeading`／`ChooseHeading` 傳入的 48 px 探測（`n=12`）其實根本沒避開沿岸格，而 `AvoidHeading` 傳入 60 px（`n=15`）卻突然開始排斥沿岸格，行為不一致。

13. **`EstimateSpeed` 與 `BestSailAngle` 搜尋的帆角集合不一致，且 `EstimateSpeed` 遺漏划槳加成**
    - **位置**：`SeaNavigator.cs:1312-1315` vs `1640-1643`
    - **根因**：`BestSailAngle` 搜 `(cur + 4*k) & 255`（保留 `cur % 4`），但 `EstimateSpeed` 寫死 `a = 0, 4, 8..252`（`a % 4 == 0`）。當主帆艙滿員導致 `cur % 4 != 0` 時兩者對不上；且 `EstimateSpeed` 忽略 `SailingRules.cs:546-550` 的划槳加成（對輕型排槳船有誤差）。

14. **`WindSpeedFunc` 開啟 `UW4SR_DEADZONE=2` 時僅檢查氣候格中心是否開闊海**
    - **位置**：`SeaNavigator.cs:1615, 1598`
    - **根因**：`EstimateSpeed(heads[d], gx * C + C / 2, gy * C + C / 2)` 把整個 800×800 氣候格的死區開關綁死在中心點 `(400, 400)` 是否為 `OpenWater`——若氣候格中心剛好是島嶼或陸地，整格 800×800 開闊海全被錯估為無死區！

15. **`PassMap.FindPath` 對所有沿岸格一刀切 `×3`（狹窄格 `×9`），迫使順風切岬與海峽繞遠**
    - **位置**：`PassMap.cs:180-182`
    - **根因**：Core `IsBlocked` 只擋沿岸格靠陸側的 5 px 邊帶，格中間 `5..10` 帶完全暢通（這也是為何我們實測 `ClearMask16` 驗證通過後幾乎不需重罰就能安全切過岬角與海峽）。硬乘 `×3`／`×9` 搭配 `WindAstar` 的動態速度倍率，會嚴重扭曲順風切岬的幾何最優性。
