using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PicklesPlayback.Library;
using Xunit;

namespace PicklesPlayback.Tests;

public class CueConfigTests
{
    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    private static string Json(Configuration c) => JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud);

    private static Configuration Parse(string json) => JsonConvert.DeserializeObject<Configuration>(json, Dalamud)!;

    private static QueueItemData Item(string option, List<CueItemData>? cue = null) =>
        new() { ModDirectory = "M", GroupName = "G", OptionName = option, Cue = cue };

    internal static CueItemData Change(string mod, string group, params string[] options) =>
        new() { ModDirectory = mod, GroupName = group, Options = options.ToList() };

    [Fact] // [AC-dances-vfx-11][EDGE-dances-vfx-1]
    public void Config_OldJsonWithoutCues_LoadsDefaults_NoCueKeyWritten()
    {
        // A config written before this feature: no cue fields anywhere.
        const string old = """
            { "Version": 1, "SwitchDelaySeconds": 3.0, "SongModDirectories": ["M"],
              "CurrentQueue": [ { "ModDirectory": "M", "GroupName": "G", "OptionName": "a" } ],
              "SavedQueues": [ { "Name": "Friday", "Items": [ { "ModDirectory": "M", "GroupName": "G", "OptionName": "b" } ] } ] }
            """;
        var c = Configuration.Load(() => Parse(old), () => throw new InvalidOperationException("no copy needed"), out var warning, out bool hold);
        c.Clamp();
        Assert.Null(warning);
        Assert.False(hold);
        Assert.Empty(c.CueMods);
        Assert.True(c.CueRerunEmote);
        Assert.Null(c.CurrentQueue[0].Cue);
        Assert.Equal("b", c.SavedQueues[0].Items[0].OptionName);
        // An entry without a cue writes no Cue key; an empty list is the same as none.
        c.SavedQueues[0].Items[0].Cue = [];
        string json = Json(c);
        Assert.DoesNotContain("\"Cue\"", json);
        var back = Parse(json);
        Assert.Null(back.CurrentQueue[0].Cue);
        Assert.Equal(Json(back), Json(Parse(Json(back))));
    }

    [Theory] // [EDGE-dances-vfx-2]
    [InlineData("\"Cue\": 5")]
    [InlineData("\"Cue\": [5]")]
    [InlineData("\"Cue\": [\"x\"]")]
    [InlineData("\"Cue\": {}")]
    [InlineData("\"Cue\": [ { \"ModDirectory\": {}, \"GroupName\": \"Dances\", \"Options\": [\"A\"] } ]")]
    [InlineData("\"Cue\": [ { \"ModDirectory\": \"P\", \"GroupName\": \"Dances\", \"Options\": 7 } ]")]
    public void Config_Load_BadCues_KeepEverythingElse_BadCopyKept(string badCue)
    {
        var c = new Configuration { SwitchDelaySeconds = 3.5f };
        c.CurrentQueue.Add(Item("a", [Change("P", "Dances", "Maitake")]));
        c.CurrentQueue.Add(Item("b", [Change("P", "Snow", "Light")]));
        c.SavedQueues.Add(new SavedQueue { Name = "Friday", Items = [Item("c", [Change("P", "Flame", "Red")])] });
        c.CueMods.Add(new CueModData { ModDirectory = "P", Roles = [new CueRoleData { GroupName = "Idle", Role = CueRole.Dance }] });
        var o = JObject.Parse(Json(c));
        o["CurrentQueue"]![0]!["Cue"] = JObject.Parse("{" + badCue + "}")["Cue"];
        int copies = 0;
        var back = Configuration.Load(() => Parse(o.ToString()), () => copies++, out var warning, out bool hold);
        back.Clamp();
        Assert.Equal(3.5f, back.SwitchDelaySeconds);
        Assert.Equal(new[] { "a", "b" }, back.CurrentQueue.Select(i => i.OptionName));
        Assert.Null(back.CurrentQueue[0].Cue);   // only the bad cue goes
        Assert.Equal("Light", back.CurrentQueue[1].Cue![0].Options[0]);
        Assert.Equal("Red", back.SavedQueues[0].Items[0].Cue![0].Options[0]);
        Assert.Equal(CueRole.Dance, back.CueMods[0].Roles[0].Role);
        Assert.Equal(1, copies);
        Assert.False(hold);
        Assert.Contains("PicklesPlayback.json.bad", warning);
    }

    [Fact] // [EDGE-dances-vfx-1][EDGE-energy-score-27]
    public void Config_Load_EnergyAndCuesBothBad_OneCopy_WarningNamesBoth()
    {
        var c = new Configuration { SwitchDelaySeconds = 3.5f };
        c.CurrentQueue.Add(Item("a", [Change("P", "Dances", "Maitake")]));
        c.EnergyOverrides.Add(new EnergyOverrideData { ModDirectory = "M", GroupName = "G", BaseName = "Good", Energy = 8 });
        var o = JObject.Parse(Json(c));
        ((JArray)o["EnergyOverrides"]!).Add(5);
        o["CurrentQueue"]![0]!["Cue"] = new JArray(5);
        int copies = 0;
        Configuration.Load(() => Parse(o.ToString()), () => copies++, out var warning, out bool hold);
        Assert.Equal(1, copies);
        Assert.False(hold);
        Assert.Equal("Your own energy values and some dances & VFX settings couldn't be read and were left out. A copy was kept as PicklesPlayback.json.bad.", warning);
        Configuration.Load(() => Parse(o.ToString()), () => throw new IOException("locked"), out var w2, out bool h2);
        Assert.True(h2);
        Assert.StartsWith("Your own energy values and some dances & VFX settings couldn't be read and no copy could be kept", w2);
    }

    [Theory] // [EDGE-dances-vfx-1]
    [InlineData("CueRerunEmote")]
    public void Config_Load_BadCueToggle_KeepsDefaultAndEverythingElse(string key)
    {
        var c = new Configuration { SwitchDelaySeconds = 7f };
        c.CurrentQueue.Add(Item("a", [Change("P", "Dances", "Maitake")]));
        var o = JObject.Parse(Json(c));
        o[key] = "yes";
        int copies = 0;
        var back = Configuration.Load(() => Parse(o.ToString()), () => copies++, out var warning, out _);
        Assert.Equal(7f, back.SwitchDelaySeconds);
        Assert.Equal("Maitake", back.CurrentQueue[0].Cue![0].Options[0]);
        Assert.True(back.CueRerunEmote);
        Assert.Equal(1, copies);
        Assert.NotNull(warning);
    }

    [Theory] // [EDGE-dances-vfx-14]
    [InlineData("false")]
    [InlineData("true")]
    [InlineData("\"yes\"")]
    public void Config_Load_RetiredCueRestoreOnStop_IgnoredNoWarningNotWritten(string value)
    {
        var c = new Configuration { SwitchDelaySeconds = 7f };
        var o = JObject.Parse(Json(c));
        o["CueRestoreOnStop"] = JToken.Parse(value);   // written by a development build of this feature
        int copies = 0;
        var back = Configuration.Load(() => Parse(o.ToString()), () => copies++, out var warning, out _);
        Assert.Null(warning);
        Assert.Equal(0, copies);
        Assert.Equal(7f, back.SwitchDelaySeconds);
        Assert.DoesNotContain("CueRestoreOnStop", Json(back));
    }

    [Theory] // [EDGE-dances-vfx-2]
    [InlineData("\"x\"", 0)]
    [InlineData("[5, { \"ModDirectory\": \"Q\" }]", -1)]
    [InlineData("[ { \"ModDirectory\": \"P\", \"Roles\": [ { \"GroupName\": \"Idle\", \"Role\": \"Bogus\" }, { \"GroupName\": \"Snow\", \"Role\": \"Vfx\" } ] } ]", 1)]
    [InlineData("[ { \"ModDirectory\": [], \"Roles\": [] }, { \"ModDirectory\": \"Q\" } ]", 1)]
    public void Config_Load_BadCueMods_KeepEverythingElse_BadCopyKept(string cueMods, int expectMods)
    {
        var c = new Configuration { SwitchDelaySeconds = 3.5f };
        c.CurrentQueue.Add(Item("a", [Change("P", "Dances", "Maitake")]));
        var o = JObject.Parse(Json(c));
        o["CueMods"] = JToken.Parse(cueMods);
        int copies = 0;
        var back = Configuration.Load(() => Parse(o.ToString()), () => copies++, out var warning, out _);
        back.Clamp();
        Assert.Equal(3.5f, back.SwitchDelaySeconds);
        Assert.Equal("Maitake", back.CurrentQueue[0].Cue![0].Options[0]);
        if (expectMods >= 0) Assert.Equal(expectMods, back.CueMods.Count);
        if (cueMods.Contains("Bogus")) Assert.Equal(new[] { "Snow" }, back.CueMods[0].Roles.Select(r => r.GroupName));
        Assert.Equal(1, copies);
        Assert.NotNull(warning);
    }
}
