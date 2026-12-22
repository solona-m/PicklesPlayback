using System.Numerics;
using PicklesPlayback.Gui;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

[CollectionDefinition("Tour, alone", DisableParallelization = true)]
public class TourAloneCollection { }

/// <summary>
/// Run alone: FrameCalls_AllocateNothing reads this thread's allocated bytes, and under the parallel suite another
/// thread's GC or JIT work once nudged that count (in a clean CI-style clone). The 45 tests take milliseconds.
/// </summary>
[Collection("Tour, alone")]
public class TourTests
{
    private static (TourViewModel Vm, List<EditCommand> Posts) Make()
    {
        var posts = new List<EditCommand>();
        return (new TourViewModel(posts.Add), posts);
    }

    private static TourViewModel Started(List<EditCommand> posts)
    {
        var vm = new TourViewModel(posts.Add);
        vm.Sync(true, false);
        return vm;
    }

    private static int Seen(List<EditCommand> posts) => posts.Count(e => e is Edit.MarkTourSeen);

    private static string Src(params string[] path) =>
        File.ReadAllText(Path.Combine([PlayEmoteTests.SourceRoot(), .. path])).Replace("\r\n", "\n");

    // ------------------------------------------------------------------ view model

    [Fact] // [AC-feature-tour-1][EDGE-feature-tour-3]
    public void Sync_StartsOnlyWhenReadyAndNotSeen()
    {
        var (vm, posts) = Make();
        vm.Sync(false, false);
        Assert.False(vm.Active);
        vm.Sync(true, true);
        Assert.False(vm.Active);
        vm.Sync(true, false);
        Assert.True(vm.Active);
        Assert.Equal(0, vm.Step);
        Assert.Equal(TourTarget.NowPlaying, vm.Current.Target);
        Assert.Equal("Step 1 of 6", vm.Counter);
        Assert.Equal(Messages.TourNowPlayingTitle, vm.Current.Title);
        Assert.Equal(Messages.TourNowPlayingBody, vm.Current.Body);
        Assert.Empty(posts);
    }

    [Fact] // [AC-feature-tour-2]
    public void Steps_SixInOrder_WithTargetsAndText()
    {
        Assert.Equal(new[] { TourTarget.NowPlaying, TourTarget.Filters, TourTarget.Songs, TourTarget.Queue, TourTarget.SavedQueues, TourTarget.Settings },
                     TourViewModel.Steps.Select(s => s.Target));
        Assert.All(TourViewModel.Steps, s => { Assert.NotEmpty(s.Title); Assert.NotEmpty(s.Body); });
        string Body(TourTarget t) => TourViewModel.Steps.Single(s => s.Target == t).Body;
        foreach (var w in new[] { "BPM", "energy", "Camelot", "Clear" }) Assert.Contains(w, Body(TourTarget.Filters));
        foreach (var w in new[] { "Double-click", "Ctrl", "Shift", "Add selected", "Right-click" }) Assert.Contains(w, Body(TourTarget.Songs));
        Assert.DoesNotContain("range", Body(TourTarget.Songs));
        foreach (var w in new[] { "Drag", "energy" }) Assert.Contains(w, Body(TourTarget.Queue));
        foreach (var w in new[] { "Save", "Load", "Append" }) Assert.Contains(w, Body(TourTarget.SavedQueues));
        foreach (var w in new[] { "plays", "stops" }) Assert.Contains(w, Body(TourTarget.NowPlaying));
        Assert.DoesNotContain("pause", Body(TourTarget.NowPlaying), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/pickles", Body(TourTarget.Settings));
        Assert.DoesNotContain("macro", Body(TourTarget.Settings));
    }

    [Fact] // [AC-feature-tour-2][EDGE-feature-tour-14]
    public void NextBack_WalkSteps_BackDisabledOnFirst()
    {
        var posts = new List<EditCommand>();
        var vm = Started(posts);
        Assert.False(vm.CanGoBack);
        vm.Back();
        Assert.Equal(0, vm.Step);
        for (int i = 0; i < 5; i++) vm.Next();
        Assert.Equal(5, vm.Step);
        Assert.True(vm.IsLast);
        Assert.Equal(Messages.TourDone, vm.NextLabel);
        vm.Back();
        Assert.Equal(4, vm.Step);
        Assert.True(vm.CanGoBack);
        Assert.Equal(Messages.TourNext, vm.NextLabel);
        Assert.Empty(posts);
    }

    [Fact] // [AC-feature-tour-2]
    public void Spotlight_FollowsCurrentStepsMark()
    {
        var vm = Started(new List<EditCommand>());
        vm.BeginFrame();
        foreach (var t in Enum.GetValues<TourTarget>()) vm.Mark(t, new Vector2((int)t, 0), new Vector2((int)t + 10, 5));
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(new TourRect(new Vector2(i, 0), new Vector2(i + 10, 5)), vm.Spotlight);
            if (i < 5) vm.Next();
        }
    }

