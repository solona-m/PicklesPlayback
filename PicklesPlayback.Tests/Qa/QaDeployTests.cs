using System.Text.Json.Nodes;
using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

/// <summary>Deploy and release over temp folders. The "game" loads whatever DLL is in the dev folder: a harness build answers.</summary>
public class QaDeployTests : IDisposable
{
    private sealed class FakeGame(QaDeployTests t) : IQaClient
    {
        public bool Broken, UserPlaying;
        public int Restores;
        private string? loaded;
        private int loads;

        public Task<JsonNode?> SendAsync(string op, JsonObject? args = null)
        {
            string dll = Path.Combine(t.dev, QaInstall.MainDll);
            string stamp = QaInstall.Hash(dll) + t.Writes;
            if (stamp != loaded) { loaded = stamp; loads++; }
            if (Broken || !QaInstall.IsHarness(dll)) throw new QaUnreachableException("no pipe");
            if (op == "restore") Restores++;
            return Task.FromResult<JsonNode?>(op switch
            {
                "hello" => new JsonObject { ["module"] = Deployer.ModuleOf(dll), ["instance"] = "load" + loads, ["build"] = 1 },
                _ => new JsonObject { ["userPlaying"] = UserPlaying },
            });
        }
    }

    private readonly string root = Directory.CreateTempSubdirectory("cue-qa-").FullName;
    private readonly string dev, tree, output, state;
    private DateTimeOffset now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private readonly LeaseStore leases;
    private readonly FakeGame game;
    private readonly Deployer deployer;
    private long Writes => File.GetLastWriteTimeUtc(Path.Combine(dev, QaInstall.MainDll)).Ticks;

    public QaDeployTests()
    {
        dev = Sub("dev"); tree = Sub("tree"); output = Sub("output"); state = Path.Combine(root, "state");
        Directory.CreateDirectory(Path.Combine(tree, "PicklesPlayback"));
        File.WriteAllText(Path.Combine(tree, "PicklesPlayback", "PicklesPlayback.csproj"), "QaHarness");
        Dll(dev, harness: false);
        File.WriteAllText(Path.Combine(dev, "NVorbis.dll"), "same");
        File.WriteAllText(Path.Combine(dev, "PicklesPlayback.json"), "original");
        Directory.CreateDirectory(Path.Combine(dev, "PicklesPlayback"));
        File.WriteAllText(Path.Combine(dev, "PicklesPlayback", "latest.zip"), "package");
        Dll(output, harness: true);
        File.WriteAllText(Path.Combine(output, "NVorbis.dll"), "same");
        File.WriteAllText(Path.Combine(output, "New.dll"), "added");
        File.WriteAllText(Path.Combine(output, "PicklesPlayback.json"), "harness");
        Directory.CreateDirectory(Path.Combine(output, "PicklesPlayback"));
        File.WriteAllText(Path.Combine(output, "PicklesPlayback", "latest.zip"), "harness package");
        leases = new LeaseStore(state, () => now);
        game = new FakeGame(this);
        deployer = new Deployer(state, leases, game, _ => Task.FromResult(output), _ => Task.CompletedTask);
    }

    public void Dispose() => Directory.Delete(root, true);

