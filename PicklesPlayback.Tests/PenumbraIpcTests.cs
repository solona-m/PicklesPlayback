using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class PenumbraIpcLabelTests
{
    // Copied from Penumbra.Api IpcSubscribers (Label constants), API version 5.
    [Theory] // [AC-playback-plugin-1]
    [InlineData(PenumbraIpc.LabelApiVersion, "Penumbra.ApiVersion.V5")]
    [InlineData(PenumbraIpc.LabelGetEnabledState, "Penumbra.GetEnabledState")]
    [InlineData(PenumbraIpc.LabelEnabledChange, "Penumbra.EnabledChange")]
    [InlineData(PenumbraIpc.LabelInitialized, "Penumbra.Initialized")]
    [InlineData(PenumbraIpc.LabelDisposed, "Penumbra.Disposed")]
    [InlineData(PenumbraIpc.LabelGetModDirectory, "Penumbra.GetModDirectory")]
    [InlineData(PenumbraIpc.LabelGetModList, "Penumbra.GetModList")]
    [InlineData(PenumbraIpc.LabelGetCollectionForObject, "Penumbra.GetCollectionForObject.V5")]
    [InlineData(PenumbraIpc.LabelGetAvailableModSettings, "Penumbra.GetAvailableModSettings.V5")]
    [InlineData(PenumbraIpc.LabelGetCurrentModSettingsWithTemp, "Penumbra.GetCurrentModSettingsWithTemp")]    // [AC-penumbra-temp-settings-1]
    [InlineData(PenumbraIpc.LabelSetTemporaryModSettings, "Penumbra.SetTemporaryModSettings.V5")]
    [InlineData(PenumbraIpc.LabelRemoveAllTemporaryModSettings, "Penumbra.RemoveAllTemporaryModSettings.V5")]
    [InlineData(PenumbraIpc.LabelRemoveTemporaryModSettings, "Penumbra.RemoveTemporaryModSettings.V5")]   // [AC-dances-vfx-13]
    [InlineData(PenumbraIpc.LabelQueryTemporaryModSettings, "Penumbra.QueryTemporaryModSettings.V5")]     // [AC-dances-vfx-13]
    [InlineData(PenumbraIpc.LabelRedrawObject, "Penumbra.RedrawObject.V5")]
    [InlineData(PenumbraIpc.LabelModAdded, "Penumbra.ModAdded")]
    [InlineData(PenumbraIpc.LabelModDeleted, "Penumbra.ModDeleted")]
    [InlineData(PenumbraIpc.LabelModMoved, "Penumbra.ModMoved")]
    [InlineData(PenumbraIpc.LabelReloadMod, "Penumbra.ReloadMod.V5")]                          // [AC-dj-mod-autoupdate-8]
    [InlineData(PenumbraIpc.LabelAddMod, "Penumbra.AddMod.V5")]                                // [AC-missing-meta-8]
    [InlineData(PenumbraIpc.LabelGetCollections, "Penumbra.GetCollections.V5")]                // [AC-dj-mod-autoupdate-8]
    [InlineData(PenumbraIpc.LabelGetCurrentModSettings, "Penumbra.GetCurrentModSettings.V5")]  // [AC-dj-mod-autoupdate-8]
    [InlineData(PenumbraIpc.LabelTrySetModSettings, "Penumbra.TrySetModSettings.V5")]          // [AC-dj-mod-autoupdate-8]
    [InlineData(PenumbraIpc.LabelModDirectoryChanged, "Penumbra.ModDirectoryChanged")]
    [InlineData(PenumbraIpc.LabelModSettingChanged, "Penumbra.ModSettingChanged.V5")]
    [InlineData(PenumbraIpc.LabelAddTemporaryMod, "Penumbra.AddTemporaryMod.V5")]         // [AC-song-seek-4]
    [InlineData(PenumbraIpc.LabelRemoveTemporaryMod, "Penumbra.RemoveTemporaryMod.V5")]   // [AC-song-seek-4]
    [InlineData(PenumbraIpc.LabelResolvePlayerPath, "Penumbra.ResolvePlayerPath")]          // [AC-title-scroller-6]
    public void Labels_EqualLiteralPenumbraApiStrings(string actual, string expected) => Assert.Equal(expected, actual);

    [Fact] // [AC-playback-plugin-1][AC-penumbra-temp-settings-1]
    public void GenericArgs_MatchContract()
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        string Sig(string label) => string.Join(",", pi.Gates[label].Select(t => t.Name));
        Assert.Equal("ValueTuple`2", Sig(PenumbraIpc.LabelApiVersion));
        Assert.Equal("Boolean,Object", Sig(PenumbraIpc.LabelEnabledChange));
        Assert.Equal("Int32,ValueTuple`3", Sig(PenumbraIpc.LabelGetCollectionForObject));
        // Full types, tuple elements included: Penumbra.Api's exact generic arguments, or the call gate refuses the call.
        Assert.Equal(new[] { typeof(Guid), typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(int),
                             typeof((int, (bool, int, Dictionary<string, List<string>>, bool, bool)?)) },
                     pi.Gates[PenumbraIpc.LabelGetCurrentModSettingsWithTemp]);
        Assert.Equal(new[] { typeof(Guid), typeof(string), typeof(string), typeof((bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>)),
                             typeof(string), typeof(int), typeof(int) },
                     pi.Gates[PenumbraIpc.LabelSetTemporaryModSettings]);
        Assert.Equal(new[] { typeof(Guid), typeof(int), typeof(int) }, pi.Gates[PenumbraIpc.LabelRemoveAllTemporaryModSettings]);
        // saved settings: DJ mod updates only (ADR 0002)
        Assert.Equal(new[] { typeof(Guid), typeof(string), typeof(string), typeof(string), typeof(IReadOnlyList<string>), typeof(int) },
                     pi.Gates[PenumbraIpc.LabelTrySetModSettings]);
        Assert.Equal(PenumbraIpc.LabelTrySetModSettings, Assert.Single(pi.Gates.Keys, k => k.Contains("TrySetMod")));   // no other permanent setter
        Assert.Equal("Int32,Int32,Object", Sig(PenumbraIpc.LabelRedrawObject));
        Assert.Equal("Object,Guid,String,Boolean,Object", Sig(PenumbraIpc.LabelModSettingChanged));
        Assert.Equal("String,String,Object", Sig(PenumbraIpc.LabelModMoved));
        Assert.Equal("String,String", Sig(PenumbraIpc.LabelResolvePlayerPath));   // [AC-title-scroller-6]
        Assert.Equal("String,Dictionary`2,String,Int32,Int32", Sig(PenumbraIpc.LabelAddTemporaryModAll));   // the effect try [AC-cue-gates-try-effects-8]
        Assert.Equal("String,Int32,Int32", Sig(PenumbraIpc.LabelRemoveTemporaryModAll));
        Assert.Equal("IntPtr,Int32,Object", Sig(PenumbraIpc.LabelGameObjectRedrawn));
        Assert.Equal(new[] { typeof(string), typeof(int) }, pi.Gates[PenumbraIpc.LabelAddMod]);   // [AC-missing-meta-8]
        Assert.Equal(31, pi.Gates.Count);   // + AddTemporaryModAll, RemoveTemporaryModAll, GameObjectRedrawn for the effect try; + Query and Remove for dances & VFX [AC-dances-vfx-13]; + Add/RemoveTemporaryMod for seek [AC-song-seek-4]; + ResolvePlayerPath for the title scroller; + ReloadMod, GetCollections, GetCurrentModSettings, TrySetModSettings for DJ mod updates [AC-dj-mod-autoupdate-8]; + AddMod for them [AC-missing-meta-8]
    }

    [Theory] // [AC-playback-plugin-1][EDGE-playback-plugin-2][EDGE-playback-plugin-3]
    [InlineData(5, 0, true)]
    [InlineData(5, 12, true)]
    [InlineData(4, 99, false)]
    [InlineData(6, 0, false)]
    public void Compatible_OnlyBreaking5(int breaking, int features, bool ok) => Assert.Equal(ok, PenumbraIpc.IsCompatible((breaking, features)));

    [Fact] // [AC-playback-plugin-1][EDGE-playback-plugin-2][EDGE-playback-plugin-3]
    public void Classify_Order()
    {
        Assert.Equal(PenumbraStatus.Missing, PenumbraIpc.Classify(() => throw new InvalidOperationException(), () => true));
        Assert.Equal(PenumbraStatus.Incompatible, PenumbraIpc.Classify(() => (4, 0), () => throw new InvalidOperationException()));
        Assert.Equal(PenumbraStatus.ModsDisabled, PenumbraIpc.Classify(() => (5, 0), () => false));
        Assert.Equal(PenumbraStatus.Available, PenumbraIpc.Classify(() => (5, 3), () => true));
        Assert.Equal(PenumbraStatus.Missing, PenumbraIpc.Classify(() => (5, 3), () => throw new InvalidOperationException()));
    }
}

