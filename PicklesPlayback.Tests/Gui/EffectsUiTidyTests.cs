using System.IO;
using System.Text.Json.Nodes;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The Effects window follows the theme; the main window's button reads "Add Effects".</summary>
public class EffectsUiTidyTests
{
    private static string Window() => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "EffectBrowserWindow.cs")).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int open = src.IndexOf('{', start);
        int depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        return src[start..];
    }

    [Fact] // [AC-cue-gates-try-effects-6]
    public void EffectsWindow_PushesAndPopsThemeScope()
    {
        var src = Window();
        Assert.Contains("private ThemeScope? scope;", src);
        Assert.Contains("scope = new ThemeScope(p);", Method(src, "public override void PreDraw()"));
        var post = Method(src, "public override void PostDraw()");
        Assert.True(Needle.At(post, "scope?.Dispose();") < Needle.At(post, "scope = null;"));
        // the confirm popup is drawn from Draw, so it sits inside the scope
        Assert.Contains("BeginPopupModal", Method(src, "public override void Draw()") + Method(src, "private void DrawConfirm"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-21]
    public void EffectsWindow_TitleUpdateDoesNotSkipScope()
    {
        var pre = Method(Window(), "public override void PreDraw()");
        Assert.DoesNotContain("return;", pre);   // an early return would draw a frame without the theme, then pop what was never pushed
        Assert.True(Needle.At(pre, "WindowName = Strings.Effects.TitleText;") < Needle.At(pre, "scope = new ThemeScope(p);"));
    }

    [Theory] // [AC-cue-gates-try-effects-7]
    [InlineData("en", "Add Effects")]
    [InlineData("de", "Effekte hinzufügen")]
    [InlineData("es", "Añadir efectos")]
    [InlineData("fr", "Ajouter des effets")]
    [InlineData("ja", "エフェクトを追加")]
    [InlineData("ko", "이펙트 추가")]
    [InlineData("ru", "Добавить эффекты")]
    [InlineData("zh", "添加特效")]
    public void EffectsButton_ReadsAddEffects_AllLocales(string lang, string text)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Localization", lang + ".json")))!;
        Assert.Equal(text, (string)json["Effects.Open"]!["message"]!);
        if (lang == "en") Assert.Equal("Effects", (string)json["Effects.Title"]!["message"]!);   // the window title stays
    }

    [Fact] // [AC-cue-gates-try-effects-7]
    public void EffectsButton_DefaultIsAddEffects() => Assert.Equal("Add Effects", new PicklesPlayback.Localization.EffectsStrings().Open);
}
