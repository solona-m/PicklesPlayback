using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Playback;

/// <summary>Transport commands. There is deliberately no seek: Penumbra can only restart a song.</summary>
public abstract record PlaybackCommand
{
    /// <summary>A window button unless the chat command parser says otherwise (for the Penumbra change log).</summary>
    public CommandSource Source { get; init; } = CommandSource.Window;

    public sealed record Play(Guid? EntryId = null) : PlaybackCommand;
    public sealed record Next : PlaybackCommand;
    public sealed record Previous : PlaybackCommand;
    public sealed record Stop : PlaybackCommand;
}

public enum PlaybackState { Idle, Switching, Playing, Interrupted }

internal sealed record PlaybackSnapshot(
    PlaybackState State, Guid? CurrentEntryId, Guid? LastPlayedEntryId, Song? Song, bool Stopping,
    TimeSpan Elapsed, TimeSpan? Length, TimeSpan? RedrawIn, bool WaitingForCharacter,
    string? Message, IReadOnlyList<string> Warnings)
{
    public static readonly PlaybackSnapshot Initial =
        new(PlaybackState.Idle, null, null, null, false, TimeSpan.Zero, null, null, false, null, Array.Empty<string>());
}

/// <summary>What Apply now did: wrote and will redraw, found nothing to change, had every write refused, or the song isn't playing.</summary>
internal enum ApplyNowResult { Applied, NothingToChange, Failed, NotPlaying }

/// <summary>
/// The queue's state machine. Pure: Penumbra, time and the character come in through interfaces, and it runs only on
/// the framework thread. Each frame, <see cref="ApplyFrame"/> folds every posted command into one target, then
/// <see cref="Tick"/> handles redraws, song ends and interruptions. At most one Select attempt happens per frame, and
/// a manual command redraws on the next frame; only autoplay (song end, retry) waits the switch delay. The queue running
/// out acts as Stop: Cue-cumber's temporary settings are removed, the redraw comes on the next frame and the controller
/// runs the On Stop emote. Autoplay runs
/// only while the DJ's window is open: with it closed, a song's end changes nothing in Penumbra and the queue stops.
/// </summary>
internal sealed class PlaybackEngine
{
    private readonly QueueModel queue;
    private readonly Func<SongLibrary> library;
    private readonly SongSwitcher switcher;
    private readonly IPenumbraControl penumbra;
    private readonly IClock clock;
    private readonly IGameState game;
    private readonly Func<TimeSpan> delay;
    private readonly Func<bool> windowOpen;   // read live in TickCore only, never cached
    private readonly CueApplier? cues;        // dances & VFX: written after each song switch, put back at Stop
    private readonly Func<string, bool> isSongMod;
    private bool pendingDanceChange;         // the switch (or Apply now) changed a dance: the emote re-runs after its redraw
    private bool danceChanged;               // taken by the controller on the redraw frame
    private bool cueRedrawPending;           // Apply now wrote: redraw next frame, and the song restarts
    private bool cueRedrawn;                 // taken by the controller on that redraw's frame
    private ChangeCause? cueCause;

    private bool stopping;               // Switching towards silence rather than a song
    private TimeSpan redrawAt, startedAt;
    private bool attemptedThisFrame;
    private bool playArmed, playStarted;   // a Play from stop, until its redraw (for the emote)
    private bool songStarted;              // any song start's redraw (for the expression), not silence
    private Guid? retryAfter;            // a failed attempt: try the next playable after this entry next frame
    private int failureStreak;
    private bool queueEnded;             // autoplay ran out of songs this frame: the controller treats it as Stop
    private bool chainFromCommand;       // the current attempt chain began with a command (its retries run even with the window closed)
    private IReadOnlyList<string> warnings = Array.Empty<string>();

    // The Penumbra change log: what caused each change, and the attempt chain's throttle.
    internal const int MaxLoggedFailedAttempts = 10;
    private readonly PenumbraChangeLog changeLog;
    private ChangeCause? switchCause;    // the cause of the switch the pending redraw completes (set only on success)
    private ChangeCause? chainCause;     // what started the current attempt chain (its retries name it)
    private int chainFailedLogged, chainFailedHeld;
    private readonly HashSet<(string ModDirectory, string Group)> chainNoOffLogged = new();

    public PlaybackState State { get; private set; } = PlaybackState.Idle;
    public Guid? CurrentEntryId { get; private set; }
    public Song? CurrentSong { get; private set; }
    public Guid? LastPlayedEntryId { get; private set; }
    public string? Message { get; private set; }

