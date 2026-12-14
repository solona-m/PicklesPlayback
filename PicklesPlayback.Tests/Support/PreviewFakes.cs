using NAudio.Wave;
using PicklesPlayback.Library;
using PicklesPlayback.Preview;

namespace PicklesPlayback.Tests.Support;

/// <summary>The real Ogg Vorbis tone headphone mode's decode tests use.</summary>
internal static class VorbisFixture
{
    // Fixtures/sine-440.ogg: a 1 s, 44.1 kHz stereo 440 Hz tone at half scale (no copyright), made with Python
    // soundfile (libsndfile) in a scratch venv:
    //   t = np.arange(44100) / 44100; x = 0.5 * np.sin(2 * np.pi * 440 * t)
    //   sf.write('sine-440.ogg', np.stack([x, x], 1), 44100, format='OGG', subtype='VORBIS')
    public static byte[] Ogg() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sine-440.ogg"));

    public static Song SongOf(string modDir, string source, string name = "Tone - Test (120 BPM) (00:00:01)") =>
        new(new SongKey(modDir, "G", name), modDir, SongNameParser.Parse(name), ["sound/bpmloop.scd"], SongFlag.None,
            new Dictionary<string, string> { ["sound/bpmloop.scd"] = source });
}

internal sealed class FakePreviewSound : IPreviewSound
{
    private readonly List<string> events;
    public FakePreviewSound(List<string> events, int id) { this.events = events; Id = id; }
    public int Id { get; }
    public int Plays { get; private set; }
    public float? LastVolume { get; private set; }
    public int Disposals { get; private set; }
    public int? DisposeThread { get; private set; }
    public bool Finished { get; set; }
    public bool Failed { get; set; }
    public bool ThrowOnVolume { get; set; }
    public bool ThrowOnDispose { get; set; }
    public TimeSpan Position { get; set; }
    public TimeSpan Length { get; set; } = TimeSpan.FromSeconds(200);
    public bool SeekFails { get; set; }
    public bool ThrowOnSeek { get; set; }
    public List<TimeSpan> Seeks { get; } = new();
    public bool Seek(TimeSpan to)
    {
        if (ThrowOnSeek) throw new IOException("seek");
        Seeks.Add(to);
        events.Add($"seek {Id} {to.TotalSeconds:0.##}");
        if (SeekFails) return false;
        Position = to;
        return true;
    }
    public void Play() { Plays++; events.Add($"play {Id}"); }
    public float Volume
    {
        set
        {
            if (ThrowOnVolume && value > 0) throw new InvalidOperationException("volume");
            LastVolume = value;
            events.Add($"volume {Id} {value:0.##}");
        }
    }
    public void Dispose()
    {
        if (ThrowOnDispose) { events.Add($"dispose {Id} threw"); throw new IOException("device"); }
        Disposals++;
        DisposeThread = Environment.CurrentManagedThreadId;
        events.Add($"dispose {Id}");
    }
}

/// <summary>
/// Records each Open (the bytes it got) and hands out <see cref="FakePreviewSound"/>s; can throw instead. <see cref="DuringOpen"/>
/// runs inside Open, after the sound exists and before it is returned: a press, stop or unload that lands while the
/// device is opening.
/// </summary>
internal sealed class FakePreviewAudio : IPreviewAudio
{
    public List<string> Events { get; } = new();
    public List<FakePreviewSound> Sounds { get; } = new();
    public List<byte[]> Opened { get; } = new();
    public Exception? Throw { get; set; }
    public Action? DuringOpen { get; set; }

    public IPreviewSound Open(ReadOnlyMemory<byte> ogg)
    {
        FakePreviewSound s;
        lock (this)
        {
            Opened.Add(ogg.ToArray());
            if (Throw != null) throw Throw;
            s = new FakePreviewSound(Events, Sounds.Count + 1);
            Sounds.Add(s);
            Events.Add($"open {s.Id}");
        }
        var during = DuringOpen;
        DuringOpen = null;   // once
        during?.Invoke();
        return s;
    }
}

