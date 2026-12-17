using Mono.Cecil;
using Mono.Cecil.Cil;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Where the window draws song names, and why a tag's text can't format or break them (docs/design/song-tags.md).</summary>
public class SongTagSourceTests
{
    private static string Src(params string[] path) =>
        File.ReadAllText(Path.Combine(new[] { PlayEmoteTests.SourceRoot() }.Concat(path).ToArray())).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int next = src.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        int nextPublic = src.IndexOf("\n    public ", start + signature.Length, StringComparison.Ordinal);
        int end = new[] { next, nextPublic }.Where(i => i > 0).DefaultIfEmpty(src.Length).Min();
        return src[start..end];
    }

    [Fact] // [AC-song-tags-2]
    public void SongAndQueueRows_DrawDisplay_RowInfoKeepsName()
    {
        var main = Src("Gui", "MainWindow.cs");
        var songRow = Method(main, "private void DrawSongRow");
        Assert.Contains("LibraryViewModel.Label(song.Parsed.Display) + \"##row\"", songRow);
        Assert.DoesNotContain("Parsed.Base", songRow);
        var queueRow = Method(main, "private void DrawQueueRow");
        Assert.Contains("LibraryViewModel.Label(row.Shown) + \"##q\"", queueRow);
        Assert.Contains("Shiny.DragCard(p, LibraryViewModel.Safe(row.Shown))", queueRow);
        Assert.DoesNotContain("row.Name", queueRow);
        Assert.Contains("$\"{row.Name}\\n{row.Key.GroupName}\"", Src("Gui", "QueueViewModel.cs"));   // RowInfo: the option name
        Assert.Contains("row.Primary.Length > 0 ? row.Primary : row.Shown", Src("Gui", "QueueViewModel.cs"));
        Assert.Contains("private static string Name(QueueRow r) => r.Primary.Length > 0 ? r.Primary : r.Shown;", Src("Gui", "CuePanelViewModel.cs"));
        var lib = Src("Gui", "LibraryViewModel.cs");
        Assert.Contains("new LibraryRow(key, s.Parsed.Display, 1, true, s)", lib);
        Assert.Contains("library.Get(keys[0])?.Parsed.Display ?? row.Label", lib);
        Assert.Contains("preview?.Toggle(song, LibraryViewModel.Safe(song.Parsed.Display), modRoot);", Src("Gui", "PreviewViewModel.cs"));
        var title = Src("Honorific", "SongTitleText.cs");
        Assert.Contains("Format(ParsedSongName parsed) => Format(parsed.Display);", title);
        Assert.Contains("Full(ParsedSongName parsed) => Full(parsed.Display);", title);
    }

    [Fact] // [AC-song-tags-9][EDGE-song-tags-19]
    public void ImGuiBindings_TextTextColoredSetTooltip_AreUnformatted_Cecil()
    {
        // Text, TextColored and SetTooltip never treat their text as a printf format: no "%%" escaping is needed (it would show).
        using var asm = AssemblyDefinition.ReadAssembly(typeof(Dalamud.Bindings.ImGui.ImGui).Assembly.Location);
        var imgui = asm.MainModule.Types.Single(t => t.FullName == "Dalamud.Bindings.ImGui.ImGui");
        static bool OneText(MethodDefinition m, int count) =>
            m.Parameters.Count == count && m.Parameters[^1].ParameterType.Name == "ImU8String";
        static IEnumerable<string> Calls(MethodDefinition m) =>
            m.Body.Instructions.Where(i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt)
                .Select(i => ((MethodReference)i.Operand).Name);
        static bool NoLiteral(MethodDefinition m) => m.Body.Instructions.All(i => i.OpCode != OpCodes.Ldstr);

        var text = imgui.Methods.Single(m => m.Name == "Text" && OneText(m, 1));
        Assert.Contains("TextUnformatted", Calls(text));
        Assert.True(NoLiteral(text));
        foreach (var m in imgui.Methods.Where(m => m.Name == "TextColored" && OneText(m, 2)))
        {
            Assert.Contains("Text", Calls(m));
            Assert.True(NoLiteral(m));
        }
        var tooltip = imgui.Methods.Single(m => m.Name == "SetTooltip" && OneText(m, 1));
        Assert.Contains("Text", Calls(tooltip));
        Assert.True(NoLiteral(tooltip));

        // "##" stays visible in a Selectable label; "%" and "{0}" are plain text all the way.
        Assert.Equal("a# #b%s", LibraryViewModel.Label("a##b%s"));
        var t = SongTags.From("100% {0} ##x %s", "50%")!;
        Assert.Equal(("100% {0} ##x %s", "50%"), (t.Title, t.Artist));
    }
}