public class PenumbraIpcAvailabilityTests
{
    [Fact] // [EDGE-playback-plugin-49]
    public void Constructor_InvokesNoGate()
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        Assert.DoesNotContain(pi.Calls, c => c.StartsWith("Invoke"));
        Assert.Equal(9, pi.Calls.Count(c => c.StartsWith("Subscribe")));   // + GameObjectRedrawn for the effect try
    }

    [Fact] // [AC-playback-plugin-1][EDGE-playback-plugin-1][EDGE-penumbra-temp-settings-10]
    public void MissingPenumbra_LoadsWithoutThrow_StatusMissing_DisposeSafe()
    {
        var pi = new GateRecorder { Throw = true };
        var log = new FakeLog();
        var ipc = new PenumbraIpc(pi.Create(), log);
        ipc.Refresh();
        Assert.Equal(PenumbraStatus.Missing, ipc.Status);
        Assert.Equal(CollectionProblem.Failed, ipc.PlayerCollection().Problem);
        Assert.False(ipc.CurrentSettings(Guid.NewGuid(), "M", "M").Result.Ok);
        Assert.False(ipc.SetOption(Guid.NewGuid(), "M", "M", "G", "o").Ok);
        Assert.False(ipc.SetModEnabled(Guid.NewGuid(), "M", "M").Ok);
        Assert.False(ipc.Redraw());
        Assert.Null(ipc.ModList());
        Assert.Null(ipc.ModDirectory());
        Assert.Null(ipc.AvailableSettings("M", "M"));
        ipc.RemoveTemporarySettings();
        ipc.Dispose();
        ipc.Dispose();
        Assert.DoesNotContain(log.Lines, l => l.Level is "Warning" or "Error");
    }

    [Fact] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-19][EDGE-penumbra-temp-settings-2]
    public void PenumbraIpc_WriteThrow_LogsInfoWithExceptionType()
    {
        var pi = new GateRecorder { Throw = true };
        var log = new FakeLog();
        using var ipc = new PenumbraIpc(pi.Create(), log);
        Assert.Equal(IpcResult.CallFailed, ipc.SetOption(Guid.NewGuid(), "M", "M", "G", "o").Code);
        Assert.Equal(IpcResult.CallFailed, ipc.SetModEnabled(Guid.NewGuid(), "M", "M").Code);
        Assert.False(ipc.Redraw());
        Assert.Equal(2, log.Lines.Count(l => l.Text.StartsWith("[Pickles] SetTemporaryModSettings failed: ")));
        foreach (var name in new[] { "SetTemporaryModSettings", "RedrawObject" })
            Assert.Contains(log.Lines, l => l.Level == "Info" && l.Text.StartsWith($"[Pickles] {name} failed: ") && l.Text.Contains("InvalidOperationException"));
        Assert.DoesNotContain(log.Lines, l => l.Level is "Warning" or "Error");
    }

    [Fact] // [AC-penumbra-change-log-7][EDGE-penumbra-change-log-33]
    public void PenumbraIpc_WriteThrow_RedactsCollectionGuid()
    {
        var pi = new GateRecorder { Throw = true, ThrowMessage = (label, args) => $"bad {args![0]} / {((Guid)args[0]!).ToString("N").ToUpperInvariant()}" };
        var log = new FakeLog();
        using var ipc = new PenumbraIpc(pi.Create(), log);
        var id = Guid.NewGuid();
        ipc.SetOption(id, "M", "M", "G", "o");
        ipc.SetModEnabled(id, "M", "M");
        var lines = log.Lines.Where(l => l.Text.Contains("SetTemporaryModSettings")).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Contains("<collection>", l.Text));
        foreach (var form in new[] { id.ToString("D"), id.ToString("N") })
            Assert.DoesNotContain(log.Lines, l => l.Text.Contains(form, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [AC-playback-plugin-1][AC-playback-plugin-14][EDGE-playback-plugin-48][EDGE-playback-plugin-90][EDGE-playback-plugin-92]
    public void Events_SetFlags_TakenOnce()
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        pi.Fire(PenumbraIpc.LabelInitialized);
        pi.Fire(PenumbraIpc.LabelEnabledChange, false);
        Assert.Equal(PenumbraEvents.Initialized | PenumbraEvents.EnabledChanged, ipc.TakeEvents());
        Assert.Equal(PenumbraEvents.None, ipc.TakeEvents());
        pi.Fire(PenumbraIpc.LabelModAdded, "X");
        pi.Fire(PenumbraIpc.LabelModMoved, "X", "Y");
        Assert.Equal(PenumbraEvents.None, ipc.TakeEvents());
        Assert.Equal(new[] { new ModEvent(ModEventKind.Added, "X", null), new ModEvent(ModEventKind.Moved, "X", "Y") }, ipc.TakeModEvents());
        Assert.Empty(ipc.TakeModEvents());
        pi.Fire(PenumbraIpc.LabelModDirectoryChanged, "D:/mods", true);
        Assert.Equal(PenumbraEvents.ModsChanged, ipc.TakeEvents());
    }

    [Fact] // [AC-playback-plugin-14][EDGE-playback-plugin-90]
    public void ModEventQueue_BoundedAt64_OverflowRaisesModsChanged()
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        for (int i = 0; i < 100; i++) pi.Fire(PenumbraIpc.LabelModAdded, "M" + i);
        Assert.Equal(64, ipc.TakeModEvents().Count);
        Assert.Equal(PenumbraEvents.ModsChanged, ipc.TakeEvents());
        pi.Fire(PenumbraIpc.LabelModAdded, "again"); // drained: room again
        Assert.Single(ipc.TakeModEvents());
    }

    [Theory] // [AC-playback-plugin-15][EDGE-playback-plugin-69][EDGE-penumbra-temp-settings-13] our own temporary writes raise TemporarySetting (8): never treated as edits
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(8)]
    public void ModSettingChanged_OnlyEditedCounts(int change)
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        pi.Fire(PenumbraIpc.LabelModSettingChanged, change, Guid.NewGuid(), "Muzik", false);
        Assert.Empty(ipc.TakeEditedMods());
        Assert.Equal(PenumbraEvents.None, ipc.TakeEvents());
    }

    [Fact] // [AC-playback-plugin-15][EDGE-playback-plugin-69][EDGE-penumbra-temp-settings-13]
    public void ModSettingChanged_Edited_RecordsModOnce()
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        pi.Fire(PenumbraIpc.LabelModSettingChanged, PenumbraIpc.ModSettingChangeEdited, Guid.NewGuid(), "Muzik", false);
        pi.Fire(PenumbraIpc.LabelModSettingChanged, PenumbraIpc.ModSettingChangeEdited, Guid.NewGuid(), "Muzik", true);
        Assert.Equal(new[] { "Muzik" }, ipc.TakeEditedMods());
        Assert.Empty(ipc.TakeEditedMods());
    }

    private enum FakeModSettingChange { Setting = 3, Edited = 7 }

    [Fact] // [AC-playback-plugin-15][EDGE-playback-plugin-81]
    public void ModSettingChanged_BoxedEnum_ConvertedToInt()
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        pi.Fire(PenumbraIpc.LabelModSettingChanged, FakeModSettingChange.Setting, Guid.NewGuid(), "Muzik", false);
        Assert.Empty(ipc.TakeEditedMods());
        pi.Fire(PenumbraIpc.LabelModSettingChanged, FakeModSettingChange.Edited, Guid.NewGuid(), "Muzik", false);
        Assert.Equal(new[] { "Muzik" }, ipc.TakeEditedMods());
    }

    [Fact] // [AC-playback-plugin-15][EDGE-playback-plugin-81]
    public void ModSettingChanged_NonNumeric_IgnoredNoThrow()
    {
        var pi = new GateRecorder();
        using var ipc = new PenumbraIpc(pi.Create(), new FakeLog());
        pi.Fire(PenumbraIpc.LabelModSettingChanged, "x", Guid.NewGuid(), "Muzik", false);
        pi.Fire(PenumbraIpc.LabelModSettingChanged, null, Guid.NewGuid(), "Muzik", false);
        Assert.Empty(ipc.TakeEditedMods());
    }
}

