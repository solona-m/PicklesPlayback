using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class SeekFileStoreTests : IDisposable
{
    private readonly ModFixtures mods = new();
    private readonly string cutDir, legacyDir, outside;
    private readonly FakeLog log = new();

    public SeekFileStoreTests()
    {
        cutDir = Path.Combine(mods.Root, SeekFileStore.FolderName);
        legacyDir = Path.Combine(mods.Root + "-config", "seek");
        outside = mods.Root + "-outside";
    }

    public void Dispose()
    {
        mods.Dispose();
        foreach (var d in new[] { mods.Root + "-config", outside })
            try { Directory.Delete(d, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private SeekFileStore Store(long max = SeekFileStore.MaxSourceBytes, bool root = true) =>
        new(() => root ? mods.Root : null, legacyDir, log, max);

    internal static void Junction(string link, string target)
    {
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetFullPath(target)}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J failed");
    }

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
        WriteScd("Muzik", "short.scd", ScdFixtures.Build(new ScdSpec { AudioPages = 10 }));
        Assert.Equal(SeekFailure.PastEnd, Store().Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "short.scd")), TimeSpan.FromSeconds(9)).Failure);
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

    [Fact] // [EDGE-song-seek-26][EDGE-seek-sync-5]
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

    [Fact] // [EDGE-song-seek-27][EDGE-song-seek-44][AC-song-seek-4][AC-seek-sync-4]
    public void SeekFileStore_SweepLeftovers_DeletesSeekScdAndPart_RemovesFolderIfEmpty()
    {
        Directory.CreateDirectory(cutDir);
        File.WriteAllBytes(Path.Combine(cutDir, "seek-0123.scd"), [1]);
        File.WriteAllBytes(Path.Combine(cutDir, "seek-0456.part"), [1]);
        File.WriteAllBytes(Path.Combine(cutDir, "other.scd"), [1]);
        File.WriteAllBytes(Path.Combine(cutDir, "seek-0123.txt"), [1]);
        _ = Store();
        Assert.Equal(4, CutFiles().Length);   // the constructor makes no root call, so it can't sweep here
        Store().SweepLeftovers(mods.Root);
        Assert.Equal(new[] { "other.scd", "seek-0123.txt" }, CutFiles().Select(Path.GetFileName).Order());

        // only seek files: the folder goes too
        File.Delete(Path.Combine(cutDir, "other.scd"));
        File.Delete(Path.Combine(cutDir, "seek-0123.txt"));
        File.WriteAllBytes(Path.Combine(cutDir, "seek-0789.scd"), [1]);
        Store().SweepLeftovers(mods.Root);
        Assert.False(Directory.Exists(cutDir));

        // a missing folder is fine
        Store().SweepLeftovers(mods.Root);
        Assert.False(Directory.Exists(cutDir));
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

    // ------------------------------------------------------------------ seek-sync: cuts in the Penumbra mod folder

    private SeekCut CutA(SeekFileStore store, double at = 1) =>
        store.Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd")), TimeSpan.FromSeconds(at));

    [Theory] // [AC-seek-sync-1][EDGE-seek-sync-9]
    [InlineData("plain")]
    [InlineData("trailing")]
    [InlineData("slashes")]
    [InlineData("dotdot")]
    public void SeekFileStore_Cut_WritesUnderPenumbraRootCueCumberSeekFolder(string spelling)
    {
        WriteScd("Muzik", "a.scd", Fixture);
        string root = spelling switch
        {
            "trailing" => mods.Root + "\\",
            "slashes" => mods.Root.Replace('\\', '/'),           // not canonical: GetFullPath would change it
            "dotdot" => mods.Root + "\\Muzik\\..",
            _ => mods.Root,
        };
        var store = new SeekFileStore(() => root, null, log);
        var cut = CutA(store);
        Assert.True(cut.Ok);
        string written = cut.Files.Values.Single();
        Assert.StartsWith(root, written, StringComparison.OrdinalIgnoreCase);   // Penumbra's string form of its root
        Assert.Equal(Path.Combine(root, "Cue-cumber seek", Path.GetFileName(written)), written);
        Assert.True(Path.IsPathRooted(written));
        foreach (var skip in new[] { "\\bg\\", "\\bgcommon\\", "\\ui\\" })
            Assert.DoesNotContain(skip, written, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"^seek-[0-9a-f]{32}\.scd$", Path.GetFileName(written));
        Assert.Equal(ScdCutter.Cut(Fixture.Data, TimeSpan.FromSeconds(1)).Data, File.ReadAllBytes(written));
    }

    [Fact] // [AC-seek-sync-2]
    public void SeekFileStore_Cut_AddsNoModAndLeavesSongModUntouched()
    {
        string src = WriteScd("Muzik", "a.scd", Fixture);
        var before = File.ReadAllBytes(src);
        var rootEntries = Directory.GetFileSystemEntries(mods.Root).Select(Path.GetFileName).ToHashSet();
        var store = Store();
        var a = CutA(store, 0.5);
        var b = CutA(store, 1.0);
        Assert.All(CutFiles(), f => Assert.Matches(@"^seek-[0-9a-f]{32}\.scd$", Path.GetFileName(f)));   // no meta.json, no .part
        Assert.Equal(new[] { SeekFileStore.FolderName }, Directory.GetFileSystemEntries(mods.Root).Select(Path.GetFileName).Except(rootEntries));
        store.KeepOnly(b);
        store.DeleteAll();
        Assert.Equal(before, File.ReadAllBytes(src));
        Assert.Single(Directory.GetFiles(Path.Combine(mods.Root, "Muzik"), "*", SearchOption.AllDirectories));
        Assert.Equal(rootEntries, Directory.GetFileSystemEntries(mods.Root).Select(Path.GetFileName).ToHashSet());
        _ = a;
    }

    [Fact] // [AC-seek-sync-3]
    public void SeekFileStore_Cleanup_DeletesFilesAndRemovesEmptyFolder()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var store = Store();
        var a = CutA(store, 0.5);
        var b = CutA(store, 1.0);
        var c = CutA(store, 1.5);
        store.Discard(c);
        Assert.True(Directory.Exists(cutDir));
        store.KeepOnly(b);
        Assert.Equal(new[] { b.Files.Values.Single() }, CutFiles());
        store.KeepOnly(null);
        Assert.False(Directory.Exists(cutDir));
        CutA(store);
        store.DeleteAll();
        Assert.False(Directory.Exists(cutDir));
        _ = a;

        // a failed two-source cut with nothing else on leaves no folder
        var failed = store.Cut(SongOf("Muzik", ("sound/one.scd", "a.scd"), ("sound/two.scd", "missing.scd")), TimeSpan.FromSeconds(1));
        Assert.False(failed.Ok);
        Assert.False(Directory.Exists(cutDir));
    }

    [Fact] // [AC-seek-sync-5][EDGE-seek-sync-10]
    public void SeekFileStore_Constructor_SweepsLegacyFolder()
    {
        // only seek files: all go, and the folder
        Directory.CreateDirectory(legacyDir);
        File.WriteAllBytes(Path.Combine(legacyDir, "seek-0123.scd"), [1]);
        File.WriteAllBytes(Path.Combine(legacyDir, "seek-0456.part"), [1]);
        _ = Store();
        Assert.False(Directory.Exists(legacyDir));

        // missing folder, or none given
        _ = Store();
        _ = new SeekFileStore(() => mods.Root, null, log);

        // other files stay, and so does the folder
        Directory.CreateDirectory(legacyDir);
        File.WriteAllBytes(Path.Combine(legacyDir, "other.txt"), [1]);
        File.WriteAllBytes(Path.Combine(legacyDir, "seek-0123.scd"), [1]);
        _ = Store();
        Assert.Equal(new[] { "other.txt" }, Directory.GetFiles(legacyDir).Select(Path.GetFileName));
        File.Delete(Path.Combine(legacyDir, "other.txt"));

        // a held cut survives, then a later cleanup takes it and the folder
        string held = Path.Combine(legacyDir, "seek-0789.scd");
        File.WriteAllBytes(held, [1]);
        SeekFileStore store;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store = Store();
            Assert.True(File.Exists(held));
        }
        store.KeepOnly(null);
        Assert.False(Directory.Exists(legacyDir));

        // a legacy folder that is a junction: nothing deleted through it
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "seek-0123.scd"), [1]);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyDir)!);
        Junction(legacyDir, outside);
        try
        {
            Store().KeepOnly(null);
            Assert.True(File.Exists(Path.Combine(outside, "seek-0123.scd")));
            Assert.True(Directory.Exists(legacyDir));
        }
        finally { Directory.Delete(legacyDir); }
    }

    [Fact] // [AC-seek-sync-6][EDGE-seek-sync-15]
    public void SeekFileStore_Cut_WritesPartThenRenames_FailedRenameLeavesNoPart()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var normal = CutA(Store());
        Assert.True(normal.Ok);
        Assert.Empty(Directory.GetFiles(cutDir, "*.part"));
        Assert.Equal(ScdCutter.Cut(Fixture.Data, TimeSpan.FromSeconds(1)).Data, File.ReadAllBytes(normal.Files.Values.Single()));
        File.Delete(normal.Files.Values.Single());

        // something already at the final name: the move fails
        var g = Guid.NewGuid();
        string occupant = Path.Combine(cutDir, "seek-" + g.ToString("N") + ".scd");
        Directory.CreateDirectory(occupant);
        File.WriteAllBytes(Path.Combine(occupant, "marker"), [1]);
        var store = new SeekFileStore(() => mods.Root, null, log, newGuid: () => g);
        var cut = CutA(store);
        Assert.False(cut.Ok);
        Assert.Equal(SeekFailure.ReadFailed, cut.Failure);
        Assert.Empty(cut.Files);
        Assert.False(File.Exists(Path.Combine(cutDir, "seek-" + g.ToString("N") + ".part")));
        int lines = log.Lines.Count;
        store.KeepOnly(null);
        store.DeleteAll();
        Assert.Equal(lines, log.Lines.Count);   // no .scd tracked: nothing retried against the occupant
        Assert.True(File.Exists(Path.Combine(occupant, "marker")));

        // the move fails and the part is held: kept, then deleted at a later cleanup
        var g2 = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(cutDir, "seek-" + g2.ToString("N") + ".scd"));
        string part = Path.Combine(cutDir, "seek-" + g2.ToString("N") + ".part");
        File.WriteAllBytes(part, [1]);
        var store2 = new SeekFileStore(() => mods.Root, null, log, newGuid: () => g2);
        using (new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))   // no FileShare.Delete
        {
            Assert.False(CutA(store2).Ok);
            Assert.True(File.Exists(part));
        }
        store2.KeepOnly(null);
        Assert.False(File.Exists(part));
    }

    [Fact] // [EDGE-seek-sync-1]
    public void SeekFileStore_RootUnusable_ReadFailed_NothingCreated()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        string missingRoot = mods.Root + "-missing";
        foreach (string? root in new[] { null, "", "relative\\mods", missingRoot })
        {
            var cut = CutA(new SeekFileStore(() => root, null, log));
            Assert.False(cut.Ok);
            Assert.Equal(SeekFailure.ReadFailed, cut.Failure);
        }
        Assert.False(Directory.Exists(cutDir));
        Assert.False(Directory.Exists(missingRoot));

        int calls = 0;
        _ = new SeekFileStore(() => { calls++; return mods.Root; }, legacyDir, log);
        Assert.Equal(0, calls);
    }

    [Fact] // [EDGE-seek-sync-2]
    public void SeekFileStore_RootChanges_OldFilesStillCleaned()
    {
        using var other = new ModFixtures();
        WriteScd("Muzik", "a.scd", Fixture);
        Directory.CreateDirectory(Path.Combine(other.Root, "Muzik"));
        File.WriteAllBytes(Path.Combine(other.Root, "Muzik", "a.scd"), Fixture.Data);
        string root = mods.Root;
        var store = new SeekFileStore(() => root, null, log);
        var cutA = CutA(store);
        root = other.Root;
        string bDir = Path.Combine(other.Root, SeekFileStore.FolderName);
        Directory.CreateDirectory(bDir);
        File.WriteAllBytes(Path.Combine(bDir, "seek-0123.scd"), [1]);
        var cutB = CutA(store);
        Assert.False(File.Exists(Path.Combine(bDir, "seek-0123.scd")));   // the new root swept once
        Assert.Equal(bDir, Path.GetDirectoryName(cutB.Files.Values.Single()));
        store.KeepOnly(cutB);
        Assert.False(File.Exists(cutA.Files.Values.Single()));
        Assert.False(Directory.Exists(cutDir));
        store.DeleteAll();
        Assert.False(Directory.Exists(bDir));
    }

    [Fact] // [EDGE-seek-sync-3]
    public void SeekFileStore_CutFolderIsJunction_NoWriteSweepOrRemoveThroughIt()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "seek-0123.scd"), [1]);
        File.WriteAllBytes(Path.Combine(outside, "seek-0456.part"), [1]);
        Junction(cutDir, outside);
        try
        {
            var store = Store();
            var cut = CutA(store);
            Assert.Equal(SeekFailure.ReadFailed, cut.Failure);
            int warnings = log.Lines.Count(l => l.Level == "Warning");
            var fresh = Store();
            fresh.SweepLeftovers(mods.Root);
            fresh.SweepLeftovers(mods.Root);
            fresh.SweepLeftovers(mods.Root + "\\");
            Assert.True(log.Lines.Count(l => l.Level == "Warning") - warnings <= 1);   // the root is marked swept
            store.KeepOnly(null);
            store.DeleteAll();
            Assert.Equal(2, Directory.GetFiles(outside).Length);
            Assert.True(Directory.Exists(cutDir));

            // emptied target: the junction still isn't removed as an "empty folder"
            foreach (var f in Directory.GetFiles(outside)) File.Delete(f);
            store.KeepOnly(null);
            Assert.True(Directory.Exists(cutDir));
        }
        finally { Directory.Delete(cutDir); }   // the junction only
    }

    [Fact] // [EDGE-seek-sync-4]
    public void SeekFileStore_CutFolderHasMetaJson_NoWriteSweepOrRemove()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        Directory.CreateDirectory(cutDir);
        File.WriteAllText(Path.Combine(cutDir, "meta.json"), "{}");
        File.WriteAllBytes(Path.Combine(cutDir, "seek-0123.scd"), [1]);
        var store = Store();
        Assert.Equal(SeekFailure.ReadFailed, CutA(store).Failure);
        int warnings = log.Lines.Count(l => l.Level == "Warning");
        var fresh = Store();
        fresh.SweepLeftovers(mods.Root);
        fresh.SweepLeftovers(mods.Root);
        Assert.True(log.Lines.Count(l => l.Level == "Warning") - warnings <= 1);
        store.KeepOnly(null);
        store.DeleteAll();
        Assert.Equal(new[] { "meta.json", "seek-0123.scd" }, CutFiles().Select(Path.GetFileName).Order());
    }

    [Fact] // [EDGE-seek-sync-6][EDGE-song-seek-26]
    public void SeekFileStore_DeleteInUse_RetriedLater_FolderRemovedAfter()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var store = Store();
        string file = CutA(store).Files.Values.Single();
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store.KeepOnly(null);
            store.DeleteAll();
            Assert.True(File.Exists(file));
            Assert.True(Directory.Exists(cutDir));
        }
        store.KeepOnly(null);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(cutDir));
    }

    [Fact] // [EDGE-seek-sync-7]
    public void SeekFileStore_OtherFilesInFolder_NeverDeleted_FolderKept()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        Directory.CreateDirectory(cutDir);
        File.WriteAllText(Path.Combine(cutDir, "notes.txt"), "mine");
        var store = Store();
        CutA(store);
        store.KeepOnly(null);
        Assert.Equal(new[] { "notes.txt" }, CutFiles().Select(Path.GetFileName));
    }

    [Fact] // [EDGE-seek-sync-8]
    public void SeekFileStore_SweepAfterCut_KeepsCurrentCut_OncePerRoot()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var store = Store();
        string file = CutA(store).Files.Values.Single();
        store.SweepLeftovers(mods.Root);
        Assert.True(File.Exists(file));
        string late = Path.Combine(cutDir, "seek-9999.scd");
        File.WriteAllBytes(late, [1]);
        store.SweepLeftovers(mods.Root);
        store.SweepLeftovers(mods.Root.ToUpperInvariant() + "\\");
        Assert.True(File.Exists(late));
        Assert.True(File.Exists(file));

        // another spelling of the same folder (a junction to the root) is swept, but the live cut is known by name
        string rootLink = mods.Root + "-link";
        Junction(rootLink, mods.Root);
        try
        {
            store.SweepLeftovers(rootLink);
            Assert.True(File.Exists(file));
            Assert.False(File.Exists(late));   // a real leftover still goes
        }
        finally { Directory.Delete(rootLink); }
    }

    [Fact] // [EDGE-seek-sync-11]
    public void SeekFileStore_DeleteAll_NoRootCall_RemovesFolder()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        int calls = 0;
        var store = new SeekFileStore(() => { calls++; return mods.Root; }, null, log);
        string file = CutA(store).Files.Values.Single();
        calls = 0;
        store.DeleteAll();
        Assert.Equal(0, calls);
        Assert.False(File.Exists(file));
        Assert.False(Directory.Exists(cutDir));
    }

    [Fact] // [EDGE-seek-sync-12]
    public void SeekFileStore_NewWarnings_NoPaths()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        // meta.json refusal (cut and sweep), unusable root, failed rename, held folder
        Directory.CreateDirectory(cutDir);
        File.WriteAllText(Path.Combine(cutDir, "meta.json"), "{}");
        CutA(Store());
        Store().SweepLeftovers(mods.Root);
        File.Delete(Path.Combine(cutDir, "meta.json"));
        CutA(new SeekFileStore(() => mods.Root + "-missing", null, log));
        var g = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(cutDir, "seek-" + g.ToString("N") + ".scd"));
        CutA(new SeekFileStore(() => mods.Root, null, log, newGuid: () => g));
        Directory.Delete(Path.Combine(cutDir, "seek-" + g.ToString("N") + ".scd"));
        // junction refusal
        Directory.Delete(cutDir, recursive: true);
        Directory.CreateDirectory(outside);
        Junction(cutDir, outside);
        try { CutA(Store()); Store().SweepLeftovers(mods.Root); }
        finally { Directory.Delete(cutDir); }

        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("cut folder"));
        string parent = Path.GetFullPath(Path.Combine(mods.Root, ".."));
        foreach (var (_, text) in log.Lines)
        {
            Assert.DoesNotContain(parent, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetFileName(mods.Root), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("seek-", text);
            Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // [AC-cue-issues-20]
    public void PastEnd_ClampedToRealEnd()
    {
        WriteScd("Muzik", "a.scd", Fixture);   // 2.0 s of audio, whatever the name says
        var cut = Store().Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd")), TimeSpan.FromSeconds(9));
        Assert.True(cut.Ok);
        Assert.Equal(TimeSpan.FromSeconds(1), cut.Start);
        Assert.Equal(ScdCutter.Cut(Fixture.Data, TimeSpan.FromSeconds(1)).Data, File.ReadAllBytes(cut.Files.Values.Single()));
        Assert.Single(CutFiles());
    }

    [Theory] // [EDGE-cue-issues-25]
    [InlineData(10)]
    [InlineData(4)]
    public void TooShortAudio_PastEnd(int pages)
    {
        WriteScd("Muzik", "a.scd", ScdFixtures.Build(new ScdSpec { AudioPages = pages }));   // 1 s or less
        var cut = Store().Cut(SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd")), TimeSpan.FromSeconds(9));
        Assert.Equal(SeekFailure.PastEnd, cut.Failure);
        Assert.False(Directory.Exists(cutDir));
    }

    [Fact] // [EDGE-cue-issues-45]
    public void SeveralSources_OneClamp()
    {
        WriteScd("Muzik", "a.scd", ScdFixtures.Build(new ScdSpec { AudioPages = 40 }));   // 4 s: fine on its own
        WriteScd("Muzik", "b.scd", ScdFixtures.Build(new ScdSpec { AudioPages = 25 }));   // 2.5 s
        var cut = Store().Cut(SongOf("Muzik", ("sound/one.scd", "a.scd"), ("sound/two.scd", "b.scd")), TimeSpan.FromSeconds(3));
        Assert.True(cut.Ok);
        Assert.Equal(TimeSpan.FromSeconds(1.5), cut.Start);
        foreach (var (path, name) in new[] { ("sound/one.scd", "a.scd"), ("sound/two.scd", "b.scd") })
            Assert.Equal(ScdCutter.Cut(File.ReadAllBytes(Path.Combine(mods.Root, "Muzik", name)), TimeSpan.FromSeconds(1.5)).Data, File.ReadAllBytes(cut.Files[path]));
        Assert.Equal(2, CutFiles().Length);
    }

    /// <summary>Runs the worker's cuts when told to.</summary>
    private sealed class ManualScheduler : TaskScheduler
    {
        private readonly Queue<Task> tasks = new();
        protected override IEnumerable<Task> GetScheduledTasks() => tasks;
        protected override void QueueTask(Task task) => tasks.Enqueue(task);
        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
        public void RunAll() { while (tasks.TryDequeue(out var t)) TryExecuteTask(t); }
    }

    [Fact] // [EDGE-cue-issues-24]
    public void CleanupDuringJob_LeavesItsFilesAndFolder()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var g = Guid.NewGuid();
        var worker = new ManualScheduler();
        var store = new SeekFileStore(() => mods.Root, null, log, newGuid: () => g, scheduler: worker);
        var job = store.Begin(SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd")), TimeSpan.FromSeconds(1));
        Assert.False(job.TryTake(out _));
        Directory.CreateDirectory(cutDir);   // the cut has got this far
        store.KeepOnly(null);
        store.SweepLeftovers(mods.Root);
        Assert.True(Directory.Exists(cutDir));
        worker.RunAll();
        store.KeepOnly(null);                // written, not taken yet
        string file = Path.Combine(cutDir, "seek-" + g.ToString("N") + ".scd");
        Assert.True(File.Exists(file));
        Assert.True(job.TryTake(out var cut));
        Assert.Equal(file, cut.Files.Values.Single());
        Assert.False(job.TryTake(out _));    // once
        store.KeepOnly(cut);
        Assert.True(File.Exists(file));
        store.KeepOnly(null);
        Assert.False(Directory.Exists(cutDir));
    }

    [Theory] // [EDGE-cue-issues-23]
    [InlineData(true)]
    [InlineData(false)]
    public void CancelledJob_LeavesNothing(bool beforeItRan)
    {
        WriteScd("Muzik", "a.scd", Fixture);
        var worker = new ManualScheduler();
        var store = new SeekFileStore(() => mods.Root, null, log, scheduler: worker);
        var job = store.Begin(SongOf("Muzik", ("sound/bpmsolona.scd", "a.scd")), TimeSpan.FromSeconds(1));
        if (beforeItRan)
        {
            var wait = store.CancelAll();   // unload
            Assert.NotNull(wait);
            worker.RunAll();
            Assert.True(wait!.IsCompleted);
        }
        else
        {
            worker.RunAll();
            job.Cancel();
        }
        Assert.False(job.TryTake(out _));
        store.DeleteAll();
        Assert.False(Directory.Exists(cutDir));
    }

    [Fact] // [EDGE-seek-sync-14]
    public void SeekFileStore_RootThroughJunction_CutsNormally()
    {
        WriteScd("Muzik", "a.scd", Fixture);
        string rootLink = mods.Root + "-link";
        Junction(rootLink, mods.Root);
        try
        {
            var store = new SeekFileStore(() => rootLink, null, log);
            var cut = CutA(store);
            Assert.True(cut.Ok);
            string file = cut.Files.Values.Single();
            Assert.StartsWith(rootLink + "\\", file, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(file));
            store.KeepOnly(null);
            Assert.False(File.Exists(file));
            Assert.False(Directory.Exists(cutDir));
        }
        finally { Directory.Delete(rootLink); }   // the junction only
    }
}
