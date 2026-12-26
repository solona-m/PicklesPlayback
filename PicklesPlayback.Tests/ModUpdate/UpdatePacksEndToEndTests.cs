using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

/// <summary>Whole updates of a release with update packs: 40 new files, half in each of two packs.</summary>
public class UpdatePacksEndToEndTests
{
    private const string IndexRef = "packs/2/index.json";

    private static readonly Dictionary<string, byte[]> Added = Enumerable.Range(0, 40).ToDictionary(i => $"wings/{i:00}.avfx", i => B("wing " + i));

    /// <summary>The first pack has files 00-14 and 30-34, the second the others: both have two ranges.</summary>
    private static bool InFirst(string path) => path.StartsWith("wings/", StringComparison.Ordinal) && int.Parse(path[6..8]) is < 15 or (>= 30 and < 35);

    private static bool InSecond(string path) => path.StartsWith("wings/", StringComparison.Ordinal) && !InFirst(path);

    private static string Ref(string path) => UpdateFormats.ObjectRef(Sha(Added[path]));

    private static readonly HashSet<string> Singles = Added.Keys.Select(Ref).ToHashSet();

    private static UpdateEnv Wings(out List<string> packs)
    {
        var env = ModUpdateEndToEndTests.Setup((_, f) => { foreach (var (k, v) in Added) f[k] = v; });
        packs = env.Publisher.PublishPacks(2, 1, InFirst, InSecond);
        env.Objects().BusyWait = (_, _) => Task.CompletedTask;
        return env;
    }

    private static List<string> Asked(UpdateEnv env, string start) => env.Source.Requests.Where(r => r.StartsWith(start, StringComparison.Ordinal)).ToList();

    private static List<string> SinglesAsked(UpdateEnv env) => env.Source.Requests.Where(Singles.Contains).Order().ToList();

    private static List<string> Refs(Func<string, bool> of) => Added.Keys.Where(of).Select(Ref).Order().ToList();

    private static void AssertApplied(UpdateEnv env)
    {
        Assert.True(env.Updater.Status.Phase == UpdatePhase.Applied, env.Updater.Status + " | " + string.Join(" / ", env.Log.Lines.Select(l => l.Text)));
        Assert.All(Added, a => Assert.Equal(a.Value, env.ReadFile(a.Key)));
    }

    private static void AssertStatus(UpdateEnv env, UpdatePhase phase, UpdateProblem problem = UpdateProblem.None) =>
        Assert.Equal((phase, problem), (env.Updater.Status.Phase, env.Updater.Status.Problem));

    private static void AssertNoParts(UpdateEnv env) => Assert.Empty(Directory.GetFiles(env.Objects().Directory, "*.part"));

    private static string PackLine(UpdateEnv env) => Assert.Single(env.Log.Lines, l => l.Text.Contains("pack(s) brought", StringComparison.Ordinal)).Text;

    private static Exception Broken(string how) => how switch
    {
        "dropped" => new HttpRequestException("GET https://dl.example.test/u/secretkey123/ dropped"),
        "timeout" => new TaskCanceledException("HttpClient.Timeout"),
        "full" => new IOException("full", unchecked((int)0x80070070)),
        _ => new HttpRequestException("answered " + how, null, (System.Net.HttpStatusCode)int.Parse(how)),
    };

    private static Task Check(UpdateEnv env) => env.Check().WaitAsync(DownloadGate.Guard);

    [Fact] // [AC-update-packs-1] [AC-update-packs-10] [EDGE-update-packs-30]
    public void ReleaseWithPacks_Applied_NoSingleFileRequests()
    {
        using var env = Wings(out var packs);
        env.Run();
        AssertApplied(env);
        Assert.Equal([IndexRef, .. packs], Asked(env, "packs/"));
        Assert.Empty(SinglesAsked(env));
        Assert.EndsWith("2 pack(s) brought 40 of 40 file(s).", PackLine(env));
    }

    [Fact] // [AC-update-packs-1] [EDGE-update-packs-18]
    public void OlderInstalledRelease_UsesPacksForWhatTheyCover()
    {
        using var env = ModUpdateEndToEndTests.Setup((_, f) => { foreach (var (k, v) in Added) if (InFirst(k)) f[k] = v; });
        var (m3, f3) = V1();
        foreach (var (k, v) in Added) f3[k] = v;
        env.Publisher.Publish(m3, f3, "6.47");
        var packs = env.Publisher.PublishPacks(3, 2, InSecond);   // what changed from 2 to 3; release 1 is installed
        env.Run();
        AssertApplied(env);
        Assert.Equal(["packs/3/index.json", .. packs], Asked(env, "packs/"));
        Assert.Equal(Refs(InFirst), SinglesAsked(env));
    }

