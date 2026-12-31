using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Emotes;
using PicklesPlayback.Honorific;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Queues;
using PicklesPlayback.Localization;
using PicklesPlayback.TitleVfx;

namespace PicklesPlayback.Playback;

internal sealed record QueueRow(Guid EntryId, SongKey Key, string Primary, string Rest, string Name, TimeSpan? Length, string? Code,
                                EntryStatus Status, string? Reason, bool IsCurrent, bool IsPlayed, int? Bpm = null,
                                int? Energy = null, bool EnergyOverridden = false, Cue? Cue = null, string? Display = null,
                                Song? Song = null)
{
    /// <summary>The library's song for this entry, for the headphones button; null when the library doesn't have it (yet).</summary>
    public Song? Song { get; init; } = Song;

    /// <summary>The name the row shows: "Title - Artist" from the song file's tags, else the option's base name
    /// (<see cref="Name"/>, which the tooltip keeps so two options on one file stay apart).</summary>
    public string Shown => Display ?? Name;
}

/// <summary>A found song mod for the settings checklist.</summary>
internal sealed record SongModChoice(string Directory, string Name, int Songs, bool Selected, bool Missing);

/// <summary>
/// A mod for the Dances &amp; VFX checklist: ticked ones (with their groups and roles, when read), then found ones.
/// <see cref="Suggested"/> is a tag only: nothing is ever ticked automatically. <see cref="CueOptions"/>: how many dances
/// and VFX the mod offers, from its files (the same ticked or not; 0 when not read or not installed), the settings sort key.
/// </summary>
internal sealed record CueModChoice(string Directory, string Name, bool Ticked, bool Suggested, bool Missing, bool IsSongMod,
                                    int Songs, int CueGroups, IReadOnlyList<CueGroup> Groups, int CueOptions = 0);

/// <summary>Where the list of installed dances is: not asked for yet this session, being read, or read.</summary>
internal enum DanceIndexState { NotWanted, Looking, Ready }

/// <summary>
/// What the Dances &amp; VFX panel, the queue lines and settings draw. <see cref="Live"/>: the values last seen or
/// written; <see cref="Initial"/>: the fold's starting values (touched groups at their baseline, the rest from Live);
/// <see cref="Touched"/>: groups written this set. <see cref="Version"/> goes up on any change. <see cref="InstalledDances"/>:
/// every installed dance mod (docs/design/installed-dances.md); <see cref="Recent"/>: the dances used last.
/// </summary>
internal sealed record CueView(CueModCatalog Catalog, IReadOnlyList<CueModChoice> Choices, bool FullScanDone,
                               bool RerunEmote, int Version, CueValues Live, CueValues Initial, IReadOnlySet<(string Mod, string Group)> Touched,
                               IReadOnlyList<IndexedMod>? InstalledDances = null, DanceIndexState IndexState = DanceIndexState.NotWanted,
                               IReadOnlyList<DanceKey>? Recent = null, IReadOnlyList<CuePlayed>? History = null)
{
    /// <summary>The songs whose dances &amp; VFX were applied this set (<see cref="CueHistory"/>).</summary>
    public IReadOnlyList<CuePlayed> Played => History ?? Array.Empty<CuePlayed>();

    /// <summary>Every installed mod with a dance group (docs/design/installed-dances.md).</summary>
    public IReadOnlyList<IndexedMod> Installed => InstalledDances ?? Array.Empty<IndexedMod>();

    /// <summary>Dances the DJ set from the panel, most recent first.</summary>
    public IReadOnlyList<DanceKey> RecentDances => Recent ?? Array.Empty<DanceKey>();

    public static readonly CueView Empty = new(CueModCatalog.Empty, Array.Empty<CueModChoice>(), false, true, 0, CueValues.Empty,
                                               CueValues.Empty, new HashSet<(string, string)>());
}

/// <summary>Everything the UI draws, published once per framework update.</summary>
internal sealed record ControllerSnapshot(
    PlaybackSnapshot Playback, IReadOnlyList<QueueRow> Queue, SongLibrary Library, PenumbraStatus Status,
    CollectionState Collection, string? EditMessage, bool Scanning, IReadOnlyList<SongModChoice> SongMods,
    IReadOnlyList<string> SavedQueueNames, float DelaySeconds, TimeSpan RemainingKnown, int RemainingUnknown,
    int ScanProblems, bool SongModsChosen, bool LibraryLoaded, FollowedMod? Following = null, string? EditorNote = null,
    PlayEmoteView? PlayEmote = null, EnergyOverrides? Energy = null, bool TourSeen = true, bool AutoFilterCompatible = true,
    int CompatibleEnergyRange = Configuration.DefaultCompatibleEnergyRange, PlayEmoteView? StopEmote = null, PlayEmoteView? ExpressionEmote = null,
    CueView? Cue = null, bool ShowCueNotice = false, string? ModRoot = null, bool HonorificTitleEnabled = false,
    bool HonorificTitleAbove = false, bool HonorificAvailable = false, bool TitleVfxEnabled = false,
    TitleVfxProblem TitleVfxProblem = TitleVfxProblem.None, bool SongSwapEnabled = false,
    SongEmitterStatus SongSwapStatus = SongEmitterStatus.Off, int PreviewVolume = Configuration.DefaultPreviewVolume,
    bool CueSwapEnabled = false, DanceRerunMode CueSwapMode = DanceRerunMode.RestartLoop, PlayEmoteView? CueSwapEmote = null,
    bool? CueSwapEmoteLoops = null, bool? RenewPlayerSyncToken = null,   // null: not published yet
    MixShape AutoMixShape = MixShape.Mountain)
{
    public CueView Cues => Cue ?? CueView.Empty;

    public EnergyOverrides Energies => Energy ?? EnergyOverrides.Empty;

    public bool TransportEnabled => Status == PenumbraStatus.Available && Collection == CollectionState.Ok;

    public static readonly ControllerSnapshot Initial = new(PlaybackSnapshot.Initial, Array.Empty<QueueRow>(), SongLibrary.Empty,
        PenumbraStatus.Missing, CollectionState.Unknown, null, false, Array.Empty<SongModChoice>(), Array.Empty<string>(),
        Configuration.DefaultDelaySeconds, TimeSpan.Zero, 0, 0, false, false);
}

internal delegate Task<ScanResult> ScanFunc(string modRoot, IReadOnlyDictionary<string, string> modList,
                                            IReadOnlyCollection<string>? only, CancellationToken ct);