    [Fact] // [AC-feature-tour-3][EDGE-feature-tour-14]
    public void Done_OnLastStep_EndsAndPostsOnce()
    {
        var posts = new List<EditCommand>();
        var vm = Started(posts);
        for (int i = 0; i < 5; i++) vm.Next();
        vm.Next();
        Assert.False(vm.Active);
        Assert.Equal(1, Seen(posts));
        vm.Next(); vm.Back(); vm.Skip();
        Assert.Single(posts);
    }

    [Theory] // [AC-feature-tour-4]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void Skip_AnyStep_EndsAndPosts(int step)
    {
        var posts = new List<EditCommand>();
        var vm = Started(posts);
        for (int i = 0; i < step; i++) vm.Next();
        vm.Skip();
        Assert.False(vm.Active);
        Assert.Equal(1, Seen(posts));
        Assert.Single(posts);
    }

    [Fact] // [AC-feature-tour-5][EDGE-feature-tour-10]
    public void WindowClosed_MidTour_IsSkip_IdleIsNoop()
    {
        var (idle, idlePosts) = Make();
        idle.WindowClosed();
        Assert.Empty(idlePosts);

        var posts = new List<EditCommand>();
        var vm = Started(posts);
        vm.Next();
        vm.WindowClosed();
        Assert.False(vm.Active);
        Assert.Equal(1, Seen(posts));
        vm.WindowClosed();
        Assert.Single(posts);
    }

    [Theory] // [EDGE-feature-tour-1][EDGE-feature-tour-11]
    [InlineData("skip")] [InlineData("done")] [InlineData("close")]
    public void AfterEnd_StaleSnapshot_DoesNotRestart(string how)
    {
        var posts = new List<EditCommand>();
        var vm = Started(posts);
        switch (how)
        {
            case "skip": vm.Skip(); break;
            case "done": for (int i = 0; i < 6; i++) vm.Next(); break;
            default: vm.WindowClosed(); break;
        }
        for (int i = 0; i < 5; i++) vm.Sync(true, false);
        Assert.False(vm.Active);
        Assert.Single(posts);
    }

    [Fact] // [EDGE-feature-tour-2]
    public void InitialSnapshot_ReadsSeen_NoStart()
    {
        var s = ControllerSnapshot.Initial;
        Assert.True(s.TourSeen);
        var (vm, _) = Make();
        vm.Sync(s.LibraryLoaded && s.Library.Songs.Count > 0, s.TourSeen);
        Assert.False(vm.Active);
    }

    [Fact] // [EDGE-feature-tour-4]
    public void Spotlight_NullWhenTargetNotMarkedThisFrame()
    {
        var vm = Started(new List<EditCommand>());
        vm.BeginFrame();
        vm.Mark(TourTarget.NowPlaying, Vector2.Zero, Vector2.One);
        Assert.NotNull(vm.Spotlight);
        vm.BeginFrame();
        Assert.Null(vm.Spotlight);
        vm.Mark(TourTarget.Queue, Vector2.Zero, Vector2.One);
        Assert.Null(vm.Spotlight);
    }

