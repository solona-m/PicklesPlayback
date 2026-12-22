using PicklesPlayback.Penumbra;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The seek temporary mod over Penumbra's IPC: labels, generic arguments, Remove-then-Add, tracking and cleanup.</summary>
public class SeekIpcTests
{
    private static readonly Guid C1 = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid C2 = new("99999999-2222-3333-4444-555555555555");
    private static readonly Dictionary<string, string> Files = new() { ["sound/bpmsolona.scd"] = @"C:\Users\someone\cfg\seek\seek-0123.scd" };

    /// <summary>A Penumbra that answers the seek labels with set codes (or throws), and settings reads with "no settings".</summary>
    private sealed class Rig
    {
        public readonly GateRecorder Gate = new();
        public readonly FakeLog Log = new();
        public int RemoveCode, AddCode;
        public bool RemoveThrows, AddThrows;
        public Rig()
        {
            Gate.Respond = (label, args) => label switch
            {
                PenumbraIpc.LabelRemoveTemporaryMod => RemoveThrows ? throw new InvalidOperationException($"bad {args[1]}") : RemoveCode,
                PenumbraIpc.LabelAddTemporaryMod => AddThrows ? throw new InvalidOperationException($"bad {args[1]}") : AddCode,
                PenumbraIpc.LabelGetCurrentModSettingsWithTemp => ((int, (bool, int, Dictionary<string, List<string>>, bool, bool)?))(0, null),
                PenumbraIpc.LabelRemoveAllTemporaryModSettings => 0,
                _ => throw new NotSupportedException(label),
            };
        }
        public PenumbraIpc Ipc() => new(Gate.Create(), Log);
        public List<object?[]> Calls(string label) => Gate.Invocations.Where(i => i.Label == label).Select(i => i.Args).ToList();
    }

