using System;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>
/// Penumbra 1.7.2.1 fails a reload that leaves a mod with fewer groups (in a collection with settings for it): uninstalling
/// New Year's (5,169 groups to 5,078) was undone every time. A group an effect change takes out stays as a hidden placeholder.
/// </summary>
public class GroupPlaceholdersTests
{
    private static JsonObject G(string id, string name, params JsonObject[] options) =>
        new() { ["Name"] = name, ["Id"] = id, ["Type"] = "Single", ["Page"] = 2, ["Options"] = new JsonArray(options.Select(o => (JsonNode)o).ToArray()) };

    private static JsonObject O(string id) => new() { ["Name"] = id, ["Id"] = id };

    private static JsonObject Meta(params JsonObject[] groups) => new() { ["Groups"] = new JsonArray(groups.Select(g => (JsonNode)g).ToArray()) };

    [Fact]
    public void Keep_PutsAPlaceholderWhereEachRemovedGroupWas_Strip_TakesThemOut()
    {
        var before = Meta(G("A", "a", O("a1")), G("B", "Helper B", O("b1")), G("C", "c", O("c1")), G("D", "Helper D", O("d1")));
        var after = Meta(G("A", "a", O("a1")), G("C", "c", O("c1")));
        Assert.Equal(2, GroupPlaceholders.Keep(before, after));
        var groups = MetaIndex.Groups(after);
        Assert.Equal(new[] { "a", "b", "c", "d" }, groups.Select(MetaIndex.Id));   // same count, same places
        var b = groups[1];
        Assert.True(GroupPlaceholders.Is(b));
        Assert.Equal("Helper B", MetaIndex.Text(b["Name"]));
        Assert.Equal("B", MetaIndex.Text(b["Id"]));   // the Id as it was written
        Assert.Equal("[\"Hide\"]", b["Layout"]!.ToJsonString());
        Assert.Equal(2, (int)b["Page"]!);
        Assert.Equal("{\"Type\":\"False\"}", b["Condition"]!.ToJsonString());   // Hide hides only while the condition fails
        Assert.False(GroupPlaceholders.Is(groups[0]));

        var stripped = GroupPlaceholders.Strip(after);
        Assert.Equal(new[] { "a", "c" }, MetaIndex.Groups(stripped).Select(MetaIndex.Id));
        Assert.Equal(4, MetaIndex.Groups(after).Count);   // the original is left as it was
        var none = Meta(G("A", "a", O("a1")));
        Assert.Same(none, GroupPlaceholders.Strip(none));
        Assert.Equal(0, GroupPlaceholders.Keep(none, none));
    }

    [Fact]
    public void AGroupWithOptionsIsNeverAPlaceholder()
    {
        var g = GroupPlaceholders.Of(G("B", "b"));
        g["Options"] = new JsonArray(O("x"));
        Assert.False(GroupPlaceholders.Is(g));
    }

    [Fact]
    public void ThePlaceholdersFalseCondition_ReadByThePruneAndTheGateReader()
    {
        var g = GroupPlaceholders.Of(G("B", "b"));
        var c = g["Condition"]!;
        Assert.Same(c, Conditions.Prune(c, new System.Collections.Generic.HashSet<string> { "x" }, out var constant));
        Assert.Null(constant);
        Assert.False(Conditions.Evaluate(c, new System.Collections.Generic.HashSet<string>()));
        using var doc = System.Text.Json.JsonDocument.Parse(g.ToJsonString());
        var refs = PicklesPlayback.Library.ModConditions.Read(doc.RootElement)!;
        Assert.False(refs.Unreadable);
        Assert.Empty(refs.Any);
    }

    private static int GroupCount(EffectEnv e) => MetaIndex.Groups(e.Meta()).Count;

    [Fact]
    public void Uninstall_WithPenumbraFailingOnFewerGroups_Applies_AddAgainReplacesThePlaceholder_UpdateKeepsIt()
    {
        using var e = new EffectEnv();
        Assert.True(e.Add(EffectWorld.Aurora));
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        var withAurora = MetaIndex.Groups(e.Meta()).Select(MetaIndex.Id).ToList();
        Assert.Contains(EffectWorld.HA, withAurora);
        // a collection with settings for the mod, and Penumbra 1.7.2.1's reload
        e.Env.Penumbra.Own[Guid.NewGuid()] = withAurora.Select(_ => 0L).ToList();
        e.Env.Penumbra.FailsOnFewerGroups = true;

        Assert.True(e.Remove(EffectWorld.Aurora));
        var s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, s.ToString());
        Assert.Equal(withAurora, MetaIndex.Groups(e.Meta()).Select(MetaIndex.Id));   // nothing moved
        var ha = MetaIndex.Find(e.Meta(), EffectWorld.HA)!;
        Assert.True(GroupPlaceholders.Is(ha));
        Assert.False(MetaIndexView.HasOption(e.Meta(), EffectWorld.Aurora));
        Assert.False(e.Env.Exists("venue/aurora.avfx"));
        Assert.False(e.Env.Exists("helpers/h_a.avfx"));

        Assert.True(e.Add(EffectWorld.Aurora));
        s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, s.ToString());
        Assert.Equal(withAurora, MetaIndex.Groups(e.Meta()).Select(MetaIndex.Id));
        Assert.DoesNotContain(MetaIndex.Groups(e.Meta()), GroupPlaceholders.Is);
        Assert.True(MetaIndexView.HasOption(e.Meta(), EffectWorld.Aurora));

        // removed again, then a DJ mod update: the placeholder stays (the player's own group to the merge)
        Assert.True(e.Remove(EffectWorld.Aurora));
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        var v2 = (JsonObject)e.World.Release.DeepClone();
        v2["Version"] = "6.587";
        e.Env.Publisher.Publish(v2, e.ReleaseFileBytes);
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(4);
        Assert.Equal(UpdatePhase.Applied, e.Updater.Status.Phase);
        Assert.True(GroupPlaceholders.Is(MetaIndex.Find(e.Meta(), EffectWorld.HA)!));
        Assert.True(GroupCount(e) >= withAurora.Count);
    }
}