    [Fact] // [AC-feature-tour-8][EDGE-feature-tour-13]
    public void Start_Replays_FromStepOne_EvenAfterEndOrMidTour()
    {
        var posts = new List<EditCommand>();
        var vm = Started(posts);
        vm.Skip();
        posts.Clear();
        vm.Start();
        Assert.True(vm.Active);
        Assert.Equal(0, vm.Step);
        for (int i = 0; i < 3; i++) vm.Next();
        vm.Start();
        Assert.Equal(0, vm.Step);
        Assert.Empty(posts);
        vm.Skip();
        Assert.Equal(1, Seen(posts));
    }

    [Fact] // [EDGE-feature-tour-21]
    public void Sync_NeverEndsRunningTour()
    {
        var (vm, posts) = Make();
        vm.Start();
        vm.Sync(true, true);
        Assert.True(vm.Active);
        Assert.Equal(0, vm.Step);
        vm.Next(); vm.Next();
        vm.Sync(true, true);
        vm.Sync(false, true);
        Assert.True(vm.Active);
        Assert.Equal(2, vm.Step);
        Assert.Empty(posts);
    }

    [Fact] // [EDGE-feature-tour-22]
    public void Sync_LibraryEmptiedMidTour_TourStays()
    {
        var vm = Started(new List<EditCommand>());
        vm.Next(); vm.Next();
        vm.BeginFrame();
        vm.Sync(false, false);
        Assert.True(vm.Active);
        Assert.Equal(2, vm.Step);
        Assert.Null(vm.Spotlight);
    }

    [Fact] // [EDGE-feature-tour-6]
    public void NoPostWithoutEnd()
    {
        var posts = new List<EditCommand>();
        var vm = Started(posts);
        for (int i = 0; i < 4; i++) vm.Next();
        vm.Back();
        Assert.Empty(posts);
        var plugin = Src("Plugin.cs");
        var dispose = plugin[plugin.IndexOf("public void Dispose()", StringComparison.Ordinal)..];
        Assert.DoesNotContain("OnClose", dispose);
        Assert.DoesNotContain("WindowClosed", dispose);
        Assert.DoesNotContain("IsOpen", dispose);
    }

    [Fact] // [EDGE-feature-tour-16]
    public void Counter_SameInstanceAcrossFrames()
    {
        var vm = Started(new List<EditCommand>());
        for (int i = 0; i < 6; i++)
        {
            var c = vm.Counter;
            vm.BeginFrame();
            Assert.Same(c, vm.Counter);
            Assert.Equal($"Step {i + 1} of 6", c);
            if (i < 5) vm.Next();
        }
    }

    [Fact] // [EDGE-feature-tour-16]
    public void FrameCalls_AllocateNothing()
    {
        var vm = Started(new List<EditCommand>());
        var a = new Vector2(1, 2);
        var b = new Vector2(3, 4);
        void Frame()
        {
            vm.BeginFrame();
            vm.Mark(TourTarget.NowPlaying, a, b);
            vm.Mark(TourTarget.Filters, a, b);
            vm.Mark(TourTarget.Songs, a, b);
            vm.Mark(TourTarget.Queue, a, b);
            vm.Mark(TourTarget.SavedQueues, a, b);
            vm.Mark(TourTarget.Settings, a, b);
            _ = vm.Spotlight;
            _ = vm.Counter;
            _ = vm.Current;
            _ = vm.NextLabel;
            vm.Sync(true, false);
        }
        for (int i = 0; i < 100; i++) Frame();   // warm-up (static arrays, JIT)
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++) Frame();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    // ------------------------------------------------------------------ layout

    private static readonly Vector2 WinMin = new(100, 50);
    private static readonly Vector2 WinMax = new(860, 530);   // 760x480, the minimum window size
    private static readonly Vector2 Card = new(300, 120);

    private static void Inside(Vector2 pos, Vector2 size)
    {
        Assert.True(pos.X >= WinMin.X - 0.01f && pos.Y >= WinMin.Y - 0.01f, $"{pos} below min");
        Assert.True(pos.X + size.X <= WinMax.X + 0.01f && pos.Y + size.Y <= WinMax.Y + 0.01f, $"{pos}+{size} past max");
    }

