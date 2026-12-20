using System.Buffers.Binary;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using static PicklesPlayback.Tests.SongTagsTests;
using static PicklesPlayback.Tests.Support.OggTagFixtures;

namespace PicklesPlayback.Tests;

/// <summary>The background tag pass and its bounded file reads (docs/design/song-tags.md).</summary>
public class SongTagStoreTests : IDisposable
{
    private readonly ModFixtures mods = new();
    private readonly FakeLog log = new();
    private readonly List<string> reads = new();

    public void Dispose() => mods.Dispose();

    private static Task<SongTagIndex?> Sync(Func<SongTagIndex?> f) => Task.FromResult(f());

    private SongTagFileResult Counting(string path)
    {
        reads.Add(path);
        return SongTagFile.Read(path);
    }

    private SongTagStore Store(Func<Func<SongTagIndex?>, Task<SongTagIndex?>>? run = null,
                               Func<string, (long, DateTime)?>? stat = null, Func<string, SongTagFileResult>? read = null) =>
        new(log, run ?? Sync, stat, read ?? Counting);

    private SongLibrary Library(params (string Option, string File)[] songs) =>
        Lib(Mod("M", G("M", "P", songs.Select(s => T(s.Option, s.File)).Prepend(OffOpt()).ToArray())));

    private string Write(string file, params string[] entries) => mods.WriteBytes("M", file, ToneScd(ScdLayout.A, entries));

    /// <summary>A runner that holds each pass until the test runs it.</summary>
    private sealed class Deferred
    {
        public readonly List<(Func<SongTagIndex?> Pass, TaskCompletionSource<SongTagIndex?> Done)> Passes = new();

        public Task<SongTagIndex?> Run(Func<SongTagIndex?> f)
        {
            var tcs = new TaskCompletionSource<SongTagIndex?>();
            Passes.Add((f, tcs));
            return tcs.Task;
        }

        public void Finish(int i) => Passes[i].Done.SetResult(Passes[i].Pass());
    }

    [Fact] // [AC-song-tags-8]
    public void Request_RunsOnInjectedRunner_NoReadUntilRunnerRuns()
    {
        Write("a.scd", "TITLE=A");
        var lib = Library(("a", "a.scd"));
        var d = new Deferred();
        var store = Store(d.Run);
        store.Request(mods.Root, lib);
        Assert.Empty(d.Passes);   // Request starts nothing
        Assert.False(store.Poll());
        Assert.Single(d.Passes);
        Assert.Empty(reads);      // started, not run: no IO on this thread
        Assert.False(store.Poll());
        d.Finish(0);
        Assert.Single(reads);
        Assert.True(store.Poll());
        Assert.Equal("A", lib.WithTags(store.Current).Songs[0].Parsed.Primary);

        var sync = Store();
        sync.Request(mods.Root, lib);
        Assert.True(sync.Poll());   // a synchronous runner: started and published in one Poll
        Assert.Equal(1, sync.Current.Count);
    }

    [Fact] // [AC-song-tags-8]
    public void DefaultRunner_ReadsOffTheCallingThread_PollNeverWaits()
    {
        Write("a.scd", "TITLE=A");
        using var gate = new ManualResetEventSlim(false);
        int readThread = -1;
        var store = new SongTagStore(log, read: p =>
        {
            readThread = Environment.CurrentManagedThreadId;
            gate.Wait(TimeSpan.FromSeconds(10));
            return SongTagFile.Read(p);
        });   // the production runner
        store.Request(mods.Root, Library(("a", "a.scd")));
        Assert.False(store.Poll());   // returns at once while the read is held
        Assert.False(store.Poll());
        Assert.NotNull(store.Running);
        gate.Set();
        Assert.True(store.Running!.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(store.Poll());
        Assert.NotEqual(Environment.CurrentManagedThreadId, readThread);
        Assert.Equal(1, store.Current.Count);
    }

    [Fact] // [AC-song-tags-8][EDGE-song-tags-25]
    public void RunnerThatCantStart_OrFaultedPass_PublishesNothing_LogsTypeOnly()
    {
        Write("a.scd", "TITLE=A");
        var lib = Library(("a", "a.scd"));
        var cant = Store(run: _ => throw new InvalidOperationException("no scheduler"));
        cant.Request(mods.Root, lib);
        Assert.False(cant.Poll());
        Assert.Equal(0, cant.Current.Count);
        var faulted = Store(run: _ => Task.FromException<SongTagIndex?>(new InvalidDataException("C:\\secret\\path")));
        faulted.Request(mods.Root, lib);
        Assert.False(faulted.Poll());
        Assert.Equal("[Pickles] Song tags: the pass failed (InvalidDataException).", log.Lines[^1].Text);
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("secret"));
        faulted.Request(mods.Root, lib);   // a later request still runs (and fails the same way here)
        faulted.Poll();
        Assert.Equal(2, log.Lines.Count(l => l.Text.Contains("the pass failed")));
    }

