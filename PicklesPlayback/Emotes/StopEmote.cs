using System;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Emotes;

/// <summary>
/// The emote done when Stop is pressed, or the queue runs out (which acts as Stop), while the character is still in the On Play emote Cue-cumber started. It runs
/// through the game, so people synced to the DJ see the dance end too; ending the loop locally only changes the DJ's own
/// screen. Waits 1 s after the Stop redraw, gives up 2 s after it, and falls back to the local stop when it can't run.
/// None of its methods throw.
/// </summary>
internal sealed class StopEmote(IEmotePlayer player, EmoteCatalog catalog, IClock clock, IGameState game, ILogSink log, EmoteGuard guard)
{
    public static readonly TimeSpan Settle = PlayEmote.Settle;
    public static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(2);

    // Debug reasons: fixed text, emote ids only.
    internal const string NoCharacter = "no character";
    internal const string NotDancingAtStop = "not dancing at Stop";
    internal const string EndedBeforeRun = "the On Play emote ended before it could run";
    internal const string Blocked = "couldn't run within 2 s";
    internal const string NotUnlocked = "not unlocked";
    internal const string DidNotStart = "didn't start";
    internal const string SameAsDance = "same as the On Play emote";
    internal const string Resumed = "playback resumed";
    internal const string Unticked = "setting unticked";

    private (ushort Loop, ushort Emote)? pending;
    private TimeSpan? anchor;   // the first frame after the switch to silence (the Stop redraw)
    private bool unlockStale = true;
    private bool? unlocked;
    private ushort? unlockFor;

    public bool Pending => pending != null;

    /// <summary>The DJ pressed Stop, or the queue ran out; <paramref name="loopId"/> is the On Play emote we started, or null.</summary>
    public void OnStop(ushort? loopId, Configuration config)
    {
        if (loopId is not { } loop || guard.Off) return;
        if (pending != null) return;   // a second Stop during the wait changes nothing
        if (!config.StopEmoteEnabled || catalog.EffectiveStop(config.StopEmoteId) is not { } e)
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
    }

    /// <param name="stopSwitching">Playback is still switching to silence (the Stop redraw hasn't happened yet).</param>
    /// <param name="playbackResumed">Play, Next, Prev or a row's Play made playback active again.</param>
    public void Tick(bool stopSwitching, bool playbackResumed)
    {
        if (pending is not { } p) return;
        if (guard.Off) { pending = null; return; }
        // Next, Prev or a Play don't always re-run the On Play emote: end the dance locally, as Stop did before.
        if (playbackResumed) { Fallback(p, Resumed); return; }
        if (stopSwitching) return;
        var now = clock.Now;
        anchor ??= now;
        if (now < anchor + Settle) return;
        bool late = now >= anchor + GiveUp;
        if (!game.PlayerPresent)
        {
            if (late) Drop(p.Emote, NoCharacter);
            return;
        }
        if (!Call(() => player.IsDoing(p.Loop), out bool doing)) return;
        if (!doing) { Drop(p.Emote, EndedBeforeRun); return; }
        if (!Call(() => player.IsUnlocked(p.Emote), out bool isUnlocked)) return;
        if (!isUnlocked) { Fallback(p, NotUnlocked); return; }
        if (!Call(() => player.CanPlay(p.Emote), out bool can)) return;
        if (can)
        {
            pending = null;   // exactly one Play, even if it returns false
            if (!guard.Try(() => player.Play(p.Emote), out bool started)) return;
            if (!started) Fallback(p, DidNotStart);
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
    public void Cancel() => pending = null;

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
        LocalStop(p.Loop);
    }

    private void Drop(ushort emote, string why)
    {
        pending = null;
        Skip(emote, why);
    }

    private void Skip(ushort emote, string why) => log.Debug($"[Pickles] Stop emote {emote} skipped: {why}.");

    // Today's stop: ends the loop on the DJ's own screen only.
    private void LocalStop(ushort loop)
    {
        if (guard.Try(() => player.StopIfDoing(loop), out bool stopped) && stopped) log.Debug($"[Pickles] Emote {loop} stopped.");
    }
}