/// <summary>
/// Owns the queue, the engine, the library and the config, all touched only on the framework thread. The UI posts
/// <see cref="EditCommand"/>s and <see cref="PlaybackCommand"/>s and reads <see cref="Snapshot"/>; each update drains
/// edits first, then playback commands, then ticks.
/// </summary>
internal sealed class PlaybackController : IDisposable
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>Config writes are at most this often; a pending change is written once the gap passes, or on unload.</summary>
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(5);

    /// <summary>A song-mod change is re-read this long after the last change signal, so an editor's burst of writes reads once.</summary>
    public static readonly TimeSpan ChangeQuiet = TimeSpan.FromSeconds(2);

    private readonly IPenumbraService penumbra;
    private readonly IClock clock;
    private readonly IGameState game;
    private readonly Configuration config;
    private readonly Action save;
    private readonly ILogSink log;
    private readonly ScanFunc scanFunc;
    private readonly SavedQueueStore store;
    private readonly EmoteCatalog emoteCatalog;
    private readonly PlayEmote playEmote;
    private readonly CueSwapEmote cueSwapEmote;
    private readonly StopEmote stopEmote;
    private readonly ExpressionEmote expressionEmote;
    private readonly CueApplier cues;
    private readonly HonorificTitle titles;
    private Song? titleNext;
    private (int, int, Guid?, SongLibrary?) titleNextStamp;
    private readonly TitleScroller? scroller;   // null when no file store was given (tests that don't exercise it)
    private PenumbraEvents frameEvents;         // the Penumbra events RefreshIfDue took this frame, for the scroller
    private readonly Func<bool> windowOpen;
    private readonly ConcurrentQueue<EditCommand> edits = new();
    private readonly ConcurrentQueue<PlaybackCommand> commands = new();

    private SongLibrary library = SongLibrary.Empty;
    private readonly SongTagStore songTags;   // the song files' own titles and artists, read in the background
    private (Song? Engine, SongLibrary? Library, Guid? Entry, Song? Shown) shownSong;   // the playing song as Now Playing shows it
    private bool libraryLoaded;
    private CollectionState collection = CollectionState.Unknown;
    private bool started;
    private TimeSpan lastRefresh;
    private bool lastPlayerPresent;
    private bool wentAway;   // interrupted, and the character was in a loading screen since
    private Task<ScanResult>? scan;
    private CancellationTokenSource? scanCts;
    private bool scanPending;
    private bool scanFullPending;
    private TimeSpan? scanRetryAt;
    private readonly IModWatcher watcher;
    private readonly IMainModSource mainMod;
    private string? registryName;
    private bool registryRead;
    private bool registryChanged;
    private readonly HashSet<string> knownSongMods = new(StringComparer.Ordinal);   // song mods seen this session
    private bool scanWasFull;
    private bool holdSaves;   // the settings file couldn't be read or copied: write nothing until a DJ edit
    private readonly HashSet<string> droppedByDefault = new(StringComparer.Ordinal); // taken off by AutoPick this session
    private IReadOnlyList<string> followedFor = Array.Empty<string>();
    private IReadOnlyDictionary<string, string>? scanList;
    private FollowedMod? followed;
    private string? editorNote;
    private TimeSpan? changeDueAt;
    private bool changeFull;
    private string? scanRoot;
    private string? libraryRoot;   // the root the applied library's files were read under (the waveform's mod root)
    private ScanResult? lastFull;
    private IReadOnlyList<string> notFound = Array.Empty<string>();
    private int scanProblems;
    private string? editMessage;
    private bool dirty;
    private TimeSpan? lastSave;
    private readonly RepeatLimiter saveFailures;
    private (int, int, Guid?, Guid?, SongLibrary?, EnergyOverrides?) rowsStamp;
    private EnergyOverrides overrides;
    private IReadOnlyList<QueueRow> rows = Array.Empty<QueueRow>();
    private readonly Dictionary<string, ModReadResult> cueReads = new(StringComparer.Ordinal);   // ticked cue mods as last read
    private CueModCatalog cueCatalog = CueModCatalog.Empty;
    private int cueVersion;
    private CueView? cueView;
    private (int, int, SongLibrary, bool, bool, DanceIndex, DanceIndexState)? cueViewStamp;
    // The list of installed dances (docs/design/installed-dances.md): read once wanted, after mod changes, or when forced.
    private readonly DanceIndexStore danceIndex;
    private readonly DanceCopyStore danceCopies;   // ...and their copies that call the DJ mod's effects
    private readonly DanceMusicStore danceMusic;   // the music the queue's dances bring themselves
    private readonly Func<string, bool> isDanceLoop;
    private (int, int, CueModCatalog)? danceMusicStamp;
    private TimeSpan? danceMusicRetryAt;
    private readonly PanelDances panel = new();
    private bool danceIndexWanted;
    private bool danceIndexStale = true;
    private bool danceIndexForce;
    private readonly HashSet<string> danceIndexDirs = new(StringComparer.Ordinal);
    private TimeSpan? danceIndexDueAt;
    private TimeSpan? danceIndexRetryAt;
    private IReadOnlyCollection<string>? scanOnly;   // the running scan's scope (null: every mod), for pending picks
    private (int Baseline, string Cued) lastHeld = (0, "");
    private bool pruneDue;   // a waiting pick was dropped: its panel-added mod may be held by nothing now
    private volatile ControllerSnapshot snapshot = ControllerSnapshot.Initial;

    public QueueModel Queue { get; } = new();
    public PlaybackEngine Engine { get; }
    private readonly ISeekFiles? seeks;
    private readonly ISongEmitter songEmitter;   // the song swap's game hooks (docs/design/song-swap.md)
    public ControllerSnapshot Snapshot => snapshot;

    public PlaybackController(IPenumbraService penumbra, IClock clock, IGameState game, Configuration config, Action save,
                              ILogSink log, ScanFunc? scanFunc = null, Func<DateTime>? utcNow = null,
                              IModWatcher? watcher = null, IMainModSource? mainMod = null, bool holdSavesUntilEdit = false,
                              IEmotePlayer? emotePlayer = null, EmoteCatalog? emotes = null, Func<bool>? windowOpen = null,
                              ISeekFiles? seeks = null, IHonorificService? honorific = null,
                              ITitleVfxFiles? titleFiles = null, ITitleTextureFactory? titleTextures = null, Func<string>? titleIds = null,
                              ISongEmitter? songEmitter = null, SongTagStore? songTags = null, DanceIndexStore? danceIndex = null,
                              ISongStartProbe? songStarts = null, Action? tellSilent = null, DanceMusicStore? danceMusic = null, DanceCopyStore? danceCopies = null)
    {
        this.songTags = songTags ?? new SongTagStore(log);
        this.danceIndex = danceIndex ?? new DanceIndexStore(log);
        this.songEmitter = songEmitter ?? NullSongEmitter.Instance;
        if (titleFiles != null && titleTextures != null) scroller = new TitleScroller(penumbra, titleFiles, titleTextures, log, titleIds);
        this.seeks = seeks;
        holdSaves = holdSavesUntilEdit;
        this.watcher = watcher ?? new NullModWatcher();
        this.mainMod = mainMod ?? new NullMainModSource();
        this.penumbra = penumbra;
        this.clock = clock;
        this.game = game;
        this.config = config;
        this.save = save;
        this.log = log;
        saveFailures = new RepeatLimiter(TimeSpan.FromMinutes(1), () => clock.Now);
        this.scanFunc = scanFunc ?? ((r, l, o, c) => SongModScanner.ScanAsync(r, l, o, c));
        store = new SavedQueueStore(config, utcNow ?? (() => DateTime.UtcNow));
        overrides = EnergyOverrides.From(config.EnergyOverrides ?? []);
        Queue.Replace(config.CurrentQueue, otherCueChanges: null);   // the startup restore keeps an over-cap queue as read
        var player = emotePlayer ?? new NullEmotePlayer();
        var catalog = emoteCatalog = emotes ?? EmoteCatalog.Empty;
        var emoteGuard = new EmoteGuard(player, log);   // one game error turns off all three emotes
        playEmote = new PlayEmote(player, catalog, clock, game, log, emoteGuard);
        stopEmote = new StopEmote(player, catalog, clock, game, log, emoteGuard);
        expressionEmote = new ExpressionEmote(player, catalog, clock, game, log, emoteGuard);
        cueSwapEmote = new CueSwapEmote(player, catalog, emoteGuard);
        this.windowOpen = windowOpen ?? (() => true);
        this.danceMusic = danceMusic ?? new DanceMusicStore(log);
        this.danceCopies = danceCopies ?? new DanceCopyStore(log);
        var loops = new Dictionary<string, bool>(StringComparer.Ordinal);   // a dance has a path per race, and every queue edit asks for all of them
        isDanceLoop = path => loops.TryGetValue(path, out bool loop) ? loop : loops[path] = catalog.DanceEmotes([path]).Count > 0;
        cues = new CueApplier(penumbra, () => cueCatalog, () => penumbra.ModDirectory(), isDanceLoop, this.danceMusic.Of, this.danceCopies.Of, EmoteSwitches);
        bool EmoteSwitches() => playEmote.WouldSwitch(config, cues!.CuedDancePaths);
        titles = new HonorificTitle(honorific ?? new NullHonorific(), log);
        Engine = new PlaybackEngine(Queue, () => library, new SongSwitcher(penumbra), penumbra, clock, game,
                                    () => TimeSpan.FromSeconds(Configuration.ClampDelay(config.SwitchDelaySeconds)),
                                    windowOpen, log, cues, seeks,   // the DJ's window is open; while false only commands change Penumbra
                                    // the song swap: only while the title scroller is off (its per-song mod needs the redraw)
                                    new SongSwapper(this.songEmitter, clock, () => config.ExperimentalSongSwap && !config.TitleVfxEnabled),
                                    () => penumbra.ModDirectory(),
                                    // dances & VFX without a redraw: the emote Cue-cumber started runs again, in the chosen mode
                                    playEmote,
                                    () => config.ExperimentalCueSwap
                                        ? new DanceRerun(config.CueSwapMode, (ushort)Configuration.ClampEmoteId(config.CueSwapEmoteId)) : null,
                                    songStarts == null ? null
                                        : new SongStartCheck(songStarts, clock, log, penumbra.ResolvePlayerPath, () => cues.DanceMod, () => playEmote.Latest,
                                                             id => catalog.LoopTimeline(id), tellSilent ?? (() => { }),
                                                             playEmote.RestartSilentLoop, () => expressionEmote.Pending),
                                    EmoteSwitches,
                                    () => playEmote.AtPlay(config, cues.CuedDancePaths));
        PruneAutoTicked();   // a panel-added mod the restored queue doesn't use goes
        // ...and one its songs use that isn't listed any more comes back, as after a Load. Other queues never ask for the index here.
        if (Queue.Cues.Any(c => c.Changes.Any(x => !CueModDirs().Contains(x.Mod, StringComparer.Ordinal))))
        {
            panel.MarkForAdoption(Queue.Entries.Select(e => e.EntryId));
            danceIndexWanted = true;
        }
    }

    public void Post(EditCommand edit) => edits.Enqueue(edit);

    public void Post(PlaybackCommand command) => commands.Enqueue(command);

    /// <summary>The song after the playing one, for the scroller to draw its title ahead; looked up only when something changed.</summary>
    private Song? UpNextForTitle()
    {
        if (!config.TitleVfxEnabled || Engine.State != PlaybackState.Playing) return null;
        var stamp = (Queue.Version, Queue.StatusVersion, Engine.CurrentEntryId, library);
        if (stamp != titleNextStamp)
        {
            titleNextStamp = stamp;
            titleNext = Queue.NextPlayable(Engine.CurrentEntryId) is { } e ? library.Resolve(e.Key).Song : null;
        }
        return titleNext;
    }

    /// <summary>The running scan, a jump's cut and the title being drawn, cancelled, for the unload wait.</summary>
    public Task? CancelScan()
    {
        scanCts?.Cancel();
        var tasks = new[] { scan, songTags.Cancel(), danceIndex.Cancel(), danceMusic.Cancel(), danceCopies.Cancel(), seeks?.CancelAll(), scroller?.CancelDrawing() }.OfType<Task>().ToArray();
        return tasks.Length switch { 0 => null, 1 => tasks[0], _ => Task.WhenAll(tasks) };
    }

    // The files of every dance that can be on in this set, read before their song starts (unchanged ones only once).
    private void ReadDanceMusic()
    {
        var stamp = (Queue.Version, cues.Version, cueCatalog);
        if (danceMusicStamp != stamp && penumbra.Status == PenumbraStatus.Available && !(danceMusicRetryAt > clock.Now))
        {
            var files = cues.CuedDances.Concat(Queue.Cues.Concat(cues.History.Select(h => h.Cue)).SelectMany(c => c.Changes))
                .SelectMany(c => c.Options.Select(o => (c.Mod, c.Group, Option: o))).Distinct()   // a queue repeats its dances
                .Select(c => (c.Mod, c.Option, Group: cueCatalog.Find(c.Mod, c.Group)))
                .Where(x => x.Group is { Role: CueRole.Dance, Type: GroupType.Single })
                .SelectMany(x => x.Group!.Option(x.Option) is { } o ? DanceMusic.LoopFiles(o, isDanceLoop).Select(f => (x.Mod, Source: f.Value, Step: DjEffects.IsStepDance(f.Key))) : [])
                .GroupBy(f => (f.Mod, f.Source), DanceMusicStore.KeyComparer).Select(g => (g.Key.Mod, g.Key.Source, Step: g.Any(f => f.Step))).ToList();
            string? root = files.Count > 0 ? penumbra.ModDirectory() : null;
            bool noRoot = files.Count > 0 && string.IsNullOrEmpty(root);
            danceMusicRetryAt = noRoot ? clock.Now + RefreshInterval : null;   // no per-frame IPC or log spam
            if (!noRoot)
            {
                danceMusicStamp = stamp;
                if (files.Count > 0) danceMusic.Request(root!, files.Select(f => (f.Mod, f.Source)).ToList());
                if (files.Count > 0) danceCopies.Request(root!, files);
            }
        }
        danceMusic.Poll();
        danceCopies.Poll();
    }

    public void OnFrameworkUpdate()
    {
        int queueVersion = Queue.Version;
        RefreshIfDue();
        songEmitter.Update(config.ExperimentalSongSwap);
        ApplyFinishedScan();
        if (songTags.Poll()) library = library.WithTags(songTags.Current);   // keys don't change: nothing to revalidate
        if (danceIndex.Poll()) cueVersion++;
        if (panel.HasAdoption && danceIndex.Ready && AdoptQueuedDances() is { } left) editMessage = left;
        StartDanceIndexIfDue();
        StartScanIfPending();
        DrainEdits();
        ReadDanceMusic();
        bool stopPressed = DrainCommands();
        Engine.Tick();
        HandOverDance(stopPressed);
        bool songStart = Engine.TakeSongStart();
        bool cueRedraw = Engine.TakeCueRedraw();
        bool seekRedraw = Engine.TakeSeekRedraw();
        bool danceChange = Engine.TakeDanceChange();
        bool chosenRun = Engine.TakeChosenEmoteRun();   // a new emote may clear the expression, as a redraw does
        if (Engine.TakePlayStart()) playEmote.OnPlayStarted(config, cues.CuedDancePaths);
        else if (danceChange) playEmote.OnDanceChanged(config, cues.CuedDancePaths);   // the new dance needs the emote's loop again; before the expression
        else if (songStart) playEmote.OnSongRedrawn(cues.CuedDancePaths);
        if (songStart || cueRedraw || seekRedraw || chosenRun) expressionEmote.OnSongStarted(config);   // a redraw clears the expression
        // Before the On Play emote's tick: while it is still to run, the expression waits, so the two never share a frame.
        expressionEmote.Tick(Engine.State == PlaybackState.Playing, playEmote.Pending);
        playEmote.Tick(Engine.State == PlaybackState.Playing, Engine.State == PlaybackState.Switching && !Engine.Stopping);
        stopEmote.Tick(Engine.Stopping, Engine.IsActive && !Engine.Stopping);
        if (stopEmote.TakeDanceEnded()) Engine.HoldRedraw(StopEmote.EffectStop);   // the frame it ended in: before any redraw
        if (Engine.State == PlaybackState.Idle && !Engine.SongLeftOn) playEmote.ForgetPlayed();
        wentAway = Engine.State == PlaybackState.Interrupted && (wentAway || !game.PlayerPresent);
        titles.Update(new TitleFrame(config.HonorificTitleEnabled, config.HonorificTitleAbove, Engine.State, Engine.Stopping, Engine.CurrentSong,
                                     songStart, songStart || cueRedraw || seekRedraw, game.PlayerPresent, game.LoggedIn));
        bool songSwitch = Engine.TakeSongSwitch();   // taken every frame, so a stale switch never applies later
        scroller?.Update(new TitleVfxFrame(config.TitleVfxEnabled, Engine.State, Engine.Stopping, Engine.CurrentSong, songSwitch, songStart,
                                           game.PlayerPresent, game.LoggedIn, penumbra.Status, frameEvents, UpNextForTitle()));
        Engine.TitlePending = scroller?.Waiting == true;
        if (scroller?.TakePenumbraChanged() == true) Engine.MarkRedrawOwed();   // its mod change needs a redraw, not a swap
        frameEvents = PenumbraEvents.None;
        // Panel-added mods nothing holds any more go, the frame their last use went (a queue change, or the baseline drop).
        var held = (cues.Baseline.Count, string.Join('\n', cues.CuedMods));
        if (Queue.Version != queueVersion || held != lastHeld || pruneDue)
        {
            lastHeld = held;
            pruneDue = false;
            PruneAutoTicked();
        }
        if (Queue.Version != queueVersion)
        {
            config.CurrentQueue = Queue.ToData();
            dirty = true;
        }
        Publish();
        if (dirty && (lastSave is not { } last || clock.Now - last >= SaveInterval)) FlushConfig();
    }

    /// <summary>Unload: clears the Honorific title Cue-cumber set, if any (after updates stop).</summary>
    public void ClearHonorificTitle() => titles.Unload();

    /// <summary>Writes a pending config change now (unload).</summary>
    public void FlushConfig()
    {
        if (!dirty || holdSaves) return;   // held: the file on disk is the only copy of the DJ's settings
        dirty = false;
        lastSave = clock.Now;
        try { save(); }
        catch (Exception e)
        {
            dirty = true;   // retried after the next interval, and by the unload flush
            if (saveFailures.Allow(out int suppressed))
                log.Warning("[Pickles] Couldn't save settings: " + LogText.Describe(e) + (suppressed > 0 ? $" ({suppressed} more failures)" : ""));
        }
    }

    // ------------------------------------------------------------------ status

    private void RefreshIfDue()
    {
        var events = penumbra.TakeEvents();
        frameEvents |= events;
        NoteModChanges(events);
        bool player = game.PlayerPresent;
        bool due = !started || (events & ~PenumbraEvents.ModsChanged) != PenumbraEvents.None || clock.Now - lastRefresh >= RefreshInterval || (player && !lastPlayerPresent);
        lastPlayerPresent = player;
        playEmote.Refresh(due, player, config);
        stopEmote.Refresh(due, player, config);
        expressionEmote.Refresh(due, player, config);
        cueSwapEmote.Refresh(due, player, config);
        if (!due) return;

        bool wasAvailable = penumbra.Status == PenumbraStatus.Available;
        penumbra.Refresh();
        lastRefresh = clock.Now;
        bool available = penumbra.Status == PenumbraStatus.Available;
        collection = !available ? CollectionState.Unknown
            : !player ? CollectionState.NoCharacter
            : penumbra.PlayerCollection() switch
            {
                { Ok: true } => CollectionState.Ok,
                { Problem: CollectionProblem.NoCharacter } => CollectionState.NoCharacter,
                { Problem: CollectionProblem.NoCollection } => CollectionState.NoCollection,
                _ => CollectionState.Unknown,
            };

        ReadRegistry(scheduleOnChange: true);

        // The panel's view of what's on: only while the DJ's window is open and there are dance & VFX mods.
        if (available && collection == CollectionState.Ok && windowOpen() && !cueCatalog.IsEmpty) cues.RefreshLive();

        if (!started || events.HasFlag(PenumbraEvents.Initialized) || (available && !wasAvailable && !libraryLoaded))
        {
            scanPending = true;
            scanFullPending |= !config.SongModsChosen;
        }
        else if (available && libraryLoaded && library.Songs.Any(x => x.Flags.HasFlag(SongFlag.NotLoaded)))
        {
            // Songs on disk that Penumbra hasn't loaded yet: recheck (IPC only, no disk) until it reloads the mod.
            library = CrossCheck(library);
            Queue.Revalidate(library);
        }
        started = true;
    }

    /// <summary>
    /// Change signals only schedule a re-read; nothing here writes to Penumbra or redraws. Our own song switches raise
    /// ModSettingChanged as Setting/EnableState, which PenumbraIpc drops; only Edited reaches here.
    /// </summary>
    private void NoteModChanges(PenumbraEvents events)
    {
        if (events.HasFlag(PenumbraEvents.ModsChanged))
        {
            MarkChange(full: true);
            MarkDanceIndexStale(Array.Empty<string>());
            panel.ForgetAll();
        }
        // Only the main DJ mod is followed. With none yet, an added or renamed mod may be the first song mod.
        foreach (var e in penumbra.TakeModEvents())
        {
            string? arrived = e.Kind == ModEventKind.Added ? e.Directory : e.NewDirectory;
            MarkDanceIndexStale(arrived != null ? new[] { arrived } : Array.Empty<string>());   // the mod it names is read again
            panel.Forget(e.Directory);
            if (e.NewDirectory != null) panel.Forget(e.NewDirectory);
            bool counts = followed == null
                ? e.Kind != ModEventKind.Deleted
                : e.Directory == followed.Directory || e.NewDirectory == followed.Directory
                  || (arrived != null && (string.Equals(arrived, registryName, StringComparison.OrdinalIgnoreCase)
                                          || notFound.Contains(arrived, StringComparer.Ordinal)
                                          || (!config.SongModsChosen && knownSongMods.Contains(arrived)))); // a re-installed song mod
            counts |= arrived != null && CueModDirs().Contains(arrived, StringComparer.Ordinal);   // a ticked dance & VFX mod came back
            if (counts) MarkChange(full: true);
        }
        var edited = penumbra.TakeEditedMods();
        if (edited.Count > 0)
        {
            MarkDanceIndexStale(edited);
            foreach (var d in edited) panel.Forget(d);
        }
        if (followed != null && edited.Contains(followed.Directory, StringComparer.Ordinal)) MarkChange(full: false);
        else if (edited.Any(d => CueModDirs().Contains(d, StringComparer.Ordinal))) MarkChange(full: false);   // re-read its groups
        if (watcher.TakeChanged()) MarkChange(full: false);
        if (changeDueAt is { } due && clock.Now >= due)
        {
            changeDueAt = null;
            scanPending = true;
            scanFullPending |= changeFull;
            changeFull = false;
        }
    }

    /// <summary>The editor's DJ mod setting; a change re-reads the library so the default and watcher follow it.</summary>
    private bool ReadRegistry(bool scheduleOnChange)
    {
        string? name = mainMod.ReadModName();
        bool changed = registryRead && !string.Equals(name, registryName, StringComparison.Ordinal); // the first read is the baseline
        registryName = name;
        registryRead = true;
        if (changed) registryChanged = true;
        if (changed && scheduleOnChange) MarkChange(full: !config.SongModsChosen);
        return changed;
    }

    private void MarkChange(bool full)
    {
        changeDueAt = clock.Now + ChangeQuiet;
        changeFull |= full;
    }

    private SongLibrary CrossCheck(SongLibrary lib)
    {
        var names = lib.Mods.ToDictionary(m => m.ModDirectory, m => m.ModName, StringComparer.Ordinal);
        return lib.WithLoadedState(dir => penumbra.AvailableSettings(dir, names[dir]));
    }

    // ------------------------------------------------------------------ library

    private void StartScanIfPending()
    {
        if (!scanPending || scan != null || penumbra.Status != PenumbraStatus.Available) return;
        if (scanRetryAt is { } at && clock.Now < at) return;
        string? root = penumbra.ModDirectory();
        var list = penumbra.ModList();
        if (string.IsNullOrEmpty(root) || list == null)
        {
            scanRetryAt = clock.Now + RefreshInterval;   // no per-frame IPC or log spam
            return;
        }
        scanRetryAt = null;
        danceCopies.SweepLeftovers(root);
        seeks?.SweepLeftovers(root);   // a crash's cut files, once the Penumbra mod folder is known (once per root)
        scanRoot = root;
        scanList = new Dictionary<string, string>(list);
        // A changed editor mod seen first here still gets the full read its default needs.
        bool full = scanFullPending | (ReadRegistry(scheduleOnChange: false) && !config.SongModsChosen);
        scanPending = false;
        scanFullPending = false;
        scanWasFull = full;
        scanCts = new CancellationTokenSource();
        IReadOnlyCollection<string>? only = full ? null
            : config.SongModDirectories.Concat(CueModDirs()).Distinct(StringComparer.Ordinal).ToList();
        scanOnly = only;
        scan = scanFunc(root, new Dictionary<string, string>(list), only, scanCts.Token);
    }

    private void ApplyFinishedScan()
    {
        if (scan is not { IsCompleted: true } done) return;
        scan = null;
        scanCts?.Dispose();
        scanCts = null;
        if (!done.IsCompletedSuccessfully)
        {
            if (done.IsFaulted)
            {
                log.Debug("[Pickles] Library scan failed: " + LogText.Describe(done.Exception!.GetBaseException()));
                scanPending = true;   // try again later, with the same scope
                scanFullPending |= scanWasFull;
                scanRetryAt = clock.Now + RefreshInterval;
            }
            else
            {
                log.Debug("[Pickles] Library scan stopped.");
                if (panel.Pending.Count > 0) scanPending = true;   // a waiting pick still needs its mod read
            }
            return;
        }
        var result = done.Result;
        scanProblems = result.Problems.Count;
        foreach (var p in result.Problems.Take(20)) log.Debug("[Pickles] " + LogText.StripPaths(p));

        if (result.FullScan)
        {
            lastFull = result;
            var installed = result.SongMods.Select(m => m.ModDirectory).ToList();
            knownSongMods.UnionWith(installed);
            if (!config.SongModsChosen)
            {
                // Not chosen by hand: the editor's DJ mod goes first. A list with an installed mod is kept as it is;
                // AutoPick only replaces a list with none, and a mod it dropped comes back when re-installed.
                var fromEditor = MainModResolver.DefaultFromRegistry(registryName, scanList, installed);
                var returning = droppedByDefault.Where(installed.Contains).ToList();
                var picked = config.SongModDirectories.Any(installed.Contains) ? config.SongModDirectories.ToList() : SongModScanner.AutoPick(result).ToList();
                picked = picked.Concat(returning.Where(d => !picked.Contains(d))).ToList();
                if (fromEditor != null) picked = picked.Where(d => d != fromEditor).Prepend(fromEditor).ToList();
                picked = picked.Take(Configuration.MaxSongMods).ToList();
                if (picked.Count > 0 && !picked.SequenceEqual(config.SongModDirectories))
                {
                    droppedByDefault.UnionWith(config.SongModDirectories.Where(d => !picked.Contains(d)));
                    droppedByDefault.ExceptWith(picked);
                    config.SongModDirectories = picked;
                    dirty = true;
                }
            }
        }
        var selected = new HashSet<string>(config.SongModDirectories, StringComparer.Ordinal);
        notFound = config.SongModDirectories.Where(d => result.NotFound.Contains(d)
                                                        || (result.FullScan && result.SongMods.All(m => m.ModDirectory != d))).ToList();
        var mods = result.SongMods.Where(m => selected.Contains(m.ModDirectory)).ToList();
        int before = library.Songs.Count;
        library = new SongLibrary(mods, songTags.Current);   // the last tags at once; this library's own pass follows
        libraryRoot = scanRoot;
        if (penumbra.Status == PenumbraStatus.Available) library = CrossCheck(library);
        if (libraryRoot != null) songTags.Request(libraryRoot, library);
        bool first = !libraryLoaded;
        libraryLoaded = true;
        Queue.Revalidate(library);
        TakeCueReads(result);
        ResolvePendingPicks(result, scanOnly);
        Follow(result.FullScan);
        string summary = $"[Pickles] Library: {library.Songs.Count} songs in {library.Groups.Count} playlists from {mods.Count} mod(s).";
        if (first || library.Songs.Count != before) log.Info(summary);
        else log.Debug(summary);
    }

    private void Follow(bool fullScan)
    {
        var counts = library.Songs.GroupBy(s => s.Key.ModDirectory, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var r = MainModResolver.Resolve(registryName, scanList, config.SongModDirectories, d => counts.GetValueOrDefault(d));
        editorNote = r.EditorNote;
        // A most-songs pick stays put through chosen-only re-reads (a half-written save mustn't move the watcher away).
        bool repick = fullScan || registryChanged || !followedFor.SequenceEqual(config.SongModDirectories);
        if (!repick && followed is { Origin: MainModOrigin.MostSongs } && r.Followed is not { Origin: MainModOrigin.Registry }
            && config.SongModDirectories.Contains(followed.Directory, StringComparer.Ordinal))
            r = r with { Followed = followed };
        registryChanged = false;
        followedFor = config.SongModDirectories.ToList();
        if (r.Followed != followed)
        {
            if (r.Followed != null)
                log.Info($"[Pickles] Following changes to {r.Followed.Directory} ({(r.Followed.Origin == MainModOrigin.Registry ? "Pickles Playlist Editor's mod" : "the song mod with the most songs")}).");
            else if (followed != null) log.Info("[Pickles] Not following any song mod for changes.");
            followed = r.Followed;
        }
        if (scanRoot != null) watcher.Watch(scanRoot, followed == null ? Array.Empty<string>() : new[] { followed.Directory });
    }

    // ------------------------------------------------------------------ edits

    private void DrainEdits()
    {
        while (edits.TryDequeue(out var edit))
        {
            // Not a DJ edit: keeps the status line and never lifts held saves.
            if (edit is EditCommand.MarkTourSeen) { if (!config.TourSeen) { config.TourSeen = true; dirty = true; } continue; }
            if (edit is EditCommand.MarkCueNoticeSeen) { if (!config.CueNoticeSeen) { config.CueNoticeSeen = true; dirty = true; } continue; }
            if (edit is EditCommand.WantDanceIndex) { danceIndexWanted = true; continue; }
            if (edit is EditCommand.RescanDances) { danceIndexWanted = true; ForceDanceIndex(); continue; }
            int version = Queue.Version;
            bool wasDirty = dirty;
            dirty = false;
            editMessage = Apply(edit);
            if (holdSaves && (Queue.Version != version || dirty)) holdSaves = false;   // a DJ edit changed something
            dirty |= wasDirty;
        }
    }

    private string? Apply(EditCommand edit)
    {
        Guid? protectedId = Engine.CurrentEntryId;
        switch (edit)
        {
            case EditCommand.AddToQueue a:
                var err = Queue.Add(a.Keys);
                if (err == null) Revalidate();
                return err;
            case EditCommand.MoveEntry m:
                Queue.Move(m.EntryId, m.Delta);
                return null;
            case EditCommand.MoveEntryTo mt:
                Queue.MoveTo(mt.EntryId, mt.Index);
                return null;
            case EditCommand.QueueNext qn:
                var nextErr = Queue.InsertAfter(Engine.CurrentEntryId ?? Engine.LastPlayedEntryId, qn.Keys);
                if (nextErr == null) Revalidate();
                return nextErr;
            case EditCommand.InsertBefore ib:
                var insertErr = Queue.InsertBefore(ib.Before, ib.Keys);
                if (insertErr == null) Revalidate();
                return insertErr;
            case EditCommand.SortQueue sq:
                Queue.SortBy(sq.By, sq.Descending, overrides);
                return null;
            case EditCommand.AutoMixQueue:
                // Stopped with nothing left to play: the whole queue is mixed, and Play starts from its top.
                bool again = Engine.State == PlaybackState.Idle && Engine.LastPlayedEntryId is { } end && Queue.NextPlayable(end) == null;
                var mix = Queue.MixAfter(again ? null : Engine.CurrentEntryId ?? Engine.LastPlayedEntryId, overrides, config.AutoMixShape);
                if (again && mix != null)
                {
                    Engine.MoveLastPlayed(null);
                    cues.ForgetHistory();   // a new set: its songs start from what was on at Play
                }
                return mix == null ? null : string.Format(Strings.Queue.MixedFmt, mix.Mixed, mix.Jumps);
            case EditCommand.SetAutoMixShape ms:
                if (!Enum.IsDefined(ms.Shape) || ms.Shape == config.AutoMixShape) return null;
                config.AutoMixShape = ms.Shape;
                dirty = true;
                return null;
            case EditCommand.RemoveEntry r:
                var above = r.EntryId == Engine.LastPlayedEntryId ? Queue.PreviousPlayable(r.EntryId)?.EntryId : null;
                if (Queue.Remove(r.EntryId, protectedId))
                {
                    if (r.EntryId == Engine.LastPlayedEntryId) Engine.MoveLastPlayed(above);   // Play carries on where it was
                    return null;
                }
                return (r.EntryId == protectedId ? Messages.PlayingCantBeRemoved : null);
            case EditCommand.ClearQueue:
                Queue.Clear(protectedId);
                if (Queue.Count == 0)   // what is added next is a new set
                {
                    Engine.MoveLastPlayed(null);
                    cues.ForgetHistory();
                }
                return null;
            case EditCommand.SaveQueueAs s:
                var saveErr = store.Save(s.Name, Queue.ToData(), s.Overwrite);
                if (saveErr == null) { dirty = true; return string.Format(Strings.Queue.SavedFmt, s.Name.Trim()); }
                return saveErr;
            case EditCommand.LoadQueue l:
                if (Engine.IsActive) return Strings.Queue.StopFirst;
                if (store.Find(l.Name) is not { } toLoad) return string.Format(Strings.Queue.NoSavedFmt, l.Name);
                var loadErr = Queue.Replace(toLoad.Items, SavedCueChanges());   // counted without the queue it replaces
                if (loadErr != null) return loadErr;
                Engine.ForgetCurrent();
                Revalidate();
                panel.ClearPending();
                pruneDue = true;
                return AdoptAfterLoad(Queue.Entries.Select(e => e.EntryId)) ?? string.Format(Strings.Queue.LoadedFmt, toLoad.Name);
            case EditCommand.AppendQueue ap:
                if (store.Find(ap.Name) is not { } toAppend) return string.Format(Strings.Queue.NoSavedFmt, ap.Name);
                var had = Queue.Entries.Select(e => e.EntryId).ToHashSet();
                var appendErr = Queue.Append(toAppend.Items, SavedCueChanges());
                if (appendErr != null) return appendErr;
                Revalidate();
                return AdoptAfterLoad(Queue.Entries.Select(e => e.EntryId).Where(id => !had.Contains(id)));
            case EditCommand.DeleteSavedQueue d:
                if (!store.Delete(d.Name)) return null;
                dirty = true;
                return string.Format(Strings.Queue.DeletedFmt, d.Name);
            case EditCommand.SetDelay sd:
                float value = Configuration.ClampDelay(sd.Seconds);
                if (value == config.SwitchDelaySeconds) return null;
                config.SwitchDelaySeconds = value;
                dirty = true;
                return null;
            case EditCommand.ApplyCueNow an:
                if (penumbra.Status != PenumbraStatus.Available || collection != CollectionState.Ok) return null;
                return Engine.ApplyCueNow(an.EntryId) is ApplyNowResult.Applied or ApplyNowResult.Failed ? null : Messages.NothingToApply;   // a refusal shows as a warning
            case EditCommand.EditCue ec:
                return EditCue(ec.EntryIds, ec.Edit);
            case EditCommand.PickDance pd:
                return PickDance(pd.EntryIds, pd.Change, pd.Replace, pd.AddToCurrent);
            case EditCommand.ToggleDance td:
                return ToggleDance(td.Edits, td.Used);
            case EditCommand.SetCueMods cm:
                return SetCueMods(cm.ModDirectories);
            case EditCommand.SetCueRole cr:
                return SetCueRole(cr.ModDirectory, cr.GroupName, cr.Role);
            case EditCommand.SetCueRerunEmote cre:
                if (cre.Enabled == config.CueRerunEmote) return null;
                config.CueRerunEmote = cre.Enabled;
                dirty = true;
                cueVersion++;
                return null;
            case EditCommand.SetPlayEmoteEnabled pe:
                if (pe.Enabled == config.PlayEmoteEnabled) return null;
                config.PlayEmoteEnabled = pe.Enabled;
                dirty = true;
                playEmote.MarkUnlockStale();
                if (!pe.Enabled) playEmote.Cancel();
                return null;
            case EditCommand.SetAutoFilterCompatible af:
                if (af.Enabled == config.AutoFilterCompatible) return null;
                config.AutoFilterCompatible = af.Enabled;
                dirty = true;
                return null;
            case EditCommand.SetHonorificTitle ht:
                if (ht.Enabled == config.HonorificTitleEnabled) return null;
                config.HonorificTitleEnabled = ht.Enabled;
                dirty = true;
                return null;
            case EditCommand.SetTitleVfx tv:
                if (tv.Enabled == config.TitleVfxEnabled) return null;
                config.TitleVfxEnabled = tv.Enabled;
                dirty = true;
                return null;
            case EditCommand.SetSongSwap sw:
                if (sw.Enabled == config.ExperimentalSongSwap) return null;
                config.ExperimentalSongSwap = sw.Enabled;
                dirty = true;
                return null;
            case EditCommand.SetRenewPlayerSyncToken rp:
                if (rp.Enabled == config.RenewPlayerSyncToken) return null;
                config.RenewPlayerSyncToken = rp.Enabled;
                dirty = true;
                return null;
            case EditCommand.SetCueSwap cs:
                if (cs.Enabled == config.ExperimentalCueSwap) return null;
                config.ExperimentalCueSwap = cs.Enabled;
                dirty = true;
                cueSwapEmote.MarkUnlockStale();
                return null;
            case EditCommand.SetCueSwapMode cm:
                if (!Enum.IsDefined(cm.Mode) || cm.Mode == config.CueSwapMode) return null;
                config.CueSwapMode = cm.Mode;
                dirty = true;
                cueSwapEmote.MarkUnlockStale();
                return null;
            case EditCommand.SetCueSwapEmoteId ce:
                int cueEmote = Configuration.ClampEmoteId(ce.EmoteId);
                if (cueEmote == config.CueSwapEmoteId) return null;
                config.CueSwapEmoteId = cueEmote;
                dirty = true;
                cueSwapEmote.MarkUnlockStale();
                return null;
            case EditCommand.SetHonorificTitleAbove ha:
                if (ha.Above == config.HonorificTitleAbove) return null;
                config.HonorificTitleAbove = ha.Above;
                dirty = true;
                return null;
            case EditCommand.SetCompatibleEnergyRange er:
                int range = Configuration.ClampEnergyRange(er.Range);
                if (range == config.CompatibleEnergyRange) return null;
                config.CompatibleEnergyRange = range;
                dirty = true;
                return null;
            case EditCommand.SetPreviewVolume pv:
                int volume = Configuration.ClampPreviewVolume(pv.Percent);
                if (volume == config.PreviewVolume) return null;
                config.PreviewVolume = volume;
                dirty = true;
                return null;
            case EditCommand.SetPlayEmoteId pi:
                int emoteId = Configuration.ClampEmoteId(pi.EmoteId);
                if (emoteId == config.PlayEmoteId) return null;
                config.PlayEmoteId = emoteId;
                dirty = true;
                playEmote.MarkUnlockStale();
                return null;
            case EditCommand.SetStopEmoteEnabled se:
                if (se.Enabled == config.StopEmoteEnabled) return null;
                config.StopEmoteEnabled = se.Enabled;
                dirty = true;
                stopEmote.MarkUnlockStale();
                if (!se.Enabled) stopEmote.SettingUnticked();
                return null;
            case EditCommand.SetStopEmoteId si:
                int stopId = Configuration.ClampEmoteId(si.EmoteId);
                if (stopId == config.StopEmoteId) return null;
                config.StopEmoteId = stopId;
                dirty = true;
                stopEmote.MarkUnlockStale();
                return null;
            case EditCommand.SetExpressionEmoteEnabled xe:   // no redraw: the next song start uses it
                if (xe.Enabled == config.ExpressionEmoteEnabled) return null;
                config.ExpressionEmoteEnabled = xe.Enabled;
                dirty = true;
                expressionEmote.MarkUnlockStale();
                if (!xe.Enabled) expressionEmote.Cancel();
                return null;
            case EditCommand.SetExpressionEmoteId xi:
                int expressionId = Configuration.ClampEmoteId(xi.EmoteId);
                if (expressionId == config.ExpressionEmoteId) return null;
                config.ExpressionEmoteId = expressionId;
                dirty = true;
                expressionEmote.MarkUnlockStale();
                return null;
            case EditCommand.SetSongMods sm:
                var dirs = sm.ModDirectories.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToList();
                if (dirs.Count > Configuration.MaxSongMods) return Messages.TooManySongMods(Configuration.MaxSongMods);
                config.SongModDirectories = dirs;
                config.SongModsChosen = true;
                dirty = true;
                scanPending = true;
                return null;
            case EditCommand.Rescan rs:
                scanPending = true;
                scanFullPending |= rs.Full;
                if (rs.Full)
                {
                    panel.ForgetAll();   // a full look: no remembered read is trusted
                    if (danceIndexWanted) ForceDanceIndex();   // before the list is wanted, its first pass checks stamps
                }
                return null;
            case EditCommand.SetEnergyOverride eo:
                return SetEnergyOverride(eo.Keys, eo.Energy);
        }
        return null;
    }

    // Keyed by the parsed base, so the override outlives the editor adding or changing a tag. Saved only on a change.
    private string? SetEnergyOverride(IReadOnlyList<SongKey> keys, int? energy)
    {
        if (energy is { } v && v is < 1 or > 10) return null;
        var list = config.EnergyOverrides ??= [];
        var targets = keys.Select(k => (k.ModDirectory, k.GroupName, Base: library.Get(k)?.Parsed.Base ?? SongNameParser.BaseName(k.OptionName)))
                          .Where(t => t.Base.Length > 0).Distinct().ToList();
        // One index per call, so a large batch against a long list stays linear.
        var byKey = new Dictionary<(string, string, string), EnergyOverrideData>();
        foreach (var o in list) byKey[(o.ModDirectory, o.GroupName, o.BaseName)] = o;
        if (energy == null)
        {
            var drop = targets.Where(t => byKey.ContainsKey(t)).ToHashSet();
            if (drop.Count == 0) return null;
            list.RemoveAll(o => drop.Contains((o.ModDirectory, o.GroupName, o.BaseName)));
        }
        else
        {
            int adding = targets.Count(t => !byKey.ContainsKey(t));
            if (adding > 0 && list.Count + adding > Configuration.MaxEnergyOverrides)
                return Messages.TooManyEnergyOverrides(Configuration.MaxEnergyOverrides, list.Count + adding - Configuration.MaxEnergyOverrides);
            bool changed = false;
            foreach (var t in targets)
            {
                if (!byKey.TryGetValue(t, out var o))
                {
                    list.Add(new EnergyOverrideData { ModDirectory = t.ModDirectory, GroupName = t.GroupName, BaseName = t.Base, Energy = energy.Value });
                    changed = true;
                }
                else if (o.Energy != energy.Value) { o.Energy = energy.Value; changed = true; }
            }
            if (!changed) return null;
        }
        overrides = EnergyOverrides.From(list);
        dirty = true;
        return null;
    }

    // ------------------------------------------------------------------ dance & VFX mods

    private IEnumerable<string> CueModDirs() => (config.CueMods ?? []).Select(m => m.ModDirectory);

    // ------------------------------------------------------------------ installed dances (docs/design/installed-dances.md)

    /// <summary>
    /// A waiting pick or queued songs use this mod for a dance that would still play once it is panel-added. A mod in the
    /// catalog (read): a group that is Dance both by guess (panel-added mods keep only those) and by the DJ's role, so one
    /// the DJ took out of Dance never keeps it, whether or not the index is ready. A mod not read: a group the index lists.
    /// </summary>
    private bool UsedForDance(string mod, IReadOnlyList<Cue> queueCues) =>
        panel.PendingMods.Contains(mod, StringComparer.Ordinal)
        || (cueCatalog.Mod(mod) != null
            ? queueCues.Any(c => c.Changes.Any(ch => ch.Mod == mod && cueCatalog.Find(mod, ch.Group) is { Role: CueRole.Dance, Guess: CueRole.Dance }))
            : panel.ShouldDemote(mod, queueCues, danceIndex.Current));

    private int AutoCount() => (config.CueMods ?? []).Count(m => m.AutoTicked);

    private void MarkDanceIndexStale(IEnumerable<string> reread)
    {
        danceIndexStale = true;
        danceIndexDirs.UnionWith(reread);
        danceIndexDueAt = clock.Now + ChangeQuiet;
    }

    /// <summary>The panel's refresh button or Settings' full rescan: every mod is read again, at once.</summary>
    private void ForceDanceIndex()
    {
        danceIndexForce = danceIndexStale = true;
        danceIndexDueAt = null;
        danceIndexRetryAt = null;   // the button doesn't wait out a failed pass's back-off
        panel.ForgetAll();
    }

    private void StartDanceIndexIfDue()
    {
        if (danceIndex.TakeFailed())
        {
            danceIndexStale = true;   // retried after the interval (or the refresh button), not every frame
            danceIndexRetryAt = clock.Now + RefreshInterval;
        }
        // A running pass finishes first: only a forced read restarts it (a burst of mod events never starves it).
        if (danceIndex.Busy && !danceIndexForce) return;
        if (!danceIndexWanted || !(danceIndexStale || danceIndexForce) || penumbra.Status != PenumbraStatus.Available) return;
        if (danceIndexDueAt is { } due && clock.Now < due) return;
        if (danceIndexRetryAt is { } retry && clock.Now < retry) return;
        string? root = penumbra.ModDirectory();
        var list = root == null ? null : penumbra.ModList();
        if (string.IsNullOrEmpty(root) || list == null)
        {
            danceIndexRetryAt = clock.Now + RefreshInterval;   // no per-frame IPC
            return;
        }
        danceIndexRetryAt = null;
        danceIndex.Request(root, list.Keys, danceIndexForce, danceIndexDirs.ToList());
        danceIndexStale = danceIndexForce = false;
        danceIndexDirs.Clear();
        danceIndexDueAt = null;
        if (danceIndex.Poll()) cueVersion++;
    }

    private DanceIndexState IndexState =>
        !danceIndexWanted ? DanceIndexState.NotWanted
        : danceIndex.Busy || !danceIndex.Ready ? DanceIndexState.Looking
        : DanceIndexState.Ready;

    /// <summary>
    /// Seeds a mod's read from what is already known: the index's reads first (a mod edited in Penumbra is read again by
    /// the index, not by a full scan), then the last full scan, then the reads of dropped mods.
    /// </summary>
    private bool SeedRead(string dir)
    {
        if (cueReads.ContainsKey(dir)) return true;
        var known = danceIndex.Reads.GetValueOrDefault(dir)
                    ?? lastFull?.Cues.Concat(lastFull.SongMods).FirstOrDefault(m => m.ModDirectory == dir) ?? panel.Recall(dir);
        if (known == null) return false;
        cueReads[dir] = known;
        return true;
    }

    private string ModName(string dir) => cueCatalog.Mod(dir)?.Name ?? danceIndex.Current.Find(dir)?.Name ?? dir;

    /// <summary>The dance changes of a cue: on a Dance group of a read mod, or on a mod that isn't read.</summary>
    private Cue DanceChanges(Cue cue) => new(cue.Changes.Where(c => cueCatalog.Mod(c.Mod) == null || cueCatalog.Find(c.Mod, c.Group)?.Role == CueRole.Dance));

    /// <summary>A cue edit; a later change to a song's dances drops that song from any pick still waiting for its mod.</summary>
    private string? EditCue(IReadOnlyList<Guid> ids, CueEdit edit)
    {
        var before = panel.Pending.Count == 0 ? null : Queue.EntriesOf(ids).ToDictionary(e => e.EntryId, e => DanceChanges(e.Cue));
        var msg = Queue.EditCue(ids, edit, cueCatalog, SavedCueChanges());
        if (msg != null || before == null) return msg;
        if (edit is CueEdit.ClearAll || edit is CueEdit.ClearRole { Role: CueRole.Dance })
            Supersede(ids);
        else
            Supersede(Queue.EntriesOf(ids).Where(e => before.TryGetValue(e.EntryId, out var b) && !b.SameAs(DanceChanges(e.Cue))).Select(e => e.EntryId));
        return null;
    }

    /// <summary>
    /// A dance picked or dropped in the panel. A mod not in the catalog is added from the panel (its own cap); with its
    /// read known the dance is set now, otherwise it waits for the scan that reads the mod.
    /// </summary>
    private string? PickDance(IReadOnlyList<Guid> ids, CueChange change, bool replace, bool add)
    {
        if (Queue.EntriesOf(ids).Count == 0) return null;
        bool adding = cueCatalog.Mod(change.Mod) == null && !(config.CueMods ?? []).Any(m => m.ModDirectory == change.Mod);
        if (adding && AutoCount() >= Configuration.MaxAutoCueMods) return string.Format(Strings.Cue.DanceModCapFmt, Configuration.MaxAutoCueMods);   // nothing changes
        Supersede(ids);
        if (cueCatalog.Mod(change.Mod) == null)
        {
            if (adding)
            {
                (config.CueMods ??= []).Add(new CueModData { ModDirectory = change.Mod, AutoTicked = true });
                dirty = true;
            }
            SeedRead(change.Mod);
            RebuildCueCatalog();
            if (cueCatalog.Mod(change.Mod) == null)
            {
                if (panel.Add(new PendingPick(ids.ToList(), change, replace, add)) != null) pruneDue = true;
                scanPending = true;
                return string.Format(Strings.Cue.AddingDanceModFmt, LogText.StripPaths(ModName(change.Mod)));
            }
        }
        var msg = ApplyDanceEdit(ids, change, replace, add);
        if (msg != null) pruneDue = true;   // refused: a mod added for it is dropped again
        return msg;
    }

    private bool IsDanceEmote(IEnumerable<string> gamePaths) => emoteCatalog.DanceEmotes(gamePaths).Count > 0;

    private string? ApplyDanceEdit(IReadOnlyList<Guid> ids, CueChange change, bool replace, bool add)
    {
        var g = cueCatalog.Find(change.Mod, change.Group);
        if (g == null || g.Role != CueRole.Dance || change.Options.Count == 0 || change.Options.Any(o => g.Option(o) == null))
            return string.Format(Strings.Cue.DanceGoneFmt, LogText.StripPaths(ModName(change.Mod)));
        if (add && g.Type == GroupType.Multi) return AddToCurrent(ids, change, g);
        CueEdit edit = replace && g.Type == GroupType.Single
            ? new CueEdit.SetDance(change, PanelDances.Displaces(change, cueCatalog, danceIndex.Current, IsDanceEmote))
            : new CueEdit.Set(change);
        var msg = Queue.EditCue(ids, edit, cueCatalog, SavedCueChanges());
        if (msg == null && Queue.EntriesOf(ids).Count > 0)
            foreach (var o in change.Options) PushRecent(new DanceKey(change.Mod, change.Group, o));
        return msg;
    }

    /// <summary>A Multi group's dance, picked before its mod was read: added to what each song has on (its own value, else
    /// what earlier songs leave on), as its checkbox does.</summary>
    private string? AddToCurrent(IReadOnlyList<Guid> ids, CueChange change, CueGroup g)
    {
        if (!cues.Live.Has(change.Mod)) cues.RefreshLive();
        var rows = Queue.CueRows;
        var edits = new List<(Guid, CueChange)>();
        foreach (var e in Queue.EntriesOf(ids))
        {
            var now = e.Cue.Get(change.Mod, change.Group)?.Options
                      ?? CueHistory.Before(cues.History, rows, Queue.IndexOf(e.EntryId), cueCatalog, cues.PanelInitial(), cues.Touched).Get(change.Mod, change.Group)
                      ?? g.DefaultOptions;
            edits.Add((e.EntryId, change with { Options = g.Options.Select(o => o.Name).Where(o => now.Contains(o) || change.Options.Contains(o)).ToList() }));
        }
        return ToggleDance(edits, new DanceKey(change.Mod, change.Group, change.Options[0]));
    }

    /// <summary>A Multi dance group's checkbox, per song; the dance ticked on counts as used once a song took it.</summary>
    private string? ToggleDance(IReadOnlyList<(Guid EntryId, CueChange Change)> edits, DanceKey? used)
    {
        Supersede(edits.Select(e => e.EntryId));
        string? first = null;
        bool ok = false;
        foreach (var (id, change) in edits)
        {
            var msg = Queue.EditCue(new[] { id }, new CueEdit.Set(change), cueCatalog, SavedCueChanges());
            if (msg == null) ok |= Queue.Find(id) != null;
            else first ??= msg;
        }
        if (ok && used is { } key) PushRecent(key);
        return first;
    }

    private void Supersede(IEnumerable<Guid> ids) => pruneDue |= panel.Supersede(ids);

    private void PushRecent(DanceKey key)
    {
        if (!PanelDances.PushRecent(config.RecentDances ??= [], key)) return;
        dirty = true;
        cueVersion++;
    }

    /// <summary>Picks waiting for a mod the finished scan read (or found gone): set now, or dropped with a message.</summary>
    private void ResolvePendingPicks(ScanResult result, IReadOnlyCollection<string>? only)
    {
        if (panel.Pending.Count == 0) return;
        bool Covered(string mod) => result.FullScan || only == null || only.Contains(mod, StringComparer.Ordinal) || result.NotFound.Contains(mod);
        foreach (var pick in panel.TakeCovered(Covered))
        {
            var ids = Queue.EntriesOf(pick.EntryIds).Select(e => e.EntryId).ToList();
            if (ids.Count == 0) continue;
            if (ApplyDanceEdit(ids, pick.Change, pick.Replace, pick.AddToCurrent) is { } msg) editMessage = msg;
        }
        PruneAutoTicked();
    }

    /// <summary>After a Load or Append: the added songs' dances bring their mods back. A message when some didn't fit.</summary>
    private string? AdoptAfterLoad(IEnumerable<Guid> added)
    {
        PruneAutoTicked();   // the replaced queue's mods first, so they don't take the room
        panel.MarkForAdoption(added);
        danceIndexWanted = true;
        return AdoptQueuedDances();
    }

    /// <summary>Adds the mods the marked entries use for dances (once the index is ready); a message when some didn't fit.</summary>
    private string? AdoptQueuedDances()
    {
        var r = panel.TakeAdoption(Queue.Entries.Select(e => (e.EntryId, e.Cue)), danceIndex.Current, danceIndex.Ready,
                                   d => (config.CueMods ?? []).Any(m => m.ModDirectory == d), AutoCount());
        if (r is not { } take) return null;
        foreach (var dir in take.Adopt)
        {
            (config.CueMods ??= []).Add(new CueModData { ModDirectory = dir, AutoTicked = true });
            if (!SeedRead(dir)) scanPending = true;
        }
        if (take.Adopt.Count > 0)
        {
            dirty = true;
            RebuildCueCatalog();
        }
        return take.LeftOut > 0 ? string.Format(Strings.Cue.LoadDanceCapFmt, take.LeftOut) : null;
    }

    /// <summary>How many times the panel-added mods were checked for removal (tests: never every frame).</summary>
    internal int PruneChecks { get; private set; }

    /// <summary>Drops panel-added mods nothing holds (the queue, a waiting pick, or Cue-cumber's writes since the last restore).</summary>
    private void PruneAutoTicked()
    {
        PruneChecks++;
        var removals = panel.Removals(config.CueMods ?? [], Queue.Cues, cues.Baseline.Keys.Concat(cues.CuedMods));
        if (removals.Count == 0) return;
        (config.CueMods ??= []).RemoveAll(m => m.AutoTicked && removals.Contains(m.ModDirectory, StringComparer.Ordinal));
        foreach (var d in removals)
            if (cueReads.Remove(d, out var read)) panel.Remember(read);
        RebuildCueCatalog();
        dirty = true;
    }

    /// <summary>Cue changes in the saved queues (the current queue's are counted by the queue itself).</summary>
    private int SavedCueChanges() => config.SavedQueues.Sum(q => q.Items.Sum(i => i.Cue?.Count ?? 0));

    /// <summary>Keeps the reads of ticked cue mods from a scan; a full scan or a not-found also forgets one that's gone.</summary>
    private void TakeCueReads(ScanResult result)
    {
        var read = new Dictionary<string, ModReadResult>(StringComparer.Ordinal);
        foreach (var m in result.SongMods.Concat(result.Cues)) read.TryAdd(m.ModDirectory, m);
        foreach (var dir in CueModDirs())
        {
            if (read.TryGetValue(dir, out var m)) cueReads[dir] = m;
            else if (result.FullScan || result.NotFound.Contains(dir)) cueReads.Remove(dir);
        }
        foreach (var dir in cueReads.Keys.Where(d => !CueModDirs().Contains(d, StringComparer.Ordinal)).ToList()) cueReads.Remove(dir);
        RebuildCueCatalog();
    }

    /// <summary>After a scan, a library change or a role edit; song-mod identity follows the current library.</summary>
    private void RebuildCueCatalog()
    {
        var songMods = new HashSet<string>(library.Songs.Select(x => x.Key.ModDirectory), StringComparer.Ordinal);
        cueCatalog = CueModCatalog.Build(cueReads, config.CueMods ?? [], songMods.Contains);
        cueVersion++;
    }

    /// <summary>
    /// Settings' ticked list (the hand-ticked set): listed mods become ticked (a panel-added one is promoted), panel-added
    /// mods not listed stay, and an un-ticked mod that queued songs or a pending pick still use for a dance stays as
    /// panel-added (dances only), room permitting.
    /// </summary>
    private string? SetCueMods(IReadOnlyList<string> directories)
    {
        var dirs = directories.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToList();
        if (dirs.Count > Configuration.MaxCueMods) return Messages.TooManyCueMods(Configuration.MaxCueMods);
        var current = config.CueMods ?? [];
        var old = current.ToDictionary(m => m.ModDirectory, StringComparer.Ordinal);
        var before = current.Select(m => (m.ModDirectory, m.AutoTicked)).ToList();
        var next = new List<CueModData>();
        foreach (var d in dirs)
        {
            var m = old.TryGetValue(d, out var had) ? had : new CueModData { ModDirectory = d };
            m.AutoTicked = false;
            next.Add(m);
        }
        var queueCues = Queue.Cues;
        int autos = current.Count(m => m.AutoTicked && !dirs.Contains(m.ModDirectory, StringComparer.Ordinal));
        foreach (var m in current.Where(m => !dirs.Contains(m.ModDirectory, StringComparer.Ordinal)))
        {
            if (m.AutoTicked) next.Add(m);
            else if (autos < Configuration.MaxAutoCueMods && UsedForDance(m.ModDirectory, queueCues))
            {
                m.AutoTicked = true;   // demoted: kept for the songs' dances, room permitting
                autos++;
                next.Add(m);
            }
        }
        if (next.Select(m => (m.ModDirectory, m.AutoTicked)).SequenceEqual(before)) return null;
        config.CueMods = next;
        dirty = true;
        // A mod read by the last full scan is known at once; the re-read fills in the rest.
        foreach (var d in next.Select(m => m.ModDirectory).Where(d => !cueReads.ContainsKey(d))) SeedRead(d);
        foreach (var d in cueReads.Keys.Where(d => !next.Any(m => m.ModDirectory == d)).ToList()) cueReads.Remove(d);
        RebuildCueCatalog();
        scanPending = true;
        return null;
    }

    private string? SetCueRole(string mod, string group, CueRole? role)
    {
        var data = (config.CueMods ?? []).FirstOrDefault(m => m.ModDirectory == mod);
        if (data == null || string.IsNullOrEmpty(group)) return null;
        if (cueCatalog.Find(mod, group) is { Locked: true }) return null;
        var roles = data.Roles ??= [];
        int at = roles.FindIndex(r => r.GroupName == group);
        if (role == null)
        {
            if (at < 0) return null;
            roles.RemoveAt(at);
        }
        else if (at >= 0)
        {
            if (roles[at].Role == role.Value) return null;
            roles[at] = new CueRoleData { GroupName = group, Role = role.Value };
        }
        else
        {
            if (config.CueMods!.Sum(m => m.Roles?.Count ?? 0) >= Configuration.MaxCueRoleOverrides)
                return Messages.TooManyCueRoles(Configuration.MaxCueRoleOverrides);
            roles.Add(new CueRoleData { GroupName = group, Role = role.Value });
        }
        dirty = true;
        RebuildCueCatalog();
        return null;
    }

    private IReadOnlyList<CueModChoice> BuildCueModChoices()
    {
        var songCounts = library.Songs.GroupBy(x => x.Key.ModDirectory, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var list = new List<CueModChoice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in (config.CueMods ?? []).Where(m => !m.AutoTicked).Select(m => m.ModDirectory))
        {
            if (!seen.Add(dir)) continue;
            var mod = cueCatalog.Mod(dir);
            cueReads.TryGetValue(dir, out var read);
            list.Add(new CueModChoice(dir, mod?.Name ?? read?.ModName ?? dir, true, read != null && CueModCatalog.Suggested(read), read == null && libraryLoaded && !scanPending && scan == null,
                                      songCounts.ContainsKey(dir), songCounts.GetValueOrDefault(dir), read?.CueGroupCount ?? 0,
                                      mod?.Groups ?? (IReadOnlyList<CueGroup>)Array.Empty<CueGroup>(), read?.CueOptionCount ?? 0));
        }
        foreach (var m in lastFull?.Cues ?? (IEnumerable<ModReadResult>)Array.Empty<ModReadResult>())
        {
            if (!seen.Add(m.ModDirectory)) continue;
            list.Add(new CueModChoice(m.ModDirectory, m.ModName, false, CueModCatalog.Suggested(m), false, m.HasSongs,
                                      songCounts.GetValueOrDefault(m.ModDirectory), m.CueGroupCount, Array.Empty<CueGroup>(), m.CueOptionCount));
        }
        return list;
    }

    private CueView BuildCueView()
    {
        var state = IndexState;
        var stamp = (cueVersion, cues.Version, library, lastFull != null, libraryLoaded && scan == null && !scanPending, danceIndex.Current, state);
        if (cueView != null && cueViewStamp == stamp) return cueView;
        cueViewStamp = stamp;
        return cueView = new CueView(cueCatalog, BuildCueModChoices(), lastFull != null, config.CueRerunEmote,
                                     cueVersion * 100003 + cues.Version, cues.Live, cues.PanelInitial(), cues.Touched,
                                     danceIndex.Current.DanceMods, state,
                                     (config.RecentDances ?? []).Select(r => new DanceKey(r.ModDirectory, r.GroupName, r.OptionName)).ToList(),
                                     cues.History);
    }

    private void Revalidate()
    {
        if (libraryLoaded) Queue.Revalidate(library);
    }

    // ------------------------------------------------------------------ playback

    /// <summary>
    /// Hands the On Play emote to the On Stop emote once Penumbra accepted the silence. Keep it right after Engine.Tick(),
    /// before the emote ticks and ForgetPlayed: a silence never redraws in the frame it starts, so the dance still ends
    /// before that redraw. A refused Stop hands nothing over: the song is still on, and so is its dance.
    /// </summary>
    private void HandOverDance(bool stopPressed)
    {
        bool queueEnd = Engine.TakeQueueEnd();
        if (Engine.TakeSilenceStarted())
        {
            var dance = playEmote.OnStop();
            if (wentAway && !stopPressed) dance = null;   // the loading screen ended ours: one started by hand since is the DJ's own
            stopEmote.OnStop(dance, config, bow: stopPressed || queueEnd);
        }
        else if (stopPressed && Engine.IsActive && !Engine.Stopping) stopEmote.OnStop(playEmote.OnStop(), config);   // Stop, then Play or Next in one frame: ends as resumed
        if (Engine.TakeSilenceLost()) stopEmote.Abandon();
    }

    /// <returns>Whether Stop was among them.</returns>
    private bool DrainCommands()
    {
        var list = new List<PlaybackCommand>();
        while (commands.TryDequeue(out var c)) list.Add(c);
        if (list.Count > 0 && (penumbra.Status != PenumbraStatus.Available || collection != CollectionState.Ok))
        {
            // Without Penumbra or a character only Stop goes through (it can remove Cue-cumber's settings without a character).
            int dropped = list.RemoveAll(c => c is not PlaybackCommand.Stop);
            if (dropped > 0) log.Debug($"[Pickles] Ignored {dropped} transport command(s): Penumbra or the character isn't ready.");
        }
        if (list.Count > 0) editMessage = null;   // a stale "Saved …" mustn't hide what playback says next
        Engine.ApplyFrame(list);
        return list.Any(c => c is PlaybackCommand.Stop);
    }

    // ------------------------------------------------------------------ snapshot

    private void Publish()
    {
        var pb = Engine.Snapshot();
        if (Shown(pb) is var song && !ReferenceEquals(song, pb.Song)) pb = pb with { Song = song };
        var stamp = (Queue.Version, Queue.StatusVersion, pb.CurrentEntryId, pb.LastPlayedEntryId, library, overrides);
        if (stamp != rowsStamp)
        {
            rowsStamp = stamp;
            rows = BuildRows(pb);
        }
        Guid? from = pb.CurrentEntryId ?? NextAfterLast(pb.LastPlayedEntryId);
        var (known, unknown) = Queue.RemainingTime(k => library.Get(k)?.Parsed.Length, from, config.SwitchDelaySeconds);
        if (from == null && pb.LastPlayedEntryId != null) (known, unknown) = (TimeSpan.Zero, 0);

        snapshot = new ControllerSnapshot(pb, rows, library, penumbra.Status, collection, editMessage, scan != null || scanPending,
            BuildSongModChoices(), config.SavedQueues.Select(q => q.Name).ToList(), config.SwitchDelaySeconds,
            known, unknown, scanProblems, config.SongModsChosen, libraryLoaded, followed, editorNote, playEmote.View(config), overrides, config.TourSeen,
            config.AutoFilterCompatible, config.CompatibleEnergyRange, stopEmote.View(config), expressionEmote.View(config), BuildCueView(),
            // held while the first-run tour is still to come, so a new DJ never gets the two at once
            config.TourSeen && !config.CueNoticeSeen && !(config.CueMods ?? []).Any(m => !m.AutoTicked), libraryRoot,
            config.HonorificTitleEnabled, config.HonorificTitleAbove, titles.Available, config.TitleVfxEnabled,
            scroller?.Problem ?? TitleVfxProblem.None, config.ExperimentalSongSwap, songEmitter.Status, config.PreviewVolume,
            config.ExperimentalCueSwap, config.CueSwapMode, cueSwapEmote.View(config), cueSwapEmote.Loops(config),
            config.RenewPlayerSyncToken, config.AutoMixShape);
    }

    private Guid? NextAfterLast(Guid? last) => last is { } l ? Queue.NextPlayable(l)?.EntryId : Queue.FirstPlayable()?.EntryId;

    private IReadOnlyList<QueueRow> BuildRows(PlaybackSnapshot pb)
    {
        Guid? marker = pb.CurrentEntryId ?? pb.LastPlayedEntryId;
        int markerIndex = marker is { } m ? Queue.IndexOf(m) : -1;
        var list = new List<QueueRow>(Queue.Count);
        for (int i = 0; i < Queue.Count; i++)
        {
            var e = Queue.Entries[i];
            var song = library.Get(e.Key);
            var parsed = song?.Parsed ?? SongNameParser.Parse(e.Key.OptionName);
            int? own = overrides.OverrideOf(e.Key.ModDirectory, e.Key.GroupName, parsed.Base);
            bool current = e.EntryId == pb.CurrentEntryId;
            bool played = markerIndex >= 0 && (i < markerIndex || (i == markerIndex && pb.CurrentEntryId == null));
            list.Add(new QueueRow(e.EntryId, e.Key, parsed.Primary, parsed.Rest, parsed.Base, parsed.Length, parsed.CamelotCode, e.Status, e.Reason,
                                  current, played, parsed.Bpm, own ?? parsed.Energy, own != null, e.Cue.IsEmpty ? null : e.Cue, parsed.Display, song));
        }
        return list;
    }

    /// <summary>
    /// The playing song with the tags its library entry has now (they can arrive mid-song), resolved as the waveform
    /// resolves it. Display only: <see cref="PlaybackEngine.CurrentSong"/> is never swapped, so the Honorific title and
    /// the scroller keep their text until the next song. The same instance while neither the song nor the library
    /// changes; when the library no longer finds it (renamed mid-song), the last copy shown, so tags are never lost.
    /// </summary>
    private Song? Shown(PlaybackSnapshot pb)
    {
        var s = pb.Song;
        if (s == null) { shownSong = default; return null; }
        var (engine, lib, entry, shown) = shownSong;
        bool same = ReferenceEquals(s, engine) && entry == pb.CurrentEntryId;
        if (same && ReferenceEquals(lib, library)) return shown;
        Song next;
        if (library.Resolve(s.Key).Song is { } now)
        {
            var parsed = s.Parsed.WithTags(now.Parsed.Tags);
            next = ReferenceEquals(parsed, s.Parsed) ? s : s with { Parsed = parsed };
        }
        else next = same && shown != null ? shown : s;
        shownSong = (s, library, pb.CurrentEntryId, next);
        return next;
    }

    private IReadOnlyList<SongModChoice> BuildSongModChoices()
    {
        var selected = new HashSet<string>(config.SongModDirectories, StringComparer.Ordinal);
        var choices = new List<SongModChoice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<ModReadResult> found = lastFull?.SongMods ?? (IEnumerable<ModReadResult>)library.Mods;
        foreach (var m in found)
        {
            if (!seen.Add(m.ModDirectory)) continue;
            choices.Add(new SongModChoice(m.ModDirectory, m.ModName, m.Groups.Where(g => g.Type == GroupType.Single).Sum(g => g.Options.Count(o => o.IsSong)),
                                          selected.Contains(m.ModDirectory), false));
        }
        foreach (var d in config.SongModDirectories)
            if (seen.Add(d)) choices.Add(new SongModChoice(d, d, 0, true, notFound.Contains(d)));
        return choices;
    }

    /// <summary>Runs after Penumbra's cleanup (ShutdownSequence): the seek mods are gone, so their cut files go too.</summary>
    public void Dispose()
    {
        songTags.Cancel();
        danceIndex.Cancel();
        playEmote.Cancel();
        stopEmote.Cancel();
        expressionEmote.Cancel();
        watcher.Dispose();
        seeks?.DeleteAll();   // any still held by the game are swept at the next start
        scroller?.Dispose();  // the title mods went in Penumbra's cleanup; their files and the font go now
    }
}

internal sealed class NullModWatcher : IModWatcher
{
    public void Watch(string modRoot, IReadOnlyCollection<string> modDirectories) { }
    public bool TakeChanged() => false;
    public void Dispose() { }
}
