using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The title scroller's temporary mods over Penumbra's IPC: labels, priority, Remove-then-Add by tag, tracking, cleanup.</summary>
public class TitleVfxIpcTests
{
    private static readonly Guid C1 = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid C2 = new("99999999-2222-3333-4444-555555555555");
    private static readonly Dictionary<string, string> Files = new()
    {
        ["vfx/pickles20.avfx"] = @"C:\mods\Cue-cumber title\scroller-0123456789abcdef.avfx",
        ["vfx/cuecumber/title-0123456789abcdef.atex"] = @"C:\mods\Cue-cumber title\title-0123456789abcdef.atex",
    };
    private const string Tag1 = "Cue-cumber title 0123456789abcdef", Tag2 = "Cue-cumber title fedcba9876543210";

    private sealed class Rig
    {
        public readonly GateRecorder Gate = new();
        public readonly FakeLog Log = new();
        public int RemoveCode, AddCode;
        public bool RemoveThrows, ResolveThrows;
        public string Resolved = "vfx/pickles20.avfx";
        public Rig()
        {
            Gate.Respond = (label, args) => label switch
            {
                PenumbraIpc.LabelRemoveTemporaryMod => RemoveThrows ? throw new InvalidOperationException($"bad {args[1]}") : RemoveCode,
                PenumbraIpc.LabelAddTemporaryMod => AddCode,
                PenumbraIpc.LabelResolvePlayerPath => ResolveThrows ? throw new InvalidOperationException("no") : Resolved,
                PenumbraIpc.LabelGetCurrentModSettingsWithTemp => ((int, (bool, int, Dictionary<string, List<string>>, bool, bool)?))(0, null),
                PenumbraIpc.LabelRemoveAllTemporaryModSettings => 0,
                _ => throw new NotSupportedException(label),
            };
        }
        public PenumbraIpc Ipc() => new(Gate.Create(), Log);
        public List<object?[]> Calls(string label) => Gate.Invocations.Where(i => i.Label == label).Select(i => i.Args).ToList();
    }

