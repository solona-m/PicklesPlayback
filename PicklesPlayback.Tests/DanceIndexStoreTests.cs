using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;

namespace PicklesPlayback.Tests;

/// <summary>The background pass over installed mods' dances, and its cache (docs/design/installed-dances.md).</summary>
public class DanceIndexStoreTests : IDisposable
{
    private readonly ModFixtures mods = new();
    private readonly FakeLog log = new();
    private readonly List<string> reads = new();

    public void Dispose() => mods.Dispose();

    private static Task<DanceIndexPass?> Sync(Func<DanceIndexPass?> f) => Task.FromResult(f());

    private ModReadResult Counting(string root, string dir, CancellationToken ct)
    {
        reads.Add(dir);
        return ModReader.Read(root, dir, ct);
    }

    internal sealed class MemoryFile : IDanceIndexFile
    {
        public DanceIndex? Saved;
        public int Saves;
        public Exception? Throw;
        public DanceIndex? Load() => Saved;
        public void Save(DanceIndex index)
        {
            if (Throw != null) throw Throw;
            Saved = index;
            Saves++;
        }
    }

    private TimeSpan now;

    private DanceIndexStore Store(IDanceIndexFile? file = null, Func<Func<DanceIndexPass?>, Task<DanceIndexPass?>>? run = null) =>
        new(log, file ?? new MemoryFile(), run ?? Sync, read: Counting, now: () => now);

    private void Dances(string dir, params string[] names) =>
        mods.V4(dir, dir + " mod", Group("Dances", names.Select(n => DanceOption(n)).Prepend(Off()).ToArray()));

    private string[] Dirs(params string[] d) => d;

    private void Run(DanceIndexStore s, IEnumerable<string> dirs, bool force = false, IEnumerable<string>? reread = null)
    {
        s.Request(mods.Root, dirs, force, reread);
        s.Poll();
    }

    [Fact] // [AC-cue-all-dances-4]
    public void SecondPass_ReusesUnchanged_ReadsOnlyChangedAndNew()
    {
        Dances("A", "One");
        Dances("B", "Two");
        mods.V4("C", "No dances", Group("Fog", Off(), VfxOption("Red")));
        var s = Store();
        Run(s, Dirs("A", "B", "C"));
        Assert.Equal(new[] { "A", "B", "C" }, reads);
        Assert.Equal(new[] { "A", "B" }, s.Current.DanceMods.Select(m => m.Directory));
        Assert.Equal(3, s.Current.Mods.Count);   // C is kept (no dances) so it isn't read again

        reads.Clear();
        Dances("B", "Two", "Three");   // changed length
        Dances("D", "Four");           // new
        Run(s, Dirs("A", "B", "C", "D"));
        Assert.Equal(new[] { "B", "D" }, reads);
        Assert.Equal(new[] { "Two", "Three" }, s.Current.Find("B")!.Groups[0].Options);
    }

    [Fact] // [AC-cue-all-dances-4]
    public void NewSession_LoadsDisk_NoReadsWhenStampsMatch()
    {
        Dances("A", "One");
        var path = Path.Combine(mods.Root, "cfg", "dance-index.json");
        var first = Store(new DanceIndexFile(path));
        Run(first, Dirs("A"));
        Assert.True(File.Exists(path));
        reads.Clear();

        var deferred = new Deferred();
        var second = new DanceIndexStore(log, new DanceIndexFile(path), deferred.Run, read: Counting);
        second.Request(mods.Root, Dirs("A"));
        second.Poll();
        // The saved list publishes before any stat or read.
        deferred.Finish(0);
        Assert.True(second.Poll());
        Assert.True(second.Ready);
        Assert.Equal("One", second.Current.DanceMods.Single().Groups[0].Options.Single());
        Assert.Empty(reads);
        Assert.True(second.Busy);
        deferred.Finish(1);
        second.Poll();
        Assert.Empty(reads);
        Assert.False(second.Busy);
    }

    [Fact] // [AC-cue-all-dances-4]
    public void SavesOnlyWhenChanged()
    {
        Dances("A", "One");
        var file = new MemoryFile();
        var s = Store(file);
        Run(s, Dirs("A"));
        Assert.Equal(1, file.Saves);
        Run(s, Dirs("A"));
        Assert.Equal(1, file.Saves);
        Dances("A", "One", "Two");
        Run(s, Dirs("A"));
        Assert.Equal(2, file.Saves);
    }

    [Fact] // [AC-cue-all-dances-5]
    public void Force_RereadsEveryMod()
    {
        Dances("A", "One");
        Dances("B", "Two");
        var s = Store();
        Run(s, Dirs("A", "B"));
        reads.Clear();
        Run(s, Dirs("A", "B"), force: true);
        Assert.Equal(new[] { "A", "B" }, reads);
    }