    [Fact] // [EDGE-song-tags-8]
    public void SongTagFile_Read_EmptyFile_NoTags()
    {
        var r = SongTagFile.Read(mods.WriteBytes("M", "empty.scd", []));
        Assert.Equal((VorbisReadOutcome.NoTags, 0, false), (r.Outcome, r.BytesRead, r.Grown));
        Assert.Null(r.Tags);
    }

    [Fact] // [AC-song-tags-8][EDGE-song-tags-20]
    public void UnchangedFile_NotReadAgain_ChangedSizeOrMtime_ReRead()
    {
        string a = Write("a.scd", "TITLE=Old");
        Write("b.scd", "TITLE=B");
        var lib = Library(("a", "a.scd"), ("b", "b.scd"));
        var store = Store();
        store.Request(mods.Root, lib);
        store.Poll();
        Assert.Equal(2, reads.Count);
        store.Request(mods.Root, lib);
        Assert.False(store.Poll());   // same tags: nothing new published
        Assert.Equal(2, reads.Count);   // unchanged: not read again

        var mtime = File.GetLastWriteTimeUtc(a);
        Write("a.scd", "TITLE=New and much longer");   // another size (SCDs pad to 16)
        File.SetLastWriteTimeUtc(a, mtime);
        store.Request(mods.Root, lib);
        Assert.True(store.Poll());
        Assert.Equal(3, reads.Count);
        Assert.Equal("New and much longer", lib.WithTags(store.Current).Songs[0].Parsed.Primary);

        var bytes = File.ReadAllBytes(a);
        bytes = ToneScd(ScdLayout.A, "TITLE=Neu!");   // same size, new time
        File.WriteAllBytes(a, bytes);
        File.SetLastWriteTimeUtc(a, mtime.AddMinutes(5));
        store.Request(mods.Root, lib);
        Assert.True(store.Poll());
        Assert.Equal(4, reads.Count);
        Assert.Equal("Neu!", lib.WithTags(store.Current).Songs[0].Parsed.Primary);
    }

    [Fact] // [AC-song-tags-8]
    public void Pass_LogsOneDebugLineOfCounts_NoPathsOrNames()
    {
        Write("a.scd", "TITLE=Secret Title", "ARTIST=Secret Artist");
        Write("b.scd", "ENCODER=x");
        mods.WriteBytes("M", "big.scd", Scd(CommentPacket([Picture(VorbisCommentReader.MaxHeaderBytes + 1000), "TITLE=x"])));
        var lib = Library(("a", "a.scd"), ("b", "b.scd"), ("big", "big.scd"), ("gone", "gone.scd"));
        var store = Store();
        store.Request(mods.Root, lib);
        store.Poll();
        var line = Assert.Single(log.Lines);
        Assert.Equal("Debug", line.Level);
        Assert.Equal("[Pickles] Song tags: 4 files, 1 tagged, 3 read, 0 reused, 2 without tags, 1 over the size cap, 1 needed a longer read, 0 read errors.", line.Text);
        store.Request(mods.Root, lib);
        store.Poll();
        Assert.Equal("[Pickles] Song tags: 4 files, 1 tagged, 0 read, 3 reused, 2 without tags, 1 over the size cap, 0 needed a longer read, 0 read errors.", log.Lines[^1].Text);
        foreach (var (_, text) in log.Lines)
            foreach (var bad in new[] { mods.Root, "a.scd", "Secret", "Muzik", "M name" })
                Assert.DoesNotContain(bad, text);
    }

