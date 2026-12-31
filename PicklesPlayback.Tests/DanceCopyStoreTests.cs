using PicklesPlayback.Library;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The background copies of dances, with the DJ mod's effect calls (docs/design/dances-and-vfx.md, "The DJ mod's effects on other dances").</summary>
public sealed class DanceCopyStoreTests : IDisposable
{
    private readonly ModFixtures mods = new();
    private readonly FakeLog log = new();
    private DateTime now = DateTime.UtcNow;
    private string Dir => Path.Combine(mods.Root, DanceCopyStore.FolderName);
    private string[] Files => Directory.Exists(Dir) ? Directory.GetFiles(Dir) : [];

    public void Dispose() => mods.Dispose();

    private static byte[] Dance(string sound = "sound/stonefly.scd") => WingFixtures.Dance([new WingItem("C063", sound, Loop: -1)]);
    private DanceCopyStore Store(long maxSource = DanceCopyStore.MaxSourceBytes, long maxSession = DanceCopyStore.MaxSessionBytes, int maxPath = 2048) =>
        new(log, f => Task.FromResult(f()), () => now, maxSource, maxSession, maxPath);

    private DanceCopy Get(DanceCopyStore s, string source = "a.pap", bool step = false, string mod = "M")
    {
        s.Request(mods.Root, [(mod, source, step)]);
        s.Poll();
        return s.Of(mod, source)!;
    }

    private string Old(string name, double days, byte[]? bytes = null)
    {
        string f = mods.WriteBytes(DanceCopyStore.FolderName, name, bytes ?? [1]);
        File.SetLastWriteTimeUtc(f, now.AddDays(-days));
        return f;
    }

