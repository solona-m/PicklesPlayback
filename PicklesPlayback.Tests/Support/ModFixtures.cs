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

    public static string Off() => """{ "Name": "Off" }""";

    public static string SongOption(string name, string file, string gamePath = "sound/bpmsolona.scd") =>
        $$"""{ "Name": {{Q(name)}}, "Files": { {{Q(gamePath)}}: {{Q(file)}} } }""";

    public static string PlainOption(string name) => $$"""{ "Name": {{Q(name)}}, "Files": { "chara/x.tex": "x.tex" } }""";

    public static string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);
}