    [Fact] // [AC-update-packs-2] [AC-update-packs-10] [EDGE-update-packs-1]
    public void NoIndex_UpdatesAsBefore()
    {
        using var env = Wings(out _);
        env.Publisher.Files.Remove(IndexRef);
        env.Run();
        AssertApplied(env);
        Assert.Equal([IndexRef], Asked(env, "packs/"));
        Assert.Equal(Refs(_ => true), SinglesAsked(env));
        Assert.EndsWith("0 pack(s) brought 0 of 40 file(s) (index: NotFound, HTTP 404); the rest one by one.", PackLine(env));
        Assert.DoesNotContain(env.Log.Lines, l => l.Level is "Warning" or "Error");
    }

    [Fact] // [AC-update-packs-3] [EDGE-update-packs-2]
    public void BadIndex_UpdatesFileByFile()
    {
        using var env = Wings(out _);
        env.Publisher.Files[IndexRef] = B("<html>not found</html>");
        env.Run();
        AssertApplied(env);
        Assert.Equal([IndexRef], Asked(env, "packs/"));
        Assert.Equal(Refs(_ => true), SinglesAsked(env));
    }

    [Theory] // [AC-update-packs-3] [EDGE-update-packs-26] [EDGE-update-packs-27]
    [InlineData(true, "dropped")]
    [InlineData(true, "timeout")]
    [InlineData(true, "500")]
    [InlineData(false, "dropped")]
    [InlineData(false, "timeout")]
    [InlineData(false, "500")]
    public void BrokenOffOnce_TriedAgain_NoSingleFileRequests(bool index, string how)
    {
        using var env = Wings(out var packs);
        string at = index ? IndexRef : packs[0];
        env.Source.FailWith = r => r == at && env.Source.Requests.Count(q => q == at) == 1 ? Broken(how) : null;
        env.Run();
        AssertApplied(env);
        Assert.Equal(2, Asked(env, at).Count);
        Assert.Empty(SinglesAsked(env));
    }

    [Theory] // [AC-update-packs-3] [EDGE-update-packs-6] [EDGE-update-packs-7] [EDGE-update-packs-8] [EDGE-update-packs-10]
    [InlineData("404", 1)]
    [InlineData("damaged", 1)]
    [InlineData("wrong member", 1)]
    [InlineData("dropped", 2)]
    [InlineData("timeout", 2)]
    public void BadPack_UpdateStillApplies(string how, int asked)
    {
        using var env = Wings(out var packs);
        string bad = packs[0];
        Func<string, bool> single = InFirst;
        if (how == "wrong member")
        {
            // the sixth file of the pack is another one: the five before it are good
            var contents = Added.Where(a => InFirst(a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key == "wings/05.avfx" ? B("wing X") : a.Value).ToArray();
            bad = env.Publisher.ReplacePack(2, 0, PackFixtures.Gzip(contents));
            single = p => InFirst(p) && string.CompareOrdinal(p, "wings/05.avfx") >= 0;
        }
        else if (how == "damaged") env.Source.Tamper = (r, b) => r == bad ? b.Reverse().ToArray() : b;
        else env.Source.FailWith = r => r == bad ? Broken(how) : null;
        env.Run();
        AssertApplied(env);
        Assert.Equal(asked, Asked(env, bad).Count);
        Assert.Single(Asked(env, packs[1]));
        Assert.Equal(Refs(single), SinglesAsked(env));
    }

    [Theory] // [AC-update-packs-3] [EDGE-update-packs-29]
    [InlineData("folder in the way")]
    [InlineData("full")]
    public void TemporaryPackFileTrouble_UpdatesFileByFile(string how)
    {
        using var env = Wings(out var packs);
        if (how == "full") env.Source.FailWith = r => r == packs[0] ? Broken("full") : null;
        else Directory.CreateDirectory(Path.Combine(env.Objects().Directory, "update-pack.part"));
        env.Run();
        AssertApplied(env);
        if (how == "full") Assert.Single(Asked(env, packs[0]));
        Assert.Equal(Refs(how == "full" ? InFirst : _ => true), SinglesAsked(env));
    }

    [Fact] // [AC-update-packs-4] [EDGE-update-packs-28]
    public async Task StoreWriteFails_CheckFailsWithoutSingleRequests()
    {
        using var env = Wings(out _);
        var blocked = env.Objects().PathOf(Sha(Added["wings/05.avfx"])) + ".part";
        Directory.CreateDirectory(blocked);
        await Check(env);
        AssertStatus(env, UpdatePhase.Failed, UpdateProblem.Locked);
        Assert.Empty(SinglesAsked(env));
        Assert.Equal(5, Added.Values.Count(d => env.Objects().Has(Sha(d), d.Length)));
        Assert.Contains("stopped (Locked)", PackLine(env));
        Directory.Delete(blocked);
        await Check(env);
        AssertStatus(env, UpdatePhase.Ready);
        Assert.Empty(SinglesAsked(env));
        Assert.Contains("brought 35 of 35", env.Log.Lines.Last(l => l.Text.Contains("pack(s) brought", StringComparison.Ordinal)).Text);
    }

    [Fact] // [AC-update-packs-4] [EDGE-update-packs-16] [EDGE-update-packs-21]
    public async Task InterruptedAfterFirstPack_NextCheckReusesIt()
    {
        using var env = Wings(out var packs);
        env.Source.FailWith = r => r == packs[1] ? Broken("429") : null;
        await Check(env);
        AssertStatus(env, UpdatePhase.Failed, UpdateProblem.Network);
        env.Source.FailWith = _ => null;
        env.Source.Requests.Clear();
        File.WriteAllText(Path.Combine(env.Objects().Directory, "update-pack.part"), new string('x', 5000));   // left by a crash
        await Check(env);
        AssertStatus(env, UpdatePhase.Ready);
        Assert.Equal([IndexRef, packs[1]], Asked(env, "packs/"));
        Assert.Empty(SinglesAsked(env));
        AssertNoParts(env);
    }

    [Fact] // [AC-update-packs-5] [EDGE-update-packs-17]
    public void FewFilesMissing_NoIndexRequest()
    {
        using var env = ModUpdateEndToEndTests.Setup((_, f) => { foreach (var (k, v) in Added.Take(15)) f[k] = v; });
        env.Publisher.PublishPacks(2, 1, InFirst);
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.Empty(Asked(env, "packs/"));
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains("pack(s)", StringComparison.Ordinal));
    }

