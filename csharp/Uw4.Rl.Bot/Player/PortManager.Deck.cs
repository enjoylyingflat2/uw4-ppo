using Uw4.Bot.Harness;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Player;

/// <summary>
/// Phase 4.1 支柱 2：甲板自動裝備（七主角共用，全部照 Core 規則、走真實甲板 UI）。
/// <list type="bullet">
/// <item>Core 規則：AbilityRules.GetPersonStat——裝備品的效果類型對到複合能力（EffectToStat），而且「穿的人在艙室 5（艦長室）、是主角、是僚艦艦長，
/// 或效果類型＝他所在艙的房型」才加值；外交官＝職位 1＝艙室 6、能力 7（說明力）；會計（CalcAccountingCap）只看效果類型 20；
/// 地方艦隊提督的統率力（ProxyFleetRules.Leadership）用艙室 5 計算＝任何統率裝備都算。</item>
/// <item>UI（DeckFlow）：甲板 →「切換模式」到人物情報 → 點那個人的艙位（單人人物情報）→ 點空的裝備格（EquipSlot）→ 選物清單 Pick(道具) →
/// 詳情窗「關閉」→ 351「要裝備嗎？」是 → 回人物情報「關閉」。</item>
/// <item>只有在真的有實質升級（手上有沒穿、而且對某人生效的裝備）才進甲板，不每港空轉。</item>
/// </list>
/// </summary>
public sealed partial class PortManager
{
    // AbilityRules.EffectToStat 的同一份對照（裝備效果類型 0..22 → 複合能力；11＝不加在任何一項）。
    private static readonly int[] EffectToStat = { 2, 9, 0, 3, 2, 1, 7, 5, 6, 11, 11, 11, 11, 3, 9, 6, 11, 0, 7, 8, 4, 11, 11 };

    private const int DiplomatRoom = 6, PurserRoom = 20, CaptainRoom = 5;
    private const int SurveyRoom = 3, HelmRoom = 4, GunnerRoom = 8, SailorRoom = 7;
    private const int EloquenceStat = 7, LeadershipStat = 1;
    private const int AccountingEffect = 20;
    private const int AskEquipMsg = 351;

    private readonly List<(int Pid, int Item, string Why, bool Off)> _equipQueue = new();
    private int _equipStage; // 0 甲板、1 已點艙位或海員一覽（人物情報）、2 已點裝備格、3 已選物、4 已答是
    private bool _equipRosterPicked;
    private long _equipNextCheckDay;
    private int _equipFailures;

    public int EquipsDone { get; private set; }
    public List<string> EquipLog { get; } = new();

    private bool EquipActive => _equipQueue.Count > 0;

    private int Hero => (int)W.ProtagonistId;