    [Fact] // [AC-cued-dance-vfx-7]
    public void SameContent_SameName_WrittenOnce_AcrossStores()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        mods.WriteBytes("N", "b.pap", Dance());
        string file = Get(Store(), "a.pap").File!;
        Assert.StartsWith("dance-", Path.GetFileName(file));
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(file), "vfx/pickles16.avfx"));
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(file), DjEffects.Wings));
        Assert.Equal(file, Get(Store(), "b.pap", mod: "N").File);
        Assert.Equal([file], Files);
        Assert.Contains(log.Lines, l => l.Text.Contains("1 with a copy") && l.Text.Contains(" 0 KB"));
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains(".pap") || l.Text.Contains(mods.Root));
    }

    [Fact] // [AC-cued-dance-vfx-6]
    public void SourceFileAndModFolder_Untouched()
    {
        string source = mods.WriteBytes("M", "a.pap", Dance());
        var time = File.GetLastWriteTimeUtc(source);
        Get(Store());
        Assert.Equal(Dance(), File.ReadAllBytes(source));
        Assert.Equal(time, File.GetLastWriteTimeUtc(source));
        Assert.Equal([source], Directory.GetFiles(Path.Combine(mods.Root, "M")));
        Assert.DoesNotContain(Files, f => f.EndsWith("meta.json"));   // or Penumbra would list it
    }

    [Fact] // [AC-cued-dance-vfx-8]
    public void StepDance_GetsBothVariants_OthersOne()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        var s = Store();
        Assert.Null(Get(s).WithoutWings);
        var step = Get(s, step: true);   // known, but not as a Step Dance
        Assert.Equal(0, WingFixtures.Count(File.ReadAllBytes(step.WithoutWings!), DjEffects.Wings));
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(step.WithoutWings!), "vfx/pickles17.avfx"));
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(step.File!), DjEffects.Wings));
    }

    [Fact] // [AC-cued-dance-vfx-3]
    public void HasSlots_NothingMade()
    {
        mods.WriteBytes("M", "a.pap", WingFixtures.Dance(["vfx/pickles5.avfx"]));
        Assert.Equal(DanceCopy.NotNeeded, Get(Store()));
        Assert.False(Directory.Exists(Dir));
    }

    [Theory] // [EDGE-cued-dance-vfx-2]
    [InlineData(false)]
    [InlineData(true)]
    public void UnusableFile_NotReadAgainUntilItChanges(bool brokenPath)
    {
        string f = mods.WriteBytes("M", "a.pap", brokenPath ? WingFixtures.Dance([new WingItem("C063", "", Loop: -1)]) : [1, 2, 3]);
        var s = Store();
        Assert.True(Get(s).Failed);
        now = now.AddHours(1);
        using (File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.True(Get(s).Failed);
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("couldn't be made"));   // reading it would have failed
        mods.WriteBytes("M", "a.pap", Dance());
        Assert.NotNull(Get(s).File);
    }

    [Fact] // [EDGE-cued-dance-vfx-3]
    public void TooLarge_OrOverSessionCap_Failed_NotReadAgain()
    {
        long size = Dance().Length;
        mods.WriteBytes("M", "a.pap", Dance());
        mods.WriteBytes("M", "b.pap", Dance("sound/another.scd"));
        Assert.True(Get(Store(maxSource: size - 1)).Failed);
        Assert.Empty(Files);
        string made = Get(Store()).File!;
        long copy = new FileInfo(made).Length;
        File.Delete(made);
        var s = Store(maxSession: copy + 1);
        Assert.NotNull(Get(s).File);
        Assert.True(Get(s, "b.pap").Failed);
        int lines = log.Lines.Count;
        using (File.Open(Path.Combine(mods.Root, "M", "b.pap"), FileMode.Open, FileAccess.Read, FileShare.None)) Assert.True(Get(s, "b.pap").Failed);
        Assert.DoesNotContain(log.Lines.Skip(lines), l => l.Text.Contains("couldn't be made"));   // reading it would have failed
        Assert.NotNull(Get(s).File);   // what was made stays
        Assert.Single(Files);
    }

    [Fact] // [EDGE-cued-dance-vfx-3]
    public void OverSessionCap_CopyAlreadyThere_StillUsed()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        string made = Get(Store()).File!;
        Assert.Equal(made, Get(Store(maxSession: 0)).File);
    }

    [Fact] // [EDGE-cued-dance-vfx-2]
    public void HostileFile_OthersStillGetTheirCopy()
    {
        mods.WriteBytes("M", "bad.pap", WingFixtures.Pap(DjEffectsTests.Overlapping(600, path: false)));
        mods.WriteBytes("M", "a.pap", Dance());
        var s = Store();
        s.Request(mods.Root, [("M", "bad.pap", false), ("M", "a.pap", false)]);
        s.Poll();
        Assert.True(s.Of("M", "bad.pap")!.Failed);
        Assert.NotNull(s.Of("M", "a.pap")!.File);
    }

    [Fact] // [EDGE-cued-dance-vfx-4]
    public void LinkedSource_Refused()
    {
        mods.WriteBytes("Other", "a.pap", Dance());
        mods.WriteBytes("M", "x.pap", Dance());
        SeekFileStoreTests.Junction(Path.Combine(mods.Root, "M", "link"), Path.Combine(mods.Root, "Other"));
        Assert.True(Get(Store(), "link\\a.pap").Failed);
        Assert.Empty(Files);
    }

    [Fact] // [EDGE-cued-dance-vfx-5]
    public void FolderIsLink_NothingWrittenOrDeletedThroughIt()
    {
        string old = mods.WriteBytes("Other", "dance-old.pap", [1]);
        File.SetLastWriteTimeUtc(old, now.AddDays(-9));
        mods.WriteBytes("M", "a.pap", Dance());
        SeekFileStoreTests.Junction(Dir, Path.Combine(mods.Root, "Other"));
        Assert.True(Get(Store()).Failed);
        Assert.Equal([old], Directory.GetFiles(Path.Combine(mods.Root, "Other")));
    }

    [Theory] // [EDGE-cued-dance-vfx-4]
    [InlineData("..\\Other\\a.pap")]
    [InlineData("C:\\a.pap")]
    [InlineData("gone.pap")]
    public void EscapingOrMissingSource_Refused(string source)
    {
        mods.WriteBytes("Other", "a.pap", Dance());
        mods.WriteBytes("M", "x.pap", Dance());
        Assert.True(Get(Store(), source).Failed);
        Assert.Empty(Files);
    }

    [Theory] // [EDGE-cued-dance-vfx-5]
    [InlineData("file")]
    [InlineData("mod")]
    public void FolderIsFileOrMod_FailedWithoutThrow(string what)
    {
        mods.WriteBytes("M", "a.pap", Dance());
        if (what == "file") File.WriteAllText(Dir, "x");
        else mods.V4(DanceCopyStore.FolderName, "A real mod");
        Assert.True(Get(Store()).Failed);
        Assert.DoesNotContain(Files, f => f.EndsWith(".pap") || f.EndsWith(".part"));
    }

    [Fact] // [EDGE-cued-dance-vfx-13]
    public void ChangedSource_NewName()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        var s = Store();
        string first = Get(s).File!;
        mods.WriteBytes("M", "a.pap", Dance("sound/another-song.scd"));
        Assert.NotEqual(first, Get(s).File);
        Assert.Equal(2, Files.Length);   // the first may still be mapped
    }

    [Fact] // [EDGE-cued-dance-vfx-14]
    public void Sweep_OnlyWeekOld_OncePerRoot_WantedRefreshed_ChangedReplaced()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        string wanted = Get(Store()).File!;
        byte[] good = File.ReadAllBytes(wanted);
        File.SetLastWriteTimeUtc(wanted, now.AddDays(-9));
        string old = Old("dance-old.pap", 8), part = Old("dance-x.1.part", 8), recent = Old("dance-new.pap", 6), other = Old("mine.pap", 9);
        var s = Store();
        Assert.Equal(wanted, Get(s).File);
        Assert.True(now - File.GetLastWriteTimeUtc(wanted) < TimeSpan.FromMinutes(1));
        Assert.Equal(new[] { wanted, recent, other }.Order(), Files.Order());
        Assert.False(File.Exists(old) || File.Exists(part));
        old = Old("dance-old.pap", 8);
        Get(s);
        Assert.True(File.Exists(old));   // once per root

        File.WriteAllBytes(wanted, new byte[good.Length]);   // not what its name says
        Assert.Equal(wanted, Get(Store()).File);
        Assert.Equal(good, File.ReadAllBytes(wanted));
    }

    [Fact] // [EDGE-cued-dance-vfx-14] (amendment B)
    public void PassesInARow_LeaveTheTimeAlone()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        var s = Store();
        string file = Get(s).File!;
        var time = File.GetLastWriteTimeUtc(file);
        now = now.AddHours(11);
        Get(s);
        Assert.Equal(time, File.GetLastWriteTimeUtc(file));
        now = now.AddHours(2);
        Get(s);
        Assert.Equal(now, File.GetLastWriteTimeUtc(file), TimeSpan.FromSeconds(1));
    }

    [Fact] // [EDGE-cued-dance-vfx-14] (amendment A)
    public void SweepAlone_LosesNoRequestOrResult()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        string old = Old("dance-old.pap", 8);
        var s = Store();
        s.SweepLeftovers(mods.Root);
        s.Poll();
        Assert.False(File.Exists(old));   // also with no dance queued
        Assert.NotNull(Get(s).File);
        s.SweepLeftovers(mods.Root);      // a rescan
        s.Poll();
        Assert.NotNull(s.Of("M", "a.pap")?.File);
        s.Request(mods.Root, [("M", "a.pap", true)]);
        s.SweepLeftovers(mods.Root);
        s.Poll();
        Assert.NotNull(s.Of("M", "a.pap")?.WithoutWings);
    }

    [Fact] // [EDGE-cued-dance-vfx-15]
    public void CopyGone_NextPassMakesItAgain()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        var s = Store();
        string file = Get(s).File!;
        File.Delete(file);
        Assert.Equal(file, Get(s).File);
        Assert.True(File.Exists(file));
    }

    [Fact] // [EDGE-cued-dance-vfx-16]
    public void CancelMidPass_PublishesNothing_KeepsFinishedCopies()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        mods.WriteBytes("M", "b.pap", Dance("sound/b.scd"));
        Func<Dictionary<(string Mod, string Source), DanceCopy>?>? pass = null;
        var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), DanceCopy>?>();
        string file = Get(Store()).File!;
        var s = new DanceCopyStore(log, f => { pass = f; return done.Task; });
        s.Request(mods.Root, [("M", "b.pap", false)]);
        s.Poll();
        Assert.Same(done.Task, s.Cancel());
        Assert.Null(pass!());
        done.SetResult(null);
        s.Poll();
        Assert.Null(s.Of("M", "b.pap"));
        Assert.Equal([file], Files);
    }

    [Fact] // [EDGE-cued-dance-vfx-25]
    public void PathTooLong_Failed()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        Assert.True(Get(Store(maxPath: mods.Root.Length + 40)).Failed);
        Assert.Empty(Files);
    }

    [Fact] // [EDGE-cued-dance-vfx-26]
    public void ReadError_RetriedAfterAMinute_NotBefore()
    {
        string f = mods.WriteBytes("M", "a.pap", Dance());
        var s = Store();
        using (File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.True(Get(s).Failed);
        now = now.AddSeconds(59);
        Assert.True(Get(s).Failed);
        now = now.AddSeconds(2);
        Assert.NotNull(Get(s).File);
    }

    [Fact] // [EDGE-cued-dance-vfx-27]
    public async Task TwoStores_SameRoot_NeitherDeletesTheOthers_BothGetTheFile()
    {
        for (int i = 0; i < 8; i++) mods.WriteBytes("M", i + ".pap", Dance($"sound/{i}.scd"));
        var files = Enumerable.Range(0, 8).Select(i => ("M", i + ".pap", true)).ToList();
        DanceCopyStore A() { var s = new DanceCopyStore(new FakeLog()); s.Request(mods.Root, files); s.Poll(); return s; }
        var (a, b) = (A(), A());
        for (int i = 0; i < 500 && (a.Of("M", "7.pap") == null || b.Of("M", "7.pap") == null); i++) { await Task.Delay(10); a.Poll(); b.Poll(); }
        a.Cancel();
        for (int i = 0; i < 8; i++)
        {
            var copy = b.Of("M", i + ".pap")!;
            Assert.Equal(copy, a.Of("M", i + ".pap"));
            Assert.True(File.Exists(copy.File) && File.Exists(copy.WithoutWings));
        }
        Assert.Equal(16, Files.Length);
    }
}
