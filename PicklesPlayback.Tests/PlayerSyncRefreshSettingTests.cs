using System.Text.Json;
using Newtonsoft.Json;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.PlayerSync;
using PicklesPlayback.Tests.Support;
using Xunit;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>The Player Sync token refresh's setting (docs/design/player-sync-token-refresh.md): config, controller,
/// Settings view model and window source, and its strings.</summary>
public class PlayerSyncRefreshSettingTests
{
    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    private const string Field = "\"RenewPlayerSyncToken\": false";

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");

    private static string OffJson() =>
        JsonConvert.SerializeObject(new Configuration { RenewPlayerSyncToken = false }, Formatting.Indented, Dalamud);

    [Fact] // [AC-psync-refresh-setting-1][EDGE-psync-refresh-setting-1]
    public void Config_RenewPlayerSyncToken_DefaultOn_MissingFieldReadsOn()
    {
        Assert.True(new Configuration().RenewPlayerSyncToken);
        string json = OffJson();
        Assert.Contains(Field, json);
        string old = string.Join("\n", json.Split('\n').Where(l => !l.Contains("\"RenewPlayerSyncToken\"")));
        Assert.DoesNotContain("RenewPlayerSyncToken", old);
        var back = JsonConvert.DeserializeObject<Configuration>(old, Dalamud)!;
        Assert.True(back.RenewPlayerSyncToken);
        Assert.Null(back.Migrate());
        Assert.Equal(1, back.Version);
    }

    [Fact] // [AC-psync-refresh-setting-1][EDGE-psync-refresh-setting-3]
    public void Config_RenewPlayerSyncToken_FalseRoundTripsTwice_FutureVersionKept()
    {
        var once = JsonConvert.DeserializeObject<Configuration>(OffJson(), Dalamud)!;
        string again = JsonConvert.SerializeObject(once, Formatting.Indented, Dalamud);
        Assert.Contains(Field, again);
        Assert.False(JsonConvert.DeserializeObject<Configuration>(again, Dalamud)!.RenewPlayerSyncToken);

        var future = new Configuration { RenewPlayerSyncToken = false, Version = 99 };
        future.Migrate();
        Assert.False(future.RenewPlayerSyncToken);
    }

    [Theory] // [EDGE-psync-refresh-setting-2]
    [InlineData("\"no\"")]
    [InlineData("0")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Config_RenewPlayerSyncToken_BadValueReadsOn_FileStillLoads(string bad)
    {
        var c = new Configuration { RenewPlayerSyncToken = false };
        c.SavedQueues.Add(new SavedQueue { Name = "Friday set" });
        string json = JsonConvert.SerializeObject(c, Formatting.Indented, Dalamud).Replace(Field, "\"RenewPlayerSyncToken\": " + bad);
        Assert.DoesNotContain(Field, json);
        int copies = 0;
        var back = Configuration.Load(() => JsonConvert.DeserializeObject<Configuration>(json, Dalamud), () => copies++, out var warning, out _);
        Assert.True(back.RenewPlayerSyncToken);
        Assert.Equal("Friday set", Assert.Single(back.SavedQueues).Name);
        Assert.Null(warning);
        Assert.Equal(0, copies);
    }

    [Fact] // [AC-psync-refresh-setting-1][EDGE-psync-refresh-setting-5]
    public void SettingsVm_ToggleRenewPlayerSyncToken_PostsInverse()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        vm.ToggleRenewPlayerSyncToken(ControllerSnapshot.Initial with { RenewPlayerSyncToken = true });
        vm.ToggleRenewPlayerSyncToken(ControllerSnapshot.Initial with { RenewPlayerSyncToken = false });
        vm.ToggleRenewPlayerSyncToken(ControllerSnapshot.Initial);   // not published yet: shown unticked, so a click turns it on
        Assert.Equal(new EditCommand[]
        {
            new Edit.SetRenewPlayerSyncToken(false), new Edit.SetRenewPlayerSyncToken(true), new Edit.SetRenewPlayerSyncToken(true),
        }, posted);
    }

