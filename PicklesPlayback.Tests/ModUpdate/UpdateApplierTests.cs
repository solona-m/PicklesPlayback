using System.Text.Json;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

public sealed class UpdateApplierTests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "cu-applier-" + Guid.NewGuid().ToString("N"));
    private string Mod => Path.Combine(temp, "mod");
    private string State => Path.Combine(temp, "state");
    private string Backup => Path.Combine(temp, "backup");
    private readonly ObjectStore objects;
    private int sleeps;
    private readonly UpdateApplier applier;

    public UpdateApplierTests()
    {
        objects = new ObjectStore(Path.Combine(temp, "objects"));
        applier = new UpdateApplier(State, _ => sleeps++);
        Write("a.avfx", "a1");
        Write("b/b.avfx", "b1");
        Write("gone.avfx", "gone");
        Write("meta.json", "{\"old\":1}");
    }

    public void Dispose()
    {
        try { Directory.Delete(temp, true); } catch (IOException) { }
    }

    private void Write(string rel, string text)
    {
        var p = Path.Combine(Mod, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    private string Read(string rel) => File.ReadAllText(Path.Combine(Mod, rel));

    private void Object(string text)
    {
        Directory.CreateDirectory(objects.Directory);
        File.WriteAllBytes(objects.PathOf(Sha(B(text))), B(text));
    }

    private UpdatePlan Plan()
    {
        Object("a2");
        Object("b2");
        return new UpdatePlan(
            [new FileWrite("a.avfx", Sha(B("a2")), 2, Sha(B("a1"))), new FileWrite("b/b.avfx", Sha(B("b2")), 2, Sha(B("b1"))),
             new FileWrite("new.avfx", Sha(B("a2")), 2, null)],
            [new FileDelete("gone.avfx", Sha(B("gone")))], [], []);
    }

    private static readonly byte[] NewMeta = B("{\"new\":1}");

    private void StageAndSwap(UpdatePlan plan)
    {
        applier.Stage(Mod, plan, objects, NewMeta, CancellationToken.None);
        applier.Swap(Ident, Mod, 2, plan, Sha(B("{\"old\":1}")), Sha(NewMeta));
    }

    [Fact] // [EDGE-effect-browser-62]
    public void FinishCommit_CancelledBetweenFiles_FinishedAtNextStart()
    {
        StageAndSwap(Plan());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        applier.FinishCommit(Backup, cancelled.Token);
        Assert.True(applier.JournalExists);   // stopped before the first file: the journal keeps the move
        Assert.True(File.Exists(Path.Combine(Mod, "a.avfx" + ModPaths.OldSuffix)));
        var r = new UpdateApplier(State).Recover(Backup);
        Assert.True(r.Found && r.RolledForward);
        Assert.False(File.Exists(Path.Combine(Mod, "a.avfx" + ModPaths.OldSuffix)));
        Assert.Equal("a2", Read("a.avfx"));
        Assert.False(applier.JournalExists);
    }

    private void Uncommit()
    {
        var j = applier.ReadJournal()! with { Committed = false };
        File.WriteAllBytes(applier.JournalPath, JsonSerializer.SerializeToUtf8Bytes(j));
    }

    private void AssertOriginal()
    {
        Assert.Equal("a1", Read("a.avfx"));
        Assert.Equal("b1", Read("b/b.avfx"));
        Assert.Equal("gone", Read("gone.avfx"));
        Assert.Equal("{\"old\":1}", Read("meta.json"));
        Assert.False(File.Exists(Path.Combine(Mod, "new.avfx")));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-14]
    public void CrashBeforeCommitRollsBack()
    {
        StageAndSwap(Plan());
        Uncommit();   // the game died before the commit flag was written
        var r = new UpdateApplier(State).Recover(Backup);
        Assert.True(r.RolledBack);
        AssertOriginal();
        Assert.Empty(Directory.GetFiles(Mod, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-32]
    public void CrashAfterCommitRollsForward()
    {
        StageAndSwap(Plan());
        var r = new UpdateApplier(State).Recover(Backup);
        Assert.True(r.RolledForward);
        Assert.Equal("a2", Read("a.avfx"));
        Assert.False(File.Exists(Path.Combine(Mod, "gone.avfx")));
        Assert.Equal("{\"new\":1}", Read("meta.json"));
        Assert.Empty(Directory.GetFiles(Mod, "*.cu-*", SearchOption.AllDirectories));
        Assert.False(File.Exists(applier.JournalPath));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-41]
    public void RecoveryLeavesFilesChangedSince()
    {
        StageAndSwap(Plan());
        Uncommit();
        Write("a.avfx", "edited after the crash");
        var r = new UpdateApplier(State).Recover(Backup);
        Assert.Contains("a.avfx", r.LeftAsIs);
        Assert.Equal("edited after the crash", Read("a.avfx"));
        Assert.Equal("b1", Read("b/b.avfx"));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-15]
    public void LockedFileRetriesThenRollsBack()
    {
        var plan = Plan();
        applier.Stage(Mod, plan, objects, NewMeta, CancellationToken.None);
        using (new FileStream(Path.Combine(Mod, "b", "b.avfx"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => applier.Swap(Ident, Mod, 2, plan, Sha(B("{\"old\":1}")), Sha(NewMeta)));
        Assert.Equal(2, sleeps);
        AssertOriginal();
        Assert.False(File.Exists(applier.JournalPath));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-16]
    public void StagedCopyVerified()
    {
        var plan = Plan();
        File.WriteAllBytes(objects.PathOf(Sha(B("b2"))), B("XX"));   // the stored object went bad
        Assert.Equal(UpdateProblem.ShaMismatch,
            Assert.Throws<UpdateException>(() => applier.Stage(Mod, plan, objects, NewMeta, CancellationToken.None)).Problem);
        Assert.False(File.Exists(Path.Combine(Mod, "b", "b.avfx.cu-new")));
        Assert.Equal("b1", Read("b/b.avfx"));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-42]
    public void CleansStrayCuFiles()
    {
        Write("x.avfx.cu-new", "stray");
        Write("b/y.avfx.cu-old", "stray");
        Assert.Equal(2, applier.CleanStrays(Mod));
        Assert.Empty(Directory.GetFiles(Mod, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-65]
    public void CleanStraysSkipsWhileJournalExists()
    {
        StageAndSwap(Plan());
        Assert.Equal(0, applier.CleanStrays(Mod));
        Assert.True(File.Exists(Path.Combine(Mod, "a.avfx.cu-old")));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-65]
    public void HalfDoneSwapRecovered()
    {
        StageAndSwap(Plan());
        Uncommit();
        // a.avfx: renamed to .cu-old, the new copy not yet moved in
        File.Move(Path.Combine(Mod, "a.avfx"), Path.Combine(Mod, "a.avfx.cu-new"), overwrite: true);
        new UpdateApplier(State).Recover(Backup);
        AssertOriginal();
        Assert.False(File.Exists(Path.Combine(Mod, "a.avfx.cu-new")));
    }

    [Fact] // [AC-dj-mod-autoupdate-10] [EDGE-dj-mod-autoupdate-65]
    public void RecoverRunsBeforeCleanStrays()
    {
        using var env = new UpdateEnv();
        var (m1, f1) = V1();
        env.Install(m1, f1);
        var a = new UpdateApplier(env.State);
        Object("a2");
        var plan = new UpdatePlan([new FileWrite("venue/off.avfx", Sha(B("a2")), 2, Sha(f1["venue/off.avfx"]))], [], [], []);
        var metaBytes = File.ReadAllBytes(Path.Combine(env.ModFolder, "meta.json"));
        a.Stage(env.ModFolder, plan, objects, metaBytes, CancellationToken.None);
        a.Swap(Ident, env.ModFolder, 2, plan, Sha(metaBytes), Sha(metaBytes));
        var j = a.ReadJournal()! with { Committed = false };
        File.WriteAllBytes(a.JournalPath, JsonSerializer.SerializeToUtf8Bytes(j));
        File.Move(Path.Combine(env.ModFolder, "venue", "off.avfx"), Path.Combine(env.ModFolder, "venue", "x.tmp"));
        File.Delete(Path.Combine(env.ModFolder, "venue", "x.tmp"));
        env.Build();   // plugin start: recovery, then stray cleaning
        Assert.Equal("off", System.Text.Encoding.UTF8.GetString(env.ReadFile("venue/off.avfx")));
    }

    // ---- the Playlist Editor's state.json as part of the swap (docs/adr/0004) ----

    private string Editor => Path.Combine(temp, "editor", "laptop-feed");
    private string StateJson => Path.Combine(Editor, "state.json");
    private static readonly byte[] OldState = B("{\"Files\":[\"old\"]}"), NewState = B("{\"Files\":[\"new\"]}");

    private EditorSwap Records()
    {
        Directory.CreateDirectory(Editor);
        File.WriteAllBytes(StateJson, OldState);
        return new EditorSwap(Editor, "state.json", Sha(OldState), NewState);
    }

    private void SwapWithRecords()
    {
        var plan = Plan();
        applier.Stage(Mod, plan, objects, NewMeta, CancellationToken.None);
        applier.Swap(Ident, Mod, 2, plan, Sha(B("{\"old\":1}")), Sha(NewMeta), Records());
    }

    private void AssertAllOriginal()
    {
        AssertOriginal();
        Assert.Equal(OldState, File.ReadAllBytes(StateJson));
        Assert.Empty(Directory.GetFiles(temp, "*.cu-*", SearchOption.AllDirectories));
        Assert.False(applier.JournalExists);
    }

    /// <summary>The swap's steps in its order, each a point where the game can stop.</summary>
    private List<Action> Steps()
    {
        string At(string rel) => Path.Combine(Mod, rel);
        List<Action> steps = [() => File.Copy(StateJson, StateJson + ".cu-old"), () => File.WriteAllBytes(StateJson + ".cu-new", NewState),
                              () => File.Move(StateJson + ".cu-new", StateJson, overwrite: true)];
        foreach (var f in new[] { "a.avfx", "b/b.avfx", "new.avfx", "gone.avfx", "meta.json" })
        {
            if (f != "new.avfx") steps.Add(() => File.Move(At(f), At(f) + ".cu-old"));
            if (f != "gone.avfx") steps.Add(() => File.Move(At(f) + ".cu-new", At(f)));
        }
        return steps;
    }

    [Fact] // [AC-booth-realign-5] [EDGE-booth-realign-22]
    public void CrashAtEachStepRestoresFilesAndState()
    {
        SwapWithRecords();
        Dictionary<string, string> Tree() => Directory.GetFiles(Mod, "*", SearchOption.AllDirectories).Concat(Directory.GetFiles(Editor)).ToDictionary(f => f, File.ReadAllText);
        var swapped = Tree();
        Uncommit();
        byte[] journal = File.ReadAllBytes(applier.JournalPath);
        Assert.False(new UpdateApplier(State).Recover(Backup).RolledForward);
        AssertAllOriginal();

        int count = Steps().Count;
        for (int crash = 0; crash <= count; crash++)
        {
            applier.Stage(Mod, Plan(), objects, NewMeta, CancellationToken.None);
            File.WriteAllBytes(applier.JournalPath, journal);
            foreach (var step in Steps().Take(crash))
            {
                step();
                Assert.True(File.Exists(StateJson));
            }
            if (crash == count) Assert.Equal(swapped, Tree());   // these are the real swap's steps
            Assert.True(new UpdateApplier(State).Recover(Backup).RolledBack);
            AssertAllOriginal();
        }
    }

    [Fact] // [AC-booth-realign-5] [EDGE-booth-realign-22]
    public void RealSwapReplacesStateBeforeTheModFiles()
    {
        var plan = Plan();
        applier.Stage(Mod, plan, objects, NewMeta, CancellationToken.None);
        var records = Records();
        int seen = 0;
        var real = new UpdateApplier(State, _ =>
        {   // the swap waits for the first mod file
            Assert.Equal(NewState, File.ReadAllBytes(StateJson));
            Assert.Equal(OldState, File.ReadAllBytes(StateJson + ".cu-old"));
            Assert.Equal("b1", Read("b/b.avfx"));
            Assert.Equal("{\"old\":1}", Read("meta.json"));
            seen++;
        });
        using (new FileStream(Path.Combine(Mod, "a.avfx"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => real.Swap(Ident, Mod, 2, plan, Sha(B("{\"old\":1}")), Sha(NewMeta), records));
        Assert.Equal(2, seen);
        AssertAllOriginal();
    }

    [Fact] // [EDGE-booth-realign-35]
    public void UndoGoesOnWhenTheJournalCantBeWritten()
    {
        SwapWithRecords();
        using (new FileStream(applier.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => applier.RollbackCommitted(forceMeta: true));
        AssertOriginal();
        Assert.Equal(OldState, File.ReadAllBytes(StateJson));
        string earlier = Path.Combine(Backup, Ident, "1", "a.avfx");
        Directory.CreateDirectory(Path.GetDirectoryName(earlier)!);
        File.WriteAllText(earlier, "a0");
        var r = new UpdateApplier(State).Recover(Backup);   // the leftover journal still says committed, and has nothing to finish
        Assert.True(r.Found && !r.RolledForward);
        Assert.True(File.Exists(earlier));                  // nothing was installed, so the earlier backup stays
        AssertAllOriginal();
    }

    [Fact] // [EDGE-booth-realign-35]
    public void CommittedWithOnlyTheMetaLeftIsFinished()
    {
        SwapWithRecords();
        foreach (var f in new[] { "a.avfx", "b/b.avfx", "gone.avfx" }) File.Delete(Path.Combine(Mod, f + ".cu-old"));   // moved before the game stopped
        Assert.True(new UpdateApplier(State).Recover(Backup).RolledForward);
        Assert.Equal("{\"old\":1}", File.ReadAllText(Path.Combine(Backup, Ident, "2", "meta.json")));
        Assert.Equal("a2", Read("a.avfx"));
        Assert.Equal(NewState, File.ReadAllBytes(StateJson));
        Assert.Empty(Directory.GetFiles(temp, "*.cu-*", SearchOption.AllDirectories));
        Assert.False(applier.JournalExists);
    }

    [Fact] // [EDGE-booth-realign-30]
    public void OldJournalStillRecovers()
    {
        StageAndSwap(Plan());
        Uncommit();
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(applier.JournalPath))!.AsObject();
        Assert.True(json.Remove("Editor"));
        File.WriteAllText(applier.JournalPath, json.ToJsonString());
        Assert.True(new UpdateApplier(State).Recover(Backup).RolledBack);
        AssertOriginal();
    }

    [Fact] // [EDGE-booth-realign-34]
    public void StateLockedDuringUndoIsFinishedByRecover()
    {
        SwapWithRecords();
        using (new FileStream(StateJson, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.ThrowsAny<Exception>(() => applier.RollbackCommitted(forceMeta: true));
        AssertOriginal();
        Assert.Equal(NewState, File.ReadAllBytes(StateJson));
        Assert.False(applier.ReadJournal()!.Committed);
        Assert.True(new UpdateApplier(State).Recover(Backup).RolledBack);
        AssertAllOriginal();
    }

    [Theory] // [EDGE-booth-realign-35]
    [InlineData("a.avfx", false)]
    [InlineData("a.avfx", true)]
    [InlineData("b/b.avfx", true)]
    [InlineData("new.avfx", true)]
    [InlineData("gone.avfx.cu-old", true)]
    [InlineData("meta.json", false)]
    [InlineData("meta.json", true)]
    public void CrashDuringUndoNeverRollsForward(string stopsAt, bool metaRewritten)
    {
        SwapWithRecords();
        if (metaRewritten) Write("meta.json", "{\"penumbra's\":1}");
        using (new FileStream(Path.Combine(Mod, stopsAt), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => applier.RollbackCommitted(forceMeta: true));
        var r = new UpdateApplier(State).Recover(Backup);
        Assert.True(r.RolledBack && !r.RolledForward);
        Assert.Empty(r.LeftAsIs);
        AssertAllOriginal();
    }

    [Fact] // [EDGE-booth-realign-21]
    public void BadStateCopyStopsTheSwap()
    {
        var plan = Plan();
        applier.Stage(Mod, plan, objects, NewMeta, CancellationToken.None);
        var records = Records();
        File.WriteAllText(StateJson, "written by the editor a moment ago");
        Assert.Throws<UpdateException>(() => applier.Swap(Ident, Mod, 2, plan, Sha(B("{\"old\":1}")), Sha(NewMeta), records));
        AssertOriginal();
        Assert.Equal("written by the editor a moment ago", File.ReadAllText(StateJson));
        Assert.Empty(Directory.GetFiles(temp, "*.cu-*", SearchOption.AllDirectories));
    }

    [Fact] // [EDGE-booth-realign-23]
    public void RecordsTheEditorWroteSinceStay()
    {
        SwapWithRecords();
        Uncommit();
        File.WriteAllText(StateJson, "newer");
        Assert.Contains("state.json", new UpdateApplier(State).Recover(Backup).LeftAsIs);
        AssertOriginal();
        Assert.Equal("newer", File.ReadAllText(StateJson));
        Assert.False(File.Exists(StateJson + ".cu-old"));
    }
}
