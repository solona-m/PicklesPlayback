using System.Numerics;
using System.Text.Json.Nodes;
using PicklesPlayback.Playback;
using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

/// <summary>The real capture job over windows that draw frame by frame. How the PNG looks is only checked in the game.</summary>
public class QaScreenshotTests
{
    private static JsonObject Args(string? window = null, string? tab = null, bool tall = false) => new() { ["window"] = window, ["tab"] = tab, ["tall"] = tall };

    private static string[] Files(QaRig q) => Directory.Exists(q.Shots.Folder) ? Directory.GetFiles(q.Shots.Folder) : [];

    private static async Task<QaException> Fails(QaRig q, JsonObject args) => await Assert.ThrowsAsync<QaException>(() => q.Do("screenshot", args));

    [Fact] // [AC-qa-harness-screenshot-1]
    public async Task Screenshot_NeedsLeaseAndSession_RepliesWithPathAndSize()
    {
        using var q = new QaRig();
        Assert.Equal("no-lease", await q.Refused("screenshot"));
        q.Leases.Acquire("me");
        Assert.Equal("no-session", await q.Refused("screenshot"));
        Assert.Empty(q.Windows.Calls);
        q.Session();
        var r = await q.Do("screenshot", Args("settings"));
        Assert.Equal(("PicklesPlaybackSettings", "Einstellungen", 400, 300), ((string)r["window"]!, (string)r["title"]!, (int)r["width"]!, (int)r["height"]!));
        Assert.Equal((string)r["path"]!, Assert.Single(Files(q)));
        Assert.StartsWith(q.Shots.Folder, (string)r["path"]!);
        Assert.Equal("PicklesPlaybackMain", (string)(await q.Do("screenshot"))["window"]!);
    }

    [Fact] // [AC-qa-harness-screenshot-2][EDGE-qa-harness-screenshot-1]
    public async Task AnyWindowByName_NoneOrSeveralListsThem()
    {
        using var q = new QaRig();
        q.Session();
        Assert.Equal("Effects", (string)(await q.Do("screenshot", Args("effects")))["title"]!);   // a window the harness knows nothing about
        foreach (var bad in new[] { "dances", "Pickles", " " })
        {
            var e = await Fails(q, Args(bad));
            Assert.Equal("bad-request", e.Error);
            Assert.Contains("PicklesPlaybackSettings", e.Message);
        }
    }

    [Theory] // [AC-qa-harness-screenshot-3][EDGE-qa-harness-screenshot-3][EDGE-qa-harness-screenshot-5][EDGE-qa-harness-screenshot-6]
    [InlineData("hidden", "isn't being drawn")]
    [InlineData("outside", "--tall")]
    [InlineData("empty", "drew nothing")]
    public async Task Refusals_SaveNothing_AndPutTheWindowBack(string what, string reason)
    {
        using var q = new QaRig();
        q.Session();
        var w = q.Windows.Get("Settings");
        if (what == "hidden") w.Hidden = true;
        if (what == "outside") w.Pos = new Vector2(-50, 100);
        if (what == "empty") w.Content = false;
        string before = q.Windows.Look("Settings");
        var e = await Fails(q, Args("settings"));
        Assert.Equal("refused", e.Error);
        Assert.Contains(reason, e.Message);
        Assert.Equal((0, before), (q.Windows.Pictures, q.Windows.Look("Settings")));
        Assert.Empty(Files(q));
        if (what == "outside") await q.Do("screenshot", Args("settings", tall: true));   // what the message suggests works
    }

    [Fact] // [AC-qa-harness-screenshot-3]
    public void Refusals_Table()
    {
        var good = new QaWindowState(default, default, false, true, true, true, false);
        Assert.Null(QaScreenshot.Refusal(true, good));
        Assert.Contains("closed", QaScreenshot.Refusal(false, good));
        Assert.Contains("isn't being drawn", QaScreenshot.Refusal(true, null));
        Assert.Contains("isn't being drawn", QaScreenshot.Refusal(true, good with { DrawnNow = false }));
        Assert.Contains("collapsed", QaScreenshot.Refusal(true, good with { Collapsed = true }));
        Assert.Contains("--tall", QaScreenshot.Refusal(true, good with { InsideViewport = false }));
        Assert.Contains("nothing", QaScreenshot.Refusal(true, good with { HasContent = false }));
    }

