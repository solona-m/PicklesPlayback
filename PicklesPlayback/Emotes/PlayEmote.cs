using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Emotes;

internal sealed record PlayEmoteView(bool Enabled, int ConfiguredId, EmoteChoice? Effective, IReadOnlyList<EmoteChoice> Choices,
                                     bool ListLoaded, bool DefaultMissing, bool? Unlocked, bool EmotesOff = false, bool WrongList = false)
{
    public static readonly PlayEmoteView Initial = new(true, 0, null, Array.Empty<EmoteChoice>(), false, false, null);
}

/// <summary>What became of the last On Play emote or loop restart, for the song start line (docs/design/song-start-log.md).</summary>
/// <param name="For">When the redraw it belongs to was made.</param>
/// <param name="RanAt">When it ran; null when it hasn't, or didn't.</param>
internal readonly record struct EmoteRun(TimeSpan For, bool Pending, TimeSpan? RanAt, string Text);

/// <summary>
/// The emote done when Play starts a song from stop: tried from 1 s after the redraw until 5 s after it, played at most once,
/// skipped quietly when it can't run. After a dance change only its loop animation is restarted, on this client (no intro,
/// nothing sent to the server). A song's own dance may replace another emote than the chosen one: that emote is done instead, once,
/// and the On Play emote again when a song goes back (docs/design/dances-and-vfx.md, "Which emote is danced"). With Change dances and
/// VFX without redrawing me, it also runs that emote again on request
/// (<see cref="IDanceRerunner"/>: docs/design/dance-vfx-swap.md). None of its methods throw.
/// </summary>
internal sealed class PlayEmote(IEmotePlayer player, EmoteCatalog catalog, IClock clock, IGameState game, ILogSink log, EmoteGuard? guard = null)
    : IDanceRerunner
{
    private readonly EmoteGuard emoteGuard = guard ?? new EmoteGuard(player, log);

    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(5);

    /// <summary>The run waiting for the settle: the full emote, or (LoopOnly) its loop restarted after a dance change.
    /// <paramref name="Cue"/>: the cued dance's emote it is for; null: the On Play one.</summary>
    private readonly record struct PendingRun(ushort Id, bool LoopOnly, ushort? Cue);

    private PendingRun? pending;
    private ushort? playedId;   // the emote we started, until Stop hands it over
    private ushort? playedCue;  // the cued dance's emote now running; null: the On Play one, or a chosen one in its place
    private ushort? onPlayId;   // the On Play emote as chosen at the last Play: a later choice counts from the next one
    private TimeSpan redrawAt;
    private bool unlockStale = true;
    private bool? unlocked;
    private ushort? unlockFor;

    public bool Pending => pending != null;

    /// <summary>The last run asked for, also when it was never tried: the reasons go into the song start line.</summary>
    public EmoteRun Latest { get; private set; } = new(TimeSpan.MinValue, false, null, "");

    /// <summary>On after a game call failed: no more calls this session (shared with the Stop emote).</summary>
    public bool Disabled => emoteGuard.Disabled;

    private bool Off => emoteGuard.Off;

    /// <summary>The emote of the newest cued dance that replaces one; null: the On Play emote (also when that dance replaces it).</summary>
    /// <param name="dances">The cued dances in force, newest first: the game paths of each.</param>
    private ushort? WantedCue(IReadOnlyList<IReadOnlyList<string>> dances, ushort? onPlay)
    {
        foreach (var dance in dances)
        {
            var emotes = catalog.DanceEmotes(dance);
            if (emotes.Count == 0) continue;
            if (onPlay is { } p && emotes.Contains(p)) return null;
            foreach (var id in emotes)
                if (emoteGuard.Try(() => player.IsUnlocked(id), out bool has) && has) return id;
            return null;
        }
        return null;
    }

    /// <summary>The emote a Play from stop would do now; null when none.</summary>
    public ushort? AtPlay(Configuration config, IReadOnlyList<IReadOnlyList<string>> dances)
    {
        if (Off || !config.PlayEmoteEnabled) return null;
        var onPlay = catalog.Effective(config.PlayEmoteId)?.Id;
        return WantedCue(dances, onPlay) ?? onPlay;
    }

    /// <summary>These dances need another emote than the one Cue-cumber runs, or is about to: only a redraw and that emote show it.</summary>
    public bool WouldSwitch(Configuration config, IReadOnlyList<IReadOnlyList<string>> dances)
    {
        if (Off || !config.PlayEmoteEnabled || (playedId == null && pending == null)) return false;
        if (!config.CueRerunEmote && playedId != null) return false;   // before the first emote has run, it is still Play's to choose
        var wanted = WantedCue(dances, onPlayId);
        if (wanted == (pending is { } p ? p.Cue : playedCue) || (wanted ?? onPlayId) is not { } next) return false;
        if (!emoteGuard.Try(() => player.IsUnlocked(next), out bool has) || !has) return false;   // it would never run: the emote now running goes on
        return playedId is not { } id || (emoteGuard.Try(() => player.IsDoing(id), out bool doing) && doing);
    }

    public void OnPlayStarted(Configuration config, IReadOnlyList<IReadOnlyList<string>> dances)
    {
        Asked();
        if (Off) { NotRun(EmotesOff); return; }
        if (!config.PlayEmoteEnabled) { NotRun("it is turned off"); return; }
        onPlayId = catalog.Effective(config.PlayEmoteId)?.Id;
        var cue = WantedCue(dances, onPlayId);
        if ((cue ?? onPlayId) is not { } id) { NotRun("no emote is chosen"); return; }
        pending = new PendingRun(id, LoopOnly: false, cue);
        playedId = playedCue = null;
        redrawAt = clock.Now;
    }

    /// <summary>
    /// A song's dances &amp; VFX changed the dance: restart the loop of the emote Cue-cumber started, after the redraw, so the
    /// new dance file is used without the emote's intro and without sending the emote to the server again. Only while that
    /// emote is still running, and never on a Play from stop (OnPlayStarted runs then). Keeps the played id, so Stop still
    /// hands it over if the loop doesn't restart. When the dance replaces another emote, that one is done in full instead.
    /// </summary>
    public void OnDanceChanged(Configuration config, IReadOnlyList<IReadOnlyList<string>> dances)
    {
        Asked();
        if (Off) { NotRestarted(EmotesOff); return; }
        if (!config.CueRerunEmote && (playedId != null || pending == null))
        {
            pending = null;
            NotRestarted("it is turned off");
            return;
        }
        bool other = WouldSwitch(config, dances);
        if (other && pending != null)
        {   // changed again before the last change's emote ran: this one takes its place, timed from this redraw
            var cue = WantedCue(dances, onPlayId);
            pending = playedId is { } on && cue == playedCue ? new PendingRun(on, LoopOnly: true, cue) : new PendingRun((cue ?? onPlayId)!.Value, LoopOnly: false, cue);
            redrawAt = clock.Now;
            return;
        }
        if (pending is { } waiting) { Resettle(waiting, dances); return; }
        if (playedId is not { } id) { NotRestarted("Cue-cumber didn't start this emote"); return; }
        if (!emoteGuard.Try(() => player.IsDoing(id), out bool doing)) { NotRestarted(EmotesOff); return; }
        if (!doing) { NotRestarted("the character isn't in that emote any more"); return; }
        if (other && WantedCue(dances, onPlayId) is var wanted && (wanted ?? onPlayId) is { } full) pending = new PendingRun(full, LoopOnly: false, wanted);
        else pending = new PendingRun(id, LoopOnly: true, playedCue);
        redrawAt = clock.Now;
    }

    /// <summary>A song's redraw with no dance change: an emote still to run settles after it.</summary>
    public void OnSongRedrawn(IReadOnlyList<IReadOnlyList<string>> dances)
    {
        if (pending is { } run) Resettle(run, dances);
    }

    // The run waits for the newest redraw; one for an emote this song doesn't dance (and whose own can't run: locked) is dropped.
    private void Resettle(PendingRun run, IReadOnlyList<IReadOnlyList<string>> dances)
    {
        redrawAt = clock.Now;
        if (!run.LoopOnly && WantedCue(dances, onPlayId) != run.Cue) Drop(run.Id, "the song dances another emote, which can't run");
    }

    public void Cancel()
    {
        if (pending != null) Latest = Latest with { Pending = false, Text = $"{(pending is { LoopOnly: true } ? "loop restart" : "On Play emote")} cancelled" };
        pending = null;
    }

    private const string EmotesOff = "emotes are off";
    private void Asked() => Latest = new EmoteRun(clock.Now, true, null, "");
    private void NotRun(string why) => Latest = Latest with { Pending = false, Text = "On Play emote not run: " + why };
    private void NotRestarted(string why) => Latest = Latest with { Pending = false, Text = "loop restart not attempted: " + why };
    private void Ran(string what) => Latest = new EmoteRun(Latest.For, false, clock.Now, $"{what} at +{After}");
    private string After => (clock.Now - Latest.For).TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";

    /// <summary>Playback is over and no song is left on: a later Stop must not end the DJ's own emote.</summary>
    public void ForgetPlayed() => playedId = playedCue = null;

    /// <summary>
    /// The DJ pressed Stop or the queue ran out: drop a pending emote and hand over the one we started (null when there is none), for the
    /// Stop emote to end. No game call.
    /// </summary>
    public ushort? OnStop()
    {
        Cancel();
        var id = playedId;
        playedId = playedCue = null;
        return id;
    }

    /// <param name="switching">Between two songs: an emote still to run waits for the new song's redraw.</param>
    public void Tick(bool songPlaying, bool switching = false)
    {
        if (pending is not { } run || (switching && !Off)) return;
        var id = run.Id;
        if (Off || !songPlaying) { Cancel(); return; }
        var now = clock.Now;
        if (now < redrawAt + Settle) return;
        if (!game.PlayerPresent)
        {
            if (now >= redrawAt + GiveUp) Drop(id, "couldn't run within 5 s");
            return;
        }
        if (run.LoopOnly) { RestartLoop(id); return; }
        if (playedId is { } old)   // a change of emote during the set: never over something the DJ started since
        {
            if (!Guard(() => player.IsDoing(old), out bool still)) return;
            if (!still) { Drop(id, "the character isn't in the last emote any more"); return; }
        }
        if (!Guard(() => player.IsUnlocked(id), out bool isUnlocked)) return;
        if (!isUnlocked) { Drop(id, "not unlocked"); return; }
        if (!Guard(() => player.CanPlay(id), out bool can)) return;
        if (can)
        {
            pending = null;   // exactly one Play, even if it returns false
            if (Guard(() => player.Play(id), out bool started))
            {
                if (started) { (playedId, playedCue) = (id, run.Cue); Ran(run.Cue == null ? "On Play emote ran" : "the cued dance's emote ran"); }
                else { NotRun("the game didn't start it"); log.Debug($"[Pickles] Emote {id} didn't start."); }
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

    // One attempt, no retry and never the full emote: no loop animation or a refused restart leaves the dance as it is.
    private void RestartLoop(ushort id)
    {
        pending = null;
        if (catalog.LoopTimeline(id) is not { } loop) { NotRestarted("the emote has no loop animation"); log.Debug($"[Pickles] Emote {id} skipped: no loop animation."); return; }
        if (!Guard(() => player.RestartLoop(id, loop), out bool restarted) || Off) { NotRestarted(EmotesOff); return; }   // the player can fail without throwing
        if (restarted) Ran("loop restarted");
        else Latest = Latest with { Pending = false, Text = $"loop restart refused at +{After}: {player.RestartRefusal ?? "?"}" };
        log.Debug(restarted ? $"[Pickles] Emote {id}: loop restarted (timeline {loop})."
                            : $"[Pickles] Emote {id} loop didn't restart (not in its loop, blocked or not drawn).");
    }

    /// <summary>
    /// A song start stayed silent (<see cref="SongStartCheck"/>): the loop of the emote the character is in starts again, on this
    /// client. Any emote, also one the DJ started: what Cue-cumber played, is to run and ran last stay as they are, so Stop never
    /// ends a dance for it.
    /// </summary>
    /// <returns>null when it restarted, else why not.</returns>
    public string? RestartSilentLoop(ushort emoteId)
    {
        string? why = null;
        if (Off) why = EmotesOff;
        else if (pending != null) why = "an emote is still to run";
        else if (catalog.LoopTimeline(emoteId) is not { } loop) why = "the emote has no loop animation";
        else if (!emoteGuard.Try(() => player.RestartLoop(emoteId, loop), out bool restarted) || Off) why = EmotesOff;   // the player can fail without throwing
        else if (!restarted) why = player.RestartRefusal ?? "?";
        log.Debug(why == null ? $"[Pickles] Emote {emoteId}: loop restarted, the song was silent." : $"[Pickles] Emote {emoteId}: loop not restarted for a silent song: {why}.");
        return why;
    }

    public string? CannotRunAgain(DanceRerun request)
    {
        const string off = "emotes are off";
        if (Off) return off;
        if (playedId is not { } id) return "not in the emote Cue-cumber started";
        if (pending != null) return "the emote is still to run";
        if (!game.PlayerPresent) return "no character";
        if (!emoteGuard.Try(() => player.IsDoing(id), out bool doing)) return off;
        if (!doing) return "not in the emote Cue-cumber started";
        if (request.Mode == DanceRerunMode.RestartLoop)
            return catalog.LoopTimeline(id) == null ? "the emote has no loop animation" : null;
        if (playedCue != null) return "the cued dance has its own emote";
        ushort chosen = request.EmoteId;
        if (chosen == 0) return "no emote chosen";
        if (catalog.Find(chosen) == null || catalog.IsExpression(chosen)) return "the chosen emote isn't in the emote list";
        if (catalog.LoopInfoKnown && !catalog.Loops(chosen)) return "the chosen emote doesn't loop";
        if (!emoteGuard.Try(() => player.IsUnlocked(chosen), out bool unlocked)) return off;
        if (!unlocked) return "the chosen emote isn't unlocked";
        if (!emoteGuard.Try(() => player.CanPlay(chosen), out bool can)) return off;
        return can ? null : "the chosen emote can't play now";
    }

    public bool RunAgain(DanceRerun request)
    {
        if (Off || playedId is not { } id) return false;
        if (request.Mode == DanceRerunMode.RestartLoop)
        {
            if (catalog.LoopTimeline(id) is not { } loop) return false;
            if (!emoteGuard.Try(() => player.RestartLoop(id, loop), out bool restarted) || Off) return false;
            log.Debug(restarted ? $"[Pickles] Emote {id}: ran again (loop restarted)." : $"[Pickles] Emote {id}: didn't run again.");
            return restarted;
        }
        ushort chosen = request.EmoteId;
        if (chosen == 0) return false;
        if (!emoteGuard.Try(() => player.CanPlay(chosen) && player.Play(chosen), out bool played) || Off) return false;
        log.Debug(played ? $"[Pickles] Emote {chosen}: ran again (played)." : $"[Pickles] Emote {chosen}: didn't run again.");
        if (played) playedId = chosen;   // the emote now running, for the next run and for Stop to hand over
        return played;
    }

    public bool StillRunning() =>
        playedId is { } id && emoteGuard.Try(() => player.IsDoing(id), out bool doing) && doing && !Off;

    private void Drop(ushort id, string why)
    {
        if (pending is { LoopOnly: true }) NotRestarted(why); else NotRun(why);
        pending = null;
        log.Debug($"[Pickles] Emote {id} skipped: {why}.");
    }

    private bool Guard(Func<bool> call, out bool result)
    {
        if (emoteGuard.Try(call, out result)) return true;
        if (Latest.Pending) NotRun(EmotesOff);
        pending = null;
        return false;
    }
}
