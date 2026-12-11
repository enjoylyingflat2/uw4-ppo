using System;
using System.Collections.Generic;
using System.Linq;
using Uw4.Bot.Player;
using Uw4.Core.Rules;
using Uw4.Data;

namespace Uw4.Bot.Speedrun;

/// <summary>
/// UW4SR_P8_BRIBE (tavern schemes in P8) and UW4SR_GEAR (combat gear). docs/claude_line/K_收買壞話.md has the Core facts:
///   Slander (plan 8) and bribe (plan 9) are tavern plans run by the flagship staff officer (role 2 = staff room 19). The menu
///   needs scheming >= 150 / 200 (SchemeRules.cs:373-381) and lists only towns of the region where the force holds a share,
///   force leader already met (SchemeRules.cs:100-114, 384-394). Each costs 1,000 gold and 1 day and settles 8-12 days later
///   (SchemeRules.cs:349-365). Odds use E = staff scheming - target leader scheming / 2 (SchemeRules.cs:411-416):
///   slander succeeds when rand(100)+40 &lt; E and takes 2..6% (SchemeRules.Settle.cs:489-534); a bribe succeeds when
///   E &gt; rand(120)+50 and moves 1..5% to us for E+M development gold (Settle.cs:544-610). Both lower the share directly,
///   below the capital's fleet floor too (TownShareRules.cs:110-116: the decrease path has no floor).
///   Staff-room treasures (equip_effect_type 19 -> scheming, counted when worn in room 19, AbilityRules.cs:133-147):
///   #111 (+24, Lisbon guild), #109 (+30, East Asia sea search), #110 (+45, Indian Ocean sea search).
/// </summary>
public sealed partial class WoodinSpeedrunRunner
{
    private const int StaffRoom = 19, GunnerRoom = 8, SurveyRoom = 3;
    private static readonly int[] StaffRoomItems = { 110, 109, 111 };

    private int CabinPerson(int room)
    {
        int flag = _bs.PlayerFleet.ShipInstanceIds[0];
        if (flag == Uw4Constants.NO_SHIP || flag >= W.Ships.Length) return -1;
        byte[] rooms = W.Ships[flag].RoomTypes;
        for (int k = 0; k < rooms.Length && k < W.FlagshipCabinPersonIds.Length; k++)
            if (rooms[k] == room && W.FlagshipCabinPersonIds[k] != Uw4Constants.NO_PERSON) return W.FlagshipCabinPersonIds[k];
        return -1;
    }

    /// <summary>The schemer the P8 deck seats in the staff room: best scheming (worn staff-room items count) after the
    /// surveyor and the gunner (the deck template fills those first).</summary>
    private int WantedStaff()
    {
        int hero = (int)W.ProtagonistId, surv = CabinPerson(SurveyRoom), gun = CabinPerson(GunnerRoom);
        return R.Deck.RankCandidates(StaffRoom).FirstOrDefault(p => p != hero && p != surv && p != gun, -1);
    }

    private bool HasCabin(int room) => _bs.PlayerFleet.ShipInstanceIds[0] is var f && f != Uw4Constants.NO_SHIP && f < W.Ships.Length
        && W.Ships[f].RoomTypes.Contains((byte)room);

    private bool StaffDeckWanted() => SpeedrunFlags.NewWorldBribe && _phase == 8 && HasCabin(StaffRoom)
        && WantedStaff() is int s && s >= 0 && s != CabinPerson(StaffRoom);

    /// <summary>Front of every port visit: buy #111 at Lisbon, put staff-room items on the staff officer (P8), and combat gear.</summary>
    private void QueueSchemeAndGear(int town)
    {
        var pre = new List<PortOrder>();
        if (SpeedrunFlags.NewWorldBribe)
        {
            // #111 Hannibal's war record sits on the Lisbon guild shelf from the start (newgame home_town_id 11, base 10,000);
            // Lisbon is the P7 -> P8 Atlantic hop.
            if (town == 11 && W.Items[111].HomeTownId == 11 && !OwnsItem(111) && _bs.Gold >= 40_000)
                pre.Add(NewOrder(town, OrderKind.GuildBuyItem, "buy #111 (staff room +24 scheming)", targetItemId: 111));
            int staff = _phase == 8 ? WantedStaff() : -1;
            if (staff >= 0)
                foreach (int it in StaffRoomItems.Where(i => OwnsItem(i) && R.Deck.WearerOf(i) != staff))
                    pre.Add(NewOrder(town, OrderKind.EquipItem, $"#{it} on staff #{staff}", targetItemId: it) with { TargetPersonId = staff });
        }
        if (SpeedrunFlags.Gear)
        {
            // gunnery items (effect 8 -> accuracy: reload and range, NavalBattleRules.cs:157-166, 277-283) on the flagship gunner
            int gunner = CabinPerson(GunnerRoom);
            if (gunner >= 0)
                foreach (int it in HeldGear(i => _bs.Data.Texts.ItemCategory(i) == 4 && W.Items[i].EquipEffectType == GunnerRoom))
                    if (R.Deck.WearerOf(it) != gunner && W.GetPerson(gunner).EquippedItems.Skip(2).Any(x => x == Uw4Constants.NO_ITEM))
                        pre.Add(NewOrder(town, OrderKind.EquipItem, $"#{it} on gunner #{gunner}", targetItemId: it) with { TargetPersonId = gunner });
            // weapon / armour (sword, AbilityRules.cs:137-140) on the hero: boarding and duels fall to him when the flagship has
            // no marine room (NavalBattleRules.Contact.cs:361-385, 410-414)
            int hero = (int)W.ProtagonistId;
            foreach ((int cat, int slot) in new[] { (2, 0), (3, 1) })
            {
                if (W.GetPerson(hero).EquippedItems[slot] != Uw4Constants.NO_ITEM) continue;
                int best = HeldGear(i => _bs.Data.Texts.ItemCategory(i) == cat).OrderByDescending(i => W.Items[i].BonusValue).FirstOrDefault(-1);
                if (best >= 0) pre.Add(NewOrder(town, OrderKind.EquipItem, $"#{best} on hero", targetItemId: best) with { TargetPersonId = hero });
            }
        }
        if (pre.Count == 0) return;
        _port.Prepend(pre);
        if (_log.Count < 4000) _log.Add($"[GEAR] d{_bs.ElapsedDays} {_bs.TownName(town)} {string.Join("; ", pre.Select(o => o.Why))} staffSch={R.Schemes.Scheming()}");
    }