    public PlaybackEngine(QueueModel queue, Func<SongLibrary> library, SongSwitcher switcher, IPenumbraControl penumbra,
                          IClock clock, IGameState game, Func<TimeSpan> delay, Func<bool>? windowOpen = null, ILogSink? log = null,
                          CueApplier? cues = null)
    {
        this.cues = cues;
        isSongMod = dir => library().Songs.Any(s => s.Key.ModDirectory == dir);
        changeLog = new PenumbraChangeLog(log ?? NullLog.Instance);
        this.queue = queue;
        this.library = library;
        this.switcher = switcher;
        this.penumbra = penumbra;
        this.clock = clock;
        this.game = game;
        this.delay = delay;
        this.windowOpen = windowOpen ?? (() => true);   // false while the DJ's window is closed: nothing automatic writes to Penumbra
    }

    /// <summary>True while a song is selected or being selected (Load and Remove of the current entry are refused).</summary>
    public bool IsActive => State is PlaybackState.Switching or PlaybackState.Playing;

    /// <summary>Switching towards silence (Stop, or the queue ran out).</summary>
    public bool Stopping => stopping;

    private abstract record Target
    {
        public sealed record Entry(Guid Id) : Target;
        public sealed record Silence : Target;
        public sealed record IdleNoIpc : Target;
    }

    private enum VState { Idle, Active, Interrupted }

    /// <summary>Explicit = Play on a chosen entry; Command = other transport commands; Auto = song end or a retry.</summary>
    private enum AttemptKind { Explicit, Command, Auto }

    // ------------------------------------------------------------------ commands

    public void ApplyFrame(IReadOnlyList<PlaybackCommand> commands)
    {
        ApplyFrameCore(commands);
        KeepArm();
        if (retryAfter == null) FlushHeld();   // a chain dropped this frame still reports what it held back
    }

    /// <summary>True once, on the redraw frame of a song started by Play while nothing was playing.</summary>
    public bool TakePlayStart()
    {
        bool started = playStarted;
        playStarted = false;
        return started;
    }

    /// <summary>True once on the redraw frame of any song start (Play, Next, Prev, autoplay, a row's Play); never for silence.</summary>
    public bool TakeSongStart()
    {
        bool started = songStarted;
        songStarted = false;
        return started;
    }

    /// <summary>True once, on the redraw frame of a switch (or Apply now) whose cue changed a dance.</summary>
    public bool TakeDanceChange()
    {
        bool changed = danceChanged;
        danceChanged = false;
        return changed;
    }

    /// <summary>True once, on the frame of the redraw Apply now asked for (the song restarts; the expression runs again).</summary>
    public bool TakeCueRedraw()
    {
        bool r = cueRedrawn;
        cueRedrawn = false;
        return r;
    }

    /// <summary>
    /// Apply now: writes the playing entry's dances &amp; VFX at once. Applied: something was written; the redraw comes
    /// next and the song restarts. Failed: every write or read was refused (the warnings say why). NothingToChange:
    /// nothing differs. NotPlaying: not the playing entry. Only Applied redraws.
    /// </summary>
    public ApplyNowResult ApplyCueNow(Guid entryId)
    {
        if (cues == null || State != PlaybackState.Playing || CurrentEntryId != entryId || CurrentSong is not { } song) return ApplyNowResult.NotPlaying;
        var cause = new ChangeCause(ChangeReason.ApplyCue, CommandSource.Window);
        var r = cues.Apply(queue, entryId);
        changeLog.Cued(cause, song, r, chainNoOffLogged);
        if (r.Warnings.Count > 0) warnings = warnings.Concat(r.Warnings).Distinct().ToList();
        if (!r.Wrote)   // a refusal is in the warnings
            return r.Writes.Count > 0 || r.Skipped.Any(k => k.Kind == CueSkipKind.ReadFailed) ? ApplyNowResult.Failed : ApplyNowResult.NothingToChange;
        pendingDanceChange |= r.DanceChanged;
        cueRedrawPending = true;
        cueCause = cause;
        return ApplyNowResult.Applied;
    }

    /// <summary>True once, on the frame autoplay ran out of playable songs with the window open: act as if Stop was pressed.</summary>
    public bool TakeQueueEnd()
    {
        bool ended = queueEnded;
        queueEnded = false;
        return ended;
    }

    private bool ArmableNow => (State == PlaybackState.Switching && !stopping) || retryAfter != null;

    // Every way out of a pending start drops the arm, without listing them.
    private void KeepArm() => playArmed &= ArmableNow;