    [Fact] // [AC-cue-all-dances-5] [EDGE-cue-all-dances-34]
    public void RereadDirs_ReadEvenWhenStampEqual()
    {
        Dances("A", "One");
        Dances("B", "Two");
        var s = Store();
        Run(s, Dirs("A", "B"));
        reads.Clear();
        Run(s, Dirs("A", "B"), reread: new[] { "B" });
        Assert.Equal(new[] { "B" }, reads);
    }

    [Fact] // [EDGE-cue-all-dances-35]
    public void CappedModFromDisk_NotRereadNextSession()
    {
        var options = Enumerable.Range(0, DanceIndex.Limits.MaxOptions + 3).Select(i => DanceOption("D" + i)).Prepend(Off()).ToArray();
        mods.V4("Big", "Big", Group("Dances", options));
        var path = Path.Combine(mods.Root, "cfg", "dance-index.json");
        Run(Store(new DanceIndexFile(path)), Dirs("Big"));
        reads.Clear();
        var next = Store(new DanceIndexFile(path));
        Run(next, Dirs("Big"));
        Assert.Empty(reads);
        Assert.Equal(DanceIndex.Limits.MaxOptions, next.Current.Find("Big")!.Groups[0].Options.Count);
    }

    [Fact] // [EDGE-cue-all-dances-4]
    public void RootChanged_DiscardsCache()
    {
        Dances("A", "One");
        var file = new MemoryFile { Saved = new DanceIndex("D:\\other", new[] { DanceIndexFileTests.Mod("A", ("Dances", new[] { "Stale" })) }) };
        var s = Store(file);
        Run(s, Dirs("A"));
        Assert.Equal(new[] { "A" }, reads);
        Assert.Equal(mods.Root, s.Current.Root);
        Assert.Equal("One", s.Current.Find("A")!.Groups[0].Options.Single());
    }

    [Fact] // [AC-cue-all-dances-5][EDGE-cue-all-dances-34]
    public void FailedPass_KeepsForceAndRereads_ForTheNextRequest()
    {
        Dances("A", "One");
        Dances("B", "Two");
        int runs = 0;
        var s = new DanceIndexStore(log, new MemoryFile(), f => ++runs == 3 ? Task.FromException<DanceIndexPass?>(new IOException("disk")) : Task.FromResult(f()),
                                    read: Counting);
        Run(s, Dirs("A", "B"));
        reads.Clear();
        s.Request(mods.Root, Dirs("A", "B"), force: true);
        s.Poll();   // fails
        Assert.True(s.TakeFailed());
        s.Request(mods.Root, Dirs("A", "B"));   // the retry: a plain request
        s.Poll();
        Assert.Equal(new[] { "A", "B" }, reads.Order());   // still forced

        // A failed pass's named re-reads too (stamps unchanged, so only a re-read reads A).
        reads.Clear();
        runs = 2;   // the next run fails
        s.Request(mods.Root, Dirs("A", "B"), reread: new[] { "A" });
        s.Poll();
        Assert.True(s.TakeFailed());
        Assert.Empty(reads);
        s.Request(mods.Root, Dirs("A", "B"));
        s.Poll();
        Assert.Equal(new[] { "A" }, reads);
    }

    [Fact] // [EDGE-cue-all-dances-4]
    public void RootChanged_SavedListNeverPublished()
    {
        Dances("A", "One");
        var file = new MemoryFile { Saved = new DanceIndex("D:\\other", new[] { DanceIndexFileTests.Mod("A", ("Dances", new[] { "Stale" })) }) };
        var d = new Deferred();
        var s = new DanceIndexStore(log, file, d.Run, read: Counting);
        s.Request(mods.Root, Dirs("A"));
        s.Poll();
        d.Finish(0);   // the saved list, under another root
        s.Poll();
        Assert.False(s.Ready);
        Assert.Null(s.Current.Find("A"));
        d.Finish(1);
        Assert.True(s.Poll());
        Assert.Equal("One", s.Current.Find("A")!.Groups[0].Options.Single());
    }

    [Fact] // [EDGE-cue-all-dances-5]
    public void ModsNotInList_Dropped_NewDirRead()
    {
        Dances("Old", "One");
        var s = Store();
        Run(s, Dirs("Old"));
        Directory.Move(Path.Combine(mods.Root, "Old"), Path.Combine(mods.Root, "New"));
        reads.Clear();
        Run(s, Dirs("New"));
        Assert.Equal(new[] { "New" }, reads);
        Assert.Null(s.Current.Find("Old"));
        Assert.NotNull(s.Current.Find("New"));
        Assert.False(s.Reads.ContainsKey("Old"));
        Assert.True(s.Reads.ContainsKey("New"));
    }