    [Fact] // [AC-feature-tour-9][EDGE-feature-tour-4]
    public void PlaceCard_NoTarget_Centred()
    {
        var pos = TourLayout.PlaceCard(Card, null, WinMin, WinMax, 8);
        Assert.Equal((WinMin + WinMax) / 2 - Card / 2, pos);
    }

    [Fact] // [AC-feature-tour-9]
    public void PlaceCard_BelowElseAbove_Beside()
    {
        var top = new TourRect(new Vector2(120, 60), new Vector2(500, 160));
        Assert.Equal(new Vector2(120, 168), TourLayout.PlaceCard(Card, top, WinMin, WinMax, 8));

        // Exactly fits below (card bottom on the window edge), and exactly fits above.
        var exactBelow = new TourRect(new Vector2(120, 60), new Vector2(500, 530 - 120 - 8));
        Assert.Equal(new Vector2(120, 530 - 120), TourLayout.PlaceCard(Card, exactBelow, WinMin, WinMax, 8));
        var exactAbove = new TourRect(new Vector2(120, 50 + 120 + 8), new Vector2(500, 525));
        Assert.Equal(new Vector2(120, 50), TourLayout.PlaceCard(Card, exactAbove, WinMin, WinMax, 8));

        var bottom = new TourRect(new Vector2(120, 420), new Vector2(500, 520));
        Assert.Equal(new Vector2(120, 420 - 8 - 120), TourLayout.PlaceCard(Card, bottom, WinMin, WinMax, 8));

        var leftTall = new TourRect(new Vector2(110, 60), new Vector2(400, 520));
        var right = TourLayout.PlaceCard(Card, leftTall, WinMin, WinMax, 8);
        Assert.Equal(408, right.X);
        Inside(right, Card);

        var rightTall = new TourRect(new Vector2(560, 60), new Vector2(850, 520));
        var left = TourLayout.PlaceCard(Card, rightTall, WinMin, WinMax, 8);
        Assert.Equal(560 - 8 - 300, left.X);
        Inside(left, Card);
    }

    [Theory] // [AC-feature-tour-9][EDGE-feature-tour-5]
    [InlineData(-200, -100, 300, 200)]
    [InlineData(700, 400, 1200, 900)]
    [InlineData(50, 40, 900, 540)]
    [InlineData(600, 30, 2000, 100)]
    public void PlaceCard_AtMinimumSize_AndClampRect(float x0, float y0, float x1, float y1)
    {
        var clamped = TourLayout.Clamp(new TourRect(new Vector2(x0, y0), new Vector2(x1, y1)), WinMin, WinMax);
        Assert.NotNull(clamped);
        var c = clamped!.Value;
        Assert.True(c.Min.X >= WinMin.X && c.Min.Y >= WinMin.Y && c.Max.X <= WinMax.X && c.Max.Y <= WinMax.Y);
        Inside(TourLayout.PlaceCard(Card, c, WinMin, WinMax, 8), Card);
    }

    [Fact] // [EDGE-feature-tour-23]
    public void PlaceCard_NeverExtendsContent()
    {
        for (float x = WinMin.X; x < WinMax.X; x += 37)
        for (float y = WinMin.Y; y < WinMax.Y; y += 29)
        {
            var t = new TourRect(new Vector2(x, y), new Vector2(Math.Min(x + 200, WinMax.X), Math.Min(y + 60, WinMax.Y)));
            Inside(TourLayout.PlaceCard(Card, t, WinMin, WinMax, 8), Card);
        }
        var huge = new Vector2(2000, 1000);
        Assert.Equal(WinMin, TourLayout.PlaceCard(huge, null, WinMin, WinMax, 8));
        Assert.Equal(WinMin, TourLayout.PlaceCard(huge, new TourRect(WinMin, WinMin + new Vector2(10, 10)), WinMin, WinMax, 8));
        // A card wider than the window is sized down to the content width first.
        float width = TourLayout.CardWidth(2000, WinMin, WinMax);
        Assert.Equal(WinMax.X - WinMin.X, width);
        foreach (var t in new TourRect?[] { null, new TourRect(new Vector2(120, 60), new Vector2(500, 160)) })
        {
            var pos = TourLayout.PlaceCard(new Vector2(width, 120), t, WinMin, WinMax, 8);
            Assert.Equal(WinMin.X, pos.X);
            Inside(pos, new Vector2(width, 120));
        }
        Assert.Equal(300, TourLayout.CardWidth(300, WinMin, WinMax));
        // A card taller than the window (large font scale) is capped to the content height and stays inside.
        float height = TourLayout.CardHeight(900, WinMin, WinMax);
        Assert.Equal(WinMax.Y - WinMin.Y, height);
        Assert.Equal(120, TourLayout.CardHeight(120, WinMin, WinMax));
        Inside(TourLayout.PlaceCard(new Vector2(300, height), new TourRect(new Vector2(120, 60), new Vector2(500, 160)), WinMin, WinMax, 8), new Vector2(300, height));
    }

