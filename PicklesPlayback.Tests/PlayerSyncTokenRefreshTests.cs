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
        public bool Song { get; set; }
        public bool? Enabled { get; set; } = true;
        public int RenewCalls, EnabledCalls, SongCalls;
        public Func<CancellationToken, Task<RenewalResult>> Next { get; set; } =
            _ => Task.FromResult(new RenewalResult(RenewalOutcome.Renewed, "GetNewToken", "renewed"));
        public PlayerSyncTokenRefresh Refresh { get; }

        // run defaults to inline (synchronous until the first await), so most tests are deterministic.
        // The runtime is pinned to .NET 10 so these tests don't depend on the host's.
        public Rig(Func<Func<Task>, Task>? run = null, TimeSpan? timeout = null, Version? runtime = null)
        {
            Refresh = new PlayerSyncTokenRefresh(() => { SongCalls++; return Song; },
                                                 ct => { Interlocked.Increment(ref RenewCalls); return Next(ct); }, Log,
                                                 run ?? (body => body()), timeout,
                                                 enabled: () => { EnabledCalls++; return Enabled; }, runtime: runtime ?? V10);
        }

        public async Task Open()
        {
            if (Refresh.Start() is { } t) await t;
        }
    }

    private static readonly Version V10 = new(10, 0, 0);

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

    [Fact] // [AC-psync-token-refresh-2][EDGE-psync-token-refresh-21][AC-psync-token-age-6][EDGE-psync-token-age-12]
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

    [Theory] // [AC-psync-token-refresh-3][AC-psync-token-age-2]
    [InlineData("NotInstalled")]
    [InlineData("NotLoaded")]
    [InlineData("NotConnected")]
    [InlineData("NoIdentifier")]
    [InlineData("NoCachedToken")]
    [InlineData("SongActive")]
    [InlineData("Cancelled")]
    [InlineData("TokenFresh")]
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
        var refresh = new PlayerSyncTokenRefresh(() => throw new InvalidOperationException("boom"), _ => throw new Exception(), log, runtime: V10);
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

    [Fact] // [AC-psync-token-refresh-5][AC-cue-issues-27]
    public async Task Opened_DoesNotBlockCaller_RunsOnThreadPool()
    {
        var release = new TaskCompletionSource<RenewalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource<(bool Pool, bool Inside)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new FakeLog();
        // This test's own thread is a pool thread too, and may pick the work up later: only running inside the call counts.
        var inside = new ThreadLocal<bool>();
        var refresh = new PlayerSyncTokenRefresh(() => false, _ =>
        {
            entered.TrySetResult((Thread.CurrentThread.IsThreadPoolThread, inside.Value));
            return release.Task;
        }, log, runtime: V10);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        inside.Value = true;
        refresh.OnWindowOpened();
        inside.Value = false;
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
        var (pool, ranInside) = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(pool);
        Assert.False(ranInside);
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

    [Theory] // [AC-psync-token-age-3][EDGE-psync-token-age-14]
    [InlineData("Renewed")]
    [InlineData("Failed")]
    [InlineData("TimedOut")]
    [InlineData("Cancelled")]
    [InlineData("TokenFresh")]
    public async Task Opened_NoCooldown_EveryOutcomeAllowsNextRun(string name)
    {
        var outcome = Enum.Parse<RenewalOutcome>(name);
        var rig = new Rig { Next = _ => Task.FromResult(R(outcome)) };
        await rig.Open();
        await rig.Open();
        Assert.Equal(2, rig.RenewCalls);   // the token's age decides, in the renewer: the refresher holds nothing back
        Assert.Null(typeof(PlayerSyncTokenRefresh).GetField("Cooldown"));
        Assert.DoesNotContain("CoolingDown", Enum.GetNames<RenewalOutcome>());
    }

    [Fact] // [AC-psync-token-age-2][AC-psync-token-age-3][EDGE-psync-token-age-5]
    public async Task Opened_EndToEnd_RenewThenFreshAcrossReload()
    {
        var w = new PlayerSyncWorld();
        var log = new FakeLog();
        async Task Open(PlayerSyncTokenRefresh r) { if (r.Start() is { } t) await t; }

        var refresh = new PlayerSyncTokenRefresh(() => false, w.Renewer().RenewAsync, log, body => body(), runtime: V10);
        await Open(refresh);   // stale (1 h left): renews
        await Open(refresh);   // the new token: 6 h left
        var reloaded = new PlayerSyncTokenRefresh(() => false, w.Renewer().RenewAsync, log, body => body(), runtime: V10);
        await Open(reloaded);  // a Cue-cumber reload doesn't renew either

        Assert.Equal(["Info", "Debug", "Debug"], log.Lines.Select(l => l.Level));
        Assert.Contains("token renewed", log.Lines[0].Text);
        Assert.Equal("[Pickles] Player Sync: skipped: token has 6 h 0 min left.", log.Lines[1].Text);
        Assert.Equal(log.Lines[1].Text, log.Lines[2].Text);
        Assert.Single(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-age-4][EDGE-psync-token-age-10]
    public async Task Opened_UnreadableToken_WarnsOnceThenDebug()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Cache(w.Id, "not-a-jwt");
        var log = new FakeLog();
        var refresh = new PlayerSyncTokenRefresh(() => false, w.Renewer().RenewAsync, log, body => body(), runtime: V10);
        for (int i = 0; i < 2; i++) if (refresh.Start() is { } t) await t;
        Assert.Equal(["Warning", "Debug"], log.Lines.Select(l => l.Level));
        Assert.All(log.Lines, l => Assert.Contains("token expiry not found", l.Text));
        Assert.All(log.Lines, l => Assert.DoesNotContain("not-a-jwt", l.Text));
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-refresh-7][EDGE-psync-token-refresh-19][AC-psync-token-age-5][EDGE-psync-token-age-11]
    public async Task Logs_NeverContainSecrets()
    {
        var log = new FakeLog();
        async Task Run(PlayerSyncWorld w)
        {
            var refresh = new PlayerSyncTokenRefresh(() => false, w.Renewer().RenewAsync, log, body => body(), runtime: V10);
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
        var fresh = new PlayerSyncWorld();
        string freshJwt = FakeJwt.Expiring(fresh.Now + TimeSpan.FromHours(5));
        fresh.Tokens.Cache(fresh.Id, freshJwt);
        await Run(fresh);   // TokenFresh
        var raw = new PlayerSyncWorld();
        raw.Tokens.Cache(raw.Id, "SECRET-RAW-TOKEN.zz");
        await Run(raw);   // MemberMissing (token expiry)

        Assert.Equal(6, log.Lines.Count);
        var renewed = new PlayerSyncWorld();
        string staleJwt = FakeJwt.Expiring(renewed.Now + TimeSpan.FromHours(1));
        string newJwt = FakeJwt.Expiring(renewed.Now + TimeSpan.FromHours(6));
        foreach (var (_, text) in log.Lines)
        {
            Assert.DoesNotContain("SECRET-KEY-123", text);
            Assert.DoesNotContain("SECRET-CLAIM-777", text);
            Assert.DoesNotContain("SECRET-RAW", text);
            Assert.DoesNotContain("LEAK-MSG", text);
            foreach (var jwt in new[] { staleJwt, newJwt, freshJwt })
            {
                Assert.DoesNotContain(jwt, text);
                Assert.DoesNotContain(jwt.Split('.')[1], text);   // the payload segment
            }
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
            }, log, body => { var t = Task.Run(body); runs.Add(t); return t; }, runtime: V10);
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

    // ------------------------------------------------------------------ the setting and the runtime (psync-refresh-setting)

    [Fact] // [AC-psync-refresh-setting-2][EDGE-psync-refresh-setting-6]
    public async Task Opened_TurnedOff_NoRenew_NoSongCheck_OneDebugLinePerOpen()
    {
        var rig = new Rig { Enabled = false, Song = true };
        for (int i = 0; i < 3; i++)
        {
            Assert.Null(rig.Refresh.Start());
            await rig.Open();
        }
        Assert.Equal(0, rig.RenewCalls);
        Assert.Equal(0, rig.SongCalls);
        Assert.Equal(6, rig.Log.Lines.Count);
        Assert.All(rig.Log.Lines, l =>
        {
            Assert.Equal("Debug", l.Level);
            Assert.Equal("[Pickles] Player Sync: skipped: turned off in Settings.", l.Text);
        });
    }

    [Fact] // [EDGE-psync-refresh-setting-5]
    public async Task Opened_SettingsNotLoaded_InitialSnapshot_Skips()
    {
        Assert.Null(ControllerSnapshot.Initial.RenewPlayerSyncToken);
        var rig = new Rig { Enabled = ControllerSnapshot.Initial.RenewPlayerSyncToken, Song = true };
        await rig.Open();
        await rig.Open();
        Assert.Equal(0, rig.RenewCalls);
        Assert.Equal(0, rig.SongCalls);
        Assert.Equal(2, rig.Log.Lines.Count);
        Assert.All(rig.Log.Lines, l => Assert.Equal("[Pickles] Player Sync: skipped: Settings not loaded yet.", l.Text));
    }

    private static (PlayerSyncWorld World, Func<int> ManagerCalls, PlayerSyncTokenRenewer Renewer) CountingWorld()
    {
        var w = new PlayerSyncWorld();
        int calls = 0;
        var m = w.Manager();
        var renewer = new PlayerSyncTokenRenewer(() => { calls++; return m; }, () => w.SongActive, null, () => w.Now);
        return (w, () => calls, renewer);
    }

    [Fact] // [AC-psync-refresh-setting-2][EDGE-psync-refresh-setting-18]
    public async Task Opened_TurnedOff_EndToEnd_NeverReachesPlayerSync()
    {
        var (w, managerCalls, renewer) = CountingWorld();
        var refresh = new PlayerSyncTokenRefresh(() => false, renewer.RenewAsync, new FakeLog(), body => body(), enabled: () => false, runtime: V10);
        if (refresh.Start() is { } t) await t;
        Assert.Equal(0, managerCalls());
        Assert.Equal(0, w.Tokens.IdentifierCalls);
        Assert.Empty(w.Tokens.Calls);

        // The same world with the box ticked does reach it: the counting is real.
        var on = new PlayerSyncTokenRefresh(() => false, renewer.RenewAsync, new FakeLog(), body => body(), enabled: () => true, runtime: V10);
        if (on.Start() is { } t2) await t2;
        Assert.Equal(1, managerCalls());
        Assert.Single(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-refresh-setting-3][EDGE-psync-refresh-setting-8]
    public async Task Opened_ToggleTakesEffectNextOpen_NoReload()
    {
        var rig = new Rig { Enabled = false };
        await rig.Open();
        Assert.Equal(0, rig.RenewCalls);
        rig.Enabled = true;
        await rig.Open();
        Assert.Equal(1, rig.RenewCalls);
        rig.Enabled = false;
        await rig.Open();
        Assert.Equal(1, rig.RenewCalls);
        Assert.Equal(["Debug", "Info", "Debug"], rig.Log.Lines.Select(l => l.Level));
    }

    [Fact] // [AC-psync-refresh-setting-3][EDGE-psync-refresh-setting-7]
    public async Task Opened_TurnedOffDuringRun_RunFinishes_NextOpenSkips()
    {
        var pending = new TaskCompletionSource<RenewalResult>();
        var rig = new Rig { Next = _ => pending.Task };
        var run = rig.Refresh.Start();
        Assert.NotNull(run);
        rig.Enabled = false;
        pending.SetResult(R(RenewalOutcome.Renewed));
        await run!;
        Assert.Contains("token renewed", Assert.Single(rig.Log.Lines).Text);
        await rig.Open();
        Assert.Equal(1, rig.RenewCalls);
        Assert.Contains("turned off in Settings", rig.Log.Lines[^1].Text);
    }

    [Fact] // [EDGE-psync-refresh-setting-9]
    public async Task Opened_EnabledThrows_NoThrow_LogsDebug_NextOpenRetries()
    {
        var log = new FakeLog();
        int calls = 0;
        int renews = 0;
        var refresh = new PlayerSyncTokenRefresh(() => false, _ => { renews++; return Task.FromResult(R(RenewalOutcome.Renewed)); }, log,
                                                 body => body(), enabled: () => ++calls == 1 ? throw new InvalidOperationException("x") : true,
                                                 runtime: V10);
        refresh.OnWindowOpened();
        var line = Assert.Single(log.Lines);
        Assert.Equal("Debug", line.Level);
        Assert.Contains("window-open check failed (InvalidOperationException)", line.Text);
        if (refresh.Start() is { } t) await t;
        Assert.Equal(1, renews);
    }

    [Fact] // [AC-psync-refresh-setting-4][EDGE-psync-refresh-setting-10]
    public async Task Opened_Net11_NothingCalled_OneDebugLineOnce()
    {
        var rig = new Rig(runtime: new Version(11, 0, 0));
        for (int i = 0; i < 3; i++)
        {
            Assert.Null(rig.Refresh.Start());
            await rig.Open();
        }
        Assert.Equal(0, rig.RenewCalls);
        Assert.Equal(0, rig.EnabledCalls);
        Assert.Equal(0, rig.SongCalls);
        var line = Assert.Single(rig.Log.Lines);
        Assert.Equal("Debug", line.Level);
        Assert.Equal("[Pickles] Player Sync: token refresh off on .NET 11.0.0 (checked up to .NET 10).", line.Text);
    }

    [Theory] // [AC-psync-refresh-setting-4][EDGE-psync-refresh-setting-11][EDGE-psync-refresh-setting-12]
    [InlineData(9, 0, 0, true)]
    [InlineData(10, 0, 0, true)]
    [InlineData(10, 0, 7, true)]
    [InlineData(10, 99, 99, true)]
    [InlineData(11, 0, 0, false)]
    [InlineData(11, 0, 1, false)]
    [InlineData(11, 5, 0, false)]
    [InlineData(12, 0, 0, false)]
    public void RuntimeSupported_MajorBelow11Only(int major, int minor, int build, bool supported)
    {
        Assert.Equal(11, PlayerSyncTokenRefresh.FirstUncheckedRuntimeMajor);
        Assert.Equal(supported, PlayerSyncTokenRefresh.RuntimeSupported(new Version(major, minor, build)));
    }

    [Fact] // [AC-psync-refresh-setting-4][EDGE-psync-refresh-setting-11]
    public async Task Opened_Net12_SameAsNet11()
    {
        var rig = new Rig(runtime: new Version(12, 0, 1));
        await rig.Open();
        await rig.Open();
        Assert.Equal(0, rig.RenewCalls);
        Assert.Contains("12.0.1", Assert.Single(rig.Log.Lines).Text);
    }

    [Fact] // [AC-psync-refresh-setting-4][EDGE-psync-refresh-setting-18]
    public async Task Opened_Net11_EndToEnd_NeverReachesPlayerSync()
    {
        var (w, managerCalls, renewer) = CountingWorld();
        var refresh = new PlayerSyncTokenRefresh(() => false, renewer.RenewAsync, new FakeLog(), body => body(), enabled: () => true,
                                                 runtime: new Version(11, 0, 0));
        if (refresh.Start() is { } t) await t;
        Assert.Equal(0, managerCalls());
        Assert.Equal(0, w.Tokens.IdentifierCalls);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-refresh-setting-4][EDGE-psync-refresh-setting-13]
    public async Task Opened_Net11_TurnedOff_OnlyRuntimeLine()
    {
        var rig = new Rig(runtime: new Version(11, 0, 0)) { Enabled = false };
        await rig.Open();
        await rig.Open();
        var line = Assert.Single(rig.Log.Lines);
        Assert.DoesNotContain("turned off", line.Text);
    }

    [Fact] // [EDGE-psync-refresh-setting-14]
    public void Net11_DisposedBeforeOpen_LogsNothing()
    {
        var rig = new Rig(runtime: new Version(11, 0, 0));
        rig.Refresh.Dispose();
        rig.Refresh.OnWindowOpened();
        rig.Refresh.OnWindowOpened();
        Assert.Empty(rig.Log.Lines);
    }

    [Fact] // [AC-psync-refresh-setting-6][EDGE-psync-refresh-setting-12]
    public async Task Opened_Net10_Enabled_BehavesAsBefore()
    {
        var w = new PlayerSyncWorld();
        var log = new FakeLog();
        PlayerSyncTokenRefresh Make() => new(() => false, w.Renewer().RenewAsync, log, body => body(), enabled: () => true,
                                             runtime: new Version(10, 0, 3));
        var refresh = Make();
        if (refresh.Start() is { } a) await a;
        if (refresh.Start() is { } b) await b;
        if (Make().Start() is { } c) await c;
        Assert.Equal(["Info", "Debug", "Debug"], log.Lines.Select(l => l.Level));
        Assert.Single(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-refresh-setting-6]
    public async Task Defaults_EnabledNullAndRuntimeNull_AreOnAndCurrentRuntime()
    {
        Assert.True(PlayerSyncTokenRefresh.RuntimeSupported(Environment.Version),
            $"Precondition: the test host runs .NET {Environment.Version}, which the token refresh gates off (major >= " +
            $"{PlayerSyncTokenRefresh.FirstUncheckedRuntimeMajor}); this test needs a .NET 10 host, so the failure is the host runtime, " +
            "not the default parameters.");
        int renews = 0;
        var refresh = new PlayerSyncTokenRefresh(() => false, _ => { renews++; return Task.FromResult(R(RenewalOutcome.Renewed)); }, new FakeLog(),
                                                 body => body());
        if (refresh.Start() is { } t) await t;
        Assert.Equal(1, renews);
    }
}