/// <summary>Holds each preview job until the test runs it.</summary>
internal sealed class PreviewRunner
{
    private readonly List<(Func<PreviewJobResult> Work, TaskCompletionSource<PreviewJobResult> Done)> pending = new();
    public int Invoked { get; private set; }
    public int Pending => pending.Count;
    /// <summary>Runs after a job's work returned and before its task completes (once).</summary>
    public Action? BeforeComplete { get; set; }

    public Task<PreviewJobResult> Run(Func<PreviewJobResult> work)
    {
        Invoked++;
        var tcs = new TaskCompletionSource<PreviewJobResult>();
        pending.Add((work, tcs));
        return tcs.Task;
    }

    public void RunAll()
    {
        var now = pending.ToList();
        pending.Clear();
        foreach (var (work, done) in now)
        {
            PreviewJobResult result;
            try { result = work(); }
            catch (Exception e) { done.SetException(e); continue; }
            var before = BeforeComplete;
            BeforeComplete = null;
            before?.Invoke();
            done.SetResult(result);
        }
    }
}

/// <summary>Holds each disposal until the test runs it (or runs them at once with <see cref="Immediate"/>).</summary>
internal sealed class PreviewDisposer
{
    private readonly List<(Action Work, TaskCompletionSource Done)> pending = new();
    public bool Immediate { get; set; }
    public bool Never { get; set; }
    public int Handed { get; private set; }
    public int Pending { get { lock (pending) return pending.Count; } }

    public Task Dispose(Action work)
    {
        lock (pending)
        {
            Handed++;
            if (Immediate) { work(); return Task.CompletedTask; }
            var tcs = new TaskCompletionSource();
            if (!Never) pending.Add((work, tcs));
            return tcs.Task;
        }
    }

    public void RunAll()
    {
        List<(Action Work, TaskCompletionSource Done)> now;
        lock (pending) { now = pending.ToList(); pending.Clear(); }
        foreach (var (work, done) in now) { work(); done.SetResult(); }
    }
}

/// <summary>A wave player that records its calls, can fail Init, and raises PlaybackStopped on demand.</summary>
internal sealed class FakeWavePlayer : IWavePlayer
{
    private readonly List<string> log;
    public FakeWavePlayer(List<string> log) => this.log = log;
    public bool ThrowOnInit { get; set; }
    public IWaveProvider? Source { get; private set; }
    public event EventHandler<StoppedEventArgs>? PlaybackStopped;
    public PlaybackState PlaybackState { get; private set; }
    public float Volume { get; set; } = 1f;
    public WaveFormat OutputWaveFormat => Source?.WaveFormat ?? new WaveFormat();
    public void Init(IWaveProvider waveProvider)
    {
        log.Add("init");
        if (ThrowOnInit) throw new InvalidOperationException("no device");
        Source = waveProvider;
    }
    public void Play() { log.Add("play"); PlaybackState = PlaybackState.Playing; }
    public void Pause() => log.Add("pause");
    public void Stop() { log.Add("stop"); PlaybackState = PlaybackState.Stopped; }
    public void Dispose() => log.Add("output dispose");
    public int Subscribers => PlaybackStopped?.GetInvocationList().Length ?? 0;
    public void RaiseStopped(Exception? e = null) => PlaybackStopped?.Invoke(this, new StoppedEventArgs(e));
}

/// <summary>The game's BGM mute flag (/bgm): scriptable reads and writes, recorded into a shared event list.</summary>
internal sealed class FakeGameMusic(List<string>? events = null) : IGameMusic
{
    public List<string> Events { get; } = events ?? new();
    public bool Muted { get; set; }
    public bool ReadFails { get; set; }
    public bool ReadThrows { get; set; }
    public Exception? WriteThrows { get; set; }
    public Exception? MuteThrows { get; set; }
    public int Reads { get; private set; }
    public List<bool> Writes { get; } = new();

    public bool TryGetMuted(out bool muted)
    {
        Reads++;
        if (ReadThrows) throw new InvalidOperationException("read");
        muted = Muted;
        return !ReadFails;
    }

    public void SetMuted(bool muted)
    {
        if (muted && MuteThrows != null) throw MuteThrows;
        if (WriteThrows != null) throw WriteThrows;
        Writes.Add(muted);
        Muted = muted;
        Events.Add($"bgm {(muted ? "true" : "false")}");
    }
}
