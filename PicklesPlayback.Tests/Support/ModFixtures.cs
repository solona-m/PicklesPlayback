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
}
