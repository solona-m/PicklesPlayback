using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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
}

/// <summary>
/// The in-game QA harness, wired to Dalamud (docs/qa-harness.md). Exists only in builds made with <c>-p:QaHarness=true</c>.
/// Its watchdog cleans up after an agent that went away: stops its song, puts the game's settings back, then swaps the
/// original plugin build back in, so the user isn't left on a build that saves nothing.
/// </summary>
internal sealed class QaHarness : IDisposable
{
    private static readonly TimeSpan WatchEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(10);

    private readonly IFramework framework;
    private readonly IChatGui chat;
    private readonly ILogSink log;
    private readonly QaGameState game;
    private readonly QaCommands commands;
    private readonly QaServer server;
    private readonly LeaseStore leases;
    private readonly QaInstall install;
    private readonly string pluginFolder;
    private readonly CancellationTokenSource stop = new();
    private volatile bool disposed;

    public static string Directory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cue-qa");

    public QaHarness(IDalamudPluginInterface plugin, IFramework framework, IGameConfig config, IObjectTable objects, IClientState client, IChatGui chat,
                     QaLogTee log, PlaybackController controller, MainWindow window, SongPreview preview, GameSongEmitter emitters, IClock clock, int build)
    {
        this.framework = framework;
        this.chat = chat;
        this.log = log;
        var services = plugin.Create<QaServices>() ?? throw new InvalidOperationException("no game services");
        var probe = new QaGameProbe(emitters, config, objects, client, services.Gui);
        leases = new LeaseStore(Directory, () => DateTimeOffset.Now);
        game = new QaGameState(Directory, probe);
        install = new QaInstall(Directory);
        pluginFolder = plugin.AssemblyLocation.Directory!.FullName;
        var assembly = typeof(QaHarness).Assembly;
        var host = new QaHost
        {
            Module = assembly.ManifestModule.ModuleVersionId.ToString(), Instance = Guid.NewGuid().ToString(), Build = build,
            Version = assembly.GetName().Version?.ToString() ?? "?", Leases = leases, Game = game, Values = probe, Log = log,
            Snapshot = () => controller.Snapshot, PostEdit = controller.Post, PostPlayback = controller.Post,
            WindowOpen = () => window.IsOpen, SetWindow = open => window.IsOpen = open, Preview = () => preview.View.State,
            Sound = probe.Sound, OnFramework = OnFramework, Clock = () => clock.Now,
        };
        commands = new QaCommands(host);
        framework.Update += Tick;
        server = new QaServer(QaProtocol.PipeName(Environment.ProcessId), commands.HandleAsync, log);
        _ = Task.Run(WatchAsync);
        chat.Print("[Cue-cumber] QA build loaded: changes you make in Cue-cumber are not saved until the normal build is back.");
        log.Info("[Pickles] QA harness ready.");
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

    private async Task WatchAsync()
    {
        DateTime nextWarning = DateTime.MinValue;
        while (!disposed)
        {
            try
            {
                await Task.Delay(WatchEvery, stop.Token).ConfigureAwait(false);
                if (leases.Live() != null) continue;
                if (await commands.RestoreAbandonedAsync(stop.Token).ConfigureAwait(false)) log.Info("[Pickles] QA harness: the lease ended; the game's settings are back.");
                if (commands.SongActive || install.Deployed() is not { } d || !SameFolder(d.Folder)) continue;
                if (nextWarning > DateTime.UtcNow) continue;
                nextWarning = DateTime.UtcNow + WarnEvery;
                if (leases.Live() != null) continue;   // someone acquired meanwhile
                var outcome = install.Restore();       // its last write makes Dalamud load the original build
                log.Info("[Pickles] QA harness: the lease ended; original build: " + outcome + ".");
                if (outcome is RestoreOutcome.NoBackup) await WarnAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.Warning("[Pickles] QA harness: couldn't clean up after a session (" + LogText.Describe(e) + ").");
                try { await WarnAsync().ConfigureAwait(false); }
                catch (Exception) { /* unloading, or the game is busy: said again next time */ }
            }
        }
    }

    private Task WarnAsync() => OnFramework(() => chat.Print("[Cue-cumber] Still on a QA build: changes in Cue-cumber are not saved. Ask an agent to release the harness."), 0);

    private bool SameFolder(string folder) => string.Equals(Path.GetFullPath(folder), Path.GetFullPath(pluginFolder), StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        disposed = true;
        stop.Cancel();
        server.Dispose();
        framework.Update -= Tick;
        // Dalamud unloads on the framework thread. Anywhere else the file stays, and the next load puts the settings back.
        if (framework.IsInFrameworkUpdateThread) game.Restore();
    }
}
