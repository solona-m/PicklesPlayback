using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>A mod with thousands of groups: a write names few of them, and Penumbra ends up with the same settings as if all were named.</summary>
public class ManyGroupsTests
{
    private const int Many = 17000;
    private static readonly Guid C1 = PenumbraTempSim.C1;

    // The sim's Structure is what Penumbra has loaded: it fills in every group a write leaves out.
    private static PenumbraTempSim Sim(int groups = Many)
    {
        var map = Enumerable.Range(0, groups - 3).ToDictionary(i => "Wing fit " + i, _ => new List<string> { "Off" }, StringComparer.Ordinal);
        map["Dances"] = ["None"];
        map["Jar"] = ["Jar 1"];
        map["Multi"] = ["a", "b"];
        var sim = new PenumbraTempSim { Structure = { ["Big"] = map } };
        sim.Save("Big", true, 9999, ("Wing fit 3", "On"), ("Jar", "Jar 7"));
        return sim;
    }

    private static List<IReadOnlyDictionary<string, IReadOnlyList<string>>> Sent(PenumbraTempSim sim) =>
        sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings)
           .Select(i => (((bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>))i.Args[3]!).Item4).ToList();

    private static IpcResult Set(PenumbraIpc ipc, string group, params string[] options) =>
        ipc.SetOptions(C1, "Big", "Big", new Dictionary<string, IReadOnlyList<string>?> { [group] = options }, null);

    // What Penumbra has now: the temporary setting with the mod's defaults filled in.
    private static Dictionary<string, string> Now(PenumbraTempSim sim)
    {
        var map = sim.Structure["Big"].ToDictionary(g => g.Key, g => string.Join(",", g.Value), StringComparer.Ordinal);
        foreach (var (g, o) in sim.Temps[(C1, "Big")].Settings.Options) map[g] = string.Join(",", o);
        return map;
    }

    private static Dictionary<string, string> Expected(PenumbraTempSim sim, params (string Group, string Value)[] set)
    {
        var map = sim.Structure["Big"].ToDictionary(g => g.Key, g => string.Join(",", g.Value), StringComparer.Ordinal);
        map["Wing fit 3"] = "On";
        map["Jar"] = "Jar 7";
        foreach (var (g, v) in set) map[g] = v;
        return map;
    }

    [Fact]
    public void ManyGroups_SeveralWrites_SameSettingsAndFewNamed()
    {
        var sim = Sim();
        using var ipc = sim.Ipc();
        Assert.True(Set(ipc, "Dances", "Hips").Ok);
        Assert.Equal(Expected(sim, ("Dances", "Hips")), Now(sim));
        Assert.True(Set(ipc, "Multi").Ok);   // nothing on isn't its default
        Assert.Equal(Expected(sim, ("Dances", "Hips"), ("Multi", "")), Now(sim));
        Assert.True(Set(ipc, "Jar", "Jar 1").Ok);   // back to a default
        Assert.Equal(Expected(sim, ("Dances", "Hips"), ("Multi", ""), ("Jar", "Jar 1")), Now(sim));
        Assert.All(Sent(sim), s => Assert.InRange(s.Count, 1, 4));
        var t = sim.Temps[(C1, "Big")].Settings;
        Assert.Equal((true, 9999), (t.Enabled, t.Priority));
    }

    [Fact]
    public void ManyGroups_ChangeIsAlwaysNamed()
    {
        // A choice Penumbra doesn't have is still refused, and nothing else is written.
        var sim = Sim();
        using var ipc = sim.Ipc();
        sim.Codes[PenumbraIpc.LabelSetTemporaryModSettings] = 5;
        Assert.False(Set(ipc, "Dances", "New dance").Ok);
        var only = Assert.Single(Assert.Single(Sent(sim)));
        Assert.Equal(("Dances", "New dance"), (only.Key, only.Value.Single()));
        Assert.Empty(sim.Temps);
    }

    [Theory]
    [InlineData(PenumbraIpc.LabelGetCurrentModSettingsWithTemp)]   // the read-back fails
    [InlineData(PenumbraIpc.LabelSetTemporaryModSettings)]         // the second write is refused
    public void ManyGroups_SecondStepFails_WholeMapWritten(string label)
    {
        var sim = Sim();
        using var ipc = sim.Ipc();
        var real = sim.Gate.Respond;
        int calls = 0;
        sim.Gate.Respond = (l, a) =>
        {
            if (l != label || ++calls != 2) return real!(l, a);
            return l == PenumbraIpc.LabelSetTemporaryModSettings ? 5 : (object)(5, ((bool, int, Dictionary<string, List<string>>, bool, bool)?)null);
        };
        Assert.True(Set(ipc, "Dances", "Hips").Ok);
        Assert.Equal(Many, Sent(sim)[^1].Count);
        Assert.Equal(Expected(sim, ("Dances", "Hips")), Now(sim));
    }

    [Fact]
    public void ManyGroups_ReadBackThrows_WholeMapWritten()
    {
        var sim = Sim();
        using var ipc = sim.Ipc();
        var real = sim.Gate.Respond;
        int reads = 0;
        sim.Gate.Respond = (l, a) => l == PenumbraIpc.LabelGetCurrentModSettingsWithTemp && ++reads == 2
            ? throw new InvalidOperationException("IPC not ready") : real!(l, a);
        Assert.True(Set(ipc, "Dances", "Hips").Ok);
        Assert.Equal(Many, Sent(sim)[^1].Count);
        Assert.Equal(Expected(sim, ("Dances", "Hips")), Now(sim));
        ipc.RemoveTemporarySettings();   // the unload
        Assert.Empty(sim.Temps);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManyGroups_EveryLaterWriteFails_NothingLeftReset(bool throws)
    {
        var sim = Sim();
        using var ipc = sim.Ipc();
        var real = sim.Gate.Respond;
        int writes = 0;
        sim.Gate.Respond = (l, a) => l != PenumbraIpc.LabelSetTemporaryModSettings || ++writes == 1 ? real!(l, a)
            : throws ? throw new InvalidOperationException("IPC not ready") : 5;
        Assert.False(Set(ipc, "Dances", "Hips").Ok);
        Assert.Equal(3, writes);
        Assert.Empty(sim.Temps);   // the saved settings apply
    }

    [Fact]
    public void ManyGroups_TurnedOn_KeepsChoices()
    {
        var sim = Sim();
        sim.Save("Big", false, 9999, ("Wing fit 3", "On"), ("Jar", "Jar 7"));
        using var ipc = sim.Ipc();
        Assert.True(ipc.SetOptions(C1, "Big", "Big", new Dictionary<string, IReadOnlyList<string>?>(), true).Ok);
        Assert.True(sim.Temps[(C1, "Big")].Settings.Enabled);
        Assert.Equal(Expected(sim), Now(sim));
    }

    [Fact]
    public void ManyGroups_StopRestores()
    {
        var sim = Sim();
        using var ipc = sim.Ipc();
        string saved = sim.SavedState();
        Assert.True(Set(ipc, "Dances", "Hips").Ok);
        var again = ipc.SetOptionsIfOurs(C1, "Big", "Big", new Dictionary<string, IReadOnlyList<string>?> { ["Dances"] = null }, null);
        Assert.Equal(TempWrite.Written, again.Outcome);
        Assert.Equal(Expected(sim), Now(sim));
        Assert.True(ipc.RestoreSavedSettings(C1).Ok);
        Assert.Empty(sim.Temps);
        Assert.Equal(saved, sim.SavedState());
    }

    [Fact]
    public void FewGroups_OneWriteWithTheWholeMap()
    {
        var sim = Sim(TemporarySettings.ManyGroups);
        using var ipc = sim.Ipc();
        Assert.True(Set(ipc, "Dances", "Hips").Ok);
        Assert.Equal(TemporarySettings.ManyGroups, Assert.Single(Sent(sim)).Count);
    }
}
