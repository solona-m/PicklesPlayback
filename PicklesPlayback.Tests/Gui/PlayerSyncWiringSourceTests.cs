using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Pins the token refresh's wiring (docs/design/player-sync-token-refresh.md): Dalamud's OnOpen needs a live game.</summary>
public class PlayerSyncWiringSourceTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine([PlayEmoteTests.SourceRoot(), .. parts])).Replace("\r\n", "\n");

    [Fact] // [AC-psync-token-refresh-1][EDGE-psync-token-refresh-20]
    public void MainWindow_OnOpen_RaisesOpened()
    {
        string src = Src("Gui", "MainWindow.cs");
        Assert.Contains("public event Action? Opened;", src);
        Assert.Contains("public override void OnOpen() => Opened?.Invoke();", src);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"Opened\?\.Invoke\(\)"));
    }

    [Fact] // [EDGE-psync-token-refresh-20]
    public void MiniFullSwitch_NeverTouchesIsOpen()
    {
        // OnOpen fires on closed → open only; the mini player keeps the window open, so a switch renews nothing.
        Assert.DoesNotContain("IsOpen", Src("Gui", "MiniMode.cs"));
    }

    [Fact] // [AC-psync-token-refresh-2][AC-psync-token-refresh-8][AC-psync-token-refresh-9][EDGE-psync-token-refresh-20][AC-psync-refresh-setting-2][AC-psync-refresh-setting-4][AC-psync-refresh-setting-6]
    public void Plugin_WiresRefreshOnce_UnhooksInUiStep()
    {
        string src = Src("Plugin.cs");
        Assert.Contains("Func<bool> songActive = () => PlayerSyncTokenRefresh.SongActive(controller.Snapshot.Playback);", src);
        Assert.Contains("new PlayerSyncTokenRefresh(songActive, new PlayerSyncTokenRenewer(DalamudPluginManager.Get, songActive).RenewAsync,\n" +
                        "                                                       log, enabled: () => controller.Snapshot.RenewPlayerSyncToken, runtime: runtime);", src);

        // [AC-psync-refresh-setting-2][AC-psync-refresh-setting-4][AC-psync-refresh-setting-6] one runtime read, shared by
        // the Settings window and the refresh, so the two can't disagree.
        const string read = "Version runtime = Environment.Version;";
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"Environment\.Version"));
        Assert.True(Needle.At(src, read) < Needle.At(src, "new SettingsWindow("));
        Assert.True(Needle.At(src, read) < Needle.At(src, "new PlayerSyncTokenRefresh("));

        const string subscribe = "mainWindow.Opened += playerSyncRefresh.OnWindowOpened;";
        Assert.Equal(src.IndexOf(subscribe, StringComparison.Ordinal), src.LastIndexOf(subscribe, StringComparison.Ordinal));
        Assert.True(Needle.At(src, subscribe) > Needle.At(src, "windows.AddWindow(mainWindow);"));

        // Unhooked and disposed in the UI step: the lambda that takes the draw hook away.
        int ui = Needle.At(src, "PluginInterface.UiBuilder.Draw -= windows.Draw;");
        int uiEnd = Needle.At(src, "},", ui);
        string step = src[ui..uiEnd];
        Assert.Contains("mainWindow.Opened -= playerSyncRefresh.OnWindowOpened;", step);
        Assert.Contains("playerSyncRefresh.Dispose();", step);

        // The constructor never opens the window, so loading the plugin renews nothing (ShowTour may open it).
        int ctor = Needle.At(src, "public Plugin()");
        int ctorEnd = Needle.At(src, "\n    }\n", ctor);
        Assert.DoesNotContain("mainWindow.IsOpen = true", src[ctor..ctorEnd]);

        Assert.Contains("new MainWindow(() => controller.Snapshot, controller.Post, controller.Post, settingsWindow.Toggle, waveforms, preview)", src);
    }
}