/// <summary>A fake plugin interface: GetIpcSubscriber returns proxies that record calls and optionally throw on invoke.</summary>
internal sealed class GateRecorder
{
    public bool Throw { get; set; }
    /// <summary>With Throw: the exception message from the gate label and the call's arguments (default "IPC not ready").</summary>
    public Func<string, object?[]?, string>? ThrowMessage { get; set; }
    public List<string> Calls { get; } = new();
    public Dictionary<string, Type[]> Gates { get; } = new();
    public Dictionary<string, List<Delegate>> Handlers { get; } = new();
    /// <summary>When set, a non-subscribe invoke is recorded in Invocations and answered with Respond(label, args); a throw from it reaches the caller.</summary>
    public Func<string, object?[], object?>? Respond { get; set; }
    public List<(string Label, object?[] Args)> Invocations { get; } = new();

    public IDalamudPluginInterface Create()
    {
        var proxy = DispatchProxy.Create<IDalamudPluginInterface, PluginProxy>();
        ((PluginProxy)(object)proxy).Owner = this;
        return proxy;
    }

    public void Fire(string label, params object?[] args)
    {
        foreach (var h in Handlers[label]) h.DynamicInvoke(args);
    }

    public class PluginProxy : DispatchProxy
    {
        public GateRecorder Owner = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != "GetIpcSubscriber") throw new NotSupportedException(method.Name);
            string label = (string)args![0]!;
            Owner.Gates[label] = method.GetGenericArguments();
            var gate = DispatchProxy.Create(method.ReturnType, typeof(GateProxy));
            var g = (GateProxy)gate;
            g.Owner = Owner;
            g.Label = label;
            return gate;
        }
    }

    public class GateProxy : DispatchProxy
    {
        public GateRecorder Owner = null!;
        public string Label = "";

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Owner.Calls.Add($"{method!.Name} {Label}");
            switch (method.Name)
            {
                case "Subscribe":
                    if (!Owner.Handlers.TryGetValue(Label, out var list)) Owner.Handlers[Label] = list = new();
                    list.Add((Delegate)args![0]!);
                    return null;
                case "Unsubscribe":
                    return null;
                default:
                    if (Owner.Respond != null)
                    {
                        var a = args ?? Array.Empty<object?>();
                        Owner.Invocations.Add((Label, a));
                        return Owner.Respond(Label, a);
                    }
                    if (Owner.Throw) throw new InvalidOperationException(Owner.ThrowMessage?.Invoke(Label, args) ?? "IPC not ready: " + Label);
                    throw new NotSupportedException("gate invoked in a test that expects none");
            }
        }
    }
}
