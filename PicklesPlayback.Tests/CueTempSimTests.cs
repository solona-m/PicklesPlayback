using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests;

/// <summary>Dances &amp; VFX over the real PenumbraIpc and a model of Penumbra's temporary settings: what Penumbra ends up holding.</summary>
public class CueTempSimTests
{
    private static readonly Guid C1 = PenumbraTempSim.C1;
    private static readonly SongLibrary Lib = SongLibraryTests.Lib(Mod("Mixed", G("Mixed", "Songs", OffOpt(), S("m1"), S("m2"), S("m3"))));
    private static Song Song(string option) => Lib.Get(new SongKey("Mixed", "Songs", option))!;

    private sealed class Rig : IDisposable
    {
        public readonly PenumbraTempSim Sim = new();
        public readonly PenumbraIpc Ipc;
        public readonly QueueModel Queue = new();
        public readonly CueModCatalog Cat = Catalog(Pickles(), Mixed());
        public readonly CueApplier Cues;
        public readonly SongSwitcher Switcher;

        public Rig(Action<PenumbraTempSim> setup)
        {
            setup(Sim);
            Ipc = Sim.Ipc();
            Cues = new CueApplier(Ipc, () => Cat);
            Switcher = new SongSwitcher(Ipc);
            Queue.Add(new[] { "m1", "m2", "m3" }.Select(o => new SongKey("Mixed", "Songs", o)));
        }

        public Guid Id(int i) => Queue.Entries[i].EntryId;
        public void Cue(int i, params CueChange[] changes) => Assert.Null(Queue.EditCue(new[] { Id(i) }, new CueEdit.Replace(new Cue(changes)), Cat, 0));
        public CueResult Apply(int i) => Cues.Apply(Queue, Id(i));
        public CueResult Restore() => Cues.Restore(dir => dir == "Mixed");
        /// <summary>Stop as the engine does it: the silence's collection-wide removal, then the applier forgets its baseline.</summary>
        public bool Stop() { bool ok = Switcher.Silence().Ok; if (ok) Cues.SavedSettingsBack(); return ok; }
        public PenumbraTempSim.Settings? Temp(string mod) => Sim.Temps.TryGetValue((C1, mod), out var t) ? t.Settings : null;
        public int Writes(string mod) => Sim.Writes().Count(w => w.Mod == mod);
        public void Dispose() => Ipc.Dispose();
    }

