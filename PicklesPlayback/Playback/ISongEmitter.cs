using System.Collections.Generic;

namespace PicklesPlayback.Playback;

/// <summary>Whether the song swap's game hooks are in place (docs/design/song-swap.md).</summary>
public enum SongEmitterStatus { Off, Ready, Unavailable }

/// <summary>
/// The dance's song sound, as the song swap sees it: the local player's live <c>bpm*.scd</c> AVFX sound emitters, which
/// can be held (stopped, kept from replaying) and resumed (replayed, so the game resolves the sound again through
/// Penumbra). The game side is <c>GameSongEmitter</c>; tests use fakes.
/// </summary>
internal interface ISongEmitter
{
    SongEmitterStatus Status { get; }

    /// <summary>Framework tick: creates the hooks once per enable, refreshes the local player cache, clears or prunes
    /// the emitters it knows, and handles a hook fault.</summary>
    void Update(bool enabled);

    /// <summary>The element of <paramref name="gamePaths"/> that a live local emitter plays, or null.</summary>
    string? CoveredPath(IReadOnlyCollection<string> gamePaths);

    /// <summary>New local song emitters recorded for these paths since the hooks went in; never decreases (a dance emote run
    /// that re-creates the song's effect shows up here: docs/design/dance-vfx-swap.md).</summary>
    int Recorded(IReadOnlyCollection<string> gamePaths);

    /// <summary>Stops the live emitters' sound and keeps them from replaying. Idempotent: already-held emitters are left
    /// alone. True when any emitter is held afterwards.</summary>
    bool Hold();

    /// <summary>Lets the held emitters play again from the start, ending the hold. False when none is left.</summary>
    bool Resume();

    /// <summary>A resumed emitter has a sound again.</summary>
    bool Started { get; }

    /// <summary>Ends the hold without replaying anything (a confirmed redraw replaced the emitters).</summary>
    void Forget();

    /// <summary>Replays a hold and removes the hooks.</summary>
    void Dispose();
}

/// <summary>No hooks: the swap is never possible (tests, and the controller's default).</summary>
internal sealed class NullSongEmitter : ISongEmitter
{
    public static readonly NullSongEmitter Instance = new();
    public SongEmitterStatus Status => SongEmitterStatus.Off;
    public void Update(bool enabled) { }
    public string? CoveredPath(IReadOnlyCollection<string> gamePaths) => null;
    public int Recorded(IReadOnlyCollection<string> gamePaths) => 0;
    public bool Hold() => false;
    public bool Resume() => false;
    public bool Started => false;
    public void Forget() { }
    public void Dispose() { }
}