    private void ApplyFrameCore(IReadOnlyList<PlaybackCommand> commands)
    {
        attemptedThisFrame = false;
        if (commands.Count == 0) return;

        // Fold over a virtual state through the transition table; only the final target is applied.
        var vs = State switch
        {
            PlaybackState.Interrupted => VState.Interrupted,
            PlaybackState.Switching when stopping => VState.Idle,
            PlaybackState.Switching or PlaybackState.Playing => VState.Active,
            _ => VState.Idle,
        };
        Guid? pos = vs == VState.Idle ? null : CurrentEntryId;
        Guid? last = stopping ? CurrentEntryId ?? LastPlayedEntryId : LastPlayedEntryId;
        Target? target = null;
        ChangeCause? targetCause = null;   // the command that last gave target a new value
        bool explicitPick = false;
        bool playFromStopped = false;

        foreach (var cmd in commands)
        {
            explicitPick = cmd is PlaybackCommand.Play { EntryId: not null };
            if (cmd is PlaybackCommand.Play && vs != VState.Active) playFromStopped = true;
            var before = target;
            switch (vs, cmd)
            {
                case (VState.Active, PlaybackCommand.Play p):
                    pos = p.EntryId ?? pos;
                    target = pos is { } id0 ? new Target.Entry(id0) : target;
                    break;
                case (VState.Active, PlaybackCommand.Next):
                    if (queue.NextPlayable(pos) is { } n) { pos = n.EntryId; target = new Target.Entry(pos.Value); }
                    else { last = pos; pos = null; vs = VState.Idle; target = new Target.Silence(); }
                    break;
                case (VState.Active, PlaybackCommand.Previous):
                    pos = (pos is { } cur ? queue.PreviousPlayable(cur)?.EntryId : null) ?? pos;
                    if (pos is { } id1) target = new Target.Entry(id1);
                    break;
                case (VState.Active, PlaybackCommand.Stop):
                    last = pos; pos = null; vs = VState.Idle; target = new Target.Silence();
                    break;

                case (VState.Interrupted, PlaybackCommand.Play p):
                    pos = p.EntryId ?? pos ?? queue.FirstPlayable()?.EntryId;
                    if (pos is { } id2) { target = new Target.Entry(id2); vs = VState.Active; }
                    break;
                case (VState.Interrupted, PlaybackCommand.Next):
                    if (queue.NextPlayable(pos) is { } n2) { pos = n2.EntryId; target = new Target.Entry(pos.Value); vs = VState.Active; }
                    else { last = pos; pos = null; vs = VState.Idle; target = new Target.IdleNoIpc(); }
                    break;
                case (VState.Interrupted, PlaybackCommand.Previous):
                    pos = (pos is { } cur2 ? queue.PreviousPlayable(cur2)?.EntryId : null) ?? pos;
                    if (pos is { } id3) { target = new Target.Entry(id3); vs = VState.Active; }
                    break;
                case (VState.Interrupted, PlaybackCommand.Stop):
                    last = pos; pos = null; vs = VState.Idle; target = new Target.IdleNoIpc();
                    break;

                case (VState.Idle, PlaybackCommand.Play p):
                    pos = p.EntryId ?? AfterOrFirst(last, wrap: true);
                    if (pos is { } id4) { target = new Target.Entry(id4); vs = VState.Active; }
                    else Message = Messages.NothingPlayable;
                    break;
                case (VState.Idle, PlaybackCommand.Next):
                    pos = AfterOrFirst(last, wrap: false);
                    if (pos is { } id5) { target = new Target.Entry(id5); vs = VState.Active; }
                    else Message = Messages.NothingPlayable;
                    break;
                case (VState.Idle, PlaybackCommand.Previous):
                    if (last is { } l && queue.Find(l) is { Playable: true }) { pos = l; target = new Target.Entry(l); vs = VState.Active; }
                    break;
                case (VState.Idle, PlaybackCommand.Stop):
                    break;
            }
            if (!ReferenceEquals(target, before)) targetCause = ChangeCause.Of(cmd);
        }

        if (commands.Any(c => c is PlaybackCommand.Stop)) retryAfter = null;   // Stop beats a retry still waiting for its frame
        if (target != null) Apply(target, explicitPick, targetCause ?? new ChangeCause(ChangeReason.Play));
        if (playFromStopped && ArmableNow) playArmed = true;
    }

