using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class SeekFileStoreTests : IDisposable
{
    private readonly ModFixtures mods = new();
    private readonly string cutDir;
    private readonly FakeLog log = new();

    public SeekFileStoreTests() => cutDir = Path.Combine(mods.Root, "..", Path.GetFileName(mods.Root) + "-cuts");

    public void Dispose()
    {
        mods.Dispose();
        try { Directory.Delete(cutDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private SeekFileStore Store(long max = SeekFileStore.MaxSourceBytes, bool root = true) =>
        new(() => root ? mods.Root : null, cutDir, log, max);

    private string WriteScd(string modDir, string relative, ScdFixture f)
    {
        string path = Path.Combine(mods.Root, modDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, f.Data);
        return path;
    }

    private static Song SongOf(string modDir, params (string GamePath, string Source)[] files) =>
        new(new SongKey(modDir, "G", "S (00:00:02)"), modDir, SongNameParser.Parse("S (00:00:02)"),
            files.Select(f => f.GamePath).ToArray(), SongFlag.None, files.ToDictionary(f => f.GamePath, f => f.Source));

    private static readonly ScdFixture Fixture = ScdFixtures.Build(new ScdSpec());

    private string[] CutFiles() => Directory.Exists(cutDir) ? Directory.GetFiles(cutDir) : [];

    [Fact] // [AC-song-seek-1][AC-song-seek-4]
    public void SeekFileStore_Cut_WritesTheCutUnderTheCutFolder_ModFolderUnchanged()
    {
        string src = WriteScd("Muzik", "Nov 28, 2026\\A.scd", Fixture);
        var before = File.ReadAllBytes(src);
        var store = Store();
        var cut = store.Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "Nov 28, 2026\\A.scd")), TimeSpan.FromSeconds(1.05));
        Assert.True(cut.Ok);
        Assert.Equal(SeekFailure.None, cut.Failure);
        Assert.Equal(TimeSpan.FromSeconds(1.0), cut.Start);
        string written = Assert.Single(cut.Files).Value;
        Assert.Equal("sound/bpmsolona.scd", cut.Files.Keys.Single());
        Assert.True(Path.IsPathRooted(written));
        Assert.Equal(Path.GetFullPath(cutDir), Path.GetDirectoryName(Path.GetFullPath(written)));
        Assert.Matches(@"^seek-[0-9a-f]{32}\.scd$", Path.GetFileName(written));
        Assert.Equal(ScdCutter.Cut(before, TimeSpan.FromSeconds(1.05)).Data, File.ReadAllBytes(written));
        Assert.Equal(before, File.ReadAllBytes(src));   // the mod's file is never written
        Assert.Single(Directory.GetFiles(Path.Combine(mods.Root, "Muzik"), "*", SearchOption.AllDirectories));
    }

    [Fact] // [EDGE-song-seek-43]
    public void SeekFileStore_Cut_UsesResolvedSongsModFolderAndSongFiles()
    {
        WriteScd("Moved", "new.scd", Fixture);
        var cut = Store().Cut(SongOf("Moved", ("sound/bpmsolona.scd", "new.scd")), TimeSpan.FromSeconds(0.5));
        Assert.True(cut.Ok);
    }

    [Fact] // [EDGE-song-seek-11]
    public void SeekFileStore_MissingLockedNoRootOver64MB_ReadFailed()
    {
        var song = SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd"));
        Assert.Equal(SeekFailure.ReadFailed, Store().Cut(song, TimeSpan.FromSeconds(1)).Failure);   // missing

        string src = WriteScd("Muzik", "a.scd", Fixture);
        using (new FileStream(src, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(SeekFailure.ReadFailed, Store().Cut(song, TimeSpan.FromSeconds(1)).Failure);   // locked

        Assert.Equal(SeekFailure.ReadFailed, Store(root: false).Cut(song, TimeSpan.FromSeconds(1)).Failure);   // no mod root
        Assert.Equal(SeekFailure.ReadFailed, Store(max: Fixture.Data.Length - 1).Cut(song, TimeSpan.FromSeconds(1)).Failure);   // too large
        Assert.Equal(64L * 1024 * 1024, SeekFileStore.MaxSourceBytes);

        var noFiles = new Song(song.Key, "Muzik", song.Parsed, song.GamePaths, SongFlag.None);
        Assert.Equal(SeekFailure.ReadFailed, Store().Cut(noFiles, TimeSpan.FromSeconds(1)).Failure);
        Assert.Empty(CutFiles());
    }

    [Fact] // [AC-song-seek-5][EDGE-song-seek-3][EDGE-song-seek-9]
    public void SeekFileStore_UnsupportedAndPastEnd_Mapped()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var bad = ScdFixtures.Build(new ScdSpec { Codec = 12 });
        WriteScd("Muzik", "b.scd", bad);
        Assert.Equal(SeekFailure.PastEnd, Store().Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd")), TimeSpan.FromSeconds(9)).Failure);
        Assert.Equal(SeekFailure.Unsupported, Store().Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "b.scd")), TimeSpan.FromSeconds(1)).Failure);
        Assert.Empty(CutFiles());
    }

    [Theory] // [EDGE-song-seek-12]
    [InlineData("..\\outside.scd")]
    [InlineData("../outside.scd")]
    [InlineData("sub\\..\\..\\outside.scd")]
    [InlineData("C:\\outside.scd")]
    [InlineData("\\\\server\\share\\outside.scd")]
    [InlineData("/outside.scd")]
    [InlineData("\\outside.scd")]
    public void SeekFileStore_SourceEscapingModFolder_RefusedWithoutOpening(string source)
    {
        Directory.CreateDirectory(Path.Combine(mods.Root, "Muzik"));
        File.WriteAllBytes(Path.Combine(mods.Root, "outside.scd"), Fixture.Data);   // a real file where "..\" leads
        var cut = Store().Cut(SongOf("Muzik", ("sound/bpmsolona.scd", source)), TimeSpan.FromSeconds(1));
        Assert.False(cut.Ok);
        Assert.Equal(SeekFailure.ReadFailed, cut.Failure);
        Assert.Empty(CutFiles());
    }

    [Fact] // [EDGE-song-seek-12]
    public void SeekFileStore_SourceThroughJunction_Refused()
    {
        // a junction inside the mod folder pointing outside it: the path text stays inside, the file doesn't
        string outside = Path.Combine(mods.Root, "..", Path.GetFileName(mods.Root) + "-outside");
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllBytes(Path.Combine(outside, "secret.scd"), Fixture.Data);
            string link = Path.Combine(mods.Root, "Muzik", "link");
            Directory.CreateDirectory(Path.Combine(mods.Root, "Muzik"));
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetFullPath(outside)}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            p.WaitForExit();
            Assert.True(Directory.Exists(link), "mklink /J failed");
            var cut = Store().Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "link\\secret.scd")), TimeSpan.FromSeconds(1));
            Assert.False(cut.Ok);
            Assert.Equal(SeekFailure.ReadFailed, cut.Failure);
            Assert.Empty(CutFiles());
            Directory.Delete(link);   // the junction only, not its target
        }
        finally { Directory.Delete(outside, recursive: true); }
    }

    [Fact] // [EDGE-song-seek-26]
    public void SeekFileStore_WriteFails_NoEndlessRetry()
    {
        WriteScd("Muzik", "A.scd", Fixture);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cutDir))!);
        File.WriteAllText(cutDir, "a file where the cut folder should be");
        try
        {
            var store = Store();
            var cut = store.Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "A.scd")), TimeSpan.FromSeconds(1));
            Assert.False(cut.Ok);
            int lines = log.Lines.Count;
            store.KeepOnly(null);
            store.KeepOnly(null);
            Assert.Equal(lines, log.Lines.Count);   // nothing left to retry, nothing logged
        }
        finally { File.Delete(cutDir); }
    }

    [Fact] // [EDGE-song-seek-12]
    public void SeekFileStore_ModFolderEscapingModRoot_Refused()
    {
        File.WriteAllBytes(Path.Combine(mods.Root, "a.scd"), Fixture.Data);
        var cut = Store().Cut(SongOf("..", ("sound/bpmsolona.scd", Path.GetFileName(mods.Root) + "\\a.scd")), TimeSpan.FromSeconds(1));
        Assert.Equal(SeekFailure.ReadFailed, cut.Failure);
    }

    [Fact] // [EDGE-song-seek-13]
    public void SeekFileStore_SameSourceOneFile_DistinctSourcesEachCut_AnyFailureDeletesAll()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        WriteScd("Muzik", "b.scd", ScdFixtures.Build(new ScdSpec { Seed = 9 }));
        var store = Store();

        var same = store.Cut(SongOf("Muzik", ("sound/one.scd", "a.scd"), ("sound/two.scd", "a.scd")), TimeSpan.FromSeconds(1));
        Assert.True(same.Ok);
        Assert.Single(same.Files.Values.Distinct());
        Assert.Equal(2, same.Files.Count);

        var distinct = store.Cut(SongOf("Muzik", ("sound/one.scd", "a.scd"), ("sound/two.scd", "b.scd")), TimeSpan.FromSeconds(1));
        Assert.True(distinct.Ok);
        Assert.Equal(2, distinct.Files.Values.Distinct().Count());
        Assert.Equal(3, CutFiles().Length);

        var oneMissing = store.Cut(SongOf("Muzik", ("sound/one.scd", "a.scd"), ("sound/two.scd", "missing.scd")), TimeSpan.FromSeconds(1));
        Assert.False(oneMissing.Ok);
        Assert.Empty(oneMissing.Files);
        Assert.Equal(3, CutFiles().Length);   // what this call wrote is gone; earlier cuts stay
    }

    [Fact] // [EDGE-song-seek-35]
    public void SeekFileStore_EachCutUniqueName()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var store = Store();
        var song = SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd"));
        var names = Enumerable.Range(0, 5).Select(_ => store.Cut(song, TimeSpan.FromSeconds(1)).Files.Values.Single()).ToList();
        Assert.Equal(5, names.Distinct().Count());
    }

    [Fact] // [EDGE-song-seek-40][EDGE-song-seek-46]
    public void SeekFileStore_KeepOnly_DeletesAllButTheCurrentCut_DiscardDeletesOne_DeleteAllDeletesAll()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var store = Store();
        var song = SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd"));
        var a = store.Cut(song, TimeSpan.FromSeconds(0.5));
        var b = store.Cut(song, TimeSpan.FromSeconds(1.0));
        var c = store.Cut(song, TimeSpan.FromSeconds(1.5));
        store.Discard(c);
        Assert.False(File.Exists(c.Files.Values.Single()));
        store.KeepOnly(b);
        Assert.Equal(new[] { b.Files.Values.Single() }, CutFiles().Select(Path.GetFullPath));
        Assert.False(File.Exists(a.Files.Values.Single()));
        store.KeepOnly(null);
        Assert.Empty(CutFiles());
        var d = store.Cut(song, TimeSpan.FromSeconds(0.5));
        store.DeleteAll();
        Assert.False(File.Exists(d.Files.Values.Single()));
    }

    [Fact] // [EDGE-song-seek-26]
    public void SeekFileStore_DeleteInUse_RetriedLater_NoThrow()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var store = Store();
        var cut = store.Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd")), TimeSpan.FromSeconds(1));
        string file = cut.Files.Values.Single();
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))   // no FileShare.Delete: the game holds it
        {
            store.KeepOnly(null);
            store.DeleteAll();
            Assert.True(File.Exists(file));
        }
        store.KeepOnly(null);   // tried again, now it goes
        Assert.False(File.Exists(file));
    }

    [Fact] // [EDGE-song-seek-27][EDGE-song-seek-44][AC-song-seek-4]
    public void SeekFileStore_StartupSweepsOnlySeekScd()
    {
        Directory.CreateDirectory(cutDir);
        File.WriteAllBytes(Path.Combine(cutDir, "seek-0123.scd"), [1]);
        File.WriteAllBytes(Path.Combine(cutDir, "other.scd"), [1]);
        File.WriteAllBytes(Path.Combine(cutDir, "seek-0123.txt"), [1]);
        _ = Store();
        Assert.Equal(new[] { "other.scd", "seek-0123.txt" }, CutFiles().Select(Path.GetFileName).Order());

        // a missing folder is fine
        Directory.Delete(cutDir, recursive: true);
        _ = Store();
    }

    [Fact] // [AC-song-seek-6][EDGE-song-seek-32]
    public void SeekFileStore_LogLines_NoPaths()
    {
        string src = WriteScd("Muzik", "a.scd", Fixture);
        var store = Store();
        var song = SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd"));
        var cut = store.Cut(song, TimeSpan.FromSeconds(1));
        using (new FileStream(src, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            store.Cut(song, TimeSpan.FromSeconds(1));
        using (new FileStream(cut.Files.Values.Single(), FileMode.Open, FileAccess.Read, FileShare.Read))
            store.KeepOnly(null);
        store.Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "missing.scd")), TimeSpan.FromSeconds(1));
        Assert.NotEmpty(log.Lines);
        string root = Path.GetFullPath(Path.Combine(mods.Root, ".."));
        foreach (var (_, text) in log.Lines)
        {
            Assert.DoesNotContain(root, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetFileName(mods.Root), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("seek-", text);
            Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
