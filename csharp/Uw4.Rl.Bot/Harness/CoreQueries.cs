using Uw4.Core;
using Uw4.Core.Dialogue;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Core.Text;
using Uw4.Data;

namespace Uw4.Bot.Harness;

/// <summary>
/// 影子規則簿：在「同一個 World 物件」上另建一份 RuleBook，只拿來做唯讀查詢（物價、風、陸地、船的必要水手……）。
/// 為什麼不用 GameSession 的 Rules：那是 internal，Bot 不在 InternalsVisibleTo 名單（任務規定不得改 Core）。
/// 為什麼安全：這裡只呼叫純函式（PriceRules、SailingRules.ConditionsAt／IsPassable、ShipRules…），
/// 不呼叫任何會擲骰、改世界或問玩家的方法；Prompt 是一律丟例外的假實作，萬一誤呼叫會立刻當掉而不是默默改世界。
/// </summary>
public sealed class CoreQueries
{
    private readonly GameTexts _texts;
    private World? _world;
    private RuleBook? _rules;

    public CoreQueries(GameTexts texts)
    {
        _texts = texts;
    }

    /// <summary>取得對應目前世界的規則簿（世界物件換了就重建；讀檔用 CopyInto 時物件不變，照樣可用）。</summary>
    public RuleBook For(World world)
    {
        if (!ReferenceEquals(world, _world) || _rules == null)
        {
            _world = world;
            _rules = new RuleBook(new RuleContext(world, _texts, new ThrowingPrompt(), GameOptions.Original));
        }
        return _rules;
    }

    /// <summary>不該被呼叫的 Prompt：影子規則簿只做查詢，任何詢問都代表誤用。</summary>
    private sealed class ThrowingPrompt : IPlayerPrompt
    {
        private static Exception Misuse() => new InvalidOperationException("CoreQueries 影子規則簿只能做唯讀查詢，不能詢問玩家");

        public Task<bool> AskYesNo(SpeakerInfo speaker, int? msgId, string text, bool defaultYes) => throw Misuse();
        public Task<bool> WaitDialog() => throw Misuse();
        public Task<int> AskSupplyRatio(int waterRatio) => throw Misuse();
        public Task<int?> AskAutoSailTarget(IReadOnlyList<int> knownTownIds) => throw Misuse();
        public Task<int> AskSaveSlot(SaveSlotMode mode, IReadOnlyList<SaveSlotChoice> slots) => throw Misuse();
        public Task<int> AskMenu(SpeakerInfo speaker, int? msgId, IReadOnlyList<MenuChoice> options) => throw Misuse();
        public Task<int> AskAmount(SpeakerInfo speaker, int? msgId, int minAmount, int maxAmount, int step) => throw Misuse();
        public Task<int?> AskTargetPort(SpeakerInfo speaker, int? msgId, IReadOnlyList<int> knownTownIds) => throw Misuse();
        public Task<int> AskShip(ShipSelectKind kind, IReadOnlyList<ShipChoice> choices) => throw Misuse();
        public Task<string?> AskText(string initialText) => throw Misuse();
        public Task<RemodelPlan?> AskRemodel(RemodelSession session) => throw Misuse();
        public Task<int> AskItem(IReadOnlyList<int> itemIds, bool withInfo) => throw Misuse();
        public Task<IReadOnlyList<int>> AskCrewAlloc(IReadOnlyList<int> shipIds, IReadOnlyList<int> sailorCounts, IReadOnlyList<int> capacities,
            int unassigned = 0, IReadOnlyList<int>? initialCounts = null) => throw Misuse();
        public Task<bool> AskCargoOrganize(CargoSession session) => throw Misuse();
    }
}

/// <summary>訊息表（data/messages.json）：YES/NO 策略與日誌用，依編號查原文。</summary>
public sealed class MessageTable
{
    private readonly Dictionary<int, string> _byId = new();

    public static MessageTable Load(string dataDir)
    {
        var t = new MessageTable();
        string path = Path.Combine(dataDir, "messages.json");
        if (!File.Exists(path)) return t;
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.TryGetProperty("messages", out var msgs) && msgs.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (var p in msgs.EnumerateObject())
            {
                if (int.TryParse(p.Name, out int id) && p.Value.ValueKind == System.Text.Json.JsonValueKind.String) t._byId[id] = p.Value.GetString()!;
            }
        }
        return t;
    }

    public string? Text(int? id) => id is int i && _byId.TryGetValue(i, out string? s) ? s : null;
}
