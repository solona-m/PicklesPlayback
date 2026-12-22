using PicklesPlayback.Library;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The saved dance index: untrusted on load, atomic on save.</summary>
public class DanceIndexFileTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "pp-di-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private string PathOf => Path.Combine(dir, "dance-index.json");

    internal static IndexedMod Mod(string d, params (string Group, string[] Options)[] groups) =>
        new(d, d + " name", new ModStamp(1, 2, 3, 0, 0, 0, 5),
            groups.Select(g => new IndexedDanceGroup(g.Group, GroupType.Single, true, g.Options)).ToList());

    [Fact] // [EDGE-cue-all-dances-8]
    public void Save_TempThenMove_NoTempLeft_RoundTrip()
    {
        var file = new DanceIndexFile(PathOf);
        var index = new DanceIndex("C:\\mods", new[] { Mod("A", ("Dances", new[] { "X", "Y" })), Mod("B") });
        file.Save(index);
        file.Save(index);   // over an existing file

        Assert.True(File.Exists(PathOf));
        Assert.False(File.Exists(PathOf + ".tmp"));
        var loaded = file.Load()!;
        Assert.True(loaded.SameAs(index));
        Assert.Equal("C:\\mods", loaded.Root);
        Assert.Single(loaded.DanceMods);
        var src = Repo.Read("PicklesPlayback/Library/DanceIndexFile.cs");
        Assert.Contains("File.Move(temp, path, overwrite: true)", src);
    }

    [Fact] // [EDGE-cue-all-dances-3]
    public void Malformed_WrongVersion_Oversize_ReturnNull()
    {
        Directory.CreateDirectory(dir);
        var file = new DanceIndexFile(PathOf);
        Assert.Null(file.Load());   // missing

        File.WriteAllText(PathOf, "{ not json");
        Assert.Null(file.Load());

        File.WriteAllText(PathOf, """{ "Version": 2, "Root": "x", "Mods": [] }""");
        Assert.Null(file.Load());

        File.WriteAllText(PathOf, """{ "Version": 1, "Root": "x", "Mods": "nope" }""");
        Assert.Null(file.Load());

        using (var fs = new FileStream(PathOf, FileMode.Create)) fs.SetLength(DanceIndexFile.MaxBytes + 1);
        Assert.Null(file.Load());

        // A BOM and comments are fine.
        File.WriteAllText(PathOf, "// saved\n{ \"Version\": 1, \"Root\": \"x\", \"Mods\": [], }", new System.Text.UTF8Encoding(true));
        Assert.NotNull(file.Load());
    }

    [Fact] // [EDGE-cue-all-dances-3]
    public void OverCapMods_DroppedOnLoad()
    {
        Directory.CreateDirectory(dir);
        string many = string.Join(",", Enumerable.Range(0, DanceIndex.Limits.MaxOptions + 1).Select(i => $"\"o{i}\""));
        File.WriteAllText(PathOf, $$"""
            { "Version": 1, "Root": "x", "Mods": [
              { "Dir": "Ok", "Name": "Ok", "Stamp": { "DirTicks": 1 }, "Groups": [ { "Name": "Dances", "Options": [ "A" ] } ] },
              { "Dir": "Big", "Name": "Big", "Stamp": { "DirTicks": 1 }, "Groups": [ { "Name": "Dances", "Options": [ {{many}} ] } ] },
              { "Dir": "Broken", "Name": "Broken", "Groups": [] },
              null
            ] }
            """);
        var loaded = new DanceIndexFile(PathOf).Load()!;
        Assert.Equal(new[] { "Ok" }, loaded.Mods.Select(m => m.Directory));
    }
}
