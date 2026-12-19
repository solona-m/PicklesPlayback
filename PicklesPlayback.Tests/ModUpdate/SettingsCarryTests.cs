using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

public class SettingsCarryTests
{
    private static readonly Guid C = Guid.NewGuid();

    /// <summary>What Penumbra reads back after a reload: the old positions applied to the new groups (FixAll clamps only).</summary>
    private static Dictionary<string, List<string>> Positional(Dictionary<string, List<string>> before, JsonObject oldMeta, JsonObject newMeta)
    {
        var oldGroups = oldMeta["Groups"]!.AsArray().OfType<JsonObject>().ToList();
        var newGroups = newMeta["Groups"]!.AsArray().OfType<JsonObject>().ToList();
        var result = new Dictionary<string, List<string>>();
        for (int i = 0; i < newGroups.Count; i++)
        {
            var names = newGroups[i]["Options"]!.AsArray().Select(o => o!["Name"]!.GetValue<string>()).ToList();
            List<string> chosen = [];
            if (i < oldGroups.Count && before.TryGetValue(oldGroups[i]["Name"]!.GetValue<string>(), out var was))
            {
                var oldNames = oldGroups[i]["Options"]!.AsArray().Select(o => o!["Name"]!.GetValue<string>()).ToList();
                chosen = was.Select(n => oldNames.IndexOf(n)).Where(x => x >= 0 && x < names.Count).Select(x => names[x]).ToList();
            }
            result[newGroups[i]["Name"]!.GetValue<string>()] = chosen;
        }
        return result;
    }

    private static Dictionary<string, List<string>> Apply(Dictionary<string, List<string>> after, List<SettingWrite> writes)
    {
        foreach (var w in writes) after[w.Group] = w.Options.ToList();
        return after;
    }

    private static Dictionary<string, List<string>> Run(Dictionary<string, List<string>> before, JsonObject oldMeta, JsonObject newMeta, out List<SettingWrite> writes)
    {
        var after = Positional(before, oldMeta, newMeta);
        writes = SettingsCarry.Plan(C, before, oldMeta, newMeta, after);
        return Apply(after, writes);
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-9]
    public void SingleIndexShiftReselectsById()
    {
        var old = V1().Meta;
        var nu = (JsonObject)old.DeepClone();
        Find(nu, "Venue")["Options"]!.AsArray().Insert(0, Option("Comet"));
        var r = Run(new() { ["Venue"] = ["Nebula"], ["Lights"] = ["Spots"], ["Table"] = ["Pickles Table"] }, old, nu, out _);
        Assert.Equal(["Nebula"], r["Venue"]);
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-9]
    public void MultiBitmaskShiftReselectsById()
    {
        var old = V1().Meta;
        var nu = (JsonObject)old.DeepClone();
        Find(nu, "Lights")["Options"]!.AsArray().Insert(0, Option("Strobe"));
        var r = Run(new() { ["Venue"] = ["Off"], ["Lights"] = ["Lasers"], ["Table"] = ["Pickles Table"] }, old, nu, out _);
        Assert.Equal(["Lasers"], r["Lights"]);
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-10]
    public void RenamedOptionFollowsId()
    {
        var old = V1().Meta;
        var nu = (JsonObject)old.DeepClone();
        FindOption(nu, "Venue", "Nebula")["Name"] = "Nebula Deluxe";
        var r = Run(new() { ["Venue"] = ["Nebula"], ["Lights"] = [], ["Table"] = ["Pickles Table"] }, old, nu, out _);
        Assert.Equal(["Nebula Deluxe"], r["Venue"]);
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-11]
    public void OnlyDifferingGroupsWritten()
    {
        var old = V1().Meta;
        var nu = (JsonObject)old.DeepClone();
        Find(nu, "Venue")["Options"]!.AsArray().Insert(0, Option("Comet"));
        Run(new() { ["Venue"] = ["Nebula"], ["Lights"] = ["Spots"], ["Table"] = ["Pickles Table"] }, old, nu, out var writes);
        Assert.Equal(["Venue"], writes.Select(w => w.Group).ToList());
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-11]
    public void InheritedCollectionsUntouched()
    {
        // an inheriting collection has no own settings: the updater never builds a plan for it
        var old = V1().Meta;
        Assert.Empty(SettingsCarry.Plan(C, new Dictionary<string, List<string>>(), old, old, new Dictionary<string, List<string>>()));
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-67]
    public void InsertedGroupGetsDefaultNotShiftedValue()
    {
        var old = V1().Meta;
        var nu = (JsonObject)old.DeepClone();
        nu["Groups"]!.AsArray().Insert(0, Group("Fog", "Single", 1, Option("None"), Option("Thick")));
        var r = Run(new() { ["Venue"] = ["Nebula"], ["Lights"] = ["Lasers"], ["Table"] = ["Pickles Table"] }, old, nu, out _);
        Assert.Equal(["Thick"], r["Fog"]);
        Assert.Equal(["Nebula"], r["Venue"]);
        Assert.Equal(["Lasers"], r["Lights"]);
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-67]
    public void CollisionRenamedGroupGetsDefault()
    {
        var old = V1().Meta;
        old["Groups"]!.AsArray().Add(new JsonObject { ["Name"] = "Fog", ["Type"] = "Single", ["Options"] = new JsonArray(new JsonObject { ["Name"] = "Mine" }) });
        var nu = (JsonObject)old.DeepClone();
        nu["Groups"]!.AsArray().Insert(0, Group("Fog (6.46)", "Single", 1, Option("None"), Option("Thick")));
        var r = Run(new() { ["Venue"] = ["Nebula"], ["Lights"] = [], ["Table"] = ["Pickles Table"], ["Fog"] = ["Mine"] }, old, nu, out _);
        Assert.Equal(["Thick"], r["Fog (6.46)"]);
        Assert.Equal(["Mine"], r["Fog"]);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-47]
    public void UsesFinalNamesAfterCollision()
    {
        var b = V1().Meta;
        var l = (JsonObject)b.DeepClone();
        Find(l, "Venue")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = "Comet", ["Files"] = new JsonObject() });
        var u = (JsonObject)b.DeepClone();
        Find(u, "Venue")["Options"]!.AsArray().Insert(0, Option("Comet"));
        var merged = MetaMerge.Merge(b, l, u, Ident, "6.46").Merged;
        var r = Run(new() { ["Venue"] = ["Comet"], ["Lights"] = [], ["Table"] = ["Pickles Table"] }, l, merged, out _);
        Assert.Equal(["Comet"], r["Venue"]);   // the player's own Comet, not "Comet (6.46)"
    }
}
