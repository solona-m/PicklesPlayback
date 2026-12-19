using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

public class MetaMergeTests
{
    private static JsonObject Base() => V1().Meta;
    private static JsonObject Copy(JsonObject m) => (JsonObject)m.DeepClone();
    private static MergeResult Merge(JsonObject b, JsonObject l, JsonObject u) => MetaMerge.Merge(b, l, u, Ident, "6.46");
    private static List<string> Names(JsonObject meta, string group) =>
        Find(meta, group)["Options"]!.AsArray().Select(o => o!["Name"]!.GetValue<string>()).ToList();
    private static List<string> GroupNames(JsonObject meta) => meta["Groups"]!.AsArray().Select(g => g!["Name"]!.GetValue<string>()).ToList();

    [Fact] // [AC-dj-mod-autoupdate-5]
    public void KeepsUserAddedGroupsAndOptions()
    {
        var b = Base();
        var l = Copy(b);
        l["Groups"]!.AsArray().Add(new JsonObject { ["Name"] = "My Songs", ["Type"] = "Single", ["Options"] = new JsonArray() });
        Find(l, "Venue")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = "Mine", ["Files"] = new JsonObject() });
        var u = Copy(b);
        FindOption(u, "Venue", "Nebula")["Files"]!["vfx/venue.avfx"] = "venue/nebula2.avfx";
        var r = Merge(b, l, u).Merged;
        Assert.Contains("My Songs", GroupNames(r));
        Assert.Contains("Mine", Names(r, "Venue"));
        Assert.Equal("venue/nebula2.avfx", FindOption(r, "Venue", "Nebula")["Files"]!["vfx/venue.avfx"]!.GetValue<string>());
    }

    [Fact] // [AC-dj-mod-autoupdate-5]
    public void KeepsUserFilesKeysInUpstreamOption()
    {
        var b = Base();
        var l = Copy(b);
        FindOption(l, "Table", "Pickles Table")["Files"]!["bg/frame1.atex"] = "ppe-table-animation/f1.atex";
        var u = Copy(b);
        FindOption(u, "Table", "Pickles Table")["Files"]!["bg/table.mdl"] = "common/4/table2.mdl";
        var files = FindOption(Merge(b, l, u).Merged, "Table", "Pickles Table")["Files"]!;
        Assert.Equal("ppe-table-animation/f1.atex", files["bg/frame1.atex"]!.GetValue<string>());
        Assert.Equal("common/4/table2.mdl", files["bg/table.mdl"]!.GetValue<string>());
    }

    [Fact] // [AC-dj-mod-autoupdate-5] [EDGE-dj-mod-autoupdate-3]
    public void UserDeletedOptionStaysDeleted()
    {
        var b = Base();
        var l = Copy(b);
        var opts = Find(l, "Venue")["Options"]!.AsArray();
        opts.RemoveAt(opts.Select(o => o!["Name"]!.GetValue<string>()).ToList().IndexOf("Aurora"));
        var u = Copy(b);
        FindOption(u, "Venue", "Aurora")["Files"]!["vfx/venue.avfx"] = "venue/aurora2.avfx";
        var r = Merge(b, l, u);
        Assert.DoesNotContain("Aurora", Names(r.Merged, "Venue"));
        Assert.Contains(r.Notes, n => n.Kind == MergeNoteKind.StayedDeleted);
    }

    [Fact] // [AC-dj-mod-autoupdate-6] [EDGE-dj-mod-autoupdate-4]
    public void SameFieldConflictKeepsUser_OtherChangesApply()
    {
        var b = Base();
        var l = Copy(b);
        FindOption(l, "Venue", "Nebula")["Files"]!["vfx/venue.avfx"] = "mine/nebula.avfx";
        var u = Copy(b);
        FindOption(u, "Venue", "Nebula")["Files"]!["vfx/venue.avfx"] = "venue/nebula2.avfx";
        FindOption(u, "Venue", "Nebula")["Description"] = "new";
        var r = Merge(b, l, u);
        var n = FindOption(r.Merged, "Venue", "Nebula");
        Assert.Equal("mine/nebula.avfx", n["Files"]!["vfx/venue.avfx"]!.GetValue<string>());
        Assert.Equal("new", n["Description"]!.GetValue<string>());
        Assert.Contains(r.Notes, x => x.Kind == MergeNoteKind.KeptYourChange);
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-9]
    public void DefaultSettingsRemappedById()
    {
        var b = Base();
        var l = Copy(b);
        Find(l, "Venue")["DefaultSettings"] = 2;   // the player picked Nebula as default
        var u = Copy(b);
        Find(u, "Venue")["Options"]!.AsArray().Insert(0, Option("Comet"));
        var r = Merge(b, l, u).Merged;
        Assert.Equal(3, Find(r, "Venue")["DefaultSettings"]!.GetValue<int>());
        Assert.Equal("Nebula", Names(r, "Venue")[3]);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-8]
    public void UpstreamDeletedGroupWithUserOptionsKeepsUserOptions()
    {
        var b = Base();
        var l = Copy(b);
        Find(l, "Lights")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = "My Strobe", ["Files"] = new JsonObject() });
        var u = Copy(b);
        var g = u["Groups"]!.AsArray();
        g.RemoveAt(GroupNames(u).IndexOf("Lights"));
        var r = Merge(b, l, u).Merged;
        Assert.Contains("My Strobe", Names(r, "Lights"));
        Assert.DoesNotContain("Spots", Names(r, "Lights"));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-35]
    public void IdlessUserItemsAreUserAdded()
    {
        var b = Base();
        var l = Copy(b);
        Find(l, "Venue")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = "Nebula 2", ["Files"] = new JsonObject() });
        var u = Copy(b);
        u["Groups"]!.AsArray().Add(Group("Extra", "Single", 0, Option("X")));
        var r = Merge(b, l, u).Merged;
        Assert.Contains("Nebula 2", Names(r, "Venue"));
        Assert.Contains("Extra", GroupNames(r));
    }

    [Fact] // [AC-dj-mod-autoupdate-5] [EDGE-dj-mod-autoupdate-35]
    public void RepeatedNamesAndIdsAreAllKept()
    {
        var b = Base();
        var l = Copy(b);
        var opts = Find(l, "Venue")["Options"]!.AsArray();
        opts.Add(new JsonObject { ["Name"] = "Mine", ["Files"] = new JsonObject() });
        opts.Add(new JsonObject { ["Name"] = "Mine", ["Files"] = new JsonObject { ["a"] = "b" } });
        opts.Add(FindOption(l, "Venue", "Nebula").DeepClone());   // a copied option, same Id
        var names = Names(Merge(b, l, Copy(b)).Merged, "Venue");
        Assert.Equal(2, names.Count(n => n == "Mine"));
        Assert.Equal(2, names.Count(n => n == "Nebula"));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-46]
    public void UnreorderedLocalTakesUpstreamOrder()
    {
        var b = Base();
        var u = Copy(b);
        var g = u["Groups"]!.AsArray();
        var lights = g[1]!;
        g.RemoveAt(1);
        g.Insert(0, lights);
        Assert.Equal(["Lights", "Venue", "Table"], GroupNames(Merge(b, Copy(b), u).Merged));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-46]
    public void ReorderedLocalKeepsLocalOrder()
    {
        var b = Base();
        var l = Copy(b);
        var g = l["Groups"]!.AsArray();
        var table = g[2]!;
        g.RemoveAt(2);
        g.Insert(0, table);
        var u = Copy(b);
        u["Groups"]!.AsArray().Add(Group("Extra", "Single", 0, Option("X")));
        var names = GroupNames(Merge(b, l, u).Merged);
        Assert.Equal("Table", names[0]);
        Assert.Contains("Extra", names);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-47]
    public void GroupNameCollisionSuffixesUpstream()
    {
        var b = Base();
        var l = Copy(b);
        l["Groups"]!.AsArray().Add(new JsonObject { ["Name"] = "Fog", ["Type"] = "Single", ["Options"] = new JsonArray() });
        var u = Copy(b);
        u["Groups"]!.AsArray().Add(Group("Fog", "Single", 0, Option("Thick")));
        var r = Merge(b, l, u);
        Assert.Contains("Fog", GroupNames(r.Merged));
        Assert.Contains("Fog (6.46)", GroupNames(r.Merged));
        Assert.Contains(r.Notes, n => n.Kind == MergeNoteKind.Renamed);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-47]
    public void OptionNameCollisionSuffixesUpstream()
    {
        var b = Base();
        var l = Copy(b);
        Find(l, "Venue")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = "Comet", ["Files"] = new JsonObject() });
        var u = Copy(b);
        Find(u, "Venue")["Options"]!.AsArray().Add(Option("Comet"));
        var names = Names(Merge(b, l, u).Merged, "Venue");
        Assert.Contains("Comet", names);
        Assert.Contains("Comet (6.46)", names);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-47]
    public void RepeatedCollisionNumbered()
    {
        var b = Base();
        var l = Copy(b);
        foreach (var n in new[] { "Comet", "Comet (6.46)" })
            Find(l, "Venue")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = n, ["Files"] = new JsonObject() });
        var u = Copy(b);
        Find(u, "Venue")["Options"]!.AsArray().Add(Option("Comet"));
        Assert.Contains("Comet (6.46, 2)", Names(Merge(b, l, u).Merged, "Venue"));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-50]
    public void UpstreamIdentifierMismatchRefused()
    {
        var b = Base();
        var u = Copy(b);
        u["Identifier"] = Guid.NewGuid().ToString();
        Assert.Equal(UpdateProblem.WrongMod, Assert.Throws<UpdateException>(() => Merge(b, Copy(b), u)).Problem);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-51]
    public void UnsafeUpstreamFilesValueRefused()
    {
        var b = Base();
        var u = Copy(b);
        FindOption(u, "Venue", "Nebula")["Files"]!["vfx/venue.avfx"] = "../../evil.avfx";
        Assert.Equal(UpdateProblem.UnsafePath, Assert.Throws<UpdateException>(() => Merge(b, Copy(b), u)).Problem);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-55]
    public void UnsupportedGroupTypeRefused()
    {
        var b = Base();
        var u = Copy(b);
        u["Groups"]!.AsArray().Add(Group("Combo", "Combining", 0, Option("A")));
        Assert.Equal(UpdateProblem.Unsupported, Assert.Throws<UpdateException>(() => Merge(b, Copy(b), u)).Problem);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-56]
    public void DefaultDataMergedLikeOption()
    {
        var b = Base();
        var l = Copy(b);
        l["DefaultData"]!["Files"]!["sound/mine.scd"] = "mine.scd";
        var u = Copy(b);
        u["DefaultData"]!["Files"]!["vfx/common.avfx"] = "common/c.avfx";
        var files = Merge(b, l, u).Merged["DefaultData"]!["Files"]!.AsObject();
        Assert.True(files.ContainsKey("sound/mine.scd"));
        Assert.True(files.ContainsKey("vfx/common.avfx"));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-61]
    public void FormatOnlyDifferencesAreNotUserChanges()
    {
        var b = Base();
        var l = Copy(b);
        FindOption(l, "Venue", "Nebula")["Files"] = new JsonObject { ["VFX/Venue.avfx"] = "venue\\nebula.avfx" };
        var u = Copy(b);
        FindOption(u, "Venue", "Nebula")["Files"]!["vfx/venue.avfx"] = "venue/nebula2.avfx";
        var r = Merge(b, l, u);
        Assert.Equal("venue/nebula2.avfx", FindOption(r.Merged, "Venue", "Nebula")["Files"]!.AsObject().Single().Value!.GetValue<string>());
        Assert.DoesNotContain(r.Notes, n => n.Kind == MergeNoteKind.KeptYourChange);
    }
}
