using System.Text.RegularExpressions;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests;

/// <summary>Every Penumbra change is a Cue-cumber temporary setting: the builder, PenumbraIpc over a Penumbra model, and the switcher over both.</summary>
public class TemporarySettingsTests
{
    private static readonly SongLibrary Lib = SongLibraryTests.Lib(
        Mod("M", G("M", "A", OffOpt(), S("a1"), S("a2")), G("M", "B", OffOpt(), S("b1")), G("M", "C", OffOpt(), S("c1", "sound/other.scd"))),
        Mod("N", G("N", "X", OffOpt(), S("x1"))));

    private static Song Song(string mod, string group, string option) => Lib.Get(new SongKey(mod, group, option))!;

    private static readonly Guid C1 = PenumbraTempSim.C1;
    private static readonly Guid C2 = PenumbraTempSim.C2;

    private static (bool, int, Dictionary<string, List<string>>, bool, bool)? Read(bool enabled, int priority, Dictionary<string, List<string>> map,
                                                                                   bool inherited = false) => (enabled, priority, map, inherited, false);

    // ---- builder ----

    [Fact] // [AC-penumbra-temp-settings-2]
    public void Builder_WithOption_KeepsOtherGroupsEnabledPriority()
    {
        var map = PenumbraTempSim.Map(("A", ["a2"]), ("B", ["b1"]), ("Extras", ["x", "y"]));
        var s = TemporarySettings.From(Read(true, 7, map)).WithOption("A", "a1");
        Assert.True(s.Enabled);
        Assert.Equal(7, s.Priority);
        Assert.Equal(new[] { "a1" }, s.Options["A"]);
        Assert.Equal(new[] { "b1" }, s.Options["B"]);
        Assert.Equal(new[] { "x", "y" }, s.Options["Extras"]);
        Assert.Equal(new[] { "a2" }, map["A"]);   // the read is never mutated
    }

    [Fact] // [AC-penumbra-temp-settings-2]
    public void Builder_WithEnabled_KeepsMap()
    {
        var s = TemporarySettings.From(Read(false, 3, PenumbraTempSim.Map(("A", ["a2"]))));
        var e = s.WithEnabled();
        Assert.False(s.Enabled);
        Assert.True(e.Enabled);
        Assert.Equal(3, e.Priority);
        Assert.Equal(new[] { "a2" }, e.Options["A"]);
        Assert.Equal((false, true, 3), (e.ToWire().Item1, e.ToWire().Item2, e.ToWire().Item3));
    }

    [Fact] // [EDGE-penumbra-temp-settings-4]
    public void Builder_EmptyMultiGroup_Kept()
    {
        var s = TemporarySettings.From(Read(true, 0, PenumbraTempSim.Map(("A", ["a2"]), ("G", [])))).WithOption("A", "a1");
        Assert.True(s.Options.ContainsKey("G"));
        Assert.Empty(s.Options["G"]);
    }

    [Fact] // [EDGE-penumbra-temp-settings-5]
    public void Builder_WithOption_CaseInsensitiveGroupReplaced()
    {
        var s = TemporarySettings.From(Read(true, 0, PenumbraTempSim.Map(("playlist", ["x"])))).WithOption("Playlist", "y");
        Assert.Equal("playlist", Assert.Single(s.Options).Key);
        Assert.Equal(new[] { "y" }, s.Options["playlist"]);
    }

    // ---- PenumbraIpc over the model ----

