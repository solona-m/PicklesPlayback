using PicklesPlayback.Queues;
using Xunit;

namespace PicklesPlayback.Tests;

// [AC-playback-plugin-10]
public class SavedQueueStoreTests
{
    private static readonly DateTime T = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);

    private static List<QueueItemData> Items(int n) =>
        Enumerable.Range(0, n).Select(i => new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "s" + i }).ToList();

    [Fact]
    public void SaveAs_Find_Delete()
    {
        var c = new Configuration();
        var store = new SavedQueueStore(c, () => T);
        Assert.Null(store.Save("  Friday set ", Items(3), overwrite: false));
        var q = store.Find("FRIDAY SET")!;
        Assert.Equal("Friday set", q.Name);
        Assert.Equal(3, q.Items.Count);
        Assert.Equal(T, q.SavedUtc);
        Assert.True(store.Delete("friday set"));
        Assert.Empty(c.SavedQueues);
        Assert.False(store.Delete("friday set"));
    }

    [Theory] // [EDGE-playback-plugin-27]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void NameRules_EmptyWhitespace_Rejected(string? name) => Assert.NotNull(SavedQueueStore.ValidateName(name));

    [Fact] // [EDGE-playback-plugin-27]
    public void NameRules_TooLong_Rejected()
    {
        Assert.NotNull(SavedQueueStore.ValidateName(new string('x', 65)));
        Assert.Null(SavedQueueStore.ValidateName(new string('x', 64)));
    }

    [Fact] // [EDGE-playback-plugin-27]
    public void DuplicateName_RequiresOverwrite()
    {
        var c = new Configuration();
        var store = new SavedQueueStore(c, () => T);
        store.Save("Set", Items(1), false);
        Assert.NotNull(store.Save("set", Items(2), false));
        Assert.Single(store.Find("Set")!.Items);
        Assert.Null(store.Save("set", Items(2), true));
        Assert.Equal(2, store.Find("Set")!.Items.Count);
        Assert.Single(c.SavedQueues);
    }

    [Fact] // [EDGE-playback-plugin-50]
    public void TotalEntriesCap_Refused_OverwriteCountsReplacement()
    {
        var c = new Configuration();
        var store = new SavedQueueStore(c, () => T);
        Assert.Null(store.Save("big", Items(Configuration.MaxSavedEntries - 10), false));
        Assert.NotNull(store.Save("more", Items(11), false));
        Assert.Null(store.Save("more", Items(10), false));
        Assert.Null(store.Save("big", Items(Configuration.MaxSavedEntries - 10), true)); // replaces, doesn't add
    }

    [Fact] // [EDGE-playback-plugin-58]
    public void QueueCountCap_Refused()
    {
        var c = new Configuration();
        var store = new SavedQueueStore(c, () => T);
        for (int i = 0; i < Configuration.MaxSavedQueues; i++) Assert.Null(store.Save("q" + i, Items(1), false));
        Assert.NotNull(store.Save("one more", Items(1), false));
        Assert.Null(store.Save("q0", Items(1), true));
    }

    [Fact]
    public void SavedCopy_IsIndependentOfSource()
    {
        var c = new Configuration();
        var store = new SavedQueueStore(c, () => T);
        var items = Items(2);
        store.Save("x", items, false);
        items[0].OptionName = "changed";
        Assert.Equal("s0", store.Find("x")!.Items[0].OptionName);
    }
}
