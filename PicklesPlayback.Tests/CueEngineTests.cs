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

/// <summary>A controller with the song mod, the Pickles pack ticked, and optionally the mixed song mod (dances + VFX).</summary>
internal sealed class CueRig : IDisposable
{
    public readonly ControllerRig R;
    public FakePenumbra Pen => R.Pen;
    public PlaybackController C => R.Controller;
    public static readonly string[] Songs = { "a (00:01:00)", "b (00:01:00)", "c (00:01:00)" };

    public CueRig(bool mixed = false, bool mixedOn = true, ModState? pickles = null, FakeSeekFiles? seeks = null, EmoteCatalog? emotes = null,
                  ISongEmitter? emitter = null, Action<ControllerRig>? setup = null)
    {
        R = CueControllerTests.PicklesRig();
        R.Seeks = seeks;
        if (emitter != null)
        {
            // The song swap on (SongSwapCueTests): Penumbra resolves the song path to the cut, else the selected song's file.
            R.SongEmitter = emitter;
            R.Config.ExperimentalSongSwap = true;
            Pen.Resolver = p =>
            {
                if (p != SwapSongs.GamePath) return p;
                if (Pen.SeekMods.TryGetValue(FakePenumbra.Collection, out var cut) && cut.TryGetValue(p, out var f)) return f;
                return Pen.Selected("Muzik", "Love") is { Length: > 3 } s ? Path.GetFullPath(Path.Combine(R.Mods.Root, "Muzik", s[..1] + ".scd")) : p;
            };
        }
        if (emotes != null) R.Emotes = emotes;
        R.Config.SongModDirectories.Add("Muzik");
        R.Config.SongModsChosen = true;
        Pen.Mods["Pickles"] = pickles ?? On(("Dances", new[] { "NoiraXIV: Maitake" }), ("Flamethrower", new[] { "Off" }));
        if (mixed)
        {
            CueModCatalogTests.WriteMixed(R.Mods);
            Pen.List!["Mixed"] = "other dj mod";
            R.Config.SongModDirectories.Add("Mixed");
            R.Config.CueMods.Add(new CueModData { ModDirectory = "Mixed" });
            if (mixedOn) Pen.Mods["Mixed"] = On(("Songs", new[] { "Off" }), ("Dance Animations", new[] { "Hips" }));
        }
        setup?.Invoke(R);
        R.Start();
        R.Add(Songs);
        R.Update();
    }

    public Guid Id(int i) => C.Queue.Entries[i].EntryId;

    public void Cue(int i, params CueChange[] changes)
    {
        C.Post(new Edit.EditCue(new[] { Id(i) }, new CueEdit.Replace(new Cue(changes))));
        R.Update();
    }

    /// <summary>Play on a row: the switch this frame, its redraw the next.</summary>
    public void Play(int i)
    {
        C.Post(new Cmd.Play(Id(i)));
        R.Update(2);
    }

    public void Do(Cmd cmd, int frames = 2)
    {
        C.Post(cmd);
        R.Update(frames);
    }

    public int Mark() => Pen.Calls.Count;
    public List<string> Since(int mark) => Pen.Calls.Skip(mark).ToList();
    public List<string> CueWrites(int mark) => Since(mark).Where(c => c.StartsWith("SetOptions", StringComparison.Ordinal)).ToList();
    public string? Sel(string mod, string group) => Pen.Mods.TryGetValue(mod, out var s) && s != null && s.Selected.TryGetValue(group, out var v) ? string.Join(",", v) : null;
    public ControllerSnapshot Snap => C.Snapshot;
    public void Dispose() => R.Dispose();
}

public class CueEngineTests
{
    private const string RunItDown = "PA: Run It Down";