    [Fact] // [AC-penumbra-temp-settings-1]
    public void Ipc_SetOption_WritesTemporaryOnly_SavedUntouched()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "a2"), ("B", "b1"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        Assert.True(ipc.SetOption(C1, "M", "M name", "A", "a1").Ok);
        Assert.Equal(new[] { PenumbraIpc.LabelGetCurrentModSettingsWithTemp, PenumbraIpc.LabelSetTemporaryModSettings }, sim.Gate.Invocations.Select(i => i.Label));
        Assert.Equal(saved, sim.SavedState());
        var t = sim.Temps[(C1, "M")];
        Assert.Equal("False/0/A=a1;B=b1", t.Settings.Describe());
        Assert.Equal((PenumbraIpc.TemporaryKey, "Cue-cumber"), (t.Lock, t.Source));
        Assert.False(Assert.Single(sim.Writes()).Wire.Inherit);
    }

    [Fact] // [AC-penumbra-temp-settings-1]
    public void Ipc_SetModEnabled_EnablesTemporarily()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "a2"));
        using var ipc = sim.Ipc();
        Assert.True(ipc.SetModEnabled(C1, "M", "M name").Ok);
        Assert.True(sim.Temps[(C1, "M")].Settings.Enabled);
        Assert.False(sim.Saved[(C1, "M")].Enabled);
    }

    [Fact] // [AC-stop-removes-temp-1] (was AC-penumbra-temp-settings-4: Stop no longer writes a temporary Off)
    public void Ipc_StopAfterPlay_RemovesOwnTemporary_NoWrite()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"), ("B", "Off"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        int before = sim.Writes().Count();
        var r = sw.Silence();
        Assert.True(r.Ok);
        Assert.Equal(PenumbraWriteKind.RemoveTemporary, Assert.Single(r.Writes).Kind);
        Assert.Equal(before, sim.Writes().Count());
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
    }

    [Fact] // [AC-penumbra-temp-settings-2]
    public void Ipc_Reads_IncludeTemporaryAndInherited_WithOwnKey()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 4, ("A", "a2"), ("B", "b1"));
        sim.Inherited.Add((C1, "M"));
        using var ipc = sim.Ipc();
        ipc.CurrentSettings(C1, "M", "M name");
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        var reads = sim.Calls(PenumbraIpc.LabelGetCurrentModSettingsWithTemp).ToList();
        Assert.Equal(2, reads.Count);   // CurrentSettings, then the read inside the write
        Assert.All(reads, r => Assert.Equal((false, false, PenumbraIpc.TemporaryKey), ((bool)r.Args[3]!, (bool)r.Args[4]!, (int)r.Args[5]!)));
        // An inherited mod keeps its groups, priority and enabled state.
        Assert.Equal("True/4/A=a1;B=b1", sim.Temps[(C1, "M")].Settings.Describe());
        // And our own temporary setting is what the next read sees.
        Assert.Equal("a1", ipc.CurrentSettings(C1, "M", "M name").State!.Selected["A"][0]);
    }

    [Fact] // [AC-penumbra-temp-settings-5]
    public void Ipc_Write_UnlockedKeyAndSource()
    {
        Assert.True(PenumbraIpc.TemporaryKey < 0);
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        using var ipc = sim.Ipc();
        ipc.SetModEnabled(C1, "M", "M name");
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        Assert.All(sim.Writes(), w => Assert.Equal((PenumbraIpc.TemporaryKey, "Cue-cumber"), (w.Key, w.Source)));
        // Not a lock: the player (key 0) can still set the mod over ours.
        var player = sim.Gate.Respond!(PenumbraIpc.LabelSetTemporaryModSettings,
            [C1, "M", "M name", (false, true, 0, (IReadOnlyDictionary<string, IReadOnlyList<string>>)new Dictionary<string, IReadOnlyList<string>>()), "player", 0]);
        Assert.Equal(0, player);
    }

    [Fact] // [AC-penumbra-temp-settings-6]
    public void Ipc_RemoveTemporarySettings_OwnOnly_EachCollectionOnce()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "a2"));
        sim.TempOf("P", 0, "player", true, ("G", "g1"));
        sim.TempOf("Q", -1610, "Glamourer", true, ("H", "h1"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        ipc.SetModEnabled(C1, "M", "M name");
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        ipc.RemoveTemporarySettings();
        var removes = sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings).ToList();
        Assert.Equal((C1, PenumbraIpc.TemporaryKey), ((Guid)Assert.Single(removes).Args[0]!, (int)removes[0].Args[1]!));
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.True(sim.Temps.ContainsKey((C1, "P")));
        Assert.True(sim.Temps.ContainsKey((C1, "Q")));
        Assert.Equal(saved, sim.SavedState());
        int calls = sim.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();
        Assert.Equal(PenumbraIpc.LabelRemoveTemporaryModAll, Assert.Single(sim.Gate.Invocations.Skip(calls)).Label);   // only the try mod's unconditional removal
    }

    [Fact] // [AC-penumbra-temp-settings-7]
    public void Ipc_CollectionChange_NextWriteRemovesFromOld()
    {
        var sim = new PenumbraTempSim();
        sim.SaveIn(C1, "M", false, 0, ("A", "a2"));
        sim.SaveIn(C2, "M", false, 0, ("A", "a2"));
        using var ipc = sim.Ipc();
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        Assert.Empty(sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings));
        ipc.SetOption(C2, "M", "M name", "A", "a1");
        var labels = sim.Gate.Invocations.Select(i => i.Label).ToList();
        Assert.Equal(PenumbraIpc.LabelRemoveAllTemporaryModSettings, labels[^1]);   // after the C2 write succeeded
        Assert.Equal(C1, (Guid)Assert.Single(sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings)).Args[0]!);
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.True(sim.Temps.ContainsKey((C2, "M")));
        Assert.Contains(sim.Log.Lines, l => l.Level == "Info" && l.Text.Contains("Trigger: collection changed. Result: OK."));
        ipc.RemoveTemporarySettings();
        var removes = sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings).Select(i => (Guid)i.Args[0]!).ToList();
        Assert.Equal(new[] { C1, C2 }, removes);
    }

    [Fact] // [AC-penumbra-temp-settings-9]
    public void Ipc_CleanupLines_InfoWithoutCollectionId()
    {
        var sim = new PenumbraTempSim();
        sim.SaveIn(C1, "M", false, 0, ("A", "a2"));
        sim.SaveIn(C2, "M", false, 0, ("A", "a2"));
        using var ipc = sim.Ipc();
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        ipc.SetOption(C2, "M", "M name", "A", "a1");
        ipc.RemoveTemporarySettings();
        Assert.Contains(sim.Log.Lines, l => l.Level == "Info" && l.Text ==
            "[Pickles] Penumbra change: remove Cue-cumber's temporary settings in the character's previous collection. Trigger: collection changed. Result: OK.");
        Assert.Contains(sim.Log.Lines, l => l.Level == "Info" && l.Text ==
            "[Pickles] Penumbra change: remove Cue-cumber's temporary settings in 1 collection(s). Trigger: unload. Result: 1 of 1 OK.");
        foreach (var id in new[] { C1, C2 })
            foreach (var form in new[] { id.ToString("D"), id.ToString("N") })
                Assert.DoesNotContain(sim.Log.Lines, l => l.Text.Contains(form, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [EDGE-penumbra-temp-settings-1]
    public void Ipc_NullRead_EnableAndOption_FromDefaults()
    {
        var sim = new PenumbraTempSim();
        sim.Mods.Add("M");
        using var ipc = sim.Ipc();
        ipc.SetModEnabled(C1, "M", "M name");
        var w = sim.Writes().Single().Wire;
        Assert.Equal((false, true, 0), (w.Inherit, w.Enabled, w.Priority));
        Assert.Empty(w.Options);

        var sim2 = new PenumbraTempSim();
        sim2.Mods.Add("M");
        using var ipc2 = sim2.Ipc();
        ipc2.SetOption(C1, "M", "M name", "A", "a1");
        var w2 = sim2.Writes().Single().Wire;
        Assert.Equal((false, false, 0), (w2.Inherit, w2.Enabled, w2.Priority));
        Assert.Equal(new[] { "a1" }, Assert.Single(w2.Options).Value);
    }

    [Fact] // [EDGE-penumbra-temp-settings-2]
    public void Ipc_ReadThrowsOrFails_NoTemporaryWrite()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        sim.Throws.Add(PenumbraIpc.LabelGetCurrentModSettingsWithTemp);
        using var ipc = sim.Ipc();
        Assert.Equal(IpcResult.CallFailed, ipc.SetOption(C1, "M", "M name", "A", "a1").Code);
        var line = Assert.Single(sim.Log.Lines, l => l.Text.StartsWith("[Pickles] SetTemporaryModSettings failed: "));
        Assert.Equal("Info", line.Level);
        Assert.Contains("<collection>", line.Text);
        Assert.DoesNotContain(C1.ToString("D"), line.Text);

        sim.Throws.Clear();
        sim.Codes[PenumbraIpc.LabelGetCurrentModSettingsWithTemp] = 2;
        Assert.Equal(2, ipc.SetModEnabled(C1, "M", "M name").Code);
        Assert.Empty(sim.Writes());
    }

    [Fact] // [EDGE-penumbra-temp-settings-3]
    public void Ipc_ReadModMissing_ReturnsEntryProblem()
    {
        var sim = new PenumbraTempSim();
        using var ipc = sim.Ipc();
        var r = ipc.SetOption(C1, "Gone", "Gone name", "A", "a1");
        Assert.Equal(3, r.Code);
        Assert.True(r.IsEntryProblem);
        Assert.Empty(sim.Writes());
    }

    [Fact] // [EDGE-penumbra-temp-settings-4]
    public void Ipc_EmptyMultiGroup_SentAsEmpty()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        sim.Saved[(C1, "M")].Options["G"] = new List<string>();
        using var ipc = sim.Ipc();
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        var w = sim.Writes().Single().Wire;
        Assert.True(w.Options.ContainsKey("G"));
        Assert.Empty(w.Options["G"]);
    }

    [Fact] // [EDGE-penumbra-temp-settings-6]
    public void Ipc_ReplacesUnlockedTemporary_UnloadRestoresSaved()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"), ("B", "b1"));
        sim.TempOf("M", 0, "player", true, ("A", "a2"), ("B", "b9"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        var t = sim.Temps[(C1, "M")];
        Assert.Equal(PenumbraIpc.TemporaryKey, t.Lock);
        Assert.Equal(new[] { "b9" }, t.Settings.Options["B"]);
        Assert.Equal(new[] { "a1" }, t.Settings.Options["A"]);
        ipc.RemoveTemporarySettings();
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.Equal(saved, sim.SavedState());
    }

    [Theory] // [EDGE-penumbra-temp-settings-9]
    [InlineData(2)]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(-99)] // throws
    public void Ipc_RemoveTemporarySettings_StaleOrDisposed_Quiet(int code)
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        using var ipc = sim.Ipc();
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        if (code == -99) sim.Throws.Add(PenumbraIpc.LabelRemoveAllTemporaryModSettings);
        else sim.Codes[PenumbraIpc.LabelRemoveAllTemporaryModSettings] = code;
        ipc.RemoveTemporarySettings();
        Assert.DoesNotContain(sim.Log.Lines, l => l.Level is "Warning" or "Error");
        Assert.DoesNotContain(sim.Log.Lines, l => l.Text.Contains(C1.ToString("D"), StringComparison.OrdinalIgnoreCase));
        int calls = sim.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();
        Assert.Equal(PenumbraIpc.LabelRemoveTemporaryModAll, Assert.Single(sim.Gate.Invocations.Skip(calls)).Label);   // only the try mod's unconditional removal
    }

    [Fact] // [EDGE-penumbra-temp-settings-10]
    public void Ipc_RemoveTemporarySettings_PenumbraGoneAfterWrite_NoWarning()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        using var ipc = sim.Ipc();
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        sim.Throws.Add(PenumbraIpc.LabelRemoveAllTemporaryModSettings);
        ipc.RemoveTemporarySettings();
        Assert.DoesNotContain(sim.Log.Lines, l => l.Level is "Warning" or "Error");
    }

    [Fact] // [EDGE-penumbra-temp-settings-11]
    public void Ipc_RemoveTemporarySettings_NoWrites_NoCalls()
    {
        var sim = new PenumbraTempSim();
        using var ipc = sim.Ipc();
        ipc.RemoveTemporarySettings();
        // nothing written: no settings removed; only the unconditional removal of a leftover try mod [EDGE-cue-gates-try-effects-68]
        Assert.Equal(PenumbraIpc.LabelRemoveTemporaryModAll, Assert.Single(sim.Gate.Invocations).Label);
        Assert.Contains("try temporary mod", Assert.Single(sim.Log.Lines).Text);
    }

    [Fact] // [EDGE-penumbra-temp-settings-12]
    public void Ipc_RemoveTemporarySettings_NoRedraw()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib);
        ipc.RemoveTemporarySettings();
        Assert.Empty(sim.Calls(PenumbraIpc.LabelRedrawObject));
        Assert.Equal(0, sim.Redraws);
    }

    [Theory] // [EDGE-penumbra-temp-settings-14]
    [InlineData(19)]
    [InlineData(3)]
    [InlineData(-99)] // throws
    public void Ipc_RefusedWrite_NotTracked(int code)
    {
        var sim = new PenumbraTempSim();
        sim.SaveIn(C1, "M", true, 0, ("A", "a2"));
        sim.SaveIn(C2, "N", true, 0, ("X", "x1"));
        using var ipc = sim.Ipc();
        if (code == -99) sim.Throws.Add(PenumbraIpc.LabelSetTemporaryModSettings);
        else sim.Codes[PenumbraIpc.LabelSetTemporaryModSettings] = code;
        Assert.False(ipc.SetOption(C1, "M", "M name", "A", "a1").Ok);
        ipc.RemoveTemporarySettings();
        Assert.Empty(sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings));
        sim.Codes.Clear();
        sim.Throws.Clear();
        Assert.True(ipc.SetOption(C2, "N", "N name", "X", "Off").Ok);
        Assert.Empty(sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings));   // no stale cleanup of C1
    }

    [Fact] // [EDGE-penumbra-temp-settings-16]
    public void Ipc_StaleCleanupFails_DroppedNotRetried()
    {
        var sim = new PenumbraTempSim();
        sim.SaveIn(C1, "M", true, 0, ("A", "a2"));
        sim.SaveIn(C2, "M", true, 0, ("A", "a2"));
        using var ipc = sim.Ipc();
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        sim.Throws.Add(PenumbraIpc.LabelRemoveAllTemporaryModSettings);
        Assert.True(ipc.SetOption(C2, "M", "M name", "A", "a1").Ok);
        Assert.Contains(sim.Log.Lines, l => l.Text.Contains("Trigger: collection changed. Result: failed (code -1)."));
        sim.Throws.Clear();
        ipc.SetOption(C2, "M", "M name", "A", "a2");
        Assert.Single(sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings));   // the throwing one; no retry
        ipc.RemoveTemporarySettings();
        Assert.Equal(C2, (Guid)sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings).Last().Args[0]!);
        Assert.Equal(2, sim.Calls(PenumbraIpc.LabelRemoveAllTemporaryModSettings).Count());
    }

    [Fact] // [EDGE-penumbra-temp-settings-17]
    public void Ipc_KeepsPriority_InheritedWrittenAsOwn()
    {
        var pi = new GateRecorder();
        pi.Respond = (label, a) => label switch
        {
            PenumbraIpc.LabelGetCurrentModSettingsWithTemp => (0, ((bool, int, Dictionary<string, List<string>>, bool, bool)?)(true, 5, PenumbraTempSim.Map(("A", ["a2"])), true, false)),
            PenumbraIpc.LabelSetTemporaryModSettings => 0,
            _ => throw new NotSupportedException(label),
        };
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        ipc.SetOption(C1, "M", "M name", "A", "a1");
        var wire = ((bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>))pi.Invocations.Single(i => i.Label == PenumbraIpc.LabelSetTemporaryModSettings).Args[3]!;
        Assert.Equal((false, true, 5), (wire.Item1, wire.Item2, wire.Item3));
        Assert.Equal(new[] { "a1" }, wire.Item4["A"]);
    }

    [Fact] // [AC-penumbra-temp-settings-5][AC-penumbra-temp-settings-6][EDGE-penumbra-temp-settings-19]
    public void Ipc_PlayerEditOnOurEntry_RemovedAtUnload_SavedUnchanged()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"), ("B", "b1"));
        sim.Save("N", false, 0, ("X", "Off"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        sim.PlayerEdit("M", "C", "c1");   // Penumbra's UI edits our entry in place
        var t = sim.Temps[(C1, "M")];
        Assert.Equal((PenumbraIpc.TemporaryKey, "Cue-cumber"), (t.Lock, t.Source));
        Assert.True(sw.Select(Song("M", "A", "a2"), Lib).Ok);   // [EDGE-stop-removes-temp-7]
        var last = sim.Writes().Last().Wire.Options;   // the next write builds on the player's edit
        Assert.Equal(new[] { "c1" }, last["C"]);
        Assert.Equal(new[] { "a2" }, last["A"]);
        ipc.RemoveTemporarySettings();
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.Equal(saved, sim.SavedState());
    }

    // ---- the switcher over real IPC ----

    [Fact] // [AC-penumbra-temp-settings-1][AC-penumbra-temp-settings-3][AC-stop-removes-temp-1]
    public void Switcher_OverIpc_SelectThenSilence_OnlyTemporaryWrites()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"), ("B", "b1"), ("C", "c1"));
        sim.Save("N", true, 0, ("X", "x1"));
        sim.Saved[(C1, "N")].Options["Extra"] = new List<string> { "e1" };
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.Equal("True/0/A=a1;B=Off;C=c1", sim.Temps[(C1, "M")].Settings.Describe());
        Assert.Equal("True/0/Extra=e1;X=Off", sim.Temps[(C1, "N")].Settings.Describe());
        Assert.True(sw.Silence().Ok);
        Assert.Equal(saved, sim.SavedState());
        Assert.Empty(sim.Temps);   // Stop removes all of them ([AC-stop-removes-temp-1])
        var allowed = new[] { PenumbraIpc.LabelGetCollectionForObject, PenumbraIpc.LabelGetCurrentModSettingsWithTemp,
                              PenumbraIpc.LabelSetTemporaryModSettings, PenumbraIpc.LabelRemoveAllTemporaryModSettings };
        Assert.All(sim.Gate.Invocations, i => Assert.Contains(i.Label, allowed));
    }

    [Fact] // [AC-penumbra-temp-settings-8]
    public void Switcher_OverIpc_SongModLocked_FailsWithMessage_NoAdvance()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        sim.TempOf("M", 42, "Other plugin", true, ("A", "a2"));
        sim.Save("N", false, 0, ("X", "Off"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        var r = new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib);
        Assert.False(r.Ok);
        Assert.Equal(Localization.Strings.Penumbra.Locked, r.Error);
        Assert.False(r.EntryProblem);
        Assert.Equal((42, "Other plugin"), (sim.Temps[(C1, "M")].Lock, sim.Temps[(C1, "M")].Source));
        Assert.Equal(new[] { "a2" }, sim.Temps[(C1, "M")].Settings.Options["A"]);
        Assert.Equal(saved, sim.SavedState());
    }

    [Fact] // [EDGE-penumbra-temp-settings-7]
    public void Switcher_OverIpc_ConflictModLocked_WarnsAndSwitches()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "Off"));
        sim.Save("N", true, 0, ("X", "x1"));   // the read sees the saved state: X on
        sim.TempOf("N", 42, "Other plugin", true, ("X", "x1"));
        using var ipc = sim.Ipc();
        var r = new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib);
        Assert.True(r.Ok);
        Assert.Contains(r.Warnings, w => w.Contains(Localization.Strings.Penumbra.Locked));
        Assert.Equal(new[] { "a1" }, sim.Temps[(C1, "M")].Settings.Options["A"]);
        Assert.Equal(42, sim.Temps[(C1, "N")].Lock);
        Assert.Equal(new[] { "x1" }, sim.Temps[(C1, "N")].Settings.Options["X"]);
    }

    [Fact] // [EDGE-penumbra-temp-settings-8]
    public void Switcher_OverIpc_TemporaryDropped_RebuildsOrSilent()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", false, 0, ("A", "Off"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        sw.Select(Song("M", "A", "a1"), Lib);
        sim.DropTemporary("M");
        sim.DropTemporary("N");
        int writes = sim.Writes().Count();
        var silence = sw.Silence();
        Assert.True(silence.Ok);
        Assert.Equal(1, Assert.Single(silence.Writes).Result.Code);   // nothing of Cue-cumber's left to remove
        Assert.Equal(writes, sim.Writes().Count());
        Assert.True(sw.Select(Song("M", "A", "a2"), Lib).Ok);
        Assert.Equal("True/0/A=a2", sim.Temps[(C1, "M")].Settings.Describe());
    }

    [Fact] // [EDGE-penumbra-temp-settings-15]
    public void Switcher_OverIpc_NoCharacter_NoTemporaryCalls()
    {
        var sim = new PenumbraTempSim { CharacterValid = false };
        sim.Save("M", false, 0, ("A", "Off"));
        using var ipc = sim.Ipc();
        Assert.False(new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.All(sim.Gate.Invocations, i => Assert.Equal(PenumbraIpc.LabelGetCollectionForObject, i.Label));
    }

    [Fact] // [EDGE-penumbra-temp-settings-20]
    public void Switcher_OverIpc_EmptyCollection_NoTemporaryCalls()
    {
        var sim = new PenumbraTempSim { PlayerCollection = Guid.Empty };
        sim.Save("M", false, 0, ("A", "Off"));
        using var ipc = sim.Ipc();
        var r = new SongSwitcher(ipc).Select(Song("M", "A", "a1"), Lib);
        Assert.False(r.Ok);
        Assert.Equal(CollectionProblem.NoCollection, r.Collection);
        Assert.All(sim.Gate.Invocations, i => Assert.Equal(PenumbraIpc.LabelGetCollectionForObject, i.Label));
    }

    [Fact] // [AC-penumbra-temp-settings-7][EDGE-stop-removes-temp-4]
    public void Switcher_OverIpc_StopAfterCollectionChange_RemovesFromOld()
    {
        var sim = new PenumbraTempSim();
        sim.SaveIn(C1, "M", false, 0, ("A", "Off"));
        sim.SaveIn(C2, "M", false, 0, ("A", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.True(sim.Temps.ContainsKey((C1, "M")));
        sim.PlayerCollection = C2;
        int from = sim.Gate.Invocations.Count;
        var r = sw.Silence();
        Assert.True(r.Ok);
        Assert.Equal(1, Assert.Single(r.Writes).Result.Code);   // nothing of ours in C2
        var removes = sim.Gate.Invocations.Skip(from).Where(i => i.Label == PenumbraIpc.LabelRemoveAllTemporaryModSettings).Select(i => (Guid)i.Args[0]!);
        Assert.Equal(new[] { C2, C1 }, removes);
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        Assert.Contains(sim.Log.Lines, l => l.Text.Contains("Trigger: collection changed. Result: OK."));
        int calls = sim.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();   // nothing left anywhere
        Assert.Equal(PenumbraIpc.LabelRemoveTemporaryModAll, Assert.Single(sim.Gate.Invocations.Skip(calls)).Label);   // only the try mod's unconditional removal
    }

    [Fact] // [EDGE-penumbra-temp-settings-18]
    public void Switcher_OverIpc_OldBuildSavedState_NeverWritten()
    {
        var sim = new PenumbraTempSim();
        sim.Save("M", true, 0, ("A", "a2"));
        sim.Save("N", false, 0, ("X", "Off"));
        using var ipc = sim.Ipc();
        var sw = new SongSwitcher(ipc);
        Assert.True(sw.Select(Song("M", "A", "a1"), Lib).Ok);
        Assert.Equal("True/0/A=a1", sim.Temps[(C1, "M")].Settings.Describe());
        Assert.True(sw.Silence().Ok);
        Assert.False(sim.Temps.ContainsKey((C1, "M")));
        var allowed = new[] { PenumbraIpc.LabelRemoveTemporaryModAll, PenumbraIpc.LabelGetCollectionForObject, PenumbraIpc.LabelGetCurrentModSettingsWithTemp,
                              PenumbraIpc.LabelSetTemporaryModSettings, PenumbraIpc.LabelRemoveAllTemporaryModSettings };
        ipc.RemoveTemporarySettings();
        Assert.All(sim.Gate.Invocations, i => Assert.Contains(i.Label, allowed));
        Assert.Equal("True/0/A=a2", sim.Saved[(C1, "M")].Describe());
    }

    // ---- source and README pins ----

    [Fact] // [AC-penumbra-temp-settings-1] [AC-missing-meta-8]
    public void Source_NoPermanentSettingLabels()
    {
        // The one exception (ADR 0002): DJ mod updates re-select a player's choices after an update moved them. The saved-settings
        // labels live only in PenumbraIpc's IPenumbraModAdmin, and only ModUpdate calls its settings members.
        string root = PlayEmoteTests.SourceRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            string src = File.ReadAllText(file);
            if (rel != "Penumbra/PenumbraIpc.cs")
                foreach (var label in new[] { "\"Penumbra.TrySetMod", "\"Penumbra.TrySetModSetting", "\"Penumbra.GetCurrentModSettings.V5" })
                    Assert.False(src.Contains(label, StringComparison.Ordinal), $"{rel} uses {label}");
            bool updater = rel is "Penumbra/PenumbraIpc.cs" or "Penumbra/IPenumbraModAdmin.cs" || rel.StartsWith("ModUpdate/");
            if (!updater)
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(src, @"\b(SaveChoice|OwnSettings|AddMod)\(|\bLabel(TrySetModSettings|GetCurrentModSettings|AddMod)\b"),
                             $"{rel} reaches saved settings");
        }
        string ipc = File.ReadAllText(Path.Combine(root, "Penumbra", "PenumbraIpc.cs"));
        Assert.DoesNotContain("\"Penumbra.TrySetModSetting.", ipc);   // whole-group choices only, through TrySetModSettings
    }

    [Fact] // [AC-penumbra-temp-settings-6]
    public void Source_PluginDisposePassesRemoveTemporarySettings()
    {
        string src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Plugin.cs"));
        int run = src.IndexOf("ShutdownSequence.Run(", StringComparison.Ordinal);
        Assert.True(run >= 0);
        int end = src.IndexOf("log);", run, StringComparison.Ordinal);
        Assert.Contains("penumbra.RemoveTemporarySettings", src[run..end]);
    }

    [Fact] // [AC-penumbra-temp-settings-10][AC-penumbra-temp-settings-5] (narrowed: edits also end at Stop) [AC-stop-removes-temp-9]
    public void Readme_TemporarySettings()
    {
        var readme = Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        foreach (var s in new[]
        {
            "Every change Cue-cumber makes in Penumbra for playback is a temporary setting, and your saved collection is never changed for it.",
            "The exceptions are DJ mod updates and Effects (below): after an update, or an effect you add or uninstall, moves an option in Pickles' DJ mod, Cue-cumber re-selects your choice for it in your saved collection, and an effect it adds is never left selected.",
            "While a song is on, with Penumbra's mods tab on your character's collection, the mod shows as temporarily set by Cue-cumber.",
            "Changes you make in that mod's settings in Penumbra while it shows this go into Cue-cumber's temporary setting: they aren't saved, and they end when you press Stop, when the queue runs out, or when Cue-cumber unloads.",
            "Penumbra's right-click Disable Temporarily makes a temporary setting of your own instead, which stays until Penumbra restarts or the next song switch replaces it; Stop leaves it in place.",
            "To change your saved settings, click the 'temporarily set by Cue-cumber' bar in Penumbra to remove the temporary setting first; the next song switch sets it again.",
            "Unloading or turning off Cue-cumber removes its temporary settings; your own settings come back at your next redraw.",
            "Cue-cumber builds before temporary settings enabled the mod and changed the song in your saved collection, so a song may still be selected there; those changes stay until you change them in Penumbra.",
            "Penumbra drops temporary settings when it reloads a mod",
            "A temporary setting you or another plugin had on a song mod is replaced by Cue-cumber's, and isn't restored when you press Stop or Cue-cumber unloads.",
        })
            Assert.Contains(s, readme);
        Assert.DoesNotContain("installed and enabled in your character's collection", readme);
        Assert.DoesNotContain("You can still change or remove them", readme);
    }
}
