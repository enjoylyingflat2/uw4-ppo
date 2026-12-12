using Uw4.Core.Events;
using Uw4.Core.Flow;
using Uw4.Core.Persistence;
using Uw4.Core.Text;
using Uw4.Data;

namespace Uw4.Bot.Graph;

/// <summary>
/// 靜態分析共用的遊戲資料：Core 的事件庫（EventLibrary.Load）、文字（GameTexts.Load）、
/// 七位主角的開局世界（和遊戲／測試／Playtest 一樣讀 saves/newgame_N.json，經 Core 的 WorldStore.Load）。
/// 名稱查詢都在這裡，報告與圖不各自讀檔。
/// </summary>
public sealed class GameKnowledge
{
    private readonly Dictionary<int, World> _newGames = new();

    public GameKnowledge(string dataDir, string savesDir)
    {
        DataDir = dataDir;
        SavesDir = savesDir;
        Library = EventLibrary.Load(dataDir);
        Texts = GameTexts.Load(dataDir);
    }

    public string DataDir { get; }
    public string SavesDir { get; }
    public EventLibrary Library { get; }
    public GameTexts Texts { get; }

    /// <summary>主角 hero 的開局世界（遊戲開新局用的同一份檔）。</summary>
    public World NewGame(int hero)
    {
        lock (_newGames)
        {
            if (!_newGames.TryGetValue(hero, out World? w)) _newGames[hero] = w = WorldStore.Load(Path.Combine(SavesDir, $"newgame_{hero}.json"));
            return w;
        }
    }

    public HeroEventData Hero(int hero) => Library.ForHero(hero) ?? throw new InvalidOperationException($"沒有劇本 {hero} 的事件資料");

    public static string HeroName(int hero) => hero is >= 0 and < 7 ? TitleData.Heroes[hero].FullName : $"主角{hero}";

    public string TownName(int town)
    {
        World w = NewGame(0);
        return town >= 0 && town < w.TownStatics.Length ? $"{w.TownStatics[town].Name}({town})" : $"城鎮{town}";
    }

    public string ItemName(int id) => $"{(Texts.ItemName(id) is { Length: > 0 } n ? n : "寶物")}#{id}";

    public string PersonName(int id) => $"{Texts.FindPerson(id)?.FullName ?? "人物"}#{id}";

    public string ForceName(int id)
    {
        if (id == 26) return "無勢力(26)";
        string n = Texts.ForceName(id);
        return $"{(n.Length > 0 ? n : "勢力")}#{id}";
    }

    public static string FacilityName(int bit) => $"{GameSession.FacilityName(bit)}[{bit}]";

    /// <summary>寶物類別（items.json category_id；查開局世界）。</summary>
    public int ItemCategory(int id) => id >= 0 && id < NewGame(0).Items.Length ? NewGame(0).Items[id].CategoryId : -1;

    /// <summary>主角 hero 的玩家勢力（開局世界的 PlayerForceId）。</summary>
    public int PlayerForce(int hero) => NewGame(hero).PlayerForceId;
}
