using System;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Emotes;

/// <summary>
/// The emote done when Stop is pressed, or the queue runs out (which acts as Stop), while the character is still in the On Play emote Cue-cumber started. It runs
/// through the game, so people synced to the DJ see the dance end too; ending the loop locally only changes the DJ's own
/// screen. So it runs at once, while the character is still in the loop: run after a local end, it left synced players
/// seeing the dance go on, and their sync plugin's redraw started its effects again (a synced player's log, build 29).
/// If it can't run then, the loop is ended locally and the emote tried after the redraw.
/// Either way the loop has ended before the Stop redraw, which waits <see cref="EffectStop"/>: when a dance ends, the
/// game signals its effects (trigger 0, which runs the effect's own kill clip), partly on later frames. A redraw
/// on the very next frame likely loses that signal, and an effect that never got it stays on the character.
/// Tried after the redraw, the emote waits 1 s and gives up 2 s after it. Outcomes are logged at Info, for saved logs.
/// None of its methods throw.
/// </summary>
internal sealed class StopEmote(IEmotePlayer player, EmoteCatalog catalog, IClock clock, IGameState game, ILogSink log, EmoteGuard guard)
{
    public static readonly TimeSpan Settle = PlayEmote.Settle;
    public static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(2);

    /// <summary>How long the Stop redraw waits after the dance was ended, for its effects to get the game's stop signal.</summary>
    public static readonly TimeSpan EffectStop = TimeSpan.FromSeconds(0.5);

    /// <summary>After the emote ran from the loop, how long the game has to leave the loop itself before it is ended locally.</summary>
    public static readonly TimeSpan LoopCheck = TimeSpan.FromSeconds(0.4);

    // Skip reasons: fixed text, emote ids only.
    internal const string NoCharacter = "no character";
    internal const string NotDancingAtStop = "not dancing at Stop";
    internal const string EndedBeforeRun = "the On Play emote ended before it could run";
    internal const string Blocked = "couldn't run within 2 s";
    internal const string NotUnlocked = "not unlocked";
    internal const string DidNotStart = "didn't start";
    internal const string SameAsDance = "same as the On Play emote";
    internal const string Resumed = "playback resumed";
    internal const string Unticked = "setting unticked";
    internal const string SilenceLost = "the redraw that ends the song didn't happen";

    private (ushort Loop, ushort Emote)? pending;
    private TimeSpan? anchor;   // the first frame after the switch to silence (the Stop redraw)
    private (ushort Loop, TimeSpan At)? check;   // the emote ran from the loop: end it locally then if it is still on
    private bool ended;         // the dance was ended locally before the Stop redraw
    private bool movedOn;       // since that redraw the DJ walked off or did something else (kept, even if they stop again)
    private bool danceEnded;    // a local stop went through since the last TakeDanceEnded
    private bool unlockStale = true;
    private bool? unlocked;
    private ushort? unlockFor;

    public bool Pending => pending != null;

    /// <summary>True once after the dance was ended locally, for the caller to hold the redraw.</summary>
    public bool TakeDanceEnded()
    {
        bool was = danceEnded;
        danceEnded = false;
        return was;
    }

    /// <summary>A silence was accepted; <paramref name="loopId"/> is the On Play emote we started, or null.</summary>
    /// <param name="bow">Stop was pressed, or the queue ran out: the On Stop emote may run. False (Next past the last song,
    /// every song failing): only our dance is ended, locally.</param>
    public void OnStop(ushort? loopId, Configuration config, bool bow = true)
    {
        if (loopId is not { } loop || guard.Off) return;
        if (pending != null) return;   // a second Stop during the wait changes nothing
        if (!bow || !config.StopEmoteEnabled || catalog.EffectiveStop(config.StopEmoteId) is not { } e)
        {
            LocalStop(loop);
            return;
        }
        if (e.Id == loop)
        {
            Skip(e.Id, SameAsDance);
            LocalStop(loop);
            return;
        }
        if (!game.PlayerPresent) { Skip(e.Id, NoCharacter); return; }
        if (!guard.Try(() => player.IsDoing(loop), out bool doing) || guard.Off) return;   // the player can fail without throwing
        if (!doing) { Skip(e.Id, NotDancingAtStop); return; }
        pending = (loop, e.Id);
        anchor = null;
        ended = movedOn = false;
    }

    /// <summary>The accepted silence never got its redraw: no emote for a song that may still be heard.</summary>
    public void Abandon()
    {
        if (pending is { } p) Drop(p.Emote, SilenceLost);
    }

