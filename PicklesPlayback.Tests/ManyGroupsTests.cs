using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>A mod with thousands of groups: a write names only the ones not at their default, and Penumbra ends up with the same settings.</summary>
public class ManyGroupsTests
{
    private const int Many = 17000;
    private static readonly string[] Off = ["Off"];

    private static Dictionary<string, List<string>> Defaults(int n)
    {
        var map = Enumerable.Range(0, n).ToDictionary(i => "Wing fit " + i, _ => new List<string> { "Off" }, StringComparer.Ordinal);
        map["Dances"] = ["None"];
        map["Jar"] = ["Jar 1"];
        map["Multi"] = ["a", "b"];
        return map;
    }

    private static PenumbraTempSim Sim(int n)
    {
        var sim = new PenumbraTempSim { Structure = { ["Big"] = Defaults(n) } };
        sim.Save("Big", true, 9999, ("Wing fit 3", "On"));
        return sim;
    }

    private static Dictionary<string, IReadOnlyList<string>> Known(Dictionary<string, List<string>> d) =>
        d.ToDictionary(x => x.Key, x => (IReadOnlyList<string>)x.Value, StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Sent(PenumbraTempSim sim) =>
        (((bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>))sim.Calls(PenumbraIpc.LabelSetTemporaryModSettings).Last().Args[3]!).Item4;

    private static IReadOnlyDictionary<string, IReadOnlyList<string>?> Change(string group, params string[] options) =>
        new Dictionary<string, IReadOnlyList<string>?> { [group] = options };

    [Fact]
    public void ManyGroups_OnlyNonDefaultsAreNamed()
    {
        var sim = Sim(Many);
        using var ipc = sim.Ipc();
        ipc.GroupDefaults = _ => Known(sim.Structure["Big"]);
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Dances", "Hips"), null).Ok);
        var sent = Sent(sim);
        Assert.Equal(["Dances", "Wing fit 3"], sent.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Hips"], sent["Dances"]);
        Assert.Equal(["On"], sent["Wing fit 3"]);   // the player's own choice isn't reset
        // A second write keeps the first one's choice, and going back to a default drops only that group.
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Jar", "Jar 2"), null).Ok);
        Assert.Equal(["Dances", "Jar", "Wing fit 3"], Sent(sim).Keys.Order(StringComparer.Ordinal));
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Dances", "None"), null).Ok);
        Assert.Equal(["Jar", "Wing fit 3"], Sent(sim).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ManyGroups_EmptyMultiIsNotItsDefault()
    {
        var sim = Sim(Many);
        using var ipc = sim.Ipc();
        ipc.GroupDefaults = _ => Known(sim.Structure["Big"]);
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Multi"), null).Ok);
        Assert.Empty(Sent(sim)["Multi"]);
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Multi", "b", "a"), null).Ok);
        Assert.False(Sent(sim).ContainsKey("Multi"));   // the order of a multi-select doesn't matter
    }

    [Fact]
    public void ManyGroups_UnknownDefaultIsStillNamed()
    {
        var sim = Sim(Many);
        using var ipc = sim.Ipc();
        var known = Known(sim.Structure["Big"]);
        known.Remove("Jar");
        ipc.GroupDefaults = _ => known;
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Dances", "Hips"), null).Ok);
        Assert.Equal(["Jar 1"], Sent(sim)["Jar"]);
        ipc.GroupDefaults = _ => null;   // the mod was never read
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Dances", "Hips"), null).Ok);
        Assert.Equal(Many + 3, Sent(sim).Count);
    }

    [Fact]
    public void FewGroups_WholeMapAsBefore()
    {
        var sim = Sim(TemporarySettings.ManyGroups - 3);
        using var ipc = sim.Ipc();
        ipc.GroupDefaults = _ => throw new InvalidOperationException("not needed");
        Assert.True(ipc.SetOptions(PenumbraTempSim.C1, "Big", "Big", Change("Dances", "Hips"), null).Ok);
        Assert.Equal(TemporarySettings.ManyGroups, Sent(sim).Count);
    }

    [Fact]
    public void GroupDefaults_NameUsedTwiceLeftOut()
    {
        SongGroup G(string name, IReadOnlyList<string>? d) => new("M", name, [], null, GroupType.Single, d);
        var read = new ModReadResult("M", "M", true, [G("A", Off), G("a", ["On"]), G("B", Off), G("C", null), G("Route", Off) with { Route = true }], []);
        var d = read.GroupDefaults();
        Assert.Equal(["B", "Route"], d.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Off, d["b"]);
    }

    [Fact]
    public void Source_PluginGivesPenumbraTheDefaults()
    {
        string src = File.ReadAllText(Path.Combine(RepoRoot(), "PicklesPlayback", "Plugin.cs"));
        Assert.Contains("penumbra.GroupDefaults = controller.GroupDefaultsOf;", src);
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d!.FullName;
    }
}
