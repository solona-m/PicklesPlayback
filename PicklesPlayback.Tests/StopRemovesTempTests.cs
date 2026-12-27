using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>Stop and the queue running out remove Cue-cumber's temporary settings, so the saved settings come back.</summary>
public class StopRemovesTempTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)";
    private const ushort StepDance = 101, Bow = 7;
    private static readonly Cmd PlayCmd = new Cmd.Play(), NextCmd = new Cmd.Next(), StopCmd = new Cmd.Stop();

    private static readonly SongLibrary Lib = SongLibraryTests.Lib(
        Mod("M", G("M", "A", OffOpt(), S("a1"), S("a2")), G("M", "B", OffOpt(), S("b1"))),
        Mod("N", G("N", "X", OffOpt(), S("x1"))));

    private static Song Song(string mod, string group, string option) => Lib.Get(new SongKey(mod, group, option))!;
    private static readonly Guid C1 = PenumbraTempSim.C1;

    private static EngineRig Playing(params string[] songs)
    {
        var r = new EngineRig(songs.Select(n => S(n)).ToArray());
        r.AddAll(songs);
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        return r;
    }

    private static ControllerRig Dancing(params string[] songs)
    {
        var r = new ControllerRig();
        r.Start();
        r.Add(songs.Length == 0 ? new[] { A } : songs);
        r.Update();
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Wait(2);
        return r;
    }

    private static ModState? ReadWithTemp(PenumbraIpc ipc, string mod) => ipc.CurrentSettings(C1, mod, mod).State;

    // ---- the switcher over Penumbra's model ----

    [Fact] // [AC-stop-removes-temp-1]
    public void Switcher_OverIpc_Silence_RemovesAllOwn_SongAndConflict()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"), ("B", "b1"));
        sim.Save("N", true, 0, ("X", "x1"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.True(sim.Temps.ContainsKey((C1, "N")));   // the conflict was turned off temporarily
        int mark = sim.Gate.Invocations.Count;
        Assert.True(sw.Silence().Ok);
        var after = sim.Gate.Invocations.Skip(mark).ToList();
        Assert.Equal(new[] { PenumbraIpc.LabelGetCollectionForObject, PenumbraIpc.LabelRemoveAllTemporaryModSettings }, after.Select(i => i.Label));
        Assert.Equal(new object?[] { C1, PenumbraIpc.TemporaryKey }, after[1].Args);
        Assert.DoesNotContain(sim.Temps.Values, t => t.Lock == PenumbraIpc.TemporaryKey);
        Assert.Equal(saved, sim.SavedState());
    }

    [Fact] // [AC-stop-removes-temp-4]
    public void Switcher_OverIpc_SavedSong_ComesBack_NeverWritten()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        sim.Save("N", false, 0, ("X", "Off"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.True(sw.Silence().Ok);
        var state = ReadWithTemp(ipc, "M")!;
        Assert.True(state.Enabled);
        Assert.Equal("a2", state.SelectedIn("A"));
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.Equal(saved, sim.SavedState());
    }

    [Fact] // [AC-stop-removes-temp-5][EDGE-stop-removes-temp-6]
    public void Switcher_OverIpc_Silence_LeavesOthersTemps()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.Save("N", false, 0, ("X", "Off"));
        sim.TempOf("Q", 0, "yourself", true, ("G", "g1"));
        sim.TempOf("R", -1610, "Glamourer", true, ("G", "g2"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        sim.TempOf("N", 42, "Locker", false, ("X", "x1"));
        var before = new[] { "Q", "R", "N" }.Select(m => sim.Temps[(C1, m)]).ToList();
        Assert.True(sw.Silence().Ok);
        var after = new[] { "Q", "R", "N" }.Select(m => sim.Temps[(C1, m)]).ToList();
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal((before[i].Lock, before[i].Source), (after[i].Lock, after[i].Source));
            Assert.Equal(before[i].Settings.Describe(), after[i].Settings.Describe());
        }
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
    }

    [Fact] // [EDGE-stop-removes-temp-5]
    public void Switcher_OverIpc_PlayerDisableTemporarily_SurvivesStop()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        sim.DropTemporary("N");
        sim.TempOf("M", 0, "yourself", false, ("A", "a1"));   // right-click Disable Temporarily replaces our entry
        var r = sw.Silence();
        Assert.True(r.Ok);
        Assert.Equal(1, Assert.Single(r.Writes).Result.Code);
        var t = sim.Temps[(C1, "M")];
        Assert.Equal((0, "yourself", "False/0/A=a1"), (t.Lock, t.Source, t.Settings.Describe()));
    }

    [Fact] // [EDGE-stop-removes-temp-7]
    public void Switcher_OverIpc_PlayerEdit_DiscardedAtStop()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"), ("B", "b1"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        sim.PlayerEdit("M", "B", "b2");
        Assert.True(sw.Silence().Ok);
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.Equal("False/0/A=Off;B=b1", sim.Saved[(C1, "M")].Describe());
    }

    [Fact] // [EDGE-stop-removes-temp-8]
    public void Switcher_OverIpc_ConflictSavedSong_ComesBack()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.Save("N", true, 0, ("X", "x1"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.Equal(new[] { "Off" }, sim.Temps[(C1, "N")].Settings.Options["X"]);
        Assert.True(sw.Silence().Ok);
        Assert.Equal("x1", ReadWithTemp(ipc, "N")!.SelectedIn("X"));
        Assert.False(sim.Temps.ContainsKey((C1, "N")));
    }

    [Fact] // [EDGE-stop-removes-temp-15]
    public void Switcher_OverIpc_LeftoverFromEarlierLoad_Removed()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.TempOf("M", PenumbraIpc.TemporaryKey, "Cue-cumber", true, ("A", "a1"));
        using var ipc = sim.Ipc();   // a fresh load: nothing written this time
        var r = new SongSwitcher(ipc).Silence();
        Assert.True(r.Ok);
        Assert.Equal(0, Assert.Single(r.Writes).Result.Code);
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
    }

    [Fact] // [EDGE-stop-removes-temp-17]
    public void Switcher_OverIpc_AllFailedStop_RemovesPartialEnable()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.TempOf("M", PenumbraIpc.TemporaryKey, "Cue-cumber", true);   // what an Enable without its option leaves
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        Assert.True(new SongSwitcher(ipc).Silence().Ok);
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.Equal(saved, sim.SavedState());
    }

    // ---- PenumbraIpc ----

    [Theory] // [AC-stop-removes-temp-7][EDGE-stop-removes-temp-2][EDGE-stop-removes-temp-11]
    [InlineData(false)]
    [InlineData(true)]
    public void Ipc_RestoreFailsOrThrows_KeptForUnload(bool throws)
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        Assert.True(new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib).Ok);
        if (throws) sim.Throws.Add(PenumbraIpc.LabelRemoveAllTemporaryModSettings);
        else sim.Codes[PenumbraIpc.LabelRemoveAllTemporaryModSettings] = 2;
        var r = ipc.RestoreSavedSettings(C1);
        Assert.Equal(throws ? -1 : 2, r.Code);
        if (throws)
        {
            var line = Assert.Single(sim.Log.Lines, l => l.Text.StartsWith("[Pickles] RemoveAllTemporaryModSettings failed:"));
            Assert.Equal("Info", line.Level);
            Assert.DoesNotContain(C1.ToString(), line.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(C1.ToString("N"), line.Text, StringComparison.OrdinalIgnoreCase);
        }
        sim.Throws.Clear();
        sim.Codes.Clear();
        int mark = sim.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();
        var removes = sim.Gate.Invocations.Skip(mark).Where(i => i.Label == PenumbraIpc.LabelRemoveAllTemporaryModSettings).ToList();
        Assert.Equal(C1, (Guid)Assert.Single(removes).Args[0]!);
        Assert.Contains(sim.Log.Lines, l => l.Text.Contains("1 of 1 OK"));
    }

    [Fact] // [EDGE-cue-issues-1]
    public void Ipc_RestoreEverywhere_AllTracked_RefusedKept()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        using var ipc = sim.Ipc();
        Assert.Equal(1, ipc.RestoreSavedSettingsEverywhere().Code);   // nothing tracked
        Assert.Empty(sim.Gate.Invocations.Where(i => i.Label == PenumbraIpc.LabelRemoveAllTemporaryModSettings));
        Assert.True(new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib).Ok);
        sim.Codes[PenumbraIpc.LabelRemoveAllTemporaryModSettings] = 19;
        Assert.Equal(19, ipc.RestoreSavedSettingsEverywhere().Code);
        Assert.True(sim.Temps.ContainsKey((C1, "M")));
        sim.Codes.Clear();
        Assert.True(ipc.RestoreSavedSettingsEverywhere().Ok);   // still tracked, so this one reaches it
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.Equal(1, ipc.RestoreSavedSettingsEverywhere().Code);
    }

    [Fact] // [EDGE-cue-issues-1]
    public void Ipc_RestoreEverywhere_OneRefused_OthersCleaned()
    {
        var sim = new PenumbraTempSim();
        sim.SaveIn(C1, "M", false, 0, ("A", "Off"));
        using var ipc = sim.Ipc();
        Assert.True(new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib).Ok);
        // A write in another collection drops the old one, so a second tracked collection has to be put in by hand.
        var tracked = (HashSet<Guid>)typeof(PenumbraIpc).GetField("written", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(ipc)!;
        tracked.Add(PenumbraTempSim.C2);
        foreach (var refused in new[] { C1, PenumbraTempSim.C2 })   // whichever comes first
        {
            tracked.UnionWith([C1, PenumbraTempSim.C2]);
            var model = sim.Gate.Respond!;
            sim.Gate.Respond = (label, a) => label == PenumbraIpc.LabelRemoveAllTemporaryModSettings && (Guid)a[0]! == refused ? 19 : model(label, a);
            Assert.Equal(19, ipc.RestoreSavedSettingsEverywhere().Code);
            Assert.Equal([refused], tracked);
            sim.Gate.Respond = model;
        }
        Assert.True(ipc.RestoreSavedSettingsEverywhere().Ok);
        Assert.Empty(tracked);
        Assert.Empty(sim.Temps);
    }

    [Fact] // [EDGE-cue-issues-36]
    public void Ipc_RestoreEverywhere_CollectionMissing_CountsAsGone()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        using var ipc = sim.Ipc();
        Assert.True(new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib).Ok);
        sim.Codes[PenumbraIpc.LabelRemoveAllTemporaryModSettings] = 2;
        Assert.True(ipc.RestoreSavedSettingsEverywhere().Ok);
        Assert.Equal(1, ipc.RestoreSavedSettingsEverywhere().Code);   // untracked
    }

    [Fact] // [AC-stop-removes-temp-7][EDGE-stop-removes-temp-4] a refused removal keeps every collection for unload
    public void Ipc_RestoreFails_AfterCollectionChange_UnloadStillRemovesOld()
    {
        var sim = new PenumbraTempSim();
        sim.SaveIn(PenumbraTempSim.C1, "M", false, 0, ("A", "Off"));
        sim.SaveIn(PenumbraTempSim.C2, "M", false, 0, ("A", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        sim.PlayerCollection = PenumbraTempSim.C2;   // the character changed collection; Stop comes before any write there
        sim.Codes[PenumbraIpc.LabelRemoveAllTemporaryModSettings] = 2;
        Assert.False(sw.Silence().Ok);   // refused: C1 isn't cleaned up or forgotten
        sim.Codes.Clear();
        int mark = sim.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();
        var removed = sim.Gate.Invocations.Skip(mark).Where(i => i.Label == PenumbraIpc.LabelRemoveAllTemporaryModSettings).Select(i => (Guid)i.Args[0]!);
        Assert.Equal(new[] { PenumbraTempSim.C1 }, removed);
        Assert.Contains(sim.Log.Lines, l => l.Text.Contains("1 of 1 OK"));
        Assert.Empty(sim.Temps);
    }

    [Fact] // [EDGE-stop-removes-temp-11]
    public void Ipc_StopThenUnload_NoCalls()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.True(sw.Silence().Ok);
        int calls = sim.Gate.Invocations.Count, lines = sim.Log.Lines.Count;
        ipc.RemoveTemporarySettings();
        // only the unconditional removal of any effect-try temporary mod (docs/design/effect-browser.md, "Trying an effect")
        Assert.Equal(PenumbraIpc.LabelRemoveTemporaryModAll, Assert.Single(sim.Gate.Invocations.Skip(calls)).Label);
        Assert.DoesNotContain(sim.Log.Lines.Skip(lines), l => l.Text.Contains("Trigger: unload"));
    }

    // ---- the engine over the fake ----

    [Fact] // [AC-stop-removes-temp-1]
    public void Engine_Stop_RestoresSaved_RedrawNextFrame_Idle()
    {
        var r = Playing(A, B);
        Assert.Equal(A, r.Selected);
        int mark = r.Pen.Calls.Count, redraws = r.Pen.Redraws;
        r.Frame(StopCmd);
        Assert.Equal(new[] { "Collection", "Restore" }, r.Pen.Calls.Skip(mark));
        Assert.Empty(r.Pen.TemporaryMods);
        Assert.Equal("Off", r.Selected);   // the seeded saved state
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Frame();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [AC-stop-removes-temp-1]
    public void Engine_NextOnLastSong_Restores()
    {
        var r = Playing(A);
        int mark = r.Pen.Calls.Count, redraws = r.Pen.Redraws;
        r.Frame(NextCmd);
        Assert.Single(r.Pen.Calls.Skip(mark), c => c == "Restore");
        r.Frame();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [AC-stop-removes-temp-2]
    public void Engine_QueueEnd_RestoresAtOnce_RedrawNextFrame()
    {
        var r = Playing(A);
        for (int i = 0; i < 2000 && !r.Engine.Stopping; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.True(r.Engine.Stopping);
        Assert.Single(r.Pen.Calls, c => c == "Restore");
        Assert.Equal("Off", r.Selected);
        int redraws = r.Pen.Redraws;
        r.Frame();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.True(r.Engine.TakeQueueEnd());
    }

    [Fact] // [AC-stop-removes-temp-2]
    public void Engine_CommandChainAllFail_RestoresAfterDelay()
    {
        var r = new EngineRig(S(A), S(B), S("c (00:01:00)"));
        r.AddAll(A, B, "c (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        r.Pen.FailSetOption[B] = 5;
        r.Pen.FailSetOption["c (00:01:00)"] = 5;
        r.Frame(NextCmd);
        for (int i = 0; i < 2000 && !r.Engine.Stopping; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.Single(r.Pen.Calls, c => c == "Restore");
        int redraws = r.Pen.Redraws;
        r.Wait(1.5);
        Assert.Equal(redraws, r.Pen.Redraws);   // a command's retries keep the autoplay delay
        r.Wait(1);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Fact] // [AC-stop-removes-temp-4]
    public void Engine_SavedSongSelected_StopStillRedraws()
    {
        var r = new EngineRig(S(A), S(B));
        r.Pen.Mods["M"] = new ModState(true, Sel(("P", B), ("Q", "Off")));
        r.AddAll(A);
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(A, r.Selected);
        int redraws = r.Pen.Redraws;
        r.Frame(StopCmd);
        Assert.Equal(B, r.Selected);   // the saved song comes back: the user's choice
        r.Frame();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Fact] // [AC-stop-removes-temp-6][EDGE-stop-removes-temp-1]
    public void Engine_Stop_NothingToRemove_StillRedraws()
    {
        var r = Playing(A, B);
        r.Pen.DropTemporary();
        int redraws = r.Pen.Redraws;
        r.Frame(StopCmd);
        r.Frame();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal((PlaybackState.Idle, (string?)null), (r.Engine.State, r.Engine.Message));
        var texts = r.Log.Lines.Select(l => l.Text).ToList();
        int removal = texts.FindIndex(t => t.Contains("Trigger: Stop button. Result: OK (1 nothing changed)."));
        int redraw = texts.FindIndex(t => t.Contains("redraw (silence). Trigger: Stop button. Result: OK."));
        Assert.True(removal >= 0 && redraw > removal, string.Join("\n", texts));
    }

    [Fact] // [AC-stop-removes-temp-7][EDGE-stop-removes-temp-2]
    public void Engine_StopRemovalFails_IdleWithMessage_NoRedraw()
    {
        var r = Playing(A, B);
        r.Pen.FailRestore = 2;
        int redraws = r.Pen.Redraws;
        r.Frame(StopCmd);
        r.Wait(5);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(Strings.Penumbra.NoCollection, r.Engine.Message);
        Assert.Equal(redraws, r.Pen.Redraws);
        var line = Assert.Single(r.Log.Lines, l => l.Text.Contains("remove Cue-cumber's temporary settings"));
        Assert.Equal("Warning", line.Level);
        Assert.Contains("failed (2 collection missing)", line.Text);
        Assert.Contains("M", r.Pen.TemporaryMods);
    }

    [Fact] // [EDGE-stop-removes-temp-3]
    public void Engine_Stop_NoCharacter_RestoresEverywhere()
    {
        var r = Playing(A, B);
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        r.Frame(StopCmd);
        Assert.Single(r.Pen.Calls, c => c == "RestoreAll");
        Assert.True(r.Engine.Stopping);
        Assert.Empty(r.Pen.TemporaryMods);
        Assert.DoesNotContain(r.Log.Lines, l => l.Level == "Warning");
    }

    [Fact] // [EDGE-stop-removes-temp-9][EDGE-stop-removes-temp-10]
    public void Engine_ClosedWindowSongEnd_ThenStop_RemovesAndRedraws()
    {
        var r = Playing(A, B);
        r.WindowOpen = false;
        r.Wait(62);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Contains("M", r.Pen.TemporaryMods);   // the song is left on
        int calls = r.Pen.Calls.Count;
        r.WindowOpen = true;
        r.Frame(StopCmd);
        r.Wait(3);
        Assert.Equal(new[] { "Collection", "Restore", "Redraw" }, r.Pen.Calls.Skip(calls));
        Assert.Empty(r.Pen.TemporaryMods);
    }

    [Fact] // [EDGE-stop-removes-temp-12]
    public void Engine_StopWhileSwitching_OneRestoreOneRedraw_NoSongStart()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B);
        r.Frame(PlayCmd);   // selected; its redraw is due next frame
        int redraws = r.Pen.Redraws;
        r.Frame(StopCmd);
        r.Wait(3);
        Assert.Single(r.Pen.Calls, c => c == "Restore");
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.False(r.Engine.TakeSongStart());
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    // ---- the controller: the On Stop emote after the removal's redraw ----

    [Fact] // [AC-stop-removes-temp-2]
    public void Controller_Stop_BowAfterRestoreRedraw()
    {
        using var r = Dancing();
        r.Emote.BusyAtStop = true;   // the emote waits for after the redraw
        int mark = r.Pen.Calls.Count;
        r.Controller.Post(StopCmd);
        r.Update();
        var after = r.Pen.Calls.Skip(mark).ToList();
        Assert.Contains("Restore", after);
        Assert.DoesNotContain("Redraw", after);   // next frame
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        r.Clock.Advance(PicklesPlayback.Emotes.StopEmote.EffectStop.TotalSeconds);
        r.Update();
        Assert.True(r.Pen.Calls.Skip(mark).ToList().IndexOf("Redraw") > after.IndexOf("Restore"));
        r.Wait(1.25);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
    }

    [Fact] // [AC-stop-removes-temp-2]
    public void Controller_QueueEnd_RestoreThenRedrawThenBow()
    {
        using var r = Dancing();
        r.Emote.BusyAtStop = true;   // the emote waits for after the redraw
        for (int i = 0; i < 2000 && !r.Snap.Playback.Stopping; i++) { r.Clock.Advance(0.25); r.Update(); }
        int restore = r.Pen.Calls.LastIndexOf("Restore");
        Assert.True(restore >= 0);
        Assert.Equal(new[] { StepDance }, r.Emote.Played);
        r.Clock.Advance(PicklesPlayback.Emotes.StopEmote.EffectStop.TotalSeconds);
        r.Update();
        Assert.True(r.Pen.Calls.LastIndexOf("Redraw") > restore);
        r.Wait(1.25);
        Assert.Equal(new[] { StepDance, Bow }, r.Emote.Played);
    }

    // ---- source and README pins ----

    [Fact] // [AC-stop-removes-temp-3]
    public void Source_NoOffOptionGone()
    {
        Assert.DoesNotContain("NoOffOption", Enum.GetNames<SwitchStage>());
        string root = RepoRoot();
        Assert.DoesNotContain("Messages.NoOffOption", File.ReadAllText(Path.Combine(root, "PicklesPlayback", "Localization", "Strings.cs")));
        foreach (var lang in new[] { "en", "de", "es", "fr", "ja", "ko", "ru", "zh" })
            Assert.DoesNotContain("Messages.NoOffOption", File.ReadAllText(Path.Combine(root, "PicklesPlayback", "Localization", lang + ".json")));
        Assert.DoesNotContain("the playlist has no Off option", File.ReadAllText(Path.Combine(root, "PicklesPlayback", "Playback", "PenumbraChangeLog.cs")));
    }

    [Fact] // [AC-stop-removes-temp-9]
    public void Readme_StopRemovesTemporarySettings()
    {
        string readme = Collapse(File.ReadAllText(Path.Combine(RepoRoot(), "README.md")));
        string[] present =
        {
            "Stop works even while Penumbra isn't ready. While a song is on, it removes Cue-cumber's temporary settings and redraws, so your saved settings come back (see Penumbra settings).",
            "When the queue runs out, it acts as if you pressed Stop: Cue-cumber's temporary settings are removed at once, with no autoplay delay, you're redrawn (half a second later if you were doing the On Play emote), and the On Stop emote runs.",
            "While a song is on, with Penumbra's mods tab on your character's collection, the mod shows as temporarily set by Cue-cumber.",
            "Changes you make in that mod's settings in Penumbra while it shows this go into Cue-cumber's temporary setting: they aren't saved, and they end when you press Stop, when the queue runs out, or when Cue-cumber unloads.",
            "Penumbra's right-click Disable Temporarily makes a temporary setting of your own instead, which stays until Penumbra restarts or the next song switch replaces it; Stop leaves it in place.",
            "Stop, and the queue running out, remove all of Cue-cumber's temporary settings in your character's collection (on the song mod, and on any playlist in another song mod it turned off), so the 'temporarily set by Cue-cumber' bar goes and your saved settings come back at the redraw.",
            "If your saved settings have a song selected, in the song mod or another song mod, that song plays after Stop's redraw. To keep Stop silent, pick Off or disable the mod in your saved settings in Penumbra.",
            "Cue-cumber builds before temporary settings enabled the mod and changed the song in your saved collection, so a song may still be selected there; those changes stay until you change them in Penumbra.",
            "A temporary setting you or another plugin had on a song mod is replaced by Cue-cumber's, and isn't restored when you press Stop or Cue-cumber unloads.",
            "After a zone change, logging out, or a song ending while the window is closed, the song stays selected until you press Stop (or use `/pickles stop`): that removes Cue-cumber's temporary settings, for songs, dances and VFX alike, and redraws you.",
            "Pressed while your character is loading, the settings go at once and the redraw follows when your character is there.",
        };
        foreach (var s in present) Assert.Contains(s, readme);
        foreach (var s in new[] { "it picks the playlist's Off option", "Off is picked and redrawn", "they end when Cue-cumber unloads",
                                  "isn't restored when Cue-cumber unloads", "Cue-cumber builds before this one" })
            Assert.DoesNotContain(s, readme);
    }

    private static string Collapse(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "README.md"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
