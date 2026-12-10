using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Playback;

/// <summary>Transport commands. There is deliberately no seek: Penumbra can only restart a song.</summary>
public abstract record PlaybackCommand
{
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

/// <summary>
/// The queue's state machine. Pure: Penumbra, time and the character come in through interfaces, and it runs only on
/// the framework thread. Each frame, <see cref="ApplyFrame"/> folds every posted command into one target, then
/// <see cref="Tick"/> handles redraws, song ends and interruptions. At most one Select attempt happens per frame, and
/// a manual command redraws on the next frame; only autoplay (song end, retry) waits the switch delay. The queue running
/// out acts as Stop: Off redraws on the next frame and the controller runs the On Stop emote. Autoplay runs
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

    public PlaybackState State { get; private set; } = PlaybackState.Idle;
    public Guid? CurrentEntryId { get; private set; }
    public Song? CurrentSong { get; private set; }
    public Guid? LastPlayedEntryId { get; private set; }
    public string? Message { get; private set; }

    public PlaybackEngine(QueueModel queue, Func<SongLibrary> library, SongSwitcher switcher, IPenumbraControl penumbra,
                          IClock clock, IGameState game, Func<TimeSpan> delay, Func<bool>? windowOpen = null)
    {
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
        bool explicitPick = false;
        bool playFromStopped = false;

        foreach (var cmd in commands)
        {
            explicitPick = cmd is PlaybackCommand.Play { EntryId: not null };
            if (cmd is PlaybackCommand.Play && vs != VState.Active) playFromStopped = true;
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
        }

        if (commands.Any(c => c is PlaybackCommand.Stop)) retryAfter = null;   // Stop beats a retry still waiting for its frame
        if (target != null) Apply(target, explicitPick);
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

    private void Apply(Target target, bool explicitPick)
    {
        switch (target)
        {
            case Target.IdleNoIpc:
                GoIdle(null);
                break;
            case Target.Silence:
                if (State == PlaybackState.Switching && stopping) return; // unchanged target
                if (!RequireAvailable()) return;
                StartSilence(null, auto: false);
                break;
            case Target.Entry e:
                if (State == PlaybackState.Switching && !stopping && CurrentEntryId == e.Id) return; // unchanged target
                if (!RequireAvailable()) return;
                retryAfter = null;
                failureStreak = 0;
                chainFromCommand = true;
                Attempt(e.Id, explicitPick ? AttemptKind.Explicit : AttemptKind.Command);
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
    private void Attempt(Guid entryId, AttemptKind kind)
    {
        attemptedThisFrame = true;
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
            queue.Mark(entry, song == null ? EntryStatus.Stale : EntryStatus.Unplayable, problem);
            Failed(entryId, problem, kind);
            return;
        }

        var result = switcher.Select(song!, lib);
        if (result.Ok)
        {
            failureStreak = 0;
            retryAfter = null;
            stopping = false;
            CurrentEntryId = entryId;
            CurrentSong = song;
            State = PlaybackState.Switching;
            redrawAt = clock.Now + (kind == AttemptKind.Auto ? delay() : TimeSpan.Zero); // only autoplay waits
            warnings = result.Warnings;
            Message = null;
            return;
        }
        if (!result.EntryProblem)
        {
            // Character, collection or Penumbra trouble: not this song's fault. Nothing advances, and nothing automatic
            // keeps trying: an automatic attempt interrupts the queue instead.
            retryAfter = null;
            if (kind == AttemptKind.Auto && IsActive) Interrupt(result.Error ?? Messages.PenumbraNotAvailable);
            else Message = result.Error;
            return;
        }
        queue.Mark(entry, EntryStatus.Failed, result.Error);
        Failed(entryId, result.Error ?? Messages.AllFailed, kind);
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
        if (IsActive && CurrentSong != null)
        {
            if (chainFromCommand) StartSilence(Messages.AllFailed, auto: true);   // a command's retries: unchanged
            else EndOfQueue(Messages.AllFailed);                               // autoplay found nothing playable: the queue ran out
        }
        else GoIdle(Messages.AllFailed);
    }

    /// <summary>Autoplay ran out of songs: Off at once, as Stop does, and a flag for the controller's On Stop emote.</summary>
    private void EndOfQueue(string? message)
    {
        queueEnded = true;
        StartSilence(message, auto: false);
    }

    private void StartSilence(string? message, bool auto)
    {
        var song = CurrentSong;
        if (song == null) { GoIdle(message); return; }
        attemptedThisFrame = true;
        var r = switcher.Silence(song, library());
        if (!r.Ok)
        {
            GoIdle(r.Error);
            return;
        }
        stopping = true;
        State = PlaybackState.Switching;
        redrawAt = clock.Now + (auto ? delay() : TimeSpan.Zero);
        warnings = Array.Empty<string>();
        Message = message;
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
            if (queue.NextPlayable(from) is { } n) Attempt(n.EntryId, AttemptKind.Auto);
            else EndAfterFailures();
            return;
        }

        if (State == PlaybackState.Switching && !switchedThisFrame && clock.Now >= redrawAt)
        {
            if (!game.PlayerPresent) return; // held until the character is back
            penumbra.Redraw();
            if (stopping) { GoIdle(Message); return; }
            playStarted |= playArmed;
            playArmed = false;
            songStarted = true;
            State = PlaybackState.Playing;
            startedAt = clock.Now;
            if (CurrentEntryId != null) LastPlayedEntryId = CurrentEntryId;
            return;
        }

        if (State == PlaybackState.Playing && !switchedThisFrame && CurrentSong?.Parsed.Length is { } length
            && clock.Now >= startedAt + length)
        {
            failureStreak = 0;
            if (!windowOpen()) { GoIdle(Messages.StoppedWhileClosed); return; }   // closed: the song stays on, nothing switches
            chainFromCommand = false;
            if (queue.NextPlayable(CurrentEntryId) is { } next) Attempt(next.EntryId, AttemptKind.Auto);
            else EndOfQueue(null);
        }
    }

    private void Interrupt(string message)
    {
        if (stopping) { GoIdle(message); return; } // it was going silent anyway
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
