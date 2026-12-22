using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>An effect try's temporary mod over Penumbra's IPC: the All variants, remove-then-add, unconditional removal, events.</summary>
public class EffectTryIpcTests
{
    private static readonly Dictionary<string, string> Files = new() { ["vfx/pickles/a.avfx"] = @"C:\cfg\objects\ab\abcdef" };

    private sealed class Rig
    {
        public readonly GateRecorder Gate = new();
        public readonly FakeLog Log = new();
        public int RemoveCode, AddCode;
        public Rig()
        {
            Gate.Respond = (label, args) => label switch
            {
                PenumbraIpc.LabelRemoveTemporaryModAll => RemoveCode,
                PenumbraIpc.LabelAddTemporaryModAll => AddCode,
                _ => throw new NotSupportedException(label),
            };
        }
        public PenumbraIpc Ipc() => new(Gate.Create(), Log);
        public List<string> Labels => Gate.Invocations.Select(i => i.Label).ToList();
    }

    [Fact] // [AC-cue-gates-try-effects-8][EDGE-cue-gates-try-effects-28]
    public void Ipc_SetEffectTry_UsesAllVariants_RemovesThenAdds()
    {
        Assert.Equal("Penumbra.AddTemporaryModAll.V5", PenumbraIpc.LabelAddTemporaryModAll);
        Assert.Equal("Penumbra.RemoveTemporaryModAll.V5", PenumbraIpc.LabelRemoveTemporaryModAll);
        Assert.Equal("Penumbra.GameObjectRedrawn", PenumbraIpc.LabelGameObjectRedrawn);
        Assert.Equal("Cue-cumber try", PenumbraIpc.TryModTag);
        Assert.True(PenumbraIpc.TryModPriority > 9999 && PenumbraIpc.TryModPriority < PenumbraIpc.SeekModPriority);
        var rig = new Rig();
        using var ipc = rig.Ipc();
        Assert.Equal(new[] { typeof(string), typeof(Dictionary<string, string>), typeof(string), typeof(int), typeof(int) },
                     rig.Gate.Gates[PenumbraIpc.LabelAddTemporaryModAll]);
        Assert.Equal(new[] { typeof(string), typeof(int), typeof(int) }, rig.Gate.Gates[PenumbraIpc.LabelRemoveTemporaryModAll]);
        Assert.Equal(new[] { typeof(nint), typeof(int), typeof(object) }, rig.Gate.Gates[PenumbraIpc.LabelGameObjectRedrawn]);

        Assert.True(ipc.SetEffectTry(Files).Ok);
        Assert.Equal(new[] { PenumbraIpc.LabelRemoveTemporaryModAll, PenumbraIpc.LabelAddTemporaryModAll }, rig.Labels);
        Assert.Equal(new object?[] { "Cue-cumber try", int.MaxValue - 1 }, rig.Gate.Invocations[0].Args);
        var add = rig.Gate.Invocations[1].Args;
        Assert.Equal("Cue-cumber try", add[0]);
        Assert.Equal(Files, (Dictionary<string, string>)add[1]!);
        Assert.Equal("", add[2]);
        Assert.Equal(int.MaxValue - 1, add[3]);
        // nothing per collection, nothing saved
        Assert.DoesNotContain(rig.Labels, l => l is PenumbraIpc.LabelAddTemporaryMod or PenumbraIpc.LabelTrySetModSettings);
    }

    [Fact] // [EDGE-cue-gates-try-effects-49][EDGE-cue-gates-try-effects-66]
    public void Ipc_RefusedRemoveAddsNothing_NothingChangedIsOk_RefusedAddReported()
    {
        var rig = new Rig { RemoveCode = 6 };
        using var ipc = rig.Ipc();
        Assert.False(ipc.SetEffectTry(Files).Ok);
        Assert.DoesNotContain(PenumbraIpc.LabelAddTemporaryModAll, rig.Labels);
        rig.RemoveCode = 1;   // NothingChanged
        Assert.True(ipc.RemoveEffectTryAll().Ok);
        rig.AddCode = 7;
        Assert.Equal(7, ipc.SetEffectTry(Files).Code);
    }

    [Fact] // [EDGE-cue-gates-try-effects-65][EDGE-cue-gates-try-effects-68]
    public void Unload_AlwaysRemovesTryModAll_EvenWithNoneAdded()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.RemoveTemporarySettings();
        Assert.Equal(new object?[] { "Cue-cumber try", int.MaxValue - 1 }, Assert.Single(rig.Gate.Invocations).Args);
        Assert.Contains(rig.Log.Lines, l => l.Text.Contains("remove any Cue-cumber try temporary mod (unload). Result: OK"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-56][EDGE-cue-gates-try-effects-58]
    public void Events_PlayerRedrawnOnlyForIndexZero_ReloadOnInitializedOrDisposed()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        rig.Gate.Fire(PenumbraIpc.LabelGameObjectRedrawn, (nint)1234, 5);
        Assert.Equal(TryPenumbraEvents.None, ipc.TakeTryEvents());
        rig.Gate.Fire(PenumbraIpc.LabelGameObjectRedrawn, (nint)1234, 0);
        Assert.Equal(TryPenumbraEvents.PlayerRedrawn, ipc.TakeTryEvents());
        Assert.Equal(TryPenumbraEvents.None, ipc.TakeTryEvents());
        rig.Gate.Fire(PenumbraIpc.LabelDisposed);
        rig.Gate.Fire(PenumbraIpc.LabelInitialized);
        Assert.Equal(TryPenumbraEvents.Reloaded, ipc.TakeTryEvents());
        Assert.NotEqual(PenumbraEvents.None, ipc.TakeEvents());   // the controller still sees its own flags
    }
}
