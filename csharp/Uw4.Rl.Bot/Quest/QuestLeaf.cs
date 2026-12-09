using Uw4.Bot.Graph;

namespace Uw4.Bot.Quest;

/// <summary>L2 雷達追到底的「可執行的未滿足需求」種類（L3 把它們變成具體的航行／港內動作）。</summary>
public enum LeafKind
{
    /// <summary>事件已就緒：到某港（某設施）／補給村／出港就會觸發。</summary>
    TriggerEvent,

    /// <summary>寶物情報位元已設：航行到座標並執行海上探索（SeaSearch）。</summary>
    SeaSearch,

    /// <summary>到某港同業公會買某寶物。</summary>
    BuyGuildItem,

    /// <summary>到某港遺跡／教堂／城門招牌做首次發現。</summary>
    ExploreRuin,

    /// <summary>保護港設施沒開：投資商業與武裝到門檻表的下一段，等月結換算後開設施。</summary>
    DevelopProtectedPort,

    /// <summary>某勢力要滅亡：把它在各港的佔有率投資擠到 0（P0-1），或海戰全滅首領艦隊。</summary>
    DestroyForce,

    /// <summary>某港佔有率／大海域勢力值不夠：簽約＋投資。</summary>
    GainShare,

    /// <summary>錢不夠（某條件要國庫多少、或公會寶物太貴）：跑商存錢。</summary>
    EarnGold,

    /// <summary>日期還沒到（或 Core 觸發檢查不過、只差數值條件）：先做別的。</summary>
    Wait,

    /// <summary>酒館女侍說服標記：到她的酒館「喝一杯」並答應再喝（0→1），帶著她的心願禮物再喝送禮（1→2）。</summary>
    Barmaid,

    /// <summary>遭遇某指揮官／勢力的艦隊（觸發種類 1..3）。</summary>
    ChaseFleet,

    /// <summary>Phase 3.6：腳本分支要「玩家艦隊貨艙裝著某商品 ≥ N 格」（條件類別 8 種類 0）：到產該商品的港買進並留著不賣。</summary>
    BuyCommodity,

    /// <summary>Phase 3.6：某勢力要臣服玩家（宗主＝玩家）：同業公會寄「威壓」文書（original_vassalage_oracle.md §5）。</summary>
    Subjugate,

    /// <summary>雷達判斷不了的需求（只記錄，不行動）。</summary>
    Unknown,
}

/// <summary>
/// 一個葉子子目標。Key 用來做冷卻黑名單（同一個葉子去了沒用就冷卻一陣子）；For＝它是為了哪個事件（診斷用）。
/// </summary>
public sealed record QuestLeaf(LeafKind Kind, string Text)
{
    public int? Town { get; init; }
    public int? Facility { get; init; }
    public int? X { get; init; }
    public int? Y { get; init; }
    public int? ItemId { get; init; }
    public int? ForceId { get; init; }
    public int? Village { get; init; }

    /// <summary>BuyCommodity：商品編號與要的貨艙格數。</summary>
    public int? Commodity { get; init; }
    public int Slots { get; init; }
    public int? Commander { get; init; }
    public long Gold { get; init; }
    public int? Region { get; init; }
    public int TargetEco { get; init; }

    /// <summary>GainShare（大海域）：要達到的勢力值（「第一名」條件時為 0，另看 FirstPlace）。</summary>
    public int TargetInfluence { get; init; }

    /// <summary>GainShare（大海域）：條件是「該海域勢力值第一名」。</summary>
    public bool FirstPlace { get; init; }
    public int TargetMil { get; init; }

    /// <summary>Barmaid：要達到的說服標記；Person：女侍人物編號。</summary>
    public int Mark { get; init; }
    public bool GiftRumor { get; init; }
    public int? Person { get; init; }

    /// <summary>事件記錄序號（TriggerEvent 才有）。</summary>
    public int? Seq { get; init; }

    /// <summary>觸發掃描種類（TriggerEvent：0..8）。</summary>
    public int Group { get; init; } = -1;

    /// <summary>候選港（TriggerEvent 有多個候選港時；挑最近的）。</summary>
    public IReadOnlyList<int>? Towns { get; init; }

    public EventNode? For { get; init; }

    /// <summary>Phase 4.1：甲板裝備用的公會購買（外交官說明力／主計長會計）——不屬於任何海域的主線樹，給固定的中等優先。</summary>
    public bool Gear { get; init; }

    /// <summary>Phase 4.2e：主動啟用／開設施保護港（P0-2 實戰）的雷達前置葉子（由事件圖推導，不寫死劇本）。</summary>
    public bool ProtectedBootstrap { get; init; }

    /// <summary>Phase 4.3：從事件圖自動推導的免費同伴加入葉子（補齊地方艦隊提督統率力 ≥ 150 人力，七主角通用）。</summary>
    public bool Recruit { get; init; }

    /// <summary>距結局的層數（越大越前面）。</summary>
    public int Depth { get; init; }

    /// <summary>Phase 4.2b：即時雷達追查霸者之證時標記的所屬大海域（0..6），涵蓋遺跡守門事件、女侍與商品等靜態閉包外的動態依賴。</summary>
    public HashSet<int> ProofRegions { get; } = new();

    // Phase 3.6：大海域勢力值葉子要把「目標值／第一名」放進鍵——第一版同海域只留第一個（E297「北海 ≥700」把 E52「北海第一名」去重吃掉，
    // ≥700 達成後沒人再追第一名，拉斐爾拿不到北海的霸者之證）。
    public string Key => $"{Kind}|{Seq}|{Town}|{Facility}|{ItemId}|{ForceId}|{Village}|{Commander}|{X},{Y}|{Person}|{Region}|{Commodity}|{TargetInfluence}|{FirstPlace}|{GiftRumor}";

    public override string ToString() => Text;
}

/// <summary>一個待解事件的即時狀態（診斷用）。</summary>
public sealed record PendingEvent(EventNode Node, bool Ready, IReadOnlyList<string> Unmet, int Depth, string Place);
