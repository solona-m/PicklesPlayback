using Newtonsoft.Json;
using Xunit;

namespace PicklesPlayback.Tests;

public class ConfigurationTests
{
    // Dalamud's own serializer settings for plugin configs.
    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    private static Configuration RoundTrip(Configuration c) =>
        JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud), Dalamud)!;

    [Theory] // [AC-playback-plugin-5][EDGE-playback-plugin-25]
    [InlineData(2.0f, 2.0f)]
    [InlineData(-1f, 0f)]
    [InlineData(99f, 10f)]
    [InlineData(float.NaN, 2.0f)]
    [InlineData(float.PositiveInfinity, 2.0f)]
    [InlineData(3.5f, 3.5f)]
    public void ClampDelay_DefaultsAndBounds(float input, float expected) => Assert.Equal(expected, Configuration.ClampDelay(input));

    [Fact]
    public void Defaults() => Assert.Equal(2.0f, new Configuration().SwitchDelaySeconds);

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-26]
    public void RoundTrip_JsonPreservesQueuesModsDelay_TwiceWithoutDuplicates()
    {
        var c = new Configuration { SwitchDelaySeconds = 3.5f, SongModsChosen = true, SongModDirectories = ["Muzik"] };
        c.CurrentQueue.Add(new QueueItemData { ModDirectory = "Muzik", GroupName = "Love Songs", OptionName = "A (00:03:00)" });
        c.SavedQueues.Add(new SavedQueue { Name = "Friday", Items = [new QueueItemData { ModDirectory = "Muzik", GroupName = "G", OptionName = "B" }] });

        var back = RoundTrip(RoundTrip(c));
        Assert.Equal(3.5f, back.SwitchDelaySeconds);
        Assert.True(back.SongModsChosen);
        Assert.Equal(new[] { "Muzik" }, back.SongModDirectories);
        Assert.Equal("A (00:03:00)", Assert.Single(back.CurrentQueue).OptionName);
        var saved = Assert.Single(back.SavedQueues);
        Assert.Equal("Friday", saved.Name);
        Assert.Single(saved.Items);
    }

    [Fact] // [EDGE-playback-plugin-26]
    public void Migrate_FromZeroToOne()
    {
        var c = new Configuration { Version = 0 };
        Assert.Null(c.Migrate());
        Assert.Equal(1, c.Version);
    }

    [Fact] // [EDGE-playback-plugin-26]
    public void FutureVersion_Kept()
    {
        var c = new Configuration { Version = 7 };
        Assert.NotNull(c.Migrate());
        Assert.Equal(7, c.Version);
    }

    [Fact] // [EDGE-playback-plugin-26][EDGE-playback-plugin-58]
    public void Clamp_NullsDedup_OverCapKept()
    {
        var c = JsonConvert.DeserializeObject<Configuration>(
            """{ "SwitchDelaySeconds": -4, "SongModDirectories": ["a", "a", "", null], "CurrentQueue": null, "SavedQueues": [ { "Name": "x", "Items": null }, { "Name": " " } ] }""")!;
        c.Clamp();
        Assert.Equal(0f, c.SwitchDelaySeconds);
        Assert.Equal(new[] { "a" }, c.SongModDirectories);
        Assert.Empty(c.CurrentQueue);
        Assert.Empty(Assert.Single(c.SavedQueues).Items);

        var big = new Configuration();
        for (int i = 0; i < Configuration.MaxSavedQueues + 5; i++) big.SavedQueues.Add(new SavedQueue { Name = "q" + i });
        big.Clamp();
        Assert.Equal(Configuration.MaxSavedQueues + 5, big.SavedQueues.Count);
    }

    [Fact] // [EDGE-playback-plugin-26]
    public void InvalidQueueItems_Dropped()
    {
        var c = new Configuration();
        c.CurrentQueue.Add(new QueueItemData { ModDirectory = "M", GroupName = "", OptionName = "x" });
        c.CurrentQueue.Add(new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "x" });
        c.Clamp();
        Assert.Single(c.CurrentQueue);
    }
}
