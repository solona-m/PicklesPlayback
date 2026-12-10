using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The Penumbra layer for dances &amp; VFX: the multi-group builder, PenumbraIpc's new calls over the Penumbra model.</summary>
public class CuePenumbraTests
{
    private static readonly Guid C1 = PenumbraTempSim.C1;

    private static IReadOnlyDictionary<string, IReadOnlyList<string>?> G(params (string Group, string[]? Options)[] g) =>
        g.ToDictionary(x => x.Group, x => (IReadOnlyList<string>?)x.Options);

    [Fact] // [EDGE-dances-vfx-37]
    public void TemporarySettings_WithOptions_CaseInsensitive_NullDrops_EmptyKept_NoMutation()
    {
        var map = PenumbraTempSim.Map(("Dances", ["Maitake"]), ("Flamethrower", ["Red"]), ("VFX Options", ["Lasers"]));
        var s = TemporarySettings.From((true, 3, map, false, true));
        var next = s.WithOptions(G(("dances", new[] { "Run It Down" }), ("Flamethrower", null), ("VFX Options", Array.Empty<string>()), ("New", new[] { "x" })));
        Assert.Equal(new[] { "Run It Down" }, next.Options["Dances"]);   // the spelling Penumbra has is kept
        Assert.False(next.Options.ContainsKey("dances"));
        Assert.False(next.Options.ContainsKey("Flamethrower"));            // null drops the key: back to its default
        Assert.Empty(next.Options["VFX Options"]);                          // an empty Multi list stays
        Assert.Equal(new[] { "x" }, next.Options["New"]);
        Assert.Equal((true, 3), (next.Enabled, next.Priority));
        Assert.Equal(new[] { "Maitake" }, map["Dances"]);                   // nothing it was given changes
        Assert.Equal(3, s.Options.Count);
        Assert.False(next.WithEnabled(false).Enabled);
    }

