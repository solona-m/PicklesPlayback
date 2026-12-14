using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Preview;

internal enum PreviewState { Idle, Loading, Playing, Failed }

/// <summary>What the headphone line shows. <see cref="Key"/>/<see cref="Title"/>: the song loading, playing or failed.</summary>
internal readonly record struct PreviewView(PreviewState State, SongKey? Key, string? Title, PreviewFailure Failure);

/// <summary>A finished preview job: an opened (never played) sound, or why not.</summary>
internal sealed record PreviewJobResult(IPreviewSound? Sound, PreviewFailure Failure, bool Cancelled = false);

/// <summary>
/// Headphone mode (docs/design/headphone-mode.md): plays one library song on the PC's own output, for the DJ alone. It
/// never touches the queue, the playback engine or Penumbra; the one game setting it changes is the music mute (/bgm),
/// held through <see cref="GameMusicGuard"/> while a song plays (Playing → hold; Idle or Failed → release; Loading → as
/// it was, so a switch doesn't let the music back in), applied from a <c>finally</c> after every transition. The game's
/// main thread only (the UI draw and the framework update both run on it: <see cref="Tick"/> can drain a finished job
/// and start its sound while the window isn't drawn), except the job and the disposer: reading
/// the file, finding the Ogg stream and opening the device are one background job at a time (a press while one runs
/// cancels it and waits its turn, like <c>WaveformStore</c>), and every sound no longer wanted is muted, then disposed
/// on the disposer, never on the frame. A sound plays only from <see cref="Update"/>, and only if its job is still the
/// current one, so nothing plays after a stop, a switch or unload. Log lines carry no path, name or exception message.
/// </summary>
internal sealed class SongPreview : IDisposable
{
    public static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(2);

    private readonly IPreviewAudio audio;
    private readonly ILogSink log;
    private readonly Func<Func<PreviewJobResult>, Task<PreviewJobResult>> run;
    private readonly Func<Song, string, CancellationToken, PreviewRead> read;
    private readonly Func<Action, Task> disposer;
    private readonly TimeSpan shutdownWait;
    private readonly CancellationTokenSource root = new();   // cancelled on Dispose, never disposed: a job may still read it
    private readonly object outstandingGate = new();
    private readonly List<Task> outstanding = new();

    // UI thread.
    private PreviewView view = new(PreviewState.Idle, null, null, PreviewFailure.None);
    private IPreviewSound? sound;
    private long request;   // bumped by every Toggle/Stop: a job is current only while its id is the latest
    private Task<PreviewJobResult>? running;
    private long runningId;
    private CancellationTokenSource? runningCts;
    private (Song Song, string Root, long Id)? queued;
    private bool disposed;
    private readonly GameMusicGuard? guard;   // null: the game's music is never touched
    private int lastVolume = Configuration.DefaultPreviewVolume;   // what Tick applies

    public SongPreview(IPreviewAudio audio, ILogSink log,
                       Func<Func<PreviewJobResult>, Task<PreviewJobResult>>? run = null,
                       Func<Song, string, CancellationToken, PreviewRead>? read = null,
                       Func<Action, Task>? disposer = null, TimeSpan? shutdownWait = null, IGameMusic? music = null)
    {
        guard = music == null ? null : new GameMusicGuard(music, log);
        this.audio = audio;
        this.log = log;
        this.run = run ?? Task.Run;
        this.read = read ?? ((song, modRoot, token) => PreviewSource.Read(song, modRoot, token));
        this.disposer = disposer ?? Task.Run;
        this.shutdownWait = shutdownWait ?? ShutdownWait;
    }

    public PreviewView View => view;

    internal Task? Running => running;

    /// <summary>Loading or playing this song (keys compare by value, so a rescan's new record still matches).</summary>
    public bool IsActive(SongKey key) =>
        view.State is PreviewState.Loading or PreviewState.Playing && key.Equals(view.Key);

    /// <summary>Plays the song, or stops it when it is the one loading or playing.</summary>
    public void Toggle(Song song, string title, string? modRoot)
    {
        if (disposed) return;
        try
        {
            if (IsActive(song.Key)) { Stop(); return; }
            Silence();
            long id = ++request;
            if (modRoot == null)
            {
                Fail(song.Key, title, PreviewFailure.Fault);
                return;
            }
            view = new PreviewView(PreviewState.Loading, song.Key, title, PreviewFailure.None);
            log.Debug("[Pickles] Headphone mode: loading a song.");
            if (running != null)
            {
                runningCts?.Cancel();   // stops at its next check; the new one starts once it's done
                queued = (song, modRoot, id);
            }
            else Start(song, modRoot, id);
        }
        finally { AfterTransition(); }
    }