    [Fact] // [AC-qa-harness-screenshot-4][EDGE-qa-harness-screenshot-7][EDGE-qa-harness-screenshot-14]
    public async Task Tabs_ByLabelOrNumber_ElseListed()
    {
        using var q = new QaRig();
        q.Session();
        var w = q.Windows.Get("Settings");
        foreach (var tab in new[] { "sync", "3" })
        {
            var r = await q.Do("screenshot", Args("settings", tab));
            Assert.Equal(("Player Sync", 3), ((string)r["tab"]!, r["tabs"]!.AsArray().Count));
            Assert.EndsWith(" 2", q.Windows.Pictured);
            Assert.Equal(0, w.Tab);
        }
        foreach (var bad in new[] { "queue", "play", "0", "4" })
        {
            var e = await Fails(q, Args("settings", bad));   // "play" is in two labels
            Assert.Equal("bad-request", e.Error);
            Assert.Contains("2 \"Playback\"", e.Message);
        }
        Assert.Equal(0, w.Tab);
        Assert.Contains("no tabs", (await Fails(q, Args(null, "1"))).Message);

        q.Windows.SecondBar = true;
        Assert.Contains("ambiguous", (await Fails(q, Args("settings", "2"))).Message);
        Assert.Equal("Playback", (string)(await q.Do("screenshot", Args("settings", "playback")))["tab"]!);
    }

    [Fact] // [AC-qa-harness-screenshot-4][EDGE-qa-harness-screenshot-14]
    public async Task AnotherWindowsTabs_UnderThisOne_AreNeverItsOwn()
    {
        using var q = new QaRig();
        q.Session();
        var (main, settings) = (q.Windows.Get("Main"), q.Windows.Get("Settings"));
        main.Tabs = ["Dances", "Effects"];
        (main.Pos, main.Size) = (new Vector2(110, 110), new Vector2(200, 200));   // wholly inside the settings window's rectangle
        string before = q.Windows.Look("Settings"), mainBefore = q.Windows.Look("Main");
        var r = await q.Do("screenshot", Args("settings", "2"));
        Assert.Equal(("Playback", 3), ((string)r["tab"]!, r["tabs"]!.AsArray().Count));
        settings.Tabs = [];
        r = await q.Do("screenshot", Args("settings"));
        Assert.Null(r["tab"]);
        Assert.Contains("no tabs", (await Fails(q, Args("settings", "2"))).Message);
        Assert.Equal((before, mainBefore), (q.Windows.Look("Settings"), q.Windows.Look("Main")));

        // Its own tabs over a bigger window: still found, unless the window can't be moved to tell.
        settings.Tabs = ["General", "Playback"];
        (main.Pos, main.Size, main.Tabs) = (new Vector2(0, 0), new Vector2(900, 700), []);
        Assert.Equal("Playback", (string)(await q.Do("screenshot", Args("settings", "2")))["tab"]!);
        q.Windows.Stuck = true;
        Assert.Equal("bad-request", (await Fails(q, Args("settings", "2"))).Error);
        Assert.Equal(0, settings.Tab);
    }

    [Fact] // [AC-qa-harness-screenshot-5]
    public async Task ATabThatCouldNotGoBack_IsNotSelected()
    {
        using var q = new QaRig();
        q.Session();
        q.Windows.NeverSelected = true;
        Assert.Contains("couldn't be put back", (await Fails(q, Args("settings", "2"))).Message);
        Assert.DoesNotContain("SelectTab", q.Windows.Calls);
    }

    [Fact] // [AC-qa-harness-screenshot-4]
    public async Task Tall_FitsWorkArea_AndReportsMoreBelow()
    {
        using var q = new QaRig();
        q.Session();
        var w = q.Windows.Get("Settings");
        (w.Pos, w.Below) = (new Vector2(900, 600), true);
        string before = q.Windows.Look("Settings");
        var r = await q.Do("screenshot", Args("settings", tall: true));
        Assert.Equal((400, 780, true), ((int)r["width"]!, (int)r["height"]!, (bool)r["moreBelow"]!));
        Assert.Contains(new Vector2(600, 20).ToString(), q.Windows.Pictured);
        Assert.Equal(before, q.Windows.Look("Settings"));
    }

