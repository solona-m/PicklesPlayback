using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PicklesPlayback.Gui;
using PicklesPlayback.Interop;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;

namespace PicklesPlayback.Qa;

internal sealed class QaServices
{
    [PluginService] public IGameGui Gui { get; private set; } = null!;
    [PluginService] public ITextureProvider Textures { get; private set; } = null!;
    [PluginService] public ITextureReadbackProvider Readback { get; private set; } = null!;
}

/// <summary>
/// The in-game QA harness, wired to Dalamud (docs/qa-harness.md). Exists only in builds made with <c>-p:QaHarness=true</c>.
/// Its watchdog cleans up after an agent that went away: stops its song, puts the game's settings back, then swaps the
/// original plugin build back in, so the user isn't left on a build that saves nothing.
/// </summary>
internal sealed class QaHarness : IDisposable
{
    private static readonly TimeSpan WatchEvery = TimeSpan.FromSeconds(5);

    private readonly IFramework framework;
    private readonly ILogSink log;
    private readonly QaGameState game;
    private readonly QaCommands commands;
    private readonly QaServer server;
    private readonly QaScreenshot screenshots;
    private readonly IUiBuilder ui;
    private readonly CancellationTokenSource stop = new();
    private volatile bool disposed;

    public static string Directory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cue-qa");

    public QaHarness(IDalamudPluginInterface plugin, IFramework framework, IGameConfig config, IObjectTable objects, IClientState client, IChatGui chat,
                     QaLogTee log, PlaybackController controller, WindowSystem windows, MainWindow window, SongPreview preview, GameSongEmitter emitters, IClock clock, int build)
    {
        this.framework = framework;
        this.log = log;
        ui = plugin.UiBuilder;
        var services = plugin.Create<QaServices>() ?? throw new InvalidOperationException("no game services");
        var probe = new QaGameProbe(emitters, config, objects, client, services.Gui);
        var leases = new LeaseStore(Directory, () => DateTimeOffset.Now);
        game = new QaGameState(Directory, probe);
        screenshots = new QaScreenshot(new QaWindowSurface(windows, services.Textures, services.Readback), Directory, () => clock.Now, () => DateTime.Now,
                                       () => commands!.UserPlaying, log);
        var assembly = typeof(QaHarness).Assembly;
        var host = new QaHost
        {
            Module = assembly.ManifestModule.ModuleVersionId.ToString(), Instance = Guid.NewGuid().ToString(), Build = build,
            Version = assembly.GetName().Version?.ToString() ?? "?", Leases = leases, Game = game, Values = probe, Log = log,
            Snapshot = () => controller.Snapshot, PostEdit = controller.Post, PostPlayback = controller.Post,
            WindowOpen = () => window.IsOpen, SetWindow = open => window.IsOpen = open, Preview = () => preview.View.State,
            Sound = probe.Sound, OnFramework = OnFramework, Clock = () => clock.Now, Screenshot = screenshots.CaptureAsync,
        };
        commands = new QaCommands(host);
        framework.Update += Tick;
        var started = Task.Run(StartAsync);
        server = new QaServer(QaProtocol.PipeName(Environment.ProcessId), async (r, token) =>
        {
            await started.WaitAsync(token).ConfigureAwait(false);
            return await commands.HandleAsync(r, token).ConfigureAwait(false);
        }, log);
        var watchdog = new QaWatchdog(leases, new QaInstall(Directory), plugin.AssemblyLocation.Directory!.FullName, commands.RestoreAbandonedAsync,
                                      () => game.Pending, () => commands.SongActive, () => commands.LeftOn, text => OnFramework(() => chat.Print(text), 0), log, () => DateTimeOffset.Now);
        _ = Task.Run(() => WatchAsync(watchdog));
        chat.Print("[Cue-cumber] QA build loaded: changes you make in Cue-cumber are not saved until the normal build is back.");
        log.Info("[Pickles] QA harness ready.");
        // Around Cue-cumber's own drawing, so a screenshot can tell its tab bars from other plugins'. Last: if anything
        // above fails, nobody would unsubscribe these.
        ui.Draw -= windows.Draw;
        ui.Draw += screenshots.BeforeDraw;
        ui.Draw += windows.Draw;
        ui.Draw += screenshots.AfterDraw;
    }

    private void Tick(IFramework _) => commands.Tick();

    private async Task OnFramework(Action action, int ticks)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(5) + TimeSpan.FromSeconds(ticks / 10.0));
        try
        {
            await framework.RunOnTick(() =>
            {
                if (disposed) throw new OperationCanceledException();
                action();
            }, delayTicks: ticks, cancellationToken: limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new QaException(QaError.Timeout, "the game didn't get to it in time"); }
    }

    private async Task WatchAsync(QaWatchdog watchdog)
    {
        while (!disposed)
        {
            try
            {
                await Task.Delay(WatchEvery, stop.Token).ConfigureAwait(false);
                await watchdog.StepAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log.Debug("[Pickles] QA harness: cleanup check failed (" + LogText.Describe(e) + ")."); }
        }
    }

    // What an earlier load left changed goes back first; no command runs before that.
    private async Task StartAsync()
    {
        try { await commands.RestoreLeftoversAsync(stop.Token).ConfigureAwait(false); }
        catch (Exception e) when (!stop.IsCancellationRequested) { log.Debug("[Pickles] QA harness: leftovers not put back yet (" + LogText.Describe(e) + ")."); }
    }

    public void Dispose()
    {
        disposed = true;
        stop.Cancel();
        server.Dispose();
        framework.Update -= Tick;
        ui.Draw -= screenshots.BeforeDraw;
        ui.Draw -= screenshots.AfterDraw;
        screenshots.Stop(framework.IsInFrameworkUpdateThread);
        // Dalamud unloads on the framework thread. Anywhere else the file stays, and the next load puts the settings back.
        if (framework.IsInFrameworkUpdateThread) game.Restore();
    }
}