    /// <summary>Stops whatever is loading or playing, and dismisses a failure. Never waits on the device.</summary>
    public void Stop()
    {
        if (disposed) return;
        try
        {
            bool was = view.State is PreviewState.Loading or PreviewState.Playing;
            Silence();
            request++;
            queued = null;
            runningCts?.Cancel();
            view = new PreviewView(PreviewState.Idle, null, null, PreviewFailure.None);
            if (was) log.Debug("[Pickles] Headphone mode: stopped.");
        }
        finally { AfterTransition(); }
    }

    /// <summary>Where the playing song is and how long it is; null unless a song is playing and its length is known.</summary>
    public (TimeSpan Position, TimeSpan Length)? Progress
    {
        get
        {
            if (disposed || view.State != PreviewState.Playing || sound == null) return null;
            try
            {
                var length = sound.Length;
                if (length <= TimeSpan.Zero) return null;
                var at = sound.Position;
                return (at < TimeSpan.Zero ? TimeSpan.Zero : at > length ? length : at, length);
            }
            catch (Exception) { return null; }   // a fake or a broken device: no bar this frame
        }
    }

    /// <summary>Carries the playing song on from <paramref name="fraction"/> of its length (0..1). Nothing while not
    /// playing. A failed seek leaves it playing where it was.</summary>
    public void Seek(double fraction)
    {
        if (Progress is not { } p || double.IsNaN(fraction)) return;
        var to = TimeSpan.FromTicks((long)(p.Length.Ticks * Math.Clamp(fraction, 0, 1)));
        try
        {
            if (!sound!.Seek(to)) log.Debug("[Pickles] Headphone mode: the song couldn't jump.");
        }
        catch (Exception e) { log.Debug("[Pickles] Headphone mode: jumping failed (" + e.GetType().Name + ")."); }
    }

    /// <summary>Each framework update (Plugin.OnUpdate): <see cref="Update"/> at the last volume, so the end of a song
    /// is noticed, and the music comes back, while the window isn't drawn.</summary>
    public void Tick() => Update(lastVolume);

    /// <summary>Each frame: applies a finished job, the volume, and the end of the song. Never blocks, never throws.</summary>
    public void Update(int volumePercent)
    {
        if (disposed) return;
        lastVolume = volumePercent;
        try
        {
            Drain();
            if (sound == null) return;
            sound.Volume = Math.Clamp(volumePercent, 0, 100) / 100f;
            if (sound.Failed) Fail(view.Key, view.Title, PreviewFailure.PlaybackFailed);
            else if (sound.Finished)
            {
                Silence();
                view = new PreviewView(PreviewState.Idle, null, null, PreviewFailure.None);
                log.Debug("[Pickles] Headphone mode: the song ended.");
            }
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Headphone mode: update failed (" + e.GetType().Name + ").");
            try { Fail(view.Key, view.Title, PreviewFailure.Fault); } catch (Exception) { /* never out of the frame */ }
        }
        finally { AfterTransition(); }
    }

    // Every non-disposed path through Toggle, Stop and Update ends here (early returns included).
    private void AfterTransition()
    {
        if (guard == null) return;
        if (guard.Held) guard.Watch();
        SyncMusic();
    }

    private void SyncMusic()
    {
        switch (view.State)
        {
            case PreviewState.Playing: guard!.Hold(); break;
            case PreviewState.Idle or PreviewState.Failed: guard!.Release(); break;
            // Loading: as it was (a switch keeps the music down while the next song loads)
        }
    }