    /// <param name="stopSwitching">Playback is still switching to silence (the Stop redraw hasn't happened yet).</param>
    /// <param name="playbackResumed">Play, Next, Prev or a row's Play made playback active again.</param>
    public void Tick(bool stopSwitching, bool playbackResumed)
    {
        CheckLoop();
        if (pending is not { } p) return;
        if (guard.Off) { pending = null; return; }
        // Next, Prev or a Play don't always re-run the On Play emote: end the dance locally, as Stop did before.
        if (playbackResumed) { Fallback(p, Resumed); return; }
        if (stopSwitching) { EndBeforeRedraw(p); return; }
        var now = clock.Now;
        anchor ??= now;
        // Asked from the redraw on, not before: the game may still name the ended dance in the first frames after the stop.
        if (ended && !movedOn && game.PlayerPresent && !Call(() => player.HasMovedOn(p.Loop), out movedOn)) return;
        if (now < anchor + Settle) return;
        bool late = now >= anchor + GiveUp;
        if (!game.PlayerPresent)
        {
            if (late) Drop(p.Emote, NoCharacter);
            return;
        }
        if (!Call(() => player.IsDoing(p.Loop), out bool doing)) return;
        // We ended the dance ourselves, so not dancing is expected: skip only when the DJ has gone on to something else.
        if (movedOn || (!doing && !ended)) { Drop(p.Emote, EndedBeforeRun); return; }
        if (!Call(() => player.IsUnlocked(p.Emote), out bool isUnlocked)) return;
        if (!isUnlocked) { Fallback(p, NotUnlocked); return; }
        if (!Call(() => player.CanPlay(p.Emote), out bool can)) return;
        if (can)
        {
            pending = null;   // exactly one Play, even if it returns false
            if (!guard.Try(() => player.Play(p.Emote), out bool started)) return;
            if (!started) Fallback(p, DidNotStart);
            else log.Info($"[Pickles] Stop emote {p.Emote} ran; the dance was {(!ended ? "still running" : doing ? "ended before the redraw but running again" : "ended before the redraw")}.");
            return;
        }
        if (late) Fallback(p, Blocked);
    }

    /// <summary>Only from unticking the setting: a pending Stop emote becomes the local stop, now.</summary>
    public void SettingUnticked()
    {
        if (pending is { } p) Fallback(p, Unticked);
    }

    /// <summary>Unload: drop a pending Stop emote with no game call.</summary>
    public void Cancel()
    {
        pending = null;
        check = null;
    }

    public void MarkUnlockStale()
    {
        unlockStale = true;
        unlocked = null;
    }

    /// <summary>Asks the game whether the chosen Stop emote is unlocked, on a refresh or after a change.</summary>
    public void Refresh(bool due, bool playerPresent, Configuration config)
    {
        if (!(due || unlockStale) || !playerPresent || !config.StopEmoteEnabled || guard.Off) return;
        if (catalog.EffectiveStop(config.StopEmoteId) is not { } e) return;
        if (!guard.Try(() => player.IsUnlocked(e.Id), out bool u)) return;
        (unlocked, unlockFor, unlockStale) = (u, e.Id, false);
    }

    public PlayEmoteView View(Configuration config)
    {
        var effective = catalog.EffectiveStop(config.StopEmoteId);
        bool off = guard.Off;
        bool? shownUnlock = off || effective == null || unlockFor != effective.Id ? null : unlocked;
        return new PlayEmoteView(config.StopEmoteEnabled, config.StopEmoteId, effective, catalog.Choices, catalog.Loaded,
                                 catalog.Loaded && config.StopEmoteId == 0 && catalog.StopDefaultId == null, shownUnlock, off,
                                 WrongList: config.StopEmoteId != 0 && catalog.IsExpression(config.StopEmoteId));
    }

    // Playback accepted the silence and its redraw comes next frame at the earliest. A character gone meanwhile (a
    // loading screen) comes back not dancing, so there is nothing left for the emote to end.
    private void EndBeforeRedraw((ushort Loop, ushort Emote) p)
    {
        if (!game.PlayerPresent) { Drop(p.Emote, NoCharacter); return; }
        if (ended) return;
        if (!Call(() => player.IsDoing(p.Loop), out bool doing)) return;
        if (!doing) { Drop(p.Emote, EndedBeforeRun); return; }
        if (!Call(() => player.IsUnlocked(p.Emote), out bool isUnlocked)) return;
        if (!isUnlocked) { Fallback(p, NotUnlocked); return; }
        if (!Call(() => player.CanPlay(p.Emote), out bool can)) return;
        if (can)
        {
            pending = null;   // exactly one Play, even if it returns false
            if (!guard.Try(() => player.Play(p.Emote), out bool started)) return;
            if (!started) { Fallback(p, DidNotStart); return; }
            danceEnded = true;
            check = (p.Loop, clock.Now + LoopCheck);
            log.Info($"[Pickles] Stop emote {p.Emote} ran before the redraw, from the dance.");
            return;
        }
        if (!Call(() => player.StopIfDoing(p.Loop), out bool stopped)) return;
        if (!stopped) { Drop(p.Emote, EndedBeforeRun); return; }
        ended = danceEnded = true;
        log.Info($"[Pickles] Emote {p.Loop} stopped.");
    }

    // The redraw would start a loop that is still on again, with its effects. Ending it here holds the redraw again.
    private void CheckLoop()
    {
        if (check is not { } c || clock.Now < c.At) return;
        check = null;
        if (!guard.Off && game.PlayerPresent) LocalStop(c.Loop);
    }

    // A failed call drops the wait, whether it threw or the player turned itself off and answered false.
    private bool Call(Func<bool> call, out bool result)
    {
        if (guard.Try(call, out result) && !guard.Off) return true;
        pending = null;
        return false;
    }

    private void Fallback((ushort Loop, ushort Emote) p, string why)
    {
        Drop(p.Emote, why);
        if (!ended) LocalStop(p.Loop);
    }

    private void Drop(ushort emote, string why)
    {
        pending = null;
        Skip(emote, why);
    }

    private void Skip(ushort emote, string why) => log.Info($"[Pickles] Stop emote {emote} skipped: {why}.");

    // Today's stop: ends the loop on the DJ's own screen only.
    private void LocalStop(ushort loop)
    {
        if (!guard.Try(() => player.StopIfDoing(loop), out bool stopped) || !stopped) return;
        danceEnded = true;
        log.Info($"[Pickles] Emote {loop} stopped.");
    }
}
