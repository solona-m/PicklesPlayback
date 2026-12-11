using PicklesPlayback.Emotes;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Stop's restore, Apply now, the panel's live read, the change log, and the emote re-run.</summary>
public class CueStopTests
{
    private const string RunItDown = "PA: Run It Down";
    private const ushort StepDance = 101;

    private static CueRig Played(Action<CueRig>? before = null, bool mixed = false, ModState? pickles = null)
    {
        var r = new CueRig(mixed: mixed, pickles: pickles);
        before?.Invoke(r);
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Play(0);
        Assert.Equal("Red", r.Sel("Pickles", "Flamethrower"));
        return r;
    }

    [Fact] // [AC-dances-vfx-13][EDGE-dances-vfx-74]
    public void Stop_SilenceRemovesCueTemps_NoPerModRestore_AndQueueEnd()
    {
        using (var r = Played())
        {
            int m = r.Mark();
            r.Do(new Cmd.Stop());
            var calls = r.Since(m);
            int restore = calls.IndexOf("Restore"), redraw = calls.IndexOf("Redraw");
            Assert.True(restore >= 0 && restore < redraw, string.Join(" | ", calls));
            Assert.DoesNotContain("Remove Pickles", calls);   // the collection-wide removal already took it
            Assert.Empty(r.CueWrites(m));
            Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
            Assert.False(r.Pen.Mods["Pickles"]!.Temporary);
            Assert.Empty(r.Snap.Cues.Touched);
        }
        using (var r = new CueRig())
        {
            r.Cue(2, Set("Pickles", "Flamethrower", "Red"));
            r.Play(2);
            int m = r.Mark();
            r.R.Wait(62);   // the last song ends: the queue ends and goes silent
            Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
            Assert.Contains("Restore", r.Since(m));
            Assert.DoesNotContain("Remove Pickles", r.Since(m));
            Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
        }
    }

