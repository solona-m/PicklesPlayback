using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.WaveformFixtures;

namespace PicklesPlayback.Tests;

public class WaveformStoreTests : IDisposable
{
    private readonly ModFixtures mods = new();
    private readonly string waveDir;
    private readonly FakeClock clock = new();
    private readonly FakeLog log = new();
    private readonly ManualRunner runner = new();

    public WaveformStoreTests() => waveDir = Path.Combine(Path.GetTempPath(), "pp-wave-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        mods.Dispose();
        try { Directory.Delete(waveDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private WaveformStore Store(long max = SongSource.MaxBytes, Func<string, (long, DateTime)>? stat = null, int maxCache = 512,
                                Action? onOpened = null, string? dir = "") =>
        new(dir == "" ? waveDir : dir, clock, log, runner.Run, max, stat, maxCache, onOpened);

    private static readonly Random Rnd = new(11);

    private byte[] WriteScd(string modDir, string relative, int length = 4096)
    {
        var data = new byte[length];
        Rnd.NextBytes(data);
        string path = Path.Combine(mods.Root, modDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return data;
    }

    private string ScdPath(string modDir, string relative) => Path.Combine(mods.Root, modDir, relative);

    /// <summary>A Get, the held lookups run, and the Get that applies them.</summary>
    private WaveformLookup Pump(WaveformStore store, Song? song, string? root = "")
    {
        string? r = root == "" ? mods.Root : root;
        store.Get(song, r);
        runner.RunAll();
        return store.Get(song, r);
    }

    private static (long, DateTime) RealStat(string path)
    {
        var fi = new FileInfo(path);
        return (fi.Length, fi.LastWriteTimeUtc);
    }

    [Fact] // [AC-waveform-1][AC-waveform-6]
    public void Get_NoDiskWorkOnCall_EnvelopeAfterRun()
    {
        var scd = WriteScd("M", "a.scd");
        string json = WriteFor(waveDir, scd);
        Assert.Equal(Sha256Hex(scd) + ".json", Path.GetFileName(json));
        var store = Store();
        var song = SongOf("M", ("sound/bpmsolona.scd", "a.scd"));
        var first = store.Get(song, mods.Root);
        Assert.Null(first.Envelope);
        Assert.True(first.Pending);
        Assert.Equal(0, store.HashCount);
        Assert.Equal(1, runner.Pending);
        runner.RunAll();
        var after = store.Get(song, mods.Root);
        Assert.NotNull(after.Envelope);
        Assert.False(after.Pending);
        Assert.Equal(1024, after.Envelope!.Buckets);
        Assert.Equal(1, store.HashCount);
    }

    [Fact] // [AC-waveform-5][AC-waveform-6][EDGE-waveform-9]
    public void Recheck_NoFile_Every5s_NoRehash_ThenFound()
    {
        var scd = WriteScd("M", "a.scd");
        Directory.CreateDirectory(waveDir);
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        var miss = Pump(store, song);
        Assert.Null(miss.Envelope);
        Assert.False(miss.Pending);
        clock.Advance(4.9);
        store.Get(song, mods.Root);
        Assert.Equal(0, runner.Pending);   // not yet
        WriteFor(waveDir, scd);
        clock.Advance(0.1);
        store.Get(song, mods.Root);
        Assert.Equal(1, runner.Pending);   // due at 5 s
        runner.RunAll();
        Assert.NotNull(store.Get(song, mods.Root).Envelope);
        Assert.Equal(1, store.HashCount);   // the recheck reused the hash
    }

    [Fact] // [AC-waveform-5][EDGE-waveform-9]
    public void Recheck_FolderAbsent_ThenCreated_FoundWithin5s_NoRehash()
    {
        var scd = WriteScd("M", "a.scd");
        Assert.False(Directory.Exists(waveDir));
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.Null(Pump(store, song).Envelope);
        WriteFor(waveDir, scd);   // the editor creates the folder and writes
        clock.Advance(5);
        Assert.NotNull(Pump(store, song).Envelope);
        Assert.Equal(1, store.HashCount);
    }

    [Fact] // [AC-waveform-6][EDGE-waveform-24]
    public void SameFileAgain_HashFromCache()
    {
        var a = WriteScd("M", "a.scd");
        var b = WriteScd("M", "b.scd");
        WriteFor(waveDir, a);
        WriteFor(waveDir, b);
        var store = Store();
        var songA = SongOf("M", ("sound/a.scd", "a.scd"));
        var songB = SongOf("M", ("sound/b.scd", "b.scd"));
        Assert.NotNull(Pump(store, songA).Envelope);
        Assert.NotNull(Pump(store, songB).Envelope);
        Assert.NotNull(Pump(store, songA).Envelope);
        Assert.Equal(2, store.HashCount);
    }

    [Fact] // [AC-waveform-8][EDGE-waveform-22]
    public void ReplacedScd_NewHash_OldEnvelopeNeverShown()
    {
        var old = WriteScd("M", "a.scd", 4096);
        WriteFor(waveDir, old);
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.NotNull(Pump(store, song).Envelope);
        var before = File.GetLastWriteTimeUtc(ScdPath("M", "a.scd"));
        WriteScd("M", "a.scd", 5000);   // replaced: other bytes, other length
        File.SetLastWriteTimeUtc(ScdPath("M", "a.scd"), before.AddHours(1));
        WriteScd("M", "other.scd");
        Pump(store, SongOf("M", ("sound/o.scd", "other.scd")));   // another song plays…
        Assert.Null(Pump(store, song).Envelope);                  // …and the next request for this one hashes the new bytes
        Assert.Equal(3, store.HashCount);
    }

    [Fact] // [EDGE-waveform-23]
    public void FileChangesDuringHash_NotCached()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        int calls = 0;
        var store = Store(stat: p =>
        {
            var s = RealStat(p);
            return ++calls == 2 ? (s.Item1, s.Item2.AddSeconds(1)) : s;   // the second stat sees another write time
        });
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        var r = Pump(store, song);
        Assert.Null(r.Envelope);
        Assert.Equal(1, store.HashCount);
        clock.Advance(5);
        Assert.NotNull(Pump(store, song).Envelope);   // rechecked; stats now agree
        Assert.Equal(2, store.HashCount);             // the first hash was never cached
    }

    [Fact] // [AC-waveform-8][EDGE-waveform-39]
    public void ScdChangedAfterHash_StatHook_NotCached_NextLookupHashesNewBytes()
    {
        var old = WriteScd("M", "a.scd", 4096);
        WriteFor(waveDir, old);
        string path = ScdPath("M", "a.scd");
        byte[] fresh = new byte[6000];
        Rnd.NextBytes(fresh);
        WriteFor(waveDir, fresh, Json(32));
        int calls = 0;
        bool changed = false;   // one-shot
        var store = Store(stat: p =>
        {
            if (++calls == 2 && !changed)
            {
                changed = true;   // after our handle closed: the editor rewrites in place, new length and write time
                var oldTime = File.GetLastWriteTimeUtc(p);
                File.WriteAllBytes(p, fresh);
                File.SetLastWriteTimeUtc(p, oldTime.AddHours(1));
            }
            return RealStat(p);
        });
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.Null(Pump(store, song).Envelope);   // the old bytes' hash isn't trusted
        Assert.Contains(log.Lines, l => l.Text.Contains("changed while it was read"));
        clock.Advance(5);
        var env = Pump(store, song).Envelope;
        Assert.NotNull(env);
        Assert.Equal(32, env!.Buckets);   // the new bytes' envelope
        Assert.Equal(2, store.HashCount);
    }

    [Theory] // [AC-waveform-7][EDGE-waveform-3]
    [InlineData("C:\\outside.scd")]
    [InlineData("\\outside.scd")]
    [InlineData("..\\outside.scd")]
    [InlineData("x\\..\\..\\outside.scd")]
    public void UnsafeSource_FinalMiss_NoRecheck(string source)
    {
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", source));
        Assert.Null(Pump(store, song).Envelope);
        Assert.Equal(1, runner.Invoked);
        clock.Advance(10);
        store.Get(song, mods.Root);
        Assert.Equal(1, runner.Invoked);   // final: never rechecked
        Assert.Equal(0, store.HashCount);
    }

    [Fact] // [AC-waveform-7][EDGE-waveform-4]
    public void SourceThroughJunction_FinalMiss()
    {
        string outside = Path.Combine(mods.Root, "..", Path.GetFileName(mods.Root) + "-outside");
        Directory.CreateDirectory(outside);
        try
        {
            var data = new byte[100];
            File.WriteAllBytes(Path.Combine(outside, "secret.scd"), data);
            WriteFor(waveDir, data);
            string link = Path.Combine(mods.Root, "M", "link");
            Directory.CreateDirectory(Path.Combine(mods.Root, "M"));
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetFullPath(outside)}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            p.WaitForExit();
            Assert.True(Directory.Exists(link), "mklink /J failed");
            var store = Store();
            Assert.Null(Pump(store, SongOf("M", ("sound/a.scd", "link\\secret.scd"))).Envelope);
            Assert.Equal(0, store.HashCount);
            Directory.Delete(link);
        }
        finally { Directory.Delete(outside, recursive: true); }
    }

    [Fact] // [AC-waveform-7][EDGE-waveform-5]
    public void SourceOverCap_FinalMiss_NotOpenedNotHashed()
    {
        var scd = WriteScd("M", "a.scd", 2048);
        WriteFor(waveDir, scd);
        bool opened = false;
        var store = Store(max: 1024, onOpened: () => opened = true);
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.Null(Pump(store, song).Envelope);
        Assert.False(opened);
        Assert.Equal(0, store.HashCount);
        clock.Advance(10);
        store.Get(song, mods.Root);
        Assert.Equal(1, runner.Invoked);
    }

    [Fact] // [EDGE-waveform-6]
    public void LockedSource_RecheckableThenFound()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        using (new FileStream(ScdPath("M", "a.scd"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Null(Pump(store, song).Envelope);
        clock.Advance(5);
        Assert.NotNull(Pump(store, song).Envelope);

        var missing = SongOf("M", ("sound/b.scd", "missing.scd"));
        Assert.Null(Pump(store, missing).Envelope);
        var b = WriteScd("M", "missing.scd");
        WriteFor(waveDir, b);
        clock.Advance(5);
        Assert.NotNull(Pump(store, missing).Envelope);
    }

    [Fact] // [EDGE-waveform-1]
    public void NoSongFiles_NoLookup()
    {
        var store = Store();
        var r = store.Get(SongOf("M"), mods.Root);
        Assert.Null(r.Envelope);
        Assert.False(r.Pending);
        Assert.Equal(0, runner.Invoked);
        store.Get(null, mods.Root);
        Assert.Equal(0, runner.Invoked);
    }

    [Fact] // [EDGE-waveform-2]
    public void SeveralScdPaths_BpmloopFileHashed()
    {
        WriteScd("M", "first.scd");
        var loop = WriteScd("M", "loop.scd");
        WriteFor(waveDir, loop);
        var store = Store();
        var song = SongOf("M", ("music/a.scd", "first.scd"), ("sound/bpmloop.scd", "loop.scd"));
        Assert.NotNull(Pump(store, song).Envelope);
    }

    [Fact] // [EDGE-waveform-2]
    public void SeveralScdPaths_NoBpmloop_OrdinalFirstFileHashed()
    {
        var b = WriteScd("M", "b.scd");
        var z = WriteScd("M", "z.scd");
        WriteFor(waveDir, z);   // only the wrong one has an envelope
        var store = Store();
        Assert.Null(Pump(store, SongOf("M", ("sound/z.scd", "z.scd"), ("sound/b.scd", "b.scd"))).Envelope);
        WriteFor(waveDir, b);
        clock.Advance(5);   // the recheck finds the right one's file
        Assert.NotNull(Pump(store, SongOf("M", ("sound/z.scd", "z.scd"), ("sound/b.scd", "b.scd"))).Envelope);
    }

    [Fact] // [EDGE-waveform-7]
    public void NoModRoot_ThenRoot_StartsLookup()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.False(store.Get(song, null).Pending);
        Assert.Equal(0, runner.Invoked);
        Assert.NotNull(Pump(store, song, mods.Root).Envelope);
    }

    [Fact] // [EDGE-waveform-8]
    public void NullDirectory_Disabled_OneDebugLine()
    {
        var scd = WriteScd("M", "a.scd");
        var store = Store(dir: null);
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.Equal(default, store.Get(song, mods.Root));
        Assert.Equal(default, store.Get(song, mods.Root));
        Assert.Equal(0, runner.Invoked);
        Assert.Single(log.Lines);
        Assert.Equal("Debug", log.Lines[0].Level);
        Assert.NotNull(WaveformStore.DefaultDirectory());
        Assert.EndsWith(Path.Combine("Pickles Playlist Editor", "waveforms"), WaveformStore.DefaultDirectory());
        Assert.NotNull(scd);
    }

    [Fact] // [AC-waveform-7][EDGE-waveform-11]
    public void InvalidJson_NoEnvelope_InfoOnceWithProblemName_Rechecked()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd, Json(16).Replace("\"version\":1", "\"version\":2"));
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.Null(Pump(store, song).Envelope);
        for (int i = 0; i < 3; i++) { clock.Advance(5); Pump(store, song); }
        var info = Assert.Single(log.Lines, l => l.Level == "Info");
        Assert.Contains("(Version)", info.Text);
        Assert.Equal(4, runner.Invoked);   // rechecked: the editor may replace it
        WriteFor(waveDir, scd);
        clock.Advance(5);
        Assert.NotNull(Pump(store, song).Envelope);
    }

    [Fact] // [EDGE-waveform-20]
    public void OneLookupAtATime_StaleResultDiscarded()
    {
        var a = WriteScd("M", "a.scd");
        var b = WriteScd("M", "b.scd");
        WriteFor(waveDir, a);
        WriteFor(waveDir, b, Json(64));
        var store = Store();
        var songA = SongOf("M", ("sound/a.scd", "a.scd"));
        var songB = SongOf("M", ("sound/b.scd", "b.scd"));
        store.Get(songA, mods.Root);
        Assert.Equal(1, runner.Pending);
        Assert.True(store.Get(songB, mods.Root).Pending);
        Assert.Equal(1, runner.Pending);   // B waits behind A
        runner.RunAll();                   // A finishes (cancelled or not): never applied to B
        var r = store.Get(songB, mods.Root);
        Assert.Null(r.Envelope);
        Assert.True(r.Pending);
        Assert.Equal(1, runner.Pending);   // B started
        runner.RunAll();
        Assert.Equal(64, store.Get(songB, mods.Root).Envelope!.Buckets);
    }

    [Fact] // [EDGE-waveform-36]
    public void KeyChange_CancelsRunningLookup_NoHash_NotAppliedNotLogged()
    {
        var a = WriteScd("M", "a.scd");
        WriteScd("M", "b.scd");
        WriteFor(waveDir, a);
        var store = Store();
        store.Get(SongOf("M", ("sound/a.scd", "a.scd")), mods.Root);
        var token = store.RunningToken;
        Assert.False(token.IsCancellationRequested);
        store.Get(SongOf("M", ("sound/b.scd", "b.scd")), mods.Root);
        Assert.True(token.IsCancellationRequested);
        int linesBefore = log.Lines.Count;
        runner.RunAll();   // A's lookup runs with its token cancelled
        Assert.Equal(0, store.HashCount);
        store.Get(SongOf("M", ("sound/b.scd", "b.scd")), mods.Root);
        Assert.Equal(linesBefore, log.Lines.Count);   // A's result: neither applied nor logged
    }

    [Fact] // [EDGE-waveform-40]
    public void Get_NewSongInstanceSameKey_NoNewLookup_EnvelopeKept()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        var store = Store();
        Assert.NotNull(Pump(store, SongOf("M", ("sound/a.scd", "a.scd"))).Envelope);
        var rescanned = SongOf("M", ("sound/a.scd", "a.scd"));   // a new instance, same file
        var r = store.Get(rescanned, mods.Root);
        Assert.NotNull(r.Envelope);
        Assert.Equal(1, runner.Invoked);
        string sameRootOtherString = new(mods.Root.ToCharArray());
        Assert.NotNull(store.Get(rescanned, sameRootOtherString).Envelope);
        Assert.Equal(1, runner.Invoked);
    }