    [Fact] // [AC-dances-vfx-12]
    public void PenumbraIpc_SetOptions_OneWriteFullMap_SavedUnchanged()
    {
        var sim = new PenumbraTempSim();
        sim.Save("Pickles", true, 5, ("Dances", "Maitake"), ("Flamethrower", "Off"), ("Snow", "Light"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        var r = ipc.SetOptions(C1, "Pickles", "P", G(("Dances", new[] { "Run It Down" }), ("Flamethrower", new[] { "Red" })), null);
        Assert.True(r.Ok);
        var w = Assert.Single(sim.Writes());
        Assert.Equal(("Pickles", "Cue-cumber", PenumbraIpc.TemporaryKey), (w.Mod, w.Source, w.Key));
        Assert.Equal((false, true, 5), (w.Wire.Inherit, w.Wire.Enabled, w.Wire.Priority));
        Assert.Equal(new[] { "Run It Down" }, w.Wire.Options["Dances"]);
        Assert.Equal(new[] { "Red" }, w.Wire.Options["Flamethrower"]);
        Assert.Equal(new[] { "Light" }, w.Wire.Options["Snow"]);   // the rest of the map as read
        Assert.Equal(saved, sim.SavedState());
        // Enabled is written only when asked.
        ipc.SetOptions(C1, "Pickles", "P", G(), false);
        Assert.False(sim.Writes().Last().Wire.Enabled);
        Assert.Equal(saved, sim.SavedState());
    }

    [Fact] // [AC-dances-vfx-13]
    public void PenumbraIpc_RemoveOwnTemporary_LabelsTypesPinned_QueryThenRemove()
    {
        Assert.Equal("Penumbra.RemoveTemporaryModSettings.V5", PenumbraIpc.LabelRemoveTemporaryModSettings);
        Assert.Equal("Penumbra.QueryTemporaryModSettings.V5", PenumbraIpc.LabelQueryTemporaryModSettings);
        var pi = new GateRecorder();
        using (new PenumbraIpc(pi.Create(), new FakeLog()))
        {
            Assert.Equal(new[] { typeof(Guid), typeof(string), typeof(string), typeof(int), typeof(int) }, pi.Gates[PenumbraIpc.LabelRemoveTemporaryModSettings]);
            Assert.Equal(new[] { typeof(Guid), typeof(string), typeof(string), typeof(int),
                                 typeof((int, (bool, bool, int, Dictionary<string, List<string>>)?, string)) }, pi.Gates[PenumbraIpc.LabelQueryTemporaryModSettings]);
        }
        var sim = new PenumbraTempSim();
        sim.Save("Pickles", false, 0);
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        Assert.Equal(TempRemoval.NoneThere, ipc.RemoveOwnTemporary(C1, "Pickles", "P").Outcome);
        Assert.Empty(sim.Calls(PenumbraIpc.LabelRemoveTemporaryModSettings));
        ipc.SetOptions(C1, "Pickles", "P", G(("Dances", new[] { "Run It Down" })), true);
        var (outcome, result) = ipc.RemoveOwnTemporary(C1, "Pickles", "P");
        Assert.Equal(TempRemoval.Removed, outcome);
        Assert.True(result.Ok);
        var q = sim.Calls(PenumbraIpc.LabelQueryTemporaryModSettings).Last();
        Assert.Equal(PenumbraIpc.TemporaryKey, (int)q.Args[3]!);
        Assert.Equal(PenumbraIpc.TemporaryKey, (int)sim.Calls(PenumbraIpc.LabelRemoveTemporaryModSettings).Single().Args[3]!);
        Assert.Empty(sim.Temps);
        Assert.Equal(saved, sim.SavedState());
    }

    [Fact] // [EDGE-dances-vfx-48]
    public void PenumbraIpc_RemoveOwnTemporary_NotOurs_NoRemoveCall()
    {
        var sim = new PenumbraTempSim();
        sim.Save("Pickles", true, 0);
        sim.TempOf("Pickles", 0, "Glamourer", true, ("Dances", "Maitake"));   // unlocked, another source
        using var ipc = sim.Ipc();
        Assert.Equal(TempRemoval.NotOurs, ipc.RemoveOwnTemporary(C1, "Pickles", "P").Outcome);
        Assert.Empty(sim.Calls(PenumbraIpc.LabelRemoveTemporaryModSettings));   // a blind remove would have cleared it
        Assert.Equal("Glamourer", sim.Temps[(C1, "Pickles")].Source);
    }

    [Fact] // [EDGE-dances-vfx-49][EDGE-dances-vfx-69]
    public void PenumbraIpc_RemoveOwnTemporary_FailureLoggedInfoRedacted_Failed()
    {
        var sim = new PenumbraTempSim();
        sim.Save("Pickles", true, 0);
        using var ipc = sim.Ipc();
        ipc.SetOptions(C1, "Pickles", "P", G(("Dances", new[] { "x" })), null);
        sim.Throws.Add(PenumbraIpc.LabelQueryTemporaryModSettings);
        var (outcome, result) = ipc.RemoveOwnTemporary(C1, "Pickles", "P");
        Assert.Equal(TempRemoval.Failed, outcome);
        Assert.False(result.Ok);
        var line = Assert.Single(sim.Log.Lines, l => l.Text.Contains("RemoveTemporaryModSettings failed"));
        Assert.Equal("Info", line.Level);
        Assert.DoesNotContain(C1.ToString(), line.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<collection>", line.Text);
        // The remove itself refused: Failed too.
        sim.Throws.Clear();
        sim.Codes[PenumbraIpc.LabelRemoveTemporaryModSettings] = 19;
        Assert.Equal(TempRemoval.Failed, ipc.RemoveOwnTemporary(C1, "Pickles", "P").Outcome);
        Assert.Contains(sim.Log.Lines, l => l.Level == "Info" && l.Text.Contains("code 19"));
    }

    [Fact] // [AC-dances-vfx-13]
    public void PenumbraIpc_CurrentSettings_CarriesTemporaryFlag()
    {
        var sim = new PenumbraTempSim();
        sim.Save("Pickles", true, 0, ("Dances", "Maitake"));
        using var ipc = sim.Ipc();
        Assert.False(ipc.CurrentSettings(C1, "Pickles", "P").State!.Temporary);
        sim.TempOf("Pickles", 0, "Glamourer", true, ("Dances", "Run It Down"));
        var s = ipc.CurrentSettings(C1, "Pickles", "P").State!;
        Assert.True(s.Temporary);
        Assert.Equal("Run It Down", s.SelectedIn("Dances"));
    }

    [Fact] // [AC-dances-vfx-12]
    public void PenumbraTempSim_Structure_FillsDefaultsOnlyForRegisteredMods()
    {
        var sim = new PenumbraTempSim();
        sim.Save("Mixed", true, 0, ("Songs", "Off"));
        sim.Save("Other", true, 0, ("Songs", "Off"));
        sim.Structure["Mixed"] = PenumbraTempSim.Map(("Songs", ["Off"]), ("Dance Animations", ["Hips"]), ("VFX Options", []));
        using var ipc = sim.Ipc();
        var mixed = ipc.CurrentSettings(C1, "Mixed", "M").State!;
        Assert.Equal(new[] { "Hips" }, mixed.Selected["Dance Animations"]);
        Assert.Empty(mixed.Selected["VFX Options"]);
        Assert.Equal(new[] { "Songs" }, ipc.CurrentSettings(C1, "Other", "O").State!.Selected.Keys);
    }
}