    [Fact] // [AC-psync-refresh-setting-1][AC-psync-refresh-setting-3][EDGE-psync-refresh-setting-4][EDGE-psync-refresh-setting-5]
    public void Controller_SetRenewPlayerSyncToken_UpdatesConfigSnapshotAndSaves()
    {
        using var r = new ControllerRig();
        r.Build();
        Assert.Null(r.Controller.Snapshot.RenewPlayerSyncToken);   // before the first update: not known yet
        r.Update(2);
        Assert.True(r.Snap.RenewPlayerSyncToken);

        int saves = r.Saves;
        r.Controller.Post(new Edit.SetRenewPlayerSyncToken(false));
        r.Update();
        Assert.False(r.Config.RenewPlayerSyncToken);
        Assert.False(r.Snap.RenewPlayerSyncToken);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        Assert.True(r.Saves > saves);

        int attempts = r.SaveAttempts;
        r.Controller.Post(new Edit.SetRenewPlayerSyncToken(false));   // the value it has: nothing to save
        r.Update();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        Assert.Equal(attempts, r.SaveAttempts);

        r.Controller.Post(new Edit.SetRenewPlayerSyncToken(true));
        r.Update();
        Assert.True(r.Snap.RenewPlayerSyncToken);
    }

    [Theory] // [AC-psync-refresh-setting-5][EDGE-psync-refresh-setting-15][EDGE-psync-refresh-setting-16]
    [InlineData("9.0")]
    [InlineData("10.0.3")]
    [InlineData("10.99")]
    [InlineData("11.0.0")]
    [InlineData("11.2.5")]
    [InlineData("12.0")]
    public void SettingsVm_RenewPlayerSyncTicked_And_Hint(string version)
    {
        var v = Version.Parse(version);
        bool available = v.Major < 11;
        var on = ControllerSnapshot.Initial with { RenewPlayerSyncToken = true };
        Assert.Equal(available, SettingsViewModel.RenewPlayerSyncTicked(on, PlayerSyncTokenRefresh.RuntimeSupported(v)));
        Assert.False(SettingsViewModel.RenewPlayerSyncTicked(on with { RenewPlayerSyncToken = false }, true));
        Assert.False(SettingsViewModel.RenewPlayerSyncTicked(ControllerSnapshot.Initial, true));

        string? hint = SettingsViewModel.RenewPlayerSyncHint(v);
        if (available) Assert.Null(hint);
        else
        {
            Assert.Equal(string.Format(Strings.Settings.RenewPlayerSyncUnavailableFmt, v), hint);
            Assert.Contains(v.ToString(), hint);
        }
    }

