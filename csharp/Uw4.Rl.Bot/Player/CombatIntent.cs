namespace Uw4.Bot.Player;

/// <summary>
/// Phase 3.8 主動作戰意圖（主線 → 海上／海戰／是否題共用）：主線決定「攻某港（SiegePort）」或「獵某支艦隊（HuntEnemyFleet）」後，
/// 由 QuestPlayer 在海上送 <c>SelectBattleTarget("town"/"npc_fleet", id)</c>；這裡記下目標，讓
/// ① 是否題（副官問攻城 2028..2035、對中立艦隊宣戰 1730..1744）只對「自己選的目標」答是；
/// ② 海戰控制器知道這場是主動開的（攻港繞射、優勢時用較低的迎戰門檻）；
/// ③ 戰後由主線依結果（開城／勝／撤）結算統計。七位主角共用，不含任何劇本知識。
/// </summary>
public sealed class CombatIntent
{
    /// <summary>正在攻打的港（98＝沒有）。</summary>
    public int SiegeTown { get; private set; } = 98;

    /// <summary>正在獵殺的電腦艦隊（-1＝沒有）。</summary>
    public int HuntFleet { get; private set; } = -1;

    /// <summary>獵殺時允許對中立勢力宣戰（海上選敵＝外交改 2）。</summary>
    public bool AllowDeclareWar { get; private set; }

    public string Why { get; private set; } = "";

    /// <summary>每場海戰結束遞增（主線用來判斷「送出開戰後那一場打完了沒」）。</summary>
    public int BattleSerial { get; private set; }

    /// <summary>最近一場海戰的結果音效階段字串（勝利類／撤退／其他）。</summary>
    public string LastOutcome { get; private set; } = "";

    public bool LastWon { get; private set; }

    public bool Active => SiegeTown != 98 || HuntFleet >= 0;

    public void BeginSiege(int town, string why)
    {
        SiegeTown = town;
        HuntFleet = -1;
        AllowDeclareWar = false;
        Why = why;
    }

    public void BeginHunt(int fleet, bool declare, string why)
    {
        SiegeTown = 98;
        HuntFleet = fleet;
        AllowDeclareWar = declare;
        Why = why;
    }

    public void Clear()
    {
        SiegeTown = 98;
        HuntFleet = -1;
        AllowDeclareWar = false;
        Why = "";
    }

    /// <summary>BasePlayer 偵測到一場海戰結束時呼叫。</summary>
    public void OnBattleEnd(bool won, string outcome)
    {
        BattleSerial++;
        LastWon = won;
        LastOutcome = outcome;
    }

    // ── 統計（報告用） ──
    public int SiegeStarts { get; set; }
    public int SiegeWins { get; set; }
    public int SiegeFails { get; set; }
    public int HuntStarts { get; set; }
    public int HuntWins { get; set; }
    public int HuntFails { get; set; }
    public int SeaDeclarations { get; set; }
    public List<string> Log { get; } = new();

    public void Note(string line)
    {
        if (Log.Count < 300) Log.Add(line);
    }
}