    [Theory] // [AC-qa-harness-screenshot-5][EDGE-qa-harness-screenshot-2][EDGE-qa-harness-screenshot-8]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PutsBackOpenCollapsedSizePlaceAndTab(bool open)
    {
        using var q = new QaRig();
        q.Session();
        var w = q.Windows.Get("Settings");
        (w.Open, w.Collapsed, w.Tab) = (open, true, 1);
        string before = q.Windows.Look("Settings");
        await q.Do("screenshot", Args("settings", "3", tall: true));
        Assert.StartsWith("True False", q.Windows.Pictured);
        Assert.Equal(before, q.Windows.Look("Settings"));   // its real place, not the unsettled first frame's
        w.Content = false;
        await Fails(q, Args("settings", "3", tall: true));
        Assert.Equal(before, q.Windows.Look("Settings"));
    }

    [Fact] // [EDGE-qa-harness-screenshot-8]
    public async Task TheUsersSong_Refuses_TouchingNothing()
    {
        using var q = new QaRig();
        q.Session();
        await q.Do("queue-add", new() { ["ids"] = new JsonArray((await q.SongIds())[0]) });
        q.Rig.Controller.Post(new PlaybackCommand.Play());
        q.Rig.Update(2);
        Assert.Equal("user-playing", await q.Refused("screenshot"));
        Assert.Empty(q.Windows.Calls);
        Assert.True(q.Windows.Get("Main").Open);
    }

    [Fact] // [EDGE-qa-harness-screenshot-8]
    public async Task ASongTheUserStartsMeanwhile_KeepsTheWindowOpen_RestStillGoesBack()
    {
        using var q = new QaRig();
        q.Session();
        var main = q.Windows.Get("Main");
        (main.Open, q.UserSong) = (false, true);
        await q.Do("screenshot", Args(tall: true));
        Assert.True(main.Open);
        Assert.Equal((new Vector2(550, 100), new Vector2(400, 300)), (main.Pos, main.Size));
    }

    private static QaScreenshot Quick(QaRig q, int ms = 200) => new(q.Windows, q.Dir, () => q.Windows.Clock, () => q.Now.DateTime, () => false, q.Tee, TimeSpan.FromMilliseconds(ms));

    [Fact] // [EDGE-qa-harness-screenshot-4]
    public async Task DrawingStops_NotReady_ThenOnlyUndoes()
    {
        using var q = new QaRig();
        var shots = Quick(q);
        string before = q.Windows.Look("Settings");
        q.Windows.Drawing = false;
        var e = await Assert.ThrowsAsync<QaException>(() => q.Windows.Pump(shots, shots.CaptureAsync(new("me", "settings"), default)));
        Assert.Equal("not-ready", e.Error);
        Assert.Contains("isn't drawing", e.Message);

        q.Windows.Drawing = true;
        q.Windows.Frame(shots);   // the job nobody waits for any more changes nothing
        Assert.Equal(before, q.Windows.Look("Settings"));

        var task = shots.CaptureAsync(new("me", "settings", Tall: true), default);
        for (int i = 0; i < 6; i++) q.Windows.Frame(shots);
        Assert.NotEqual(before, q.Windows.Look("Settings"));   // halfway: open and tall
        await Assert.ThrowsAsync<QaException>(() => task);      // then no frames at all
        q.Windows.Frame(shots);
        Assert.Equal((before, 0), (q.Windows.Look("Settings"), q.Windows.Pictures));
    }

    [Fact] // [EDGE-qa-harness-screenshot-4]
    public async Task DrawingStopsMidway_SaysSo()
    {
        using var q = new QaRig();
        var shots = Quick(q, 900);
        var task = shots.CaptureAsync(new("me", "settings"), default);
        for (int i = 0; i < 6; i++) q.Windows.Frame(shots);
        Assert.Contains("isn't drawing", (await Assert.ThrowsAsync<QaException>(() => task)).Message);
    }

    [Fact] // [EDGE-qa-harness-screenshot-9]
    public void StopMidJob_TriesTheUndoAgain()
    {
        using var q = new QaRig();
        string before = q.Windows.Look("Settings");
        _ = q.Shots.CaptureAsync(new("me", "settings", Tall: true), default);
        for (int i = 0; i < 8; i++) q.Windows.Frame(q.Shots);
        Assert.NotEqual(before, q.Windows.Look("Settings"));
        q.Windows.FailNext = 3;
        q.Shots.Stop(onFrameworkThread: true);
        Assert.Equal((before, 0), (q.Windows.Look("Settings"), q.Windows.FailNext));
    }