    [Fact] // [AC-dances-vfx-12]
    public void Apply_WritesOnlyDiffs_OneWritePerMod_BeforeRedraw()
    {
        using var r = new CueRig();
        r.Cue(0, Set("Pickles", "Dances", RunItDown), Set("Pickles", "Flamethrower", "Red"), Set("Pickles", "Snow", "Off"));
        int m = r.Mark();
        r.C.Post(new Cmd.Play(r.Id(0)));
        r.R.Update();
        var calls = r.Since(m);
        var write = Assert.Single(r.CueWrites(m));
        // Snow is Off already (its default): only the two that differ, in one write, after the song and before the redraw.
        Assert.Equal("SetOptions Pickles Dances=PA: Run It Down;Flamethrower=Red", write);
        Assert.True(calls.IndexOf("Set Muzik/Love=a (00:01:00)") < calls.IndexOf(write));
        Assert.DoesNotContain("Redraw", calls);
        r.R.Update();
        Assert.Equal(1, r.Since(m).Count(c => c == "Redraw"));
        Assert.Equal(RunItDown, r.Sel("Pickles", "Dances"));
    }

    [Fact] // [EDGE-dances-vfx-8]
    public void Apply_TargetEqualsCurrent_NoWrite()
    {
        using var r = new CueRig();
        r.Cue(0, Set("Pickles", "Dances", "NoiraXIV: Maitake"), Set("Pickles", "Flamethrower", "Off"));
        int m = r.Mark();
        r.Play(0);
        Assert.Empty(r.CueWrites(m));
        Assert.Empty(r.C.Engine.Snapshot().Warnings);
    }

    [Fact] // [EDGE-dances-vfx-9]
    public void Apply_DisabledCueMod_EnabledByValueWithFiles_StopSilenceRemoves()
    {
        using var r = new CueRig(pickles: new ModState(false, new Dictionary<string, IReadOnlyList<string>>()));
        r.Pen.Mods.Remove("Pickles");   // no settings in the collection: disabled
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        int m = r.Mark();
        r.Play(0);
        Assert.Equal("SetOptions Pickles Flamethrower=Red enabled=True", Assert.Single(r.CueWrites(m)));
        m = r.Mark();
        r.Do(new Cmd.Stop());
        Assert.Contains("Restore", r.Since(m));   // Stop's collection-wide removal
        Assert.DoesNotContain("Remove Pickles", r.Since(m));
        Assert.Null(r.Pen.Mods.GetValueOrDefault("Pickles"));   // back to no settings
        Assert.Empty(r.CueWrites(m));
    }

    [Fact] // [AC-dances-vfx-12][EDGE-dances-vfx-6][EDGE-dances-vfx-41]
    public void Apply_DanceConflicts()
    {
        using var r = new CueRig(mixed: true);
        // A Pickles dance: the mixed mod's Multi Dance Animations (Hips, the same .pap) goes to [] in the same switch.
        r.Cue(0, Set("Pickles", "Dances", RunItDown));
        int m = r.Mark();
        r.Play(0);
        var writes = r.CueWrites(m);
        Assert.Contains("SetOptions Pickles Dances=PA: Run It Down", writes);
        Assert.Contains("SetOptions Mixed Dance Animations=", writes);
        Assert.Equal("", r.Sel("Mixed", "Dance Animations"));
        // The Multi dance at #2: Pickles' Dances has no Off, so it warns and is left as is.
        r.Cue(1, Set("Mixed", "Dance Animations", "Hips"));
        m = r.Mark();
        r.Do(new Cmd.Next());
        Assert.DoesNotContain(r.CueWrites(m), w => w.StartsWith("SetOptions Pickles", StringComparison.Ordinal));
        Assert.Contains(Messages.GroupHasNoOff("Dances"), r.C.Engine.Snapshot().Warnings);
        Assert.Single(r.R.Log.Lines, l => l.Text.Contains("group \"Dances\" in mod \"Pickles\" has no Off option"));
    }