    [Theory] // [AC-update-packs-6] [EDGE-update-packs-12]
    [InlineData(true)]
    [InlineData(false)]
    public void BusyOnce_StillUsed(bool index)
    {
        using var env = Wings(out var packs);
        string at = index ? IndexRef : packs[0];
        env.Source.FailWith = r => r == at && env.Source.Requests.Count(q => q == at) == 1 ? Broken("429") : null;
        env.Run();
        AssertApplied(env);
        Assert.Empty(SinglesAsked(env));
    }

    [Theory] // [AC-update-packs-6] [AC-update-packs-10] [EDGE-update-packs-13]
    [InlineData(true, 429)]
    [InlineData(true, 503)]
    [InlineData(false, 429)]
    [InlineData(false, 503)]
    public async Task PacksStayBusy_CheckFailsWithoutSingleRequests(bool index, int status)
    {
        using var env = Wings(out var packs);
        string at = index ? IndexRef : packs[1];
        env.Source.FailWith = r => r == at ? Broken(status.ToString()) : null;
        await Check(env);
        AssertStatus(env, UpdatePhase.Failed, UpdateProblem.Network);
        Assert.Equal(ObjectStore.BusyWaits.Count + 1, Asked(env, at).Count);
        Assert.Empty(SinglesAsked(env));
        Assert.EndsWith($"brought {(index ? 0 : 20)} of 40 file(s); stopped (Network, HTTP {status}).", PackLine(env));
        Assert.Equal(index ? 0 : 20, Added.Values.Count(d => env.Objects().Has(Sha(d), d.Length)));
    }

    [Fact] // [AC-update-packs-6] [EDGE-update-packs-14]
    public async Task PacksBusyTwice_ThirdCheckGoesWithout()
    {
        using var env = Wings(out _);
        env.Source.FailWith = r => r == IndexRef ? Broken("429") : null;
        await Check(env);
        await Check(env);
        AssertStatus(env, UpdatePhase.Failed, UpdateProblem.Network);
        Assert.Empty(SinglesAsked(env));
        env.Source.Requests.Clear();
        env.Source.FailWith = r => r == IndexRef ? Broken("429") : r == Ref("wings/39.avfx") ? Broken("dropped") : null;
        await Check(env);
        Assert.Empty(Asked(env, "packs/"));
        Assert.NotEmpty(SinglesAsked(env));
        // that check failed on one file; the next asks for packs again (all but a few files are in, so make them missing)
        foreach (var d in Added.Values) env.Objects().Drop(Sha(d));
        await Check(env);
        Assert.NotEmpty(Asked(env, "packs/"));
    }

    [Theory] // [AC-update-packs-6] [EDGE-update-packs-31]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BusyCountStartsAgain(bool refusedBetween)
    {
        using var env = Wings(out var packs);
        env.Source.FailWith = r => r == IndexRef ? Broken("429") : null;
        await Check(env);
        if (refusedBetween)
        {
            env.Source.FailWith = r => r == "channel.json" ? Broken("dropped") : null;
            await Check(env);
            env.Source.FailWith = r => r == IndexRef ? Broken("429") : null;
        }
        else env.Source.FailWith = r => r == packs[1] ? Broken("429") : null;   // the first pack gets through
        await Check(env);
        env.Source.FailWith = _ => null;
        env.Source.Requests.Clear();
        await Check(env);
        AssertStatus(env, UpdatePhase.Ready);
        Assert.Contains(packs[1], env.Source.Requests);
        Assert.Empty(SinglesAsked(env));
    }