    /// <summary>Held, unworn (or worn elsewhere for the gunner) items matching the filter.</summary>
    private IEnumerable<int> HeldGear(Func<int, bool> match)
        => Enumerable.Range(0, Math.Min(Uw4Constants.NO_ITEM, W.Items.Length)).Where(i => OwnsItem(i) && match(i)
            && (R.Deck.WearerOf(i) < 0 || W.Items[i].EquipEffectType == GunnerRoom));

    /// <summary>
    /// P8 V2 tail: slander (bribe when #19's resting fleets would buy the freed room back at war) the target force's shares
    /// that investment cannot squeeze: the capital at its fleet floor once every other port is done, ports avoided as hops,
    /// angry ports, and 100% ports at war (one plan opens room for a contract). Queued plans count as about 2% each.
    /// </summary>
    private void V2Scheme(int town, List<PortOrder> orders, int tf, int cap, bool done, bool war)
    {
        if ((W.Towns[town].FacilityBitmask & (1u << 4)) == 0 || (W.Towns[town].TownFlags & 4) != 0) return;
        if (!R.Schemes.RegionRivals(town).Contains(tf) || !R.Schemes.PlanMenu(town).Contains(8)) return;
        // E below ~75 wastes the 1,000 gold and the day: slander lands under 35% (Settle.cs:489), a bribe under 20%.
        int e = R.Schemes.PlanEstimate(CabinPerson(StaffRoom), tf);
        if (CabinPerson(StaffRoom) < 0 || e < 75) return;
        int kind = tf == 19 && war && e >= 90 && R.Schemes.PlanMenu(town).Contains(9) ? 9 : 8;
        int me = W.PlayerForceId;
        int free = Enumerable.Range(SchemeRules.FirstPlayerSlot, SchemeRules.LastPlayerSlot - SchemeRules.FirstPlayerSlot + 1)
            .Count(i => W.SchemeSlots[i].Kind == SchemeRules.EmptyKind);
        int budget = Math.Min(free, Math.Min(4, (int)((_bs.Gold - 25_000) / 1_000)));
        int Want(int t)
        {
            int share = ShareOf(t, tf);
            if (IsHostileExclusiveTown(t)) return 1;
            return (t == cap && done) || V2Avoided(t) || _nav.AngryBlocked(t) ? (share + 1) / 2 : 0;
        }
        var picks = new List<int>();
        foreach (int t in R.Schemes.PlanTowns(tf, town).OrderBy(t => ShareOf(t, tf)))
        {
            int queued = W.SchemeSlots.Count(s => s.Kind is 8 or 9 && s.ForceA == me && s.ForceB == tf && s.TargetTownId == t);
            for (int k = queued; k < Want(t) && picks.Count < budget; k++) picks.Add(t);
        }
        if (picks.Count == 0) return;
        foreach (int t in picks)
            orders.Add(NewOrder(town, OrderKind.TavernPlan, $"{SchemeRules.PlanNames[kind - 6]} #{tf} {_bs.TownName(t)} {ShareOf(t, tf)}%",
                targetItemId: tf, destinationTownId: t) with { PlanKind = kind });
        TallySchemes();
        if (_log.Count < 4000)
            _log.Add($"[P8BRIBE] d{_bs.ElapsedDays} {_bs.TownName(town)} {SchemeRules.PlanNames[kind - 6]} x{picks.Count} -> {string.Join(",", picks.Select(t => _bs.TownName(t)))} "
                + $"staffSch={R.Schemes.Scheming()} E={e} free={free} "
            + $"slander ok/fail={_schemeTally[0]}/{_schemeTally[1]} bribe ok/fail={_schemeTally[2]}/{_schemeTally[3]}");
    }

    private readonly int[] _schemeTally = new int[4];
    private long _schemeSeq = -1;

    /// <summary>Settled plan results from the narration (399/400 slander, 403-404/406 bribe; SchemeRules.Settle.cs:504-516, 562, 590).</summary>
    private void TallySchemes()
    {
        var log = _bs.Session.DialogLog;
        for (int i = log.Count - 1; i >= 0 && log[i].Seq > _schemeSeq; i--)
        {
            int k = log[i].MsgId switch { 399 => 0, 400 => 1, 403 or 404 => 2, 406 => 3, _ => -1 };
            if (k >= 0) _schemeTally[k]++;
        }
        if (log.Count > 0) _schemeSeq = log[^1].Seq;
    }
}