    [Fact] // [EDGE-dances-vfx-13][EDGE-dances-vfx-76]
    public void Stop_NotReady_OrWindowClosedSongEnd_NoRestore_BaselineKept()
    {
        using (var r = Played())
        {
            r.Pen.Lookup = CollectionLookup.NoCharacter;   // no character: the collection isn't OK
            r.R.Clock.Advance(PlaybackController.RefreshInterval.TotalSeconds);
            r.R.Update();
            int m = r.Mark();
            r.Do(new Cmd.Stop());   // the silence fails at the collection: nothing removed, so nothing forgotten
            Assert.DoesNotContain("Remove Pickles", r.Since(m));
            Assert.DoesNotContain("Restore", r.Since(m));
            Assert.Empty(r.CueWrites(m));
            Assert.NotEmpty(r.Snap.Cues.Touched);
            r.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
            r.R.Clock.Advance(PlaybackController.RefreshInterval.TotalSeconds);
            r.R.Update();
            r.Play(1);
            m = r.Mark();
            r.Do(new Cmd.Stop());
            Assert.Contains("Restore", r.Since(m));   // the silence's removal drops the kept baseline without writes
            Assert.DoesNotContain("Remove Pickles", r.Since(m));
            Assert.Empty(r.CueWrites(m));
            Assert.Empty(r.Snap.Cues.Touched);
            Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));   // the values from before the first set
        }
        using (var r = Played())
        {
            r.Do(new Cmd.Next());
            r.Do(new Cmd.Next());
            r.R.WindowOpen = false;
            int m = r.Mark();
            r.R.Wait(62);
            Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
            Assert.DoesNotContain("Remove Pickles", r.Since(m));
            Assert.DoesNotContain("Restore", r.Since(m));
            Assert.NotEmpty(r.Snap.Cues.Touched);
        }
    }

    [Fact] // [EDGE-dances-vfx-57]
    public void Stop_SilenceRefused_PerModRestoreRuns_NoRedraw()
    {
        using var r = Played();
        r.Pen.FailRestore = 19;
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Contains("Remove Pickles", r.Since(m));
        Assert.DoesNotContain("Redraw", r.Since(m));
        Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
        Assert.Empty(r.Snap.Cues.Touched);
    }

    [Fact] // [EDGE-dances-vfx-58]
    public void Stop_FromInterrupted_RestoreRuns_NoRedraw()
    {
        using var r = Played();
        r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        Assert.Equal(PlaybackState.Interrupted, r.C.Engine.State);
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Contains("Remove Pickles", r.Since(m));
        Assert.DoesNotContain("Restore", r.Since(m));   // no collection-wide removal on this stop
        Assert.DoesNotContain("Redraw", r.Since(m));
        Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
    }

    [Fact] // [EDGE-dances-vfx-58][EDGE-dances-vfx-49]
    public void Stop_FromInterrupted_RestoreRefused_WarningShown()
    {
        using var r = Played();
        r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        Assert.Equal(PlaybackState.Interrupted, r.C.Engine.State);
        r.Pen.RemovalOverride["Pickles"] = TempRemoval.Failed;
        r.Pen.FailSetOptions["Pickles"] = 2;
        r.Do(new Cmd.Stop());
        Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
        Assert.Contains(r.Snap.Playback.Warnings, w => w.Contains("Pickles"));
        Assert.NotEmpty(r.Snap.Cues.Touched);
    }

    [Fact] // [EDGE-dances-vfx-63][EDGE-dances-vfx-74] SavedSettingsBack with an empty baseline: no IPC either
    public void Restore_EmptyBaseline_ZeroIpc_InterruptedStopPinKept()
    {
        using var r = new CueRig();
        r.Play(0);   // no cues anywhere
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.DoesNotContain(r.Since(m), c => c.Contains("Pickles"));
        // Stop from Interrupted with nothing written: the existing no-IPC stop holds.
        r.Play(0);
        r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        m = r.Mark();
        r.C.Post(new Cmd.Stop());
        r.R.Update();
        Assert.DoesNotContain(r.Since(m), c => c.StartsWith("Set", StringComparison.Ordinal) || c.StartsWith("Remove", StringComparison.Ordinal) || c == "Redraw");
    }

    [Fact] // [EDGE-dances-vfx-15][EDGE-dances-vfx-74]
    public void Stop_TemporaryAtBaseline_SilenceOk_NoWriteBack()
    {
        var temp = new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["Dances"] = new[] { "NoiraXIV: Maitake" }, ["Flamethrower"] = new[] { "Blue" } }, true);
        using var r = Played(pickles: temp);
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Contains("Restore", r.Since(m));
        Assert.DoesNotContain("Remove Pickles", r.Since(m));
        Assert.Empty(r.CueWrites(m));   // writing it back would only put a Cue-cumber setting back
        Assert.Empty(r.Snap.Cues.Touched);
    }

    [Fact] // [EDGE-dances-vfx-15]
    public void Stop_TemporaryAtBaseline_SilenceRefused_WritesValues()
    {
        var temp = new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["Dances"] = new[] { "NoiraXIV: Maitake" }, ["Flamethrower"] = new[] { "Blue" } }, true);
        using var r = Played(pickles: temp);
        r.Pen.FailRestore = 19;
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.DoesNotContain("Remove Pickles", r.Since(m));
        Assert.Equal("SetOptions Pickles Flamethrower=Blue enabled=True", Assert.Single(r.CueWrites(m)));
        Assert.True(r.Since(m).IndexOf("Query Pickles") < r.Since(m).FindIndex(c => c.StartsWith("SetOptions Pickles", StringComparison.Ordinal)));
        Assert.Contains(r.R.Log.Lines, l => l.Text.Contains("(back as before Play)"));
    }

    [Fact] // [AC-dances-vfx-13][EDGE-dances-vfx-80]
    public void PerModRestore_WriteBack_OtherSourceTookOver_LeftAlone()
    {
        // Refused silence: a mod with a temporary setting at baseline, which another source has replaced since.
        var temp = new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["Dances"] = new[] { "NoiraXIV: Maitake" }, ["Flamethrower"] = new[] { "Blue" } }, true);
        using (var r = Played(pickles: temp))
        {
            r.Pen.FailRestore = 19;
            r.Pen.TempSource["Pickles"] = "Other";
            int m = r.Mark();
            r.Do(new Cmd.Stop());
            Assert.Contains("Query Pickles", r.Since(m));
            Assert.Empty(r.CueWrites(m));
            Assert.Equal("Other", r.Pen.TempSource["Pickles"]);
            Assert.Single(r.R.Log.Lines, l => l.Text.Contains("mod \"Pickles\" left as is: its temporary setting isn't Cue-cumber's"));
            Assert.Empty(r.Snap.Cues.Touched);
        }
        // Stop from Interrupted: a song mod that's also a cue mod, which the player set temporarily themselves.
        using (var r = new CueRig(mixed: true))
        {
            r.Cue(0, Set("Mixed", "VFX Options", "Lasers"));
            r.Play(0);
            r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
            r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
            r.R.Update();
            r.Pen.NextStatus = PenumbraStatus.Available;
            r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
            r.R.Update();
            r.Pen.TempSource["Mixed"] = "Penumbra";
            int m = r.Mark();
            r.Do(new Cmd.Stop());
            Assert.Contains("Query Mixed", r.Since(m));
            Assert.DoesNotContain(r.Since(m), c => c.StartsWith("SetOptions Mixed", StringComparison.Ordinal));
            Assert.Equal("Penumbra", r.Pen.TempSource["Mixed"]);
        }
    }

    [Fact] // [EDGE-dances-vfx-80]
    public void PerModRestore_OwnershipQueryFails_WarnsAndKeepsBaseline()
    {
        var temp = new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["Dances"] = new[] { "NoiraXIV: Maitake" }, ["Flamethrower"] = new[] { "Blue" } }, true);
        using var r = Played(pickles: temp);
        r.Pen.FailRestore = 19;
        r.Pen.QueryFails.Add("Pickles");
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Empty(r.CueWrites(m));   // no write without knowing whose setting it is
        Assert.Contains(r.Snap.Playback.Warnings, w => w.Contains("Pickles"));
        Assert.NotEmpty(r.Snap.Cues.Touched);
    }

    [Fact] // [EDGE-dances-vfx-48]
    public void Stop_SilenceRefused_NotOurs_SkippedAndLogged()
    {
        using var r = Played();
        r.Pen.FailRestore = 19;
        r.Pen.RemovalOverride["Pickles"] = TempRemoval.NotOurs;
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Empty(r.CueWrites(m));
        Assert.Single(r.R.Log.Lines, l => l.Text.Contains("mod \"Pickles\" left as is: its temporary setting isn't Cue-cumber's"));
        Assert.Empty(r.Snap.Cues.Touched);
    }

    [Fact] // [EDGE-dances-vfx-49][EDGE-dances-vfx-69]
    public void Stop_SilenceRefused_RemoveFails_FallbackValues_LineSaysFallback()
    {
        using var r = Played();
        r.Pen.FailRestore = 19;
        r.Pen.RemovalOverride["Pickles"] = TempRemoval.Failed;
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Equal("SetOptions Pickles Flamethrower=Off enabled=True", Assert.Single(r.CueWrites(m)));
        var calls = r.Since(m);
        Assert.True(calls.IndexOf("Query Pickles") >= 0 && calls.IndexOf("Query Pickles") < calls.FindIndex(c => c.StartsWith("SetOptions Pickles", StringComparison.Ordinal)));
        Assert.Contains(r.R.Log.Lines, l => l.Text.Contains("groups \"Flamethrower\" -> \"Off\" (fallback)"));
        Assert.Contains(r.R.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("remove Cue-cumber's temporary setting on mod \"Pickles\""));
    }

    [Fact] // [EDGE-dances-vfx-80][EDGE-dances-vfx-49]
    public void PerModRestore_FallbackQueryFails_NoWrite_WarnsAndKeepsBaseline()
    {
        using var r = Played();
        r.Pen.FailRestore = 19;
        r.Pen.RemovalOverride["Pickles"] = TempRemoval.Failed;
        r.Pen.QueryFails.Add("Pickles");
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Empty(r.CueWrites(m));
        Assert.Contains(r.Snap.Playback.Warnings, w => w.Contains("Pickles"));
        Assert.NotEmpty(r.Snap.Cues.Touched);
        Assert.DoesNotContain(r.R.Log.Lines, l => l.Text.Contains("(fallback)"));
    }

    [Fact] // [EDGE-dances-vfx-81]
    public void PerModRestore_NoTempLeft_NoWrite_NoNewSetting()
    {
        var temp = new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["Dances"] = new[] { "NoiraXIV: Maitake" }, ["Flamethrower"] = new[] { "Blue" } }, true);
        using var r = new CueRig(mixed: true, pickles: temp);
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"), Set("Mixed", "VFX Options", "Lasers"));
        r.Play(0);
        r.Pen.FailRestore = 19;   // a Stop that removes nothing
        r.Pen.TempSource.Remove("Pickles");   // the player clicked the bar
        r.Pen.ForgetSongWrite("Mixed");       // Penumbra reloaded the mod
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        var calls = r.Since(m);
        Assert.Contains("Query Pickles", calls);
        Assert.Contains("Query Mixed", calls);
        Assert.Empty(r.CueWrites(m));
        Assert.Empty(r.Snap.Cues.Touched);
        Assert.False(r.Pen.TempSource.ContainsKey("Pickles"));
        Assert.False(r.Pen.TempSource.ContainsKey("Mixed"));
    }

    [Fact] // [AC-dances-vfx-13][EDGE-dances-vfx-49][EDGE-dances-vfx-76][EDGE-dances-vfx-79]
    public void Stop_RestoreRefused_WarnsAndKeepsBaseline_NextStopSilenceClears()
    {
        using var r = Played();
        r.Pen.FailRestore = 19;
        r.Pen.RemovalOverride["Pickles"] = TempRemoval.Failed;
        r.Pen.FailSetOptions["Pickles"] = 2;
        r.Do(new Cmd.Stop());
        r.R.Update(2);
        Assert.Equal(PlaybackState.Idle, r.C.Engine.State);   // still shown after the stop's redraw went idle
        Assert.NotEmpty(r.Snap.Playback.Warnings);   // the DJ sees it
        Assert.Contains(r.Snap.Playback.Warnings, w => w.Contains("Pickles"));
        Assert.NotEmpty(r.Snap.Cues.Touched);   // kept: what was there before Play isn't forgotten
        // Penumbra answers again: the next Play and Stop take it back to the saved value, not the leftover Red.
        r.Pen.FailRestore = null;
        r.Pen.RemovalOverride.Clear();
        r.Pen.FailSetOptions.Clear();
        r.Play(0);
        Assert.Empty(r.Snap.Playback.Warnings);   // the refusal's warning lasts until the next Play
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Contains("Restore", r.Since(m));
        Assert.DoesNotContain("Remove Pickles", r.Since(m));
        Assert.Empty(r.CueWrites(m));
        Assert.Empty(r.Snap.Cues.Touched);
        Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
        Assert.Empty(r.Snap.Playback.Warnings);
    }

    [Fact] // [EDGE-dances-vfx-16]
    public void CollectionChange_DropsWithoutWrites_Recaptures()
    {
        using var r = Played();
        var other = new Guid("99999999-2222-3333-4444-555555555555");
        r.Pen.Lookup = CollectionLookup.Found(other);
        r.Cue(1, Set("Pickles", "Snow", "Heavy"));
        int m = r.Mark();
        r.Do(new Cmd.Next());
        // The old collection's baseline is dropped (no write there); the new write recaptures in the new collection.
        Assert.Single(r.CueWrites(m));
        Assert.Equal(new[] { "Snow" }, r.Snap.Cues.Touched.Select(t => t.Group).OrderBy(x => x));
    }

    [Fact] // [EDGE-dances-vfx-43]
    public void Stop_UntickedCueModMidSet_StillRestored()
    {
        using (var r = Played())
        {
            r.C.Post(new Edit.SetCueMods(Array.Empty<string>()));
            r.R.Update(3);
            Assert.True(r.Snap.Cues.Catalog.IsEmpty);
            int m = r.Mark();
            r.Do(new Cmd.Stop());
            Assert.Contains("Restore", r.Since(m));
            Assert.DoesNotContain("Remove Pickles", r.Since(m));
            Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
            Assert.Empty(r.Snap.Cues.Touched);
        }
        using (var r = Played())   // Stop from Interrupted: the per-mod restore still covers it
        {
            r.C.Post(new Edit.SetCueMods(Array.Empty<string>()));
            r.R.Update(3);
            r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
            r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
            r.R.Update();
            r.Pen.NextStatus = PenumbraStatus.Available;
            r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
            r.R.Update();
            Assert.Equal(PlaybackState.Interrupted, r.C.Engine.State);
            int m = r.Mark();
            r.Do(new Cmd.Stop());
            Assert.Contains("Remove Pickles", r.Since(m));
            Assert.DoesNotContain("Restore", r.Since(m));
            Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
        }
    }

    [Fact] // [EDGE-dances-vfx-74]
    public void Stop_SilenceOk_SavedSettingsBack_NoPerModCalls_AllBaselineKinds()
    {
        var temp = new ModState(true, new Dictionary<string, IReadOnlyList<string>> { ["Dances"] = new[] { "NoiraXIV: Maitake" }, ["Flamethrower"] = new[] { "Blue" } }, true);
        using var r = new CueRig(mixed: true, pickles: temp);
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"), Set("Mixed", "VFX Options", "Lasers"));   // a temporary-at-baseline mod and a song mod
        r.Play(0);
        Assert.Contains(r.Snap.Cues.Touched, t => t.Mod == "Mixed");
        int version = r.Snap.Cues.Version;
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        var calls = r.Since(m);
        Assert.Equal(new[] { "Restore" }, calls.Where(FakePenumbra.IsPenumbraWrite));
        Assert.DoesNotContain(calls, c => c.StartsWith("Remove ", StringComparison.Ordinal) || c.StartsWith("SetOptions ", StringComparison.Ordinal));
        Assert.Empty(r.Snap.Cues.Touched);
        Assert.NotEqual(version, r.Snap.Cues.Version);
        Assert.True(calls.LastIndexOf("Read Pickles") > calls.IndexOf("Restore"));   // the panel's values read again
    }

    [Theory] // [AC-dances-vfx-13][EDGE-dances-vfx-77]
    [InlineData("Stop")]
    [InlineData("NextOnLast")]
    [InlineData("QueueEnd")]
    [InlineData("AllFailed")]
    public void SilenceTriggers_NonEmptyBaseline_NoPerModWrites_BaselineForgotten(string trigger)
    {
        using var r = new CueRig();
        int at = trigger is "Stop" or "AllFailed" ? 0 : 2;
        r.Cue(at, Set("Pickles", "Flamethrower", "Red"));
        r.Play(at);
        Assert.NotEmpty(r.Snap.Cues.Touched);
        int m = r.Mark();
        switch (trigger)
        {
            case "Stop": r.Do(new Cmd.Stop()); break;
            case "NextOnLast": r.Do(new Cmd.Next()); break;
            case "QueueEnd": r.R.Wait(62); break;
            case "AllFailed":
                r.Pen.FailSetOption[CueRig.Songs[1]] = 5;
                r.Pen.FailSetOption[CueRig.Songs[2]] = 5;
                r.Do(new Cmd.Next());
                r.R.Wait(5);
                Assert.Equal(Messages.AllFailed, r.Snap.Playback.Message);
                break;
        }
        r.R.Update(2);
        var calls = r.Since(m);
        Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
        Assert.Contains("Restore", calls);
        Assert.DoesNotContain(calls, c => c.StartsWith("Remove ", StringComparison.Ordinal) || c.StartsWith("SetOptions ", StringComparison.Ordinal));
        Assert.Empty(r.Snap.Cues.Touched);
        Assert.Equal("Off", r.Sel("Pickles", "Flamethrower"));
    }

    [Fact] // [EDGE-dances-vfx-78]
    public void Stop_FromInterrupted_NoCharacter_ZeroWrites_BaselineKept()
    {
        using var r = Played();
        r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        Assert.Equal(PlaybackState.Interrupted, r.C.Engine.State);
        r.Pen.Lookup = CollectionLookup.NoCharacter;   // logged out
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
        Assert.DoesNotContain(r.Since(m), FakePenumbra.IsPenumbraWrite);
        Assert.DoesNotContain(r.Since(m), c => c.StartsWith("Remove ", StringComparison.Ordinal) || c.StartsWith("SetOptions ", StringComparison.Ordinal));
        Assert.NotEmpty(r.Snap.Cues.Touched);   // dances & VFX stay as the last song set them (README Limits)
        Assert.Equal("Red", r.Sel("Pickles", "Flamethrower"));
    }

    [Fact] // [EDGE-dances-vfx-75]
    public void Stop_OtherSourceTempAfterOurWrite_Untouched()
    {
        using var r = Played();
        r.Pen.TempSource["Pickles"] = "Other";   // another plugin set it after Cue-cumber's write
        var before = r.Pen.Mods["Pickles"];
        int m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.DoesNotContain("Remove Pickles", r.Since(m));
        Assert.Empty(r.CueWrites(m));
        Assert.Same(before, r.Pen.Mods["Pickles"]);
    }

    [Fact] // [EDGE-dances-vfx-35]
    public void Apply_AfterPenumbraDroppedTemp_ReappliesDiff()
    {
        using var r = Played();
        r.Pen.Mods["Pickles"] = On(("Dances", new[] { "NoiraXIV: Maitake" }), ("Flamethrower", new[] { "Off" }));   // Penumbra reloaded the mod
        int m = r.Mark();
        r.Do(new Cmd.Next());   // #2 has no cue: the carried Red is written again
        Assert.Equal("SetOptions Pickles Flamethrower=Red", Assert.Single(r.CueWrites(m)));
    }

    [Fact] // [AC-dances-vfx-7][EDGE-dances-vfx-28][EDGE-dances-vfx-34][EDGE-dances-vfx-55]
    public void ApplyCueNow_PlayingEntryOnly_WritesThenRedraws_ElapsedRestartsAtRedraw()
    {
        using var r = Played();
        r.R.Wait(20);
        int m = r.Mark();
        r.Cue(0, Set("Pickles", "Flamethrower", "Blue"));   // the playing entry: nothing until Apply now
        Assert.Empty(r.CueWrites(m));
        r.C.Post(new Edit.ApplyCueNow(r.Id(1)));            // not the playing entry
        r.R.Update();
        Assert.Empty(r.CueWrites(m));
        Assert.Equal(Messages.NothingToApply, r.Snap.EditMessage);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update();
        Assert.Equal("SetOptions Pickles Flamethrower=Blue", Assert.Single(r.CueWrites(m)));
        var calls = r.Since(m);
        Assert.Equal(1, calls.Count(c => c == "Redraw"));   // after the write, in the frame's tick
        Assert.True(calls.IndexOf("SetOptions Pickles Flamethrower=Blue") < calls.IndexOf("Redraw"));
        r.R.Update();
        Assert.Equal(1, r.Since(m).Count(c => c == "Redraw"));
        Assert.True(r.C.Engine.Snapshot().Elapsed < TimeSpan.FromSeconds(1));
        Assert.Contains(r.R.Log.Lines, l => l.Text.Contains("Trigger: Apply now button"));
        r.R.Wait(58);
        Assert.Equal(r.Id(0), r.C.Engine.CurrentEntryId);   // timed from the redraw, not from the song's start
        r.R.Wait(3);
        Assert.Equal(r.Id(1), r.C.Engine.CurrentEntryId);
        // Penumbra not OK: ignored.
        r.Cue(1, Set("Pickles", "Flamethrower", "Green"));
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        r.R.Clock.Advance(PlaybackController.RefreshInterval.TotalSeconds);
        r.R.Update();
        m = r.Mark();
        r.C.Post(new Edit.ApplyCueNow(r.Id(1)));
        r.R.Update(2);
        Assert.Empty(r.CueWrites(m));
    }

    [Fact] // [EDGE-dances-vfx-64]
    public void ApplyCueNow_NoDiff_NoWriteNoRedraw_StatusShown()
    {
        using var r = Played();
        int m = r.Mark();
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        Assert.Empty(r.CueWrites(m));
        Assert.DoesNotContain("Redraw", r.Since(m));
        Assert.Equal(Messages.NothingToApply, r.Snap.EditMessage);
    }

    [Fact] // [AC-dances-vfx-7][EDGE-dances-vfx-64]
    public void ApplyCueNow_WriteRefused_WarningNotNothingToChange_NoRedraw()
    {
        using var r = Played();
        r.Cue(0, Set("Pickles", "Flamethrower", "Blue"));
        r.Pen.FailSetOptions["Pickles"] = 19;   // Penumbra refuses
        int m = r.Mark();
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        Assert.DoesNotContain("Redraw", r.Since(m));
        Assert.NotEqual(Messages.NothingToApply, r.Snap.EditMessage);
        Assert.NotEmpty(r.Snap.Playback.Warnings);
        // A failed read: no write was tried, but it isn't "nothing to change" either.
        r.Pen.FailSetOptions.Clear();
        r.Pen.FailRead["Pickles"] = 2;
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        Assert.DoesNotContain("Redraw", r.Since(m));
        Assert.NotEqual(Messages.NothingToApply, r.Snap.EditMessage);
    }

    [Fact] // [EDGE-dances-vfx-65]
    public void PendingCueRedraw_ClearedByAttemptOrSilence()
    {
        using var r = Played();
        r.Cue(0, Set("Pickles", "Flamethrower", "Blue"));
        int m = r.Mark();
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.C.Post(new Cmd.Next());
        r.R.Update(3);
        Assert.Equal(1, r.Since(m).Count(c => c == "Redraw"));   // the next song's, not Apply now's
        r.Cue(1, Set("Pickles", "Flamethrower", "Green"));
        m = r.Mark();
        r.C.Post(new Edit.ApplyCueNow(r.Id(1)));
        r.C.Post(new Cmd.Stop());
        r.R.Update(3);
        Assert.Equal(1, r.Since(m).Count(c => c == "Redraw"));   // the silence's
        Assert.False(r.C.Engine.TakeCueRedraw());
    }

    [Fact] // [EDGE-dances-vfx-52]
    public void RefreshLive_OnlyWithWindowOpenAndCueMods()
    {
        using var r = new CueRig();
        r.R.WindowOpen = false;
        int m = r.Mark();
        r.R.Wait(PlaybackController.RefreshInterval.TotalSeconds * 2 + 1);
        Assert.DoesNotContain("Read Pickles", r.Since(m));
        r.R.WindowOpen = true;
        r.Pen.Mods["Pickles"] = On(("Dances", new[] { RunItDown }));
        r.R.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        Assert.Contains("Read Pickles", r.Since(m));
        Assert.Equal(new[] { RunItDown }, r.Snap.Cues.Live.Get("Pickles", "Dances"));
        // No ticked mods: no reads.
        r.C.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.R.Update(3);
        m = r.Mark();
        r.R.Wait(PlaybackController.RefreshInterval.TotalSeconds * 2 + 1);
        Assert.DoesNotContain("Read Pickles", r.Since(m));
    }

    [Fact] // [AC-dances-vfx-12]
    public void ChangeLog_CuedRestoredNotOursFallbackSkipLines_PathsStripped_NoCollectionId()
    {
        using var r = new CueRig();
        r.Cue(0, Set("Pickles", "Dances", RunItDown), Set("Pickles", "Flamethrower", "Red"), Set("Pickles", "Lasers", "x"));
        r.Play(0);
        r.Do(new Cmd.Stop());
        var lines = r.R.Log.Lines.Select(l => l.Text).ToList();
        Assert.Contains(lines, l => l.Contains("mod \"Pickles\" groups \"Dances\" -> \"PA: Run It Down\"; \"Flamethrower\" -> \"Red\"")
                                    && l.Contains("Trigger: Play"));
        Assert.Contains(lines, l => l.Contains("cue change for \"a (00:01:00)\" skipped: group \"Lasers\" in mod \"Pickles\": the group is gone"));
        Assert.Contains(lines, l => l.Contains("remove Cue-cumber's temporary settings in the character's collection"));   // Stop's one removal
        Assert.DoesNotContain(lines, l => l.Contains("on mod \"Pickles\""));   // no per-mod restore after it
        // A set ending in a Stop from Interrupted: the per-mod restore's line.
        r.Play(0);
        r.Pen.NextStatus = PenumbraStatus.ModsDisabled;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        r.Pen.NextStatus = PenumbraStatus.Available;
        r.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        r.R.Update();
        r.Do(new Cmd.Stop());
        lines = r.R.Log.Lines.Select(l => l.Text).ToList();
        Assert.Contains(lines, l => l.Contains("remove Cue-cumber's temporary setting on mod \"Pickles\"") && l.Contains("Result: OK"));
        Assert.All(lines, l => Assert.DoesNotContain(FakePenumbra.Collection.ToString(), l, StringComparison.OrdinalIgnoreCase));
        Assert.All(lines, l => Assert.DoesNotContain(r.R.Mods.Root, l, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- emote

    private static CueRig EmoteRig(Action<CueRig>? setup = null)
    {
        var r = new CueRig();
        r.R.Config.StopEmoteEnabled = false;
        setup?.Invoke(r);
        r.Cue(1, Set("Pickles", "Dances", RunItDown));
        return r;
    }

    [Fact] // [AC-dances-vfx-14][EDGE-dances-vfx-33][AC-dance-loops-1][AC-dance-loops-2][AC-dance-loops-3][EDGE-dance-loops-7][EDGE-dance-loops-10]
    public void DanceChange_RestartsOnPlayEmoteLoop_NoSecondPlay()
    {
        using (var r = EmoteRig())
        {
            r.Play(0);
            r.R.Wait(2);
            Assert.Equal(new[] { StepDance }, r.R.Emote.Played);
            int unlocks = r.R.Emote.UnlockCalls, cans = r.R.Emote.CanPlayCalls;
            r.Do(new Cmd.Next());   // the dance changes: the loop restarts after the redraw
            r.R.Wait(0.5);
            Assert.Empty(r.R.Emote.Restarted);   // not before it settles
            r.R.Wait(1);
            Assert.Equal(new[] { (StepDance, (ushort)1101) }, r.R.Emote.Restarted);
            Assert.Single(r.R.Emote.Played);   // the full emote isn't run again: no intro, nothing sent
            Assert.Equal((unlocks, cans), (r.R.Emote.UnlockCalls, r.R.Emote.CanPlayCalls));
            r.Do(new Cmd.Next());   // no dance change at #3
            r.R.Wait(2);
            Assert.Single(r.R.Emote.Restarted);
            Assert.Single(r.R.Emote.Played);
        }
        // Play from stop on a dance-change song: the full emote once, no restart.
        using (var r = EmoteRig())
        {
            r.Play(1);
            r.R.Wait(3);
            Assert.Single(r.R.Emote.Played);
            Assert.Empty(r.R.Emote.Restarted);
        }
        // The setting off: no restart.
        using (var r = EmoteRig(x => x.R.Config.CueRerunEmote = false))
        {
            r.Play(0);
            r.R.Wait(2);
            r.Do(new Cmd.Next());
            r.R.Wait(2);
            Assert.Single(r.R.Emote.Played);
            Assert.Empty(r.R.Emote.Restarted);
        }
        // The emote isn't running any more (the DJ moved): no restart.
        using (var r = EmoteRig())
        {
            r.Play(0);
            r.R.Wait(2);
            r.R.Emote.StillDoing = false;
            r.Do(new Cmd.Next());
            r.R.Wait(2);
            Assert.Single(r.R.Emote.Played);
            Assert.Equal(0, r.R.Emote.RestartCalls);
        }
        // After Stop: nothing Cue-cumber started is running, so a later dance change has nothing to restart.
        using (var r = EmoteRig())
        {
            r.Play(0);
            r.R.Wait(2);
            r.Do(new Cmd.Stop());
            r.R.Emote.Played.Clear();
            r.R.Config.PlayEmoteEnabled = false;
            r.Play(0);
            r.R.Wait(2);
            r.Do(new Cmd.Next());
            r.R.Wait(2);
            Assert.Empty(r.R.Emote.Played);
            Assert.Equal(0, r.R.Emote.RestartCalls);
        }
    }

    [Fact] // [EDGE-dances-vfx-53][AC-dance-loops-6][EDGE-dance-loops-2]
    public void Rerun_FailsToStart_StopStillHandsOver()
    {
        using var r = EmoteRig();
        r.Play(0);
        r.R.Wait(2);
        r.R.Emote.RestartResult = false;
        r.Do(new Cmd.Next());
        r.R.Wait(2);
        Assert.Equal(1, r.R.Emote.RestartCalls);
        Assert.Equal(1, r.R.Emote.PlayCalls);
        Assert.Contains(r.R.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("loop didn't restart"));
        r.Do(new Cmd.Stop(), 1);
        Assert.Equal(new[] { StepDance }, r.R.Emote.Stopped);
    }

    [Fact] // [AC-dance-loops-6]
    public void Restart_Succeeds_StopAndQueueEndStillHandOver()
    {
        using (var r = EmoteRig())
        {
            r.Play(0);
            r.R.Wait(2);
            r.Do(new Cmd.Next());
            r.R.Wait(2);
            Assert.Single(r.R.Emote.Restarted);
            r.Do(new Cmd.Stop(), 1);
            Assert.Equal(new[] { StepDance }, r.R.Emote.Stopped);
        }
        // The queue's end after the restart: the same hand-over.
        using (var r = EmoteRig())
        {
            r.Play(0);
            r.R.Wait(2);
            r.Do(new Cmd.Next());
            r.R.Wait(2);
            Assert.Single(r.R.Emote.Restarted);
            r.Do(new Cmd.Next());   // to #3, the last song
            for (int i = 0; i < 2000 && !r.R.Snap.Playback.Stopping; i++) r.R.Wait(0.25);   // #3 plays out: the queue runs out
            Assert.True(r.R.Snap.Playback.Stopping);
            r.R.Wait(1);
            Assert.Equal(new[] { StepDance }, r.R.Emote.Stopped);
        }
    }

    [Fact] // [AC-dance-loops-5]
    public void DanceChange_LoopRestartThenExpressionLaterFrame()
    {
        const ushort Smile = 70;
        var catalog = EmoteCatalog.Build(
            new[] { new EmoteRow(Smile, "Smile", "/smile", 3), new EmoteRow(StepDance, "Step Dance", "/stepdance", 2, LoopTimelineId: 1101) },
            new (uint, IReadOnlyList<string>)[] { (Smile, new[] { "/smile" }), (StepDance, new[] { "/stepdance" }) });
        var r = new CueRig(emotes: catalog);
        r.R.Config.StopEmoteEnabled = false;
        r.Cue(1, Set("Pickles", "Dances", RunItDown));
        using (r)
        {
            r.Play(0);
            r.R.Wait(3);
            int smiles = r.R.Emote.Played.Count(p => p == Smile);
            Assert.Equal(1, smiles);
            r.Do(new Cmd.Next());
            int restartFrame = -1, smileFrame = -1;
            for (int f = 0; f < 40; f++)
            {
                r.R.Wait(0.1, 0.1);
                if (restartFrame < 0 && r.R.Emote.Restarted.Count == 1) restartFrame = f;
                if (smileFrame < 0 && r.R.Emote.Played.Count(p => p == Smile) == smiles + 1) smileFrame = f;
            }
            Assert.True(restartFrame >= 0 && smileFrame > restartFrame, $"restart {restartFrame}, smile {smileFrame}");
        }
    }
}
