using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using Xunit;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The Honorific title section in Settings, and the unload step in Plugin.cs.</summary>
public class HonorificSettingsTests
{
    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int end = src.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        return src[start..end];
    }

    [Fact] // [AC-honorific-title-4][AC-honorific-title-5]
    public void SettingsVm_Toggles_PostInverse()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        vm.ToggleHonorificTitle(ControllerSnapshot.Initial);
        vm.ToggleHonorificAbove(ControllerSnapshot.Initial);
        var on = ControllerSnapshot.Initial with { HonorificTitleEnabled = true, HonorificTitleAbove = true };
        vm.ToggleHonorificTitle(on);
        vm.ToggleHonorificAbove(on);
        Assert.Equal(new EditCommand[]
        {
            new Edit.SetHonorificTitle(true), new Edit.SetHonorificTitleAbove(true),
            new Edit.SetHonorificTitle(false), new Edit.SetHonorificTitleAbove(false),
        }, posted);
    }

    [Fact] // [AC-honorific-title-8]
    public void SettingsVm_HonorificHint()
    {
        var s = ControllerSnapshot.Initial;
        Assert.Equal((Strings.Settings.HonorificMissing, false), SettingsViewModel.HonorificHint(s));
        Assert.Equal((Strings.Settings.HonorificMissing, true), SettingsViewModel.HonorificHint(s with { HonorificTitleEnabled = true }));
        Assert.Null(SettingsViewModel.HonorificHint(s with { HonorificAvailable = true }));
        Assert.Null(SettingsViewModel.HonorificHint(s with { HonorificAvailable = true, HonorificTitleEnabled = true }));
    }

    [Fact] // [AC-honorific-title-4][AC-honorific-title-5][AC-honorific-title-8][AC-settings-tabs-7]
    public void SettingsWindow_DrawsHonorificSection_OnCharacterTabAfterExpression()
    {
        var src = Src(Path.Combine("Gui", "SettingsWindow.cs"));
        // [AC-settings-tabs-2] On the Character tab, after Expression.
        var tab = Method(src, "private void DrawCharacterTab(ControllerSnapshot s)");
        int expr = tab.IndexOf("DrawExpression(s);", StringComparison.Ordinal);
        int honorific = tab.IndexOf("DrawHonorific(s);", StringComparison.Ordinal);
        Assert.True(expr >= 0 && honorific > expr);
        Assert.True(src.IndexOf("private void DrawHonorific(", StringComparison.Ordinal) < src.IndexOf("public override void Draw()", StringComparison.Ordinal));

        var body = Method(src, "private void DrawHonorific(ControllerSnapshot s)");
        Assert.Contains("Shiny.SectionHeading(p, Strings.Settings.HeadHonorific);", body);
        Assert.Contains("ImGui.Checkbox(Strings.Settings.HonorificTitleCheck, ref on)) vm.ToggleHonorificTitle(s);\n" +
                        "        Shiny.HelpMarker(p, Strings.Settings.HonorificHelp);", body);   // [AC-settings-tabs-4]
        int disabled = body.IndexOf("using (ImRaii.Disabled(!s.HonorificTitleEnabled))", StringComparison.Ordinal);
        int above = body.IndexOf("ImGui.Checkbox(Strings.Settings.HonorificAboveCheck, ref above)) vm.ToggleHonorificAbove(s);", StringComparison.Ordinal);
        Assert.True(disabled >= 0 && above > disabled);
        Assert.True(body.IndexOf("Shiny.HelpMarker(p, Strings.Settings.HonorificHelp);", StringComparison.Ordinal) < disabled);
        Assert.Contains("SettingsViewModel.HonorificHint(s)", body);
        Assert.Contains("hint.Warn ? p.Warn : p.TextDim", body);

        Assert.EndsWith("###honorifictitle", Strings.Settings.HonorificTitleCheck);
        Assert.EndsWith("###honorificabove", Strings.Settings.HonorificAboveCheck);
    }

    [Fact] // [AC-honorific-title-3][EDGE-honorific-title-16]
    public void Plugin_Dispose_TitleStepAlwaysDisposesHonorific()
    {
        var src = Src("Plugin.cs");
        int start = src.IndexOf("ShutdownSequence.Run(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string call = src[start..src.IndexOf("log);", start, StringComparison.Ordinal)];
        int updates = call.IndexOf("Framework.Update -= OnUpdate", StringComparison.Ordinal);
        int @try = call.IndexOf("try {", StringComparison.Ordinal);
        int clear = call.IndexOf("controller.ClearHonorificTitle()", StringComparison.Ordinal);
        int @finally = call.IndexOf("finally", StringComparison.Ordinal);
        int dispose = call.IndexOf("honorific.Dispose()", StringComparison.Ordinal);
        int temp = call.IndexOf("penumbra.RemoveTemporarySettings", StringComparison.Ordinal);
        Assert.True(updates >= 0 && @try > updates && clear > @try && @finally > clear && dispose > @finally && temp > dispose,
                    "the title step: after updates stop, before the temporary settings; Honorific always disposed");
        Assert.Matches(new Regex(@"honorific: honorific[,)]"), src);
    }
}
