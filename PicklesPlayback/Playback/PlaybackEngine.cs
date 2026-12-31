using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Playback;

/// <summary>
/// Transport commands. Penumbra can only restart a song, so <see cref="Seek"/> plays a cut copy of the rest of it
/// (docs/design/song-seek.md).
/// </summary>
public abstract record PlaybackCommand
{
    /// <summary>A window button unless the chat command parser says otherwise (for the Penumbra change log).</summary>
    public CommandSource Source { get; init; } = CommandSource.Window;

    public sealed record Play(Guid? EntryId = null) : PlaybackCommand;
    public sealed record Next : PlaybackCommand;
    public sealed record Previous : PlaybackCommand;
    public sealed record Stop : PlaybackCommand;
    /// <summary>Jump in the playing entry to a point (the progress bar). Ignored unless that entry is still the one playing.</summary>
    public sealed record Seek(Guid EntryId, TimeSpan Position) : PlaybackCommand;
}

public enum PlaybackState { Idle, Switching, Playing, Interrupted }

internal sealed record PlaybackSnapshot(
    PlaybackState State, Guid? CurrentEntryId, Guid? LastPlayedEntryId, Song? Song, bool Stopping,
    TimeSpan Elapsed, TimeSpan? Length, TimeSpan? RedrawIn, bool WaitingForCharacter,
    string? Message, IReadOnlyList<string> Warnings, bool Swapping = false,
    bool SongLeftOn = false, bool DanceLeftOn = false)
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
/// A seek (the progress bar) points the song's game path at a cut copy of the rest of the song through a Penumbra
/// temporary mod, then redraws on the next frame and times the song from the cut's start. That mod goes at the next song
/// switch, Stop, interruption or an idle Stop; its files go after the redraw that moves off them (or at once when none
/// follows).
/// With the experimental song swap on (docs/design/song-swap.md), a switch or seek that changed only the song's sound
/// replaces its redraw with a <see cref="SongSwapper"/> swap: the dance's sound is held and replayed, so the game
/// resolves the new file without a redraw. Anything it can't do falls back to the redraw.
/// While the song swap's hooks are Ready, a switch's song-start redraw is followed by the silent song check, which only
/// logs: a Warning when the dance's song sound isn't playing on this client by its deadline.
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
    private readonly Func<bool> emoteSwitches;    // the cued dance needs another emote than the running one
    private readonly Func<ushort?> emoteAtPlay;   // the emote a Play from stop is about to do
    private bool switchChangesEmote;         // the pending switch does: its redraw ends the dance sound, so no silent song check
    private bool pendingDanceChange;         // the switch (or Apply now) changed a dance: the emote re-runs after its redraw
    private bool danceChanged;               // taken by the controller on the redraw frame
    private bool cueRedrawPending;           // Apply now wrote: redraw next frame, and the song restarts
    private bool cueRedrawn;                 // taken by the controller on that redraw's frame
    private ChangeCause? cueCause;

    // Seek (docs/design/song-seek.md). Penumbra calls and file deletion depend on seekActive; the redraw state doesn't.
    private readonly ISeekFiles? seeks;
    private bool seekActive;                 // the seek temporary mod is (or may still be) in Penumbra
    private SeekCut? currentCut;             // the cut the seek mod points at
    private bool seekRedrawPending;          // a seek wants its redraw
    private PendingCut? pendingCut;          // a jump whose cut is still being made
    private bool seekAppliedThisFrame;       // ...but not on the frame of its Penumbra write
    private bool seekRedrawn;                // taken by the controller on that redraw's frame
    private bool trimAfterRedraw;            // delete every cut file but the current one after the next redraw
    private ChangeCause? seekCause;
    private IReadOnlyList<string> cutMusic = Array.Empty<string>();   // the dance music paths the jump's mod has
    private Guid? cutEntry;                  // the queue entry the jump was made in
    private string? cleanupWarning;          // the exact "couldn't remove the jump's temporary mod" text shown, if any

    // Song swap (docs/design/song-swap.md).
    private enum SwapKind { Switch, Seek }
    private readonly SongSwapper? swapper;
    private readonly Func<string?> modRoot;
    private bool redrawOwed;                 // Penumbra changed beyond the song's sound since the last confirmed redraw
    private string? owedWhy;                 // the first reason it did, for the "not tried" Debug line
    private SwapKind swapKind;

    // Dances & VFX without a redraw (docs/design/dance-vfx-swap.md).
    public static readonly TimeSpan SongRestartWindowLoop = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan SongRestartWindowChosen = TimeSpan.FromSeconds(5);
    private readonly IDanceRerunner? rerunner;
    private readonly Func<DanceRerun?> rerun;
    private bool switchRefreshPending;       // the switch's cue is dance/VFX only: a dance emote run once its swap starts
    private bool cueRefreshPending;          // Apply now's cue is dance/VFX only: a dance emote run next frame, no redraw
    private bool chosenRun;                  // taken by the controller: a chosen emote played (the expression runs again)
    private TimeSpan? restartWatchUntil;     // a run may restart the song: new song emitters are watched until then
    private int restartMark;
    private TimeSpan? postCheckAt;           // after a chosen emote: still running, song still playing?
    private ushort postCheckEmote;

    // Silent song check (docs/design/song-swap.md): after a switch's song-start redraw, the dance's sound is looked for.
    public static readonly TimeSpan SongSoundWindow = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan SongSoundWindowFromStop = TimeSpan.FromSeconds(8);   // PlayEmote.GiveUp (5 s) + SongSoundWindow: the On Play emote starts the dance
    private TimeSpan? songSoundUntil;        // the verdict's deadline (null: no check armed)
    private int songSoundMark;               // Recorded for the song's paths just before the redraw
    private bool songSoundLiveBefore;        // a live song sound covered the paths just before the redraw
    private Song? songSoundSong;
    private ChangeCause? songSoundCause;
    private TimeSpan songSoundWindow;

    // Song start line (docs/design/song-start-log.md): for every user, no hooks. It may restart a silent dance's loop on this client; it never switches or redraws.
    private readonly SongStartCheck? startCheck;
    private TimeSpan switchDelay;
    private TimeSpan switchWrites;           // how long the switch's Penumbra writes took
    private bool switchCueWritten;

    private bool stopping;               // Switching towards silence rather than a song
    private TimeSpan redrawAt, startedAt;
    private TimeSpan redrawHeldUntil;     // no switch redraw before this, whichever song or silence is pending
    private bool attemptedThisFrame;
    private bool playArmed, playStarted;   // a Play from stop, until its redraw (for the emote)
    private bool songStarted;              // any song start's redraw (for the expression), not silence
    private bool songSwitched;             // a switch to a song wrote Penumbra this frame; its redraw comes later (title scroller)
    private Guid? retryAfter;            // a failed attempt: try the next playable after this entry next frame
    private int failureStreak;
    private bool silenceSpoiled;         // a failed Play during the silence changed Penumbra again, and it couldn't be undone
    private Song? leftOn;                // Cue-cumber's settings for a song are in Penumbra, until a silence's redraw goes through
    private TimeSpan? interruptedEnd;    // when the song a zone change interrupted would have ended
    private bool silenceStarted, silenceLost;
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

    /// <summary>Runs just before a song is selected (docs/design/effect-browser.md, "Trying an effect"). Framework thread.</summary>
    public Action? BeforeSongStart { get; set; }

    public PlaybackEngine(QueueModel queue, Func<SongLibrary> library, SongSwitcher switcher, IPenumbraControl penumbra,
                          IClock clock, IGameState game, Func<TimeSpan> delay, Func<bool>? windowOpen = null, ILogSink? log = null,
                          CueApplier? cues = null, ISeekFiles? seeks = null, SongSwapper? swapper = null,
                          Func<string?>? modRoot = null, IDanceRerunner? rerunner = null, Func<DanceRerun?>? rerun = null,
                          SongStartCheck? startCheck = null, Func<bool>? emoteSwitches = null, Func<ushort?>? emoteAtPlay = null)
    {
        this.emoteSwitches = emoteSwitches ?? (() => false);
        this.emoteAtPlay = emoteAtPlay ?? (() => null);
        this.startCheck = startCheck;
        this.rerunner = rerunner;
        this.rerun = rerun ?? (() => null);
        this.swapper = swapper;
        this.modRoot = modRoot ?? (() => null);
        this.cues = cues;
        this.seeks = seeks;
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

    /// <summary>Playback isn't running, but a song's settings are still in Penumbra (the window closed at its end, a zone
    /// change, a refused removal): Stop still has something to turn off.</summary>
    public bool SongLeftOn => leftOn != null && !IsActive;

    /// <summary>Nothing plays, but Penumbra refused to put the dances &amp; VFX back: another Stop tries again.</summary>
    public bool DanceLeftOn => State == PlaybackState.Idle && cues is { HasChanges: true };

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

    /// <summary>
    /// True once, on the frame a switch to a song wrote Penumbra (never for silence). That switch's redraw is on a later
    /// frame, so a change made on this frame (the title scroller's temporary mod) lands in it.
    /// </summary>
    public bool TakeSongSwitch()
    {
        bool switched = songSwitched;
        songSwitched = false;
        return switched;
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

    /// <summary>True once, after a chosen emote played in place of a redraw (the expression runs again, as at a song start).</summary>
    public bool TakeChosenEmoteRun()
    {
        bool r = chosenRun;
        chosenRun = false;
        return r;
    }

    /// <summary>How long a song's redraw waits for its title at most, from when it was due.</summary>
    public static readonly TimeSpan TitleWait = TimeSpan.FromMilliseconds(500);

    /// <summary>The song's title is still being drawn (the title scroller): its redraw waits, up to <see cref="TitleWait"/>.</summary>
    public bool TitlePending { get; set; }

    /// <summary>Something outside the engine changed Penumbra beyond the song's sound (the title scroller): the next
    /// switch redraws instead of swapping.</summary>
    public void MarkRedrawOwed() => Owe(true, "the title scroller changed its mod");

    private void Owe(bool owed, string why)
    {
        if (!owed) return;
        if (!redrawOwed) owedWhy = why;
        redrawOwed = true;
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
        var r = cues.Apply(queue, entryId, song, RerunReady);
        changeLog.Cued(cause, song, r, chainNoOffLogged);
        bool jumpWritten = r.Wrote && MapCutMusic(cause);
        if (r.Warnings.Count > 0) warnings = warnings.Concat(r.Warnings).Distinct().ToList();
        bool otherEmote = emoteSwitches();
        if (r.Wrote || otherEmote) startCheck?.End(cause.Describe());
        if (!r.Wrote && !otherEmote)   // a refusal is in the warnings; nothing changed, so a running swap carries on
            return r.Writes.Count > 0 || r.Skipped.Any(k => k.Kind == CueSkipKind.ReadFailed) ? ApplyNowResult.Failed : ApplyNowResult.NothingToChange;
        if (r.Refreshable && !jumpWritten && !otherEmote && RerunReady)
        {
            // Dance/VFX only: the dance emote runs again next frame instead of a redraw; the song carries on.
            cueRefreshPending = true;
            pendingDanceChange |= r.DanceChanged;
            cueCause = cause;
            return ApplyNowResult.Applied;
        }
        cueRefreshPending = false;   // the redraw below shows any earlier change too
        CancelSwap();   // its redraw (shared with a pending seek's) replaces the swap
        pendingDanceChange |= r.DanceChanged || otherEmote;
        Owe(true, "a dance or VFX cue was applied");
        cueRedrawPending = true;
        cueCause = cause;
        return ApplyNowResult.Applied;
    }

    /// <summary>True once, on the frame of a seek's redraw (the song carries on from the jump; the expression runs again).</summary>
    public bool TakeSeekRedraw()
    {
        bool r = seekRedrawn;
        seekRedrawn = false;
        return r;
    }

    /// <summary>True once, on the frame autoplay ran out of playable songs with the window open: act as if Stop was pressed.</summary>
    public bool TakeQueueEnd()
    {
        bool ended = queueEnded;
        queueEnded = false;
        return ended;
    }

    /// <summary>True once, on the frame Penumbra accepted a silence (Stop, the queue's end, a command past it).</summary>
    public bool TakeSilenceStarted()
    {
        bool started = silenceStarted;
        silenceStarted = false;
        return started;
    }

    /// <summary>True once, when an accepted silence ended with no successful redraw. Not when a new command replaced it.</summary>
    public bool TakeSilenceLost()
    {
        bool lost = silenceLost;
        silenceLost = false;
        return lost;
    }

    private bool ArmableNow => (State == PlaybackState.Switching && !stopping) || retryAfter != null;

    // Every way out of a pending start drops the arm, without listing them.
    private void KeepArm() => playArmed &= ArmableNow;

    private void ApplyFrameCore(IReadOnlyList<PlaybackCommand> commands)
    {
        attemptedThisFrame = false;
        if (commands.Count == 0) return;

        // Seeks never touch the fold's bookkeeping: they apply only when nothing else in the frame sets a target.
        PlaybackCommand.Seek? seek = null;
        PlaybackCommand.Stop? stop = null;
        var transport = new List<PlaybackCommand>(commands.Count);
        foreach (var c in commands)
        {
            if (c is PlaybackCommand.Seek s) { seek = s; continue; }
            if (c is PlaybackCommand.Stop st) stop = st;
            transport.Add(c);
        }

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

        foreach (var cmd in transport)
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
                    else { last = pos; pos = null; vs = VState.Idle; target = Off(); }
                    break;
                case (VState.Interrupted, PlaybackCommand.Previous):
                    pos = (pos is { } cur2 ? queue.PreviousPlayable(cur2)?.EntryId : null) ?? pos;
                    if (pos is { } id3) { target = new Target.Entry(id3); vs = VState.Active; }
                    break;
                case (VState.Interrupted, PlaybackCommand.Stop):
                    last = pos; pos = null; vs = VState.Idle; target = Off();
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
                    if (SongLeftOn) target = new Target.Silence();
                    break;
            }
            if (!ReferenceEquals(target, before)) targetCause = ChangeCause.Of(cmd);
        }

        if (stop != null) retryAfter = null;   // Stop beats a retry still waiting for its frame
        if (target != null) Apply(target, explicitPick, targetCause ?? new ChangeCause(ChangeReason.Play));
        else if (stop != null && State == PlaybackState.Idle && penumbra.Status == PenumbraStatus.Available && (seekActive || cues is { HasChanges: true }))
        {
            StopAgain(ChangeCause.Of(stop));   // first: it sets the warnings, and its redraw takes the game off a jump's cut files
            if (seekActive) ClearSeek(ChangeCause.Of(stop), redrawComing: false);   // the seek left on after the window-closed song end
        }
        else if (seek != null) ApplySeek(seek);
        if (playFromStopped && ArmableNow) playArmed = true;
    }

    // Stop while idle: what an earlier Stop was refused. That Stop's redraw is over, so what goes now needs one of its own.
    private void StopAgain(ChangeCause cause)
    {
        if (cues is not { HasChanges: true }) return;
        var r = cues.Restore(isSongMod);
        changeLog.Restored(cause, r);
        warnings = r.Warnings;
        if (!r.Wrote || !game.PlayerPresent) return;
        bool redrawn = penumbra.Redraw();
        AfterRedraw(redrawn);
        changeLog.Redraw(cause, null, redrawn);
    }

    // Out of an interruption: a song left on is turned off as Stop does; otherwise there is nothing to undo.
    private Target Off() => leftOn != null ? new Target.Silence() : new Target.IdleNoIpc();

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
                DropSeekRedraw();
                var restoreWarnings = RestoreCues(cause);   // Stop from Interrupted: dances & VFX back, no redraw
                GoIdle(null);
                warnings = restoreWarnings;
                if (penumbra.Status == PenumbraStatus.Available) ClearSeek(cause, redrawComing: false);
                break;
            case Target.Silence:
                if (State == PlaybackState.Switching && stopping) return; // unchanged target
                if (!RequireAvailable())
                {
                    if (!IsActive) GoIdle(Message);   // the song stays marked as left on: a later Stop can still turn it off
                    return;
                }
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
        Owe(cueRedrawPending, "a dance or VFX cue was applied");   // Apply now's writes never got their redraw
        Owe(cueRefreshPending || switchRefreshPending, "a dance or VFX change wasn't shown yet");
        cueRefreshPending = switchRefreshPending = false;
        DropRunWatch(cause.Describe());
        CancelSwap();
        bool wasLive = State == PlaybackState.Playing || (State == PlaybackState.Switching && !stopping);
        cueRedrawPending = false;
        DropSeekRedraw();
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

        BeforeSongStart?.Invoke();   // an effect being tried ends (despawn, then its temporary mod) before the song's files change
        var writesFrom = clock.Now;
        switchCueWritten = false;
        var result = switcher.Select(song!, lib);
        if (result.Writes.Any(w => w.Result.Ok)) leftOn = result.Ok ? song : leftOn ?? song;   // a failed switch can still have changed something
        if (result.Ok)
        {
            interruptedEnd = null;
            FlushHeld();
            changeLog.Switched(cause, song!, result, chainNoOffLogged);
            switchCause = cause;
            failureStreak = 0;
            retryAfter = null;
            stopping = false;
            CurrentEntryId = entryId;
            CurrentSong = song;
            State = PlaybackState.Switching;
            switchDelay = kind == AttemptKind.Auto ? delay() : TimeSpan.Zero; // only autoplay waits
            redrawAt = clock.Now + switchDelay;
            songSwitched = true;
            warnings = result.Warnings;
            Message = null;
            pendingDanceChange = switchChangesEmote = false;
            ClearSeek(cause, redrawComing: true);   // the new song's redraw plays its own file, then the cut files go
            if (cues != null)
            {
                // Dances & VFX in the same switch, before the one redraw.
                // With only sounds changed, a swap plays the song and the emote shows the dance: no redraw either.
                var cr = cues.Apply(queue, entryId, song, wasLive && RerunOn && !redrawOwed && result.SoundOnly);
                changeLog.Cued(cause, song!, cr, chainNoOffLogged);
                if (cr.Warnings.Count > 0) warnings = warnings.Concat(cr.Warnings).Distinct().ToList();
                pendingDanceChange = cr.DanceChanged;
                switchCueWritten = cr.Wrote;
                if (wasLive && emoteSwitches())
                {
                    switchChangesEmote = pendingDanceChange = true;
                    Owe(true, "the song's dance is another emote");
                }
                else if (cr.Wrote && cr.Refreshable && wasLive && RerunOn) switchRefreshPending = true;   // a dance emote run, not a redraw
                else Owe(cr.Wrote, "the song's dance or VFX cue changed");
            }
            switchWrites = clock.Now - writesFrom;
            // Play from stop keeps its redraw (the On Play emote is timed to it); so does anything beyond sounds.
            Owe(!wasLive, "nothing was playing (Play from stop always redraws)");
            Owe(!result.SoundOnly, "the song's option changes more than its sound");
            return;
        }
        bool changed = result.Writes.Any(w => w.Result.Ok);   // its accepted writes (a mod enabled, a group Off)
        Owe(changed, "a failed switch still changed Penumbra");
        if (changed && stopping)
        {   // Stop had removed the settings and its redraw is still to come: that redraw must stay silent
            var undo = switcher.Silence();
            changeLog.Silenced(cause, undo);
            silenceSpoiled = !undo.Ok;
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
        else
        {
            GoIdle(Messages.AllFailed);
            if (penumbra.Status == PenumbraStatus.Available)
                ClearSeek(ChangeCause.AllFailedOf(chainCause ?? new ChangeCause(ChangeReason.Play)), redrawComing: false);
        }
    }

    /// <summary>Autoplay ran out of songs: the settings are removed at once, as Stop does, and a flag for the controller's On Stop emote.</summary>
    private void EndOfQueue(string? message, ChangeCause cause)
    {
        queueEnded = true;
        StartSilence(message, auto: false, cause);
    }

    /// <summary>The dance was just ended: no switch redraw for this long, so the dance's effects can stop first. A new
    /// command during the wait (Stop, then Play) keeps it.</summary>
    public void HoldRedraw(TimeSpan wait) => redrawHeldUntil = clock.Now + wait;

    private TimeSpan RedrawDue => redrawAt > redrawHeldUntil ? redrawAt : redrawHeldUntil;

    private void StartSilence(string? message, bool auto, ChangeCause cause)
    {
        interruptedEnd = null;
        if ((CurrentSong ?? leftOn) == null)
        {
            GoIdle(message);
            if (penumbra.Status == PenumbraStatus.Available) ClearSeek(cause, redrawComing: false);   // e.g. a seek left on after the window-closed song end
            return;
        }
        attemptedThisFrame = true;
        CancelSwap();
        cueRedrawPending = false;
        DropRuns(cause.Describe());
        DropSeekRedraw();
        FlushHeld();
        var r = switcher.Silence();
        changeLog.Silenced(cause, r);
        IReadOnlyList<string> restoreWarnings;
        if (r.Ok)   // the silence removed every Cue-cumber temporary setting; the dance's temporary mod goes with them
        {
            var back = cues?.SavedSettingsBack() ?? CueResult.None;
            changeLog.Restored(cause, back);
            restoreWarnings = back.Warnings;
        }
        else restoreWarnings = RestoreCues(cause);   // refused: put back what can be, mod by mod
        if (r.Ok) switchCause = cause;
        if (!r.Ok)
        {
            if (stopping) silenceLost = true;   // an earlier Stop's Bow is still to run, and the song may be on
            GoIdle(r.Error);
            warnings = restoreWarnings;
            ClearSeek(cause, redrawComing: false);   // no redraw follows a refused silence
            return;
        }
        stopping = true;
        silenceSpoiled = false;
        silenceStarted = true;
        State = PlaybackState.Switching;
        redrawAt = clock.Now + (auto ? delay() : TimeSpan.Zero);
        warnings = restoreWarnings;
        Message = message;
        ClearSeek(cause, redrawComing: true);
    }

    // ------------------------------------------------------------------ seek

    /// <summary>A pending seek redraw is dropped (a switch, a silence or an interruption replaces it).</summary>
    private void DropSeekRedraw()
    {
        seekRedrawPending = false;
        CancelCut();   // a jump still being cut is replaced too
    }

    /// <summary>A jump whose cut is being made: used only while the same song still plays.</summary>
    private sealed record PendingCut(ISeekJob Job, Guid EntryId, Song Song, TimeSpan At, ChangeCause Cause);

    private void CancelCut()
    {
        pendingCut?.Job.Cancel();
        pendingCut = null;
    }

    private void Warn(string warning)
    {
        if (!warnings.Contains(warning)) warnings = warnings.Append(warning).ToList();
    }

    /// <summary>
    /// The progress bar: jump in the playing entry. Cuts the rest of the song (re-resolved from the library, so its mod
    /// folder and files match; away from the game's thread), then points the song's game paths at the cut through the seek temporary mod, and asks for a
    /// redraw on the next frame. Before 1 s it restarts the song with its own file instead.
    /// </summary>
    private void ApplySeek(PlaybackCommand.Seek cmd)
    {
        if (seeks == null || SeekTarget(cmd) is not var (song, resolved, at, collection)) return;
        var cause = ChangeCause.Of(cmd);
        CancelCut();   // the latest jump wins
        if (at < TimeSpan.FromSeconds(1))
        {
            // From the start: the song's own file, so the seek mod goes (its files after the redraw).
            MakeWayForSeek(cause);
            if (!ClearSeek(cause, redrawComing: true)) return;
            RequestSeekRedraw(cause);
            Message = null;
            return;
        }
        pendingCut = new PendingCut(seeks.Begin(resolved, at), cmd.EntryId, song, at, cause);
        FinishCut(collection);
    }

    private void MakeWayForSeek(ChangeCause cause)
    {
        DropRunWatch(cause.Describe());   // the jump times the song from its own start
        CancelSwap();   // a second jump during a jump's swap: the new one swaps (or redraws) on its own
    }

    /// <summary>
    /// The jump's cut, once made: points Penumbra at it, as if the jump came this frame. <paramref name="collection"/>:
    /// the one looked up this frame, or null to look it up. A song that ended or changed since cancelled the cut.
    /// </summary>
    private void FinishCut(Guid? collection = null)
    {
        if (pendingCut is not { } p || State != PlaybackState.Playing || CurrentEntryId != p.EntryId
            || penumbra.Status != PenumbraStatus.Available || !game.PlayerPresent) return;
        if (!p.Job.TryTake(out var cut)) return;
        pendingCut = null;
        if (!cut.Ok)
        {
            CutFailed(p.Cause, p.Song, p.At, cut.Failure);
            return;
        }
        if ((collection ?? SeekCollection(p.Cause, p.Song, p.At)) is not { } id)
        {
            seeks!.Discard(cut);
            return;
        }
        MakeWayForSeek(p.Cause);
        var music = cues?.MusicPaths ?? Array.Empty<string>();
        var r = penumbra.SetSeekRedirect(id, WithDanceMusic(cut, music));
        changeLog.Seeked(p.Cause, p.Song, cut.Start, r);
        if (r.Outcome == SeekRedirectOutcome.Set) (cutMusic, cutEntry) = (music, p.EntryId);
        OnRedirect(p.Cause, cut, r);
    }

    /// <summary>The playing song, the library's copy of it, the clamped point and the collection; null (logged) when the seek doesn't apply.</summary>
    private (Song Song, Song Resolved, TimeSpan At, Guid Collection)? SeekTarget(PlaybackCommand.Seek cmd)
    {
        if (State != PlaybackState.Playing || CurrentEntryId != cmd.EntryId || CurrentSong is not { } song)
        {
            changeLog.SeekIgnored("not the playing song");
            return null;
        }
        if (song.Parsed.Length is not { } length)
        {
            changeLog.SeekIgnored("the song's length is unknown");
            return null;
        }
        if (queue.Find(cmd.EntryId) is not { } entry || library().Resolve(entry.Key).Song is not { IsPlayable: true } resolved)
        {
            changeLog.SeekIgnored("the song isn't playable in the library");
            return null;   // the queue is never re-keyed from here
        }
        if (!RequireAvailable()) return null;
        var max = length - TimeSpan.FromSeconds(1);
        if (max < TimeSpan.Zero) max = TimeSpan.Zero;
        var at = cmd.Position < TimeSpan.Zero ? TimeSpan.Zero : cmd.Position > max ? max : cmd.Position;
        return SeekCollection(ChangeCause.Of(cmd), song, at) is { } id ? (song, resolved, at, id) : null;
    }

    /// <summary>The character's collection, or null with a message.</summary>
    private Guid? SeekCollection(ChangeCause cause, Song song, TimeSpan at)
    {
        var coll = penumbra.PlayerCollection();
        if (coll.Ok) return coll.Id;
        Message = coll.Problem switch
        {
            CollectionProblem.NoCharacter => Messages.NoCharacter,
            CollectionProblem.NoCollection => Messages.NoCollection,
            _ => IpcResult.Failed.Message,
        };
        changeLog.SeekNotMade(cause, song, at, coll.Problem switch
        {
            CollectionProblem.NoCharacter => "no character",
            CollectionProblem.NoCollection => "no collection",
            _ => "collection lookup failed",
        });
        return null;
    }

    private void CutFailed(ChangeCause cause, Song song, TimeSpan at, SeekFailure failure)
    {
        Message = failure switch
        {
            SeekFailure.PastEnd => Strings.NowPlaying.SeekPastEnd,
            SeekFailure.ReadFailed => Strings.NowPlaying.SeekReadFailed,
            _ => Strings.NowPlaying.SeekUnsupported,
        };
        changeLog.SeekNotMade(cause, song, at, failure switch
        {
            SeekFailure.PastEnd => "past the end of the song's audio",
            SeekFailure.ReadFailed => "the song's file couldn't be read",
            _ => "the song's file can't be cut",
        });
    }

    // The cut's files, and the paths of a cued dance's own music, which play the song too. The jump's mod is above the dance's,
    // which always names the song's own file: with the jump's gone, that one plays again.
    private static IReadOnlyDictionary<string, string> WithDanceMusic(SeekCut cut, IReadOnlyList<string> music)
    {
        if (music.Count == 0 || SongSource.PickSource(cut.Files) is not { } file) return cut.Files;
        var files = new Dictionary<string, string>(cut.Files, StringComparer.Ordinal);
        foreach (string path in music) files.TryAdd(path, file);
        return files;
    }

    // Apply now put on a dance with other music while a jump is on: that music gets the cut as well, before the redraw.
    // True when the jump's mod was written: only a redraw shows that.
    private bool MapCutMusic(ChangeCause cause)
    {
        if (!seekActive || currentCut is not { } cut || CurrentSong is not { } song || cues!.MusicPaths.SequenceEqual(cutMusic)) return false;
        if (cutEntry != CurrentEntryId)   // an earlier song's jump that Penumbra refused to remove: its cut is not this song
        {
            ClearSeek(cause, redrawComing: true);
            seekAppliedThisFrame = true;
            return true;
        }
        if (penumbra.PlayerCollection() is not { Ok: true } coll) return false;
        var music = cues.MusicPaths;
        var r = penumbra.SetSeekRedirect(coll.Id, WithDanceMusic(cut, music));
        changeLog.Seeked(cause, song, cut.Start, r);
        seekAppliedThisFrame = true;   // the redraw comes after this settles
        if (r.Outcome == SeekRedirectOutcome.Set) { cutMusic = music; return true; }
        if (r.Outcome == SeekRedirectOutcome.RemoveFailed)   // the jump's last map, and its cut, stay
        {
            Message = string.Format(Strings.NowPlaying.SeekRefusedFmt, r.Result.Message);
            return true;
        }
        // No jump any more: the redraw that follows plays the song's own file from its start, then the cut goes.
        seekActive = r.Outcome == SeekRedirectOutcome.AddFailed;
        currentCut = null;
        trimAfterRedraw = true;
        Message = string.Format(Strings.NowPlaying.SeekRefusedUndoneFmt, r.Result.Message);
        return true;
    }

    /// <summary>What Penumbra did with the seek mod: in place (redraw next frame), the earlier one kept, or none left.</summary>
    private void OnRedirect(ChangeCause cause, SeekCut cut, SeekRedirect r)
    {
        switch (r.Outcome)
        {
            case SeekRedirectOutcome.Set:
                ClearCleanupWarning();   // Remove then Add left only this jump's mod
                seekActive = true;
                currentCut = cut;
                trimAfterRedraw = true;   // an earlier cut goes after this redraw
                RequestSeekRedraw(cause);
                Message = null;
                break;
            case SeekRedirectOutcome.RemoveFailed:   // the earlier jump, if any, stays as it was
                seeks!.Discard(cut);
                Message = string.Format(Strings.NowPlaying.SeekRefusedFmt, r.Result.Message);
                break;
            default:   // no seek mod in Penumbra any more: a pending redraw plays the song's own file, from its start
                seeks!.Discard(cut);
                bool undone = r.Outcome == SeekRedirectOutcome.AddFailedAfterRemove;
                // A plain AddFailed found nothing to remove in this collection, but an earlier jump's mod may still be
                // in another (the character's collection changed): keep counting it as on, so the next cleanup removes
                // it. Nothing is mapped here any more, so redraws are timed from 0 either way.
                seekActive = seekActive && r.Outcome == SeekRedirectOutcome.AddFailed;
                currentCut = null;
                if (cueRedrawPending || seekRedrawPending)
                {
                    trimAfterRedraw = true;
                    seekAppliedThisFrame = true;   // that redraw comes after this frame's removal settles
                }
                else if (!seekActive) { trimAfterRedraw = false; seeks.KeepOnly(null); }
                // still on in another collection: its cut stays until the cleanup that removes the mod
                Message = string.Format(undone ? Strings.NowPlaying.SeekRefusedUndoneFmt : Strings.NowPlaying.SeekRefusedFmt, r.Result.Message);
                break;
        }
    }

    /// <summary>Where in the song the file the game plays starts: the cut's start while a seek is on, else 0.</summary>
    // A cued dance whose own music plays the song starts there only when the jump's mod has that music too.
    private TimeSpan MappedStart => seekActive && currentCut != null && (cues?.MusicPaths.All(cutMusic.Contains) ?? true) ? currentCut.Start : TimeSpan.Zero;

    private void RequestSeekRedraw(ChangeCause cause)
    {
        seekRedrawPending = true;
        seekAppliedThisFrame = true;
        seekCause = cause;
    }

    /// <summary>
    /// Removes the seek temporary mod, when there is one. Its files go after the redraw that's coming, or at once when
    /// none is. False when Penumbra refused: the mod stays tracked and its files are kept for the next try.
    /// </summary>
    private bool ClearSeek(ChangeCause cause, bool redrawComing)
    {
        if (!seekActive || seeks == null) return true;
        var r = penumbra.RemoveSeekRedirects();
        changeLog.SeekRemoved(cause, r);
        if (!r.Ok)
        {
            ClearCleanupWarning();
            cleanupWarning = string.Format(Strings.NowPlaying.SeekCleanupFailedFmt, r.Message);
            Warn(cleanupWarning);
            return false;
        }
        seekActive = false;
        currentCut = null;
        ClearCleanupWarning();
        if (redrawComing) trimAfterRedraw = true;
        else Trim();
        return true;
    }

    /// <summary>The "couldn't remove the jump's temporary mod" warning goes once the mod is gone.</summary>
    private void ClearCleanupWarning()
    {
        if (cleanupWarning is { } shown && warnings.Contains(shown)) warnings = warnings.Where(w => w != shown).ToList();
        cleanupWarning = null;
    }

    /// <summary>Deletes every cut file but the current one (the mod may still point at it).</summary>
    private void Trim()
    {
        trimAfterRedraw = false;
        seeks?.KeepOnly(currentCut);
    }

    /// <summary>
    /// The Stops that remove nothing (from Interrupted, or after a refused silence): dances &amp; VFX back as before Play,
    /// mod by mod, while Penumbra is available (the applier checks the collection; otherwise the baseline is kept for
    /// the next Stop). Another source's temporary setting is skipped, and the dance's temporary mod goes. With nothing to put
    /// back, or Penumbra not available: no IPC.
    /// </summary>
    private IReadOnlyList<string> RestoreCues(ChangeCause cause)
    {
        if (cues is not { HasChanges: true }) return Array.Empty<string>();
        if (penumbra.Status != PenumbraStatus.Available) return Array.Empty<string>();   // kept for the next Stop that can
        var r = cues.Restore(isSongMod);
        changeLog.Restored(cause, r);
        return r.Warnings;   // a refused restore stays in the baseline: the next Stop tries again
    }

    private void GoIdle(string? message)
    {
        DropRuns("playback stopped");
        swapper?.Release();
        if (trimAfterRedraw) Trim();   // the redraw it waited for isn't coming
        DropSeekRedraw();
        if (CurrentEntryId != null) LastPlayedEntryId = CurrentEntryId;
        CurrentEntryId = null;
        CurrentSong = null;
        stopping = false;
        interruptedEnd = null;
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
        interruptedEnd = null;
        State = PlaybackState.Idle;
        Message = null;
        cues?.ForgetHistory();   // the new queue's songs start from what was on at Play
    }

    /// <summary>Moves the played marker (its row was removed, or the whole queue was mixed again): Play carries on after it,
    /// or from the top when null. Only while nothing plays.</summary>
    public void MoveLastPlayed(Guid? entryId)
    {
        if (!IsActive) LastPlayedEntryId = entryId;
    }

    // ------------------------------------------------------------------ time

    public void Tick()
    {
        TickCore();
        startCheck?.Tick(State == PlaybackState.Playing ? CurrentSong : null);
        KeepArm();
        KeepHold();
        if (retryAfter == null) FlushHeld();
    }

    private void TickCore()
    {
        FinishCut();   // before the frame's timing, as a jump's command would be
        bool switchedThisFrame = attemptedThisFrame;
        attemptedThisFrame = false;
        bool seekAppliedNow = seekAppliedThisFrame;   // a seek's redraw waits for the frame after its Penumbra write
        seekAppliedThisFrame = false;

        if (IsActive && penumbra.Status != PenumbraStatus.Available) { Interrupt(stopping ? Messages.PenumbraNotAvailable : Messages.PenumbraStopped); return; }
        if (State == PlaybackState.Playing && !game.PlayerPresent)
        {
            TimeSpan? end = CurrentSong?.Parsed.Length is { } left ? startedAt + left : null;
            Interrupt(Messages.ZoneChange);
            interruptedEnd = end;
            return;
        }
        if (State == PlaybackState.Switching && !game.PlayerPresent)
        {
            // A held redraw must not start a song later on its own: after a logout, or an automatic switch with the window closed.
            if (stopping && !game.LoggedIn)
            {
                if (!silenceSpoiled) leftOn = null;   // removed already; the next login draws the character without the song
                Interrupt(Message);
                return;
            }
            if (!stopping && (!game.LoggedIn || (!chainFromCommand && !windowOpen())))
            {
                var cause = new ChangeCause(ChangeReason.Interrupted);
                var removed = switcher.Silence();
                changeLog.Silenced(cause, removed);
                if (removed.Ok)
                {
                    if (cues != null) changeLog.Restored(cause, cues.SavedSettingsBack());
                    leftOn = null;
                }
                Interrupt(Messages.ZoneChange);   // the entry is kept: Play carries on with this song
                return;
            }
        }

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

        if (swapper != null && (swapper.Active || swapper.Watching) && CurrentSong is { } swapping)
        {
            bool watching = swapper.Watching;
            var step = swapper.Tick();
            if (step == SwapStep.Started)
            {
                bool seekSwap = watching || swapKind == SwapKind.Seek;
                changeLog.SwapStarted(swapping, seekSwap ? MappedStart : null);
                if (watching) startedAt = clock.Now - MappedStart;   // the mapped file restarted then
                else if (swapKind == SwapKind.Seek) CompleteMappedRestart(seek: true, cue: false);
                else
                {
                    if (trimAfterRedraw) Trim();
                    bool refresh = switchRefreshPending, dance = pendingDanceChange;
                    switchRefreshPending = false;
                    if (refresh) pendingDanceChange = false;   // the run shows it; no loop restart after a redraw
                    CompleteSongStart();
                    if (refresh && !RunAgain(switchCause))
                    {
                        // Refused at run time: a cue redraw next frame shows the dance and VFX (timed from it).
                        pendingDanceChange = dance;
                        cueRedrawPending = true;
                        cueCause = switchCause;
                        Owe(true, "a dance or VFX cue was applied");
                    }
                }
                return;
            }
            if (step == SwapStep.Failed)
            {
                changeLog.SwapFellBack(swapping, swapper.LastFailure);
                Owe(true, "the last swap fell back");
                if (watching || swapKind == SwapKind.Seek) seekRedrawPending = true;   // the mapped file's restart is still owed
                // A switch's fallback is the switch redraw below, this same tick.
            }
            else if (!watching) return;
        }

        if (State == PlaybackState.Switching && !switchedThisFrame && clock.Now >= RedrawDue)
        {
            if (!game.PlayerPresent) return; // held until the character is back
            if (!stopping && TitlePending && clock.Now < RedrawDue + TitleWait) return;
            if (!stopping && CurrentSong is { } next)
            {
                if (switchRefreshPending && RerunBlocked() is { } why)
                {
                    // Predictable: the whole switch redraws now rather than swapping and then redrawing.
                    changeLog.RerunFallback(next, why);
                    Owe(true, "the song's dance or VFX change needs a redraw: " + why);
                    switchRefreshPending = false;
                }
                if (TryBeginSwap(SwapKind.Switch, next)) return;
                if (switchRefreshPending) changeLog.RerunFallback(next, "the song couldn't swap");
            }
            if (switchRefreshPending)
            {
                Owe(true, "the song's dance or VFX cue changed");   // before the redraw: a refused one stays owed
                switchRefreshPending = false;
            }
            // The silent song check's readings, before the redraw: Recorded first, then whether a sound is live.
            Song? checkSong = !stopping && swapper is { Status: SongEmitterStatus.Ready } ? CurrentSong : null;
            int soundMark = checkSong != null ? swapper!.Recorded(checkSong.GamePaths) : 0;
            bool liveBefore = checkSong != null && swapper!.Covers(checkSong.GamePaths);
            var look = !stopping && CurrentSong != null ? startCheck?.BeforeRedraw() : null;
            bool changesEmote = switchChangesEmote;
            switchChangesEmote = false;
            bool redrawn = penumbra.Redraw();
            AfterRedraw(redrawn);
            changeLog.Redraw(switchCause, stopping ? null : CurrentSong, redrawn);
            if (trimAfterRedraw) Trim();   // the game is off the old cut now
            if (stopping)
            {
                if (redrawn && !silenceSpoiled) leftOn = null; else silenceLost = true;   // spoiled: Stop can still turn it off, and no Bow
                var kept = warnings; GoIdle(Message); warnings = kept;   // a refused restore stays shown
                return;
            }
            bool fromStop = playArmed;   // CompleteSongStart clears it
            CompleteSongStart();
            if (redrawn && look != null && CurrentSong is { } begun)
                startCheck!.Begin(look, begun, switchCause, new SongSwitchFacts(switchDelay, switchWrites, switchCueWritten, danceChanged, fromStop));
            // After AfterRedraw: its DropRunWatch would drop a check armed before it.
            if (redrawn && checkSong != null && !changesEmote && SoundExpected(look, fromStop)) ArmSongSoundCheck(checkSong, switchCause, soundMark, liveBefore, fromStop);
            return;
        }

        if (State == PlaybackState.Interrupted && interruptedEnd is { } over && clock.Now >= over && penumbra.Status == PenumbraStatus.Available)
        {
            // The song a zone change interrupted would be over by now. Nothing left to play: the queue ran out, as Stop.
            interruptedEnd = null;
            if (windowOpen() && queue.NextPlayable(CurrentEntryId) == null)
            {
                chainFromCommand = false;
                EndOfQueue(null, new ChangeCause(ChangeReason.QueueEnded));
            }
            return;
        }

        if (cueRefreshPending && !cueRedrawPending && !seekRedrawPending && swapper?.Active != true && swapper?.Watching != true
            && State == PlaybackState.Playing && !switchedThisFrame && game.PlayerPresent)
        {
            // Apply now's dance/VFX-only change: the dance emote runs again in place of its redraw.
            cueRefreshPending = false;
            if (RunAgain(cueCause))
            {
                pendingDanceChange = false;
                return;
            }
            Owe(true, "a dance or VFX cue was applied");
            cueRedrawPending = true;   // refused: its redraw, this same tick
        }

        WatchRun();
        WatchSongSound();

        if ((cueRedrawPending || seekRedrawPending) && State == PlaybackState.Playing && !switchedThisFrame && !seekAppliedNow
            && game.PlayerPresent)
        {
            // Apply now's or a seek's redraw (one serves both): the mapped file starts again, so the song's end is timed
            // from here, less where that file starts in the song.
            bool cue = cueRedrawPending, seek = seekRedrawPending;
            if (seek && !cue && CurrentSong is { } song && TryBeginSwap(SwapKind.Seek, song))
            {
                seekRedrawPending = false;
                return;
            }
            if (cueRefreshPending)
            {
                // A seek's redraw with Apply now's run still due: the redraw shows the dance and VFX instead.
                Owe(true, "a dance or VFX cue was applied");
                cueRefreshPending = false;
                cue = true;
            }
            cueRedrawPending = false;
            seekRedrawPending = false;
            bool ok = penumbra.Redraw();
            AfterRedraw(ok);
            var from = MappedStart;   // a cut still mapped (Apply now after a jump, or a failed switch since) keeps its timing
            changeLog.Redraw(seek ? seekCause : cueCause, CurrentSong, ok, cue: cue, seekTo: seek ? from : null);
            CompleteMappedRestart(seek, cue);
            return;
        }

        if (State == PlaybackState.Playing && !switchedThisFrame && CurrentSong?.Parsed.Length is { } length
            && swapper?.Active != true && swapper?.Watching != true   // a jump's swap times the song at its start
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

    /// <summary>A switch's song starts: at its redraw, or at its swap's confirmed start.</summary>
    private void CompleteSongStart()
    {
        playStarted |= playArmed;
        playArmed = false;
        songStarted = true;
        danceChanged = pendingDanceChange;
        pendingDanceChange = false;
        State = PlaybackState.Playing;
        startedAt = clock.Now;
        if (CurrentEntryId != null) LastPlayedEntryId = CurrentEntryId;
    }

    /// <summary>The mapped file starts again (Apply now's or a seek's redraw, or a seek's swap): timed from its start.</summary>
    private void CompleteMappedRestart(bool seek, bool cue)
    {
        startedAt = clock.Now - MappedStart;
        if (trimAfterRedraw) Trim();
        if (seek) seekRedrawn = true;
        if (cue)
        {
            cueRedrawn = true;
            danceChanged = pendingDanceChange;
            pendingDanceChange = false;
        }
    }

    // ------------------------------------------------------------------ song swap

    /// <summary>A redraw replaced the emitters when Penumbra took it; a refused one leaves a hold to be replayed.</summary>
    private void AfterRedraw(bool ok)
    {
        if (ok)
        {
            // The redraw shows every written setting: no run is due, and the song starts with it.
            cueRefreshPending = switchRefreshPending = false;
            DropRunWatch();
        }
        if (swapper == null) return;
        if (ok)
        {
            swapper.Forget();
            redrawOwed = false;
        }
        else swapper.Release();
    }

    // ------------------------------------------------------------------ dances & VFX without a redraw

    private DanceRerun? Request => rerunner == null ? null : rerun();

    /// <summary>Why runs are off altogether: the setting, the song swap (or the title scroller), the hooks. Null: on.</summary>
    private string? RerunGate()
    {
        if (rerunner == null || Request == null) return "the setting is off";
        if (swapper == null || !swapper.Allowed) return "the song swap is off or the title scroller is on";
        if (swapper.Status != SongEmitterStatus.Ready) return "its game hooks aren't ready";
        return null;
    }

    private bool RerunOn => RerunGate() == null;

    /// <summary>Apply now may run the dance emote again in place of a redraw: nothing else is coming that redraws.</summary>
    private bool RerunReady => RerunOn && !redrawOwed && swapper is { Active: false, Watching: false, Unsettled: false } && !seekRedrawPending && !cueRedrawPending;

    /// <summary>Why a run can't happen now (the gate, then the emote's own checks). Null: it can.</summary>
    private string? RerunBlocked() => RerunGate() ?? (Request is { } r ? rerunner!.CannotRunAgain(r) : "the setting is off");

    /// <summary>One dance emote run in place of a redraw. Starts the song-restart watch and, for a chosen emote, the
    /// post-run check. False when it was refused (logged); the caller redraws.</summary>
    private bool RunAgain(ChangeCause? cause)
    {
        if (CurrentSong is not { } song) return false;
        if (RerunBlocked() is { } why)
        {
            changeLog.RerunFallback(song, why);
            return false;
        }
        var request = Request!.Value;
        int mark = swapper!.Recorded(song.GamePaths);
        if (!rerunner!.RunAgain(request))
        {
            changeLog.RerunFallback(song, "the game didn't run the emote");
            return false;
        }
        bool chosen = request.Mode == DanceRerunMode.ChosenEmote;
        changeLog.RanAgain(cause, song, request, request.EmoteId);
        restartMark = mark;
        restartWatchUntil = clock.Now + (chosen ? SongRestartWindowChosen : SongRestartWindowLoop);
        postCheckAt = null;
        if (chosen)
        {
            chosenRun = true;
            bool endsInside = song.Parsed.Length is { } length && startedAt + length - clock.Now < SongRestartWindowChosen;
            if (!endsInside) postCheckAt = clock.Now + SongRestartWindowChosen;
            postCheckEmote = request.EmoteId;
        }
        return true;
    }

    /// <summary>After a run: a new emitter for the song's own path means the run restarted the song (timed from here);
    /// after a chosen emote, its window's end checks the emote still runs and the song still plays.</summary>
    private void WatchRun()
    {
        if (State != PlaybackState.Playing || CurrentSong is not { } song || swapper == null) return;
        if (restartWatchUntil is { } until)
        {
            if (swapper.Recorded(song.GamePaths) > restartMark)
            {
                startedAt = clock.Now - MappedStart;
                changeLog.SongRestartedWithDance(song);
                restartWatchUntil = null;
            }
            else if (clock.Now >= until) restartWatchUntil = null;
        }
        if (postCheckAt is { } at && clock.Now >= at)
        {
            postCheckAt = null;
            if (!swapper.Allowed || swapper.Status != SongEmitterStatus.Ready) return;   // the song can't be seen: no advice
            if (rerunner?.StillRunning() != true) changeLog.ChosenEmoteNotRunning(postCheckEmote);
            else if (!swapper.Covers(song.GamePaths))
            {
                changeLog.ChosenEmoteLostSong(song, postCheckEmote);
                Owe(true, "the song stopped after a chosen emote");
            }
        }
    }

    /// <summary>Drops every post-start watch: the run's restart watch and post-check, and the silent song check.</summary>
    /// <param name="why">What ends the song start check early, for its line.</param>
    private void DropRunWatch(string? why = null)
    {
        startCheck?.End(why);
        restartWatchUntil = null;
        postCheckAt = null;
        DropSongSoundCheck();
    }

    // ------------------------------------------------------------------ silent song check

    // A cued dance that hasn't played a song this session may have no song effect at all: silence says nothing about it.
    private bool SoundExpected(SongStartCheck.Look? look, bool fromStop)
    {
        if (cues?.PlaysMusic == true) return false;   // the hooks only see bpm*.scd sounds
        if (startCheck == null || look == null || cues?.DanceMod == null) return true;
        var emote = (fromStop ? emoteAtPlay() : null) ?? look.Sample.Dance?.Emote;
        return emote is { } e && startCheck.Proven(e);
    }

    /// <summary>After an accepted song-start redraw: the dance's sound is looked for at the deadline (logging only).</summary>
    private void ArmSongSoundCheck(Song song, ChangeCause? cause, int mark, bool liveBefore, bool fromStop)
    {
        songSoundSong = song;
        songSoundCause = cause;
        songSoundMark = mark;
        songSoundLiveBefore = liveBefore;
        songSoundWindow = fromStop ? SongSoundWindowFromStop : SongSoundWindow;
        songSoundUntil = clock.Now + songSoundWindow;
    }

    /// <summary>The verdict comes at the deadline only: a new emitter recorded for the song's paths (read first), then a
    /// playing or loading clip. Dropped silently when the hooks leave Ready or the song isn't the one playing.</summary>
    private void WatchSongSound()
    {
        if (songSoundUntil is not { } until || songSoundSong is not { } song) return;
        if (State != PlaybackState.Playing || !ReferenceEquals(CurrentSong, song) || swapper is not { Status: SongEmitterStatus.Ready })
        {
            DropSongSoundCheck();
            return;
        }
        if (clock.Now < until) return;
        bool started = swapper.Recorded(song.GamePaths) > songSoundMark;
        bool playing = started && swapper.Covers(song.GamePaths);
        if (!playing) changeLog.SongSoundMissing(songSoundCause, song, started, songSoundLiveBefore, songSoundWindow);
        DropSongSoundCheck();
    }

    private void DropSongSoundCheck()
    {
        songSoundUntil = null;
        songSoundSong = null;
        songSoundCause = null;
    }

    /// <summary>Stop, an interruption or idle: no run comes. A change not yet shown is owed a redraw.</summary>
    private void DropRuns(string? why = null)
    {
        Owe(cueRefreshPending || switchRefreshPending, "a dance or VFX change wasn't shown yet");
        cueRefreshPending = switchRefreshPending = false;
        chosenRun = false;
        DropRunWatch(why);
    }

    /// <summary>Starts a swap in place of a redraw, when everything it needs is there (docs/design/song-swap.md, D8).</summary>
    private bool TryBeginSwap(SwapKind kind, Song song)
    {
        if (swapper == null || !swapper.Allowed) return false;   // setting off or scroller on: no swap, no log line
        if (cues?.PlaysMusic == true) { NoSwap(song, "the dance plays the song through its own sound"); return false; }
        if (redrawOwed) { NoSwap(song, owedWhy ?? "Penumbra changed since the last redraw"); return false; }
        if (!swapper.CanSwap(song.GamePaths, out string path))
        {
            NoSwap(song, swapper.Status != SongEmitterStatus.Ready ? "its game hooks aren't ready" : "the dance's song sound isn't known yet");
            return false;
        }
        if (ExpectedFile(song, path, kind == SwapKind.Seek) is not { } expected) { NoSwap(song, "the song's file couldn't be located"); return false; }
        swapKind = kind;
        swapper.Begin(FileReady(path, expected));
        changeLog.SwapHeld(kind == SwapKind.Seek ? seekCause : switchCause, song, kind == SwapKind.Seek ? MappedStart : null);
        return true;
    }

    /// <summary>The file the song's game path should resolve to: the seek's cut while one is mapped, else the song's own
    /// file, built as the seek store builds it. Null when it can't be located.</summary>
    private string? ExpectedFile(Song song, string path, bool seek)
    {
        try
        {
            string key = path.ToLowerInvariant();
            if (seek && seekActive && currentCut != null)
            {
                foreach (var (k, file) in currentCut.Files)
                    if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return file;
                return null;
            }
            if (modRoot() is not { Length: > 0 } root || song.SongFiles == null) return null;
            if (!song.SongFiles.TryGetValue(key, out string? source)) return null;
            return SongSource.TryResolve(root, song.Key.ModDirectory, source, out string full) ? full : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private void NoSwap(Song song, string why) => changeLog.SwapNotTried(song, why);

    /// <summary>Penumbra resolves the game path to the expected file now. Never throws: any error is "not yet".</summary>
    private Func<bool> FileReady(string path, string expected) => () =>
    {
        try
        {
            if (penumbra.ResolvePlayerPath(path) is not { Length: > 0 } resolved) return false;
            return string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    };

    /// <summary>A command took over a running swap: it stops with no game write; a seek's restart stays owed.</summary>
    private void CancelSwap()
    {
        if (swapper == null) return;
        if (swapper.Active && swapKind == SwapKind.Seek) seekRedrawPending = true;
        swapper.Cancel();
    }

    /// <summary>A hold nobody will finish (a cancelled swap whose command didn't replace it): watched to its start while
    /// a song plays, else replayed.</summary>
    private void KeepHold()
    {
        if (swapper == null || !swapper.Unsettled || swapper.Active || swapper.Watching) return;
        if (State == PlaybackState.Switching || seekRedrawPending || cueRedrawPending) return;   // a redraw or swap is coming
        if (State == PlaybackState.Playing) swapper.Watch();
        else swapper.Release();
    }

    private void Interrupt(string? message)
    {
        DropRuns("character or Penumbra gone");
        swapper?.Release();
        DropSeekRedraw();
        if (penumbra.Status == PenumbraStatus.Available) ClearSeek(new ChangeCause(ChangeReason.Interrupted), redrawComing: false);
        if (trimAfterRedraw) Trim();   // no redraw is coming
        if (stopping)   // it was going silent anyway
        {
            silenceLost = true;
            var kept = warnings; GoIdle(message); warnings = kept;
            return;
        }
        interruptedEnd = null;
        State = PlaybackState.Interrupted;
        stopping = false;
        retryAfter = null;
        Message = message;
    }

    public PlaybackSnapshot Snapshot()
    {
        var now = clock.Now;
        TimeSpan elapsed = State == PlaybackState.Playing ? now - startedAt : TimeSpan.Zero;
        bool seekSwap = swapper != null && (swapper.Watching || (swapper.Active && swapKind == SwapKind.Seek));
        if (seekSwap && State == PlaybackState.Playing) elapsed = MappedStart;   // the bar shows where the song carries on
        bool swapping = swapper?.Active == true && swapKind == SwapKind.Switch && State == PlaybackState.Switching;
        TimeSpan? redrawIn = State == PlaybackState.Switching ? (RedrawDue > now ? RedrawDue - now : TimeSpan.Zero) : null;
        bool waiting = State == PlaybackState.Switching && RedrawDue <= now && !game.PlayerPresent;
        return new PlaybackSnapshot(State, CurrentEntryId, LastPlayedEntryId, stopping ? null : CurrentSong, stopping,
                                    elapsed, stopping ? null : CurrentSong?.Parsed.Length, redrawIn, waiting,
                                    waiting ? Messages.WaitingForCharacter : Message, warnings, swapping, SongLeftOn, DanceLeftOn);
    }
}