    [Fact] // [AC-feature-tour-9][EDGE-feature-tour-5]
    public void PlaceCard_NothingFits_HidesLeastOfTarget()
    {
        // Minimum window at a large font scale: the now-playing card fills the top, the tour card is nearly full width.
        var min = new Vector2(8, 46);
        var max = new Vector2(752, 472);
        var target = new TourRect(min, new Vector2(752, 254));
        var card = new Vector2(744, 330);
        Assert.Equal(new Vector2(8, 142), TourLayout.PlaceCard(card, target, min, max, 8));   // pushed to the bottom, not back over the target
        // The same, flipped: a target filling the bottom sends the card to the top.
        Assert.Equal(new Vector2(8, 46), TourLayout.PlaceCard(card, new TourRect(new Vector2(8, 264), max), min, max, 8));

        // A tall target down the left: the right side hides less than the clamped left fallback.
        var left = new TourRect(new Vector2(100, 50), new Vector2(500, 530));
        var pos = TourLayout.PlaceCard(new Vector2(500, 300), left, WinMin, WinMax, 8);
        Assert.Equal(360, pos.X);
        Inside(pos, new Vector2(500, 300));
        // Flipped: a tall target down the right sends the card left.
        var right = new TourRect(new Vector2(460, 50), new Vector2(860, 530));
        Assert.Equal(100, TourLayout.PlaceCard(new Vector2(500, 300), right, WinMin, WinMax, 8).X);
    }

    [Theory] // [EDGE-feature-tour-24]
    [InlineData(0, 0, 90, 40)]
    [InlineData(200, 0, 400, 49)]
    [InlineData(870, 100, 900, 200)]
    [InlineData(200, 531, 400, 700)]
    [InlineData(200, 0, 400, 50)]      // touches the top edge only
    [InlineData(860, 100, 900, 200)]   // touches the right edge only
    [InlineData(300, 200, 300, 260)]   // zero width (an empty item)
    public void Clamp_FullyOutside_ReturnsNull(float x0, float y0, float x1, float y1)
    {
        var r = TourLayout.Clamp(new TourRect(new Vector2(x0, y0), new Vector2(x1, y1)), WinMin, WinMax);
        Assert.Null(r);
        Assert.Equal((WinMin + WinMax) / 2 - Card / 2, TourLayout.PlaceCard(Card, r, WinMin, WinMax, 8));
    }

    // ------------------------------------------------------------------ controller

