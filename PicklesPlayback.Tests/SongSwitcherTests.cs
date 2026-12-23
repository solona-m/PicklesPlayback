using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests;

public class SongSwitcherTests
{
    private static readonly SongLibrary Lib = SongLibraryTests.Lib(
        Mod("M", G("M", "A", OffOpt(), S("a1"), S("a2")), G("M", "B", OffOpt(), S("b1")), G("M", "C", OffOpt(), S("c1", "sound/other.scd")),
                 G("M", "NoOff", S("n1"))),
        Mod("N", G("N", "X", OffOpt(), S("x1"))));

    private static Song Song(string mod, string group, string option) => Lib.Get(new SongKey(mod, group, option))!;

    [Fact] // [AC-playback-plugin-5][EDGE-playback-plugin-17][EDGE-playback-plugin-19]
    public void Select_EnablesDisabledMod_TurnsOffConflictingGroups_ThenSetsOption()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(false, Sel(("A", "Off"), ("B", "b1"), ("C", "c1")));
        pen.Mods["N"] = new ModState(true, Sel(("X", "x1")));
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.True(r.Ok);
        Assert.Equal(new[]
        {
            "Collection", "Read M", "Enable M", "Read M", "Read N",
            "Set M/B=Off", "Set M/A=a1", "Set N/X=Off",
        }, pen.Calls);
    }

    [Theory] // [AC-song-swap-4][EDGE-song-swap-17][EDGE-song-swap-19][EDGE-song-swap-20]
    [InlineData("soundOnly", true)]
    [InlineData("newDance", false)]
    [InlineData("previousDance", false)]
    [InlineData("manipulation", false)]
    [InlineData("enable", false)]
    [InlineData("unknownPrevious", false)]
    [InlineData("conflictSoundOnly", true)]
    [InlineData("conflictDance", false)]
    public void Select_SoundOnly(string what, bool soundOnly)
    {
        static OptionInfo Song(string n, FileKinds k = FileKinds.Song, bool manip = false) =>
            new(n, new[] { "sound/bpmsolona.scd" }, k, null, true, null, manip);
        var p = G("M", "P", OffOpt(), Song("a"), Song("b", what == "newDance" ? FileKinds.Song | FileKinds.Dance : FileKinds.Song, what == "manipulation"),
                  Song("d", FileKinds.Song | FileKinds.Dance));
        var x = G("N", "X", OffOpt(), Song("x1", what == "conflictDance" ? FileKinds.Song | FileKinds.Vfx : FileKinds.Song));
        var lib = SongLibraryTests.Lib(Mod("M", p), Mod("N", x));
        var pen = new FakePenumbra();
        string previous = what == "previousDance" ? "d" : "a";
        pen.Mods["M"] = what == "unknownPrevious" ? new ModState(true, new Dictionary<string, IReadOnlyList<string>>())
                      : new ModState(what != "enable", Sel(("P", previous)));
        pen.Mods["N"] = new ModState(true, Sel(("X", what.StartsWith("conflict") ? "x1" : "Off")));
        var r = new SongSwitcher(pen).Select(lib.Get(new SongKey("M", "P", "b"))!, lib);
        Assert.True(r.Ok);
        Assert.Equal(soundOnly, r.SoundOnly);
    }

    [Fact] // [AC-penumbra-change-log-1]
    public void SongSwitcher_ReturnsWritesInCallOrder()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(false, Sel(("A", "Off"), ("B", "b1"), ("NoOff", "n1")));
        pen.Mods["N"] = new ModState(true, Sel(("X", "x1")));
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.True(r.Ok);
        var C = FakePenumbra.Collection;
        Assert.Equal(new[]
        {
            new PenumbraWrite(PenumbraWriteKind.EnableMod, C, "M", null, null, IpcResult.Success),
            new PenumbraWrite(PenumbraWriteKind.SetOption, C, "M", "B", "Off", IpcResult.Success),
            new PenumbraWrite(PenumbraWriteKind.SetOption, C, "M", "A", "a1", IpcResult.Success),
            new PenumbraWrite(PenumbraWriteKind.SetOption, C, "N", "X", "Off", IpcResult.Success),
        }, r.Writes);
        Assert.Equal(pen.WriteCalls, r.Writes.Count);
        Assert.Equal(new[] { ("M", "NoOff") }, r.NoOffGroups);
        Assert.Equal(SwitchStage.None, r.FailedAt);

        // A refused write: recorded with its code, and where the attempt stopped.
        var pen2 = new FakePenumbra();
        pen2.Mods["M"] = new ModState(true, Sel(("A", "Off")));
        pen2.FailSetOption["a1"] = 5;
        var r2 = new SongSwitcher(pen2).Select(Song("M", "A", "a1"), Lib);
        Assert.Equal(new IpcResult(5), Assert.Single(r2.Writes).Result);
        Assert.Equal(SwitchStage.Write, r2.FailedAt);
        Assert.Equal(5, r2.FailedResult.Code);

        // A read failure and a collection failure: no writes, the stage named.
        var pen3 = new FakePenumbra();
        pen3.FailRead["M"] = 3;
        var r3 = new SongSwitcher(pen3).Select(Song("M", "A", "a1"), Lib);
        Assert.Empty(r3.Writes);
        Assert.Equal((SwitchStage.SettingsRead, 3), (r3.FailedAt, r3.FailedResult.Code));
        var pen4 = new FakePenumbra { Lookup = CollectionLookup.NoCharacter };
        Assert.Equal(SwitchStage.Collection, new SongSwitcher(pen4).Select(Song("M", "A", "a1"), Lib).FailedAt);

        // Silence: one removal of Cue-cumber's temporary settings, recorded with its code ([AC-stop-removes-temp-1]).
        var pen5 = new FakePenumbra();
        pen5.Mods["M"] = new ModState(false, Sel(("A", "Off")));
        new SongSwitcher(pen5).Select(Song("M", "A", "a1"), Lib);
        Assert.Equal(new PenumbraWrite(PenumbraWriteKind.RemoveTemporary, C, "", null, null, IpcResult.Success),
                     Assert.Single(new SongSwitcher(pen5).Silence().Writes));
        Assert.Equal("Off", pen5.Selected("M", "A"));
        var pen6 = new FakePenumbra();
        var silent = new SongSwitcher(pen6).Silence();
        Assert.True(silent.Ok);
        Assert.Equal(1, Assert.Single(silent.Writes).Result.Code);   // nothing of Cue-cumber's to remove
    }

    [Fact] // [EDGE-playback-plugin-19]
    public void AlreadyEnabled_NoTrySetMod_NoReRead()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(true, Sel(("A", "Off")));
        new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.Equal(new[] { "Collection", "Read M", "Read N", "Set M/A=a1" }, pen.Calls);
    }

    [Fact] // [EDGE-playback-plugin-45]
    public void DisabledOrNullSettingsOtherMod_NotConflict()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(true, Sel(("A", "Off")));
        pen.Mods["N"] = new ModState(false, Sel(("X", "x1")));
        new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.DoesNotContain("Set N/X=Off", pen.Calls);
    }

    [Fact] // [EDGE-playback-plugin-45]
    public void OwnModConflicts_FromReReadSettings()
    {
        var pen = new FakePenumbra(); // no settings for M: enabling gives the defaults recorded here
        pen.Mods["M"] = null;
        var r = new SongSwitcher(pen).Select(Song("M", "B", "b1"), Lib);
        Assert.True(r.Ok);
        Assert.Equal(new[] { "Collection", "Read M", "Enable M", "Read M", "Read N", "Set M/B=b1" }, pen.Calls);
    }

    [Fact] // [EDGE-playback-plugin-18]
    public void ConflictWithoutOff_Warns_NoCall()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(true, Sel(("NoOff", "n1")));
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.True(r.Ok);
        Assert.Contains(r.Warnings, w => w.Contains("NoOff"));
        Assert.DoesNotContain(pen.Calls, c => c.StartsWith("Set M/NoOff"));
    }

    [Fact] // [AC-stop-removes-temp-3]
    public void Silence_NoOff_Restores()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(false, Sel(("NoOff", "n1")));
        var sw = new SongSwitcher(pen);
        sw.Select(Song("M", "NoOff", "n1"), Lib);
        int from = pen.Calls.Count;
        var r = sw.Silence();
        Assert.True(r.Ok);
        Assert.Equal(new[] { "Collection", "Restore" }, pen.Calls.Skip(from));
    }

    [Fact] // [EDGE-playback-plugin-7]
    public void InvalidObject_NoCharacter_NoFurtherCalls()
    {
        var pen = new FakePenumbra { Lookup = CollectionLookup.NoCharacter };
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.Equal(Messages.NoCharacter, r.Error);
        Assert.False(r.EntryProblem);
        Assert.Equal(new[] { "Collection" }, pen.Calls);
    }

    [Fact] // [EDGE-playback-plugin-44]
    public void EmptyCollectionGuid_NoCollectionError_NoFurtherCalls()
    {
        var pen = new FakePenumbra { Lookup = CollectionLookup.Found(Guid.Empty) };
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.Equal(Messages.NoCollection, r.Error);
        Assert.Equal(CollectionProblem.NoCollection, r.Collection);
        Assert.Equal(new[] { "Collection" }, pen.Calls);
    }

    [Fact] // [EDGE-playback-plugin-15]
    public void SetOptionError_IsEntryProblem()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(true, Sel());
        pen.FailSetOption["a1"] = 5;
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.False(r.Ok);
        Assert.True(r.EntryProblem);
    }

    [Fact] // [EDGE-playback-plugin-15]
    public void OwnModReadError_FailsAttempt_OtherModReadError_Skipped()
    {
        var pen = new FakePenumbra();
        pen.FailRead["M"] = 3;
        var own = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.False(own.Ok);
        Assert.True(own.EntryProblem);

        var pen2 = new FakePenumbra();
        pen2.Mods["M"] = new ModState(true, Sel());
        pen2.FailRead["N"] = IpcResult.CallFailed;
        Assert.True(new SongSwitcher(pen2).Select(Song("M", "A", "a1"), Lib).Ok);
    }

    [Fact] // [EDGE-playback-plugin-59]
    public void OffCallFailure_OwnModFails_OtherModWarns()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(true, Sel(("B", "b1")));
        pen.Mods["N"] = new ModState(true, Sel(("X", "x1")));
        pen.FailSetOption["Off"] = 4;
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.False(r.Ok);
        Assert.True(r.EntryProblem);

        var pen2 = new FakePenumbra();
        pen2.Mods["M"] = new ModState(true, Sel(("A", "Off")));
        pen2.Mods["N"] = new ModState(true, Sel(("X", "x1")));
        pen2.FailSetOption["Off"] = 17;
        var r2 = new SongSwitcher(pen2).Select(Song("M", "A", "a1"), Lib);
        Assert.True(r2.Ok);
        Assert.Single(r2.Warnings);
    }

    [Fact] // [EDGE-playback-plugin-59]
    public void GeneralError_NotEntryProblem()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(true, Sel());
        pen.FailSetOption["a1"] = 17;
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.False(r.Ok);
        Assert.False(r.EntryProblem);
    }

    [Fact] // [AC-playback-plugin-1]
    public void IpcResult_Codes0And1AreSuccess_OthersMapToNamedErrors()
    {
        Assert.True(new IpcResult(0).Ok);
        Assert.True(new IpcResult(1).Ok);
        Assert.False(new IpcResult(2).Ok);
        Assert.Contains("collection", new IpcResult(2).Message);
        Assert.Contains("mod", new IpcResult(3).Message);
        Assert.Contains("playlist", new IpcResult(4).Message);
        Assert.Contains("song option", new IpcResult(5).Message);
        Assert.Contains("shutting down", new IpcResult(17).Message);
        Assert.Equal("Penumbra error 42", new IpcResult(42).Message);
    }

    [Fact] // [AC-penumbra-temp-settings-8]
    public void IpcResult_19_LockedMessage_NotEntryProblem()
    {
        Assert.Equal(Localization.Strings.Penumbra.Locked, new IpcResult(19).Message);
        Assert.False(new IpcResult(19).IsEntryProblem);
        Assert.False(new IpcResult(19).Ok);
        Assert.True(new IpcResult(5).IsEntryProblem);
        Assert.False(new IpcResult(17).IsEntryProblem);
    }

    [Fact] // [AC-cue-issues-15]
    public void LockedSongMod_NoOtherModWritten()
    {
        foreach (bool enabled in new[] { true, false })
        {
            var pen = new FakePenumbra();
            pen.Mods["M"] = new ModState(enabled, Sel(("A", "Off")));
            pen.Mods["N"] = new ModState(true, Sel(("X", "x1")));
            pen.FailEnable["M"] = 19;
            pen.FailSetOption["a1"] = 19;
            var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
            Assert.False(r.Ok);
            Assert.False(r.EntryProblem);
            Assert.Equal("x1", pen.Selected("N", "X"));   // still playing
            Assert.DoesNotContain(pen.Calls, c => c.StartsWith("Set N", StringComparison.Ordinal));
        }
    }

    [Fact] // [EDGE-cue-issues-17]
    public void OtherModOffFails_WarnsOnly()
    {
        var pen = new FakePenumbra();
        pen.Mods["M"] = new ModState(true, Sel(("A", "Off")));
        pen.Mods["N"] = new ModState(true, Sel(("X", "x1")));
        pen.FailSetOption["Off"] = 19;
        var r = new SongSwitcher(pen).Select(Song("M", "A", "a1"), Lib);
        Assert.True(r.Ok);
        Assert.Equal("a1", pen.Selected("M", "A"));
        Assert.Contains("X", Assert.Single(r.Warnings));
    }
}