    private string Sub(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;

    // A real assembly (its module id is read), with the harness's marker after it or not.
    private static void Dll(string folder, bool harness, string extra = "")
    {
        var bytes = File.ReadAllBytes(typeof(Plugin).Assembly.Location).Concat(System.Text.Encoding.UTF8.GetBytes(extra + (harness ? "QaHarness" : ""))).ToArray();
        File.WriteAllBytes(Path.Combine(folder, QaInstall.MainDll), bytes);
    }

    private string Dev(string file) => File.ReadAllText(Path.Combine(dev, file));
    private string DevHash => QaInstall.Hash(Path.Combine(dev, QaInstall.MainDll));
    private Task<JsonObject> Deploy(bool ok = true) => deployer.DeployAsync("me", tree, dev, ok);

    [Fact] // [AC-qa-harness-3]
    public async Task DeployThenRelease_RoundTrips()
    {
        string original = DevHash;
        leases.Acquire("me");
        var r = await Deploy();
        Assert.Equal((string)r["instance"]!, leases.Live()!.Instance);
        Assert.Equal(QaProtocol.NoSaveWarning, (string)r["warning"]!);
        Assert.Equal("harness", Dev("PicklesPlayback.json"));
        Assert.Equal("package", Dev("PicklesPlayback/latest.zip"));   // never the release package's folder
        Assert.True((bool)deployer.Status()["harnessInstalled"]!);

        string first = leases.Live()!.Instance!;
        File.SetLastWriteTimeUtc(Path.Combine(output, QaInstall.MainDll), DateTime.UtcNow.AddMinutes(1));
        await Deploy(ok: false);   // over our own build, the harness says nobody is playing; the same DLL is still a new load
        Assert.NotEqual(first, leases.Live()!.Instance);
        Assert.Equal(1, game.Restores);

        var released = await deployer.ReleaseAsync("me");
        Assert.Equal(("Restored", true), ((string)released["originalBuild"]!, (bool)released["harnessGone"]!));
        Assert.Equal(original, DevHash);
        Assert.Equal("original", Dev("PicklesPlayback.json"));
        Assert.False(File.Exists(Path.Combine(dev, "New.dll")));
        Assert.Null(leases.Read());
        Assert.False((bool)deployer.Status()["harnessInstalled"]!);
    }

    [Fact] // [AC-qa-harness-3]
    public void Install_RecordsBeforeCopying_AndWritesTheMainDllLast()
    {
        var install = new QaInstall(state);
        Assert.Equal(QaInstall.MainDll, QaInstall.PluginFiles(output)[^1]);
        using (new FileStream(Path.Combine(output, "New.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            string before = DevHash;
            Assert.ThrowsAny<Exception>(() => install.Install(output, dev, "me", () => false));
            Assert.Equal(before, DevHash);
            Assert.Null(install.Deployed());   // the lease was lost: nothing changed
        }
        install.Install(output, dev, "me", () => true);
        Assert.False(install.Deployed()!.Copying);
    }

    [Fact] // [EDGE-qa-harness-7]
    public async Task AUserWhoMayBePlaying_IsAskedFirst()
    {
        leases.Acquire("me");
        string before = DevHash;
        Assert.Equal("user-playing", (await Assert.ThrowsAsync<QaException>(() => Deploy(ok: false))).Error);   // the normal build can't say
        Assert.Equal(before, DevHash);
        await Deploy();
        game.UserPlaying = true;
        Assert.Equal("user-playing", (await Assert.ThrowsAsync<QaException>(() => Deploy(ok: false))).Error);
    }

    [Fact] // [EDGE-qa-harness-9]
    public async Task Preconditions_CopyNothing()
    {
        string before = DevHash;
        Assert.Equal("no-lease", (await Assert.ThrowsAsync<QaException>(() => Deploy())).Error);
        leases.Acquire("me");
        var failing = new Deployer(state, leases, game, _ => throw new QaException(QaError.Failed, "error CS1002"));
        Assert.Equal("failed", (await Assert.ThrowsAsync<QaException>(() => failing.DeployAsync("me", tree, dev, true))).Error);
        File.WriteAllText(Path.Combine(tree, "PicklesPlayback", "PicklesPlayback.csproj"), "<Project/>");
        Assert.Contains("merge test", (await Assert.ThrowsAsync<QaException>(() => Deploy())).Message);
        Assert.Equal(before, DevHash);

        static string Entries(params (string Path, bool On)[] e) => new JsonObject
        {
            ["DevPluginLoadLocations"] = new JsonObject { ["$values"] = new JsonArray(e.Select(x => (JsonNode)new JsonObject { ["Path"] = x.Path, ["IsEnabled"] = x.On }).ToArray()) },
        }.ToJsonString();
        Assert.Equal(@"D:\a", Deployer.DevFolder(Entries((@"D:\a\PicklesPlayback.dll", true), (@"D:\b\PicklesPlayback.dll", false), (@"D:\c\Other.dll", true))));
        Assert.Contains("--plugin-dir", Assert.Throws<QaException>(() => Deployer.DevFolder(Entries())).Message);
        Assert.Contains("2 enabled", Assert.Throws<QaException>(() => Deployer.DevFolder(Entries((@"D:\a\PicklesPlayback.dll", true), (@"D:\b\PicklesPlayback.dll", true)))).Message);
    }

    [Fact] // [EDGE-qa-harness-10]
    public async Task ABuildThatNeverAnswers_TimesOut_AndReleaseStillRestores()
    {
        string original = DevHash;
        leases.Acquire("me");
        game.Broken = true;
        Assert.Equal("timeout", (await Assert.ThrowsAsync<QaException>(() => Deploy())).Error);
        Assert.Null(leases.Live()!.Instance);
        var r = await deployer.ReleaseAsync("me");
        Assert.Equal("Restored", (string)r["originalBuild"]!);
        Assert.Contains("didn't answer", (string)r["restore"]!);
        Assert.Equal(original, DevHash);
    }

    [Fact] // [EDGE-qa-harness-10][EDGE-qa-harness-11]
    public void InterruptedCopy_IsStillOurs_AndTheHarnessIsNeverTheBackup()
    {
        string original = DevHash;
        var install = new QaInstall(state);
        install.Install(output, dev, "me", () => true);
        // As if the process had died halfway: the record says copying, and the DLL is neither build.
        File.WriteAllText(Path.Combine(state, "deployed.json"), File.ReadAllText(Path.Combine(state, "deployed.json")).Replace("\"Copying\":false", "\"Copying\":true"));
        File.WriteAllText(Path.Combine(dev, QaInstall.MainDll), "half a file");
        Dll(dev, harness: true, "another");
        install.Install(output, dev, "me", () => true);   // the next deploy, over a harness build
        Assert.Equal(RestoreOutcome.Restored, install.Restore());
        Assert.Equal(original, DevHash);

        Dll(dev, harness: true);   // a harness build someone copied in by hand: there is nothing to go back to
        Assert.Contains("no backup", Assert.Throws<QaException>(() => new QaInstall(Path.Combine(root, "fresh")).Install(output, dev, "me", () => true)).Message);
    }

    [Fact] // [EDGE-qa-harness-11]
    public async Task ABuildSomeoneElsePutThere_IsLeftOnRelease_AndBackedUpNextTime()
    {
        leases.Acquire("me");
        await Deploy();
        Dll(dev, harness: false, "rebuilt");
        string theirs = DevHash;
        Assert.Equal("ForeignBuild", (string)(await deployer.ReleaseAsync("me"))["originalBuild"]!);
        Assert.Equal(theirs, DevHash);

        leases.Acquire("me");
        await Deploy();
        Dll(dev, harness: false, "rebuilt again");   // and again, without a release in between
        theirs = DevHash;
        await Deploy();
        await deployer.ReleaseAsync("me");
        Assert.Equal(theirs, DevHash);
    }

    [Fact] // [EDGE-qa-harness-5]
    public async Task AnExpiredLeasesLeftovers_AnyoneMayRelease()
    {
        string original = DevHash;
        leases.Acquire("gone");
        await deployer.DeployAsync("gone", tree, dev, true);
        Assert.Equal("no-lease", (await Assert.ThrowsAsync<QaException>(() => deployer.ReleaseAsync("me"))).Error);
        now = now.AddHours(1);
        Assert.Contains("harness build still installed, lease expired", (string)deployer.Status()["note"]!);
        await deployer.ReleaseAsync("me");
        Assert.Equal(original, DevHash);
    }

    [Fact] // [EDGE-qa-harness-16]
    public void GamePid_NoneOneMany()
    {
        Assert.Contains("isn't running", Assert.Throws<QaException>(() => GameClient.PickGame([], null)).Message);
        Assert.Equal(7, GameClient.PickGame([7], null));
        Assert.Contains("--pid", Assert.Throws<QaException>(() => GameClient.PickGame([7, 8], null)).Message);
        Assert.Equal(8, GameClient.PickGame([7, 8], 8));
        Assert.Throws<QaException>(() => GameClient.PickGame([7, 8], 9));
    }
}