    [Fact] // [AC-feature-tour-3][AC-feature-tour-4][AC-feature-tour-7]
    public void MarkTourSeen_SetsFlag_SavedThrottled_SnapshotUpdates()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        int saves = r.Saves;
        Assert.False(r.Snap.TourSeen);
        r.Controller.Post(new Edit.MarkTourSeen());
        r.Update();
        Assert.True(r.Config.TourSeen);
        Assert.True(r.Snap.TourSeen);
        r.Wait(1);
        Assert.Equal(saves + 1, r.Saves);
        r.Controller.Post(new Edit.MarkTourSeen());
        r.Wait(30);
        Assert.Equal(saves + 1, r.Saves);
    }

    [Fact] // [AC-feature-tour-7]
    public void MarkTourSeen_WithinInterval_DeferredThenFlushedOnUnload()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        r.Add("a (00:01:00)");
        r.Update();
        int saves = r.Saves;
        r.Wait(1);
        r.Controller.Post(new Edit.MarkTourSeen());
        r.Wait(1);
        Assert.Equal(saves, r.Saves);
        r.Controller.FlushConfig();
        Assert.Equal(saves + 1, r.Saves);
        Assert.True(r.Config.TourSeen);
    }

    [Fact] // [EDGE-feature-tour-9]
    public void MarkTourSeen_AlreadySeen_NoDirtyNoSave()
    {
        using var r = new ControllerRig(new Configuration { TourSeen = true });
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        int saves = r.Saves;
        Assert.True(r.Snap.TourSeen);
        r.Controller.Post(new Edit.MarkTourSeen());
        r.Wait(10);
        r.Controller.FlushConfig();
        Assert.Equal(saves, r.Saves);
    }

    [Fact] // [EDGE-feature-tour-7]
    public void MarkTourSeen_HeldSaves_DoesNotLiftHold()
    {
        using var r = new ControllerRig { HoldSaves = true };
        r.Start();
        r.Controller.Post(new Edit.MarkTourSeen());
        r.Wait(10);
        r.Controller.FlushConfig();
        Assert.Equal(0, r.SaveAttempts);
        Assert.True(r.Snap.TourSeen);
        r.Add("a (00:01:00)");
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(1, r.Saves);
        Assert.True(r.Config.TourSeen);
    }

    [Fact] // [EDGE-feature-tour-20]
    public void MarkTourSeen_KeepsStatusMessage()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(new Edit.SaveQueueAs("Friday", false));
        r.Update();
        Assert.Equal("Saved 'Friday'.", r.Snap.EditMessage);
        r.Controller.Post(new Edit.MarkTourSeen());
        r.Update();
        Assert.Equal("Saved 'Friday'.", r.Snap.EditMessage);
        Assert.True(r.Snap.TourSeen);
    }

    // ------------------------------------------------------------------ settings and plugin wiring

    [Fact] // [AC-feature-tour-8][EDGE-feature-tour-17]
    public void Settings_ReplayButton_OpensFrontsAndStarts()
    {
        var settings = Src("Gui", "SettingsWindow.cs");
        // [EDGE-settings-tabs-9] The replay block sits on the Help tab.
        int helpTab = Needle.At(settings, "private void DrawHelpTab(ControllerSnapshot s)");
        Assert.True(helpTab > 0 && Needle.At(settings, "if (ImGui.Button(Strings.Tour.ReplayButton)) showTour();") > helpTab);
        // Disabled until songs load, so replay can't use up the first-run tour.
        int ready = Needle.At(settings, "bool ready = s.LibraryLoaded && s.Library.Songs.Count > 0;");
        int disabled = Needle.At(settings, "ImGui.BeginDisabled(!ready);");
        int button = Needle.At(settings, "ImGui.Button(Strings.Tour.ReplayButton)");
        Assert.True(ready > 0 && disabled > ready && button > disabled && Needle.At(settings, "ImGui.EndDisabled();", button) > button);
        Assert.Contains("ImGui.SetTooltip(Messages.TourNeedsSongs)", settings);
        var plugin = Src("Plugin.cs");
        int show = Needle.At(plugin, "private void ShowTour()");
        Assert.True(show > 0);
        var body = plugin[show..plugin.IndexOf('}', show)];
        int open = Needle.At(body, "mainWindow.IsOpen = true;");
        int front = Needle.At(body, "mainWindow.BringToFront();");
        int start = Needle.At(body, "mainWindow.StartTour();");
        Assert.True(open >= 0 && front > open && start > front, body);
        Assert.Matches(@"new SettingsWindow\([^;]*ShowTour, runtime\)", plugin);
    }

    [Fact] // [AC-feature-tour-8]
    public void Replay_DoesNotChangeSavedState()
    {
        var (vm, posts) = Make();
        vm.Start();
        vm.Next();
        vm.Back();
        Assert.Empty(posts);
    }
}
