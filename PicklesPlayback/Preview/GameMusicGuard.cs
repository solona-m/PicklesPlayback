using System;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Preview;

/// <summary>The game's BGM mute flag, the one <c>/bgm</c> toggles. Implemented over Dalamud in <c>Interop/GameMusic.cs</c>.</summary>
internal interface IGameMusic
{
    /// <summary>Reads the flag. False when it can't be read.</summary>
    bool TryGetMuted(out bool muted);

    /// <summary>Writes it. May throw (including a refused off-thread mute); the guard catches.</summary>
    void SetMuted(bool muted);
}

/// <summary>
/// Mutes the game's music while a headphone preview plays and only ever undoes its own mute
/// (docs/design/headphone-mode.md). <see cref="Hold"/> mutes once per hold, and only music that is on; music the DJ had
/// already muted is theirs. <see cref="Watch"/> drops the claim when the music is turned back on (the DJ typed /bgm, or
/// the settings window), so it is neither muted again nor touched at the end. <see cref="Release"/> unmutes only on the
/// claim. Nothing here throws. Main thread only.
/// </summary>
internal sealed class GameMusicGuard(IGameMusic music, ILogSink log)
{
    private const string Prefix = "[Pickles] Headphone mode: ";

    /// <summary>A preview is holding the music down (set before the game is touched, so a failed hold isn't retried).</summary>
    public bool Held { get; private set; }

    /// <summary>The claim: Cue-cumber wrote the mute and nobody has undone it.</summary>
    public bool MutedByUs { get; private set; }

    public void Hold()
    {
        if (Held) return;
        Held = true;
        try
        {
            if (!music.TryGetMuted(out bool muted))
            {
                log.Debug(Prefix + "couldn't read the game's music setting.");
                return;
            }
            if (muted)
            {
                log.Debug(Prefix + "the game's music was already muted; leaving it.");
                return;
            }
            music.SetMuted(true);
            MutedByUs = true;
            log.Debug(Prefix + "muted the game's music.");
        }
        catch (Exception e)
        {
            log.Debug(Prefix + "couldn't mute the game's music (" + e.GetType().Name + ").");
        }
    }

    public void Watch()
    {
        if (!MutedByUs) return;
        try
        {
            if (music.TryGetMuted(out bool muted) && !muted)
            {
                MutedByUs = false;
                log.Debug(Prefix + "the game's music was turned back on; leaving it to you.");
            }
        }
        catch (Exception) { /* unreadable: nothing changes */ }
    }

    public void Release()
    {
        Held = false;
        if (!MutedByUs) return;
        MutedByUs = false;
        try
        {
            bool read;
            bool muted;
            try { read = music.TryGetMuted(out muted); }
            catch (Exception) { read = false; muted = true; }
            if (read && !muted) return;   // already on: nothing to undo
            music.SetMuted(false);
            log.Debug(Prefix + "the game's music is back.");
        }
        catch (Exception e)
        {
            log.Warning(Prefix + "couldn't bring the game's music back (" + e.GetType().Name + "); type /bgm.");
        }
    }
}