    [Fact] // [AC-song-seek-4]
    public void PenumbraIpc_SeekLabelsGenericArgsTagPriority_MatchContract()
    {
        Assert.Equal("Penumbra.AddTemporaryMod.V5", PenumbraIpc.LabelAddTemporaryMod);
        Assert.Equal("Penumbra.RemoveTemporaryMod.V5", PenumbraIpc.LabelRemoveTemporaryMod);
        Assert.Equal("Cue-cumber seek", PenumbraIpc.SeekModTag);
        Assert.Equal(int.MaxValue, PenumbraIpc.SeekModPriority);
        var rig = new Rig();
        using var ipc = rig.Ipc();
        Assert.Equal(new[] { typeof(string), typeof(Guid), typeof(Dictionary<string, string>), typeof(string), typeof(int), typeof(int) },
                     rig.Gate.Gates[PenumbraIpc.LabelAddTemporaryMod]);
        Assert.Equal(new[] { typeof(string), typeof(Guid), typeof(int), typeof(int) }, rig.Gate.Gates[PenumbraIpc.LabelRemoveTemporaryMod]);

        Assert.Equal(SeekRedirectOutcome.Set, ipc.SetSeekRedirect(C1, Files).Outcome);
        var remove = Assert.Single(rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod));
        Assert.Equal(new object?[] { "Cue-cumber seek", C1, int.MaxValue }, remove);
        var add = Assert.Single(rig.Calls(PenumbraIpc.LabelAddTemporaryMod));
        Assert.Equal("Cue-cumber seek", add[0]);
        Assert.Equal(C1, add[1]);
        Assert.Equal(Files, (Dictionary<string, string>)add[2]!);
        Assert.Equal("", add[3]);
        Assert.Equal(int.MaxValue, add[4]);
        // Remove came first
        Assert.Equal(PenumbraIpc.LabelRemoveTemporaryMod, rig.Gate.Invocations[0].Label);
    }

    [Theory] // [AC-song-seek-4][AC-song-seek-5][EDGE-song-seek-18]
    [InlineData(0, false, 0, false, "Set", true)]
    [InlineData(1, false, 0, false, "Set", true)]
    [InlineData(2, false, 0, false, "RemoveFailed", false)]
    [InlineData(0, true, 0, false, "RemoveFailed", false)]
    [InlineData(0, false, 8, false, "AddFailedAfterRemove", false)]
    [InlineData(0, false, 0, true, "AddFailedAfterRemove", false)]
    [InlineData(1, false, 8, false, "AddFailed", false)]
    [InlineData(1, false, 0, true, "AddFailed", false)]
    public void PenumbraIpc_SetSeekRedirect_Outcomes(int removeCode, bool removeThrows, int addCode, bool addThrows, string outcome, bool tracked)
    {
        var rig = new Rig { RemoveCode = removeCode, RemoveThrows = removeThrows, AddCode = addCode, AddThrows = addThrows };
        using var ipc = rig.Ipc();
        var r = ipc.SetSeekRedirect(C1, Files);
        Assert.Equal(Enum.Parse<SeekRedirectOutcome>(outcome), r.Outcome);
        if (outcome == "RemoveFailed") Assert.Empty(rig.Calls(PenumbraIpc.LabelAddTemporaryMod));   // nothing added after a failed remove
        rig.RemoveCode = 0;
        rig.RemoveThrows = false;
        int before = rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod).Count;
        var cleared = ipc.RemoveSeekRedirects();
        int after = rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod).Count;
        Assert.Equal(tracked ? 1 : 0, after - before);   // tracked: removed; untracked: no call, code 1
        Assert.Equal(tracked ? 0 : 1, cleared.Code);
        foreach (var form in new[] { C1.ToString("D"), C1.ToString("N") })
            Assert.DoesNotContain(rig.Log.Lines, l => l.Text.Contains(form, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-25]
    public void PenumbraIpc_RemoveSeekRedirects_RefusedStaysTracked_RetriedLater()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetSeekRedirect(C1, Files);
        rig.RemoveCode = 2;
        Assert.Equal(2, ipc.RemoveSeekRedirects().Code);
        rig.RemoveCode = 0;
        Assert.Equal(0, ipc.RemoveSeekRedirects().Code);
        Assert.Equal(1, ipc.RemoveSeekRedirects().Code);   // gone now
    }

    [Fact] // [AC-song-seek-4][EDGE-song-seek-28]
    public void PenumbraIpc_Unload_RemovesSeekModsAndLogs()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetSeekRedirect(C1, Files);
        int mark = rig.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();
        var removes = rig.Gate.Invocations.Skip(mark).Where(i => i.Label == PenumbraIpc.LabelRemoveTemporaryMod).ToList();
        Assert.Equal(new object?[] { "Cue-cumber seek", C1, int.MaxValue }, Assert.Single(removes).Args);
        Assert.Contains(rig.Log.Lines, l => l.Level == "Info"
            && l.Text == "[Pickles] Penumbra change: remove Cue-cumber's seek temporary mod in 1 collection(s). Trigger: unload. Result: 1 of 1 OK.");
        int calls = rig.Gate.Invocations.Count;
        ipc.RemoveTemporarySettings();   // nothing left
        Assert.All(rig.Gate.Invocations.Skip(calls), i => Assert.Equal(PenumbraIpc.LabelRemoveTemporaryModAll, i.Label));   // only the try mod's unconditional removal
    }

    [Fact] // [EDGE-song-seek-29][EDGE-song-seek-47]
    public void PenumbraIpc_CollectionChange_OnlySeekWrittenHoldsOld_StillRemoved()
    {
        // no temporary settings tracked at all: only the seek mod in C1
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetSeekRedirect(C1, Files);
        ipc.CurrentSettings(C2, "M", "M");   // Penumbra answered for C2: the character's collection now
        var removes = rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod).Skip(1).ToList();   // the first was the Remove-then-Add
        Assert.Equal(C1, (Guid)Assert.Single(removes)[1]!);
        Assert.Contains(rig.Log.Lines, l => l.Text.Contains("seek temporary mod in the character's previous collection. Trigger: collection changed. Result: OK."));
        Assert.Equal(1, ipc.RemoveSeekRedirects().Code);   // untracked
        Assert.DoesNotContain(rig.Log.Lines, l => l.Text.Contains(C1.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [EDGE-song-seek-29][EDGE-song-seek-47]
    public void PenumbraIpc_CollectionChange_WrittenHoldsOnlyCurrent_SeekInOldStillRemoved()
    {
        // temporary settings tracked only in C2 (the current one), the seek mod in C1
        var rig = new Rig();
        rig.Gate.Respond = (label, args) => label switch
        {
            PenumbraIpc.LabelSetTemporaryModSettings => 0,
            PenumbraIpc.LabelRemoveTemporaryMod => 0,
            PenumbraIpc.LabelAddTemporaryMod => 0,
            PenumbraIpc.LabelGetCurrentModSettingsWithTemp => ((int, (bool, int, Dictionary<string, List<string>>, bool, bool)?))(0, null),
            _ => throw new NotSupportedException(label),
        };
        using var ipc = rig.Ipc();
        ipc.SetSeekRedirect(C1, Files);
        Assert.True(ipc.SetOption(C2, "M", "M", "A", "a1").Ok);   // tracks C2; C1's seek mod must go
        var removes = rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod).Skip(1).ToList();
        Assert.Equal(C1, (Guid)Assert.Single(removes)[1]!);
        ipc.CurrentSettings(C2, "M", "M");
        Assert.Single(rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod).Skip(1));   // no repeat
    }

    [Fact] // [EDGE-song-seek-29]
    public void PenumbraIpc_CollectionChange_SeekInNewCollection_RemovesFromPrevious()
    {
        var rig = new Rig();
        using var ipc = rig.Ipc();
        ipc.SetSeekRedirect(C1, Files);
        ipc.SetSeekRedirect(C2, Files);
        var removes = rig.Calls(PenumbraIpc.LabelRemoveTemporaryMod).Select(a => (Guid)a[1]!).ToList();
        Assert.Equal(new[] { C1, C2, C1 }, removes);   // C1's Remove-then-Add, C2's, then C1 left behind
        int mark = rig.Gate.Invocations.Count;
        ipc.RemoveSeekRedirects();
        Assert.Equal(new[] { C2 }, rig.Gate.Invocations.Skip(mark).Select(i => (Guid)i.Args[1]!));
    }

    [Fact] // [AC-song-seek-6][EDGE-song-seek-32]
    public void PenumbraIpc_SeekThrow_LogsInfoWithoutCollectionIdOrPath()
    {
        var rig = new Rig { AddThrows = true };
        using var ipc = rig.Ipc();
        ipc.SetSeekRedirect(C1, Files);
        rig.RemoveThrows = true;
        ipc.RemoveTemporarySettings();
        var line = Assert.Single(rig.Log.Lines, l => l.Text.StartsWith("[Pickles] AddTemporaryMod failed: "));
        Assert.Equal("Info", line.Level);
        Assert.Contains("<collection>", line.Text);
        foreach (var (_, text) in rig.Log.Lines)
        {
            Assert.DoesNotContain(C1.ToString("D"), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\Users", text);
            Assert.DoesNotContain("seek-0123", text);
        }
    }

    [Fact] // [AC-song-seek-6]
    public void PenumbraIpc_FailedSeekCleanups_QuietAtInfo_ThrowAtInfo()
    {
        // unload and collection-change cleanups stay quiet when refused (Penumbra shutting down, a deleted collection),
        // as the temporary-settings ones do; still at Information, so they reach the saved log
        var rig = new Rig();
        using (var ipc = rig.Ipc())
        {
            ipc.SetSeekRedirect(C1, Files);
            rig.RemoveCode = 2;
            ipc.RemoveTemporarySettings();
            Assert.Contains(rig.Log.Lines, l => l.Level == "Info" && l.Text.EndsWith("Trigger: unload. Result: 0 of 1 OK."));
        }
        // collection change refused
        var rig2 = new Rig();
        using (var ipc = rig2.Ipc())
        {
            ipc.SetSeekRedirect(C1, Files);
            rig2.RemoveCode = 2;
            ipc.CurrentSettings(C2, "M", "M");
            Assert.Contains(rig2.Log.Lines, l => l.Level == "Info" && l.Text.Contains("previous collection. Trigger: collection changed. Result: failed (code 2)."));
        }
        // a removal that throws
        var rig3 = new Rig();
        using (var ipc = rig3.Ipc())
        {
            ipc.SetSeekRedirect(C1, Files);
            rig3.RemoveThrows = true;
            ipc.RemoveSeekRedirects();
            Assert.Contains(rig3.Log.Lines, l => l.Level == "Info" && l.Text.StartsWith("[Pickles] RemoveTemporaryMod failed: "));
        }
    }
}
