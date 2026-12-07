using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

public class ButtonIdTests
{
    // IconButtonWithText pushes its label as the id and draws Button(""), so its id equals a plain Button with the same label.
    [Fact] // [AC-playback-plugin-10][AC-playback-plugin-19][EDGE-playback-plugin-115]
    public void IconButtonLabels_NeverClashWithPlainButtons_UnlessScoped()
    {
        foreach (var file in new[] { "PicklesPlayback/Gui/MainWindow.cs", "PicklesPlayback/Gui/SettingsWindow.cs" })
        {
            var lines = Repo.Read(file).Replace("\r\n", "\n").Split('\n');
            var plain = lines.SelectMany(l => Regex.Matches(l, @"ImGui\.Button\(""([^""#]*)").Select(m => m.Groups[1].Value)).ToHashSet();
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("IconButtonWithText(")) continue;
                var labels = Regex.Matches(lines[i], @"""([^""]*)""").Select(m => m.Groups[1].Value);
                if (!labels.Any(plain.Contains)) continue;
                Assert.True(i > 0 && lines[i - 1].Contains("ImGui.PushID("), $"{file}:{i + 1} icon button shares its id with a plain Button");
            }
        }
    }
}