    [Fact] // [AC-song-tags-8]
    public void Store_WritesNothing_NoNewSetting()
    {
        Write("a.scd", "TITLE=A");
        Write("b.scd", "TITLE=B");
        string Snapshot() => string.Join("\n", Directory.GetFiles(mods.Root, "*", SearchOption.AllDirectories).Order()
            .Select(f => f + "|" + new FileInfo(f).Length + "|" + File.GetLastWriteTimeUtc(f).Ticks));
        string before = Snapshot();
        var store = new SongTagStore(log, Sync);   // the real reader and stat
        var lib = Library(("a", "a.scd"), ("b", "b.scd"));
        for (int i = 0; i < 3; i++) { store.Request(mods.Root, lib); store.Poll(); }
        Assert.Equal(2, store.Current.Count);
        Assert.Equal(before, Snapshot());
        foreach (var file in new[] { "Library/SongTagStore.cs", "Library/SongTags.cs", "Audio/VorbisCommentReader.cs" })
        {
            string src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file));
            foreach (var bad in new[] { "Configuration", "SaveConfig", "save(", "File.Write", "FileMode.Create", "FileAccess.Write", "FileMode.Append" })
                Assert.DoesNotContain(bad, src);
        }
    }

    [Fact] // [EDGE-song-tags-13]
    public void MissingOrOutsideModOrNoSongFiles_NoTags_NoRead()
    {
        mods.WriteBytes("Other", "x.scd", ToneScd(ScdLayout.A, "TITLE=Outside"));
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), T("missing", "nope.scd"), T("climb", "..\\Other\\x.scd"), T("rooted", "C:\\x.scd"),
                                           new OptionInfo("no files", new[] { "sound/bpmsolona.scd" }))));
        var store = Store();
        store.Request(mods.Root, lib);
        store.Poll();
        Assert.Empty(reads);
        Assert.Equal(0, store.Current.Count);
        Assert.All(lib.WithTags(store.Current).Songs, s => Assert.Null(s.Parsed.Tags));
    }

    [Fact] // [EDGE-song-tags-13][EDGE-song-tags-27]
    public void DeletedFile_LosesItsTags_NoCarryForward()
    {
        string path = Write("a.scd", "TITLE=Gone Soon");
        var lib = Library(("a", "a.scd"));
        var store = Store();
        store.Request(mods.Root, lib);
        store.Poll();
        Assert.Equal("Gone Soon", lib.WithTags(store.Current).Songs[0].Parsed.Tags!.Title);
        File.Delete(path);
        store.Request(mods.Root, lib);
        Assert.True(store.Poll());
        Assert.Equal(0, store.Current.Count);
        Assert.Null(lib.WithTags(store.Current).Songs[0].Parsed.Tags);   // a missing file is not an IO error: nothing kept
        Assert.Contains("1 files, 0 tagged, 0 read, 0 reused, 1 without tags", log.Lines[^1].Text);
    }

    [Fact] // [EDGE-song-tags-21]
    public void SameFileTwoOptions_ReadOnce()
    {
        Write("a.scd", "TITLE=Shared");
        var lib = Library(("one", "a.scd"), ("two", "A.SCD"));
        var store = Store();
        store.Request(mods.Root, lib);
        store.Poll();
        Assert.Single(reads);
        Assert.All(lib.WithTags(store.Current).Songs, s => Assert.Equal("Shared", s.Parsed.Display));
    }

    [Fact] // [EDGE-song-tags-25]
    public void RequestWhileRunning_CancelsOld_OnlyNewestPublished()
    {
        Write("a.scd", "TITLE=Old");
        var d = new Deferred();
        var store = Store(d.Run);
        store.Request(mods.Root, Library(("a", "a.scd")));
        store.Poll();
        Write("b.scd", "TITLE=New");
        store.Request(mods.Root, Library(("b", "b.scd")));   // cancels the first
        Assert.False(store.Poll());   // the first still runs: the second waits
        Assert.Single(d.Passes);
        d.Finish(0);
        Assert.False(store.Poll());   // the stale pass publishes nothing; the queued one starts
        Assert.Equal(0, store.Current.Count);
        Assert.Equal(2, d.Passes.Count);
        d.Finish(1);
        Assert.True(store.Poll());
        Assert.Equal("New", Library(("b", "b.scd")).WithTags(store.Current).Songs[0].Parsed.Primary);
    }

    [Fact] // [EDGE-song-tags-26]
    public void Cancel_Terminal_ReturnsRunningTask_DropsQueued_NoLaterPass()
    {
        Write("a.scd", "TITLE=A");
        var lib = Library(("a", "a.scd"));
        var d = new Deferred();
        var store = Store(d.Run);
        store.Request(mods.Root, lib);
        store.Poll();
        store.Request(mods.Root, lib);   // queued behind the running one
        var task = store.Cancel();
        Assert.Same(d.Passes[0].Done.Task, task);
        d.Finish(0);
        Assert.False(store.Poll());
        Assert.Single(d.Passes);   // the queued request is gone
        store.Request(mods.Root, lib);
        Assert.False(store.Poll());
        Assert.Single(d.Passes);   // nothing starts again
        Assert.Equal(0, store.Current.Count);
        Assert.Empty(reads);       // the cancelled pass stopped before its first file
    }

    [Fact] // [EDGE-song-tags-27]
    public void IoErrorOnReadOrStat_CarriesPreviousTags_NoNewStamp_ReReadNextPass_CountedAsReadError()
    {
        Write("a.scd", "TITLE=Kept");
        var lib = Library(("a", "a.scd"));
        bool failRead = false, failStat = false;
        var store = Store(
            stat: p => failStat ? throw new IOException("sharing violation") : new FileInfo(p) is { Exists: true } f ? (f.Length, f.LastWriteTimeUtc) : null,
            read: p => failRead ? throw new IOException("locked") : Counting(p));
        store.Request(mods.Root, lib);
        store.Poll();
        Assert.Single(reads);

        Write("a.scd", "TITLE=Changed on disk");
        failRead = true;
        store.Request(mods.Root, lib);
        Assert.False(store.Poll());   // the old tags carried forward: nothing changed
        Assert.Equal("Kept", lib.WithTags(store.Current).Songs[0].Parsed.Primary);
        Assert.Contains("1 read errors", log.Lines[^1].Text);

        failRead = false;
        failStat = true;
        store.Request(mods.Root, lib);
        store.Poll();
        Assert.Equal("Kept", lib.WithTags(store.Current).Songs[0].Parsed.Primary);
        Assert.Contains("1 read errors", log.Lines[^1].Text);

        failStat = false;
        store.Request(mods.Root, lib);   // no new stamp was kept: read again now that it can be
        Assert.True(store.Poll());
        Assert.Equal(2, reads.Count);
        Assert.Equal("Changed on disk", lib.WithTags(store.Current).Songs[0].Parsed.Primary);

        // with no earlier tags, an IO error means none
        Write("b.scd", "TITLE=B");
        failRead = true;
        var lib2 = Library(("b", "b.scd"));
        store.Request(mods.Root, lib2);
        store.Poll();
        Assert.Null(lib2.WithTags(store.Current).Songs[0].Parsed.Tags);
    }

    [Fact] // [EDGE-song-tags-6]
    public void SongTagFile_Read_300KBCommentPacket_ReadsWellUnder2MB_Grown()
    {
        string path = mods.WriteBytes("M", "art.scd", ToneScd(ScdLayout.A, "ENCODER=x", Picture(300_000), "TITLE=After Art", "ARTIST=Cover"));
        var r = SongTagFile.Read(path);
        Assert.Equal(("After Art", "Cover"), (r.Tags!.Title, r.Tags.Artist));
        Assert.True(r.Grown);
        Assert.True(r.BytesRead < 512 * 1024, $"{r.BytesRead} bytes");
        var small = SongTagFile.Read(Write("s.scd", "TITLE=Small"));
        Assert.False(small.Grown);
    }

    [Fact] // [EDGE-song-tags-7]
    public void SongTagFile_Read_Over1MBHeader_OverCap_ReadBoundedByCap()
    {
        var scd = Scd(CommentPacket([Picture(VorbisCommentReader.MaxHeaderBytes + 50_000), "TITLE=Never"]));
        int oggStart = ScdEntry.Parse(scd, out _)!.OggStart;
        var r = SongTagFile.Read(mods.WriteBytes("M", "big.scd", scd));
        Assert.Equal(VorbisReadOutcome.OverCap, r.Outcome);
        Assert.Null(r.Tags);
        Assert.True(r.BytesRead <= oggStart + VorbisCommentReader.MaxHeaderBytes + VorbisCommentReader.MaxPageBytes, $"{r.BytesRead}");
        // A corrupt header that would need more than the ceiling: no tags, not "over the cap", one small read.
        var huge = ToneScd(ScdLayout.A, "TITLE=x");
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(0x60), 0x7FFF0000);
        var h = SongTagFile.Read(mods.WriteBytes("M", "huge.scd", huge));
        Assert.Equal(VorbisReadOutcome.NoTags, h.Outcome);
        Assert.False(h.Grown);
    }

    [Fact] // [EDGE-song-tags-7]
    public void SongTagFile_Read_PlainOggFullPages_ReadNeverPastCap()
    {
        var ogg = Stream(CommentPacket([Picture(VorbisCommentReader.MaxHeaderBytes + 100_000), "TITLE=Never"]));
        var r = SongTagFile.Read(mods.WriteBytes("M", "big.ogg", ogg));
        Assert.Equal(VorbisReadOutcome.OverCap, r.Outcome);
        Assert.True(r.BytesRead <= VorbisCommentReader.MaxHeaderBytes + VorbisCommentReader.MaxPageBytes, $"{r.BytesRead}");
    }

    [Fact] // [EDGE-song-tags-32]
    public void SongTagFile_Read_ExtradataPastFirstRead_GrowsAndFinds()
    {
        // A layout-A SCD whose seek table alone is ~100 KB, so the Ogg starts past the first read.
        var (scd, _, _) = ScdFixtures.Wrap(Retag(VorbisFixture.Ogg(), CommentPacket(["TITLE=Far", "ARTIST=Away"])), ScdLayout.A);
        int entry = (int)BinaryPrimitives.ReadUInt32LittleEndian(scd.AsSpan(0x60));
        int extra = (int)BinaryPrimitives.ReadUInt32LittleEndian(scd.AsSpan(entry + 24));
        var bigExtra = new byte[0x20 + 4 * 25_000];
        scd.AsSpan(entry + 0x20, extra).CopyTo(bigExtra);
        BinaryPrimitives.WriteUInt32LittleEndian(bigExtra.AsSpan(0x10), (uint)(bigExtra.Length - 0x20));
        var big = scd[..(entry + 0x20)].Concat(bigExtra).Concat(scd[(entry + 0x20 + extra)..]).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(big.AsSpan(entry + 24), (uint)bigExtra.Length);
        Assert.True(entry + 0x20 + bigExtra.Length > VorbisCommentReader.FirstReadBytes);
        var r = SongTagFile.Read(mods.WriteBytes("M", "far.scd", big));
        Assert.Equal(("Far", "Away"), (r.Tags!.Title, r.Tags.Artist));
        Assert.True(r.Grown);
    }

    [Fact] // [EDGE-song-tags-34]
    public void SongTagFile_Read_PooledBuffer_NeverLeaksPreviousFile()
    {
        var full = ToneScd(ScdLayout.A, Picture(350_000), "TITLE=Previous File");
        var first = SongTagFile.Read(mods.WriteBytes("M", "full.scd", full));
        Assert.Equal("Previous File", first.Tags!.Title);
        // The same bytes cut before the tags: the pooled buffer still holds the rest of the first file.
        var cut = full[..300_000];
        var second = SongTagFile.Read(mods.WriteBytes("M", "cut.scd", cut));
        Assert.Equal(VorbisReadOutcome.NoTags, second.Outcome);
        Assert.Null(second.Tags);
        Assert.Equal(cut.Length, second.BytesRead);
        string src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Library", "SongTagStore.cs"));
        Assert.Contains("VorbisCommentReader.TryRead(buffer.AsSpan(0, bytesRead)", src);
    }
}