    [Fact] // [EDGE-dances-vfx-70]
    public void Apply_ReadsEveryTickedDanceModOnce_UnmentionedCandidateTurnedOff()
    {
        using var r = new CueRig(mixed: true);
        // No cue names the mixed mod; its Dance Animations is on. A Pickles VFX cue alone still reads it (a dance candidate).
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        int m = r.Mark();
        r.Play(0);
        // Twice in all: once by the song's own conflict check (it's a song mod), once by the dances & VFX step.
        Assert.Equal(2, r.Since(m).Count(c => c == "Read Mixed"));
        Assert.Equal(1, r.Since(m).Count(c => c == "Read Pickles"));
        Assert.DoesNotContain(r.CueWrites(m), w => w.Contains("Mixed"));
        // A Pickles dance turns it off in the same switch, read once.
        r.Cue(1, Set("Pickles", "Dances", RunItDown));
        m = r.Mark();
        r.Do(new Cmd.Next(), 1);
        Assert.Equal(2, r.Since(m).Count(c => c == "Read Mixed"));
        var calls = r.Since(m);
        int off = calls.IndexOf("SetOptions Mixed Dance Animations=");
        Assert.True(off >= 0);
        r.R.Update();
        Assert.True(off < r.Since(m).IndexOf("Redraw"));
    }

    [Fact] // [EDGE-dances-vfx-62]
    public void Apply_ConflictWithModDisabledAtPlay_NotTurnedOff()
    {
        using var r = new CueRig(mixed: true, mixedOn: false);
        r.Pen.Mods["Mixed"] = new ModState(false, new Dictionary<string, IReadOnlyList<string>> { ["Dance Animations"] = new[] { "Hips" } });
        r.Cue(1, Set("Pickles", "Dances", RunItDown));
        int m = r.Mark();
        r.Play(1);
        Assert.DoesNotContain(r.CueWrites(m), w => w.Contains("Mixed"));
        Assert.Equal("Hips", r.Sel("Mixed", "Dance Animations"));
    }

    [Fact] // [EDGE-dances-vfx-71]
    public void Apply_OffOnlyOnDisabledMod_NoWrite_DanceChangedFalse()
    {
        using var r = new CueRig();
        r.Pen.Mods.Remove("Pickles");
        r.Cue(0, Set("Pickles", "Flamethrower", "Off"));
        int m = r.Mark();
        r.C.Post(new Cmd.Play(r.Id(0)));
        r.R.Update();
        Assert.Empty(r.CueWrites(m));
        r.R.Update();
        Assert.False(r.C.Engine.TakeDanceChange());
    }

    [Fact] // [AC-dances-vfx-12][EDGE-dances-vfx-72]
    public void Apply_CueOnDisabledSongMod_NoWrite_WarningOnRow()
    {
        using var r = new CueRig(mixed: true, mixedOn: false);
        r.Pen.Mods["Mixed"] = new ModState(false, new Dictionary<string, IReadOnlyList<string>>());
        r.Cue(0, Set("Mixed", "VFX Options", "Lasers"));
        int m = r.Mark();
        r.Play(0);
        Assert.DoesNotContain(r.CueWrites(m), w => w.Contains("Mixed"));
        Assert.DoesNotContain(r.Pen.OptionWrites, w => w.Mod == "Mixed" && w.Enabled != null);
        Assert.False(r.C.Engine.TakeDanceChange());
        Assert.Single(r.R.Log.Lines, l => l.Text.Contains("skipped: its mod is off"));
        Assert.Contains(string.Format(Localization.Strings.Cue.ModOffFmt, "other dj mod"), r.C.Engine.Snapshot().Warnings);
        // The panel and the queue line see it from Live.
        Assert.Equal(CueProblem.ModOff, CueFolding.Validate(Set("Mixed", "VFX Options", "Lasers"), r.Snap.Cues.Catalog, r.Snap.Cues.Live));
        // Enabled (its song plays): the next switch writes the values, never the enabled state.
        r.Pen.Mods["Mixed"] = new ModState(true, new Dictionary<string, IReadOnlyList<string>>());
        m = r.Mark();
        r.Do(new Cmd.Previous());
        r.Play(0);
        var w = r.Pen.OptionWrites.Last(x => x.Mod == "Mixed");
        Assert.Null(w.Enabled);
        Assert.Equal(new[] { "Lasers" }, w.Groups["VFX Options"]);
    }