    private Guid? AfterOrFirst(Guid? last, bool wrap)
    {
        if (last is { } l && queue.Find(l) != null)
        {
            if (queue.NextPlayable(l) is { } n) return n.EntryId;
            if (!wrap) return queue.FirstPlayable()?.EntryId;
        }
        return queue.FirstPlayable()?.EntryId;
    }

    private void Apply(Target target, bool explicitPick, ChangeCause cause)
    {
        switch (target)
        {
            case Target.IdleNoIpc:
                cueRedrawPending = false;
                var restoreWarnings = RestoreCues(cause);   // Stop from Interrupted: dances & VFX back, no redraw
                GoIdle(null);
                warnings = restoreWarnings;
                break;
            case Target.Silence:
                if (State == PlaybackState.Switching && stopping) return; // unchanged target
                if (!RequireAvailable()) return;
                StartSilence(null, auto: false, cause);
                break;
            case Target.Entry e:
                if (State == PlaybackState.Switching && !stopping && CurrentEntryId == e.Id) return; // unchanged target
                if (!RequireAvailable()) return;
                retryAfter = null;
                failureStreak = 0;
                chainFromCommand = true;
                BeginChain(cause);
                Attempt(e.Id, explicitPick ? AttemptKind.Explicit : AttemptKind.Command, cause);
                break;
        }
    }

    private bool RequireAvailable()
    {
        if (penumbra.Status == PenumbraStatus.Available) return true;
        Message = Messages.PenumbraNotAvailable;
        return false;
    }

    // ------------------------------------------------------------------ selecting

    /// <summary>One Select attempt. A song-level failure marks the entry and schedules the next playable for the next frame.</summary>
    private void Attempt(Guid entryId, AttemptKind kind, ChangeCause cause)
    {
        attemptedThisFrame = true;
        cueRedrawPending = false;
        var entry = queue.Find(entryId);
        if (entry == null) { Message = Messages.EntryStale; return; }

        var lib = library();
        var (song, renamed) = lib.Resolve(entry.Key);
        if (renamed != null) queue.Rekey(entry, renamed);
        string? problem = song == null ? Messages.EntryStale
            : song.Flags.HasFlag(SongFlag.DuplicateName) ? Messages.DuplicateName
            : song.Flags.HasFlag(SongFlag.NotLoaded) ? Messages.NotLoaded
            : null;
        if (problem != null)
        {
            if (!CountSongFailure()) changeLog.Skipped(cause, entry.Key, song);
            queue.Mark(entry, song == null ? EntryStatus.Stale : EntryStatus.Unplayable, problem);
            Failed(entryId, problem, kind);
            return;
        }

        var result = switcher.Select(song!, lib);
        if (result.Ok)
        {
            FlushHeld();
            changeLog.Switched(cause, song!, result, chainNoOffLogged);
            switchCause = cause;
            failureStreak = 0;
            retryAfter = null;
            stopping = false;
            CurrentEntryId = entryId;
            CurrentSong = song;
            State = PlaybackState.Switching;
            redrawAt = clock.Now + (kind == AttemptKind.Auto ? delay() : TimeSpan.Zero); // only autoplay waits
            warnings = result.Warnings;
            Message = null;
            pendingDanceChange = false;
            if (cues != null)
            {
                // Dances & VFX in the same switch, before the one redraw.
                var cr = cues.Apply(queue, entryId);
                changeLog.Cued(cause, song!, cr, chainNoOffLogged);
                if (cr.Warnings.Count > 0) warnings = warnings.Concat(cr.Warnings).Distinct().ToList();
                pendingDanceChange = cr.DanceChanged;
            }
            return;
        }
        if (!result.EntryProblem)
        {
            FlushHeld();   // the summary comes before the line that ends the chain
            changeLog.Switched(cause, song!, result, chainNoOffLogged);
            // Character, collection or Penumbra trouble: not this song's fault. Nothing advances, and nothing automatic
            // keeps trying: an automatic attempt interrupts the queue instead.
            retryAfter = null;
            if (kind == AttemptKind.Auto && IsActive) Interrupt(result.Error ?? Messages.PenumbraNotAvailable);
            else Message = result.Error;
            return;
        }
        changeLog.Switched(cause, song!, result, chainNoOffLogged, holdFailures: CountSongFailure());
        queue.Mark(entry, EntryStatus.Failed, result.Error);
        Failed(entryId, result.Error ?? Messages.AllFailed, kind);
    }

    // ------------------------------------------------------------------ change-log chain