    [Fact] // [AC-title-scroller-2][AC-title-scroller-6]
    public void PenumbraIpc_TitleLabelsPriorityTagPrefixPinned()
    {
        Assert.Equal("Penumbra.ResolvePlayerPath", PenumbraIpc.LabelResolvePlayerPath);
        Assert.Equal("Cue-cumber title ", PenumbraIpc.TitleModTagPrefix);
        var rig = new Rig();
        using var ipc = rig.Ipc();
        Assert.Equal(new[] { typeof(string), typeof(string) }, rig.Gate.Gates[PenumbraIpc.LabelResolvePlayerPath]);

        Assert.Equal(SeekRedirectOutcome.Set, ipc.SetTitleVfx(C1, Tag1, Files).Outcome);
        Assert.Empty(rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod));   // nothing tracked yet: nothing to remove
        var add = Assert.Single(rig.Calls(PenumbraIpc.LabelAddTemporaryMod));
        Assert.Equal(new object?[] { Tag1, C1 }, add[..2]);
        Assert.Equal(Files, (Dictionary<string, string>)add[2]!);
        Assert.Equal("", add[3]);
        Assert.Equal(int.MinValue, add[4]);
    }

    [Fact] // [AC-title-scroller-6]
    public void TitleModPriority_IsIntMinValue() => Assert.Equal(int.MinValue, PenumbraIpc.TitleModPriority);

    [Fact] // [AC-title-scroller-9]
    public void Switch_RemovesOldTagBeforeAddingNew()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetTitleVfx(C1, Tag1, Files);
        int mark = rig.Gate.Invocations.Count;
        Assert.Equal(SeekRedirectOutcome.Set, ipc.SetTitleVfx(C1, Tag2, Files).Outcome);
        var calls = rig.Gate.Invocations.Skip(mark).ToList();
        Assert.Equal(PenumbraIpc.LabelRemoveTemporaryMod, calls[0].Label);
        Assert.Equal(new object?[] { Tag1, C1, int.MinValue }, calls[0].Args);
        Assert.Equal(PenumbraIpc.LabelAddTemporaryMod, calls[1].Label);
        Assert.Equal(Tag2, calls[1].Args[0]);
    }

    [Theory] // [EDGE-title-scroller-19][EDGE-title-scroller-33]
    [InlineData(2, false, 0, "RemoveFailed", Tag1)]
    [InlineData(0, true, 0, "RemoveFailed", Tag1)]
    [InlineData(0, false, 8, "AddFailedAfterRemove", null)]
    public void PenumbraIpc_SetTitleVfx_SecondSong_Outcomes(int removeCode, bool removeThrows, int addCode, string outcome, string? trackedAfter)
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetTitleVfx(C1, Tag1, Files);
        rig.RemoveCode = removeCode;
        rig.RemoveThrows = removeThrows;
        rig.AddCode = addCode;
        int adds = rig.Calls(PenumbraIpc.LabelAddTemporaryMod).Count;
        Assert.Equal(Enum.Parse<SeekRedirectOutcome>(outcome), ipc.SetTitleVfx(C1, Tag2, Files).Outcome);
        if (outcome == "RemoveFailed") Assert.Equal(adds, rig.Calls(PenumbraIpc.LabelAddTemporaryMod).Count);   // nothing added
        rig.RemoveCode = 0;
        rig.RemoveThrows = false;
        int mark = rig.Gate.Invocations.Count;
        var cleared = ipc.RemoveTitleVfx();
        var removes = rig.Gate.Invocations.Skip(mark).Where(i => i.Label == PenumbraIpc.LabelRemoveTemporaryMod).ToList();
        if (trackedAfter == null) { Assert.Empty(removes); Assert.Equal(1, cleared.Code); }
        else Assert.Equal(trackedAfter, Assert.Single(removes).Args[0]);
        foreach (var form in new[] { C1.ToString("D"), C1.ToString("N") })
            Assert.DoesNotContain(rig.Log.Lines, l => l.Text.Contains(form, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [EDGE-title-scroller-19]
    public void PenumbraIpc_SetTitleVfx_FirstAddFails_AddFailed_Untracked()
    {
        var rig = new Rig { AddCode = 8 };
        using var ipc = rig.Ipc();
        Assert.Equal(SeekRedirectOutcome.AddFailed, ipc.SetTitleVfx(C1, Tag1, Files).Outcome);
        Assert.Equal(1, ipc.RemoveTitleVfx().Code);
        Assert.Contains(rig.Log.Lines, l => l.Level == "Info" && l.Text == "[Pickles] AddTemporaryMod failed: code 8.");
    }

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-15]
    public void PenumbraIpc_Unload_RemovesEveryTrackedTag()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetTitleVfx(C1, Tag1, Files);
        int mark = rig.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();
        var removes = rig.Gate.Invocations.Skip(mark).Where(i => i.Label == PenumbraIpc.LabelRemoveTemporaryMod).ToList();
        Assert.Equal(new object?[] { Tag1, C1, int.MinValue }, Assert.Single(removes).Args);
        Assert.Contains(rig.Log.Lines, l => l.Level == "Info"
            && l.Text == "[Pickles] Penumbra change: remove Cue-cumber's title temporary mod in 1 collection(s). Trigger: unload. Result: 1 of 1 OK.");
        int calls = rig.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();
        Assert.All(rig.Gate.Invocations.Skip(calls), i => Assert.Equal(PenumbraIpc.LabelRemoveTemporaryModAll, i.Label));   // only the try mod's unconditional removal
    }

    [Fact] // [AC-title-scroller-5]
    public void PenumbraIpc_RemoveTitleVfx_RefusedStaysTracked_RetriedLater()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetTitleVfx(C1, Tag1, Files);
        rig.RemoveCode = 2;
        Assert.Equal(2, ipc.RemoveTitleVfx().Code);
        rig.RemoveCode = 0;
        Assert.Equal(0, ipc.RemoveTitleVfx().Code);
        Assert.Equal(1, ipc.RemoveTitleVfx().Code);
    }

    [Fact] // [EDGE-title-scroller-13]
    public void CollectionChange_OldRemovedOnlyAtNextCallNamingNewCollection()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetTitleVfx(C1, Tag1, Files);
        Assert.Empty(rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod));
        ipc.CurrentSettings(C2, "M", "M");   // Penumbra answered for C2: the character's collection now
        var remove = Assert.Single(rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod));
        Assert.Equal(new object?[] { Tag1, C1, int.MinValue }, remove);
        Assert.Contains(rig.Log.Lines, l => l.Text.Contains("title temporary mod in the character's previous collection. Trigger: collection changed. Result: OK."));
        Assert.Equal(1, ipc.RemoveTitleVfx().Code);
    }

    [Fact] // [AC-title-scroller-6][EDGE-title-scroller-37]
    public void PenumbraIpc_RemoveTitleVfxTag_UsesTitlePriority_LeavesTrackingAlone()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetTitleVfx(C1, Tag1, Files);
        Assert.True(ipc.RemoveTitleVfxTag(C1, Tag2));
        Assert.Equal(new object?[] { Tag2, C1, int.MinValue }, rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod).Last());
        rig.RemoveCode = 3;
        Assert.False(ipc.RemoveTitleVfxTag(C1, Tag2));
        rig.RemoveCode = 0;
        int mark = rig.Gate.Invocations.Count;
        ipc.RemoveTitleVfx();   // Tag1 is still the tracked one
        Assert.Equal(Tag1, rig.Gate.Invocations.Skip(mark).Single().Args[0]);
    }

    [Fact] // [EDGE-title-scroller-20]
    public void PenumbraIpc_ResolvePlayerPath_ThrowIsNull_DebugOnly()
    {
        var rig = new Rig { Resolved = @"C:\x\y.avfx" };
        using var ipc = rig.Ipc();
        Assert.Equal(@"C:\x\y.avfx", ipc.ResolvePlayerPath("vfx/pickles20.avfx"));
        rig.ResolveThrows = true;
        Assert.Null(ipc.ResolvePlayerPath("vfx/pickles20.avfx"));
        Assert.DoesNotContain(rig.Log.Lines, l => l.Level != "Debug");
    }
}
