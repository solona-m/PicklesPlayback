using System;
using System.IO;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PicklesPlayback.Emotes;
using PicklesPlayback.Gui;
using PicklesPlayback.Honorific;
using PicklesPlayback.Interop;
using PicklesPlayback.TitleVfx;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;
using PicklesPlayback.Localization;
using PicklesPlayback.PlayerSync;

namespace PicklesPlayback;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;
    [PluginService] public static IFramework Framework { get; private set; } = null!;
    [PluginService] public static IClientState ClientState { get; private set; } = null!;
    [PluginService] public static Dalamud.Storage.Assets.IDalamudAssetManager Assets { get; private set; } = null!;
    [PluginService] public static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] public static IChatGui Chat { get; private set; } = null!;
    [PluginService] public static IDataManager Data { get; private set; } = null!;
    [PluginService] public static ICondition Condition { get; private set; } = null!;
    [PluginService] public static IGameInteropProvider GameInterop { get; private set; } = null!;
    [PluginService] public static IGameConfig GameConfig { get; private set; } = null!;
    [PluginService] public static IGameGui GameGui { get; private set; } = null!;
    [PluginService] public static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] public static ISigScanner SigScanner { get; private set; } = null!;

    /// <summary>Hand-maintained; bump it for every build meant for the game.</summary>
    public const int BuildNumber = 41;

    private readonly WindowSystem windows = new("PicklesPlayback");
    private readonly ILogSink log;
    private readonly Configuration config;
    private readonly PenumbraIpc penumbra;
    private readonly HonorificIpc honorific;
    private readonly GameSongEmitter songEmitter;
    private readonly PlaybackController controller;
    private readonly MainWindow mainWindow;
    private readonly SettingsWindow settingsWindow;
    private readonly bool commandAdded;
    private readonly LocSetup locSetup;
    private readonly CommandInfo commandInfo;
    private readonly RepeatLimiter updateFailures;
    private readonly WaveformStore waveforms;
    private readonly SongPreview preview;
    private readonly PlayerSyncTokenRefresh playerSyncRefresh;
    private readonly ModUpdater modUpdater;
    private readonly Effects.EffectService effects;
    private readonly Effects.EffectTry effectTry;
    private readonly EffectBrowserWindow effectWindow;
    private readonly HttpUpdateSource effectSite;
    private readonly System.Collections.Generic.Dictionary<string, HttpUpdateSource> updateSources = new(StringComparer.Ordinal);

    private static void KeepBadConfigCopy()
    {
        var file = PluginInterface.ConfigFile;
        if (file.Exists) file.CopyTo(file.FullName + ".bad", overwrite: true);
    }

    /// <summary>The only place the settings are saved.</summary>
    private void SaveConfig()
    {
#if !QA_HARNESS
        PluginInterface.SavePluginConfig(config);
#endif
    }

#if QA_HARNESS
    private readonly Qa.QaHarness? qa;