    [Fact] // [EDGE-qa-harness-screenshot-9]
    public async Task StopMidJob_UndoesAndLeavesNoFile()
    {
        using var q = new QaRig();
        string before = q.Windows.Look("Settings");
        var task = q.Shots.CaptureAsync(new("me", "settings", "2", true), default);
        for (int i = 0; i < 12; i++) q.Windows.Frame(q.Shots);
        Assert.NotEqual(before, q.Windows.Look("Settings"));
        q.Shots.Stop(onFrameworkThread: true);
        Assert.Equal(before, q.Windows.Look("Settings"));
        Assert.Contains("unloading", (await Assert.ThrowsAsync<QaException>(() => task)).Message);
        Assert.Empty(Files(q));
    }

    [Theory] // [EDGE-qa-harness-screenshot-12]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveFailsOrHangs_NoFile_WindowAlreadyBack(bool hangs)
    {
        using var q = new QaRig();
        var shots = Quick(q);
        string before = q.Windows.Look("Settings");
        var late = new TaskCompletionSource();
        q.Windows.Save = async (path, _) =>
        {
            Assert.Equal(before, q.Windows.Look("Settings"));
            if (!hangs) throw new IOException("disk full");
            await late.Task;
            await File.WriteAllTextAsync(path, "late");
        };
        var e = await Assert.ThrowsAsync<QaException>(() => q.Windows.Pump(shots, shots.CaptureAsync(new("me", "settings"), default)));
        Assert.Equal(hangs ? "timeout" : "failed", e.Error);
        late.SetResult();
        for (int i = 0; i < 100 && (i < 5 || Files(q).Length > 0); i++) await Task.Delay(10);   // a late file is taken away again
        Assert.Empty(Files(q));
        Assert.Equal(q.Windows.Pictures, q.Windows.Released);
    }

    [Theory] // [EDGE-qa-harness-screenshot-13]
    [InlineData("Windows")]
    [InlineData("BeforeWindows")]
    [InlineData("SetOpen")]
    [InlineData("Read")]
    [InlineData("SetCollapsed")]
    [InlineData("WorkArea")]
    [InlineData("SetPlace")]
    [InlineData("TabBars")]
    [InlineData("SelectTab")]
    [InlineData("Draw")]
    public async Task ThrowInAnyStep_FailsAndUndoes_NeverEscapes(string call)
    {
        using var q = new QaRig();
        q.Windows.Get("Settings").Collapsed = true;
        string before = q.Windows.Look("Settings");
        q.Windows.ThrowOn = call;
        var task = q.Shots.CaptureAsync(new("me", "settings", "2", true), default);
        for (int i = 0; i < 200 && !task.IsCompleted; i++) { q.Windows.Frame(q.Shots); if (i > 50) await Task.Delay(1); }
        Assert.Equal("failed", (await Assert.ThrowsAsync<QaException>(() => task)).Error);
        q.Windows.ThrowOn = null;
        q.Windows.Frame(q.Shots);
        Assert.Equal(before, q.Windows.Look("Settings"));
        await q.Windows.Pump(q.Shots, q.Shots.CaptureAsync(new("me", "settings"), default));   // and the next one works
        Assert.Empty(Directory.GetFiles(q.Shots.Folder, "*.tmp"));
    }

    [Fact] // [EDGE-qa-harness-screenshot-11][EDGE-qa-harness-screenshot-15]
    public async Task FileNames_StaySafe_PruneOnlyOurOldOnes()
    {
        string name = QaScreenshot.FileName(@"..\..\me: a", "C:/x###" + new string('y', 99), new DateTime(2026, 1, 2, 3, 4, 5, 6));
        Assert.Matches(@"^[A-Za-z0-9_-]+-20260102-030405-006\.png$", name);
        Assert.True(name.Length < 110);

        using var q = new QaRig();
        q.Session();
        Directory.CreateDirectory(q.Shots.Folder);
        void Put(string file, int days)
        {
            string path = Path.Combine(q.Shots.Folder, file);
            File.WriteAllText(path, "x");
            File.SetLastWriteTime(path, q.Now.DateTime.AddDays(-days));
        }
        Put(name, 8);
        Put("me-Main-20260102-030405-007.png", 6);
        Put(name + ".tmpA1b2", 8);   // left by a crash in the middle of a save
        Put("holiday.png", 100);
        await q.Do("screenshot");
        Assert.Equal(new[] { "holiday.png", "me-Main-20260102-030405-007.png" }, Files(q).Select(Path.GetFileName).Where(f => !f!.Contains("20261222")).Order());
    }
}
