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
    private DanceCopyStore Store(long maxSource = DanceCopyStore.MaxSourceBytes, long maxSession = DanceCopyStore.MaxSessionBytes, int maxPath = 2048, long maxMoved = DanceCopyStore.MaxMovedBytes) =>
        new(log, f => Task.FromResult(f()), () => now, maxSource, maxSession, maxPath, maxMoved);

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
            var other = a.Of("M", i + ".pap")!;
            Assert.Equal((copy.File, copy.WithoutWings), (other.File, other.WithoutWings));   // their moves may be a frame apart
            Assert.True(File.Exists(copy.File) && File.Exists(copy.WithoutWings));
        }
        Assert.Equal(16, Files.Length);
    }

    // ------------------------------------------------------------------ standing at a venue's booth

    private static byte[] Movable(float front = 0.1f, Fmt format = Fmt.Predictive, float bottom = 0.9f, string effect = "vfx/mine.avfx") =>
        HavokFixtures.Dance(HavokFixtures.Make(format, front, bottom, bottom + 0.2f), effect);

    private static float Front(string file)
    {
        byte[] b = File.ReadAllBytes(file);
        return DanceFit.Hips(b.AsSpan(PapFile.Parse(b).Havok)).Forward.Max;
    }

    private DanceCopy Settled(DanceCopyStore s, string source = "a.pap", bool step = false, string mod = "M")
    {
        Get(s, source, step, mod);
        s.Poll();
        return s.Of(mod, source)!;
    }

    [Fact] // [AC-venue-dance-place-2]
    public void SameDance_OneMovedFile_AcrossStores()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        mods.WriteBytes("N", "b.pap", Movable());
        var a = Settled(Store());
        Assert.Equal((MoveOutcome.Moved, 0.32f), (a.Move!.Outcome, MathF.Round(Front(a.Move.File!), 3)));
        Assert.Equal(a, Settled(Store(), "b.pap", mod: "N"));
        Assert.Equal(new[] { a.File, a.Move.File }.Order(), Files.Order());
        Assert.StartsWith("dance-", Path.GetFileName(a.Move.File));
    }

    [Fact] // [AC-venue-dance-place-4]
    public void StandsRight_NoMovedFile_ControlHasOne()
    {
        mods.WriteBytes("M", "a.pap", Movable(0.343f));
        mods.WriteBytes("M", "b.pap", Movable(0.4f));
        var s = Store();
        Assert.Equal(new DanceMove(MoveOutcome.StandsRight), Settled(s).Move);
        Assert.Single(Files);
        Assert.NotNull(Settled(s, "b.pap").Move!.File);
    }

    [Theory] // [AC-venue-dance-place-6]
    [InlineData("Unreadable")]
    [InlineData("Low")]
    public void CantMove_StageCopyStays_ReasonKept(string why)
    {
        mods.WriteBytes("M", "a.pap", why == "Low" ? Movable(bottom: 0.3f) : Dance());
        var s = Store();
        for (int i = 0; i < 2; i++)
        {
            var copy = Settled(s);
            Assert.Equal(why, copy.Move!.Outcome.ToString());
            Assert.False(copy.Failed);
            Assert.Equal([copy.File], Files);
        }
    }

    [Theory] // [AC-venue-dance-place-7]
    [InlineData(Fmt.Interleaved)]
    [InlineData(Fmt.Predictive)]
    [InlineData(Fmt.Quantized)]
    public void ModFileUntouched_MovedCopyKeepsTheTimeline(Fmt format)
    {
        string source = mods.WriteBytes("M", "a.pap", Movable(format: format));
        var copy = Settled(Store());
        Assert.Equal(Movable(format: format), File.ReadAllBytes(source));
        Assert.Equal((0.1f, 0.32f), (MathF.Round(Front(copy.File!), 3), MathF.Round(Front(copy.Move!.File!), 3)));
        Assert.Equal(PapFile.ReadTimeline(copy.File!), PapFile.ReadTimeline(copy.Move.File!));
    }

    [Fact] // [AC-venue-dance-place-8]
    public void HasSlots_NothingMoved_ControlIs()
    {
        mods.WriteBytes("M", "a.pap", Movable(effect: "vfx/pickles5.avfx"));
        mods.WriteBytes("M", "b.pap", Movable());
        var s = Store();
        Assert.Equal(DanceCopy.NotNeeded, Settled(s));
        Assert.Empty(Files);
        Assert.NotNull(Settled(s, "b.pap").Move!.File);
    }

    [Fact] // [EDGE-venue-dance-place-4]
    public void UnexpectedErrorOnOneFile_TheNextIsStillMoved()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        mods.WriteBytes("M", "b.pap", Movable(0.6f, effect: "vfx/other.avfx"));
        Settled(Store());   // its moved file is there, so the next store looks at its age
        bool fail = false;
        var s = new DanceCopyStore(log, f => Task.FromResult(f()), () => fail ? throw new InvalidOperationException() : now);
        s.Request(mods.Root, [("M", "a.pap", false), ("M", "b.pap", false)]);
        s.Poll();
        fail = true;
        s.Poll();
        fail = false;
        s.Poll();
        Assert.Equal((MoveOutcome.Unreadable, MoveOutcome.Moved), (s.Of("M", "a.pap")!.Move!.Outcome, s.Of("M", "b.pap")!.Move!.Outcome));
        Assert.Single(log.Lines, l => l.Text.EndsWith("one can't be moved: InvalidOperationException"));
    }

    [Fact] // [EDGE-venue-dance-place-4]
    public void SeveralAnimationsInTheTable_Unreadable_StageCopyStays()
    {
        byte[] Pap(short count) => WingFixtures.Pap(WingFixtures.Tmb(WingFixtures.Anim, ["vfx/mine.avfx"]), HavokFixtures.Make(Fmt.Predictive), count);
        mods.WriteBytes("M", "a.pap", Pap(2));
        mods.WriteBytes("M", "b.pap", Pap(1));
        var s = Store();
        var copy = Settled(s);
        Assert.Equal((MoveOutcome.Unreadable, true), (copy.Move!.Outcome, File.Exists(copy.File)));
        Assert.Equal(MoveOutcome.Moved, Settled(s, "b.pap").Move!.Outcome);
    }

    // A store whose waits run `during`; its files are already made by another.
    private DanceCopyStore Waiting(Action during, long maxSession = DanceCopyStore.MaxSessionBytes) =>
        new(log, f => Task.FromResult(f()), () => now, maxSession: maxSession, wait: _ => during());

    [Fact] // [EDGE-cued-dance-vfx-27]
    public void CopyInUseByAnotherClient_WaitedFor()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        string file = Get(Store()).File!;
        var other = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
        int waits = 0;
        var s = Waiting(() => { if (++waits == 2) other.Dispose(); });
        Assert.Equal((file, 2), (Get(s).File, waits));
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("couldn't be made"));
    }

    [Fact] // [EDGE-cued-dance-vfx-27][EDGE-cued-dance-vfx-26]
    public void CopyStaysInUse_FailedAfterAFewTries_RetriedAfterAMinute()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        string file = Get(Store()).File!;
        int waits = 0;
        var s = Waiting(() => waits++);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.True(Get(s).Failed);
        Assert.Equal(4, waits);
        now = now.AddSeconds(59);
        Assert.True(Get(s).Failed);
        now = now.AddSeconds(2);
        Assert.Equal(file, Get(s).File);
    }

    [Fact] // [EDGE-cued-dance-vfx-3]
    public void RefusedWrites_DontUseUpTheLimit()
    {
        mods.WriteBytes("M", "a.pap", Dance());
        string file = Get(Store()).File!;
        long size = new FileInfo(file).Length;
        File.WriteAllBytes(file, [1]);   // not what its name says, so it is written again...
        var other = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);   // ...and can't be replaced yet
        int waits = 0;
        var s = Waiting(() => { if (++waits == 3) other.Dispose(); }, maxSession: size + 1);
        Assert.Equal((file, 3), (Get(s).File, waits));
        Assert.Equal(size, new FileInfo(file).Length);
        Assert.Single(Files);
    }

    [Theory] // [EDGE-venue-dance-place-10][EDGE-venue-dance-place-11]
    [InlineData(true)]
    [InlineData(false)]
    public void AskedForAsStepDanceLater_MovedFileStaysInUse(bool room)
    {
        mods.WriteBytes("M", "a.pap", Movable());
        long size = new FileInfo(Settled(Store()).Move!.File!).Length;
        foreach (string f in Files) File.Delete(f);
        var s = Store(maxMoved: room ? size * 3 : size + 1);
        string file = Settled(s).Move!.File!;
        var copy = Get(s, step: true);
        Assert.True(copy.Is(file) && copy.IsMoved(file));   // before its second variant is there
        s.Poll();
        copy = s.Of("M", "a.pap")!;
        Assert.True(copy.IsMoved(file));
        Assert.Equal((room ? MoveOutcome.Moved : MoveOutcome.LimitReached, room), (copy.Move!.Outcome, copy.Move.WithoutWings != null));
        int lines = log.Lines.Count;
        for (int i = 0; i < 5; i++) s.Poll();
        Assert.Equal(lines, log.Lines.Count);   // not tried every frame
    }

    [Fact] // [EDGE-venue-dance-place-8][EDGE-venue-dance-place-11]
    public void SecondVariantCouldntBeMade_MovedFileStays_RetriedAfterAMinute()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        var s = Store();
        string file = Settled(s).Move!.File!;
        string own = Get(s, step: true).File!;
        using (File.Open(own, FileMode.Open, FileAccess.Read, FileShare.None)) s.Poll();
        void Kept() => Assert.Equal((MoveOutcome.NotWritten, true), (s.Of("M", "a.pap")!.Move!.Outcome, s.Of("M", "a.pap")!.IsMoved(file)));
        Kept();
        now = now.AddSeconds(59);
        Settled(s, step: true);
        Kept();
        now = now.AddSeconds(2);
        var move = Settled(s, step: true).Move!;
        Assert.Equal((MoveOutcome.Moved, file, true), (move.Outcome, move.File, File.Exists(move.WithoutWings)));
    }

    [Fact] // [EDGE-venue-dance-place-6]
    public void MovedFileGone_MadeAgainAfterTheNextPass()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        var s = Store();
        string file = Settled(s).Move!.File!;
        File.Delete(file);
        Assert.Null(Get(s).Move);
        s.Poll();
        Assert.Equal(file, s.Of("M", "a.pap")!.Move!.File);
        Assert.True(File.Exists(file));
    }

    [Fact] // [EDGE-venue-dance-place-7]
    public void MovedBudgetUsedUp_StageCopiesStillMade_LimitReached()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        mods.WriteBytes("M", "b.pap", Movable(0.6f, effect: "vfx/other.avfx"));
        long size = new FileInfo(Settled(Store()).Move!.File!).Length;
        foreach (string f in Files) File.Delete(f);
        var s = Store(maxMoved: size + 1);
        Assert.NotNull(Settled(s).Move!.File);
        var b = Settled(s, "b.pap");
        Assert.Equal((MoveOutcome.LimitReached, true, false), (b.Move!.Outcome, File.Exists(b.File), b.Failed));
        now = now.AddHours(1);
        Assert.Equal(MoveOutcome.LimitReached, Get(s, "b.pap").Move!.Outcome);
        Assert.Equal(3, Files.Length);
    }

    [Fact] // [EDGE-venue-dance-place-8]
    public void MoveError_RetriedAfterAMinute_NotBefore_StageCopyStays()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        var s = Store();
        string file = Get(s).File!;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) s.Poll();
        for (int i = 0; i < 3; i++) s.Poll();
        Assert.Single(log.Lines, l => l.Text.Contains("one couldn't be moved"));
        now = now.AddSeconds(59);
        Assert.Equal((MoveOutcome.NotWritten, file), (Settled(s).Move!.Outcome, s.Of("M", "a.pap")!.File));
        now = now.AddSeconds(2);
        Assert.Equal(MoveOutcome.Moved, Settled(s).Move!.Outcome);
    }

    [Fact] // [EDGE-venue-dance-place-10]
    public void NextPass_CarriesFinishedMoves_ItsSweepKeepsTheirFiles()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        var s = Store();
        string file = Settled(s).Move!.File!;
        File.SetLastWriteTimeUtc(file, now.AddDays(-9));
        Assert.Equal(file, Get(s).Move!.File);
        Assert.True(now - File.GetLastWriteTimeUtc(file) < TimeSpan.FromMinutes(1));
        Assert.True(File.Exists(file));
    }

    [Theory] // [EDGE-venue-dance-place-11][AC-venue-dance-place-7]
    [InlineData(false)]
    [InlineData(true)]
    public void StepDance_BothVariantsMovedAlike(bool knownWithoutFirst)
    {
        mods.WriteBytes("M", "a.pap", Movable());
        var s = Store();
        if (knownWithoutFirst) Assert.Null(Settled(s).Move!.WithoutWings);
        var copy = Settled(s, step: true);
        Assert.Equal((0.1f, 0.1f), (MathF.Round(Front(copy.File!), 3), MathF.Round(Front(copy.WithoutWings!), 3)));
        Assert.Equal((0.32f, 0.32f), (MathF.Round(Front(copy.Move!.File!), 3), MathF.Round(Front(copy.Move.WithoutWings!), 3)));
        Assert.Equal((1, 0), (WingFixtures.Count(File.ReadAllBytes(copy.Move.File!), DjEffects.Wings), WingFixtures.Count(File.ReadAllBytes(copy.Move.WithoutWings!), DjEffects.Wings)));
    }

    [Fact] // [EDGE-venue-dance-place-12]
    public void OwnFiles_OwnShift_SharedFile_OneCopy()
    {
        mods.WriteBytes("M", "a.pap", Movable(0.1f));
        mods.WriteBytes("M", "b.pap", Movable(0.6f, effect: "vfx/other.avfx"));
        mods.WriteBytes("N", "a.pap", Movable(0.1f));
        var s = Store();
        s.Request(mods.Root, [("M", "a.pap", false), ("M", "b.pap", false), ("N", "a.pap", false)]);
        for (int i = 0; i < 3; i++) s.Poll();
        Assert.Equal(s.Of("M", "a.pap"), s.Of("N", "a.pap"));
        Assert.All(new[] { "a.pap", "b.pap" }, f => Assert.Equal(0.32f, Front(s.Of("M", f)!.Move!.File!), 0.001f));
        Assert.Equal(4, Files.Length);
    }

    [Fact] // [EDGE-venue-dance-place-19]
    public void OneMovePerRun_InRequestOrder_RequestDuringAMove_ServedRightAfterIt()
    {
        foreach (var (f, front) in new[] { ("a.pap", 0.1f), ("b.pap", 0.6f), ("c.pap", 0.5f) }) mods.WriteBytes("M", f, Movable(front));
        Action? finish = null;
        int runs = 0;
        var s = new DanceCopyStore(log, f =>
        {
            runs++;
            var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), DanceCopy>?>();
            finish = () => done.SetResult(f());
            return done.Task;
        }, () => now);
        void Finish() { finish!(); s.Poll(); }
        MoveOutcome? Of(string f) => s.Of("M", f)?.Move?.Outcome;
        s.Request(mods.Root, [("M", "b.pap", false), ("M", "a.pap", false)]);
        s.Poll();
        Finish();
        Assert.NotNull(s.Of("M", "a.pap")!.File);   // the stage's copies first
        Assert.Equal((null, null), (Of("a.pap"), Of("b.pap")));
        s.Request(mods.Root, [("M", "c.pap", false), ("M", "b.pap", false), ("M", "a.pap", false)]);
        Finish();   // the move that was running; then the request
        Assert.Equal((null, MoveOutcome.Moved), (Of("a.pap"), Of("b.pap")));
        Finish();
        Assert.NotNull(s.Of("M", "c.pap")?.File);
        Assert.Equal((null, null, MoveOutcome.Moved), (Of("c.pap"), Of("a.pap"), Of("b.pap")));
        Finish();
        Assert.Equal((MoveOutcome.Moved, null), (Of("c.pap"), Of("a.pap")));
        Finish();
        Assert.Equal(MoveOutcome.Moved, Of("a.pap"));
        s.Poll();
        Assert.Equal(5, runs);   // nothing left to do
    }

    [Fact] // [EDGE-venue-dance-place-22]
    public void CancelDuringAMove_WaitedFor_NothingPublished()
    {
        mods.WriteBytes("M", "a.pap", Movable());
        Func<Dictionary<(string Mod, string Source), DanceCopy>?>? move = null;
        var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), DanceCopy>?>();
        int runs = 0;
        var s = new DanceCopyStore(log, f => { if (++runs == 1) return Task.FromResult(f()); move = f; return done.Task; });
        Get(s);
        s.Poll();
        Assert.Same(done.Task, s.Cancel());
        Assert.Null(move!());
        done.SetResult(null);
        s.Poll();
        Assert.Null(s.Of("M", "a.pap")!.Move);
        Assert.Single(Files);
    }
}