    [Fact] // [AC-psync-refresh-setting-1][AC-psync-refresh-setting-5][EDGE-psync-refresh-setting-15][AC-settings-tabs-7]
    public void SettingsWindow_DrawsPlayerSyncSection()
    {
        var src = Src(Path.Combine("Gui", "SettingsWindow.cs"));
        // [AC-settings-tabs-2] On the Advanced tab, after the song swap.
        string tab = src[Needle.At(src, "private void DrawAdvancedTab(")..];
        tab = tab[..tab.IndexOf("\n    }\n", StringComparison.Ordinal)];
        int swap = Needle.At(tab, "DrawSongSwap(s);");
        int call = Needle.At(tab, "DrawPlayerSync(s);");
        Assert.True(call > swap);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"DrawPlayerSync\(s\);"));
        Assert.True(Needle.At(src, "private void DrawPlayerSync(") < Needle.At(src, "public override void Draw()"));

        string body = src[Needle.At(src, "private void DrawPlayerSync(")..];
        body = body[..body.IndexOf("\n    }\n", StringComparison.Ordinal)];
        Assert.Contains("Shiny.SectionHeading(p, Strings.Settings.HeadPlayerSync);", body);
        Assert.Contains("bool on = SettingsViewModel.RenewPlayerSyncTicked(s, playerSyncAvailable);\n" +
                        "        using (ImRaii.Disabled(!playerSyncAvailable))\n" +
                        "            if (ImGui.Checkbox(Strings.Settings.RenewPlayerSyncCheck, ref on)) vm.ToggleRenewPlayerSyncToken(s);\n" +
                        "        Shiny.HelpMarker(p, Strings.Settings.RenewPlayerSyncHelp);", body);   // [EDGE-settings-tabs-2] outside the disabled scope
        Assert.Contains("SettingsViewModel.RenewPlayerSyncHint(runtime) is { } hint) Wrapped(p.Warn, hint);", body);

        const string assign = "playerSyncAvailable = PlayerSyncTokenRefresh.RuntimeSupported(runtime);";
        Assert.Equal(src.IndexOf(assign, StringComparison.Ordinal), src.LastIndexOf(assign, StringComparison.Ordinal));
        int at = Needle.At(src, assign);
        Assert.True(at > Needle.At(src, "public SettingsWindow(") && at < Needle.At(src, "public override void PreDraw()"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, "ToggleRenewPlayerSyncToken"));
    }

    [Fact] // [AC-psync-refresh-setting-7][EDGE-psync-refresh-setting-17]
    public void Strings_EnglishPins_AndEveryLocaleHasTheKeys()
    {
        Assert.Equal("PlayerSync reconnects", Strings.Settings.HeadPlayerSync);
        Assert.Equal("Renew PlayerSync's token when I open this window", Strings.Settings.RenewPlayerSync);
        Assert.EndsWith("###renewplayersync", Strings.Settings.RenewPlayerSyncCheck);
        Assert.Equal("PlayerSync reconnects about every 6 hours, and people synced to you lose your song then. With this on, " +
                     "opening Cue-cumber's window while no song plays renews its token early (under 2 h 15 min left), so the reconnect " +
                     "comes first. Open it at least a minute before your set. Cue-cumber reaches into PlayerSync for this; untick it if " +
                     "you'd rather not.", Strings.Settings.RenewPlayerSyncHelp);   // [AC-settings-tabs-5]
        Assert.Equal(new TimeSpan(2, 15, 0), PlayerSyncTokenRenewer.MinTimeLeft);   // the help text says it: keep them together
        Assert.Equal("Not available on .NET {0}: it reaches into Dalamud and PlayerSync, and has only been checked on .NET 10.",
                     Strings.Settings.RenewPlayerSyncUnavailableFmt);

        string[] keys = ["Settings.HeadPlayerSync", "Settings.RenewPlayerSync", "Settings.RenewPlayerSyncHelp", "Settings.RenewPlayerSyncUnavailable.Fmt"];
        var files = Directory.GetFiles(Path.Combine(PlayEmoteTests.SourceRoot(), "Localization"), "*.json");
        Assert.Equal(8, files.Length);
        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            string Msg(string k) => doc.RootElement.GetProperty(k).GetProperty("message").GetString()!;
            foreach (var k in keys) Assert.False(string.IsNullOrWhiteSpace(Msg(k)), $"{Path.GetFileName(file)} {k}");
            string help = Msg("Settings.RenewPlayerSyncHelp");
            Assert.Contains("PlayerSync", help);
            Assert.Contains("Cue-cumber", help);
            Assert.Matches(@"(?<!\d)2\D{1,8}15(?!\d)", help);   // the 2 h 15 min threshold; the units are translated
            if (!file.EndsWith("en.json", StringComparison.Ordinal)) Assert.DoesNotContain("hours", help);
            string unavailable = Msg("Settings.RenewPlayerSyncUnavailable.Fmt");
            Assert.Contains("{0}", unavailable);
            Assert.Contains(".NET", unavailable);
            Assert.Contains("11.0.0", string.Format(unavailable, new Version(11, 0, 0)));
        }
    }
}