    [Fact] // [EDGE-dances-vfx-10][EDGE-dances-vfx-11]
    public void Apply_WriteRefusedOrReadFails_WarningsSongStillPlays()
    {
        using var r = new CueRig();
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Pen.FailSetOptions["Pickles"] = 19;
        r.Play(0);
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        Assert.Contains(r.C.Engine.Snapshot().Warnings, w => w.Contains("DJ Pickles Base Mod Pack"));
        Assert.Contains(r.R.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("mod \"Pickles\" groups \"Flamethrower\" -> \"Red\""));
        r.Pen.FailSetOptions.Clear();
        r.Pen.FailRead["Pickles"] = 2;
        r.Cue(1, Set("Pickles", "Flamethrower", "Blue"));
        int m = r.Mark();
        r.Do(new Cmd.Next());
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        Assert.Empty(r.CueWrites(m));
        Assert.Contains(r.C.Engine.Snapshot().Warnings, w => w.Contains("DJ Pickles Base Mod Pack"));
    }

    [Fact] // [EDGE-dances-vfx-12]
    public void Apply_SongSwitchFails_NoCueCalls()
    {
        using var r = new CueRig();
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Pen.FailSetOption["a (00:01:00)"] = 19;   // not the song's fault: nothing advances
        int m = r.Mark();
        r.C.Post(new Cmd.Play(r.Id(0)));
        r.R.Update();
        Assert.DoesNotContain(r.Since(m), c => c.Contains("Pickles"));
        Assert.Empty(r.Snap.Cues.Touched);   // no baseline either
    }

    [Fact] // [AC-dances-vfx-11][EDGE-dances-vfx-3][EDGE-dances-vfx-4][EDGE-dances-vfx-5]
    public void Apply_MissingNames_SkippedOthersApplied()
    {
        using var r = new CueRig();
        r.C.Post(new Edit.SetCueRole("Pickles", "Snow", CueRole.LeaveAlone));
        r.Cue(0, Set("Pickles", "Dances", "Gone Dance"), Set("Pickles", "Lasers", "x"), Set("Unticked", "G", "o"), Set("Pickles", "Snow", "Light"),
              Set("Pickles", "Flamethrower", "Red"));
        int m = r.Mark();
        r.Play(0);
        Assert.Equal("SetOptions Pickles Flamethrower=Red", Assert.Single(r.CueWrites(m)));
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        var warnings = r.C.Engine.Snapshot().Warnings;
        Assert.Contains(string.Format(Localization.Strings.Cue.SkippedFmt, "Dances", Localization.Strings.Cue.ProblemOptionGone), warnings);
        Assert.Contains(string.Format(Localization.Strings.Cue.SkippedFmt, "Lasers", Localization.Strings.Cue.ProblemGroupGone), warnings);
        Assert.Contains(string.Format(Localization.Strings.Cue.SkippedFmt, "G", Localization.Strings.Cue.ProblemModMissing), warnings);
        Assert.Contains(string.Format(Localization.Strings.Cue.SkippedFmt, "Snow", Localization.Strings.Cue.ProblemLeftAlone), warnings);
        Assert.Equal(5, r.C.Queue.Entries[0].Cue.Changes.Count);   // kept as written
    }

    [Fact] // [EDGE-dances-vfx-17]
    public void Engine_PlayEntryJump_AppliesFold()
    {
        using var r = new CueRig();
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Cue(1, Set("Pickles", "Snow", "Heavy"));
        int m = r.Mark();
        r.Play(2);   // never played #1 or #2
        Assert.Equal("SetOptions Pickles Flamethrower=Red;Snow=Heavy", Assert.Single(r.CueWrites(m)));
    }