    [Fact] // [EDGE-waveform-25]
    public void HashCacheBound_ClearsAtBound_StillCorrect()
    {
        var files = new[] { "a.scd", "b.scd", "c.scd" }.Select(f => (f, WriteScd("M", f))).ToList();
        foreach (var (_, data) in files) WriteFor(waveDir, data);
        var store = Store(maxCache: 2);
        foreach (var (f, _) in files) Assert.NotNull(Pump(store, SongOf("M", ("sound/" + f, f))).Envelope);
        Assert.Equal(3, store.HashCount);
        Assert.NotNull(Pump(store, SongOf("M", ("sound/c.scd", "c.scd"))).Envelope);   // kept after the clear
        Assert.Equal(3, store.HashCount);
        Assert.NotNull(Pump(store, SongOf("M", ("sound/a.scd", "a.scd"))).Envelope);   // cleared: hashed again, still right
        Assert.Equal(4, store.HashCount);
    }

    [Fact] // [EDGE-waveform-29]
    public void Dispose_CancelsRoot_GetDoesNothing_TokenStillReadable()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        store.Get(song, mods.Root);
        var token = store.RunningToken;
        store.Dispose();
        Assert.True(token.IsCancellationRequested);   // readable: the source wasn't disposed under the task
        runner.RunAll();
        Assert.Equal(0, store.HashCount);
        Assert.Equal(default, store.Get(song, mods.Root));
        Assert.Equal(1, runner.Invoked);
        store.Dispose();
    }

    [Fact] // [EDGE-waveform-30]
    public void FaultedTask_Recheckable_GetDoesNotThrow()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        store.Get(song, mods.Root);
        runner.FaultAll(new InvalidOperationException("secret text"));
        var r = store.Get(song, mods.Root);
        Assert.Null(r.Envelope);
        Assert.Contains(log.Lines, l => l.Text.Contains("(InvalidOperationException)"));
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("secret text"));
        clock.Advance(5);
        Assert.NotNull(Pump(store, song).Envelope);
    }

    [Fact] // [EDGE-waveform-30]
    public void RunnerThrowsOnStart_Fault_Recheckable_GetDoesNotThrow()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        bool refuse = true;
        var store = new WaveformStore(waveDir, clock, log,
            work => refuse ? throw new InvalidOperationException("scheduler down") : runner.Run(work));
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        store.Get(song, mods.Root);
        Assert.Null(store.Get(song, mods.Root).Envelope);
        Assert.Contains(log.Lines, l => l.Text.Contains("(InvalidOperationException)"));
        refuse = false;
        clock.Advance(5);
        Assert.NotNull(Pump(store, song).Envelope);
    }

    [Fact] // [AC-waveform-7][EDGE-waveform-31]
    public void Logs_NoPathNameFolderOrHash_NoRepeatOnRecheck()
    {
        var scd = WriteScd("Secret Mod", "Secret Song.scd");
        var store = Store();
        var song = SongOf("Secret Mod", ("sound/a.scd", "Secret Song.scd"));
        Pump(store, song);
        for (int i = 0; i < 3; i++) { clock.Advance(5); Pump(store, song); }
        Assert.Single(log.Lines);   // three rechecks with the same answer: one line
        WriteFor(waveDir, scd, "{}");
        clock.Advance(5);
        Pump(store, song);
        WriteFor(waveDir, scd);
        clock.Advance(5);
        Pump(store, song);
        string hash = Sha256Hex(scd);
        foreach (var (_, text) in log.Lines)
        {
            Assert.StartsWith("[Pickles] Waveform: ", text);
            foreach (var bad in new[] { mods.Root, waveDir, "Secret", hash, "S (00:02:00)", "Pickles Playlist Editor" })
                Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // [AC-waveform-7][EDGE-waveform-37]
    public void Logs_NoExceptionMessageText()
    {
        WriteScd("M", "a.scd");
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        using (new FileStream(ScdPath("M", "a.scd"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Pump(store, song);
        Assert.Contains(log.Lines, l => l.Text.Contains("IOException"));
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("being used by another process", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains(mods.Root, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [EDGE-waveform-26]
    public void NoGetCalls_NoRechecks()
    {
        WriteScd("M", "a.scd");
        var store = Store();
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Pump(store, song);
        clock.Advance(60);
        Assert.Equal(1, runner.Invoked);   // nothing runs without a Get
        store.Get(song, mods.Root);
        Assert.Equal(2, runner.Invoked);
    }

    [Fact] // [EDGE-waveform-35]
    public void WriterHoldsScdOpen_LookupStillHashes()
    {
        var scd = WriteScd("M", "a.scd");
        WriteFor(waveDir, scd);
        var store = Store();
        using var writer = new FileStream(ScdPath("M", "a.scd"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        Assert.NotNull(Pump(store, SongOf("M", ("sound/a.scd", "a.scd"))).Envelope);   // FileShare.Read would fail here
    }

    [Fact] // [EDGE-waveform-35][EDGE-waveform-23]
    public void LookupHandleDoesNotBlockWriter()
    {
        var old = WriteScd("M", "a.scd", 4096);
        WriteFor(waveDir, old);
        string path = ScdPath("M", "a.scd");
        byte[] appended = old.Concat(new byte[] { 1, 2, 3, 4 }).ToArray();
        WriteFor(waveDir, appended, Json(48));
        bool acted = false, opened = false;   // one-shot
        var store = Store(onOpened: () =>
        {
            if (acted) return;
            acted = true;
            using var w = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            opened = true;   // the editor's write-open succeeds while our handle is open
            w.Seek(0, SeekOrigin.End);
            w.Write(new byte[] { 1, 2, 3, 4 });
        });
        var song = SongOf("M", ("sound/a.scd", "a.scd"));
        Assert.Null(Pump(store, song).Envelope);
        Assert.True(opened);
        Assert.Equal(0, store.HashCount);   // the handle's length no longer matched: not hashed, not cached
        clock.Advance(5);
        var env = Pump(store, song).Envelope;
        Assert.NotNull(env);
        Assert.Equal(48, env!.Buckets);   // the new bytes' envelope
        Assert.Equal(1, store.HashCount);
    }

    [Fact] // [EDGE-waveform-35]
    public void JsonRead_HandleClosedBeforeParse_ReplaceAfterReadSucceeds()
    {
        Directory.CreateDirectory(waveDir);
        string json = Path.Combine(waveDir, "x.json"), tmp = Path.Combine(waveDir, "x.json.tmp-1");
        File.WriteAllText(json, Json(16));
        var bytes = WaveformStore.ReadCapped(json, 64 * 1024);
        Assert.NotNull(bytes);
        File.WriteAllText(tmp, Json(32));
        File.Move(tmp, json, overwrite: true);   // the editor's atomic replace: our handle is already closed
        Assert.Equal(16, Envelope(System.Text.Encoding.UTF8.GetString(bytes!)).Buckets);
        File.WriteAllText(json, new string(' ', 70000));
        Assert.Null(WaveformStore.ReadCapped(json, 64 * 1024));
    }
}
