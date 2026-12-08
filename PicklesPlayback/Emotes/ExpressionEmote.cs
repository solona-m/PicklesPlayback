using System;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Emotes;

/// <summary>
/// The expression done after each song start's redraw, which clears the face. Tried from 1 s after the redraw, after
/// the On Play emote when that is still to run, and given up 3 s after the redraw (or 2 s after the On Play emote stopped
/// holding it, whichever is later). At most one per redraw; a newer song start replaces it. Never redraws. None of its
/// methods throw.
/// </summary>
internal sealed class ExpressionEmote(IEmotePlayer player, EmoteCatalog catalog, IClock clock, IGameState game, ILogSink log, EmoteGuard guard)
{
    public static readonly TimeSpan Settle = PlayEmote.Settle;
    public static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan HoldGiveUp = TimeSpan.FromSeconds(2);

    // Debug reasons: fixed text, emote ids only.
    internal const string NotUnlocked = "not unlocked";
    internal const string Blocked = "couldn't run in time";
    internal const string NoCharacter = "no character";
    internal const string DidNotStart = "didn't start";

    private ushort? pending;
    private TimeSpan anchor;          // the song start's redraw
    private bool held;                // waited for the On Play emote
    private TimeSpan? holdClearedAt;
    private bool unlockStale = true;
    private bool? unlocked;
    private ushort? unlockFor;

    public bool Pending => pending != null;

    /// <summary>A song start's redraw: arm the expression, replacing any older one.</summary>
    public void OnSongStarted(Configuration config)
    {
        pending = null;
        if (guard.Off || !config.ExpressionEmoteEnabled || catalog.EffectiveExpression(config.ExpressionEmoteId) is not { } e) return;
        (pending, anchor, held, holdClearedAt) = (e.Id, clock.Now, false, null);
    }

    /// <param name="songPlaying">The song is playing (not switching, stopping or interrupted).</param>
    /// <param name="holdForDance">The On Play emote is still to run: it goes first.</param>
    public void Tick(bool songPlaying, bool holdForDance)
    {
        if (pending is not { } id) return;
        if (guard.Off || !songPlaying) { pending = null; return; }
        var now = clock.Now;
        if (holdForDance) { held = true; return; }
        if (held) holdClearedAt ??= now;
        if (now < anchor + Settle) return;
        var deadline = anchor + GiveUp;
        if (holdClearedAt is { } c && c + HoldGiveUp > deadline) deadline = c + HoldGiveUp;
        bool late = now >= deadline;
        if (!game.PlayerPresent)
        {
            if (late) Drop(id, NoCharacter);
            return;
        }
        if (!Call(() => player.IsUnlocked(id), out bool isUnlocked)) return;
        if (!isUnlocked) { Drop(id, NotUnlocked); return; }
        if (!Call(() => player.CanPlay(id), out bool can)) return;
        if (can)
        {
            pending = null;   // exactly one Play, even if it returns false
            if (guard.Try(() => player.Play(id), out bool started) && !guard.Off && !started) Skip(id, DidNotStart);
            return;
        }
        if (late) Drop(id, Blocked);
    }

    /// <summary>Unticked, or unload: drop a pending expression with no game call.</summary>
    public void Cancel() => pending = null;

    public void MarkUnlockStale()
    {
        unlockStale = true;
        unlocked = null;
    }

    /// <summary>Asks the game whether the chosen expression is unlocked, on a refresh or after a change.</summary>
    public void Refresh(bool due, bool playerPresent, Configuration config)
    {
        if (!(due || unlockStale) || !playerPresent || !config.ExpressionEmoteEnabled || guard.Off) return;
        if (catalog.EffectiveExpression(config.ExpressionEmoteId) is not { } e) return;
        if (!guard.Try(() => player.IsUnlocked(e.Id), out bool u) || guard.Off) return;
        (unlocked, unlockFor, unlockStale) = (u, e.Id, false);
    }

    public PlayEmoteView View(Configuration config)
    {
        int id = config.ExpressionEmoteId;
        var effective = catalog.EffectiveExpression(id);
        bool off = guard.Off;
        bool? shownUnlock = off || effective == null || unlockFor != effective.Id ? null : unlocked;
        return new PlayEmoteView(config.ExpressionEmoteEnabled, id, effective, catalog.ExpressionChoices, catalog.Loaded,
                                 catalog.Loaded && id == 0 && catalog.ExpressionDefaultId == null && catalog.ExpressionChoices.Count > 0,
                                 shownUnlock, off, WrongList: id != 0 && catalog.Find(id) != null && !catalog.IsExpression(id));
    }

    // A failed call drops it, whether it threw or the player turned itself off and answered false.
    private bool Call(Func<bool> call, out bool result)
    {
        if (guard.Try(call, out result) && !guard.Off) return true;
        pending = null;
        return false;
    }

    private void Drop(ushort id, string why)
    {
        pending = null;
        Skip(id, why);
    }

    private void Skip(ushort id, string why) => log.Debug($"[Pickles] Expression {id} skipped: {why}.");
}