    // A chain starts at a command's target entry or at a song's end; its retries share its cap and its no-Off memory.
    private void BeginChain(ChangeCause cause)
    {
        FlushHeld();
        chainCause = cause;
        chainFailedLogged = 0;
        chainNoOffLogged.Clear();
    }

    /// <summary>Counts a song-caused failed attempt; true when its failure lines are held back (past the cap).</summary>
    private bool CountSongFailure()
    {
        if (chainFailedLogged < MaxLoggedFailedAttempts) { chainFailedLogged++; return false; }
        chainFailedHeld++;
        return true;
    }

    private void FlushHeld()
    {
        if (chainFailedHeld == 0) return;
        changeLog.Held(chainFailedHeld, chainCause);
        chainFailedHeld = 0;
    }

    private void Failed(Guid entryId, string reason, AttemptKind kind)
    {
        Message = reason;
        if (kind == AttemptKind.Explicit) { retryAfter = null; return; } // Play on a chosen bad entry only shows why
        failureStreak++;
        if (failureStreak >= Math.Max(1, queue.Count)) { EndAfterFailures(); return; }
        retryAfter = entryId;
    }

    private void EndAfterFailures()
    {
        retryAfter = null;
        failureStreak = 0;
        FlushHeld();
        if (IsActive && CurrentSong != null)
        {
            var cause = ChangeCause.AllFailedOf(chainCause ?? new ChangeCause(ChangeReason.Play));
            if (chainFromCommand) StartSilence(Messages.AllFailed, auto: true, cause);   // a command's retries: unchanged
            else EndOfQueue(Messages.AllFailed, cause);                               // autoplay found nothing playable: the queue ran out
        }
        else GoIdle(Messages.AllFailed);
    }

    /// <summary>Autoplay ran out of songs: the settings are removed at once, as Stop does, and a flag for the controller's On Stop emote.</summary>
    private void EndOfQueue(string? message, ChangeCause cause)
    {
        queueEnded = true;
        StartSilence(message, auto: false, cause);
    }

    private void StartSilence(string? message, bool auto, ChangeCause cause)
    {
        var song = CurrentSong;
        if (song == null) { GoIdle(message); return; }
        attemptedThisFrame = true;
        cueRedrawPending = false;
        FlushHeld();
        var r = switcher.Silence();
        changeLog.Silenced(cause, song, r);
        IReadOnlyList<string> restoreWarnings;
        if (r.Ok) { cues?.SavedSettingsBack(); restoreWarnings = Array.Empty<string>(); }   // the silence removed every Cue-cumber temporary setting
        else restoreWarnings = RestoreCues(cause);   // refused: put back what can be, mod by mod
        if (r.Ok) switchCause = cause;
        if (!r.Ok)
        {
            GoIdle(r.Error);
            warnings = restoreWarnings;
            return;
        }
        stopping = true;
        State = PlaybackState.Switching;
        redrawAt = clock.Now + (auto ? delay() : TimeSpan.Zero);
        warnings = restoreWarnings;
        Message = message;
    }

    /// <summary>
    /// The Stops that remove nothing (from Interrupted, or after a refused silence): dances &amp; VFX back as before Play,
    /// mod by mod, while Penumbra is available (the applier checks the collection; otherwise the baseline is kept for
    /// the next Stop). Another source's temporary setting is skipped. With an empty baseline, or Penumbra not
    /// available: no IPC.
    /// </summary>
    private IReadOnlyList<string> RestoreCues(ChangeCause cause)
    {
        if (cues == null || cues.Baseline.Count == 0) return Array.Empty<string>();
        if (penumbra.Status != PenumbraStatus.Available) return Array.Empty<string>();   // kept for the next Stop that can
        var r = cues.Restore(isSongMod);
        changeLog.Restored(cause, r);
        return r.Warnings;   // a refused restore stays in the baseline: the next Stop tries again
    }

    private void GoIdle(string? message)
    {
        if (CurrentEntryId != null) LastPlayedEntryId = CurrentEntryId;
        CurrentEntryId = null;
        CurrentSong = null;
        stopping = false;
        retryAfter = null;
        State = PlaybackState.Idle;
        warnings = Array.Empty<string>();
        Message = message;
    }

    /// <summary>Load while Interrupted: forget the interrupted entry.</summary>
    public void ForgetCurrent()
    {
        if (IsActive) return;
        CurrentEntryId = null;
        CurrentSong = null;
        LastPlayedEntryId = null;
        State = PlaybackState.Idle;
        Message = null;
    }

    // ------------------------------------------------------------------ time

    public void Tick()
    {
        TickCore();
        KeepArm();
        if (retryAfter == null) FlushHeld();
    }