    [Fact] // [AC-dances-vfx-12][EDGE-dances-vfx-7]
    public void CueTempSim_SongAndCueSameMod_BothStand_OneRedraw_SavedUnchanged()
    {
        using var r = new Rig(s => s.Save("Mixed", true, 0, ("Songs", "Off")));
        string saved = r.Sim.SavedState();
        r.Cue(0, Set("Mixed", "VFX Options", "Lasers"));
        Assert.True(r.Switcher.Select(Song("m1"), Lib).Ok);
        var res = r.Apply(0);   // after the song: it re-reads, so the song's write stands
        Assert.True(res.Wrote);
        var t = r.Temp("Mixed")!;
        Assert.Equal(new[] { "m1" }, t.Options["Songs"]);
        Assert.Equal(new[] { "Lasers" }, t.Options["VFX Options"]);
        Assert.Equal(0, r.Sim.Redraws);   // the engine's one redraw comes after both
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [AC-dances-vfx-13][EDGE-dances-vfx-42]
    public void CueTempSim_StopRemovesCueModTemp_UnloadRemovesAll_SavedNeverWritten()
    {
        var r = new Rig(s => { s.Save("Pickles", true, 0, ("Dances", "NoiraXIV: Maitake"), ("Flamethrower", "Off")); s.Save("Mixed", true, 0, ("Songs", "Off")); });
        string saved = r.Sim.SavedState();
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Apply(0);
        Assert.Equal(new[] { "Red" }, r.Temp("Pickles")!.Options["Flamethrower"]);
        Assert.True(r.Stop());
        Assert.Null(r.Temp("Pickles"));
        Assert.Empty(r.Cues.Touched);
        Assert.Equal(saved, r.Sim.SavedState());
        // A set left running at unload: every Cue-cumber temporary setting goes, with no redraw.
        r.Apply(0);
        Assert.NotNull(r.Temp("Pickles"));
        r.Ipc.RemoveTemporarySettings();   // the plugin's unload
        r.Dispose();
        Assert.Empty(r.Sim.Temps);
        Assert.Equal(0, r.Sim.Redraws);
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-50]
    public void CueTempSim_SongCueModDisabledAtPlay_AfterStop_NoCueCumberTemp_SavedBack()
    {
        using var r = new Rig(s => s.Save("Mixed", false, 0, ("Songs", "Off")));
        string saved = r.Sim.SavedState();
        r.Cue(0, Set("Mixed", "VFX Options", "Lasers"));
        Assert.True(r.Switcher.Select(Song("m1"), Lib).Ok);   // the song switch turns it on
        r.Apply(0);
        Assert.Equal(new[] { "Lasers" }, r.Temp("Mixed")!.Options["VFX Options"]);
        int writes = r.Writes("Mixed");
        Assert.True(r.Stop());
        Assert.Null(r.Temp("Mixed"));   // no Cue-cumber setting left: the saved one (disabled, Off) applies
        Assert.Equal(writes, r.Writes("Mixed"));   // nothing written after the silence
        Assert.False(r.Ipc.CurrentSettings(C1, "Mixed", "Mixed").State!.Enabled);
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-75]
    public void CueTempSim_Stop_OtherSourceTemps_Stay_ReplacedOneNotBack_SavedUnchanged()
    {
        using var r = new Rig(s =>
        {
            s.Save("Pickles", true, 0, ("Dances", "NoiraXIV: Maitake"), ("Flamethrower", "Off"));
            s.Save("Mixed", true, 0, ("Songs", "Off"));
            s.TempOf("Pickles", 0, "Other", true, ("Flamethrower", "Blue"));   // (a) replaced by the cue write
        });
        string saved = r.Sim.SavedState();
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Apply(0);
        Assert.Equal("Cue-cumber", r.Sim.Temps[(C1, "Pickles")].Source);
        Assert.True(r.Stop());
        Assert.Null(r.Temp("Pickles"));   // (a) not brought back (README Limits); the saved values apply
        Assert.Equal(new[] { "Off" }, r.Ipc.CurrentSettings(C1, "Pickles", "Pickles").State!.Selected["Flamethrower"]);
        // (b) another source sets it after Cue-cumber's write; (c) a locked one on a ticked mod Cue-cumber never wrote.
        r.Apply(0);
        r.Sim.TempOf("Pickles", 0, "Other", true, ("Flamethrower", "Blue"));
        r.Sim.TempOf("Mixed", 7, "Other", true, ("Songs", "m2"));
        var b = r.Sim.Temps[(C1, "Pickles")];
        var c = r.Sim.Temps[(C1, "Mixed")];
        int setsBefore = r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count();
        Assert.True(r.Stop());
        Assert.Equal(b, r.Sim.Temps[(C1, "Pickles")]);
        Assert.Equal(c, r.Sim.Temps[(C1, "Mixed")]);
        Assert.Equal(setsBefore, r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count());
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-80]
    public void CueTempSim_PerModRestore_OtherSourceUnlockedTemp_NotOverwritten()
    {
        using var r = new Rig(s =>
        {
            s.Save("Pickles", true, 0, ("Dances", "NoiraXIV: Maitake"), ("Flamethrower", "Off"));
            s.Save("Mixed", true, 0, ("Songs", "Off"));
        });
        string saved = r.Sim.SavedState();
        Assert.True(r.Switcher.Select(Song("m1"), Lib).Ok);
        r.Cue(0, Set("Mixed", "VFX Options", "Lasers"));
        r.Apply(0);
        r.Sim.TempOf("Mixed", 0, "Penumbra", false, ("Songs", "Off"));   // the player's Disable Temporarily
        var theirs = r.Sim.Temps[(C1, "Mixed")];
        int sets = r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count();
        var res = r.Restore();   // a Stop that removes nothing: mod by mod
        Assert.Equal(theirs, r.Sim.Temps[(C1, "Mixed")]);
        Assert.Equal(sets, r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count());
        Assert.Contains(res.Skipped, k => k.Kind == CueSkipKind.NotOurs && k.Mod == "Mixed");
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-81]
    public void CueTempSim_PerModRestore_NoTempLeft_CreatesNone()
    {
        using var r = new Rig(s => s.Save("Mixed", true, 0, ("Songs", "Off")));
        string saved = r.Sim.SavedState();
        Assert.True(r.Switcher.Select(Song("m1"), Lib).Ok);
        r.Cue(0, Set("Mixed", "VFX Options", "Lasers"));
        r.Apply(0);
        r.Sim.DropTemporary("Mixed");   // reloaded, or the bar clicked
        int sets = r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count();
        r.Restore();
        Assert.Null(r.Temp("Mixed"));
        Assert.Equal(sets, r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count());
        Assert.Empty(r.Cues.Touched);
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-15][EDGE-dances-vfx-80]
    public void CueTempSim_PerModRestore_OursThere_WritesBack()
    {
        using var r = new Rig(s =>
        {
            s.Save("Pickles", true, 0, ("Dances", "NoiraXIV: Maitake"), ("Flamethrower", "Off"));
            s.Save("Mixed", true, 0, ("Songs", "Off"), ("VFX Options", "None"));
            s.TempOf("Pickles", 0, "Other", true, ("Dances", "NoiraXIV: Maitake"), ("Flamethrower", "Blue"));   // temporary at baseline
        });
        string saved = r.Sim.SavedState();
        Assert.True(r.Switcher.Select(Song("m1"), Lib).Ok);
        r.Cue(0, Set("Mixed", "VFX Options", "Lasers"), Set("Pickles", "Flamethrower", "Red"));
        r.Apply(0);
        int sets = r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count();
        r.Restore();   // a Stop that removes nothing: both are still Cue-cumber's, so both are written back
        Assert.Equal(sets + 2, r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count());
        Assert.Equal("Cue-cumber", r.Sim.Temps[(C1, "Pickles")].Source);
        Assert.Equal(new[] { "Blue" }, r.Temp("Pickles")!.Options["Flamethrower"]);
        Assert.Equal("Cue-cumber", r.Sim.Temps[(C1, "Mixed")].Source);
        Assert.Equal(new[] { "None" }, r.Temp("Mixed")!.Options["VFX Options"]);
        Assert.Equal(new[] { "m1" }, r.Temp("Mixed")!.Options["Songs"]);   // the song group isn't a cue group
        Assert.Empty(r.Cues.Touched);
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-80]
    public void CueTempSim_PerModRestore_OtherSourceLockedTemp_QueryFails_NoWrite_BaselineKept()
    {
        using var r = new Rig(s => s.Save("Pickles", true, 0, ("Dances", "NoiraXIV: Maitake"), ("Flamethrower", "Off")));
        string saved = r.Sim.SavedState();
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Apply(0);
        r.Sim.TempOf("Pickles", 7, "Other", true, ("Flamethrower", "Blue"));   // locked by another plugin
        var theirs = r.Sim.Temps[(C1, "Pickles")];
        int sets = r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count();
        var res = r.Restore();
        Assert.Equal(theirs, r.Sim.Temps[(C1, "Pickles")]);
        Assert.Equal(sets, r.Sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Count());
        Assert.Contains(res.Warnings, w => w.Contains("Pickles"));
        Assert.NotEmpty(r.Cues.Touched);   // kept for a later Stop
        Assert.Equal(saved, r.Sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-80]
    public void CueTempSim_PerModRestore_OursThere_WriteRefused_WarnsAndKeepsBaseline()
    {
        using var r = new Rig(s => s.Save("Mixed", true, 0, ("Songs", "Off")));
        Assert.True(r.Switcher.Select(Song("m1"), Lib).Ok);
        r.Cue(0, Set("Mixed", "VFX Options", "Lasers"));
        r.Apply(0);
        var ours = r.Sim.Temps[(C1, "Mixed")];
        r.Sim.Codes[PenumbraIpc.LabelSetTemporaryModSettings] = 19;   // the query says ours, the write is refused
        var res = r.Restore();
        Assert.Equal(ours, r.Sim.Temps[(C1, "Mixed")]);
        Assert.Contains(res.Warnings, w => w.Contains("other dj mod"));
        Assert.NotEmpty(r.Cues.Touched);
    }

    [Fact] // [EDGE-dances-vfx-59]
    public void CueTempSim_ModDisabledAtPlay_NonOffValue_OneWriteThenNoneOn2ndAnd3rd_NoRerun()
    {
        using var r = new Rig(s => s.Save("Pickles", false, 0, ("Dances", "NoiraXIV: Maitake")));
        r.Cue(0, Set("Pickles", "Dances", "PA: Run It Down"));
        var first = r.Apply(0);
        Assert.True(first.DanceChanged);
        Assert.Equal(1, r.Writes("Pickles"));
        Assert.True(r.Temp("Pickles")!.Enabled);
        foreach (int i in new[] { 1, 2 })
        {
            var next = r.Apply(i);
            Assert.False(next.DanceChanged);
            Assert.Equal(1, r.Writes("Pickles"));
        }
    }

    [Fact] // [EDGE-dances-vfx-71]
    public void CueTempSim_OffOnlyCueOnDisabledMod_NoWriteNoRerun()
    {
        using var r = new Rig(s => s.Save("Pickles", false, 0, ("Flamethrower", "Red")));
        r.Cue(0, Set("Pickles", "Flamethrower", "Off"));
        var res = r.Apply(0);
        Assert.False(res.DanceChanged);
        Assert.False(res.Wrote);
        Assert.Equal(0, r.Writes("Pickles"));
    }

    [Fact] // [EDGE-dances-vfx-60]
    public void CueTempSim_JumpBackToDefaultBaseline_ConvergesAfterOneWrite()
    {
        using var r = new Rig(s =>
        {
            s.Save("Pickles", true, 0, ("Dances", "NoiraXIV: Maitake"));   // Flamethrower not named: its default
            s.Structure["Pickles"] = PenumbraTempSim.Map(("Dances", ["NoiraXIV: Maitake"]), ("Flamethrower", ["Off"]), ("Snow", ["Off"]));
        });
        r.Cue(1, Set("Pickles", "Flamethrower", "Red"));
        r.Apply(1);
        Assert.Equal(1, r.Writes("Pickles"));
        r.Apply(0);   // back before every cue
        Assert.Equal(2, r.Writes("Pickles"));
        Assert.Equal(new[] { "Off" }, r.Temp("Pickles")!.Options["Flamethrower"]);   // concrete, not a dropped key
        r.Apply(0);
        Assert.Equal(2, r.Writes("Pickles"));
    }

    [Theory] // [EDGE-dances-vfx-70][EDGE-dances-vfx-41]
    [InlineData(false)]
    [InlineData(true)]
    public void CueTempSim_UnmentionedMultiDanceAnimations_SetEmptyByPicklesDance(bool setByDj)
    {
        using var r = new Rig(s =>
        {
            s.Save("Pickles", true, 0, ("Dances", "NoiraXIV: Maitake"));
            if (setByDj) s.Save("Mixed", true, 0, ("Songs", "Off"), ("Dance Animations", "Hips"));
            else
            {
                s.Save("Mixed", true, 0, ("Songs", "Off"));
                s.Structure["Mixed"] = PenumbraTempSim.Map(("Songs", ["Off"]), ("Dance Animations", ["Hips"]), ("VFX Options", []));
            }
        });
        r.Cue(0, Set("Pickles", "Dances", "PA: Run It Down"));
        var res = r.Apply(0);
        Assert.Empty(r.Temp("Mixed")!.Options["Dance Animations"]);
        Assert.Equal(new[] { "PA: Run It Down" }, r.Temp("Pickles")!.Options["Dances"]);
        Assert.Equal(0, r.Sim.Redraws);
        Assert.True(res.DanceChanged);
        // Read once by the applier; the write's own re-read follows it.
        var mixedCalls = r.Sim.Gate.Invocations.Where(i => i.Args.Length > 1 && Equals(i.Args[1], "Mixed")).Select(i => i.Label).ToList();
        int firstWrite = mixedCalls.IndexOf(PenumbraIpc.LabelSetTemporaryModSettings);
        Assert.Equal(2, mixedCalls.Take(firstWrite).Count(l => l == PenumbraIpc.LabelGetCurrentModSettingsWithTemp));
    }
}