    /// <summary>旗艦上房型 room 的第一個人（沒有 −1）。</summary>
    private int CabinPerson(int room)
    {
        int flag = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flag == Uw4Constants.NO_SHIP || flag >= W.Ships.Length) return -1;
        byte[] rooms = W.Ships[flag].RoomTypes;
        for (int k = 0; k < rooms.Length && k < W.FlagshipCabinPersonIds.Length; k++)
            if (rooms[k] == room && W.FlagshipCabinPersonIds[k] != Uw4Constants.NO_PERSON) return W.FlagshipCabinPersonIds[k];
        return -1;
    }

    private int CategoryOf(int item) => _bs.Data.Texts.ItemCategory(item);

    private bool FreeAccessorySlot(int pid)
    {
        Person p = W.GetPerson(pid);
        for (int i = 2; i <= 4 && i < p.EquippedItems.Length; i++) if (p.EquippedItems[i] == Uw4Constants.NO_ITEM) return true;
        return false;
    }

    /// <summary>
    /// 這次靠港要穿的裝備（人, 道具, 原因）：只挑玩家持有（Flags bit 2）、沒穿在任何人身上、對穿的人真的生效的。
    /// ①說明力裝備給外交官（艙室 6）；②會計裝備給主計長（艙室 20）；③統率裝備給統率最接近 150 的同伴（推過門檻才能當地方艦隊提督）；
    /// ④主角武器／防具格空著就穿最好的（一騎討）。
    /// </summary>
    private List<(int Pid, int Item, string Why, bool Off)> EquipPlan()
    {
        var plan = new List<(int, int, string, bool)>();
        if (Phase41Flags.NoEquip) return plan;
        try
        {
            RuleBook r = R;
            var held = new List<int>();
            for (int i = 0; i < Math.Min(Uw4Constants.NO_ITEM, W.Items.Length); i++)
            {
                if ((W.Items[i].Flags & 4) == 0) continue;
                int cat = CategoryOf(i);
                if (cat is 2 or 3 or 4 && r.Deck.WearerOf(i) < 0) held.Add(i);
            }
            // 已穿在「不再是那個職位的人」身上的說明力／會計裝備：卸下改給現任（甲板換人後裝備留在舊人身上就白費了）。
            int dip0 = CabinPerson(DiplomatRoom), purser0 = CabinPerson(PurserRoom);
            for (int i = 0; i < Math.Min(Uw4Constants.NO_ITEM, W.Items.Length) && plan.Count < 4; i++)
            {
                if (CategoryOf(i) != 4) continue;
                int e = W.Items[i].EquipEffectType;
                int to = e == DiplomatRoom ? dip0 : e == AccountingEffect ? purser0 : -1;
                if (to < 0) continue;
                int wearer = r.Deck.WearerOf(i);
                if (wearer < 0 || wearer == to || wearer == Hero || !FreeAccessorySlot(to)) continue;
                if (e == DiplomatRoom && EffectiveIn(wearer, i, DiplomatRoom) && wearer == dip0) continue;
                if (!DeckHas(wearer)) continue;
                plan.Add((wearer, i, $"卸下（{_bs.Data.Texts.FindPerson(wearer)?.FirstName} 已不在該職位）", true));
                plan.Add((to, i, e == DiplomatRoom ? $"外交官說明力 {r.Schemes.Eloquence()} +{W.Items[i].BonusValue}（改穿）" : $"主計長會計 +{W.Items[i].BonusValue}（改穿）", false));
            }
            if (held.Count == 0) return plan;
            var used = new HashSet<int>();
            var slotsLeft = new Dictionary<int, int>();
            int Free(int pid)
            {
                if (!slotsLeft.TryGetValue(pid, out int n))
                {
                    Person p = W.GetPerson(pid);
                    n = 0;
                    for (int i = 2; i <= 4 && i < p.EquippedItems.Length; i++) if (p.EquippedItems[i] == Uw4Constants.NO_ITEM) n++;
                    slotsLeft[pid] = n;
                }
                return n;
            }
            void Take(int pid, int item, string why)
            {
                plan.Add((pid, item, why, false));
                used.Add(item);
                slotsLeft[pid] = Free(pid) - 1;
            }
            int StatOf(int item) => W.Items[item].EquipEffectType < EffectToStat.Length ? EffectToStat[W.Items[item].EquipEffectType] : 11;
            // ⓪ 測量員（艙室 3，測量 ≥ 120 才能開自動移動；效果類型 3）：優先補測量裝備。
            int surv = CabinPerson(SurveyRoom);
            if (surv >= 0)
            {
                foreach (int it in held.Where(i => CategoryOf(i) == 4 && W.Items[i].EquipEffectType == SurveyRoom).OrderByDescending(i => W.Items[i].BonusValue))
                {
                    if (used.Contains(it) || Free(surv) <= 0) break;
                    Take(surv, it, $"測量員測量 +{W.Items[it].BonusValue}");
                }
            }
            // ① 外交官說明力（威壓要 ≥ 200）：效果房型＝6 的才對外交官生效（他不是主角／僚艦艦長時）。
            int dip = CabinPerson(DiplomatRoom);
            if (dip >= 0)
            {
                foreach (int it in held.Where(i => CategoryOf(i) == 4 && StatOf(i) == EloquenceStat).OrderByDescending(i => W.Items[i].BonusValue))
                {
                    if (used.Contains(it) || Free(dip) <= 0) break;
                    if (!EffectiveIn(dip, it, DiplomatRoom)) continue;
                    Take(dip, it, $"外交官說明力 {r.Schemes.Eloquence()} +{W.Items[it].BonusValue}");
                }
            }
            // ② 主計長會計（≥ 160 才能雙倍買）：只看效果類型 20。
            int purser = CabinPerson(PurserRoom);
            if (purser >= 0)
            {
                foreach (int it in held.Where(i => CategoryOf(i) == 4 && W.Items[i].EquipEffectType == AccountingEffect).OrderByDescending(i => W.Items[i].BonusValue))
                {
                    if (used.Contains(it) || Free(purser) <= 0) break;
                    Take(purser, it, $"主計長會計 {r.Ability.CalcAccountingCap(purser)} +{W.Items[it].BonusValue}");
                }
            }
            // ②b 舵輪手（艙室 4）、砲手（艙室 8）、衝鋒隊長（艙室 7，含武器／防具／劍術裝備）。
            foreach ((int room, string label) in new[] { (HelmRoom, "舵輪手駕駛"), (GunnerRoom, "砲手砲術"), (SailorRoom, "衝鋒隊長劍術") })
            {
                int who = CabinPerson(room);
                if (who < 0) continue;
                foreach (int it in held.Where(i => CategoryOf(i) == 4 && W.Items[i].EquipEffectType == room && !used.Contains(i)).OrderByDescending(i => W.Items[i].BonusValue))
                {
                    if (Free(who) <= 0) break;
                    Take(who, it, $"{label} +{W.Items[it].BonusValue}");
                }
            }
            int charger = CabinPerson(SailorRoom);
            if (charger >= 0 && charger != Hero)
            {
                Person cp = W.GetPerson(charger);
                foreach ((int slot, int cat) in new[] { (0, 2), (1, 3) })
                {
                    if (slot >= cp.EquippedItems.Length || cp.EquippedItems[slot] != Uw4Constants.NO_ITEM) continue;
                    int it = held.Where(i => CategoryOf(i) == cat && !used.Contains(i)).OrderByDescending(i => W.Items[i].BonusValue).FirstOrDefault(-1);
                    if (it >= 0) Take(charger, it, cat == 2 ? "衝鋒隊長武器" : "衝鋒隊長防具");
                }
            }
            // ③ 統率力（地方艦隊提督 ≥ 150）：還沒到 150、加上裝備就過的同伴（可經「海員一覽」替未上艙同伴穿裝）。
            var lead = held.Where(i => CategoryOf(i) == 4 && StatOf(i) == LeadershipStat && !used.Contains(i)).OrderByDescending(i => W.Items[i].BonusValue).ToList();
            if (lead.Count > 0)
            {
                foreach (int pid in Enumerable.Range(0, Math.Min(Uw4Constants.NO_PERSON, W.Persons.Length)))
                {
                    if (lead.All(used.Contains)) break;
                    if (pid == Hero || W.GetPerson(pid).ForceId != W.PlayerForceId || IsProtectedCompanion(pid)) continue;
                    int l = r.Proxy.Leadership(pid);
                    if (l >= 150) continue;
                    int it = lead.FirstOrDefault(i => !used.Contains(i) && l + W.Items[i].BonusValue >= 150, -1);
                    if (it < 0 || Free(pid) <= 0) continue;
                    Take(pid, it, $"統率力 {l} +{W.Items[it].BonusValue} ≥ 150（可當地方艦隊提督）");
                }
            }
            // ④ 主角武器／防具（一騎討）：空著就穿最好的；若持有更強武防具且未滿，先卸再換。
            Person hero = W.GetPerson(Hero);
            foreach ((int slot, int cat) in new[] { (0, 2), (1, 3) })
            {
                if (slot >= hero.EquippedItems.Length) continue;
                int best = held.Where(i => CategoryOf(i) == cat && !used.Contains(i)).OrderByDescending(i => W.Items[i].BonusValue).FirstOrDefault(-1);
                if (best < 0) continue;
                int curItem = hero.EquippedItems[slot];
                if (curItem == Uw4Constants.NO_ITEM)
                {
                    Take(Hero, best, cat == 2 ? "主角武器" : "主角防具");
                }
                else if (curItem < W.Items.Length && W.Items[best].BonusValue > W.Items[curItem].BonusValue)
                {
                    plan.Add((Hero, curItem, cat == 2 ? "卸下舊武器換強裝" : "卸下舊防具換強裝", true));
                    Take(Hero, best, cat == 2 ? "主角升級武器" : "主角升級防具");
                }
            }
        }
        catch (Exception ex)
        {
            if (_log.Count < 20000) _log.Add($"[甲板裝備] 規劃例外：{ex.GetType().Name}: {ex.Message}");
            plan.Clear();
        }
        return plan;
    }

    /// <summary>這個人在旗艦艙位上（甲板人物情報點得到）。</summary>
    private bool DeckHas(int pid)
    {
        for (int k = 0; k < W.FlagshipCabinPersonIds.Length; k++) if (W.FlagshipCabinPersonIds[k] == pid) return true;
        return false;
    }

    /// <summary>道具穿在 pid 身上（他在艙室 room）會不會生效（AbilityRules.GetPersonStat 的條件）。</summary>
    private bool EffectiveIn(int pid, int item, int room)
    {
        int e = W.Items[item].EquipEffectType;
        return room == CaptainRoom || pid == Hero || R.Deck.IsEscortCaptain(pid) || e == room;
    }

    /// <summary>靠港建任務時：有值得穿的裝備就排甲板（冷卻：失敗 3 次後 120 天內不再試）。</summary>
    private bool EquipWanted()
    {
        if (Phase41Flags.NoEquip || _bs.ElapsedDays < _equipNextCheckDay) return false;
        return EquipPlan().Count > 0;
    }

    /// <summary>甲板任務開始時：排好這次要穿的裝備。</summary>
    private void BeginEquip()
    {
        _equipQueue.Clear();
        _equipStage = 0;
        if (Phase41Flags.NoEquip || _bs.ElapsedDays < _equipNextCheckDay) return;
        _equipQueue.AddRange(EquipPlan());
        if (_equipQueue.Count > 0 && _log.Count < 20000)
            _log.Add($"[甲板裝備] 第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} 規劃：{string.Join("；", _equipQueue.Select(q => $"{_bs.Data.Texts.FindPerson(q.Pid)?.FirstName}#{q.Pid} 穿 {_bs.Data.Texts.ItemName(q.Item)}#{q.Item}（{q.Why}）"))}");
    }

    private void EquipGiveUp(string why)
    {
        if (_equipQueue.Count == 0) return;
        var (pid, item, _, _) = _equipQueue[0];
        _equipQueue.RemoveAt(0);
        _equipStage = 0;
        if (++_equipFailures >= 3)
        {
            _equipFailures = 0;
            _equipNextCheckDay = _bs.ElapsedDays + 120;
            _equipQueue.Clear();
        }
        if (_log.Count < 20000) _log.Add($"[甲板裝備] {_bs.Data.Texts.ItemName(item)}#{item} 給 #{pid} 沒穿成：{why}");
    }

    /// <summary>甲板裝備的畫面步驟（DeckStep 先呼叫；沒有在穿裝備回 null）。</summary>
    private bool? EquipStep(PendingInput p)
    {
        if (!EquipActive) return null;
        var (pid, item, why, off) = _equipQueue[0];
        switch (p.Panel)
        {
            case DeckPanel deck:
            {
                if (deck.EventFlashSlot >= 0) return _ui.Do(new DeckOp(DeckOpKind.EventAdvance));
                if (deck.HeldPersonId != Uw4Constants.NO_PERSON || deck.RegisterMenuOpen) return _ui.Do(new DeckOp(DeckOpKind.Leave));
                if (_equipStage >= 4)
                {
                    // 回到甲板＝這一件做完（成功與否看 WearerOf）。
                    bool ok = off ? R.Deck.WearerOf(item) < 0 : R.Deck.WearerOf(item) == pid;
                    _equipQueue.RemoveAt(0);
                    _equipStage = 0;
                    if (ok)
                    {
                        EquipsDone++;
                        _equipFailures = 0;
                        _bs.P41.Add("equip.done");
                        string line = $"第 {_bs.ElapsedDays} 天 {_bs.TownName(Town)} {_bs.Data.Texts.FindPerson(pid)?.FirstName}#{pid} {(off ? "卸下" : "穿上")} {_bs.Data.Texts.ItemName(item)}#{item}（{why}）；外交官說明力現在 {R.Schemes.Eloquence()}";
                        if (EquipLog.Count < 100) EquipLog.Add(line);
                        if (_log.Count < 20000) _log.Add("[甲板裝備] " + line);
                        _bs.P41.Max("eloquence.max", R.Schemes.Eloquence());
                    }
                    else EquipGiveUp("回到甲板時沒穿在他身上");
                    return EquipActive ? EquipStep(p) : null;
                }
                if (deck.Personnel) return _ui.Do(new DeckOp(DeckOpKind.ToggleMode), "甲板切人物情報");
                _equipRosterPicked = false;
                DeckSlotView? s = deck.Slots.FirstOrDefault(x => x.PersonId == pid);
                if (s != null)
                {
                    _equipStage = 1;
                    return _ui.Do(new DeckOp(DeckOpKind.Slot, s.Slot), "點艙位看人物情報");
                }
                // 未在旗艦艙位上（未配置／僚艦艦長）：走「海員一覽（DeckOpKind.Roster）」直接替他穿裝。
                _equipStage = 1;
                return _ui.Do(new DeckOp(DeckOpKind.Roster), "開海員一覽換裝");
            }
            case PersonStatusPanel st:
            {
                if (_equipStage >= 2)
                {
                    _equipStage = 4;
                    return _ui.Do(new PanelOp(PanelOpKind.Close), "關人物情報");
                }
                if (st.PersonId != pid)
                {
                    if (!st.Single && !_equipRosterPicked && st.Roster?.People.Any(x => x.PersonId == pid) == true)
                    {
                        _equipRosterPicked = true;
                        return _ui.Do(new PanelOp(PanelOpKind.Pick, pid), "海員一覽選目標同伴");
                    }
                    _equipStage = 4;
                    return _ui.Do(new PanelOp(PanelOpKind.Close), "目標不在海員一覽");
                }
                Person person = W.GetPerson(pid);
                if (off)
                {
                    int ws = Array.IndexOf(person.EquippedItems, (byte)item);
                    if (ws < 0)
                    {
                        _equipStage = 4;
                        return _ui.Do(new PanelOp(PanelOpKind.Close), "裝備已不在他身上");
                    }
                    _equipStage = 2;
                    return _ui.Do(new PanelOp(PanelOpKind.EquipSlot, ws), "點已裝備格");
                }
                int cat = CategoryOf(item);
                int slot = cat == 2 ? 0 : cat == 3 ? 1 : Enumerable.Range(2, 3).FirstOrDefault(i => i < person.EquippedItems.Length && person.EquippedItems[i] == Uw4Constants.NO_ITEM, -1);
                if (slot < 0 || slot >= person.EquippedItems.Length || person.EquippedItems[slot] != Uw4Constants.NO_ITEM)
                {
                    _equipStage = 4;
                    return _ui.Do(new PanelOp(PanelOpKind.Close), "沒有空裝備格");
                }
                _equipStage = 2;
                return _ui.Do(new PanelOp(PanelOpKind.EquipSlot, slot), "點裝備格");
            }
            case EquipListPanel list:
            {
                if (_equipStage == 2 && list.Items.Any(x => x.ItemId == item))
                {
                    _equipStage = 3;
                    return _ui.Do(new PanelOp(PanelOpKind.Pick, item), "選裝備");
                }
                _equipStage = 4;
                return _ui.Do(new PanelOp(PanelOpKind.Close), "選物清單沒有它");
            }
            case ItemDetailPanel detail:
            {
                // 從已裝備格點進來（卸下）：有「卸下」就按，卸完再關閉。
                if (off && detail.FromList == null && detail.CanUnequip && _equipStage == 2)
                {
                    _equipStage = 3;
                    return _ui.Do(new PanelOp(PanelOpKind.Unequip), "卸下裝備");
                }
                // 從選物清單點進來：按「關閉」才會問 351「要裝備嗎？」；從已裝備格點進來就關掉。
                if (detail.FromList == null) _equipStage = 4;
                return _ui.Do(new PanelOp(PanelOpKind.Close), "詳情窗關閉（問要不要裝備）");
            }
        }
        return null;
    }

    // ───────────────────────── 海上用救命道具（Phase 4.0 NoCure 留下的缺口） ─────────────────────────

    private bool _cureActive;
    private int _cureItem = -1;
    private int _cureStage; // 0 資訊選單、1 持有寶物清單、2 已按使用
    private long _cureTriedDay = -1;
    private bool _cureTabTried;

    public bool CureBusy => _cureActive;

    /// <summary>
    /// 艦隊異常狀態對應的道具（DeckRules.UseItem）：壞血病（狀態 0）→ 萊姆的滴汁 #21、鼠患（1）→ 金黃色貓 #20、
    /// 暴風雨（2）→ 赫密士的祈禱 #22、傳染病（23）→ 華陀的中藥 #23；手上有（Flags bit 2）才回傳。
    /// </summary>
    private int CureItem()
    {
        int item = W.PlayerFleetStatus switch { 0 => 21, 1 => 20, 2 => 22, 23 => 23, _ => -1 };
        return item >= 0 && item < W.Items.Length && (W.Items[item].Flags & 4) != 0 ? item : -1;
    }

    /// <summary>海上：有異常狀態、手上有對應道具、今天還沒試過 → 走「資訊 → 持有寶物 → 使用」。</summary>
    public bool CureWanted()
    {
        if (Phase41Flags.NoEquip || Phase40Flags.NoCure || _cureActive || _bs.ElapsedDays == _cureTriedDay || !_bs.AtSea) return false;
        return CureItem() >= 0;
    }

    public void BeginCure()
    {
        _cureActive = true;
        _cureItem = CureItem();
        _cureStage = 0;
        _cureTabTried = false;
        _cureTriedDay = _bs.ElapsedDays;
        if (_log.Count < 20000) _log.Add($"[海上道具] 第 {_bs.ElapsedDays} 天 艦隊狀態 {W.PlayerFleetStatus} → 使用 {_bs.Data.Texts.ItemName(_cureItem)}#{_cureItem}");
    }

    /// <summary>資訊選單：救命道具流程中先進「持有寶物」，用完（或失敗）選「返回」。</summary>
    private bool CureInfoMenu(PendingInput p)
    {
        if (_cureActive && _cureStage == 0)
        {
            _cureStage = 1;
            if (_ui.ChooseByText(p, "持有寶物")) return true;
        }
        _cureActive = false;
        return _ui.ChooseByText(p, "返回") || _ui.LeaveMenu(p);
    }

    /// <summary>持有寶物清單與道具詳情窗（Status 為 null 的那一種）。</summary>
    private bool? CureStep(PendingInput p)
    {
        if (!_cureActive) return null;
        switch (p.Panel)
        {
            case EquipListPanel list when list.Status == null:
                if (_cureStage == 1 && list.Items.Any(x => x.ItemId == _cureItem)) return _ui.Do(new PanelOp(PanelOpKind.Pick, _cureItem), "選救命道具");
                if (_cureStage == 1 && !_cureTabTried && list.AllTabsUnlocked)
                {
                    _cureTabTried = true;
                    return _ui.Do(new PanelOp(PanelOpKind.Tab, 3), "切航海用品頁");
                }
                _cureStage = 3;
                return _ui.Do(new PanelOp(PanelOpKind.Close), "關持有寶物");
            case ItemDetailPanel d when d.Status == null:
                if (_cureStage == 1 && d.CanUse && d.Item.ItemId == _cureItem)
                {
                    _cureStage = 2;
                    bool before = (W.Items[_cureItem].Flags & 4) != 0;
                    bool ok = _ui.Do(new PanelOp(PanelOpKind.UseItem), "使用道具");
                    if (before && (W.Items[_cureItem].Flags & 4) == 0)
                    {
                        _bs.P40.Add("cure.used");
                        if (EquipLog.Count < 100) EquipLog.Add($"第 {_bs.ElapsedDays} 天 海上使用 {_bs.Data.Texts.ItemName(_cureItem)}#{_cureItem}（艦隊狀態解除）");
                    }
                    return ok;
                }
                _cureStage = 3;
                return _ui.Do(new PanelOp(PanelOpKind.Close), "關道具詳情");
        }
        return null;
    }

    /// <summary>351「要裝備嗎？」：我們自己選的裝備一律答是。</summary>
    private bool? EquipYesNo(YesNoAsk a)
    {
        if (!EquipActive || a.MsgId != AskEquipMsg) return null;
        _equipStage = 4;
        return true;
    }
}
