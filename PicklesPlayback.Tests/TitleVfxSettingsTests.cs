using Newtonsoft.Json;
using PicklesPlayback.Gui;
using PicklesPlayback.Honorific;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using PicklesPlayback.TitleVfx;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>The scroller's setting, its Settings section, the engine's switch flag and the full title text.</summary>
public class TitleVfxSettingsTests
{
    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");

    [Fact] // [AC-title-scroller-1]
    public void Config_TitleVfxEnabled_DefaultOff_RoundTrips_BadValueIsOff()
    {
        Assert.False(new Configuration().TitleVfxEnabled);
        var c = new Configuration { TitleVfxEnabled = true };
        string json = JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud);
        Assert.Contains("\"TitleVfxEnabled\": true", json);
        Assert.True(JsonConvert.DeserializeObject<Configuration>(json, Dalamud)!.TitleVfxEnabled);
        foreach (var bad in new[] { "\"yes\"", "1", "null", "{}" })
            Assert.False(JsonConvert.DeserializeObject<Configuration>(json.Replace("\"TitleVfxEnabled\": true", "\"TitleVfxEnabled\": " + bad), Dalamud)!.TitleVfxEnabled);
    }

    [Fact] // [AC-title-scroller-1]
    public void SettingsVm_ToggleTitleVfx_PostsInverse()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        vm.ToggleTitleVfx(ControllerSnapshot.Initial);
        vm.ToggleTitleVfx(ControllerSnapshot.Initial with { TitleVfxEnabled = true });
        Assert.Equal(new EditCommand[] { new EditCommand.SetTitleVfx(true), new EditCommand.SetTitleVfx(false) }, posted);
    }

    [Theory] // [AC-title-scroller-6][EDGE-title-scroller-17][EDGE-title-scroller-19][EDGE-title-scroller-21][EDGE-title-scroller-31][EDGE-title-scroller-32]
    [InlineData(TitleVfxProblem.None, null)]
    [InlineData(TitleVfxProblem.PenumbraMissing, null)]
    [InlineData(TitleVfxProblem.NoFont, "NoFont")]
    [InlineData(TitleVfxProblem.FolderUnusable, "Folder")]
    [InlineData(TitleVfxProblem.PathTooLong, "PathTooLong")]
    [InlineData(TitleVfxProblem.WriteRefused, "Refused")]
    [InlineData(TitleVfxProblem.NotApplied, "NotApplied")]
    [InlineData(TitleVfxProblem.Conflict, "Conflict")]
    public void SettingsVm_TitleVfxHint_PerProblem_NoneWhenOff(TitleVfxProblem problem, string? key)
    {
        var s = ControllerSnapshot.Initial with { TitleVfxProblem = problem };
        Assert.Null(SettingsViewModel.TitleVfxHint(s));
        string? expected = key switch
        {
            "NoFont" => Strings.Settings.TitleVfxNoFont, "Folder" => Strings.Settings.TitleVfxFolder,
            "PathTooLong" => Strings.Settings.TitleVfxPathTooLong, "Refused" => Strings.Settings.TitleVfxRefused,
            "NotApplied" => Strings.Settings.TitleVfxNotApplied, "Conflict" => Strings.Settings.TitleVfxConflict, _ => null,
        };
        Assert.Equal(expected, SettingsViewModel.TitleVfxHint(s with { TitleVfxEnabled = true }));
    }

    [Fact] // [AC-title-scroller-1][AC-title-scroller-6]
    public void SettingsWindow_DrawsScrollerSection_AfterHonorific()
    {
        var src = Src(Path.Combine("Gui", "SettingsWindow.cs"));
        int honorific = src.IndexOf("DrawHonorific(s);", StringComparison.Ordinal);
        int scroller = src.IndexOf("DrawTitleVfx(s);", StringComparison.Ordinal);
        Assert.True(honorific >= 0 && scroller > honorific);
        Assert.Contains("Shiny.SectionHeading(p, Strings.Settings.HeadTitleVfx);", src);
        Assert.Contains("ImGui.Checkbox(Strings.Settings.TitleVfxCheck, ref on)) vm.ToggleTitleVfx(s);", src);
        Assert.Contains("SettingsViewModel.TitleVfxHint(s)", src);
        Assert.EndsWith("###titlevfx", Strings.Settings.TitleVfxCheck);
    }

    [Fact] // [AC-title-scroller-2]
    public void Engine_TakeSongSwitch_OncePerSuccessfulSwitch()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        Assert.False(r.Engine.TakeSongSwitch());
        r.Frame(new Cmd.Play());
        Assert.True(r.Engine.TakeSongSwitch());
        Assert.False(r.Engine.TakeSongSwitch());   // taken
        r.Frame();
        Assert.False(r.Engine.TakeSongSwitch());   // the redraw frame is not a switch
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Frame(new Cmd.Next());
        Assert.False(r.Engine.TakeSongSwitch());   // a failed switch
        r.Frame(new Cmd.Stop());
        r.Frame();
        Assert.False(r.Engine.TakeSongSwitch());   // silence
    }

    [Theory] // [EDGE-title-scroller-4][EDGE-title-scroller-36]
    [InlineData("Song - Artist", "Song - Artist")]
    [InlineData("A Very Long Song Title That Honorific Would Cut - Some Artist", "A Very Long Song Title That Honorific Would Cut - Some Artist")]
    [InlineData("  ", null)]
    [InlineData("‮evil‬ - x", "evil - x")]
    [InlineData("夜に駆ける - YOASOBI", "夜に駆ける - YOASOBI")]
    public void SongTitleText_Full_NoCut_CleanedOrNull(string baseName, string? expected) =>
        Assert.Equal(expected, SongTitleText.Full(baseName));
}
