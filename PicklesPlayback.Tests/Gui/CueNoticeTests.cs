using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The one-time Dances &amp; VFX notice at the top of the main window.</summary>
public class CueNoticeTests
{
    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    private static string Json(Configuration c) => JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud);
    private static Configuration Parse(string json) => JsonConvert.DeserializeObject<Configuration>(json, Dalamud)!;
    private static Configuration RoundTrip(Configuration c) => Parse(Json(c));

    private static string Src(params string[] path) =>
        File.ReadAllText(Path.Combine([PlayEmoteTests.SourceRoot(), .. path])).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int depth = 0;
        for (int i = src.IndexOf('{', start); i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        throw new InvalidOperationException("unbalanced: " + signature);
    }

    private static int Marks(List<EditCommand> posts) => posts.Count(e => e is Edit.MarkCueNoticeSeen);

    private static (CueNoticeViewModel Vm, List<EditCommand> Posts, Func<int> Opens) Vm()
    {
        var posts = new List<EditCommand>();
        int opens = 0;
        return (new CueNoticeViewModel(posts.Add, () => opens++), posts, () => opens);
    }

    private static readonly ControllerSnapshot Due = ControllerSnapshot.Initial with { ShowCueNotice = true };

    // a DJ who has had the plugin before: the tour is done (a fresh install holds the notice, see TourNotSeen)
    private static ControllerRig Started(Configuration? c = null)
    {
        c ??= new Configuration { TourSeen = true };
        var r = new ControllerRig(c);
        r.Start();
        return r;
    }

    // ------------------------------------------------------------------ controller

    [Fact] // [AC-dances-vfx-notice-1][AC-dances-vfx-notice-5]
    public void Controller_NoModsNotSeen_PublishesShowCueNotice()
    {
        using var r = Started();
        Assert.True(r.Snap.ShowCueNotice);
        Assert.True(Vm().Vm.Visible(r.Snap));
    }

    [Fact] // [EDGE-dances-vfx-notice-14]
    public void Controller_TourNotSeen_NoticeHeld_ShowsOnceTourDone()
    {
        using var r = Started(new Configuration { TourSeen = false });
        Assert.False(r.Snap.ShowCueNotice);   // a fresh install: the tour first, never both at once
        r.Controller.Post(new Edit.MarkTourSeen());
        r.Wait(1);
        Assert.True(r.Snap.TourSeen);
        Assert.True(r.Snap.ShowCueNotice);
    }

    [Fact] // [AC-dances-vfx-notice-2][AC-dances-vfx-notice-5]
    public void Relaunch_NotRetired_ShowsAgain_Retired_NeverAgain()
    {
        Configuration next;
        using (var a = Started()) { Assert.True(a.Snap.ShowCueNotice); next = RoundTrip(a.Config); }
        using (var b = Started(next))
        {
            Assert.True(b.Snap.ShowCueNotice);   // a new launch, not retired: still there
            b.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
            int saves = b.Saves;
            b.Controller.Post(new Edit.MarkCueNoticeSeen());
            b.Wait(1);
            Assert.Equal(saves + 1, b.Saves);
            Assert.True(b.Config.CueNoticeSeen);
            Assert.Equal(JTokenType.Boolean, JObject.Parse(Json(b.Config))["CueNoticeSeen"]!.Type);
            next = RoundTrip(b.Config);
        }
        using var c = Started(next);
        Assert.False(c.Snap.ShowCueNotice);
    }

    [Fact] // [AC-dances-vfx-notice-4][EDGE-dances-vfx-notice-10]
    public void Controller_MarkCueNoticeSeen_SetsFlag_HidesNotice()
    {
        using var r = Started();
        r.Controller.Post(new Edit.MarkCueNoticeSeen());
        r.Update();
        Assert.True(r.Config.CueNoticeSeen);
        Assert.False(r.Snap.ShowCueNotice);
        Assert.False(Vm().Vm.Visible(r.Snap));   // the main window opened later: a fresh view model, still hidden
    }

    [Fact] // [AC-dances-vfx-notice-6][EDGE-dances-vfx-notice-8][EDGE-dances-vfx-notice-16]
    public void Controller_ModTicked_HidesNotice_FollowsCueModsLive()
    {
        using (var r = Started(new Configuration { TourSeen = true, CueMods = [new CueModData { ModDirectory = "Base" }] }))
            Assert.False(r.Snap.ShowCueNotice);
        using (var r = Started(new Configuration { TourSeen = true, CueMods = [new CueModData { ModDirectory = "Gone" }] }))
            Assert.False(r.Snap.ShowCueNotice);   // not installed, still ticked
        using var live = Started();
        Assert.True(live.Snap.ShowCueNotice);
        live.Controller.Post(new Edit.SetCueMods(new[] { "Base" }));
        live.Update();
        Assert.False(live.Snap.ShowCueNotice);
        live.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        live.Update();
        Assert.True(live.Snap.ShowCueNotice);   // not retired: back while none is ticked
    }

    [Fact] // [EDGE-dances-vfx-notice-9]
    public void Controller_BrokenCueModsDropped_NoticeShows()
    {
        var c = new Configuration { TourSeen = true, CueMods = [null!, new CueModData { ModDirectory = " " }] };
        c.Clamp();
        using var r = Started(c);
        Assert.True(r.Snap.ShowCueNotice);
    }

    [Fact] // [AC-dances-vfx-notice-7][EDGE-dances-vfx-notice-7]
    public void MarkCueNoticeSeen_KeepsStatusMessage()
    {
        using var r = Started();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Edit.SaveQueueAs("Friday", false));
        r.Update();
        Assert.Equal("Saved 'Friday'.", r.Snap.EditMessage);
        r.Controller.Post(new Edit.MarkCueNoticeSeen());
        r.Update();
        Assert.Equal("Saved 'Friday'.", r.Snap.EditMessage);
        Assert.False(r.Snap.ShowCueNotice);
    }

    [Fact] // [EDGE-dances-vfx-notice-1]
    public void InitialSnapshot_HidesNotice()
    {
        Assert.False(ControllerSnapshot.Initial.ShowCueNotice);
        Assert.False(Vm().Vm.Visible(ControllerSnapshot.Initial));
    }

    [Fact] // [EDGE-dances-vfx-notice-2]
    public void MarkCueNoticeSeen_AlreadySeen_NoDirtyNoSave()
    {
        using var r = Started(new Configuration { TourSeen = true, CueNoticeSeen = true });
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        int saves = r.Saves;
        Assert.False(r.Snap.ShowCueNotice);
        r.Controller.Post(new Edit.MarkCueNoticeSeen());
        r.Wait(10);
        r.Controller.FlushConfig();
        Assert.Equal(saves, r.Saves);
    }

    [Fact] // [EDGE-dances-vfx-notice-3]
    public void MarkCueNoticeSeen_HeldSaves_DoesNotLiftHold()
    {
        using var r = new ControllerRig(new Configuration { TourSeen = true }) { HoldSaves = true };
        r.Start();
        Assert.True(r.Snap.ShowCueNotice);   // so the hide below is the in-memory flag's doing
        r.Controller.Post(new Edit.MarkCueNoticeSeen());
        r.Wait(10);
        r.Controller.FlushConfig();
        Assert.Equal(0, r.SaveAttempts);
        Assert.False(r.Snap.ShowCueNotice);
        r.Add("a (00:01:00)");
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(1, r.Saves);
        Assert.True(r.Config.CueNoticeSeen);
    }

    [Fact] // [EDGE-dances-vfx-notice-4]
    public void MarkCueNoticeSeen_SavedThrottled_FlushedOnUnload()
    {
        using (var r = Started())
        {
            r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
            r.Add("a (00:01:00)");
            r.Update();
            int saves = r.Saves;
            r.Wait(1);
            r.Controller.Post(new Edit.MarkCueNoticeSeen());
            r.Wait(1);
            Assert.Equal(saves, r.Saves);   // within the interval: waits
            r.Controller.FlushConfig();     // unload
            Assert.Equal(saves + 1, r.Saves);
            Assert.True(r.Config.CueNoticeSeen);
        }
        using (var r = Started())
        {
            r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
            int saves = r.Saves;
            r.Controller.Post(new Edit.MarkCueNoticeSeen());
            r.Wait(1);
            Assert.Equal(saves + 1, r.Saves);
            r.Controller.Post(new Edit.MarkCueNoticeSeen());
            r.Wait(30);
            Assert.Equal(saves + 1, r.Saves);
        }
    }

    // ------------------------------------------------------------------ view model

    [Fact] // [AC-dances-vfx-notice-2][EDGE-dances-vfx-notice-11]
    public void Vm_Close_HidesAtOnce_PostsOnce()
    {
        var (vm, posts, opens) = Vm();
        Assert.True(vm.Visible(Due));
        vm.Close();
        Assert.False(vm.Visible(Due));   // this frame, before the controller's next update
        Assert.Equal(1, Marks(posts));
        vm.Close();
        Assert.Equal(1, Marks(posts));
        Assert.Equal(0, opens());
    }

    [Fact] // [AC-dances-vfx-notice-3][EDGE-dances-vfx-notice-11]
    public void Vm_OpenSettings_OpensOnce_Hides_Posts()
    {
        var (vm, posts, opens) = Vm();
        vm.OpenSettings();
        Assert.Equal(1, opens());
        Assert.Equal(1, Marks(posts));
        Assert.False(vm.Visible(Due));
        vm.OpenSettings();   // a double-click: the toggle isn't called again, so Settings stays open
        Assert.Equal(1, opens());
        Assert.Equal(1, Marks(posts));
    }

    [Fact] // [AC-dances-vfx-notice-4][EDGE-dances-vfx-notice-10]
    public void SettingsVm_WindowOpened_PostsMarkCueNoticeSeen()
    {
        var posts = new List<EditCommand>();
        new SettingsViewModel(posts.Add).WindowOpened();
        Assert.Equal(1, Marks(posts));
        Assert.Single(posts);
    }

    // ------------------------------------------------------------------ source pins

    [Fact] // [AC-dances-vfx-notice-1][AC-dances-vfx-notice-7][EDGE-dances-vfx-notice-14]
    public void Draw_NoticeAfterTourFrameAndStatus_BeforeNowPlaying_NotInMini()
    {
        string draw = Method(Src("Gui", "MainWindow.cs"), "public override void Draw()");
        int mini = Needle.At(draw, "if (mini.IsMini) { DrawMini(s); return; }");
        int frame = Needle.At(draw, "tour.BeginFrame();", mini);
        int status = Needle.At(draw, "TextColored(ToneColor(tone), status)", frame);
        int call = Needle.At(draw, "if (notice.Visible(s)) DrawCueNotice();", status);
        int now = Needle.At(draw, "DrawNowPlaying(s);", call);
        int panes = Needle.At(draw, "BeginTable(\"##panes\"", now);
        Needle.At(draw, "if (tour.Active) DrawTour();", panes);
        Assert.DoesNotMatch(@"\breturn\s*;", draw[call..panes]);   // no early return (a comment may say "return")
    }

    [Fact] // [AC-dances-vfx-notice-1][AC-dances-vfx-notice-7]
    public void DrawCueNotice_SparkleTextButtonCloseWired_NoPopupNoFont()
    {
        string m = Method(Src("Gui", "MainWindow.cs"), "private void DrawCueNotice()");
        Assert.Contains("Shiny.SparkleIcon(p.Highlight);", m);
        Assert.Contains("Strings.Cue.Notice;", m);
        Assert.Contains("if (ImGui.Button(Strings.Cue.NoticeOpenSettingsButton)) notice.OpenSettings();", m);
        int id = Needle.At(m, "ImGui.PushID(\"cue-notice-close\");");
        int x = Needle.At(m, "if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) notice.Close();", id);
        Needle.At(m, "ImGui.PopID();", x);
        Assert.Contains("ImGui.SetTooltip(Strings.Cue.NoticeCloseTip);", m);
        foreach (var banned in new[] { "OpenPopup", "BeginPopup", "PushFont" }) Assert.DoesNotContain(banned, m);
    }

    [Fact] // [EDGE-dances-vfx-notice-18][EDGE-dances-vfx-notice-12]
    public void DrawCueNotice_ChildNoScrollbar_EndChildAndPopOnBothPaths()
    {
        string m = Method(Src("Gui", "MainWindow.cs"), "private void DrawCueNotice()");
        int push = Needle.At(m, "ImGui.PushStyleColor(ImGuiCol.ChildBg");
        int begin = Needle.At(m, "if (ImGui.BeginChild(\"##cuenotice\"", push);
        Assert.Contains("ImGuiWindowFlags.NoScrollbar", m[begin..m.IndexOf('\n', begin)]);
        int blockEnd = Needle.At(m, "\n        }\n", begin);   // the if block's closing brace, at the method's indentation
        int end = Needle.At(m, "\n        ImGui.EndChild();", begin);
        Assert.True(end >= blockEnd, "EndChild must run whatever BeginChild returns");
        Needle.At(m, "ImGui.PopStyleColor();", end);
        Assert.Single(Regex.Matches(m, @"EndChild\(\)"));
        Assert.Single(Regex.Matches(m, @"PopStyleColor\("));
    }

    [Fact] // [EDGE-dances-vfx-notice-17]
    public void DrawCueNotice_ButtonWidthFromThisFramesLabel_CloseSeededThenMeasured()
    {
        string src = Src("Gui", "MainWindow.cs");
        string m = Method(src, "private void DrawCueNotice()");
        // the Open settings width comes from this frame's translated label, before the wrap width uses it
        int width = Needle.At(m, "float noticeButtonWidth = ImGui.CalcTextSize(Strings.Cue.OpenSettings).X + style.FramePadding.X * 2;");
        int wrap = Needle.At(m, "float wrap = ", width);
        Assert.Contains("noticeButtonWidth", m[wrap..m.IndexOf('\n', wrap)]);
        Assert.Contains("noticeCloseWidth", m[wrap..m.IndexOf('\n', wrap)]);
        // the x is a fixed icon: seeded non-zero, then measured
        var seed = Regex.Match(src, @"private float noticeCloseWidth = (\d+(\.\d+)?)f?;");
        Assert.True(seed.Success);
        Assert.True(float.Parse(seed.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) > 0);
        int close = Needle.At(m, "notice.Close();", wrap);
        Needle.At(m, "noticeCloseWidth = ImGui.GetItemRectSize().X;", close);
    }

    [Fact] // [EDGE-dances-vfx-notice-12]
    public void DrawCueNotice_WrapsText_HeightFromWrappedText()
    {
        string m = Method(Src("Gui", "MainWindow.cs"), "private void DrawCueNotice()");
        Assert.Contains("ImGui.GetFontSize() * 6", m);   // the wrap width's floor
        Assert.Contains("ImGui.CalcTextSize(text, false, wrap).Y + style.FramePadding.Y * 2 + style.WindowPadding.Y * 2", m);
        int align = Needle.At(m, "ImGui.AlignTextToFramePadding();");   // the height above assumes it
        Needle.At(m, "Shiny.SparkleIcon(p.Highlight);", align);
        int push = Needle.At(m, "ImGui.PushTextWrapPos(");
        int text = Needle.At(m, "ImGui.TextColored(p.Highlight, text);", push);
        Needle.At(m, "ImGui.PopTextWrapPos();", text);
    }

    [Fact] // [EDGE-dances-vfx-notice-13]
    public void DrawCueNotice_ReadsStringsAtPointOfUse()
    {
        string src = Src("Gui", "MainWindow.cs");
        string m = Method(src, "private void DrawCueNotice()");
        Assert.Equal(Regex.Matches(src, @"Strings\.Cue\.Notice\b").Count, Regex.Matches(m, @"Strings\.Cue\.Notice\b").Count);
        Assert.Contains("ImGui.SetTooltip(Strings.Cue.NoticeCloseTip);", m);
    }

    [Fact] // [AC-dances-vfx-notice-8]
    public void DrawMini_NeverDrawsNotice_LatchSurvivesMini()
    {
        string src = Src("Gui", "MainWindow.cs");
        string mini = Method(src, "private void DrawMini(");
        Assert.DoesNotContain("notice.", mini);
        Assert.DoesNotContain("DrawCueNotice", mini);
        // nothing else touches the notice (a mini or maximize handler retiring it, say): every use is the Visible
        // check in Draw or inside DrawCueNotice, so a pending notice is still there when the full window is back
        int all = Regex.Matches(src, @"\bnotice\.").Count;
        int inStrip = Regex.Matches(Method(src, "private void DrawCueNotice()"), @"\bnotice\.").Count;
        Assert.Single(Regex.Matches(src, @"if \(notice\.Visible\(s\)\) DrawCueNotice\(\);"));
        Assert.Equal(all, inStrip + 1);
    }

    [Fact] // [AC-dances-vfx-notice-4][AC-waveform-6]
    public void SettingsWindow_OnOpen_RetiresNotice_AllRoutesOpenTheWindow()
    {
        Assert.Contains("public override void OnOpen() => vm.WindowOpened();", Src("Gui", "SettingsWindow.cs"));
        string plugin = Src("Plugin.cs");
        Assert.Contains("OpenConfigUi += settingsWindow.Toggle", plugin);
        Assert.Contains("case CommandKind.OpenSettings: settingsWindow.Open();", plugin);
        Assert.Contains("new MainWindow(() => controller.Snapshot, controller.Post, controller.Post, settingsWindow.Toggle, waveforms, preview)", plugin);
        foreach (var file in new[] { "MainWindow.cs", "CuePanel.cs" }) Assert.DoesNotContain("settingsWindow", Src("Gui", file));
    }

    [Fact] // [AC-cue-issues-21]
    public void OpenSettings_AlreadyOpen_RequestsModsTab_CogToggles()
    {
        var posts = new List<EditCommand>();
        var vm = new SettingsViewModel(posts.Add);
        vm.ShowModsTab();
        Assert.True(vm.TakeModsTabRequest());
        Assert.False(vm.TakeModsTabRequest());
        Assert.Empty(posts);

        string open = Method(Src("Gui", "SettingsWindow.cs"), "public void Open()");
        Assert.Contains("if (!IsOpen) { IsOpen = true; return; }", open);
        Assert.Contains("vm.ShowModsTab();", open);
        Assert.Contains("BringToFront();", open);
        string main = Src("Gui", "MainWindow.cs");
        Assert.Contains("(FontAwesomeIcon.Cog, Strings.Main.Settings)) openSettings();", main);
        foreach (var button in new[] { "new CuePanel(p, cue, ShowModSettings)", "new CueNoticeViewModel(postEdit, ShowModSettings)",
                                       "if (ImGui.Button(Strings.Main.OpenSettingsButton)) ShowModSettings();" }) Assert.Contains(button, main);
        string plugin = Src("Plugin.cs");
        Assert.Contains("mainWindow.ShowSettings = settingsWindow.Open;", plugin);
        Assert.Contains("new EffectBrowserWindow(effects, Textures, settingsWindow.Open)", plugin);
    }

    // ------------------------------------------------------------------ config

    [Theory] // [EDGE-dances-vfx-notice-5]
    [InlineData("\"yes\"", false)]
    [InlineData("1", false)]
    [InlineData("null", false)]
    [InlineData("{}", false)]
    [InlineData("{\"a\":1}", false)]
    [InlineData("[]", false)]
    [InlineData("[1,2]", false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void Config_Load_MalformedCueNoticeSeen_ReadsFalse_KeepsEverything_NoWarningNoCopy(string value, bool seen)
    {
        var c = new Configuration { SwitchDelaySeconds = 7f, TourSeen = true, CueMods = [new CueModData { ModDirectory = "Base" }] };
        c.CurrentQueue.Add(new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "a", Cue = [new CueItemData { ModDirectory = "Base", GroupName = "Dances", Options = ["x"] }] });
        var o = JObject.Parse(Json(c));
        o["CueNoticeSeen"] = JToken.Parse(value);
        int copies = 0;
        var back = Configuration.Load(() => Parse(o.ToString()), () => copies++, out var warning, out bool hold);
        Assert.Equal(seen, back.CueNoticeSeen);
        Assert.Equal(7f, back.SwitchDelaySeconds);
        Assert.True(back.TourSeen);
        Assert.Equal("Base", Assert.Single(back.CueMods).ModDirectory);
        Assert.Single(Assert.Single(back.CurrentQueue).Cue!);
        Assert.Null(warning);
        Assert.Equal(0, copies);
        Assert.False(hold);
        var written = JObject.Parse(Json(back))["CueNoticeSeen"]!;
        Assert.Equal(JTokenType.Boolean, written.Type);
        Assert.Equal(seen, written.Value<bool>());
    }

    [Fact] // [EDGE-dances-vfx-notice-6]
    public void CueNoticeSeen_MissingField_ReadsFalse_RoundTrips_FutureKept_LoadThrowsDefaults()
    {
        var o = JObject.Parse(Json(new Configuration()));
        o.Remove("CueNoticeSeen");
        Assert.False(Parse(o.ToString()).CueNoticeSeen);
        var back = RoundTrip(RoundTrip(new Configuration { CueNoticeSeen = true }));
        Assert.True(back.CueNoticeSeen);
        Assert.Single(Regex.Matches(Json(back), "\"CueNoticeSeen\""));
        var future = new Configuration { Version = 99, CueNoticeSeen = true };
        future.Migrate();
        Assert.True(future.CueNoticeSeen);
        var defaults = Configuration.Load(() => throw new JsonException("bad"), () => { }, out _, out _);
        Assert.False(defaults.CueNoticeSeen);
    }
}

/// <summary>The notice's text follows a language switch at once.</summary>
[Collection("Localization switch")]
public class CueNoticeLanguageTests
{
    [Fact] // [AC-dances-vfx-notice-9][EDGE-dances-vfx-notice-13]
    public void Notice_SwitchesWithLanguage()
    {
        try
        {
            PicklesLanguage.Use("de");
            Assert.Equal(LocalizationTests.Load("de")["Cue.Notice"].Message, Strings.Cue.Notice);
            Assert.Equal(LocalizationTests.Load("de")["Cue.NoticeCloseTip"].Message, Strings.Cue.NoticeCloseTip);
        }
        finally { PicklesLanguage.Use("en"); }
        Assert.Equal("New: the Dances & VFX panel under the library lists every dance you have installed. Pick one for each song.", Strings.Cue.Notice);
    }
}