    [Fact] // [AC-dances-vfx-11][EDGE-dances-vfx-45]
    public void Engine_PreviousAfterCue_RestoresBaselineValue()
    {
        using var r = new CueRig();
        r.Cue(1, Set("Pickles", "Flamethrower", "Red"));
        r.Play(0);
        r.Do(new Cmd.Next());
        Assert.Equal("Red", r.Sel("Pickles", "Flamethrower"));
        int m = r.Mark();
        r.Do(new Cmd.Previous());
        Assert.Equal("SetOptions Pickles Flamethrower=Off", Assert.Single(r.CueWrites(m)));
        // An earlier cue's value wins over the baseline.
        r.Cue(0, Set("Pickles", "Flamethrower", "Blue"));
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Previous());
        Assert.Equal("Blue", r.Sel("Pickles", "Flamethrower"));
    }

    [Fact] // [AC-dances-vfx-11][EDGE-dances-vfx-46][AC-cue-issues-16]
    public void Engine_MovePlayedCuedEntryBelow_ItsChangeStaysOn()
    {
        using var r = new CueRig();
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Play(0);
        r.Do(new Cmd.Next());
        r.C.Post(new Edit.MoveEntryTo(r.Id(0), 2));   // the cued entry moved below the playing one
        r.R.Update();
        int m = r.Mark();
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Previous());
        Assert.Empty(r.CueWrites(m));   // it already played: moving its row undoes nothing
        Assert.Equal("Red", r.Sel("Pickles", "Flamethrower"));
    }

    [Fact] // [EDGE-dances-vfx-47]
    public void Engine_ConflictOffHoldsAtNextSong()
    {
        using var r = new CueRig(mixed: true);
        r.Cue(0, Set("Pickles", "Dances", RunItDown));
        r.Play(0);
        Assert.Equal("", r.Sel("Mixed", "Dance Animations"));
        int m = r.Mark();
        r.Do(new Cmd.Next());
        Assert.DoesNotContain(r.CueWrites(m), w => w.Contains("Mixed"));   // still off: nothing to write
        Assert.Equal("", r.Sel("Mixed", "Dance Animations"));
    }

    [Fact] // [EDGE-dances-vfx-59]
    public void Engine_ModDisabledAtPlay_NonOffValue_NoRepeatWrites_NoRerun()
    {
        using var r = new CueRig();
        r.Pen.Mods.Remove("Pickles");
        r.Cue(0, Set("Pickles", "Dances", RunItDown));
        int m = r.Mark();
        r.C.Post(new Cmd.Play(r.Id(0)));
        r.R.Update();
        Assert.Equal("SetOptions Pickles Dances=PA: Run It Down enabled=True", Assert.Single(r.CueWrites(m)));
        r.R.Update();
        for (int i = 0; i < 2; i++)
        {
            m = r.Mark();
            r.C.Post(new Cmd.Next());
            r.R.Update();
            Assert.Empty(r.CueWrites(m));
            r.R.Update();
            Assert.False(r.C.Engine.TakeDanceChange());
        }
    }

    [Fact] // [EDGE-dances-vfx-51]
    public void Baseline_CapturedAtFirstWritePerMod()
    {
        using var r = new CueRig();
        r.Cue(1, Set("Pickles", "Flamethrower", "Red"));
        r.Play(0);
        Assert.Empty(r.Snap.Cues.Touched);   // nothing written yet
        r.Pen.Mods["Pickles"] = On(("Dances", new[] { "NoiraXIV: Maitake" }), ("Flamethrower", new[] { "Blue" }));   // the DJ changed it mid-set
        r.Do(new Cmd.Next());
        r.Cue(2, Set("Pickles", "Snow", "Heavy"));
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Stop());
        Assert.Equal("Blue", r.Sel("Pickles", "Flamethrower"));   // the read just before the first write
        Assert.Null(r.Sel("Pickles", "Snow"));
    }
}
