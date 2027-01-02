using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Penumbra;

/// <summary>
/// Penumbra IPC by label. Labels and signatures are copied from Penumbra.Api's IpcSubscribers (MIT); no Penumbra.Api
/// package ships. Creating the subscribers never calls Penumbra, so the constructor is safe when Penumbra is absent.
/// Every change is temporary Penumbra state, never saved: Cue-cumber's temporary settings, and the seek temporary mod
/// a progress-bar jump adds (docs/design/song-seek.md), and the title scroller's temporary mod (docs/design/title-scroller.md).
/// The one exception is <see cref="IPenumbraModAdmin"/>, used only by the DJ mod updater: it reloads a mod after an update
/// and re-saves choices the update shifted (docs/adr/0002-dj-mod-updates-write-the-mod.md).
/// Every call catches its own failure. Framework thread only, except the event handlers, which only set flags.
/// </summary>
internal sealed class PenumbraIpc : IPenumbraService, IPenumbraModAdmin, IEffectTryPenumbra, IDisposable
{
    public const string LabelApiVersion = "Penumbra.ApiVersion.V5";
    public const string LabelGetEnabledState = "Penumbra.GetEnabledState";
    public const string LabelEnabledChange = "Penumbra.EnabledChange";
    public const string LabelInitialized = "Penumbra.Initialized";
    public const string LabelDisposed = "Penumbra.Disposed";
    public const string LabelGetModDirectory = "Penumbra.GetModDirectory";
    public const string LabelGetModList = "Penumbra.GetModList";
    public const string LabelGetCollectionForObject = "Penumbra.GetCollectionForObject.V5";
    public const string LabelGetAvailableModSettings = "Penumbra.GetAvailableModSettings.V5";
    public const string LabelGetCurrentModSettingsWithTemp = "Penumbra.GetCurrentModSettingsWithTemp";
    public const string LabelSetTemporaryModSettings = "Penumbra.SetTemporaryModSettings.V5";
    public const string LabelRemoveAllTemporaryModSettings = "Penumbra.RemoveAllTemporaryModSettings.V5";
    public const string LabelRemoveTemporaryModSettings = "Penumbra.RemoveTemporaryModSettings.V5";
    public const string LabelQueryTemporaryModSettings = "Penumbra.QueryTemporaryModSettings.V5";
    public const string LabelRedrawObject = "Penumbra.RedrawObject.V5";
    public const string LabelAddTemporaryMod = "Penumbra.AddTemporaryMod.V5";
    public const string LabelRemoveTemporaryMod = "Penumbra.RemoveTemporaryMod.V5";
    public const string LabelAddTemporaryModAll = "Penumbra.AddTemporaryModAll.V5";
    public const string LabelRemoveTemporaryModAll = "Penumbra.RemoveTemporaryModAll.V5";
    public const string LabelGameObjectRedrawn = "Penumbra.GameObjectRedrawn";
    public const string LabelModAdded = "Penumbra.ModAdded";
    public const string LabelModDeleted = "Penumbra.ModDeleted";
    public const string LabelModMoved = "Penumbra.ModMoved";
    public const string LabelModDirectoryChanged = "Penumbra.ModDirectoryChanged";
    public const string LabelModSettingChanged = "Penumbra.ModSettingChanged.V5";
    public const string LabelResolvePlayerPath = "Penumbra.ResolvePlayerPath";
    public const string LabelReloadMod = "Penumbra.ReloadMod.V5";
    public const string LabelAddMod = "Penumbra.AddMod.V5";
    public const string LabelGetCollections = "Penumbra.GetCollections.V5";
    public const string LabelGetCurrentModSettings = "Penumbra.GetCurrentModSettings.V5";
    public const string LabelTrySetModSettings = "Penumbra.TrySetModSettings.V5";

    public const int RequiredBreaking = 5;
    public const int LocalPlayerIndex = 0;
    public const int RedrawTypeRedraw = 0;   // Penumbra.Api.Enums.RedrawType.Redraw
    public const int ModSettingChangeEdited = 7;   // Penumbra.Api.Enums.ModSettingChange.Edited

    /// <summary>
    /// Owner tag on every Cue-cumber temporary setting ("PICK" in ASCII, negated). Negative, so not a lock: Penumbra only
    /// locks for keys above zero, and the player and other plugins can still edit or remove it. Unique, so
    /// RemoveAllTemporaryModSettings with it removes only Cue-cumber's (Glamourer does the same with its own keys).
    /// </summary>
    public const int TemporaryKey = -1346978635;

    /// <summary>Shown in Penumbra as "temporarily set by Cue-cumber".</summary>
    public const string TemporarySource = "Cue-cumber";

    /// <summary>The name of the temporary mod a seek adds (Penumbra.Api: "Custom name for the temporary mod").</summary>
    public const string SeekModTag = "Cue-cumber seek";

    /// <summary>The seek mod's priority, the same on add and remove (removal matches tag and priority): above any song mod's.</summary>
    public const int SeekModPriority = int.MaxValue;

    /// <summary>The name of the temporary mod an effect try adds in every collection.</summary>
    public const string TryModTag = "Cue-cumber try";

    /// <summary>
    /// The try mod's priority, the same on add and remove: above the DJ mod's (9999) so the tried files win, below the
    /// seek mod's (which only maps .scd).
    /// </summary>
    public const int TryModPriority = int.MaxValue - 1;

    /// <summary>The name of the temporary mod that makes a cued dance win.</summary>
    public const string DanceModTag = "Cue-cumber dance";

    /// <summary>The dance mod's priority, the same on add and remove: above every real mod's, below the seek and try mods'.</summary>
    public const int DanceModPriority = int.MaxValue - 2;

    /// <summary>The start of every title scroller temporary mod's name; a 16-character hex id follows.</summary>
    public const string TitleModTagPrefix = "Cue-cumber title ";