#endif

    public Plugin()
    {
        locSetup = new LocSetup(PluginInterface);
        log = new DalamudLog(Log);
#if QA_HARNESS
        var qaLog = new Qa.QaLogTee(log, () => DateTimeOffset.Now, LogSaver.UserNames());
        log = qaLog;
#endif
        config = Configuration.Load(() => PluginInterface.GetPluginConfig(), KeepBadConfigCopy, out var loadWarning, out bool holdSaves);
        if (loadWarning != null) log.Warning("[Pickles] " + loadWarning);
        if (config.Migrate() is { } warning) log.Warning("[Pickles] " + warning);
        config.Clamp();
#if QA_HARNESS
        // In memory only (nothing is saved): a build under test never updates the DJ mod or touches Player Sync by itself.
        config.ModUpdateAuto = false;
        config.RenewPlayerSyncToken = false;
#endif

        // No IPC here: the controller's first update refreshes Penumbra and scans.
        var clock = new StopwatchClock();
        updateFailures = new RepeatLimiter(TimeSpan.FromSeconds(5), () => clock.Now);
        penumbra = new PenumbraIpc(PluginInterface, log);
        honorific = new HonorificIpc(PluginInterface, log);   // subscribes only; no call into Honorific here
        songEmitter = new GameSongEmitter(GameInterop, ClientState, ObjectTable, log, clock);   // no hook until the setting is on
        controller = new PlaybackController(penumbra, clock, new DalamudGameState(ClientState, ObjectTable), config,
                                            SaveConfig, log,
                                            watcher: new ModWatcher(log), mainMod: new RegistryMainModSource(log), holdSavesUntilEdit: holdSaves,
                                            emotePlayer: new GameEmotePlayer(ClientState, ObjectTable, Condition, log), emotes: EmoteSheet.Load(Data, log),
                                            windowOpen: () => mainWindow!.IsOpen,   // read at each song end (closed = no autoplay); assigned below, before Framework.Update is hooked
                                            // Cuts go to the Penumbra mod folder (the root comes later, over IPC); the config
                                            // "seek" folder is earlier builds' cut folder: swept once, never written.
                                            seeks: new SeekFileStore(() => penumbra.ModDirectory(),
                                                                     Path.Combine(PluginInterface.GetPluginConfigDirectory(), "seek"), log),
                                            honorific: honorific,
                                            // The title scroller's files also go to the Penumbra mod folder, for sync.
                                            titleFiles: new TitleVfxFileStore(log),
                                            titleTextures: new TitleTextureFactory(
                                                FontLoader.ForPlugin(() => Assets.CreateStreamAsync(Dalamud.DalamudAsset.NotoSansCjkMedium), log), log),
                                            songEmitter: songEmitter,
                                            // The list of installed dances, kept between sessions (docs/design/installed-dances.md).
                                            danceIndex: new DanceIndexStore(log, new DanceIndexFile(
                                                Path.Combine(PluginInterface.GetPluginConfigDirectory(), "dance-index.json"))),
                                            // One log line per song start, and a chat line when it's silent here (docs/design/song-start-log.md).
                                            songStarts: new GameSongStartProbe(GameConfig, ClientState, ObjectTable, Condition, GameGui,
                                                                               headphone: () => preview?.View.State == PreviewState.Playing),
                                            tellSilent: () => Chat.Print(Messages.SongSilent));

        var saver = new LogSaver(LogSaver.CandidateDirectories(PluginInterface.ConfigFile.FullName), BuildNumber,
                                 typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "?", () => DateTimeOffset.Now,
                                 redact: LogSaver.UserNames());
        Version runtime = Environment.Version;   // read once: the Player Sync refresh is checked on .NET 10 only
        settingsWindow = new SettingsWindow(() => controller.Snapshot, controller.Post, saver.Save, ShowTour, runtime);
        waveforms = new WaveformStore(WaveformStore.DefaultDirectory(), clock, log);
        // Headphone mode: plays a library song on the PC's own output only; never through the controller or Penumbra.
        // While a song plays, the game's music is muted as /bgm does (only Cue-cumber's own mute is ever undone).
        preview = new SongPreview(new NAudioPreviewAudio(), log, music: GameMusic.For(GameConfig, Framework, log));
        mainWindow = new MainWindow(() => controller.Snapshot, controller.Post, controller.Post, settingsWindow.Toggle, waveforms, preview);
        windows.AddWindow(mainWindow);
        windows.AddWindow(settingsWindow);

        // Prototype, UNVERIFIED in game; not for main until verified (docs/design/player-sync-token-refresh.md): opening
        // the window with no song on makes Player Sync renew its token now, when it has under 2 h 15 min left, so its
        // reconnect comes before a set. On by default (Settings), off on .NET 11+.
        Func<bool> songActive = () => PlayerSyncTokenRefresh.SongActive(controller.Snapshot.Playback);
        playerSyncRefresh = new PlayerSyncTokenRefresh(songActive, new PlayerSyncTokenRenewer(DalamudPluginManager.Get, songActive).RenewAsync,
                                                       log, enabled: () => controller.Snapshot.RenewPlayerSyncToken, runtime: runtime);
        mainWindow.Opened += playerSyncRefresh.OnWindowOpened;

        // DJ mod updates (docs/design/mod-update.md); started at the end, before anything reads the mod.
        // Effects come from Pickles' site, next to the update channel; nothing is fetched until the browser opens.
        effectSite = new HttpUpdateSource(Effects.CatalogueFormat.Site);
        string updateState = Path.Combine(PluginInterface.GetPluginConfigDirectory(), "mod-update");
        modUpdater = new ModUpdater(new ModUpdaterHost
        {
            Penumbra = penumbra,
            SourceFor = url => { lock (updateSources) return updateSources.TryGetValue(url, out var s) ? s : updateSources[url] = new HttpUpdateSource(url); },
            Editor = new EditorProcess(),
            SongActive = songActive,
            LoggedIn = () => ClientState.IsLoggedIn,
            Now = () => DateTimeOffset.Now,
            Log = log,
            StateDirectory = updateState,
            LockFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicklesPlayback", "mod-update.lock"),
            // the Playlist Editor's own records of the booth pictures it made (docs/adr/0004)
            EditorTexturesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicklesPlaylistEditor", "backups", "textures"),
            EffectSource = () => effectSite,
            Config = config,
            SaveConfig = SaveConfig,
            SuppressLibrary = ModWatcher.Suppress,
            Rescan = () => controller.Post(new EditCommand.Rescan(false)),
            Chat = line => Chat.Print(line),
            // an effect being tried ends (despawn, then its temporary mod) before any apply or object-store clear
            ClearEffectTry = () => effectTry?.EndAndRemove(Effects.TryEnd.Applying) ?? true,
        });
        var updateControl = new ModUpdaterControl(modUpdater);
        settingsWindow.ModUpdate = new ModUpdateViewModel(updateControl, config, SaveConfig);
        mainWindow.ModUpdateNotice = new ModUpdateNoticeViewModel(updateControl);
        // Effects (docs/design/effect-browser.md): Pickles' catalogue, added and removed through the updater.
        effects = new Effects.EffectService(modUpdater, () => effectSite, updateState, log);
        // Trying an effect on your character, as VFXEditor does: always on; nothing native happens before the first try.
        effectTry = new Effects.EffectTry(new Effects.EffectTryHost
        {
            Penumbra = penumbra,
            Spawner = new ActorVfxSpawner(SigScanner, GameInterop, ObjectTable, log),
            Log = log,
            SongActive = songActive,
            BetweenAreas = () => Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
                                 || Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51],
            Player = () => ObjectTable.LocalPlayer is { Address: not 0 } me ? (me.Address, (ulong)me.EntityId) : null,
            OnFrameworkThread = () => Framework.IsInFrameworkUpdateThread,
            Target = () => effects.State.Target,
            Fetch = modUpdater.FetchForTry,
        });
        effects.Tryer = effectTry;
        controller.Engine.BeforeSongStart = () => effectTry.EndAndRemove(Effects.TryEnd.SongStarted);
        ClientState.TerritoryChanged += OnTerritoryChanged;
        effectWindow = new EffectBrowserWindow(effects, Textures, settingsWindow.Open);
        windows.AddWindow(effectWindow);
        mainWindow.OpenEffects = effectWindow.Toggle;
        mainWindow.ShowSettings = settingsWindow.Open;

        // The updater's recovery runs before anything reads the mod (the first update does), and as late as that allows: from
        // here it holds the updates for this game client, and Dalamud never disposes a plugin that failed to load.
        try
        {
#if !QA_HARNESS
            modUpdater.Start();
#endif
            Framework.Update += OnUpdate;
            PluginInterface.UiBuilder.Draw += windows.Draw;
            PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
            PluginInterface.UiBuilder.OpenConfigUi += settingsWindow.Toggle;
            commandInfo = new CommandInfo(OnCommand) { HelpMessage = Strings.Command.XlHelp };
            Strings.Changed += OnLanguageChanged;
            try
            {
                commandAdded = CommandManager.AddHandler(CommandParser.Name, commandInfo);
                if (!commandAdded) log.Warning($"[Pickles] {CommandParser.Name} is taken by another plugin; open the window from the plugin installer.");
            }
            catch (Exception e)
            {
                log.Warning($"[Pickles] Couldn't register {CommandParser.Name}: " + LogText.Describe(e));
            }
#if QA_HARNESS
            try
            {
                qa = new Qa.QaHarness(PluginInterface, Framework, GameConfig, ObjectTable, ClientState, Chat, qaLog, controller, windows, mainWindow, preview,
                                      songEmitter, clock, BuildNumber);
            }
            catch (Exception e) { log.Warning("[Pickles] QA harness didn't start: " + LogText.Describe(e)); }
#endif
        }
        catch
        {
            modUpdater.Dispose();
            throw;
        }
    }

    // /xlhelp follows the language; the command itself is never re-registered.
    private void OnLanguageChanged() => commandInfo.HelpMessage = Strings.Command.XlHelp;

    private void ShowTour()
    {
        mainWindow.IsOpen = true;
        mainWindow.BringToFront();
        mainWindow.StartTour();
    }

    private void OnTerritoryChanged(uint territory) => effectTry.Stop(Effects.TryEnd.ZoneChanged);

    private void DisposeModUpdates()
    {
        try
        {
            ClientState.TerritoryChanged -= OnTerritoryChanged;
            effects.Dispose();
        }
        finally { modUpdater.Dispose(); }   // or the lock on the updates stays until the game closes
        effectSite.Dispose();
        lock (updateSources) foreach (var s in updateSources.Values) s.Dispose();
    }

    private void OnUpdate(IFramework framework)
    {
        try { controller.OnFrameworkUpdate(); }
        catch (Exception e)
        {
            // A failure that repeats every frame logs once per 5 s, not 60 times a second.
            string text = LogText.Describe(e);
            if (updateFailures.Allow(out int suppressed))
                log.Error("[Pickles] Update failed: " + text + (suppressed > 0 ? $" ({suppressed} more suppressed)" : ""));
        }
#if !QA_HARNESS
        try { modUpdater.Tick(); }
        catch (Exception e) { log.Debug("[Pickles] DJ mod update: tick failed (" + e.GetType().Name + ")."); }
#endif
        try { effectTry.Tick(); }
        catch (Exception e) { log.Debug("[Pickles] Effect try: tick failed (" + e.GetType().Name + ")."); }
        // Headphone mode notices a song's end, and brings the game's music back, even while the window isn't drawn.
        try { preview.Tick(); }
        catch (Exception e) { log.Debug("[Pickles] Headphone mode: tick failed (" + e.GetType().Name + ")."); }
    }

    private void OnCommand(string command, string args)
    {
        var action = CommandParser.Parse(args);
        switch (action.Kind)
        {
            case CommandKind.ToggleWindow: mainWindow.Toggle(); break;
            case CommandKind.OpenSettings: settingsWindow.Open(); break;
            case CommandKind.OpenEffects: effectWindow.IsOpen = true; break;
            case CommandKind.Transport when action.Command != null: controller.Post(action.Command); break;
            default: Chat.Print(CommandParser.HelpText); break;
        }
    }

    public void Dispose()
    {
#if QA_HARNESS
        try { qa?.Dispose(); }
        catch (Exception e) { log.Warning("[Pickles] QA harness didn't stop cleanly: " + LogText.Describe(e)); }
#endif
        ShutdownSequence.Run(
            controller.CancelScan,
            () => Framework.Update -= OnUpdate,
            DisposeModUpdates,
            preview.Dispose,
            songEmitter.Dispose,   // a held song plays again and the hooks go, before Penumbra's settings are removed
            () => { try { controller.ClearHonorificTitle(); } finally { honorific.Dispose(); } },
            penumbra.RemoveTemporarySettings,
            () => { penumbra.Dispose(); controller.Dispose(); },
            () =>
            {
                PluginInterface.UiBuilder.Draw -= windows.Draw;
                mainWindow.Opened -= playerSyncRefresh.OnWindowOpened;
                playerSyncRefresh.Dispose();
                PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
                PluginInterface.UiBuilder.OpenConfigUi -= settingsWindow.Toggle;
                Strings.Changed -= OnLanguageChanged;
                locSetup.Dispose();
                waveforms.Dispose();
            },
            () => { if (commandAdded) CommandManager.RemoveHandler(CommandParser.Name); },
            windows.RemoveAllWindows,
            controller.FlushConfig,
            log);
    }
}
