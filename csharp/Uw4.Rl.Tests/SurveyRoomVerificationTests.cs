using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Uw4.Bot.Harness;
using Uw4.Bot.Rl;
using Uw4.Core.Flow;
using Uw4.Core.Prompts;
using Uw4.Core.Rules;
using Uw4.Data;
using Xunit;

namespace Uw4.Rl.Tests;

public sealed class SurveyRoomVerificationTests
{
    private readonly ITestOutputHelper _out;
    public SurveyRoomVerificationTests(ITestOutputHelper output) => _out = output;

    private static string FindCoreRoot()
    {
        foreach (string p in new[] { @"D:\UW4_PPO_core", Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "UW4_PPO_core")) })
            if (Directory.Exists(Path.Combine(p, "data"))) return p;
        throw new DirectoryNotFoundException("Cannot locate UW4_PPO_core");
    }

    private static string DrainDialogs(BotSession bs, UiDriver ui)
    {
        string msgs = "";
        int g = 0;
        while (g++ < 30 && bs.Pending.Kind is PendingKind.EventDialog or PendingKind.YesNo)
        {
            if (bs.Pending.Kind == PendingKind.EventDialog)
            {
                msgs += (bs.Pending.Text ?? bs.Data.Messages.Text(bs.Pending.MsgId) ?? $"#{bs.Pending.MsgId}") + " | ";
                bs.TrySubmit(new AdvanceDialog());
            }
            else
            {
                bs.TryAnswer(true);
            }
        }
        return msgs;
    }

    [Fact]
    public void Day0_Hashem_SurveyRoom_NormalUi_WithoutAndWithGear()
    {
        string root = FindCoreRoot();
        var data = BotSession.GameData.Load(root);
        var bs = BotSession.StartHero(data, hero: 5, seed: 2005u);
        bs.FastMode = true;
        var ui = new UiDriver(bs, new List<string>());

        // Advance through opening E37 until TownSceneView
        int guard = 0;
        while (guard++ < 400 && bs.Pending.Screen != ScreenId.TownSceneView)
        {
            var p = bs.Pending;
            if (p.Kind == PendingKind.EventDialog) bs.TrySubmit(new AdvanceDialog());
            else if (p.Kind == PendingKind.YesNo) bs.TryAnswer(true);
            else ui.Escape();
        }
        Assert.Equal(ScreenId.TownSceneView, bs.Pending.Screen);

        var r = bs.Queries.For(bs.World);
        int flagId = bs.PlayerFleet.ShipInstanceIds[0];
        var flag = bs.World.Ships[flagId];
        int surveySlot = Array.IndexOf(flag.RoomTypes, (byte)3);
        Assert.True(surveySlot >= 0, "Flagship must have Survey Room (type 3)");

        _out.WriteLine($"Day={bs.ElapsedDays}, Town={bs.TownName(bs.CurrentTown)}, Gold={bs.Gold}, SurveySlot={surveySlot}");
        foreach (int pid in new[] { 5, 32, 33, 34, 35, 66 })
        {
            var pr = r.Deck.CheckPlace(pid, 3);
            int ab = r.Deck.AbilityIn(pid, 3);
            var per = bs.World.GetPerson(pid);
            _out.WriteLine($"  pid={pid} ({data.Texts.FindPerson(pid)?.FirstName}): AbilityIn(3)={ab}, Verdict={pr.Verdict}, SeaExp={per.SeaExp}, TradeExp={per.TradeExp}");
        }

        // Case 1: Normal Deck UI without survey gear -> try placing Hashem (#35) into Survey Room (slot=surveySlot)
        Assert.True(bs.TrySubmit(new OpenDeck()));
        if (bs.Pending.Panel is DeckPanel dp0 && !dp0.Personnel)
            Assert.True(bs.TrySubmit(new DeckOp(DeckOpKind.ToggleMode)));

        Assert.IsType<DeckPanel>(bs.Pending.Panel);
        var dp1 = (DeckPanel)bs.Pending.Panel;
        Assert.Equal(Uw4Constants.NO_PERSON, dp1.Slots.First(s => s.Slot == surveySlot).PersonId);

        // Pick Hashem (#35) from Unassigned pool via normal UI
        Assert.True(bs.TrySubmit(new DeckOp(DeckOpKind.Unassigned)));
        Assert.IsType<PersonSelectPanel>(bs.Pending.Panel);
        Assert.True(bs.TrySubmit(new PanelOp(PanelOpKind.Pick, 35)));
        Assert.IsType<DeckPanel>(bs.Pending.Panel);
        Assert.Equal(35, ((DeckPanel)bs.Pending.Panel).HeldPersonId);

        // Attempt to place Hashem (#35) into Survey Room slot
        Assert.True(bs.TrySubmit(new DeckOp(DeckOpKind.Slot, surveySlot)));
        string rejectMsg = DrainDialogs(bs, ui);
        if (bs.Session.Screen.Dialogs.Count > 0)
            rejectMsg += string.Join(" / ", bs.Session.Screen.Dialogs.Select(d => d.ToString()));
        int afterNoGear = bs.World.FlagshipCabinPersonIds[surveySlot];
        _out.WriteLine($"Case 1 (No gear): SurveySlot person after UI click={afterNoGear}, Dialog='{rejectMsg}'");
        Assert.Equal(Uw4Constants.NO_PERSON, afterNoGear);
        Assert.Equal(PlaceVerdict.AbilityShort, r.Deck.CheckPlace(35, 3).Verdict);

        // Put Hashem back to unassigned and leave Deck
        if (bs.Pending.Panel is DeckPanel dpAfter && dpAfter.HeldPersonId == 35)
            bs.TrySubmit(new DeckOp(DeckOpKind.Unassigned));
        bs.TrySubmit(new DeckOp(DeckOpKind.Leave));
        DrainDialogs(bs, ui);

        // Case 2: Give player a Sextant (#125, +15 survey) in test harness, equip on Hashem, then place via normal Deck UI
        bs.World.Items[125].Flags |= 4;
        bs.World.GetPerson(35).EquippedItems[2] = 125;
        int abWithGear = r.Deck.AbilityIn(35, 3);
        var prWithGear = r.Deck.CheckPlace(35, 3);
        _out.WriteLine($"Case 2 (With #125 +15 gear): AbilityIn(35, 3)={abWithGear}, Verdict={prWithGear.Verdict}");
        Assert.True(abWithGear >= 120);
        Assert.Equal(PlaceVerdict.Ok, prWithGear.Verdict);

        Assert.True(bs.TrySubmit(new OpenDeck()));
        if (bs.Pending.Panel is DeckPanel dp2 && !dp2.Personnel)
            Assert.True(bs.TrySubmit(new DeckOp(DeckOpKind.ToggleMode)));
        Assert.True(bs.TrySubmit(new DeckOp(DeckOpKind.Unassigned)));
        Assert.True(bs.TrySubmit(new PanelOp(PanelOpKind.Pick, 35)));
        Assert.True(bs.TrySubmit(new DeckOp(DeckOpKind.Slot, surveySlot)));
        DrainDialogs(bs, ui);
        int afterWithGear = bs.World.FlagshipCabinPersonIds[surveySlot];
        _out.WriteLine($"Case 2 (With #125 +15 gear): SurveySlot person after UI click={afterWithGear}");
        Assert.Equal(35, afterWithGear);
    }

    [Fact]
    public void Trace_S2_V0_How_AutoSail_Unlocked_By_Day85()
    {
        string root = FindCoreRoot();
        var env = new RlMacroEnv(root, fastMode: true, maxDays: 100, maxSteps: 20000);
        var teacher = new WoodinGuideTeacher(0);
        var st = env.Reset(hero: 5, seed: 2);
        var bsField = typeof(RlMacroEnv).GetField("_bs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var bs = (BotSession)bsField.GetValue(env)!;
        var r = bs.Queries.For(bs.World);
        int flagId = bs.PlayerFleet.ShipInstanceIds[0];
        int surveySlot = Array.IndexOf(bs.World.Ships[flagId].RoomTypes, (byte)3);

        while (!env.IsDone && st.Days < 95)
        {
            int act = teacher.ChooseAction(st);
            st = env.StepMacro(act);
            int survPid = bs.World.FlagshipCabinPersonIds[surveySlot];
            if (survPid != Uw4Constants.NO_PERSON)
            {
                var p = bs.World.GetPerson(survPid);
                int ab = r.Deck.AbilityIn(survPid, 3);
                _out.WriteLine($"UNLOCKED at Day {st.Days}: SurveySlot={surveySlot} occupied by pid={survPid} ({bs.Data.Texts.FindPerson(survPid)?.FirstName}), AbilityIn(3)={ab}, SeaExp={p.SeaExp}, TradeExp={p.TradeExp}, Equipped=[{string.Join(",", p.EquippedItems)}]");
                Assert.True(ab >= 120, "Surveyor must legitimately meet >= 120!");
                return;
            }
        }
        _out.WriteLine($"By Day {st.Days}, surveySlot person={bs.World.FlagshipCabinPersonIds[surveySlot]}");
        foreach (int pid in new[] { 5, 32, 33, 34, 35, 66 })
        {
            var p = bs.World.GetPerson(pid);
            _out.WriteLine($"  pid={pid}: AbilityIn(3)={r.Deck.AbilityIn(pid, 3)}, SeaExp={p.SeaExp}, TradeExp={p.TradeExp}");
        }
    }
}
