using System;
using System.Collections.Generic;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Emotes;

internal sealed record PlayEmoteView(bool Enabled, int ConfiguredId, EmoteChoice? Effective, IReadOnlyList<EmoteChoice> Choices,
                                     bool ListLoaded, bool DefaultMissing, bool? Unlocked, bool EmotesOff = false, bool WrongList = false)
{
    public static readonly PlayEmoteView Initial = new(true, 0, null, Array.Empty<EmoteChoice>(), false, false, null);
}

/// <summary>
/// The emote done when Play starts a song from stop: tried from 1 s after the redraw until 5 s after it, played at most once,
/// skipped quietly when it can't run. None of its methods throw.
/// </summary>
internal sealed class PlayEmote(IEmotePlayer player, EmoteCatalog catalog, IClock clock, IGameState game, ILogSink log, EmoteGuard? guard = null)
{
    private readonly EmoteGuard emoteGuard = guard ?? new EmoteGuard(player, log);

    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(5);

    private ushort? pendingId;
    private ushort? playedId;   // the emote we started, until Stop hands it over
    private TimeSpan redrawAt;
    private bool unlockStale = true;
    private bool? unlocked;
    private ushort? unlockFor;

    public bool Pending => pendingId != null;

    /// <summary>On after a game call failed: no more calls this session (shared with the Stop emote).</summary>
    public bool Disabled => emoteGuard.Disabled;

    private bool Off => emoteGuard.Off;

    public void OnPlayStarted(Configuration config)
    {
        if (Off || !config.PlayEmoteEnabled || catalog.Effective(config.PlayEmoteId) is not { } e) return;
        pendingId = e.Id;
        playedId = null;
        redrawAt = clock.Now;
    }

    /// <summary>
    /// A song's dances &amp; VFX changed the dance: run the emote Cue-cumber started again after the redraw, so the new
    /// dance file is used. Only while that emote is still running, and never on a Play from stop (OnPlayStarted runs
    /// then). Keeps the played id, so Stop still hands it over if the re-run doesn't start.
    /// </summary>
    public void OnDanceChanged(Configuration config)
    {
        if (Off || !config.CueRerunEmote || playedId is not { } id || pendingId != null) return;
        if (!emoteGuard.Try(() => player.IsDoing(id), out bool doing) || !doing) return;
        pendingId = id;
        redrawAt = clock.Now;
    }

    public void Cancel() => pendingId = null;

    /// <summary>Playback went idle or to Off without a Stop (the window closed at a song's end, or a command ran past the
    /// queue's end): a later Stop must not end the DJ's own emote.</summary>
    public void ForgetPlayed() => playedId = null;

    /// <summary>
    /// The DJ pressed Stop or the queue ran out: drop a pending emote and hand over the one we started (null when there is none), for the
    /// Stop emote to end. No game call.
    /// </summary>
    public ushort? OnStop()
    {
        pendingId = null;
        var id = playedId;
        playedId = null;
        return id;
    }

    public void Tick(bool songPlaying)
    {
        if (pendingId is not { } id) return;
        if (Off || !songPlaying) { pendingId = null; return; }
        var now = clock.Now;
        if (now < redrawAt + Settle) return;
        if (!game.PlayerPresent)
        {
            if (now >= redrawAt + GiveUp) Drop(id, "couldn't run within 5 s");
            return;
        }
        if (!Guard(() => player.IsUnlocked(id), out bool isUnlocked)) return;
        if (!isUnlocked) { Drop(id, "not unlocked"); return; }
        if (!Guard(() => player.CanPlay(id), out bool can)) return;
        if (can)
        {
            pendingId = null;   // exactly one Play, even if it returns false
            if (Guard(() => player.Play(id), out bool started))
            {
                if (started) playedId = id;
                else log.Debug($"[Pickles] Emote {id} didn't start.");
            }
            return;
        }
        if (now >= redrawAt + GiveUp) Drop(id, "couldn't run within 5 s");
    }

    public void MarkUnlockStale()
    {
        unlockStale = true;
        unlocked = null;
    }

    /// <summary>Asks the game whether the chosen emote is unlocked, on a refresh or after a change.</summary>
    public void Refresh(bool due, bool playerPresent, Configuration config)
    {
        if (!(due || unlockStale) || !playerPresent || !config.PlayEmoteEnabled || Off) return;
        if (catalog.Effective(config.PlayEmoteId) is not { } e) return;
        if (!Guard(() => player.IsUnlocked(e.Id), out bool u)) return;
        (unlocked, unlockFor, unlockStale) = (u, e.Id, false);
    }

    public PlayEmoteView View(Configuration config)
    {
        var effective = catalog.Effective(config.PlayEmoteId);
        bool? shownUnlock = Off || effective == null || unlockFor != effective.Id ? null : unlocked;
        return new PlayEmoteView(config.PlayEmoteEnabled, config.PlayEmoteId, effective, catalog.Choices, catalog.Loaded,
                                 catalog.Loaded && config.PlayEmoteId == 0 && catalog.DefaultId == null, shownUnlock, Off,
                                 WrongList: config.PlayEmoteId != 0 && catalog.IsExpression(config.PlayEmoteId));
    }

    private void Drop(ushort id, string why)
    {
        pendingId = null;
        log.Debug($"[Pickles] Emote {id} skipped: {why}.");
    }

    private bool Guard(Func<bool> call, out bool result)
    {
        if (emoteGuard.Try(call, out result)) return true;
        pendingId = null;
        return false;
    }
}