    /// <summary>Unload: the current sound is disposed here, then outstanding disposals get up to the shutdown wait.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { guard?.Release(); }   // first: the music comes back before anything can wait on the device
        catch (Exception) { /* the guard never throws */ }
        root.Cancel();
        queued = null;
        var current = sound;
        sound = null;
        if (current != null)
        {
            try { current.Dispose(); }
            catch (Exception e) { log.Debug("[Pickles] Headphone mode: closing the sound failed (" + e.GetType().Name + ")."); }
        }
        if (running != null) DisposeLate(running);
        Task[] waiting;
        lock (outstandingGate) waiting = outstanding.ToArray();
        try
        {
            if (waiting.Length > 0 && !Task.WaitAll(waiting, shutdownWait))
                log.Warning("[Pickles] Headphone mode: the sound device didn't close in time.");
        }
        catch (AggregateException) { /* a failed disposal: logged where it ran */ }
    }

    // ------------------------------------------------------------------ inside

    private void Start(Song song, string modRoot, long id)
    {
        runningId = id;
        runningCts = CancellationTokenSource.CreateLinkedTokenSource(root.Token);
        var token = runningCts.Token;
        try { running = run(() => Job(song, modRoot, token)); }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            running = Task.FromException<PreviewJobResult>(e);   // a runner that can't start: a fault
        }
    }

    // Background. Every file and device access of a preview happens here.
    private PreviewJobResult Job(Song song, string modRoot, CancellationToken token)
    {
        try
        {
            var r = read(song, modRoot, token);
            if (r.Data == null) return new PreviewJobResult(null, r.Failure == PreviewFailure.None ? PreviewFailure.ReadFailed : r.Failure);
            token.ThrowIfCancellationRequested();
            if (!ScdEntry.TryFindOgg(r.Data, out int start, out int length, out _))
                return new PreviewJobResult(null, PreviewFailure.Unsupported);
            token.ThrowIfCancellationRequested();
            IPreviewSound opened;
            try { opened = audio.Open(new ReadOnlyMemory<byte>(r.Data, start, length)); }
            catch (PreviewOpenException e) { return new PreviewJobResult(null, e.Failure); }
            if (token.IsCancellationRequested)
            {
                opened.Dispose();   // still on the background thread: never played
                return new PreviewJobResult(null, PreviewFailure.None, Cancelled: true);
            }
            return new PreviewJobResult(opened, PreviewFailure.None);
        }
        catch (OperationCanceledException) { return new PreviewJobResult(null, PreviewFailure.None, Cancelled: true); }
    }

    private void Drain()
    {
        if (running is not { IsCompleted: true } done) return;
        running = null;
        var cts = runningCts;
        runningCts = null;
        long id = runningId;
        cts?.Dispose();   // its task has finished: nothing reads it any more
        PreviewJobResult result = done.Status == TaskStatus.RanToCompletion && done.Result is { } ok
            ? ok
            : new PreviewJobResult(null, PreviewFailure.Fault);
        bool current = id == request && view.State == PreviewState.Loading;
        if (!current || result.Cancelled)
        {
            if (result.Sound != null) Retire(result.Sound);   // opened for a song no longer wanted: never played
            if (queued is { } next && next.Id == request)
            {
                queued = null;
                Start(next.Song, next.Root, next.Id);
            }
            return;
        }
        if (result.Sound == null)
        {
            if (done.Status != TaskStatus.RanToCompletion)
                log.Debug("[Pickles] Headphone mode: the job failed (" + (done.Exception?.GetBaseException().GetType().Name ?? "?") + ").");
            Fail(view.Key, view.Title, result.Failure == PreviewFailure.None ? PreviewFailure.Fault : result.Failure);
            return;
        }
        sound = result.Sound;
        view = view with { State = PreviewState.Playing };
        guard?.Hold();   // before it plays: no frame has both
        sound.Play();
        log.Debug("[Pickles] Headphone mode: playing.");
    }

    private void Fail(SongKey? key, string? title, PreviewFailure failure)
    {
        Silence();
        view = new PreviewView(PreviewState.Failed, key, title, failure);
        log.Info("[Pickles] Headphone mode: couldn't play the song (" + failure + ").");
    }

    /// <summary>Mutes the current sound at once and hands it to the disposer.</summary>
    private void Silence()
    {
        var s = sound;
        sound = null;
        if (s != null) Retire(s);
    }

    private void Retire(IPreviewSound s)
    {
        try { s.Volume = 0; } catch (Exception) { /* closing anyway */ }
        Track(() => s.Dispose());
    }

    // Thread-safe: also called from a late job's continuation.
    private void Track(Action dispose)
    {
        Task t;
        try
        {
            t = disposer(() =>
            {
                try { dispose(); }
                catch (Exception e) { log.Debug("[Pickles] Headphone mode: closing the sound failed (" + e.GetType().Name + ")."); }
            });
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Headphone mode: couldn't hand the sound off (" + e.GetType().Name + ").");
            return;
        }
        lock (outstandingGate)
        {
            outstanding.RemoveAll(x => x.IsCompleted);
            outstanding.Add(t);
        }
    }

    // A job still running at unload: whatever it opens is disposed when it finishes, never played. The continuation is
    // outstanding work, so unload's bounded wait covers a job still opening a device.
    private void DisposeLate(Task<PreviewJobResult> job)
    {
        var continuation = job.ContinueWith(t =>
        {
            if (t.Status == TaskStatus.RanToCompletion && t.Result?.Sound is { } late)
            {
                try { late.Dispose(); }
                catch (Exception e) { log.Debug("[Pickles] Headphone mode: closing the sound failed (" + e.GetType().Name + ")."); }
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        lock (outstandingGate) outstanding.Add(continuation);
    }
}
