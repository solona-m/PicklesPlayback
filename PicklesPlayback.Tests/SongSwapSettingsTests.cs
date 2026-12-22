using System.Text.Json;
using Newtonsoft.Json;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>The song swap's setting, its Settings section and credit, and the game side's wiring (source tests: the
/// hooks can't run in-process).</summary>
public class SongSwapSettingsTests
{
    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");

    [Fact] // [AC-song-swap-7]
    public void Config_ExperimentalSongSwap_DefaultOff_RoundTrips_BadValueIsOff()
    {
        Assert.False(new Configuration().ExperimentalSongSwap);
        string json = JsonConvert.SerializeObject(new Configuration { ExperimentalSongSwap = true }, Formatting.Indented, Dalamud);
        Assert.Contains("\"ExperimentalSongSwap\": true", json);
        Assert.True(JsonConvert.DeserializeObject<Configuration>(json, Dalamud)!.ExperimentalSongSwap);
        foreach (var bad in new[] { "\"yes\"", "1", "null", "{}" })
            Assert.False(JsonConvert.DeserializeObject<Configuration>(json.Replace("\"ExperimentalSongSwap\": true", "\"ExperimentalSongSwap\": " + bad), Dalamud)!.ExperimentalSongSwap);
    }

    [Fact] // [AC-song-swap-10]
    public void SettingsVm_ToggleSongSwap_PostsInverse()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        vm.ToggleSongSwap(ControllerSnapshot.Initial);
        vm.ToggleSongSwap(ControllerSnapshot.Initial with { SongSwapEnabled = true });
        Assert.Equal(new EditCommand[] { new Edit.SetSongSwap(true), new Edit.SetSongSwap(false) }, posted);
    }

    [Fact] // [AC-song-swap-10][AC-song-swap-5][EDGE-song-swap-14]
    public void SongSwapHint()
    {
        var off = ControllerSnapshot.Initial with { SongSwapStatus = SongEmitterStatus.Unavailable, TitleVfxEnabled = true };
        Assert.Null(SettingsViewModel.SongSwapHint(off));
        var on = ControllerSnapshot.Initial with { SongSwapEnabled = true, SongSwapStatus = SongEmitterStatus.Ready };
        Assert.Null(SettingsViewModel.SongSwapHint(on));
        Assert.Equal(Strings.Settings.SongSwapUnavailable, SettingsViewModel.SongSwapHint(on with { SongSwapStatus = SongEmitterStatus.Unavailable }));
        Assert.Equal(Strings.Settings.SongSwapScroller, SettingsViewModel.SongSwapHint(on with { TitleVfxEnabled = true }));
    }

    [Fact] // [AC-song-swap-10]
    public void SettingsWindow_DrawsExperimentalSection()
    {
        var src = Src(Path.Combine("Gui", "SettingsWindow.cs"));
        // [AC-settings-tabs-2] First on the Advanced tab.
        string tab = src[src.IndexOf("private void DrawAdvancedTab(", StringComparison.Ordinal)..];
        tab = tab[..tab.IndexOf("\n    }\n", StringComparison.Ordinal)];
        int swap = tab.IndexOf("DrawSongSwap(s);", StringComparison.Ordinal);
        Assert.True(swap >= 0 && swap < tab.IndexOf("DrawPlayerSync(s);", StringComparison.Ordinal));
        Assert.Contains("Shiny.SectionHeading(p, Strings.Settings.HeadExperimental);", src);
        Assert.Contains("ImGui.Checkbox(Strings.Settings.SongSwapCheck, ref on)) vm.ToggleSongSwap(s);", src);
        Assert.EndsWith("###songswap", Strings.Settings.SongSwapCheck);
        Assert.Contains("vm.ToggleSongSwap(s);\n        Shiny.HelpMarker(p, Strings.Settings.SongSwapHelp);", src);   // [AC-settings-tabs-4]
        Assert.Contains("SettingsViewModel.SongSwapHint(s)", src);
    }

    [Fact] // [AC-song-swap-10]
    public void Help_CreditsOrigin()
    {
        Assert.Contains("Suterusu", Strings.Settings.SongSwapHelp);
        Assert.Contains("Ottermandias", Strings.Settings.SongSwapHelp);
        string readme = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "README.md"));
        Assert.Contains("Suterusu", readme);
        foreach (var file in Directory.GetFiles(Path.Combine(PlayEmoteTests.SourceRoot(), "Localization"), "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            string help = doc.RootElement.GetProperty("Settings.SongSwapHelp").GetProperty("message").GetString()!;
            Assert.Contains("Suterusu", help);
            Assert.Contains("PlayerSync", help);
            Assert.Contains("Ottermandias", help);
        }
    }

    [Fact] // [AC-song-swap-7]
    public void Controller_UpdatesEmitterEachFrame_WithSetting()
    {
        var e = new FakeSongEmitter();
        using var r = new ControllerRig { SongEmitter = e };
        r.Start();
        Assert.NotEmpty(e.Updates);
        Assert.All(e.Updates, u => Assert.False(u));
        int n = e.Updates.Count;
        r.Controller.Post(new Edit.SetSongSwap(true));
        r.Update(2);
        Assert.Equal(n + 2, e.Updates.Count);
        Assert.True(e.Updates[^1]);
        Assert.True(r.Config.ExperimentalSongSwap);
        Assert.True(r.Controller.Snapshot.SongSwapEnabled);
        Assert.Equal(SongEmitterStatus.Ready, r.Controller.Snapshot.SongSwapStatus);
    }

    [Fact] // [AC-song-swap-7][EDGE-song-swap-39]
    public void GameSongEmitter_CtorMakesNoHook_ScanOncePerEnable()
    {
        var src = Src(Path.Combine("Interop", "GameSongEmitter.cs"));
        string ctor = Between(src, "public GameSongEmitter(", "public SongEmitterStatus Status");
        Assert.DoesNotContain("HookFromSignature", ctor);
        string update = Between(src, "public void Update(bool enabled)", "public string? CoveredPath");
        Assert.Contains("if (Status == SongEmitterStatus.Ready || scanTried)", update);
        Assert.Contains("scanTried = true;", update);
        Assert.Contains("scanTried = false;   // a new try after the setting goes off and on again", update);
        Assert.True(update.IndexOf("if (!enabled)", StringComparison.Ordinal) < update.IndexOf("HookFromSignature", StringComparison.Ordinal));
        Assert.Contains("Disable();", update);
    }

    [Fact] // [AC-song-swap-9]
    public void GameSongEmitter_DetoursCallOriginalOutsideTry()
    {
        var src = Src(Path.Combine("Interop", "GameSongEmitter.cs"));
        foreach (var (detour, original) in new[] { ("OnPlayCue", "playCue!.OriginalDisposeSafe("), ("OnDestroyEmitter", "destroy!.OriginalDisposeSafe(") })
        {
            string body = Between(src, $"private nint {detour}(", "\n    }\n");
            int caught = body.IndexOf("fault = true;", StringComparison.Ordinal);
            int call = body.IndexOf(original, StringComparison.Ordinal);
            Assert.True(caught > 0 && call > caught, detour);   // after the try/catch, never inside it
        }
        string capture = Between(src, "private void Capture(nint address)", "private nint OnDestroyEmitter(");
        Assert.True(capture.IndexOf("SongEmitterRules.IsBpmScd(path)", StringComparison.Ordinal)
                    < capture.IndexOf("delegate* unmanaged", StringComparison.Ordinal));   // the filter before the vfunc call
        // The signatures pin the offsets the code writes (D3): a moved field fails the scan instead.
        Assert.Contains("F3 0F 10 89 54 02 00 00", src);      // PlayTime 0x254
        Assert.Contains("48 8B 81 F8 01 00 00", src);         // Instance 0x1F8
        Assert.Contains("0F B7 90 A8 04 00 00", src);         // flags 0x4A8
        Assert.Contains("48 8B 98 70 02 00 00", src);         // listener 0x270
        Assert.Contains("48 8B 86 38 02 00 00", src);         // definition 0x238
        Assert.Contains("4C 8B 68 38", src);                  // definition path +0x38
        Assert.Contains("48 8B BB 00 03 00 00", src);         // clip 0x300 (destructor)
    }

    [Fact] // [EDGE-song-swap-38][EDGE-song-swap-42][EDGE-song-swap-43]
    public void GameSongEmitter_UpdateClearsOnTerritoryLogout_PrunesOnAddress_KeepsPreviousDrawObject()
    {
        var src = Src(Path.Combine("Interop", "GameSongEmitter.cs"));
        string refresh = Between(src, "private void RefreshPlayer()", "private void LogCount()");
        Assert.Contains("if (loggedIn != lastLoggedIn || territory != lastTerritory) registry.Clear();", refresh);
        Assert.Contains("if (address != player) registry.Prune(address);", refresh);
        Assert.Contains("if (draw != playerDrawObject) drawWindow.Changed(playerDrawObject, now);", refresh);
        Assert.DoesNotContain("registry.Clear()", refresh.Replace("if (loggedIn != lastLoggedIn || territory != lastTerritory) registry.Clear();", ""));
        Assert.Contains("previousDrawObject = drawWindow.Previous(now);", refresh);
    }

    [Fact] // [AC-song-swap-9][EDGE-song-swap-23]
    public void Plugin_SongSwapStepRightAfterUpdates()
    {
        var src = Src("Plugin.cs");
        string run = Between(src, "ShutdownSequence.Run(", "controller.FlushConfig,");
        int updates = run.IndexOf("Framework.Update -= OnUpdate", StringComparison.Ordinal);
        int swap = run.IndexOf("songEmitter.Dispose,", StringComparison.Ordinal);
        int honorific = run.IndexOf("ClearHonorificTitle", StringComparison.Ordinal);
        Assert.True(updates >= 0 && swap > updates && honorific > swap);
        Assert.Contains("songEmitter: songEmitter", src);
        Assert.Contains("new GameSongEmitter(GameInterop, ClientState, ObjectTable, log, clock)", src);
    }

    private static string Between(string s, string from, string to)
    {
        int a = s.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, from);
        int b = s.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b > a, to);
        return s[a..b];
    }
}