    [Theory] // [AC-update-packs-7] [EDGE-update-packs-20]
    [InlineData("index")]
    [InlineData("pack")]
    [InlineData("busy")]
    public async Task CancelledDuringPacks_StopsQuietly(string during)
    {
        using var env = Wings(out var packs);
        using var cts = new CancellationTokenSource();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Hold(CancellationToken ct)
        {
            held.TrySetResult();
            return DownloadGate.Forever(ct);
        }
        if (during == "index") env.Source.BeforeGet = (r, ct) => r == IndexRef ? Hold(ct) : Task.CompletedTask;
        if (during == "pack")
            env.Source.BeforeDownload = async (r, file, ct) =>
            {
                if (r != packs[0]) return;
                await File.WriteAllTextAsync(file, "half", ct);
                await Hold(ct);
            };
        if (during == "busy")
        {
            env.Source.FailWith = r => r == packs[0] ? Broken("503") : null;
            env.Objects().BusyWait = (_, ct) => Hold(ct);
        }
        var check = env.Updater.CheckAsync(env.Root, env.Penumbra.Mods, cts.Token);
        await held.Task.WaitAsync(DownloadGate.Guard);
        cts.Cancel();
        await check.WaitAsync(DownloadGate.Guard);
        Assert.NotEqual(UpdatePhase.Failed, env.Updater.Status.Phase);
        Assert.Empty(SinglesAsked(env));
        AssertNoParts(env);
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains("pack(s)", StringComparison.Ordinal));
        (await env.Objects().Lock(CancellationToken.None).WaitAsync(DownloadGate.Guard)).Dispose();
    }

    [Fact] // [AC-update-packs-7] [EDGE-update-packs-20]
    public async Task Unload_StopsAPackDownload()
    {
        using var env = Wings(out var packs);
        env.BackgroundHook = w => Task.Run(w);
        var gate = new DownloadGate(env.Source, r => r == packs[0]);
        env.Run(1);
        await DownloadGate.Until(() => gate.InFlight == 1);
        env.Updater.Dispose();
        Assert.Equal(0, gate.InFlight);
        Assert.NotEqual(UpdatePhase.Failed, env.Updater.Status.Phase);
        Assert.Empty(SinglesAsked(env));
        AssertNoParts(env);
    }

    [Fact] // [AC-update-packs-8] [EDGE-update-packs-19]
    public void NoRoomForThePack_UpdatesFileByFile()
    {
        using var env = Wings(out _);
        env.Free["state"] = Added.Values.Sum(d => (long)d.Length) + PicklesPlayback.ModUpdate.Booth.BoothStep.SpareBytes;   // the update alone just fits
        env.Run();
        AssertApplied(env);
        Assert.Equal([IndexRef], Asked(env, "packs/"));
        Assert.Contains("(no room for a pack)", PackLine(env));
    }

    [Fact] // [AC-update-packs-9] [EDGE-update-packs-22]
    public async Task EditedFileInAPack_KeptAndNotStored()
    {
        using var env = ModUpdateEndToEndTests.Setup((_, f) =>
        {
            foreach (var (k, v) in Added) f[k] = v;
            f["venue/nebula.avfx"] = B("nebula v2");
        });
        env.Publisher.PublishPacks(2, 1, p => Added.ContainsKey(p) || p == "venue/nebula.avfx");
        env.WriteFile("venue/nebula.avfx", B("my nebula"));
        await Check(env);
        AssertStatus(env, UpdatePhase.Ready);
        Assert.False(env.Objects().Has(Sha(B("nebula v2")), 9));
        env.Run();
        Assert.All(Added, a => Assert.Equal(a.Value, env.ReadFile(a.Key)));
        Assert.Equal(B("my nebula"), env.ReadFile("venue/nebula.avfx"));
    }

    [Fact] // [AC-update-packs-10] [EDGE-update-packs-25]
    public void PackLogLine_SaysWhatHappened_NoLink()
    {
        using var env = Wings(out var packs);
        env.Source.FailWith = r => r == packs[0] ? Broken("dropped") : null;   // its message holds a link
        env.Run();
        AssertApplied(env);
        Assert.EndsWith("1 pack(s) brought 20 of 40 file(s) (pack: Network); the rest one by one.", PackLine(env));
        Assert.DoesNotContain(env.Log.Lines, l => l.Text.Contains("secretkey123", StringComparison.Ordinal) || l.Text.Contains("packs/", StringComparison.Ordinal));
    }
}
