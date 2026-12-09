using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Penumbra;

/// <summary>
/// Penumbra IPC by label. Labels and signatures are copied from Penumbra.Api's IpcSubscribers (MIT); no Penumbra.Api
/// package ships. Creating the subscribers never calls Penumbra, so the constructor is safe when Penumbra is absent.
/// Every call catches its own failure. Framework thread only, except the event handlers, which only set flags.
/// </summary>
internal sealed class PenumbraIpc : IPenumbraService, IDisposable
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
    public const string LabelGetCurrentModSettings = "Penumbra.GetCurrentModSettings.V5";
    public const string LabelTrySetMod = "Penumbra.TrySetMod.V5";
    public const string LabelTrySetModSetting = "Penumbra.TrySetModSetting.V5";
    public const string LabelRedrawObject = "Penumbra.RedrawObject.V5";
    public const string LabelModAdded = "Penumbra.ModAdded";
    public const string LabelModDeleted = "Penumbra.ModDeleted";
    public const string LabelModMoved = "Penumbra.ModMoved";
    public const string LabelModDirectoryChanged = "Penumbra.ModDirectoryChanged";
    public const string LabelModSettingChanged = "Penumbra.ModSettingChanged.V5";

    public const int RequiredBreaking = 5;
    public const int LocalPlayerIndex = 0;
    public const int RedrawTypeRedraw = 0;   // Penumbra.Api.Enums.RedrawType.Redraw
    public const int ModSettingChangeEdited = 7;   // Penumbra.Api.Enums.ModSettingChange.Edited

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
    private readonly ICallGateSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)> getCurrentModSettings;
    // Wire order (collection, modDirectory, modName, enabled); Penumbra.Api's wrapper reorders its own parameters.
    private readonly ICallGateSubscriber<Guid, string, string, bool, int> trySetMod;
    private readonly ICallGateSubscriber<Guid, string, string, string, string, int> trySetModSetting;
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
        getCurrentModSettings = pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>(LabelGetCurrentModSettings);
        trySetMod = pi.GetIpcSubscriber<Guid, string, string, bool, int>(LabelTrySetMod);
        trySetModSetting = pi.GetIpcSubscriber<Guid, string, string, string, string, int>(LabelTrySetModSetting);
        redrawObject = pi.GetIpcSubscriber<int, int, object>(LabelRedrawObject);
        modAdded = pi.GetIpcSubscriber<string, object>(LabelModAdded);
        modDeleted = pi.GetIpcSubscriber<string, object>(LabelModDeleted);
        modMoved = pi.GetIpcSubscriber<string, string, object>(LabelModMoved);
        modDirectoryChanged = pi.GetIpcSubscriber<string, bool, object>(LabelModDirectoryChanged);
        modSettingChanged = pi.GetIpcSubscriber<object, Guid, string, bool, object>(LabelModSettingChanged);

        onInitialized = () => Flag(PenumbraEvents.Initialized);
        onDisposed = () => Flag(PenumbraEvents.Disposed);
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

    public PenumbraEvents TakeEvents() => (PenumbraEvents)Interlocked.Exchange(ref pendingEvents, 0);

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
            var (code, settings) = getCurrentModSettings.InvokeFunc(collection, modDirectory, modName, false);
            if (code is not (0 or 1)) return new SettingsRead(new IpcResult(code), null);
            if (settings is not { } s) return SettingsRead.Of(null);
            var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var (group, options) in s.Item3) selected[group] = options;
            return SettingsRead.Of(new ModState(s.Item1, selected));
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] GetCurrentModSettings failed: " + LogText.Describe(e));
            return SettingsRead.Failed;
        }
    }

    public IpcResult SetModEnabled(Guid collection, string modDirectory, string modName) =>
        Call("TrySetMod", collection, () => trySetMod.InvokeFunc(collection, modDirectory, modName, true));

    public IpcResult SetOption(Guid collection, string modDirectory, string modName, string group, string option) =>
        Call("TrySetModSetting", collection, () => trySetModSetting.InvokeFunc(collection, modDirectory, modName, group, option));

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
    private IpcResult Call(string name, Guid collection, Func<int> call)
    {
        try { return new IpcResult(call()); }
        catch (Exception e)
        {
            string text = LogText.Describe(e)
                .Replace(collection.ToString("D"), "<collection>", StringComparison.OrdinalIgnoreCase)
                .Replace(collection.ToString("N"), "<collection>", StringComparison.OrdinalIgnoreCase);
            log.Info($"[Pickles] {name} failed: " + text);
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
    }
}
