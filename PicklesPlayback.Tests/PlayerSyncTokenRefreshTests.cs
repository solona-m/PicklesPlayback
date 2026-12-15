using MareSynchronos.WebAPI.SignalR;
using PicklesPlayback.Playback;
using PicklesPlayback.PlayerSync;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class PlayerSyncTokenRefreshTests
{
    private sealed class Rig
    {
        public FakeLog Log { get; } = new();
        public TimeSpan Now { get; set; }
        public bool Song { get; set; }
        public int RenewCalls;
        public Func<CancellationToken, Task<RenewalResult>> Next { get; set; } =
            _ => Task.FromResult(new RenewalResult(RenewalOutcome.Renewed, "GetNewToken", "renewed"));
        public PlayerSyncTokenRefresh Refresh { get; }

        // run defaults to inline (synchronous until the first await), so most tests are deterministic.
        public Rig(Func<Func<Task>, Task>? run = null, TimeSpan? timeout = null)
        {
            Refresh = new PlayerSyncTokenRefresh(() => Song, ct => { Interlocked.Increment(ref RenewCalls); return Next(ct); }, Log,
                                                 () => Now, run ?? (body => body()), timeout);
        }

        public async Task Open()
        {
            if (Refresh.Start() is { } t) await t;
        }
    }

    private static RenewalResult R(RenewalOutcome o, string step = "GetNewToken", string detail = "detail") => new(o, step, detail);

    [Fact] // [AC-psync-token-refresh-1]
    public async Task Opened_Renewed_LogsOneInfoLine()
    {
        var rig = new Rig();
        await rig.Open();
        var line = Assert.Single(rig.Log.Lines);
        Assert.Equal("Info", line.Level);
        Assert.Contains("Player Sync", line.Text);
        Assert.Contains("renewed", line.Text);
    }

    [Fact] // [AC-psync-token-refresh-2][EDGE-psync-token-refresh-21]
    public async Task Opened_SongActive_SkipsWithoutCallingRenew()
    {
        var rig = new Rig { Song = true };
        await rig.Open();
        Assert.Equal(0, rig.RenewCalls);
        var line = Assert.Single(rig.Log.Lines);
        Assert.Equal("Debug", line.Level);
        Assert.Contains("a song is playing", line.Text);
    }

    [Theory] // [AC-psync-token-refresh-2][EDGE-psync-token-refresh-21]
    [InlineData(PlaybackState.Idle, false, false)]
    [InlineData(PlaybackState.Idle, true, true)]
    [InlineData(PlaybackState.Switching, false, true)]
    [InlineData(PlaybackState.Playing, false, true)]
    [InlineData(PlaybackState.Interrupted, false, true)]
    public void SongActive_FollowsQueueStateAndStopping(PlaybackState state, bool stopping, bool active)
    {
        var s = PlaybackSnapshot.Initial with { State = state, Stopping = stopping };
        Assert.Equal(active, PlayerSyncTokenRefresh.SongActive(s));
    }

    [Theory] // [AC-psync-token-refresh-3]
    [InlineData("NotInstalled")]
    [InlineData("NotLoaded")]
    [InlineData("NotConnected")]
    [InlineData("NoIdentifier")]
    [InlineData("NoCachedToken")]
    [InlineData("SongActive")]
    [InlineData("Cancelled")]
    public async Task Opened_SkipOutcomes_LogAtDebug(string name)
    {
        var outcome = Enum.Parse<RenewalOutcome>(name);
        var rig = new Rig { Next = _ => Task.FromResult(R(outcome, "step", "the reason")) };
        await rig.Open();
        var line = Assert.Single(rig.Log.Lines);
        Assert.Equal("Debug", line.Level);
        Assert.Contains("the reason", line.Text);
    }

    [Theory] // [AC-psync-token-refresh-4]
    [InlineData("MemberMissing", "_host")]
    [InlineData("Failed", "GetNewToken")]
    public async Task Opened_FailureOutcomes_LogAtWarning(string name, string step)
    {
        var outcome = Enum.Parse<RenewalOutcome>(name);
        var rig = new Rig { Next = _ => Task.FromResult(R(outcome, step, step + " not found")) };
        await rig.Open();
        var line = Assert.Single(rig.Log.Lines);
        Assert.Equal("Warning", line.Level);
        Assert.Contains(step, line.Text);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-24]
    public async Task Opened_RepeatedFailureSameStep_WarnsOnceThenDebug()
    {
        var script = new Queue<RenewalResult>([
            R(RenewalOutcome.Failed), R(RenewalOutcome.Failed), R(RenewalOutcome.MemberMissing, "_host"),
            R(RenewalOutcome.TimedOut, PlayerSyncTokenRefresh.TimeoutStep), R(RenewalOutcome.Failed),
            R(RenewalOutcome.TimedOut, PlayerSyncTokenRefresh.TimeoutStep)]);
        var rig = new Rig { Next = _ => Task.FromResult(script.Dequeue()) };
        for (int i = 0; i < 6; i++) await rig.Open();
        Assert.Equal(["Warning", "Debug", "Warning", "Warning", "Debug", "Debug"], rig.Log.Lines.Select(l => l.Level));

        var fresh = new Queue<RenewalResult>([R(RenewalOutcome.TimedOut, PlayerSyncTokenRefresh.TimeoutStep), R(RenewalOutcome.Failed),
                                              R(RenewalOutcome.TimedOut, PlayerSyncTokenRefresh.TimeoutStep)]);
        var rig2 = new Rig { Next = _ => Task.FromResult(fresh.Dequeue()) };
        for (int i = 0; i < 3; i++) await rig2.Open();
        Assert.Equal(["Warning", "Warning", "Debug"], rig2.Log.Lines.Select(l => l.Level));
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-17]
    public void Opened_SongActiveThrows_NoThrow_LogsDebug()
    {
        var log = new FakeLog();
        var refresh = new PlayerSyncTokenRefresh(() => throw new InvalidOperationException("boom"), _ => throw new Exception(), log, () => TimeSpan.Zero);
        refresh.OnWindowOpened();
        var line = Assert.Single(log.Lines);
        Assert.Equal("Debug", line.Level);
        Assert.Contains("InvalidOperationException", line.Text);

        refresh.Dispose();
        refresh.OnWindowOpened();
        Assert.Single(log.Lines);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-17]
    public async Task Opened_RenewThrowsOrFaults_WarnsTypeOnly_NextOpenRunsAgain()
    {
        var rig = new Rig { Next = _ => throw new InvalidOperationException("LEAK") };
        await rig.Open();
        var line = Assert.Single(rig.Log.Lines);
        Assert.Equal("Warning", line.Level);
        Assert.Contains("run: InvalidOperationException", line.Text);
        Assert.DoesNotContain("LEAK", line.Text);

        rig.Next = _ => Task.FromException<RenewalResult>(new InvalidOperationException("LEAK"));
        await rig.Open();
        Assert.Equal(2, rig.RenewCalls);   // running was released after the throw
        Assert.Equal("Debug", rig.Log.Lines[1].Level);   // same step: warned once
        Assert.DoesNotContain("LEAK", rig.Log.Lines[1].Text);
    }

    [Fact] // [AC-psync-token-refresh-8][EDGE-psync-token-refresh-11]
    public async Task Dispose_CancelCallbackThrows_DisposeDoesNotThrow()
    {
        var rig = new Rig
        {
            Next = async ct =>
            {
                ct.Register(() => throw new InvalidOperationException("LEAK"));
                await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { });
                return R(RenewalOutcome.Cancelled, "GetIdentifier", "cancelled");
            },
        };
        var run = rig.Refresh.Start();
        var e = Record.Exception(rig.Refresh.Dispose);
        Assert.Null(e);
        await run!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(rig.Log.Lines);
    }

    [Fact] // [AC-psync-token-refresh-5]
    public async Task Opened_DoesNotBlockCaller_RunsOnThreadPool()
    {
        var release = new TaskCompletionSource<RenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource<(bool Pool, int Thread)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new FakeLog();
        var refresh = new PlayerSyncTokenRefresh(() => false, _ =>
        {
            entered.TrySetResult((Thread.CurrentThread.IsThreadPoolThread, Environment.CurrentManagedThreadId));
            return release.Task;
        }, log, () => TimeSpan.Zero);

        int caller = Environment.CurrentManagedThreadId;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        refresh.OnWindowOpened();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
        var (pool, thread) = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(pool);
        Assert.NotEqual(caller, thread);
        release.SetResult(R(RenewalOutcome.Renewed));
        refresh.Dispose();
    }

    [Fact] // [AC-psync-token-refresh-5][EDGE-psync-token-refresh-12]
    public async Task Opened_WhileInFlight_SkipsSecond()
    {
        var release = new TaskCompletionSource<RenewalResult>();
        var rig = new Rig { Next = _ => release.Task };
        var first = rig.Refresh.Start();
        Assert.NotNull(first);
        Assert.Null(rig.Refresh.Start());
        Assert.Equal(1, rig.RenewCalls);
        Assert.Contains(rig.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("already running"));

        release.SetResult(R(RenewalOutcome.Failed));
        await first!;
        rig.Next = _ => Task.FromResult(R(RenewalOutcome.Failed));
        await rig.Open();
        Assert.Equal(2, rig.RenewCalls);
    }

    [Fact] // [AC-psync-token-refresh-5][EDGE-psync-token-refresh-10]
    public async Task Opened_Hang_TimesOut_ReleasesFlag()
    {
        var rig = new Rig(timeout: TimeSpan.FromMilliseconds(50))
        {
            Next = async ct =>
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { }
                return R(RenewalOutcome.Cancelled, "GetIdentifier", "cancelled");
            },
        };
        await rig.Open().WaitAsync(TimeSpan.FromSeconds(5));
        var line = Assert.Single(rig.Log.Lines);
        Assert.Equal("Warning", line.Level);
        Assert.Contains("timed out", line.Text);

        rig.Next = _ => Task.FromResult(R(RenewalOutcome.Renewed));
        await rig.Open();
        Assert.Equal(2, rig.RenewCalls);
    }

    [Fact] // [AC-psync-token-refresh-6][EDGE-psync-token-refresh-18]
    public async Task Cooldown_OneHour_OnlyAfterRenewed()
    {
        Assert.Equal(TimeSpan.FromHours(1), PlayerSyncTokenRefresh.Cooldown);

        var rig = new Rig();
        await rig.Open();
        rig.Now = TimeSpan.FromMinutes(59);
        await rig.Open();
        Assert.Equal(1, rig.RenewCalls);
        Assert.Contains(rig.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("less than an hour"));
        rig.Now = TimeSpan.FromMinutes(60) + TimeSpan.FromSeconds(1);
        await rig.Open();
        Assert.Equal(2, rig.RenewCalls);

        foreach (var outcome in new[] { RenewalOutcome.Failed, RenewalOutcome.NotConnected, RenewalOutcome.SongActive,
                                        RenewalOutcome.TimedOut, RenewalOutcome.Cancelled })
        {
            var other = new Rig { Next = _ => Task.FromResult(R(outcome)) };
            await other.Open();
            other.Now = TimeSpan.FromSeconds(1);
            await other.Open();
            Assert.Equal(2, other.RenewCalls);
        }
    }

    [Fact] // [AC-psync-token-refresh-7][EDGE-psync-token-refresh-19]
    public async Task Logs_NeverContainSecrets()
    {
        var log = new FakeLog();
        async Task Run(PlayerSyncWorld w)
        {
            var refresh = new PlayerSyncTokenRefresh(() => false, w.Renewer().RenewAsync, log, () => TimeSpan.Zero, body => body());
            if (refresh.Start() is { } t) await t;
        }

        await Run(new PlayerSyncWorld());   // Renewed
        var noCache = new PlayerSyncWorld();
        noCache.Tokens.Identifier = () => Task.FromResult<JwtIdentifier?>(noCache.Id with { UID = "other" });
        await Run(noCache);   // NoCachedToken
        var badId = new PlayerSyncWorld();
        badId.Tokens.Identifier = () => Task.FromException<JwtIdentifier?>(new InvalidOperationException("LEAK-MSG SECRET-KEY-123"));
        await Run(badId);   // Failed (GetIdentifier)
        var badRenew = new PlayerSyncWorld();
        badRenew.Tokens.Renew = (_, _, _) => Task.FromException<string>(new InvalidOperationException("LEAK-MSG SECRET-KEY-123"));
        await Run(badRenew);   // Failed (GetNewToken)

        Assert.Equal(4, log.Lines.Count);
        foreach (var (_, text) in log.Lines)
        {
            Assert.DoesNotContain("SECRET-KEY-123", text);
            Assert.DoesNotContain("TOKEN-", text);
            Assert.DoesNotContain("LEAK-MSG", text);
        }
    }

    [Fact] // [AC-psync-token-refresh-8][EDGE-psync-token-refresh-11]
    public async Task Dispose_CancelsInFlight_SilentAfter_LaterOpensIgnored()
    {
        var sawCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig
        {
            Next = async ct =>
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { sawCancel.TrySetResult(); }
                return R(RenewalOutcome.Cancelled, "GetIdentifier", "cancelled");
            },
        };
        var run = rig.Refresh.Start();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        rig.Refresh.Dispose();
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(100));
        await sawCancel.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await run!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(rig.Log.Lines);

        rig.Refresh.OnWindowOpened();
        Assert.Equal(1, rig.RenewCalls);
        Assert.Empty(rig.Log.Lines);
    }

    [Fact] // [AC-psync-token-refresh-8][EDGE-psync-token-refresh-23]
    public async Task DeferredRunBody_AfterDispose_NoRenewNoLog()
    {
        Func<Task>? captured = null;
        var rig = new Rig(run: body => { captured = body; return Task.CompletedTask; });
        rig.Refresh.OnWindowOpened();
        rig.Refresh.Dispose();
        await captured!();
        Assert.Equal(0, rig.RenewCalls);
        Assert.Empty(rig.Log.Lines);
    }

    [Fact] // [AC-psync-token-refresh-8][EDGE-psync-token-refresh-23]
    public async Task StartRacesDispose_NoThrow_NoRenewAfterDispose()
    {
        for (int i = 0; i < 200; i++)
        {
            var log = new FakeLog();
            var runs = new System.Collections.Concurrent.ConcurrentBag<Task>();
            int disposeReturned = 0, liveAfterDispose = 0, calls = 0;
            var refresh = new PlayerSyncTokenRefresh(() => false, ct =>
            {
                Interlocked.Increment(ref calls);
                if (Volatile.Read(ref disposeReturned) == 1 && !ct.IsCancellationRequested) Interlocked.Increment(ref liveAfterDispose);
                return Task.FromResult(R(ct.IsCancellationRequested ? RenewalOutcome.Cancelled : RenewalOutcome.Renewed));
            }, log, () => TimeSpan.Zero, body => { var t = Task.Run(body); runs.Add(t); return t; });
            int linesAtDispose = -1;
            var open = Task.Run(refresh.OnWindowOpened);
            var dispose = Task.Run(() =>
            {
                refresh.Dispose();
                lock (log.Lines) linesAtDispose = log.Lines.Count;
                Volatile.Write(ref disposeReturned, 1);
            });
            await Task.WhenAll(open, dispose).WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(5));   // a body past its token check may still call renew (cancelled token)
            Assert.Equal(0, liveAfterDispose);
            Assert.True(calls <= 1);
            int callsNow = Volatile.Read(ref calls);
            Assert.Null(refresh.Start());
            Assert.Equal(callsNow, Volatile.Read(ref calls));
            Assert.Equal(linesAtDispose, log.Lines.Count);
        }
    }
}
