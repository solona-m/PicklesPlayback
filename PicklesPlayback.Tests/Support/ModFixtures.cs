using System.Text;

namespace PicklesPlayback.Tests.Support;

/// <summary>Writes synthetic Penumbra mods into a temp folder that is deleted on dispose.</summary>
internal sealed class ModFixtures : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "pp-tests-" + Guid.NewGuid().ToString("N"));

    public ModFixtures() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public string WriteFile(string modDir, string name, string content)
    {
        string dir = Path.Combine(Root, modDir);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, content, new UTF8Encoding(true));
        return path;
    }

    public string WriteBytes(string modDir, string name, byte[] content)
    {
        string path = Path.Combine(Root, modDir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>A v4 mod: groups inside meta.json, as the user's Pickles Muzik mod has.</summary>
    public void V4(string modDir, string modName, params string[] groupsJson) =>
        WriteFile(modDir, "meta.json", $$"""
            { "FileVersion": 4, "Name": {{Q(modName)}}, "Author": "Test", "Groups": [ {{string.Join(",", groupsJson)}} ] }
            """);

    /// <summary>A v3 mod: meta.json without groups, one group_NNN_*.json per group.</summary>
    public void V3(string modDir, string modName, params string[] groupsJson)
    {
        WriteFile(modDir, "meta.json", $$"""{ "FileVersion": 3, "Name": {{Q(modName)}} }""");
        for (int i = 0; i < groupsJson.Length; i++) WriteFile(modDir, $"group_{i + 1:000}_g{i}.json", groupsJson[i]);
    }

    public static string Group(string name, params string[] optionsJson) => TypedGroup(name, "Single", optionsJson);

    public static string TypedGroup(string name, string type, params string[] optionsJson) =>
        $$"""{ "Name": {{Q(name)}}, "Type": "{{type}}", "Options": [ {{string.Join(",", optionsJson)}} ] }""";

    /// <summary>A group with a DefaultSettings value written verbatim (a number, or anything else for the bad cases).</summary>
    public static string DefaultsGroup(string name, string type, string defaultSettings, params string[] optionsJson) =>
        $$"""{ "Name": {{Q(name)}}, "Type": "{{type}}", "DefaultSettings": {{defaultSettings}}, "Options": [ {{string.Join(",", optionsJson)}} ] }""";

    public static string Off() => """{ "Name": "Off" }""";

    /// <summary>A dance: replaces the dance .pap and .tmb, as Pickles' Dances options do.</summary>
    public static string DanceOption(string name, string pap = "chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap") =>
        $$"""{ "Name": {{Q(name)}}, "Files": { {{Q(pap)}}: "d.pap", "chara/action/emote/dance_male_loop.tmb": "d.tmb" } }""";

    public static string VfxOption(string name, string avfx = "vfx/common/eff/bpmloop.avfx") =>
        $$"""{ "Name": {{Q(name)}}, "Files": { {{Q(avfx)}}: "v.avfx", "vfx/common/texture/x.atex": "x.atex" } }""";

    /// <summary>An option that only swaps a game path for another (FileSwaps, no Files).</summary>
    public static string SwapOption(string name, string from = "chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap") =>
        $$"""{ "Name": {{Q(name)}}, "FileSwaps": { {{Q(from)}}: "chara/human/c0101/animation/a0001/bt_common/emote/other.pap" } }""";

    /// <summary>An option whose only content is a Manipulations array.</summary>
    public static string ManipOption(string name) =>
        $$"""{ "Name": {{Q(name)}}, "Files": {}, "FileSwaps": {}, "Manipulations": [ { "Type": "Imc", "Manipulation": {} } ] }""";

    /// <summary>An option with all three empty: changes nothing.</summary>
    public static string EmptyOption(string name) =>
        $$"""{ "Name": {{Q(name)}}, "Files": {}, "FileSwaps": {}, "Manipulations": [] }""";

    public static string SongOption(string name, string file, string gamePath = "sound/bpmsolona.scd") =>
        $$"""{ "Name": {{Q(name)}}, "Files": { {{Q(gamePath)}}: {{Q(file)}} } }""";

    /// <summary>An option with an attach file (.atch): VFX, but loaded with the character.</summary>
    public static string AtchOption(string name) =>
        $$"""{ "Name": {{Q(name)}}, "Files": { "chara/xls/attachoffset/c0101.atch": "a.atch" } }""";

    public static string PlainOption(string name) => $$"""{ "Name": {{Q(name)}}, "Files": { "chara/x.tex": "x.tex" } }""";

    public static string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    // ---- Penumbra "Layout" mods (conditions): synthetic shapes of Pickles' V6.54 pack, never its data.

    /// <summary>A fixed option or group Id: n written as the last GUID block.</summary>
    public static string Id(int n) => $"00000000-0000-4000-8000-{n:D12}";

    /// <summary>An option with an Id and, optionally, its Files map (written verbatim) and Condition.</summary>
    public static string IdOption(string name, int id, string files = "{}", string? condition = null) =>
        $$"""{ "Name": {{Q(name)}}, "Id": "{{Id(id)}}", "Files": {{files}}{{(condition == null ? "" : $", \"Condition\": {condition}")}} }""";

    /// <summary>A group with an Id, an optional Layout array and Condition (both verbatim).</summary>
    public static string IdGroup(string name, int id, string type, string? layout, string? condition, params string[] optionsJson) =>
        $$"""{ "Name": {{Q(name)}}, "Id": "{{Id(id)}}", "Type": "{{type}}"{{(layout == null ? "" : $", \"Layout\": {layout}")}}{{(condition == null ? "" : $", \"Condition\": {condition}")}}, "Options": [ {{string.Join(",", optionsJson)}} ] }""";

    /// <summary>A Layout route: hidden, one "Apply" option holding these game paths, switched by the condition.</summary>
    public static string Route(string name, string condition, params string[] gamePaths) =>
        RouteWith(name, condition, "{" + string.Join(",", gamePaths.Select((p, i) => $"{Q(p)}: \"r{i}.bin\"")) + "}");

    public static string RouteWith(string name, string condition, string files, bool hide = true, string? optionCondition = null, string extra = "") =>
        $$"""{ "Name": {{Q(name)}}, "Type": "Single"{{(hide ? ", \"Layout\": [\"Hide\"]" : "")}}, "Condition": {{condition}}, "Options": [ { "Name": "Apply", "Files": {{files}}{{extra}}{{(optionCondition == null ? "" : $", \"Condition\": {optionCondition}")}} } ] }""";

    public static string Setting(int id) => $$"""{ "Type": "Setting", "Setting": "{{Id(id)}}" }""";
    public static string And(params string[] c) => $$"""{ "Type": "And", "Conditions": [ {{string.Join(",", c)}} ] }""";
    public static string Or(params string[] c) => $$"""{ "Type": "Or", "Conditions": [ {{string.Join(",", c)}} ] }""";
    public static string Not(string c) => $$"""{ "Type": "Not", "Condition": {{c}} }""";
    public static string Typed(string type, string extra = "") => $$"""{ "Type": {{Q(type)}}{{extra}} }""";

    /// <summary>n Nots around the inner condition (each adds one JSON level).</summary>
    public static string NotChain(int n, string inner)
    {
        string c = inner;
        for (int i = 0; i < n; i++) c = Not(c);
        return c;
    }

    public const string FogAvfx = "vfx/pickles5.avfx";

    /// <summary>
    /// Option Ids of <see cref="WriteLayoutMod"/>: Fog Color 100 (Off) … 109; DJ Table 200 (Off), 201, 202; Laser Show 300…302;
    /// Booth 400 (Off), 401 (Default (On)); Rainbow Adventure 500 (Off), 501 (Custom); Rainbow Spotlights 600 (Off), 601, 602.
    /// </summary>
    public static readonly string[] FogColors = { "Off", "White", "Red", "Pink", "Purple", "Orange", "Yellow", "Green", "Blue", "RGB" };

    /// <summary>A synthetic mod shaped like Pickles' V6.54 pack: file-less selectors, hidden one-option routes.</summary>
    public void WriteLayoutMod(string dir = "Layout", string name = "layout", bool hide = true, params string[] extraGroups)
    {
        var g = new List<string>
        {
            IdGroup("V5 Fog Color", 10, "Single", "[\"DefaultClosed\"]", null, FogColors.Select((c, i) => IdOption(c, 100 + i)).ToArray()),
            IdGroup("V5 DJ Table", 20, "Single", null, null, IdOption("Off", 200), IdOption("Big", 201, $$"""{ "vfx/table.avfx": "t.avfx" }"""),
                    IdOption("Small", 202, $$"""{ "vfx/table2.avfx": "t2.avfx" }""")),
            IdGroup("v6 Laser Show", 30, "Single", null, null, IdOption("Show A", 300), IdOption("Show B", 301), IdOption("Show C", 302)),
            IdGroup("v6 Booth", 40, "Single", null, null, IdOption("Off", 400), IdOption("Default (On)", 401)),
            IdGroup("V5 Rainbow Adventure", 50, "Single", null, null, IdOption("Off", 500), IdOption("Custom", 501, $$"""{ "vfx/rainbow.avfx": "r.avfx" }""")),
            IdGroup("v6 Rainbow Spotlights", 60, "Single", null, Setting(501), IdOption("Off", 600), IdOption("Red", 601), IdOption("Blue", 602)),
        };
        // Fog: the 6.54 route shape, a colour And-ed with the booth gate and the table (Off included), never under a Not.
        for (int i = 1; i < FogColors.Length; i++)
            g.Add(RouteWith($"v6 Fog route {FogColors[i]}", And(And(Not(And(Not(Setting(400)), Setting(201))), Setting(200)), Setting(100 + i)),
                            $$"""{ {{Q(FogAvfx)}}: "fog{{i}}.avfx" }""", hide));
        g.Add(RouteWith("v6 Laser route", Or(Setting(300), Setting(301), Setting(302)), """{ "vfx/laser.avfx": "l.avfx" }""", hide));
        g.Add(RouteWith("v6 Booth route", And(Setting(401), Or(Setting(300), Setting(301))), """{ "vfx/booth.avfx": "b.avfx" }""", hide));
        g.Add(RouteWith("v6 Spot route", Or(Setting(601), Setting(602)), """{ "vfx/spot.avfx": "s.avfx" }""", hide));
        g.AddRange(extraGroups);
        V4(dir, name, g.ToArray());
    }
}
