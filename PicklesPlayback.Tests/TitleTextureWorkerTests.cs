using System.Threading.Tasks;
using PicklesPlayback.Tests.Support;
using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Titles are drawn on a worker, never by the caller (the game's thread).</summary>
public class TitleTextureWorkerTests
{
    /// <summary>Runs the worker's drawings when told to.</summary>
    private sealed class ManualScheduler : TaskScheduler
    {
        private readonly Queue<Task> tasks = new();
        public int Queued => tasks.Count;
        protected override IEnumerable<Task> GetScheduledTasks() => tasks;
        protected override void QueueTask(Task task) => tasks.Enqueue(task);
        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
        public void RunAll() { while (tasks.TryDequeue(out var t)) TryExecuteTask(t); }
    }

    private static (TitleTextureFactory Factory, FontLoader Fonts, ManualScheduler Worker, FakeLog Log) Make()
    {
        var log = new FakeLog();
        var fonts = new FontLoader(() => TitleVfxTuning.ReadResource(FontLoader.FredokaResource),
                                   () => Task.FromResult<Stream>(new MemoryStream(TitleVfxTuning.ReadResource(FontLoader.FredokaResource))), log);
        var worker = new ManualScheduler();
        var factory = new TitleTextureFactory(fonts, log, scheduler: worker);
        factory.Preload();
        Assert.True(SpinWait.SpinUntil(() => fonts.State == FontState.Ready, 10000));
        return (factory, fonts, worker, log);
    }

    private static int Drawn(FakeLog log) => log.Lines.Count(l => l.Text.Contains("texture built"));

    [Fact] // [AC-cue-issues-18]
    public void Build_NeverDrawsOnCaller_ReadyLater()
    {
        var (f, _, worker, log) = Make();
        Assert.Equal(TitleTextureStatus.Drawing, f.Build("Waterloo").Status);
        Assert.Equal(TitleTextureStatus.Drawing, f.Build("Waterloo").Status);
        Assert.Equal(1, worker.Queued);   // asked twice, drawn once
        worker.RunAll();
        var tex = f.Build("Waterloo");
        Assert.Equal(TitleTextureStatus.Ready, tex.Status);
        Assert.Same(tex.Atex, f.Build("Waterloo").Atex);
        Assert.Equal(1, Drawn(log));
        f.Dispose();
        worker.RunAll();
    }

    [Fact] // [AC-cue-issues-18]
    public void Prepare_NextTitleReadyAtItsSwitch_LatestTextWins()
    {
        var (f, _, worker, _) = Make();
        f.Build("One");
        f.Prepare("Two");
        f.Prepare("Two");
        worker.RunAll();
        Assert.Equal(TitleTextureStatus.Ready, f.Build("One").Status);
        Assert.Equal(TitleTextureStatus.Ready, f.Build("Two").Status);   // the switch: drawn ahead

        f.Prepare("Three");
        Assert.Equal(TitleTextureStatus.Drawing, f.Build("Four").Status);   // another song was picked
        worker.RunAll();
        Assert.Equal(TitleTextureStatus.Ready, f.Build("Four").Status);
        Assert.Equal(TitleTextureStatus.Drawing, f.Build("Three").Status);   // dropped before it was drawn
        f.Dispose();
        worker.RunAll();
    }

    private static bool Alive(StbFace face) =>
        ((System.Runtime.InteropServices.GCHandle)typeof(StbFace).GetField("pin", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(face)!).IsAllocated;

    [Fact] // [EDGE-cue-issues-22]
    public void Release_FacesLiveUntilTheWorkerIsDone()
    {
        var (f, fonts, worker, _) = Make();
        StbFace fredoka = fonts.Fredoka, noto = fonts.Noto;
        f.Build("Waterloo");   // the worker isn't done with it
        f.Release();
        Assert.False(SpinWait.SpinUntil(() => !Alive(fredoka) || !Alive(noto), 300));
        worker.RunAll();
        Assert.True(SpinWait.SpinUntil(() => !Alive(fredoka) && !Alive(noto), 10000));
        f.Dispose();
    }

    [Fact] // [EDGE-cue-issues-22]
    public void ReleaseMidDraw_FontsFreedAfter()
    {
        var (f, fonts, worker, log) = Make();
        f.Build("Waterloo");
        f.Release();
        Assert.Equal(FontState.NotStarted, fonts.State);
        f.Preload();                                                         // turned on again at once
        Assert.True(SpinWait.SpinUntil(() => fonts.State == FontState.Ready, 10000));
        Assert.Equal(TitleTextureStatus.Drawing, f.Build("Waterloo").Status);
        worker.RunAll();
        Assert.Equal(TitleTextureStatus.Ready, f.Build("Waterloo").Status);   // with the new faces
        Assert.DoesNotContain(log.Lines, l => l.Level is "Warning" or "Error");

        f.Build("Dropped");
        var wait = f.CancelAll();   // unload
        Assert.NotNull(wait);
        worker.RunAll();
        Assert.True(wait!.IsCompleted);
        Assert.Null(f.CancelAll());
        f.Dispose();
        worker.RunAll();
    }
}
