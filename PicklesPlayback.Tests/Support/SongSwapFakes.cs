using PicklesPlayback.Interop;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Tests.Support;

/// <summary>The dance's song sound as the swap sees it: one emitter playing <see cref="Covers"/>, held and resumed on
/// request. Every call is recorded in <see cref="Calls"/> ("Hold", "Resume", "Forget"; "Covered" for the path checks).</summary>
internal sealed class FakeSongEmitter : ISongEmitter
{
    public SongEmitterStatus Status { get; set; } = SongEmitterStatus.Ready;
    public string? Covers { get; set; } = SwapSongs.GamePath;
    public bool HoldResult { get; set; } = true;
    public bool ResumeResult { get; set; } = true;
    /// <summary>The sound starts again as soon as it is resumed (false: never, for the NotStarted deadline).</summary>
    public bool StartOnResume { get; set; } = true;
    public bool Held { get; private set; }
    public bool Started { get; set; }
    public List<string> Calls { get; } = new();
    public List<bool> Updates { get; } = new();

    public void Update(bool enabled) => Updates.Add(enabled);

    private readonly Dictionary<string, int> recorded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The cue-play hook saw a new emitter for this path (a dance emote run re-created the song's effect).</summary>
    public void Record(string path = SwapSongs.GamePath) => recorded[path] = recorded.GetValueOrDefault(path) + 1;

    public int Recorded(IReadOnlyCollection<string> gamePaths) =>
        gamePaths.Distinct(StringComparer.OrdinalIgnoreCase).Sum(p => recorded.GetValueOrDefault(p));

    public string? CoveredPath(IReadOnlyCollection<string> gamePaths)
    {
        Calls.Add("Covered");
        if (Covers == null) return null;
        foreach (var p in gamePaths)
            if (string.Equals(p, Covers, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    public bool Hold()
    {
        Calls.Add("Hold");
        if (HoldResult) Held = true;
        Started = false;
        return HoldResult && Held;
    }

    public bool Resume()
    {
        Calls.Add("Resume");
        bool ok = Held && ResumeResult;
        Held = false;
        if (ok && StartOnResume) Started = true;
        return ok;
    }

    public void Forget()
    {
        Calls.Add("Forget");
        Held = false;
        Started = false;
    }

    public void Dispose() => Calls.Add("Dispose");

    /// <summary>The calls that write the game's memory.</summary>
    public List<string> Writes => Calls.Where(c => c is "Hold" or "Resume").ToList();
}

/// <summary>The registry over <see cref="FakeEmitterMemory"/>, as an <see cref="ISongEmitter"/> (the game side without the
/// hooks): what GameSongEmitter does, for the engine tests that need the real hold semantics.</summary>
internal sealed class RegistrySongEmitter : ISongEmitter
{
    public readonly FakeEmitterMemory Memory = new();
    public readonly SongEmitterRegistry Registry;

    public RegistrySongEmitter(params nint[] emitters)
    {
        Registry = new SongEmitterRegistry(Memory);
        foreach (var e in emitters)
        {
            Memory.Clips[e] = e + 0x1000;
            Registry.OnCue(e, SwapSongs.GamePath, 1);
        }
    }

    public SongEmitterStatus Status { get; set; } = SongEmitterStatus.Ready;
    public void Update(bool enabled) { }
    public string? CoveredPath(IReadOnlyCollection<string> gamePaths) => Registry.CoveredPath(gamePaths);
    public int Recorded(IReadOnlyCollection<string> gamePaths) => Registry.Recorded(gamePaths);
    public bool Hold() => Registry.Hold();
    public bool Resume()
    {
        bool ok = Registry.Resume();
        if (ok) Memory.ReplayResumed();   // the game plays the sound again on its next cue
        return ok;
    }
    public bool Started => Registry.Started;
    public void Forget() => Registry.Forget();
    public void Dispose() { }
}

/// <summary>An emitter's fields in a dictionary. <see cref="Writes"/> records each write; <see cref="LockHeldAtStop"/> what
/// <see cref="LockProbe"/> answered at each StopClip.</summary>
internal sealed class FakeEmitterMemory : IEmitterMemory
{
    public readonly Dictionary<nint, float> PlayTimes = new();
    public readonly Dictionary<nint, nint> Clips = new();
    public readonly List<string> Writes = new();
    public readonly List<nint> Stopped = new();
    public readonly List<bool> LockHeldAtStop = new();
    public Func<bool>? LockProbe;

    public float GetPlayTime(nint emitter) => PlayTimes.GetValueOrDefault(emitter);

    public void SetPlayTime(nint emitter, float value)
    {
        Writes.Add($"PlayTime {emitter}={value}");
        PlayTimes[emitter] = value;
    }

    public nint GetClip(nint emitter) => Clips.GetValueOrDefault(emitter);

    /// <summary>Clips that have finished (not playing or loading).</summary>
    public readonly HashSet<nint> Finished = new();

    public bool IsClipActive(nint clip) => !Finished.Contains(clip);

    public void ClearClip(nint emitter)
    {
        Writes.Add($"ClearClip {emitter}");
        Clips[emitter] = 0;
    }

    public void StopClip(nint clip)
    {
        Stopped.Add(clip);
        LockHeldAtStop.Add(LockProbe?.Invoke() ?? false);
    }

    /// <summary>The game re-arms every emitter at PlayTime 0 with a new clip.</summary>
    public void ReplayResumed()
    {
        foreach (var (e, t) in PlayTimes.ToList())
            if (t == 0) Clips[e] = e + 0x2000;
    }
}

/// <summary>Song options that carry their own file, so the swap can find it.</summary>
internal static class SwapSongs
{
    public const string GamePath = "sound/bpmsolona.scd";

    /// <summary>A song option mapping <see cref="GamePath"/> to songs/<paramref name="file"/>.scd.</summary>
    public static OptionInfo Opt(string name, string file, FileKinds kinds = FileKinds.Song, string? source = null) =>
        new(name, new[] { GamePath }, kinds, null, true, new Dictionary<string, string> { [GamePath] = source ?? $"songs/{file}.scd" });

    /// <summary>The full path Penumbra resolves the song's file to under the rig's mod root.</summary>
    public static string Full(string file) => Path.GetFullPath($"C:/mods/M/songs/{file}.scd");
}