    /// <summary>The title mods' priority, the same on add and remove: the lowest, so a pack that maps the slot wins.</summary>
    public const int TitleModPriority = int.MinValue;

    /// <summary>The enum's number, or -1 for anything that isn't an enum or integer.</summary>
    internal static int ChangeKind(object? change) => change switch
    {
        Enum e => Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture),
        int i => i,
        long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
        _ => -1,
    };

    private readonly ILogSink log;
    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<bool> enabledState;
    private readonly ICallGateSubscriber<bool, object> enabledChange;
    private readonly ICallGateSubscriber<object> initialized;
    private readonly ICallGateSubscriber<object> disposed;
    private readonly ICallGateSubscriber<string> getModDirectory;
    private readonly ICallGateSubscriber<Dictionary<string, string>> getModList;
    private readonly ICallGateSubscriber<int, (bool, bool, (Guid, string))> getCollectionForObject;
    private readonly ICallGateSubscriber<string, string, IReadOnlyDictionary<string, (string[], int)>?> getAvailableModSettings;
    // (collection, modDirectory, modName, ignoreInheritance, ignoreTemporary, key) -> (code, (enabled, priority, options, inherited, temporary)?)
    private readonly ICallGateSubscriber<Guid, string, string, bool, bool, int, (int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)> getCurrentModSettings;
    // (collection, modDirectory, modName, (inherit, enabled, priority, options), source, key) -> code. Types exactly as Penumbra.Api's.
    private readonly ICallGateSubscriber<Guid, string, string, (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>), string, int, int> setTemporaryModSettings;
    private readonly ICallGateSubscriber<Guid, int, int> removeAllTemporaryModSettings;
    // (collection, modDirectory, modName, key) -> code
    private readonly ICallGateSubscriber<Guid, string, string, int, int> removeTemporaryModSettings;
    // (collection, modDirectory, modName, key) -> (code, (forceInherit, enabled, priority, options)?, source)
    private readonly ICallGateSubscriber<Guid, string, string, int, (int, (bool, bool, int, Dictionary<string, List<string>>)?, string)> queryTemporaryModSettings;
    // Collections holding a Cue-cumber temporary setting this session. Framework thread only.
    private readonly HashSet<Guid> written = new();
    // (tag, collection, paths, manipString, priority) -> code; (tag, collection, priority) -> code. Types exactly as Penumbra.Api's.
    private readonly ICallGateSubscriber<string, Guid, Dictionary<string, string>, string, int, int> addTemporaryMod;
    private readonly ICallGateSubscriber<string, Guid, int, int> removeTemporaryMod;
    // (tag, paths, manipulations, priority) -> code, in every collection
    private readonly ICallGateSubscriber<string, Dictionary<string, string>, string, int, int> addTemporaryModAll;
    // (tag, priority) -> code
    private readonly ICallGateSubscriber<string, int, int> removeTemporaryModAll;
    // (game object address, object table index)
    private readonly ICallGateSubscriber<nint, int, object> gameObjectRedrawn;
    private readonly Action<nint, int> onGameObjectRedrawn;
    private int tryEvents;
    // Collections holding Cue-cumber's seek temporary mod this session. Framework thread only.
    private readonly HashSet<Guid> seekWritten = new();
    // Collection -> what Cue-cumber's dance temporary mod maps there, this session. Framework thread only.
    private readonly Dictionary<Guid, IReadOnlyDictionary<string, string>> danceWritten = new();
    // Collection -> the title scroller mod's tag there, this session. Framework thread only.
    private readonly Dictionary<Guid, string> titleWritten = new();
    private readonly ICallGateSubscriber<string, string> resolvePlayerPath;
    // Mod updates only (IPenumbraModAdmin). Types exactly as Penumbra.Api's.
    private readonly ICallGateSubscriber<string, string, int> reloadMod;
    private readonly ICallGateSubscriber<string, int> addMod;
    private readonly ICallGateSubscriber<Dictionary<Guid, string>> getCollections;
    // (collection, modDirectory, modName, ignoreInheritance) -> (code, (enabled, priority, options, inherited)?)
    private readonly ICallGateSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)> getOwnModSettings;
    // (collection, modDirectory, modName, group, options) -> code
    private readonly ICallGateSubscriber<Guid, string, string, string, IReadOnlyList<string>, int> trySetModSettings;
    private readonly ICallGateSubscriber<int, int, object> redrawObject;
    private readonly Action onInitialized;
    private readonly Action onDisposed;
    private readonly Action<bool> onEnabledChange;
    // Penumbra.Api's ModSettingChange enum crosses the gate as its int value.
    private readonly ICallGateSubscriber<string, object> modAdded;
    private readonly ICallGateSubscriber<string, object> modDeleted;
    private readonly ICallGateSubscriber<string, string, object> modMoved;
    private readonly ICallGateSubscriber<string, bool, object> modDirectoryChanged;
    private readonly ICallGateSubscriber<object, Guid, string, bool, object> modSettingChanged;
    private readonly Action<string> onModAdded;
    private readonly Action<string> onModDeleted;
    private readonly Action<string, string> onModMoved;
    private readonly Action<string, bool> onModDirectoryChanged;
    private readonly Action<object, Guid, string, bool> onModSettingChanged;
    private readonly ConcurrentDictionary<string, byte> editedMods = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ModEvent> modEvents = new();
    private int modEventCount;
    internal const int MaxModEvents = 64;
    private int pendingEvents;

    public PenumbraStatus Status { get; private set; } = PenumbraStatus.Missing;

    public PenumbraIpc(IDalamudPluginInterface pi, ILogSink log)
    {
        this.log = log;
        apiVersion = pi.GetIpcSubscriber<(int, int)>(LabelApiVersion);
        enabledState = pi.GetIpcSubscriber<bool>(LabelGetEnabledState);
        enabledChange = pi.GetIpcSubscriber<bool, object>(LabelEnabledChange);
        initialized = pi.GetIpcSubscriber<object>(LabelInitialized);
        disposed = pi.GetIpcSubscriber<object>(LabelDisposed);
        getModDirectory = pi.GetIpcSubscriber<string>(LabelGetModDirectory);
        getModList = pi.GetIpcSubscriber<Dictionary<string, string>>(LabelGetModList);
        getCollectionForObject = pi.GetIpcSubscriber<int, (bool, bool, (Guid, string))>(LabelGetCollectionForObject);
        getAvailableModSettings = pi.GetIpcSubscriber<string, string, IReadOnlyDictionary<string, (string[], int)>?>(LabelGetAvailableModSettings);
        getCurrentModSettings = pi.GetIpcSubscriber<Guid, string, string, bool, bool, int, (int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)>(LabelGetCurrentModSettingsWithTemp);
        setTemporaryModSettings = pi.GetIpcSubscriber<Guid, string, string, (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>), string, int, int>(LabelSetTemporaryModSettings);
        removeAllTemporaryModSettings = pi.GetIpcSubscriber<Guid, int, int>(LabelRemoveAllTemporaryModSettings);
        removeTemporaryModSettings = pi.GetIpcSubscriber<Guid, string, string, int, int>(LabelRemoveTemporaryModSettings);
        queryTemporaryModSettings = pi.GetIpcSubscriber<Guid, string, string, int, (int, (bool, bool, int, Dictionary<string, List<string>>)?, string)>(LabelQueryTemporaryModSettings);
        redrawObject = pi.GetIpcSubscriber<int, int, object>(LabelRedrawObject);
        addTemporaryMod = pi.GetIpcSubscriber<string, Guid, Dictionary<string, string>, string, int, int>(LabelAddTemporaryMod);
        removeTemporaryMod = pi.GetIpcSubscriber<string, Guid, int, int>(LabelRemoveTemporaryMod);
        resolvePlayerPath = pi.GetIpcSubscriber<string, string>(LabelResolvePlayerPath);
        addTemporaryModAll = pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>(LabelAddTemporaryModAll);
        removeTemporaryModAll = pi.GetIpcSubscriber<string, int, int>(LabelRemoveTemporaryModAll);
        gameObjectRedrawn = pi.GetIpcSubscriber<nint, int, object>(LabelGameObjectRedrawn);
        reloadMod = pi.GetIpcSubscriber<string, string, int>(LabelReloadMod);
        addMod = pi.GetIpcSubscriber<string, int>(LabelAddMod);
        getCollections = pi.GetIpcSubscriber<Dictionary<Guid, string>>(LabelGetCollections);
        getOwnModSettings = pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>(LabelGetCurrentModSettings);
        trySetModSettings = pi.GetIpcSubscriber<Guid, string, string, string, IReadOnlyList<string>, int>(LabelTrySetModSettings);
        modAdded = pi.GetIpcSubscriber<string, object>(LabelModAdded);
        modDeleted = pi.GetIpcSubscriber<string, object>(LabelModDeleted);
        modMoved = pi.GetIpcSubscriber<string, string, object>(LabelModMoved);
        modDirectoryChanged = pi.GetIpcSubscriber<string, bool, object>(LabelModDirectoryChanged);
        modSettingChanged = pi.GetIpcSubscriber<object, Guid, string, bool, object>(LabelModSettingChanged);

        onInitialized = () => { Flag(PenumbraEvents.Initialized); FlagTry(TryPenumbraEvents.Reloaded); };
        onDisposed = () => { Flag(PenumbraEvents.Disposed); FlagTry(TryPenumbraEvents.Reloaded); };
        onGameObjectRedrawn = (_, index) => { if (index == LocalPlayerIndex) FlagTry(TryPenumbraEvents.PlayerRedrawn); };
        gameObjectRedrawn.Subscribe(onGameObjectRedrawn);
        onEnabledChange = _ => Flag(PenumbraEvents.EnabledChanged);
        initialized.Subscribe(onInitialized);
        disposed.Subscribe(onDisposed);
        enabledChange.Subscribe(onEnabledChange);

        onModAdded = dir => Enqueue(new ModEvent(ModEventKind.Added, dir ?? "", null));
        onModDeleted = dir => Enqueue(new ModEvent(ModEventKind.Deleted, dir ?? "", null));
        onModMoved = (from, to) => Enqueue(new ModEvent(ModEventKind.Moved, from ?? "", to));
        onModDirectoryChanged = (_, _) => Flag(PenumbraEvents.ModsChanged);
        // The change kind is Penumbra's enum; taken as object so Dalamud's call gate needn't convert it.
        onModSettingChanged = (change, _, mod, _) =>
        {
            if (ChangeKind(change) == ModSettingChangeEdited && !string.IsNullOrEmpty(mod)) editedMods.TryAdd(mod, 0);
        };
        modAdded.Subscribe(onModAdded);
        modDeleted.Subscribe(onModDeleted);
        modMoved.Subscribe(onModMoved);
        modDirectoryChanged.Subscribe(onModDirectoryChanged);
        modSettingChanged.Subscribe(onModSettingChanged);
    }

    /// <summary>Bounded: past the cap an event is dropped and a full re-read flagged instead.</summary>
    private void Enqueue(ModEvent e)
    {
        if (Interlocked.Increment(ref modEventCount) > MaxModEvents)
        {
            Interlocked.Decrement(ref modEventCount);
            Flag(PenumbraEvents.ModsChanged);
            return;
        }
        modEvents.Enqueue(e);
    }

    public IReadOnlyList<ModEvent> TakeModEvents()
    {
        if (modEvents.IsEmpty) return Array.Empty<ModEvent>();
        var list = new List<ModEvent>();
        while (modEvents.TryDequeue(out var e))
        {
            Interlocked.Decrement(ref modEventCount);
            list.Add(e);
        }
        return list;
    }

    public IReadOnlyCollection<string> TakeEditedMods()
    {
        if (editedMods.IsEmpty) return Array.Empty<string>();
        var list = new List<string>();
        foreach (var key in editedMods.Keys)
            if (editedMods.TryRemove(key, out _)) list.Add(key);
        return list;
    }

    private void Flag(PenumbraEvents e)
    {
        int current, next;
        do
        {
            current = pendingEvents;
            next = current | (int)e;
        }
        while (Interlocked.CompareExchange(ref pendingEvents, next, current) != current);
    }

    public PenumbraEvents TakeEvents()
    {
        var e = (PenumbraEvents)Interlocked.Exchange(ref pendingEvents, 0);
        if ((e & (PenumbraEvents.Initialized | PenumbraEvents.Disposed)) != 0) danceWritten.Clear();   // a restart drops temporary mods
        return e;
    }

    public static bool IsCompatible((int Breaking, int Features) version) => version.Breaking == RequiredBreaking;

    /// <summary>Missing (any call throws) -> Incompatible -> ModsDisabled -> Available. Later calls only when earlier ones passed.</summary>
    public static PenumbraStatus Classify(Func<(int, int)> version, Func<bool> enabled)
    {
        try
        {
            if (!IsCompatible(version())) return PenumbraStatus.Incompatible;
            return enabled() ? PenumbraStatus.Available : PenumbraStatus.ModsDisabled;
        }
        catch (Exception)
        {
            return PenumbraStatus.Missing;
        }
    }

    public void Refresh()
    {
        var before = Status;
        Status = Classify(() => apiVersion.InvokeFunc(), () => enabledState.InvokeFunc());
        if (Status != before) log.Info($"[Pickles] Penumbra status: {Status}.");
    }

    public CollectionLookup PlayerCollection()
    {
        try
        {
            var (valid, _, (id, _)) = getCollectionForObject.InvokeFunc(LocalPlayerIndex);
            return valid ? CollectionLookup.Found(id) : CollectionLookup.NoCharacter;
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] GetCollectionForObject failed: " + LogText.Describe(e));
            return CollectionLookup.Failed;
        }
    }

    public SettingsRead CurrentSettings(Guid collection, string modDirectory, string modName)
    {
        try
        {
            var (code, settings) = getCurrentModSettings.InvokeFunc(collection, modDirectory, modName, false, false, TemporaryKey);
            if (code is not (0 or 1)) return new SettingsRead(new IpcResult(code), null);
            LeaveOtherCollections(collection);   // e.g. a Select that fails after reading in the new collection: nothing is written there
            if (settings is not { } s) return SettingsRead.Of(null);
            var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var (group, options) in s.Item3) selected[group] = options;
            return SettingsRead.Of(new ModState(s.Item1, selected, s.Item5, s.Item2));
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] GetCurrentModSettings failed: " + LogText.Describe(e));
            return SettingsRead.Failed;
        }
    }

    public IpcResult SetModEnabled(Guid collection, string modDirectory, string modName) =>
        WriteTemporary(collection, modDirectory, modName, s => s.WithEnabled());

    public IpcResult SetOption(Guid collection, string modDirectory, string modName, string group, string option) =>
        WriteTemporary(collection, modDirectory, modName, s => s.WithOption(group, option));

    public IpcResult SetOptions(Guid collection, string modDirectory, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>?> groups, bool? enabled) =>
        WriteTemporary(collection, modDirectory, modName, s =>
        {
            var next = s.WithOptions(groups);
            return enabled is { } e ? next.WithEnabled(e) : next;
        });

    public (TempRemoval Outcome, IpcResult Result) RemoveOwnTemporary(Guid collection, string modDirectory, string modName)
    {
        var outcome = TempRemoval.Failed;
        var result = Call("RemoveTemporaryModSettings", collection, () =>
        {
            var (code, settings, source) = queryTemporaryModSettings.InvokeFunc(collection, modDirectory, modName, TemporaryKey);
            if (code is not (0 or 1)) return code;
            if (settings == null) { outcome = TempRemoval.NoneThere; return code; }
            if (!string.Equals(source, TemporarySource, StringComparison.Ordinal)) { outcome = TempRemoval.NotOurs; return code; }
            int removed = removeTemporaryModSettings.InvokeFunc(collection, modDirectory, modName, TemporaryKey);
            if (removed is 0 or 1) outcome = TempRemoval.Removed;
            return removed;
        });
        if (!result.Ok)
        {
            outcome = TempRemoval.Failed;
            if (result.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryModSettings failed: code {result.Code}.");
        }
        return (outcome, result);
    }

    public (TempWrite Outcome, IpcResult Result) SetOptionsIfOurs(Guid collection, string modDirectory, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>?> groups, bool? enabled)
    {
        var outcome = TempWrite.Written;
        var query = Call("QueryTemporaryModSettings", collection, () =>
        {
            var (code, settings, source) = queryTemporaryModSettings.InvokeFunc(collection, modDirectory, modName, TemporaryKey);
            if (code is not (0 or 1)) return code;
            if (settings == null) outcome = TempWrite.NoneThere;
            else if (!string.Equals(source, TemporarySource, StringComparison.Ordinal)) outcome = TempWrite.NotOurs;
            return code;
        });
        if (!query.Ok)
        {
            if (query.Code != IpcResult.CallFailed) log.Info($"[Pickles] QueryTemporaryModSettings failed: code {query.Code}.");
            return (TempWrite.QueryFailed, query);
        }
        if (outcome != TempWrite.Written) return (outcome, query);
        var result = SetOptions(collection, modDirectory, modName, groups, enabled);
        return (result.Ok ? TempWrite.Written : TempWrite.WriteFailed, result);
    }

    // Re-reads the full settings in effect (temporary included) and writes them back with one change as Cue-cumber's
    // temporary setting: a temporary setting replaces the whole mod, and the saved collection is never touched.
    private IpcResult WriteTemporary(Guid collection, string modDirectory, string modName, Func<TemporarySettings, TemporarySettings> change)
    {
        var result = Call("SetTemporaryModSettings", collection, () =>
        {
            var (code, current) = getCurrentModSettings.InvokeFunc(collection, modDirectory, modName, false, false, TemporaryKey);
            if (code is not (0 or 1)) return code;
            var before = TemporarySettings.From(current);
            var settings = change(before);
            return settings.Options.Count > TemporarySettings.ManyGroups
                ? WriteMany(collection, modDirectory, modName, before, settings)
                : Send(collection, modDirectory, modName, settings);
        });
        if (result.Ok) Track(collection);
        return result;
    }

    private int Send(Guid collection, string modDirectory, string modName, TemporarySettings settings) =>
        setTemporaryModSettings.InvokeFunc(collection, modDirectory, modName, settings.ToWire(), TemporarySource, TemporaryKey);

    // Penumbra searches all of a mod's groups for each one a write names: naming all 16,946 of Pickles' V6.54 froze the game
    // for two seconds. So name only the changes, read back what Penumbra filled in, and name the groups it got wrong too.
    // Its own loaded defaults decide, never the mod's files, which can differ until it reloads the mod. All in one frame.
    private int WriteMany(Guid collection, string modDirectory, string modName, TemporarySettings before, TemporarySettings wanted)
    {
        var changed = wanted.DifferentFrom(before);
        int code = Send(collection, modDirectory, modName, changed);
        if (code is not (0 or 1)) return code;   // refused: nothing was written
        Track(collection);   // written, whatever happens below: unload must remove it
        try
        {
            var (read, now) = getCurrentModSettings.InvokeFunc(collection, modDirectory, modName, false, false, TemporaryKey);
            if (read is 0 or 1 && now != null)
            {
                var wrong = wanted.DifferentFrom(TemporarySettings.From(now));
                if (wrong.Options.Count == 0) return code;
                code = Send(collection, modDirectory, modName, wanted.Only(changed, wrong));
                if (code is 0 or 1) return code;
            }
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Checking a mod's settings failed: " + LogText.Describe(e));
        }
        // The slow way, all named. If even that fails, the saved settings are better than the player's choices left reset.
        bool written = false;
        try
        {
            code = Send(collection, modDirectory, modName, wanted);
            written = code is 0 or 1;
            return code;
        }
        finally
        {
            if (!written) removeTemporaryModSettings.InvokeFunc(collection, modDirectory, modName, TemporaryKey);
        }
    }

    public IpcResult RestoreSavedSettings(Guid collection)
    {
        var result = Call("RemoveAllTemporaryModSettings", collection, () => removeAllTemporaryModSettings.InvokeFunc(collection, TemporaryKey));
        if (result.Ok)
        {
            LeaveOtherCollections(collection);
            written.Remove(collection);
        }
        return result;   // refused or thrown: still tracked, so unload tries again
    }

    public IpcResult RestoreSavedSettingsEverywhere()
    {
        if (written.Count == 0) return new IpcResult(1);
        var worst = IpcResult.Success;
        foreach (var c in written.ToList())
        {
            var r = Call("RemoveAllTemporaryModSettings", c, () => removeAllTemporaryModSettings.InvokeFunc(c, TemporaryKey));
            if (r.Ok || r.Code == IpcResult.CollectionMissing) written.Remove(c);
            else
            {
                if (r.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveAllTemporaryModSettings failed: code {r.Code}.");
                if (worst.Ok) worst = r;
            }
        }
        return worst;   // a refused removal stays tracked: the next Stop, or unload, tries again
    }

    private void Track(Guid collection)
    {
        LeaveOtherCollections(collection);
        written.Add(collection);
    }

    public SeekRedirect SetSeekRedirect(Guid collection, IReadOnlyDictionary<string, string> files)
    {
        var removed = Call("RemoveTemporaryMod", collection, () => removeTemporaryMod.InvokeFunc(SeekModTag, collection, SeekModPriority));
        if (!removed.Ok)
        {
            if (removed.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryMod failed: code {removed.Code}.");
            return new SeekRedirect(SeekRedirectOutcome.RemoveFailed, removed);
        }
        var paths = new Dictionary<string, string>(files, StringComparer.Ordinal);
        var added = Call("AddTemporaryMod", collection, () => addTemporaryMod.InvokeFunc(SeekModTag, collection, paths, "", SeekModPriority));
        if (added.Ok)
        {
            LeaveOtherCollections(collection);
            seekWritten.Add(collection);
            return new SeekRedirect(SeekRedirectOutcome.Set, added);
        }
        if (added.Code != IpcResult.CallFailed) log.Info($"[Pickles] AddTemporaryMod failed: code {added.Code}.");
        seekWritten.Remove(collection);   // whatever was there is gone
        return new SeekRedirect(removed.Code == 0 ? SeekRedirectOutcome.AddFailedAfterRemove : SeekRedirectOutcome.AddFailed, added);
    }

    public IpcResult RemoveSeekRedirects()
    {
        if (seekWritten.Count == 0) return new IpcResult(1);
        IpcResult worst = IpcResult.Success;
        foreach (var c in seekWritten.ToList())
        {
            var r = Call("RemoveTemporaryMod", c, () => removeTemporaryMod.InvokeFunc(SeekModTag, c, SeekModPriority));
            if (r.Ok) seekWritten.Remove(c);
            else
            {
                if (r.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryMod failed: code {r.Code}.");
                if (worst.Ok) worst = r;
            }
        }
        return worst;   // a refused removal stays tracked: the next cleanup, or unload, tries again
    }

    public bool HasDanceRedirect => danceWritten.Count > 0;

    public SeekRedirect SetDanceRedirect(Guid collection, IReadOnlyDictionary<string, string> files)
    {
        bool had = danceWritten.TryGetValue(collection, out var now);
        if (had && now!.Count == files.Count && files.All(f => now.TryGetValue(f.Key, out string? p) && p == f.Value))
        {
            LeaveOtherCollections(collection);
            return new SeekRedirect(SeekRedirectOutcome.Unchanged, IpcResult.Success);
        }
        var removed = Call("RemoveTemporaryMod", collection, () => removeTemporaryMod.InvokeFunc(DanceModTag, collection, DanceModPriority));
        if (!removed.Ok)
        {
            if (removed.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryMod failed: code {removed.Code}.");
            return new SeekRedirect(SeekRedirectOutcome.RemoveFailed, removed);
        }
        danceWritten.Remove(collection);
        var paths = new Dictionary<string, string>(files, StringComparer.Ordinal);
        var added = Call("AddTemporaryMod", collection, () => addTemporaryMod.InvokeFunc(DanceModTag, collection, paths, "", DanceModPriority));
        if (added.Ok)
        {
            LeaveOtherCollections(collection);
            danceWritten[collection] = paths;
            return new SeekRedirect(SeekRedirectOutcome.Set, added);
        }
        if (added.Code != IpcResult.CallFailed) log.Info($"[Pickles] AddTemporaryMod failed: code {added.Code}.");
        return new SeekRedirect(had || removed.Code == 0 ? SeekRedirectOutcome.AddFailedAfterRemove : SeekRedirectOutcome.AddFailed, added);
    }

    public IpcResult RemoveDanceRedirects()
    {
        if (danceWritten.Count == 0) return new IpcResult(1);
        IpcResult worst = IpcResult.Success;
        foreach (var c in danceWritten.Keys.ToList())
        {
            var r = Call("RemoveTemporaryMod", c, () => removeTemporaryMod.InvokeFunc(DanceModTag, c, DanceModPriority));
            if (r.Ok) danceWritten.Remove(c);
            else
            {
                if (r.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryMod failed: code {r.Code}.");
                if (worst.Ok) worst = r;
            }
        }
        return worst;   // a refused removal stays tracked: the next switch, Stop or unload tries again
    }

    public TitleVfxSet SetTitleVfx(Guid collection, string tag, IReadOnlyDictionary<string, string> files)
    {
        var removed = IpcResult.Success;
        if (titleWritten.TryGetValue(collection, out string? old))
        {
            removed = Call("RemoveTemporaryMod", collection, () => removeTemporaryMod.InvokeFunc(old, collection, TitleModPriority));
            if (!removed.Ok)
            {
                if (removed.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryMod failed: code {removed.Code}.");
                return new TitleVfxSet(SeekRedirectOutcome.RemoveFailed, removed);
            }
            titleWritten.Remove(collection);
        }
        var paths = new Dictionary<string, string>(files, StringComparer.Ordinal);
        var added = Call("AddTemporaryMod", collection, () => addTemporaryMod.InvokeFunc(tag, collection, paths, "", TitleModPriority));
        if (added.Ok)
        {
            LeaveOtherCollections(collection);
            titleWritten[collection] = tag;
            return new TitleVfxSet(SeekRedirectOutcome.Set, added);
        }
        if (added.Code != IpcResult.CallFailed) log.Info($"[Pickles] AddTemporaryMod failed: code {added.Code}.");
        return new TitleVfxSet(old != null ? SeekRedirectOutcome.AddFailedAfterRemove : SeekRedirectOutcome.AddFailed, added);
    }

    public IpcResult RemoveTitleVfx()
    {
        if (titleWritten.Count == 0) return new IpcResult(1);
        IpcResult worst = IpcResult.Success;
        foreach (var (c, tag) in titleWritten.ToList())
        {
            var r = Call("RemoveTemporaryMod", c, () => removeTemporaryMod.InvokeFunc(tag, c, TitleModPriority));
            if (r.Ok) titleWritten.Remove(c);
            else
            {
                if (r.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryMod failed: code {r.Code}.");
                if (worst.Ok) worst = r;
            }
        }
        return worst;   // a refused removal stays tracked: the next removal, or unload, tries again
    }

    public bool RemoveTitleVfxTag(Guid collection, string tag)
    {
        var r = Call("RemoveTemporaryMod", collection, () => removeTemporaryMod.InvokeFunc(tag, collection, TitleModPriority));
        if (!r.Ok && r.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryMod failed: code {r.Code}.");
        return r.Ok;
    }

    public IpcResult SetEffectTry(IReadOnlyDictionary<string, string> files)
    {
        var removed = RemoveEffectTryAll();
        if (!removed.Ok) return removed;
        var paths = new Dictionary<string, string>(files, StringComparer.Ordinal);
        var added = Call("AddTemporaryModAll", Guid.Empty, () => addTemporaryModAll.InvokeFunc(TryModTag, paths, "", TryModPriority));
        if (!added.Ok && added.Code != IpcResult.CallFailed) log.Info($"[Pickles] AddTemporaryModAll failed: code {added.Code}.");
        return added;
    }

    public IpcResult RemoveEffectTryAll()
    {
        var r = Call("RemoveTemporaryModAll", Guid.Empty, () => removeTemporaryModAll.InvokeFunc(TryModTag, TryModPriority));
        if (!r.Ok && r.Code != IpcResult.CallFailed) log.Info($"[Pickles] RemoveTemporaryModAll failed: code {r.Code}.");
        return r;
    }

    public TryPenumbraEvents TakeTryEvents() => (TryPenumbraEvents)Interlocked.Exchange(ref tryEvents, 0);

    private void FlagTry(TryPenumbraEvents e)
    {
        int seen, next;
        do { seen = Volatile.Read(ref tryEvents); next = seen | (int)e; }
        while (Interlocked.CompareExchange(ref tryEvents, next, seen) != seen);
    }

    public string? ResolvePlayerPath(string gamePath)
    {
        try { return resolvePlayerPath.InvokeFunc(gamePath); }
        catch (Exception e) { log.Debug("[Pickles] ResolvePlayerPath failed: " + LogText.Describe(e)); return null; }
    }

    private int RemoveTitleMod(Guid collection, string tag)
    {
        try { return removeTemporaryMod.InvokeFunc(tag, collection, TitleModPriority); }
        catch (Exception e)
        {
            log.Info("[Pickles] RemoveTemporaryMod failed: " + Redact(LogText.Describe(e), collection));
            return IpcResult.CallFailed;
        }
    }

    private int RemoveSeekMod(Guid collection) => RemoveTagged(SeekModTag, collection, SeekModPriority);

    private int RemoveTagged(string tag, Guid collection, int priority)
    {
        try { return removeTemporaryMod.InvokeFunc(tag, collection, priority); }
        catch (Exception e)
        {
            log.Info("[Pickles] RemoveTemporaryMod failed: " + Redact(LogText.Describe(e), collection));   // as Call() logs other throws
            return IpcResult.CallFailed;
        }
    }

    // Penumbra answered for this collection, so it is the character's now: Cue-cumber's settings and seek mod in any
    // other one are from a previous collection and are removed.
    private void LeaveOtherCollections(Guid collection)
    {
        bool OnlyHere(HashSet<Guid> set) => set.Count == 0 || (set.Count == 1 && set.Contains(collection));
        bool titleOnlyHere = titleWritten.Count == 0 || (titleWritten.Count == 1 && titleWritten.ContainsKey(collection));
        bool danceOnlyHere = danceWritten.Count == 0 || (danceWritten.Count == 1 && danceWritten.ContainsKey(collection));
        if (OnlyHere(written) && OnlyHere(seekWritten) && titleOnlyHere && danceOnlyHere) return;
        foreach (var old in written.Where(c => c != collection).ToList())
        {
            int code = RemoveAll(old);
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's temporary settings in the character's previous collection. Trigger: collection changed. Result: {(code is 0 or 1 ? "OK" : $"failed (code {code})")}.");
            written.Remove(old);   // not retried
        }
        foreach (var old in seekWritten.Where(c => c != collection).ToList())
        {
            int code = RemoveSeekMod(old);
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's seek temporary mod in the character's previous collection. Trigger: collection changed. Result: {(code is 0 or 1 ? "OK" : $"failed (code {code})")}.");
            seekWritten.Remove(old);   // not retried
        }
        foreach (var old in danceWritten.Keys.Where(c => c != collection).ToList())
        {
            int code = RemoveTagged(DanceModTag, old, DanceModPriority);
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's dance temporary mod in the character's previous collection. Trigger: collection changed. Result: {(code is 0 or 1 ? "OK" : $"failed (code {code})")}.");
            danceWritten.Remove(old);   // not retried
        }
        foreach (var (old, tag) in titleWritten.Where(kv => kv.Key != collection).ToList())
        {
            int code = RemoveTitleMod(old, tag);
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's title temporary mod in the character's previous collection. Trigger: collection changed. Result: {(code is 0 or 1 ? "OK" : $"failed (code {code})")}.");
            titleWritten.Remove(old);   // not retried
        }
    }

    /// <summary>
    /// Removes Cue-cumber's own temporary settings, and its seek, dance and title temporary mods, from every collection it wrote to this
    /// session; the player's and other plugins' stay. No redraw: what's on stays on until the next one. Never throws.
    /// </summary>
    public void RemoveTemporarySettings()
    {
        if (written.Count > 0)
        {
            int ok = 0, total = written.Count;
            foreach (var c in written)
                if (RemoveAll(c) is 0 or 1) ok++;
            written.Clear();
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's temporary settings in {total} collection(s). Trigger: unload. Result: {ok} of {total} OK.");
        }
        if (seekWritten.Count > 0)
        {
            int ok = 0, total = seekWritten.Count;
            foreach (var c in seekWritten)
                if (RemoveSeekMod(c) is 0 or 1) ok++;
            seekWritten.Clear();
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's seek temporary mod in {total} collection(s). Trigger: unload. Result: {ok} of {total} OK.");
        }
        if (danceWritten.Count > 0)
        {
            int ok = 0, total = danceWritten.Count;
            foreach (var c in danceWritten.Keys)
                if (RemoveTagged(DanceModTag, c, DanceModPriority) is 0 or 1) ok++;
            danceWritten.Clear();
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's dance temporary mod in {total} collection(s). Trigger: unload. Result: {ok} of {total} OK.");
        }
        // always, whatever this session added: a try's mod outlives nothing (despawned by the effects' Dispose first)
        var tryRemoved = RemoveEffectTryAll();
        log.Info($"[Pickles] Penumbra change: remove any Cue-cumber try temporary mod (unload). Result: {(tryRemoved.Ok ? "OK" : "code " + tryRemoved.Code)}.");
        if (titleWritten.Count > 0)
        {
            int ok = 0, total = titleWritten.Count;
            foreach (var (c, tag) in titleWritten)
                if (RemoveTitleMod(c, tag) is 0 or 1) ok++;
            titleWritten.Clear();
            log.Info($"[Pickles] Penumbra change: remove Cue-cumber's title temporary mod in {total} collection(s). Trigger: unload. Result: {ok} of {total} OK.");
        }
    }

    private int RemoveAll(Guid collection)
    {
        try { return removeAllTemporaryModSettings.InvokeFunc(collection, TemporaryKey); }
        catch (Exception e)
        {
            log.Debug("[Pickles] RemoveAllTemporaryModSettings failed: " + Redact(LogText.Describe(e), collection));
            return IpcResult.CallFailed;
        }
    }

    private static string Redact(string text, Guid collection) => text
        .Replace(collection.ToString("D"), "<collection>", StringComparison.OrdinalIgnoreCase)
        .Replace(collection.ToString("N"), "<collection>", StringComparison.OrdinalIgnoreCase);

    public bool Redraw()
    {
        try
        {
            redrawObject.InvokeAction(LocalPlayerIndex, RedrawTypeRedraw);
            return true;
        }
        catch (Exception e)
        {
            log.Info("[Pickles] RedrawObject failed: " + LogText.Describe(e));   // Info: it explains a Penumbra change line in saved logs
            return false;
        }
    }

    public string? ModDirectory()
    {
        try { return getModDirectory.InvokeFunc(); }
        catch (Exception e) { log.Debug("[Pickles] GetModDirectory failed: " + LogText.Describe(e)); return null; }
    }

    public IReadOnlyDictionary<string, string>? ModList()
    {
        try { return getModList.InvokeFunc(); }
        catch (Exception e) { log.Debug("[Pickles] GetModList failed: " + LogText.Describe(e)); return null; }
    }

    public IReadOnlyDictionary<string, (string[] Options, int Type)>? AvailableSettings(string modDirectory, string modName)
    {
        try
        {
            var raw = getAvailableModSettings.InvokeFunc(modDirectory, modName);
            if (raw == null) return null;
            var copy = new Dictionary<string, (string[] Options, int Type)>(StringComparer.Ordinal);
            foreach (var (group, value) in raw) copy[group] = value;
            return copy;
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] GetAvailableModSettings failed: " + LogText.Describe(e));
            return null;
        }
    }

    // Write calls: Info, so the cause of a refused change reaches saved logs; never the collection ID (EDGE-playback-plugin-42).
    IReadOnlyDictionary<Guid, string>? IPenumbraModAdmin.Collections()
    {
        try { return getCollections.InvokeFunc(); }
        catch (Exception e) { log.Debug("[Pickles] GetCollections failed: " + LogText.Describe(e)); return null; }
    }

    Dictionary<string, List<string>>? IPenumbraModAdmin.OwnSettings(Guid collection, string modDirectory, string modName, out bool ok)
    {
        Dictionary<string, List<string>>? found = null;
        var r = Call("GetCurrentModSettings", collection, () =>
        {
            var (code, settings) = getOwnModSettings.InvokeFunc(collection, modDirectory, modName, true);
            if (code is 0 or 1 && settings is { } s && !s.Item4) found = s.Item3;
            return code;
        });
        ok = r.Ok;
        return found;
    }

    bool IPenumbraModAdmin.SaveChoice(Guid collection, string modDirectory, string modName, string group, IReadOnlyList<string> options) =>
        Call("TrySetModSettings", collection, () => trySetModSettings.InvokeFunc(collection, modDirectory, modName, group, options)).Ok;

    bool IPenumbraModAdmin.Reload(string modDirectory, string modName) =>
        Call("ReloadMod", Guid.Empty, () => reloadMod.InvokeFunc(modDirectory, modName)).Ok;

    bool IPenumbraModAdmin.AddMod(string modDirectory) =>
        Call("AddMod", Guid.Empty, () => addMod.InvokeFunc(modDirectory)).Ok;

    TempHolder IPenumbraModAdmin.TemporaryHolder(Guid collection, string modDirectory, string modName)
    {
        var holder = TempHolder.None;
        Call("QueryTemporaryModSettings", collection, () =>
        {
            var (code, settings, source) = queryTemporaryModSettings.InvokeFunc(collection, modDirectory, modName, TemporaryKey);
            if (code == 19) holder = new TempHolder(true, false, source);   // TemporarySettingDisallowed: another source's lock
            else if (code is 0 or 1 && settings != null)
                holder = new TempHolder(true, string.Equals(source, TemporarySource, StringComparison.Ordinal), source);
            return code is 19 ? 0 : code;
        });
        return holder;
    }

    bool IPenumbraModAdmin.RemoveOwnTemporary(Guid collection, string modDirectory, string modName) =>
        RemoveOwnTemporary(collection, modDirectory, modName).Outcome is TempRemoval.Removed or TempRemoval.NoneThere;

    private IpcResult Call(string name, Guid collection, Func<int> call)
    {
        try { return new IpcResult(call()); }
        catch (Exception e)
        {
            log.Info($"[Pickles] {name} failed: " + Redact(LogText.Describe(e), collection));
            return IpcResult.Failed;
        }
    }

    public void Dispose()
    {
        try { initialized.Unsubscribe(onInitialized); } catch (Exception) { }
        try { disposed.Unsubscribe(onDisposed); } catch (Exception) { }
        try { enabledChange.Unsubscribe(onEnabledChange); } catch (Exception) { }
        try { modAdded.Unsubscribe(onModAdded); } catch (Exception) { }
        try { modDeleted.Unsubscribe(onModDeleted); } catch (Exception) { }
        try { modMoved.Unsubscribe(onModMoved); } catch (Exception) { }
        try { modDirectoryChanged.Unsubscribe(onModDirectoryChanged); } catch (Exception) { }
        try { modSettingChanged.Unsubscribe(onModSettingChanged); } catch (Exception) { }
        try { gameObjectRedrawn.Unsubscribe(onGameObjectRedrawn); } catch (Exception) { }
    }
}
