using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Booth;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Booth;

public sealed class EditorBoothStateTests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "cu-editor-" + Guid.NewGuid().ToString("N"));
    private readonly EditorBoothState editor;
    private string Folder => Path.Combine(temp, "Mod", "laptop-feed");
    private string State => Path.Combine(Folder, "state.json");

    public EditorBoothStateTests()
    {
        editor = new EditorBoothState(temp, "Mod");
        Directory.CreateDirectory(Path.Combine(Folder, "pristine"));
    }

    public void Dispose()
    {
        try { Directory.Delete(temp, true); } catch (IOException) { }
    }

    private static string H(char c) => new(c, 64);

    [Fact] // [AC-booth-realign-5]
    public void EditsOnlyTheRepairedEntries()
    {
        string text = $$$"""
            {"Schema":7,"Files":[
              {"Relative":"a\\A.avfx","OriginalSha":"{{{H('A')}}}","AppliedSha":"{{{H('B')}}}","Laptop":"None","LaptopGen":null,"ScreenGen":2,"Later":{"x":[1,2]}},
              {"Relative":"b\\b.avfx","OriginalSha":"{{{H('C')}}}","AppliedSha":"{{{H('d')}}}","PriorSha":"{{{H('E')}}}","Laptop":"Animated","LaptopGen":4,"ScreenGen":null}],
             "Name":"日本 <&>"}
            """;
        File.WriteAllText(State, text);
        var read = editor.Read();
        Assert.NotNull(read.Of("a/a.avfx", H('b')));   // compared whatever the case of path and hash
        Assert.NotNull(read.Of("b/b.avfx", H('d')));
        Assert.NotNull(read.Of("b/b.avfx", H('e')));
        Assert.Null(read.Of("b/b.avfx", H('b')));

        byte[] edited = EditorBoothState.Edit(read.Bytes!, [new EditorEdit("a/a.avfx", H('1'), H('f'), H('b'), "Animated", 3, null)]);
        Assert.NotEqual(0xEF, edited[0]);
        var was = JsonNode.Parse(text)!.AsObject();
        var now = JsonNode.Parse(edited)!.AsObject();
        Assert.Equal(["Schema", "Files", "Name"], now.Select(p => p.Key));
        Assert.True(JsonNode.DeepEquals(was["Files"]![1], now["Files"]![1]));
        Assert.Equal("日本 <&>", (string)now["Name"]!);
        var row = now["Files"]![0]!.AsObject();
        Assert.Equal((H('1'), H('F'), H('B')), ((string)row["OriginalSha"]!, (string)row["AppliedSha"]!, (string)row["PriorSha"]!));
        Assert.Equal(("Animated", 3), ((string)row["Laptop"]!, (int)row["LaptopGen"]!));
        Assert.Null(row["ScreenGen"]);
        Assert.Equal("a\\A.avfx", (string)row["Relative"]!);
        Assert.Equal("{\"x\":[1,2]}", row["Later"]!.ToJsonString());
        Assert.False(new EditorBoothState(temp, "Mod").Read().Blocked);
    }

    [Fact] // [EDGE-booth-realign-10]
    public void NoUsableRecordTouchesNothing()
    {
        Assert.Equal((false, 0), (editor.Read().Blocked, editor.Read().Records.Count));   // no state.json
        File.WriteAllText(State, "{\"Files\":[{\"Rela");
        Assert.Equal((false, 0), (editor.Read().Blocked, editor.Read().Records.Count));   // the editor starts over from that too
        foreach (var none in new[] { new EditorBoothState(null, "Mod"), new EditorBoothState(Path.Combine(temp, "nowhere"), "Mod") })
        {
            Assert.False(none.Read().Blocked);
            Assert.Null(none.CleanCopy(H('a')));
            Assert.Equal([H('a')], none.Tidy([H('a')]));
        }
        Assert.False(Directory.Exists(Path.Combine(temp, "nowhere")));
    }

    [Fact] // [EDGE-booth-realign-11]
    public void LockedUnfamiliarOrJunctionStopsRepairs()
    {
        string row = $"\"Relative\":\"a.avfx\",\"OriginalSha\":\"{H('a')}\"";
        foreach (var odd in new[] { "[]", "null", "{}", "{\"Files\":{}}", "{\"Files\":[1]}", $"{{\"Files\":[{{{row}}}]}}", $"{{\"Files\":[{{{row},\"AppliedSha\":\"md5\"}}]}}",
                                    $"{{\"Files\":[{{{row},\"AppliedSha\":\"{H('b')}\",\"PriorSha\":5}}]}}" })
        {
            File.WriteAllText(State, odd);
            Assert.True(editor.Read().Blocked, odd);
        }
        File.WriteAllText(State, "{\"Files\":[]}");
        using (new FileStream(State, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.True(editor.Read().Blocked);
        using (new FileStream(State, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) Assert.False(editor.Read().Blocked);   // open for writing elsewhere
        using (var big = new FileStream(State, FileMode.Open)) big.SetLength((16 << 20) + 1);
        Assert.True(editor.Read().Blocked);

        Assert.True(new EditorBoothState(temp, "PROGRA~1").Read().Blocked);
        string link = Path.Combine(temp, "Linked");
        using var p = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{Path.Combine(temp, "Mod")}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link));
        var linked = new EditorBoothState(temp, "Linked");
        Assert.True(linked.Read().Blocked);
        Assert.Throws<UpdateException>(() => linked.KeepCleanCopy(Sha(B("x")), B("x")));
        Directory.Delete(link);
    }

    [Fact]
    public void FolderNameIsTheEditors()
    {
        Assert.Equal("DJ_ Mod", EditorBoothState.FolderName(" DJ: Mod. "));
        Assert.Equal("unknown", EditorBoothState.FolderName(" . "));
    }

    [Fact] // [EDGE-booth-realign-27]
    public void TidiesOnlyUnnamedListedCopies()
    {
        string named = Sha(B("named")), unused = Sha(B("unused")), theirs = Sha(B("the editor's"));
        foreach (var s in new[] { "named", "unused" }) editor.KeepCleanCopy(Sha(B(s)), B(s));
        string Copy(string sha) => Path.Combine(Folder, "pristine", sha.ToUpperInvariant() + ".avfx");
        File.WriteAllText(Copy(theirs), "the editor's");
        string state = $"{{\"Files\":[{{\"Relative\":\"a.avfx\",\"OriginalSha\":\"{named.ToUpperInvariant()}\",\"AppliedSha\":\"{H('b')}\"}}]}}";

        File.WriteAllText(State, state);
        File.WriteAllText(State + ".bad-1", "set aside");
        Assert.Equal(2, editor.Tidy([named, unused]).Count);   // what was set aside may still name it
        File.Delete(State + ".bad-1");
        File.WriteAllText(State, "{}");
        Assert.Equal(2, editor.Tidy([named, unused]).Count);
        Assert.True(File.Exists(Copy(unused)));
        File.WriteAllText(State, state);
        Assert.Equal([named], editor.Tidy([named, unused]));
        Assert.True(File.Exists(Copy(named)) && File.Exists(Copy(theirs)));
        Assert.False(File.Exists(Copy(unused)));
    }

    [Fact] // [EDGE-booth-realign-36]
    public void TidiesOnlyItsOwnStrays()
    {
        foreach (var f in new[] { "state.json", "state.json.cu-new", "state.json.cu-old", "layers.json.cu-old", "state.json.tmp" }) File.WriteAllText(Path.Combine(Folder, f), "{\"Files\":[]}");
        editor.Tidy([]);
        Assert.Equal(["layers.json.cu-old", "state.json", "state.json.tmp"], Directory.GetFiles(Folder).Select(Path.GetFileName).Order());

        // not while the editor runs
        using var env = BoothMod.Install();
        File.WriteAllText(BoothMod.State(env) + ".cu-old", "stray");
        env.Editor.IsRunning = true;
        env.Run(2);
        Assert.True(File.Exists(BoothMod.State(env) + ".cu-old"));
        env.Editor.IsRunning = false;
        env.Run(3);
        Assert.False(File.Exists(BoothMod.State(env) + ".cu-old"));
    }
}
