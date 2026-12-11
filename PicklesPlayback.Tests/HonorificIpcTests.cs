using Newtonsoft.Json.Linq;
using PicklesPlayback.Honorific;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class HonorificIpcTests
{
    private static (HonorificIpc Ipc, GateRecorder Rec, FakeLog Log) Make(GateRecorder? rec = null)
    {
        rec ??= new GateRecorder();
        var log = new FakeLog();
        return (new HonorificIpc(rec.Create(), log), rec, log);
    }

    [Fact] // [AC-honorific-title-1]
    public void Labels_EqualLiteralHonorificStrings()
    {
        Assert.Equal("Honorific.ApiVersion", HonorificIpc.LabelApiVersion);
        Assert.Equal("Honorific.SetCharacterTitle", HonorificIpc.LabelSetCharacterTitle);
        Assert.Equal("Honorific.ClearCharacterTitle", HonorificIpc.LabelClearCharacterTitle);
        Assert.Equal("Honorific.Ready", HonorificIpc.LabelReady);
        Assert.Equal("Honorific.Disposing", HonorificIpc.LabelDisposing);
        Assert.Equal(0, HonorificIpc.LocalPlayerIndex);
        Assert.Equal(3u, HonorificIpc.RequiredMajor);
    }

    [Fact] // [AC-honorific-title-1][EDGE-honorific-title-21]
    public void GenericArgs_MatchProviderExactly_IntIndex()
    {
        var (_, rec, _) = Make();
        Assert.Equal(5, rec.Gates.Count);
        Assert.Equal(new[] { typeof(int), typeof(string), typeof(object) }, rec.Gates[HonorificIpc.LabelSetCharacterTitle]);
        Assert.Equal(new[] { typeof(int), typeof(object) }, rec.Gates[HonorificIpc.LabelClearCharacterTitle]);
        Assert.Equal(new[] { typeof((uint, uint)) }, rec.Gates[HonorificIpc.LabelApiVersion]);
        Assert.Equal(new[] { typeof(object) }, rec.Gates[HonorificIpc.LabelReady]);
        Assert.Equal(new[] { typeof(object) }, rec.Gates[HonorificIpc.LabelDisposing]);
    }

    [Fact] // [AC-honorific-title-1]
    public void SetLocalTitle_InvokesIndex0WithJson()
    {
        var rec = new GateRecorder { Respond = (_, _) => null };
        var (ipc, _, _) = Make(rec);
        Assert.True(ipc.SetLocalTitle("x", above: true));
        Assert.True(ipc.ClearLocalTitle());
        Assert.Equal(2, rec.Invocations.Count);
        Assert.Equal(HonorificIpc.LabelSetCharacterTitle, rec.Invocations[0].Label);
        Assert.Equal(new object?[] { 0, "{\"Title\":\"x\",\"IsPrefix\":true}" }, rec.Invocations[0].Args);
        Assert.Equal(HonorificIpc.LabelClearCharacterTitle, rec.Invocations[1].Label);
        Assert.Equal(new object?[] { 0 }, rec.Invocations[1].Args);
    }

    [Fact] // [AC-honorific-title-6][EDGE-honorific-title-6]
    public void TitleJson_EscapesQuotesAndBackslashes_RoundTrips()
    {
        const string title = "Say \"Hi\" \\ Back\\slash - {Art}";
        var json = JObject.Parse(HonorificIpc.TitleJson(title, above: false));
        Assert.Equal(title, (string?)json["Title"]);
        Assert.False((bool)json["IsPrefix"]!);
        Assert.Equal(2, json.Count);
    }

    [Fact] // [AC-honorific-title-8]
    public void Constructor_InvokesNoGate_TwoSubscriptions()
    {
        var (_, rec, log) = Make();
        Assert.Equal(new[] { "Subscribe " + HonorificIpc.LabelReady, "Subscribe " + HonorificIpc.LabelDisposing }, rec.Calls);
        Assert.Empty(log.Lines);
    }

    [Fact] // [AC-honorific-title-8][EDGE-honorific-title-10]
    public void Missing_AllCallsReturnFalse_NoThrow_NoWarnings_DisposeTwiceSafe()
    {
        var (ipc, rec, log) = Make(new GateRecorder { Throw = true });
        ipc.Refresh();
        Assert.Equal(HonorificStatus.Missing, ipc.Status);
        Assert.False(ipc.SetLocalTitle("t", false));
        Assert.False(ipc.ClearLocalTitle());
        ipc.Dispose();
        ipc.Dispose();
        Assert.DoesNotContain(log.Lines, l => l.Level is "Warning" or "Error" or "Info");
        Assert.Equal(2, log.Lines.Count(l => l.Level == "Debug" && l.Text.Contains("Honorific")));
        Assert.Contains("Unsubscribe " + HonorificIpc.LabelReady, rec.Calls);
        Assert.Contains("Unsubscribe " + HonorificIpc.LabelDisposing, rec.Calls);
    }

    [Fact] // [EDGE-honorific-title-11]
    public void Classify_Major3Only_AnyMinor()
    {
        Assert.Equal(HonorificStatus.Available, HonorificIpc.Classify(() => (3u, 0u)));
        Assert.Equal(HonorificStatus.Available, HonorificIpc.Classify(() => (3u, 2u)));
        Assert.Equal(HonorificStatus.Available, HonorificIpc.Classify(() => (3u, 9u)));
        Assert.Equal(HonorificStatus.Incompatible, HonorificIpc.Classify(() => (2u, 5u)));
        Assert.Equal(HonorificStatus.Incompatible, HonorificIpc.Classify(() => (4u, 0u)));
        Assert.Equal(HonorificStatus.Missing, HonorificIpc.Classify(() => throw new InvalidOperationException("not ready")));

        var rec = new GateRecorder { Respond = (_, _) => (4u, 0u) };
        var (ipc, _, log) = Make(rec);
        ipc.Refresh();
        ipc.Refresh();
        Assert.Equal(HonorificStatus.Incompatible, ipc.Status);
        Assert.Single(log.Lines, l => l.Level == "Info" && l.Text.Contains("Incompatible"));   // once per change
    }

    [Fact] // [AC-honorific-title-7][EDGE-honorific-title-9]
    public void Events_ReadyAndDisposing_SetFlags_TakenOnce()
    {
        var (ipc, rec, _) = Make();
        Assert.Equal(HonorificEvents.None, ipc.TakeEvents());
        rec.Fire(HonorificIpc.LabelReady);
        rec.Fire(HonorificIpc.LabelDisposing);
        Assert.Equal(HonorificEvents.Ready | HonorificEvents.Disposing, ipc.TakeEvents());
        Assert.Equal(HonorificEvents.None, ipc.TakeEvents());
    }

    [Fact] // [AC-honorific-title-7][EDGE-honorific-title-9]
    public void MarkGone_SetsMissing_NoInvoke()
    {
        var rec = new GateRecorder { Respond = (_, _) => (3u, 2u) };
        var (ipc, _, _) = Make(rec);
        ipc.Refresh();
        Assert.Equal(HonorificStatus.Available, ipc.Status);
        int invocations = rec.Invocations.Count;
        ipc.MarkGone();
        Assert.Equal(HonorificStatus.Missing, ipc.Status);
        Assert.Equal(invocations, rec.Invocations.Count);
    }
}
