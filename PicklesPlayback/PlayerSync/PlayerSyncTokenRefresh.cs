using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.PlayerSync;

/// <summary>
/// When Cue-cumber's window opens and no song is playing, makes Player Sync renew its token off the framework thread
/// (docs/design/player-sync-token-refresh.md), so the reconnect a renewal causes comes before a set, not in it. Only
/// when the token has less than 2 h 15 min left (the renewer checks). One run at a time, a 60 s limit. Prototype:
/// UNVERIFIED in game.
/// Two gates come first: on a runtime newer than the one checked (.NET 11 or later) nothing runs at all, and with the
/// Settings checkbox off (or Settings not published yet) nothing reaches Player Sync.
/// Skips log at Debug; a failure warns once per step per session. Nothing is logged once Dispose has returned.
/// </summary>
internal sealed class PlayerSyncTokenRefresh : IDisposable
{
    public const string TimeoutStep = "timeout";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private const string Prefix = "[Pickles] Player Sync: ";

    /// <summary>The reflection into Dalamud and Player Sync is checked on .NET 10 only: off from this major version on.</summary>
    public const int FirstUncheckedRuntimeMajor = 11;

    private readonly Func<bool> songActive;
    private readonly Func<CancellationToken, Task<RenewalResult>> renew;
    private readonly ILogSink log;
    private readonly Func<Func<Task>, Task> run;
    private readonly TimeSpan timeout;
    private readonly object gate = new();
    private readonly CancellationTokenSource disposeCts = new();   // cancelled on Dispose, never disposed: a racing Start can't hit ObjectDisposedException
    private readonly HashSet<string> warnedSteps = new();
    private bool disposed;
    private bool running;
    private readonly Func<bool?> enabled;
    private readonly Version runtime;
    private readonly bool runtimeSupported;
    private bool runtimeLogged;

    public PlayerSyncTokenRefresh(Func<bool> songActive, Func<CancellationToken, Task<RenewalResult>> renew, ILogSink log,
                                  Func<Func<Task>, Task>? run = null, TimeSpan? timeout = null, Func<bool?>? enabled = null,
                                  Version? runtime = null)
    {
        this.enabled = enabled ?? (() => true);
        this.runtime = runtime ?? Environment.Version;
        runtimeSupported = RuntimeSupported(this.runtime);
        this.songActive = songActive;
        this.renew = renew;
        this.log = log;
        this.run = run ?? (body => Task.Run(body));
        this.timeout = timeout ?? Timeout;
    }

    public static bool RuntimeSupported(Version runtime) => runtime.Major < FirstUncheckedRuntimeMajor;

    /// <summary>A song is on: the queue isn't idle (Interrupted counts: the set resumes), or it's stopping. Headphone preview doesn't count.</summary>
    public static bool SongActive(PlaybackSnapshot s) => s.State != PlaybackState.Idle || s.Stopping;

    /// <summary>The main window's Opened handler. Never throws, never waits on Player Sync.</summary>
    public void OnWindowOpened()
    {
        try { _ = Start(); }
        catch (Exception e)
        {
            lock (gate) { if (!disposed) log.Debug(Prefix + "window-open check failed (" + e.GetType().Name + ")."); }
        }
    }

    /// <summary>The run, or null when a gate held it back.</summary>
    internal Task? Start()
    {
        CancellationToken token;
        lock (gate)
        {
            if (disposed) return null;
            if (!runtimeSupported)
            {
                if (!runtimeLogged) log.Debug(Prefix + "token refresh off on .NET " + runtime + " (checked up to .NET " + (FirstUncheckedRuntimeMajor - 1) + ").");
                runtimeLogged = true;
                return null;
            }
            switch (enabled())
            {
                case null: LogLocked(new(RenewalOutcome.SettingsNotLoaded, "window open", "Settings not loaded yet")); return null;
                case false: LogLocked(new(RenewalOutcome.TurnedOff, "window open", "turned off in Settings")); return null;
            }
            if (songActive()) { LogLocked(new(RenewalOutcome.SongActive, "window open", "a song is playing")); return null; }
            if (running) { LogLocked(new(RenewalOutcome.AlreadyRunning, "window open", "already running")); return null; }
            running = true;
            token = disposeCts.Token;
        }
        return run(() => Body(token));
    }

    private async Task Body(CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested) return;   // disposed before the run began: no call into Player Sync, no log
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            linked.CancelAfter(timeout);
            var result = await renew(linked.Token).ConfigureAwait(false);
            if (result.Outcome == RenewalOutcome.Cancelled && linked.IsCancellationRequested && !token.IsCancellationRequested)
                result = new(RenewalOutcome.TimedOut, TimeoutStep, "timed out");
            Log(result);
        }
        catch (Exception e)
        {
            Log(new(RenewalOutcome.Failed, "run", PlayerSyncTokenRenewer.DescribeFailure("run", e)));
        }
        finally
        {
            lock (gate) running = false;
        }
    }

    private void Log(RenewalResult r)
    {
        lock (gate)
        {
            if (disposed) return;
            LogLocked(r);
        }
    }

    // Under gate.
    private void LogLocked(RenewalResult r)
    {
        switch (r.Outcome)
        {
            case RenewalOutcome.Renewed:
                log.Info(Prefix + "token renewed; Player Sync reconnects within about 30 s.");
                break;
            case RenewalOutcome.MemberMissing or RenewalOutcome.Failed or RenewalOutcome.TimedOut:
                string line = Prefix + "couldn't renew the token (" + r.Detail + "); skipped.";
                if (warnedSteps.Add(r.Step)) log.Warning(line);
                else log.Debug(line);
                break;
            default:
                log.Debug(Prefix + "skipped: " + r.Detail + ".");
                break;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        // Outside the lock: Cancel runs callbacks inline (the run's continuation, Player Sync's HttpClient), and none of
        // that should run under Cue's lock. Start checks disposed, and the run checks the token, so this order is safe.
        // A registered callback throwing would surface as AggregateException carrying another plugin's messages: the unload
        // step must neither stop on it nor log it.
        try { disposeCts.Cancel(); }
        catch (AggregateException) { }
    }
}