    private void TickCore()
    {
        bool switchedThisFrame = attemptedThisFrame;
        attemptedThisFrame = false;

        if (IsActive && penumbra.Status != PenumbraStatus.Available) { Interrupt(Messages.PenumbraStopped); return; }
        if (State == PlaybackState.Playing && !game.PlayerPresent) { Interrupt(Messages.ZoneChange); return; }

        if (retryAfter != null && penumbra.Status != PenumbraStatus.Available) retryAfter = null;   // never resume on its own later

        // Window closed: an autoplay chain's retry is dropped (a command's own retries still skip broken entries).
        if (retryAfter != null && !chainFromCommand && !windowOpen())
        {
            retryAfter = null;
            failureStreak = 0;
            if (State == PlaybackState.Playing) GoIdle(Messages.StoppedWhileClosed);   // always Playing today (an autoplay chain starts at a song's end); kept as a guard
            return;
        }

        if (retryAfter is { } after && !switchedThisFrame && penumbra.Status == PenumbraStatus.Available)
        {
            retryAfter = null;
            var from = queue.Find(after) != null ? after : CurrentEntryId;   // the failed entry was removed meanwhile
            if (queue.NextPlayable(from) is { } n) Attempt(n.EntryId, AttemptKind.Auto, ChangeCause.RetryOf(chainCause ?? new ChangeCause(ChangeReason.Play)));
            else EndAfterFailures();
            return;
        }

        if (State == PlaybackState.Switching && !switchedThisFrame && clock.Now >= redrawAt)
        {
            if (!game.PlayerPresent) return; // held until the character is back
            bool redrawn = penumbra.Redraw();
            changeLog.Redraw(switchCause, stopping ? null : CurrentSong, redrawn);
            if (stopping) { var kept = warnings; GoIdle(Message); warnings = kept; return; }   // a refused restore stays shown
            playStarted |= playArmed;
            playArmed = false;
            songStarted = true;
            danceChanged = pendingDanceChange;
            pendingDanceChange = false;
            State = PlaybackState.Playing;
            startedAt = clock.Now;
            if (CurrentEntryId != null) LastPlayedEntryId = CurrentEntryId;
            return;
        }

        if (cueRedrawPending && State == PlaybackState.Playing && !switchedThisFrame && game.PlayerPresent)
        {
            // Apply now's redraw: the dances & VFX take effect and the song starts again, so its end is timed from here.
            cueRedrawPending = false;
            bool ok = penumbra.Redraw();
            changeLog.Redraw(cueCause, CurrentSong, ok, cue: true);
            startedAt = clock.Now;
            cueRedrawn = true;
            danceChanged = pendingDanceChange;
            pendingDanceChange = false;
            return;
        }

        if (State == PlaybackState.Playing && !switchedThisFrame && CurrentSong?.Parsed.Length is { } length
            && clock.Now >= startedAt + length)
        {
            failureStreak = 0;
            if (!windowOpen()) { GoIdle(Messages.StoppedWhileClosed); return; }   // closed: the song stays on, nothing switches
            chainFromCommand = false;
            if (queue.NextPlayable(CurrentEntryId) is { } next)
            {
                var ended = new ChangeCause(ChangeReason.SongEnded);
                BeginChain(ended);
                Attempt(next.EntryId, AttemptKind.Auto, ended);
            }
            else EndOfQueue(null, new ChangeCause(ChangeReason.QueueEnded));
        }
    }

    private void Interrupt(string message)
    {
        if (stopping) { var kept = warnings; GoIdle(message); warnings = kept; return; } // it was going silent anyway
        State = PlaybackState.Interrupted;
        stopping = false;
        retryAfter = null;
        Message = message;
    }

    public PlaybackSnapshot Snapshot()
    {
        var now = clock.Now;
        TimeSpan elapsed = State == PlaybackState.Playing ? now - startedAt : TimeSpan.Zero;
        TimeSpan? redrawIn = State == PlaybackState.Switching ? (redrawAt > now ? redrawAt - now : TimeSpan.Zero) : null;
        bool waiting = State == PlaybackState.Switching && redrawAt <= now && !game.PlayerPresent;
        return new PlaybackSnapshot(State, CurrentEntryId, LastPlayedEntryId, stopping ? null : CurrentSong, stopping,
                                    elapsed, stopping ? null : CurrentSong?.Parsed.Length, redrawIn, waiting,
                                    waiting ? Messages.WaitingForCharacter : Message, warnings);
    }
}