    [Fact] // [EDGE-cue-all-dances-5] review: a mod edited to have no dances drops its read
    public void ModNowWithoutDances_ReadDropped()
    {
        Dances("A", "One");
        var s = Store();
        Run(s, Dirs("A"));
        Assert.True(s.Reads.ContainsKey("A"));
        mods.V4("A", "A mod", Group("Fog", Off(), VfxOption("Red"), VfxOption("Blue")));
        Run(s, Dirs("A"), reread: new[] { "A" });
        Assert.False(s.Reads.ContainsKey("A"));
    }

    [Fact] // [EDGE-cue-all-dances-6]
    public void SaveThrows_KeepsMemory_WarnsOncePerMinute_RetriesNextChangedPass()
    {
        Dances("A", "One");
        var file = new MemoryFile { Throw = new IOException("locked") };
        var s = Store(file);
        Run(s, Dirs("A"));
        Assert.NotNull(s.Current.Find("A"));
        Assert.Single(log.Lines, l => l.Level == "Warning");

        Dances("A", "One", "Two");
        Run(s, Dirs("A"));
        Assert.Single(log.Lines, l => l.Level == "Warning");   // within the minute

        now += TimeSpan.FromMinutes(2);
        file.Throw = null;
        Dances("A", "One", "Two", "Three");
        Run(s, Dirs("A"));
        Assert.Equal(1, file.Saves);
        Assert.Equal(3, file.Saved!.Find("A")!.Groups[0].Options.Count);
    }

    /// <summary>A runner that holds each pass until the test runs it.</summary>
    private sealed class Deferred
    {
        public readonly List<(Func<DanceIndexPass?> Pass, TaskCompletionSource<DanceIndexPass?> Done)> Passes = new();

        public Task<DanceIndexPass?> Run(Func<DanceIndexPass?> f)
        {
            var tcs = new TaskCompletionSource<DanceIndexPass?>();
            Passes.Add((f, tcs));
            return tcs.Task;
        }

        public void Finish(int i) => Passes[i].Done.SetResult(Passes[i].Pass());
    }

    [Fact] // [EDGE-cue-all-dances-7]
    public void RequestWhileRunning_CancelsStale_NeverPublishesOrSaves()
    {
        Dances("A", "One");
        var file = new MemoryFile();
        var d = new Deferred();
        var s = new DanceIndexStore(log, file, d.Run, read: Counting);
        s.Request(mods.Root, Dirs("A"));
        s.Poll();
        d.Finish(0);   // the (empty) saved list
        s.Poll();
        Assert.Equal(2, d.Passes.Count);

        s.Request(mods.Root, Dirs("A"), reread: new[] { "A" });   // cancels pass 1
        d.Finish(1);
        Assert.False(s.Poll());
        Assert.Equal(0, file.Saves);
        Assert.Null(s.Current.Find("A"));
        Assert.Equal(3, d.Passes.Count);   // the queued one started
        d.Finish(2);
        Assert.True(s.Poll());
        Assert.NotNull(s.Current.Find("A"));
        Assert.Equal(1, file.Saves);

        var t = s.Cancel();
        Assert.Null(t);
    }

    [Fact] // [EDGE-cue-all-dances-9]
    public void UnreadableMod_StoredEmpty_NotRereadUntilStampOrEvent()
    {
        mods.WriteFile("Bad", "meta.json", "{ broken");
        var s = Store();
        Run(s, Dirs("Bad"));
        Assert.NotNull(s.Current.Find("Bad"));
        Assert.Empty(s.Current.Find("Bad")!.Groups);
        reads.Clear();
        Run(s, Dirs("Bad"));
        Assert.Empty(reads);
        Run(s, Dirs("Bad"), reread: new[] { "Bad" });
        Assert.Equal(new[] { "Bad" }, reads);
        reads.Clear();
        mods.WriteFile("Bad", "meta.json", "{ still broken, longer");
        Run(s, Dirs("Bad"));
        Assert.Equal(new[] { "Bad" }, reads);
    }

    [Fact] // [EDGE-cue-all-dances-36]
    public void Pass_LogsCountsOnly_NoProblemsNamesOrDirs()
    {
        Dances("Secret Folder", "Private Dance");
        mods.WriteFile("Broken Secret", "meta.json", "{ broken");
        Run(Store(), Dirs("Secret Folder", "Broken Secret"));
        Assert.NotEmpty(log.Lines);
        foreach (var (_, text) in log.Lines)
        {
            Assert.DoesNotContain("Secret", text);
            Assert.DoesNotContain("Private", text);
            Assert.DoesNotContain(mods.Root, text);
        }
        Assert.Contains(log.Lines, l => l.Text.Contains("Dances: 1 in 1 mods (read 2, kept 0)"));
    }
}
