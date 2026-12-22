using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

public class ButtonIdTests
{
    // IconButtonWithText pushes its label as the id and draws Button(""), so its id equals a plain Button with the same label.
    [Fact] // [AC-playback-plugin-10][AC-playback-plugin-19][EDGE-playback-plugin-115][AC-auto-mix-1]
    public void IconButtonLabels_NeverClashWithPlainButtons_UnlessScoped()
    {
        // IconButtonWithText's id is its whole (translated) label, so every one is scoped: no language can make two clash.
        int seen = 0;
        foreach (var file in new[] { "PicklesPlayback/Gui/MainWindow.cs", "PicklesPlayback/Gui/SettingsWindow.cs" })
        {
            var lines = Repo.Read(file).Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("IconButtonWithText(")) continue;
                seen++;
                Assert.True(i > 0 && lines[i - 1].Contains("ImGui.PushID("), $"{file}:{i + 1} icon button isn't scoped by PushID");
                Assert.True(i + 1 < lines.Length && lines[i + 1].Contains("ImGui.PopID();"), $"{file}:{i + 1} PushID isn't popped");
            }
        }
        Assert.Equal(4, seen);   // settings cog, Effects, queue Auto mix and queue Clear
    }
}
