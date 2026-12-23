using System.IO;
using System;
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

    [Theory] // [EDGE-energy-score-27]
    [InlineData("7.5")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("\"seven\"")]
    [InlineData("99999999999")]
    [InlineData("99999999999999999999999")]
    [InlineData("{}")]
    public void EnergyOverride_BadValue_DropsOnlyThatEntry(string energy)
    {
        var c = new Configuration();
        c.SavedQueues.Add(new SavedQueue { Name = "Friday", Items = [new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "B" }] });
        c.EnergyOverrides.Add(new EnergyOverrideData { ModDirectory = "M", GroupName = "G", BaseName = "Bad", Energy = 5 });
        c.EnergyOverrides.Add(new EnergyOverrideData { ModDirectory = "M", GroupName = "G", BaseName = "Good", Energy = 8 });
        string json = JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud).Replace("\"Energy\": 5", "\"Energy\": " + energy);
        Assert.DoesNotContain("\"Energy\": 5", json);
        var back = JsonConvert.DeserializeObject<Configuration>(json, Dalamud)!;
        back.Clamp();
        Assert.Single(back.SavedQueues);
        Assert.Equal(new[] { "Good" }, back.EnergyOverrides.Select(o => o.BaseName));
        Assert.False(back.EnergyOverridesDropped);
    }

    [Fact] // [EDGE-energy-score-27]
    public void EnergyOverride_ObjectInTextMember_FallsBackToCopy()
    {
        var c = new Configuration();
        c.EnergyOverrides.Add(new EnergyOverrideData { ModDirectory = "M", GroupName = "G", BaseName = "Good", Energy = 8 });
        var o = Newtonsoft.Json.Linq.JObject.Parse(JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud));
        var bad = (Newtonsoft.Json.Linq.JObject)o["EnergyOverrides"]![0]!.DeepClone();
        bad["ModDirectory"] = new Newtonsoft.Json.Linq.JObject();
        ((Newtonsoft.Json.Linq.JArray)o["EnergyOverrides"]!).Insert(0, bad);
        // The reader can't recover from an object in a text field, so the whole load takes the safe path: a copy and defaults.
        string json = o.ToString();
        int copies = 0;
        Configuration.Load(() => JsonConvert.DeserializeObject<Configuration>(json, Dalamud), () => copies++, out var warning, out _);
        Assert.Equal(1, copies);
        Assert.StartsWith("Settings couldn't be read", warning);
    }

    [Fact] // [EDGE-energy-score-27]
    public void EnergyOverrides_ListDropped_KeepsCopyAndWarns()
    {
        var c = new Configuration { SwitchDelaySeconds = 3.5f };
        c.EnergyOverrides.Add(new EnergyOverrideData { ModDirectory = "M", GroupName = "G", BaseName = "Good", Energy = 8 });
        var o = Newtonsoft.Json.Linq.JObject.Parse(JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud));
        ((Newtonsoft.Json.Linq.JArray)o["EnergyOverrides"]!).Add(5); // a valid entry next to a non-object one
        string json = o.ToString();
        int copies = 0;
        var back = Configuration.Load(() => JsonConvert.DeserializeObject<Configuration>(json, Dalamud), () => copies++, out var warning, out bool hold);
        Assert.True(back.EnergyOverridesDropped);
        Assert.Equal(3.5f, back.SwitchDelaySeconds);
        Assert.Equal(1, copies);
        Assert.False(hold);
        Assert.Contains("PicklesPlayback.json.bad", warning);
        // No copy possible: saves are held so the file isn't overwritten.
        Configuration.Load(() => JsonConvert.DeserializeObject<Configuration>(json, Dalamud), () => throw new IOException("locked"), out var w2, out bool h2);
        Assert.True(h2);
        Assert.NotNull(w2);
    }

    [Theory] // [EDGE-energy-score-27]
    [InlineData("{}")]
    [InlineData("\"x\"")]
    [InlineData("[1, 2]")]
    [InlineData("[null, {\"BaseName\": 3}]")]
    public void EnergyOverrides_BadShape_KeepsOtherSettings(string list)
    {
        var c = new Configuration { SwitchDelaySeconds = 3.5f };
        c.SavedQueues.Add(new SavedQueue { Name = "Friday", Items = [new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "B" }] });
        var o = Newtonsoft.Json.Linq.JObject.Parse(JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud));
        o["EnergyOverrides"] = Newtonsoft.Json.Linq.JToken.Parse(list);
        var back = JsonConvert.DeserializeObject<Configuration>(o.ToString(), Dalamud)!;
        back.Clamp();
        Assert.Single(back.SavedQueues);
        Assert.Equal(3.5f, back.SwitchDelaySeconds);
        Assert.Empty(back.EnergyOverrides);
    }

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

    [Fact] // [AC-playback-plugin-10][AC-playback-plugin-13][EDGE-playback-plugin-26][EDGE-playback-plugin-42]
    public void Load_ReadThrows_DefaultsWarningAndKeepsCopy()
    {
        int copies = 0;
        var c = Configuration.Load(() => throw new JsonReaderException(@"bad at C:\Users\x\PicklesPlayback.json"), () => copies++, out var warning, out bool hold);
        Assert.Empty(c.CurrentQueue);
        Assert.Equal(1, copies);
        Assert.False(hold);
        Assert.Contains("JsonReaderException", warning);
        Assert.Contains(".json.bad", warning);
        Assert.DoesNotContain("\\", warning!);
        Assert.DoesNotContain("Users", warning);
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-26]
    public void Load_NullOrOtherType_DefaultsNoWarning()
    {
        int copies = 0;
        Assert.NotNull(Configuration.Load(() => null, () => copies++, out var w1, out bool h1));
        Assert.NotNull(Configuration.Load(() => "not a config", () => copies++, out var w2, out bool h2));
        Assert.Null(w1);
        Assert.Null(w2);
        Assert.False(h1 || h2);
        Assert.Equal(0, copies);
        var real = new Configuration { SwitchDelaySeconds = 4 };
        Assert.Same(real, Configuration.Load(() => real, () => copies++, out _, out _));
    }

    [Fact] // [AC-playback-plugin-10][EDGE-playback-plugin-26]
    public void Load_KeepCopyThrows_StillDefaults()
    {
        var c = Configuration.Load(() => throw new InvalidOperationException("x"), () => throw new IOException("locked"), out var warning, out _);
        Assert.NotNull(c);
        Assert.NotNull(warning);
    }

    [Fact] // [AC-playback-plugin-10][AC-playback-plugin-13][EDGE-playback-plugin-26][EDGE-playback-plugin-42]
    public void Load_ReadThrowsAndCopyThrows_ReportsHoldSaves()
    {
        Configuration.Load(() => throw new InvalidOperationException(@"D:\secret\path"), () => throw new IOException("locked"), out var warning, out bool hold);
        Assert.True(hold);
        Assert.Contains("InvalidOperationException", warning);
        Assert.Contains("nothing is saved until you change something", warning);
        Assert.DoesNotContain("\\", warning!);
    }

    [Fact] // [AC-feature-tour-6][EDGE-feature-tour-15]
    public void TourSeen_MissingField_ReadsFalse()
    {
        Assert.False(new Configuration().TourSeen);
        var json = JsonConvert.SerializeObject(new Configuration { TourSeen = true }, Formatting.Indented, Dalamud);
        var old = string.Join("\n", json.Split('\n').Where(l => !l.Contains("\"TourSeen\"")));
        Assert.DoesNotContain("TourSeen", old);
        Assert.False(JsonConvert.DeserializeObject<Configuration>(old, Dalamud)!.TourSeen);
    }

    [Fact] // [AC-feature-tour-3][EDGE-feature-tour-15]
    public void TourSeen_RoundTrips_Twice_AndFutureVersionKept()
    {
        Assert.True(RoundTrip(RoundTrip(new Configuration { TourSeen = true })).TourSeen);
        Assert.False(RoundTrip(RoundTrip(new Configuration())).TourSeen);
        var future = new Configuration { Version = 99, TourSeen = true };
        future.Migrate();
        Assert.True(future.TourSeen);
    }

    [Fact] // [EDGE-feature-tour-8]
    public void Load_ReadThrows_TourSeenDefaultsFalse()
    {
        var c = Configuration.Load(() => throw new JsonReaderException("bad"), () => { }, out _, out _);
        Assert.False(c.TourSeen);
    }

    [Fact] // [EDGE-cue-all-dances-20]
    public void RecentDances_MalformedEntryOrListDroppedSilently_NoBadCopy_ClampDedupes_AbsentIsEmpty()
    {
        static Configuration Load(string json, out int copies, out string? warning)
        {
            int n = 0;
            var c = Configuration.Load(() => JsonConvert.DeserializeObject<Configuration>(json, Dalamud), () => n++, out warning, out _);
            copies = n;
            c.Clamp();
            return c;
        }

        var absent = Load("{ }", out int c0, out var w0);
        Assert.Empty(absent.RecentDances);

        var entries = Load("""
            { "RecentDances": [
              { "ModDirectory": "A", "GroupName": "Dances", "OptionName": "X" },
              { "ModDirectory": {}, "GroupName": "Dances", "OptionName": "Y" },
              { "ModDirectory": "A", "GroupName": "Dances", "OptionName": "X" },
              { "ModDirectory": "B", "GroupName": "Dances", "OptionName": "" },
              { "ModDirectory": "C", "GroupName": "G", "OptionName": "Z" }
            ], "SwitchDelaySeconds": 3.0 }
            """, out int c1, out var w1);
        Assert.Equal(new[] { "X", "Z" }, entries.RecentDances.Select(r => r.OptionName));
        Assert.Equal(3.0f, entries.SwitchDelaySeconds);
        Assert.Equal(0, c1);
        Assert.Null(w1);

        var list = Load("""{ "RecentDances": "nope", "SwitchDelaySeconds": 4.0 }""", out int c2, out var w2);
        Assert.Empty(list.RecentDances);
        Assert.Equal(4.0f, list.SwitchDelaySeconds);
        Assert.Equal(0, c2);
        Assert.Null(w2);

        var many = new Configuration();
        many.RecentDances.AddRange(Enumerable.Range(0, 80).Select(i => new RecentDanceData { ModDirectory = "A", GroupName = "G", OptionName = "o" + i }));
        many.Clamp();
        Assert.Equal(Configuration.MaxRecentDances, many.RecentDances.Count);   // capped on load too
        Assert.Equal("o0", many.RecentDances[0].OptionName);

        var c = new Configuration();
        c.RecentDances.Add(new RecentDanceData { ModDirectory = "A", GroupName = "G", OptionName = "O" });
        Assert.Equal("O", RoundTrip(c).RecentDances.Single().OptionName);
    }

    [Fact] // [EDGE-cue-all-dances-43]
    public void CueModData_AutoTicked_WrittenOnlyWhenTrue_NonBooleanReadsFalse_OldConfigsLoad()
    {
        var c = new Configuration();
        c.CueMods.Add(new CueModData { ModDirectory = "Hand" });
        c.CueMods.Add(new CueModData { ModDirectory = "Panel", AutoTicked = true });
        string json = JsonConvert.SerializeObject(c, Dalamud);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "AutoTicked"));
        var back = RoundTrip(c);
        Assert.Equal(new[] { false, true }, back.CueMods.Select(m => m.AutoTicked));

        foreach (var bad in new[] { "\"true\"", "1", "{}", "[]", "null", "false" })
        {
            var loaded = JsonConvert.DeserializeObject<Configuration>($$"""{ "CueMods": [ { "ModDirectory": "M", "AutoTicked": {{bad}} } ] }""", Dalamud)!;
            loaded.Clamp();
            Assert.False(loaded.CueMods.Single().AutoTicked);
            Assert.False(loaded.CueDataDropped);
        }
        var old = JsonConvert.DeserializeObject<Configuration>("""{ "CueMods": [ { "ModDirectory": "M" } ] }""", Dalamud)!;
        Assert.False(old.CueMods.Single().AutoTicked);
    }

    [Theory] // [AC-cue-gates-try-effects-14][EDGE-cue-gates-try-effects-61] trying is always on now (asked for on 2026-12-22):
    // a config saved by a build that had the setting still loads, and the old key is dropped on the next save
    [InlineData("""{ "TryEffects": true, "PreviewVolume": 40 }""")]
    [InlineData("""{ "TryEffects": "yes", "PreviewVolume": 40 }""")]
    public void OldTryEffectsSetting_LoadsAndIsDropped(string json)
    {
        var c = JsonConvert.DeserializeObject<Configuration>(json, Dalamud)!;
        Assert.Equal(40, c.PreviewVolume);
        Assert.DoesNotContain("TryEffects", JsonConvert.SerializeObject(c, Dalamud));
    }
}
