using System;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Honorific;

/// <summary>
/// Honorific IPC by label. Labels and signatures are copied from Honorific's IpcProvider (MIT); no Honorific package
/// ships. The object index is pinned to the provider's <c>int</c> (Honorific's own debug window subscribes with uint).
/// Creating the subscribers never calls Honorific, so the constructor is safe when it is absent. Every call catches its
/// own failure. Framework thread only, except the event handlers, which only set flags.
/// </summary>
internal sealed class HonorificIpc : IHonorificService, IDisposable
{
    public const string LabelApiVersion = "Honorific.ApiVersion";
    public const string LabelSetCharacterTitle = "Honorific.SetCharacterTitle";
    public const string LabelClearCharacterTitle = "Honorific.ClearCharacterTitle";
    public const string LabelReady = "Honorific.Ready";
    public const string LabelDisposing = "Honorific.Disposing";

    public const uint RequiredMajor = 3;
    public const int LocalPlayerIndex = 0;

    // Honorific's TitleData, only the two fields Cue-cumber sets; Honorific defaults the rest (no colour, not original).
    private sealed class TitleWire
    {
        [JsonProperty("Title")] public string Title = "";
        [JsonProperty("IsPrefix")] public bool IsPrefix;
    }

    /// <summary>The TitleData JSON, built by the serializer so quotes and backslashes in a song name are escaped.</summary>
    internal static string TitleJson(string title, bool above) =>
        JsonConvert.SerializeObject(new TitleWire { Title = title, IsPrefix = above }, Formatting.None);

    private readonly ILogSink log;
    private readonly ICallGateSubscriber<(uint, uint)> apiVersion;
    private readonly ICallGateSubscriber<int, string, object> setCharacterTitle;
    private readonly ICallGateSubscriber<int, object> clearCharacterTitle;
    private readonly ICallGateSubscriber<object> ready;
    private readonly ICallGateSubscriber<object> disposing;
    private readonly Action onReady;
    private readonly Action onDisposing;
    private int pendingEvents;

    public HonorificStatus Status { get; private set; } = HonorificStatus.Missing;

    public HonorificIpc(IDalamudPluginInterface pi, ILogSink log)
    {
        this.log = log;
        apiVersion = pi.GetIpcSubscriber<(uint, uint)>(LabelApiVersion);
        setCharacterTitle = pi.GetIpcSubscriber<int, string, object>(LabelSetCharacterTitle);
        clearCharacterTitle = pi.GetIpcSubscriber<int, object>(LabelClearCharacterTitle);
        ready = pi.GetIpcSubscriber<object>(LabelReady);
        disposing = pi.GetIpcSubscriber<object>(LabelDisposing);
        onReady = () => Flag(HonorificEvents.Ready);
        onDisposing = () => Flag(HonorificEvents.Disposing);
        ready.Subscribe(onReady);
        disposing.Subscribe(onDisposing);
    }

    private void Flag(HonorificEvents e)
    {
        int current, next;
        do
        {
            current = pendingEvents;
            next = current | (int)e;
        }
        while (Interlocked.CompareExchange(ref pendingEvents, next, current) != current);
    }

    public HonorificEvents TakeEvents() => (HonorificEvents)Interlocked.Exchange(ref pendingEvents, 0);

    /// <summary>Missing when the call throws; Available for major 3 (any minor); Incompatible otherwise.</summary>
    public static HonorificStatus Classify(Func<(uint, uint)> version)
    {
        try
        {
            var (major, _) = version();
            return major == RequiredMajor ? HonorificStatus.Available : HonorificStatus.Incompatible;
        }
        catch (Exception)
        {
            return HonorificStatus.Missing;
        }
    }

    public void Refresh()
    {
        var before = Status;
        Status = Classify(() => apiVersion.InvokeFunc());
        if (Status == before) return;
        if (Status == HonorificStatus.Incompatible) log.Info("[Pickles] Honorific status: Incompatible (needs API 3); no title is set.");
        else log.Debug($"[Pickles] Honorific status: {Status}.");
    }

    public void MarkGone()
    {
        if (Status != HonorificStatus.Missing) log.Debug("[Pickles] Honorific status: Missing (unloading).");
        Status = HonorificStatus.Missing;
    }

    public bool SetLocalTitle(string title, bool above)
    {
        try
        {
            setCharacterTitle.InvokeAction(LocalPlayerIndex, TitleJson(title, above));
            return true;
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Honorific SetCharacterTitle failed: " + LogText.Describe(e));
            return false;
        }
    }

    public bool ClearLocalTitle()
    {
        try
        {
            clearCharacterTitle.InvokeAction(LocalPlayerIndex);
            return true;
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Honorific ClearCharacterTitle failed: " + LogText.Describe(e));
            return false;
        }
    }

    public void Dispose()
    {
        try { ready.Unsubscribe(onReady); } catch (Exception) { }
        try { disposing.Unsubscribe(onDisposing); } catch (Exception) { }
    }
}
