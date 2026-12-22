using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The Settings window in five tabs, with each explanation behind a (?) (docs/design/settings-tabs.md).</summary>
public class SettingsTabsTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine([PlayEmoteTests.SourceRoot(), .. parts])).Replace("\r\n", "\n");

    private static string Window() => Src("Gui", "SettingsWindow.cs");

    // A method's text, from its signature to the first closing brace at its own indent.
    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int end = src.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        Assert.True(end > start, signature);
        return src[start..end];
    }

    private static void InOrder(string text, params string[] needles)
    {
        int at = 0;
        foreach (var n in needles)
        {
            int i = text.IndexOf(n, at, StringComparison.Ordinal);
            Assert.True(i >= 0, $"'{n}' missing or out of order");
            at = i + n.Length;
        }
    }

    private static int Count(string src, string needle) => Regex.Matches(src, Regex.Escape(needle)).Count;

    private static readonly string[] Tabs = ["DrawModsTab", "DrawPlaybackTab", "DrawCharacterTab", "DrawAdvancedTab", "DrawHelpTab"];

    // The 14 help texts: the field each is drawn by, and its English.
    private static readonly (string Member, string Text)[] Helps =
    [
        ("Messages.DelayHelp", Messages.DelayHelp),
        ("Messages.EmoteHelp", Messages.EmoteHelp),
        ("Messages.StopEmoteHelp", Messages.StopEmoteHelp),
        ("Messages.ExpressionEmoteHelp", Messages.ExpressionEmoteHelp),
        ("Strings.Settings.HonorificHelp", Strings.Settings.HonorificHelp),
        ("Strings.Settings.TitleVfxHelp", Strings.Settings.TitleVfxHelp),
        ("Strings.Settings.SongSwapHelp", Strings.Settings.SongSwapHelp),
        ("Strings.Settings.CueSwapHelp", Strings.Settings.CueSwapHelp),
        ("Strings.Settings.RenewPlayerSyncHelp", Strings.Settings.RenewPlayerSyncHelp),
        ("t.Help", Strings.ModUpdate.Help),
        ("Messages.AutoFilterCompatibleHelp", Messages.AutoFilterCompatibleHelp),
        ("Messages.CompatibleEnergyRangeHelp", Messages.CompatibleEnergyRangeHelp),
        ("Strings.Cue.SettingsHelp", Strings.Cue.SettingsHelp),
        ("Strings.Settings.SaveLogsHelp", Strings.Settings.SaveLogsHelp),
    ];

    [Fact] // [AC-settings-tabs-1][EDGE-settings-tabs-14]
    public void SettingsWindow_Draw_TabBarWithFiveTabsInOrder()
    {
        var draw = Method(Window(), "public override void Draw()");
        InOrder(draw, "vm.Sync(s);", "Shiny.GradientHeader(", "if (ImGui.BeginTabBar(\"##settingstabs\"))", "bool mods = vm.TakeModsTabRequest();",
                "if (ImGui.BeginTabItem(Strings.Settings.ModsTabItem, mods ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))",
                "TabBody(DrawModsTab, s);", "ImGui.EndTabItem();",
                "if (ImGui.BeginTabItem(Strings.Settings.PlaybackTabItem))", "TabBody(DrawPlaybackTab, s);", "ImGui.EndTabItem();",
                "if (ImGui.BeginTabItem(Strings.Settings.CharacterTabItem))", "TabBody(DrawCharacterTab, s);", "ImGui.EndTabItem();",
                "if (ImGui.BeginTabItem(Strings.Settings.AdvancedTabItem))", "TabBody(DrawAdvancedTab, s);", "ImGui.EndTabItem();",
                "if (ImGui.BeginTabItem(Strings.Tour.HelpTabItem))", "TabBody(DrawHelpTab, s);", "ImGui.EndTabItem();",
                "ImGui.EndTabBar();");
        Assert.Equal(5, Count(draw, "ImGui.BeginTabItem("));
        Assert.Equal(1, Count(Window(), "ImGuiTabItemFlags.SetSelected"));   // only Mods
    }

    [Fact] // [AC-settings-tabs-1][EDGE-settings-tabs-14]
    public void SettingsVm_WindowOpened_RequestsModsTabOnce()
    {
        var posts = new List<EditCommand>();
        var vm = new SettingsViewModel(posts.Add);
        Assert.False(vm.TakeModsTabRequest());
        vm.WindowOpened();
        Assert.True(vm.TakeModsTabRequest());
        Assert.False(vm.TakeModsTabRequest());
        vm.WindowOpened();
        Assert.True(vm.TakeModsTabRequest());
        Assert.Equal(2, posts.Count);
        Assert.All(posts, p => Assert.IsType<EditCommand.MarkCueNoticeSeen>(p));
        Assert.Contains("public override void OnOpen() => vm.WindowOpened();", Window());
    }

    [Fact] // [AC-settings-tabs-1][AC-settings-tabs-8]
    public void TabLabels_EnglishPins_IdsDistinct()
    {
        var items = new[] { Strings.Settings.ModsTabItem, Strings.Settings.PlaybackTabItem, Strings.Settings.CharacterTabItem,
                            Strings.Settings.AdvancedTabItem, Strings.Tour.HelpTabItem };
        Assert.Equal(new[] { "Mods", "Playback", "Character", "Advanced", "Help" }, items.Select(i => i[..i.IndexOf("###", StringComparison.Ordinal)]));
        var ids = items.Select(i => i[i.IndexOf("###", StringComparison.Ordinal)..]).ToArray();
        Assert.Equal(new[] { "###settingsmods", "###settingsplayback", "###settingscharacter", "###settingsadvanced", "###settingshelp" }, ids);
        // Derived once in the holders' constructors, never concatenated per frame.
        var strings = Src("Localization", "Strings.cs");
        foreach (var (field, holder) in new[] { ("ModsTabItem = TabMods + \"###settingsmods\";", "SettingsStrings"),
                                                ("HelpTabItem = HelpHeading + \"###settingshelp\";", "TourStrings") })
            Assert.True(Needle.At(strings, field) > Needle.At(strings, $"public {holder}()"));
        Assert.DoesNotContain("+ \"###settings", Window());
    }

    [Fact] // [AC-settings-tabs-2]
    public void EachSectionInExactlyOneTab()
    {
        var src = Window();
        InOrder(Method(src, "private void DrawModsTab("), "Shiny.SectionHeading(p, Strings.Settings.HeadSongMods);", "DrawCueMods(s);",
                "if (ModUpdate != null)", "DrawModUpdate(ModUpdate);");
        InOrder(Method(src, "private void DrawPlaybackTab("), "Shiny.SectionHeading(p, Strings.Settings.HeadSongSwitch);",
                "Shiny.SectionHeading(p, Strings.Settings.HeadFilterCompatible);");
        InOrder(Method(src, "private void DrawCharacterTab("), "DrawOnPlay(s);", "DrawOnStop(s);", "DrawExpression(s);", "DrawHonorific(s);", "DrawTitleVfx(s);");
        InOrder(Method(src, "private void DrawAdvancedTab("), "DrawSongSwap(s);", "DrawPlayerSync(s);");
        InOrder(Method(src, "private void DrawHelpTab("), "ImGui.Button(Strings.Tour.ReplayButton)", "ImGui.Button(Strings.Settings.SaveLogsButton)");
        foreach (var call in new[] { "DrawCueMods(s);", "DrawModUpdate(ModUpdate);", "DrawOnPlay(s);", "DrawOnStop(s);", "DrawExpression(s);",
                                     "DrawHonorific(s);", "DrawTitleVfx(s);", "DrawSongSwap(s);", "DrawPlayerSync(s);", "DrawCueSwap(s);",
                                     "Strings.Settings.HeadSongMods", "Strings.Settings.HeadSongSwitch", "Strings.Settings.HeadFilterCompatible",
                                     "ImGui.Button(Strings.Tour.ReplayButton)", "ImGui.Button(Strings.Settings.SaveLogsButton)" })
            Assert.True(Count(src, call) == 1, call);
    }

    [Fact] // [AC-settings-tabs-3][EDGE-settings-tabs-6]
    public void TabBody_ChildScrollsOnly_EndChildAlways()
    {
        var src = Window();
        var body = Method(src, "private static void TabBody(Action<ControllerSnapshot> draw, ControllerSnapshot s)");
        Assert.Contains("if (ImGui.BeginChild(\"##settingsbody\", Vector2.Zero, false, ImGuiWindowFlags.AlwaysUseWindowPadding)) draw(s);\n        ImGui.EndChild();", body);
        Assert.Equal(1, Count(src, "ImGui.BeginChild(\"##settingsbody\""));
        var draw = Method(src, "public override void Draw()");
        Assert.DoesNotContain("BeginChild", draw);   // the header and the tab row stay outside the scrolling child
    }

    [Fact] // [EDGE-settings-tabs-6]
    public void TabBar_EndOnlyWhenBegun_RequestTakenInside()
    {
        var draw = Method(Window(), "public override void Draw()");
        int bar = Needle.At(draw, "if (ImGui.BeginTabBar(\"##settingstabs\"))\n        {");
        int barEnd = Needle.At(draw, "            ImGui.EndTabBar();\n        }");
        Assert.True(bar < Needle.At(draw, "vm.TakeModsTabRequest()") && Needle.At(draw, "vm.TakeModsTabRequest()") < barEnd);
        Assert.Equal(5, Count(draw, "                ImGui.EndTabItem();\n            }"));   // each inside its BeginTabItem's if
    }

    [Fact] // [EDGE-settings-tabs-5]
    public void TabBar_DefaultFitting()
    {
        var src = Window();
        Assert.DoesNotContain("ImGuiTabBarFlags", src);
        Assert.DoesNotContain("NoTooltip", src);
    }

    [Fact] // [AC-settings-tabs-4][EDGE-settings-tabs-13][EDGE-settings-tabs-16]
    public void Shiny_HelpMarker_WrapsDimHoverableWhenDisabled()
    {
        var shiny = Src("Gui", "Shiny.cs");
        Assert.Contains("private const string HelpMark = \"(?)\";", shiny);
        var marker = Method(shiny, "public static void HelpMarker(ThemePalette p, string text)");
        InOrder(marker, "ImGui.SameLine();", "if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(HelpMark).X) ImGui.NewLine();",
                "ImGui.TextColored(p.TextDim, HelpMark);", "if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))",
                "ImGui.BeginTooltip();", "ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);", "ImGui.TextUnformatted(text);",
                "ImGui.PopTextWrapPos();", "ImGui.EndTooltip();", "ImGui.PopStyleVar();");
        // Full alpha for the tooltip, also when the (?) is drawn inside a disabled block (the cue swap with song swap off).
        InOrder(marker, "if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))", "ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);", "ImGui.BeginTooltip();");
        Assert.Equal(1, Count(marker, "PushStyleVar"));   // pushed and popped only inside the hover branch
        Assert.Equal(1, Count(marker, "PopStyleVar"));
        Assert.Equal(1, Count(marker, "BeginTooltip"));
        Assert.Equal(1, Count(marker, "EndTooltip"));
        Assert.DoesNotContain("SetTooltip", marker);   // SetTooltip would read % as a format
        var heading = Method(shiny, "public static void SectionHeading(ThemePalette p, string title, string? help = null)");
        InOrder(heading, "ImGui.TextColored(p.AccentBright, title);", "if (help != null) HelpMarker(p, help);", "AddRectFilledMultiColor(");
    }

    [Fact] // [AC-settings-tabs-4]
    public void SettingsWindow_NoHelpParagraphs_EachHelpBehindOneMarker()
    {
        var src = Window();
        Assert.DoesNotMatch(@"Wrapped\(p\.TextDim,\s*[\w.]*Help\)", src);
        foreach (var (member, _) in Helps)
        {
            int n = Regex.Matches(src, @"Shiny\.HelpMarker\(p, " + Regex.Escape(member) + @"\)").Count
                  + Regex.Matches(src, @"Shiny\.SectionHeading\(p, [\w.]+, " + Regex.Escape(member) + @"\)").Count;
            Assert.True(n == 1, $"{member}: {n} markers");
        }
        // Each marker comes right after the control it explains.
        foreach (var pair in new[]
                 {
                     "vm.ToggleEmote(s);\n        Shiny.HelpMarker(p, Messages.EmoteHelp);",
                     "vm.ToggleStopEmote(s);\n        Shiny.HelpMarker(p, Messages.StopEmoteHelp);",
                     "vm.ToggleExpression(s);\n        Shiny.HelpMarker(p, Messages.ExpressionEmoteHelp);",
                     "vm.ToggleHonorificTitle(s);\n        Shiny.HelpMarker(p, Strings.Settings.HonorificHelp);",
                     "vm.ToggleTitleVfx(s);\n        Shiny.HelpMarker(p, Strings.Settings.TitleVfxHelp);",
                     "vm.ToggleSongSwap(s);\n        Shiny.HelpMarker(p, Strings.Settings.SongSwapHelp);",
                     "vm.ToggleCueSwap(s);\n            Shiny.HelpMarker(p, Strings.Settings.CueSwapHelp);",
                     "vm.ToggleRenewPlayerSyncToken(s);\n        Shiny.HelpMarker(p, Strings.Settings.RenewPlayerSyncHelp);",
                     "vm.DelayDeactivated(s);\n        Shiny.HelpMarker(p, Messages.DelayHelp);",
                     "vm.ToggleAutoFilterCompatible(s);\n        Shiny.HelpMarker(p, Messages.AutoFilterCompatibleHelp);",
                     "vm.EnergyRangeDeactivated(s);\n        Shiny.HelpMarker(p, Messages.CompatibleEnergyRangeHelp);",
                     "ImGui.EndDisabled();\n        Shiny.HelpMarker(p, Strings.Settings.SaveLogsHelp);",
                     "Shiny.SectionHeading(p, Strings.Cue.Head, Strings.Cue.SettingsHelp);",
                     "Shiny.SectionHeading(p, t.Head, t.Help);",
                 })
            Assert.Contains(pair, src);
    }

    [Fact] // [AC-settings-tabs-5]
    public void HelpTexts_ShorterAndKeepTheFacts()
    {
        Assert.Equal(14, Helps.Length);
        Assert.All(Helps, h => Assert.True(h.Text.Length <= 350, $"{h.Member}: {h.Text.Length}"));
        Assert.True(Helps.Sum(h => h.Text.Length) <= 2975, $"total {Helps.Sum(h => h.Text.Length)}");

        Assert.Contains("it replaces any emote you're doing", Messages.EmoteHelp);
        Assert.Contains("people synced to you", Messages.StopEmoteHelp);
        Assert.Contains("your screen only", Messages.StopEmoteHelp);
        Assert.Contains("people near you see it", Messages.ExpressionEmoteHelp);
        Assert.Contains("People synced to you see it too", Strings.Settings.HonorificHelp);
        Assert.Contains("People synced to you see it too", Strings.Settings.TitleVfxHelp);
        Assert.Contains("from the dance's loop on", Strings.Settings.TitleVfxHelp);   // the scroller waits for the loop: not broken in the intro
        foreach (var s in new[] { "hooks game functions", "Suterusu", "Ottermandias" }) Assert.Contains(s, Strings.Settings.SongSwapHelp);
        foreach (var s in new[] { "looping dance emote your DJ mod replaces", "no start part", "try the other mode", "People synced to you", "redraws you on their side" })
            Assert.Contains(s, Strings.Settings.CueSwapHelp);
        foreach (var s in new[] { "reaches into PlayerSync", "untick", "at least a minute before your set", "2 h 15 min" })
            Assert.Contains(s, Strings.Settings.RenewPlayerSyncHelp);
        Assert.Contains("nothing is sent anywhere", Strings.Settings.SaveLogsHelp);

        Assert.Equal("Only between songs during autoplay; Play, Next, Prev and Stop switch at once.", Messages.DelayHelp);
        Assert.Equal("About a second after you press Play from Stop; it replaces any emote you're doing. Skipped if it can't run. Expressions are picked under Expression.", Messages.EmoteHelp);
        Assert.Equal("While a song plays, your Honorific title shows its name and artist (up to 32 characters). People synced to you see it too.", Strings.Settings.HonorificHelp);
        Assert.Equal("While you dance a DJ Pickles dance, a panel above your head scrolls the song's name and artist from the dance's loop on. People synced to you see it too. Not in TMP: BPM Breakdown or TMP: BeatzBunny. Your DJ mod isn't changed.", Strings.Settings.TitleVfxHelp);
        Assert.Equal("When only the song changes, it switches without a redraw, so your dance keeps going. It hooks game functions, and is off while the title scroller is on. People synced to you hear the new song only if their sync plugin re-sends your files; PlayerSync doesn't yet. Based on Suterusu's PlayerSync music code and Ottermandias' Penumbra sound hook.", Strings.Settings.SongSwapHelp);
        Assert.Equal("If only dances and VFX change, Cue-cumber redoes the dance emote without a redraw. Needs Switch songs without redrawing me. For Play a chosen emote, pick a looping dance emote your DJ mod replaces, with no start part. If nothing changes, try the other mode. People synced to you see it when PlayerSync loads a new file and redraws you on their side.", Strings.Settings.CueSwapHelp);
        Assert.Equal("Keeps your DJ Pickles mod up to date. Only changed files download; your own songs, dances, pictures and menu choices are kept. Updates apply when no song is playing.", Strings.ModUpdate.Help);
        Assert.Equal("The panel under the library lists every installed dance. Tick a mod here for its VFX too, or to change a group's role (guessed from its files); each queued song can change them when it starts.", Strings.Cue.SettingsHelp);
    }

    [Fact] // [AC-settings-tabs-6][EDGE-settings-tabs-12]
    public void WarningsAndStatusStayInline()
    {
        var src = Window();
        foreach (var s in new[]
                 {
                     "foreach (var hint in SettingsViewModel.EmoteHints(e)) Wrapped(p.Warn, hint);",
                     "foreach (var hint in SettingsViewModel.StopEmoteHints(e, s.PlayEmote)) Wrapped(p.Warn, hint);",
                     "foreach (var hint in SettingsViewModel.ExpressionHints(e)) Wrapped(p.Warn, hint);",
                     "if (SettingsViewModel.HonorificHint(s) is { } hint) Wrapped(hint.Warn ? p.Warn : p.TextDim, hint.Text);",
                     "if (SettingsViewModel.TitleVfxHint(s) is { } hint) Wrapped(p.Warn, hint);",
                     "if (SettingsViewModel.SongSwapHint(s) is { } hint) Wrapped(p.Warn, hint);",
                     "if (SettingsViewModel.RenewPlayerSyncHint(runtime) is { } hint) Wrapped(p.Warn, hint);",
                     "foreach (var hint in SettingsViewModel.CueSwapEmoteHints(e, s.CueSwapEmoteLoops)) Wrapped(p.Warn, hint);",
                     "var (status, warn) = m.StatusText();\n        Wrapped(warn ? p.Warn : p.Text, status);",
                     "if (m.UpdateNowWarning is { } w) Wrapped(p.Warn, w);",
                     "Wrapped(p.TextDim, t.CopyPrompt);",
                     "if (logVm.Status is { } status) Wrapped(status.Warn ? p.Warn : p.TextDim, status.Text);",
                     "foreach (var (text, warn) in SettingsViewModel.FollowingText(s)) Wrapped(warn ? p.Warn : p.TextDim, LibraryViewModel.Safe(text));",
                     "ImGui.TextColored(p.Warn, string.Format(Strings.Settings.ScanProblemsFmt, s.ScanProblems));",
                 })
            Assert.Contains(s, src);
        Assert.Equal(2, Count(src, "if (refused != null) Wrapped(p.Warn, refused);"));
        foreach (Match m in Regex.Matches(src, @"Shiny\.HelpMarker\(p, ([^)]*)\)"))
            Assert.Contains(m.Groups[1].Value, Helps.Select(h => h.Member));   // nothing but help behind a (?)
    }

    [Fact] // [AC-settings-tabs-8][EDGE-settings-tabs-5]
    public void TabLabels_ShortInEveryLocale()
    {
        foreach (var lang in new[] { "en", "de", "es", "fr", "ja", "ko", "ru", "zh" })
        {
            var t = LocalizationTests.Load(lang);
            foreach (var key in new[] { "Settings.TabMods", "Settings.TabPlayback", "Settings.TabCharacter", "Settings.TabAdvanced", "Tour.HelpHeading" })
                Assert.True(t[key].Message.Length is >= 1 and <= 16, $"[{lang}] {key}: {t[key].Message}");
        }
    }

    [Fact] // [AC-settings-tabs-8]
    public void HelpDescriptions_SayTooltip()
    {
        var en = LocalizationTests.Load("en");
        foreach (var key in new[] { "Messages.DelayHelp", "Messages.EmoteHelp", "Messages.StopEmoteHelp", "Messages.ExpressionEmoteHelp",
                                    "Settings.HonorificHelp", "Settings.TitleVfxHelp", "Settings.SongSwapHelp", "Settings.CueSwapHelp",
                                    "Settings.RenewPlayerSyncHelp", "ModUpdate.Help", "Messages.AutoFilterCompatibleHelp",
                                    "Messages.CompatibleEnergyRangeHelp", "Cue.SettingsHelp", "Settings.SaveLogsHelp" })
            Assert.StartsWith("Tooltip of the (?)", en[key].Description);
        Assert.DoesNotContain("30 s", en["Settings.RenewPlayerSyncHelp"].Description);
        Assert.DoesNotContain("Stop", en["Settings.HonorificHelp"].Description);
        Assert.Contains("tab", en["Tour.HelpHeading"].Description);
    }

    [Fact] // [AC-settings-tabs-9]
    public void TourAndReadme_PointToNewPlaces()
    {
        Assert.Equal("Your mods, the autoplay delay, the emotes on Play and Stop, the expression after each song starts, and Filter compatible on right-click and when adding songs, split into tabs. /pickles play, next, prev and stop work from chat. \"Show the tour again\" is on the Help tab.", Messages.TourSettingsBody);
        Assert.DoesNotContain("each on its own tab", Messages.TourSettingsBody);
        Assert.DoesNotContain("bottom of Settings", Messages.TourSettingsBody);
        var root = Path.Combine(PlayEmoteTests.SourceRoot(), "..");
        var readme = Regex.Replace(File.ReadAllText(Path.Combine(root, "README.md")), @"\s+", " ");
        foreach (var s in new[] { "Settings → Help → Show the tour again", "Settings → Advanced → Experimental", "Settings → Mods → **DJ mod updates**",
                                  "In Settings → Mods, open the dropdown under Dances & VFX", "Mods, Playback, Character, Advanced and Help" })
            Assert.Contains(s, readme);
        Assert.DoesNotContain("under Show the tour again", readme);
        Assert.DoesNotContain("Settings > Show the tour again", readme);
        var design = File.ReadAllText(Path.Combine(root, "docs", "design", "settings-tabs.md"));
        foreach (var s in new[] { "Settings → Experimental", "Settings > Honorific title", "Advanced tab", "Character tab", "Mods tab", "Playback tab", "Help tab" })
            Assert.Contains(s, design);
    }

    [Fact] // [EDGE-settings-tabs-1]
    public void ModsTab_ModUpdateOptional()
    {
        var src = Window();
        Assert.Contains("DrawCueMods(s);\n\n        if (ModUpdate != null)\n        {\n            ImGui.Spacing();\n            DrawModUpdate(ModUpdate);\n        }", Method(src, "private void DrawModsTab("));
    }

    [Fact] // [EDGE-settings-tabs-2]
    public void PlayerSync_MarkerOutsideDisabledScope()
    {
        var body = Method(Window(), "private void DrawPlayerSync(");
        Assert.Contains("        using (ImRaii.Disabled(!playerSyncAvailable))\n" +
                        "            if (ImGui.Checkbox(Strings.Settings.RenewPlayerSyncCheck, ref on)) vm.ToggleRenewPlayerSyncToken(s);\n" +
                        "        Shiny.HelpMarker(p, Strings.Settings.RenewPlayerSyncHelp);\n" +
                        "        if (SettingsViewModel.RenewPlayerSyncHint(runtime) is { } hint) Wrapped(p.Warn, hint);", body);
    }

    [Fact] // [EDGE-settings-tabs-3]
    public void CueSwap_MarkerAfterCheckbox_InsideSongSwapDisabled()
    {
        var body = Method(Window(), "private void DrawCueSwap(");
        InOrder(body, "using (ImRaii.Disabled(!s.SongSwapEnabled))", "ImGui.Checkbox(Strings.Settings.CueSwapCheck, ref on)",
                "Shiny.HelpMarker(p, Strings.Settings.CueSwapHelp);", "using (ImRaii.Disabled(!s.CueSwapEnabled))");
    }

    [Fact] // [EDGE-settings-tabs-4]
    public void TabItems_IdPinned_SurviveLanguageSwitch()
    {
        var src = Window();
        foreach (Match m in Regex.Matches(src, @"ImGui\.BeginTabItem\(([^,)]+)"))
            Assert.Matches(@"^Strings\.\w+\.\w+TabItem$", m.Groups[1].Value);
        // Only an open resets the tab: a language switch never calls WindowOpened.
        Assert.Equal(1, Count(src, "vm.TakeModsTabRequest()"));
        Assert.Equal(1, Count(src, "vm.WindowOpened()"));
        Assert.Contains("vm.TakeModsTabRequest()", Method(src, "public override void Draw()"));
    }

    [Fact] // [EDGE-settings-tabs-8]
    public void FileDialog_DrawnOutsideTabs()
    {
        var src = Window();
        Assert.Equal(1, Count(src, "fileDialog.Draw();"));
        InOrder(Method(src, "public override void PostDraw()"), "fileDialog.Draw();", "scope?.Dispose();");
    }

    [Fact] // [EDGE-settings-tabs-10]
    public void Sliders_CommitBeforeMarker()
    {
        var tab = Method(Window(), "private void DrawPlaybackTab(");
        Assert.Contains("vm.DelayChanged(delay);\n        if (ImGui.IsItemDeactivatedAfterEdit()) vm.DelayDeactivated(s);\n        Shiny.HelpMarker(p, Messages.DelayHelp);", tab);
        Assert.Contains("vm.EnergyRangeChanged(range);\n        if (ImGui.IsItemDeactivatedAfterEdit()) vm.EnergyRangeDeactivated(s);\n        Shiny.HelpMarker(p, Messages.CompatibleEnergyRangeHelp);", tab);
    }

    [Fact] // [EDGE-settings-tabs-15]
    public void Guards_EverySectionReachedFromExactlyOneTab()
    {
        var src = Window();
        var draw = Method(src, "public override void Draw()");
        Assert.DoesNotContain("Shiny.SectionHeading(", draw);
        // Every method that draws a heading (other than the tab methods) is called from exactly one place, inside one tab method,
        // possibly through another section method (DrawCueSwap under DrawSongSwap).
        var methods = Regex.Matches(src, @"\n    private (?:static )?void (Draw\w+)\(").Select(m => m.Groups[1].Value).ToList();
        string Body(string name) => Method(src, $"void {name}(");
        foreach (var name in methods.Where(n => !Tabs.Contains(n) && Body(n).Contains("Shiny.SectionHeading(", StringComparison.Ordinal)))
        {
            var callers = methods.Where(c => c != name && Regex.IsMatch(Body(c), @"\b" + name + @"\(")).ToList();
            Assert.True(callers.Count == 1, $"{name} is drawn from {string.Join(", ", callers)}");
            Assert.True(Tabs.Contains(callers[0]), $"{name} is drawn from {callers[0]}, not a tab");
            Assert.DoesNotContain(name + "(", draw);
        }
        foreach (var tab in Tabs) Assert.Equal(1, Count(draw, "TabBody(" + tab + ", s);"));
        Assert.DoesNotMatch(@"Wrapped\(p\.TextDim,\s*[\w.]*Help\)", src);
    }
}
