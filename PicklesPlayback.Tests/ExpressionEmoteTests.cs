using System.Text.RegularExpressions;
using Newtonsoft.Json;
using PicklesPlayback.Emotes;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

public class ExpressionEmoteTests
{
    private const ushort Smile = 70;
    private const ushort Blush = 71;
    private const ushort StepDance = 101;
    private const ushort Bow = 7;
    private const ushort Wave = 16;
    private static readonly Cmd PlayCmd = new Cmd.Play();

    private static (uint, IReadOnlyList<string>) En(uint id, params string[] commands) => (id, commands);

    internal static readonly EmoteCatalog ExprCatalog = EmoteCatalog.Build(
        new[]
        {
            new EmoteRow(Smile, "Smile", "/smile", 3), new EmoteRow(Blush, "Blush", "/blush", 3),
            new EmoteRow(StepDance, "Step Dance", "/stepdance", 2, LoopTimelineId: 1101), new EmoteRow(Bow, "Bow", "/bow", 1), new EmoteRow(Wave, "Wave", "/wave", 1),
        },
        new[] { En(Smile, "/smile"), En(Blush, "/blush"), En(StepDance, "/stepdance"), En(Bow, "/bow"), En(Wave, "/wave") });

    private static string Line(ushort id, string reason) => $"[Pickles] Expression {id} skipped: {reason}.";

    // ---------------------------------------------------------------- scheduler rig

    private sealed class Sched
    {
        public readonly FakeEmotePlayer Player = new();
        public readonly FakeClock Clock = new();
        public readonly FakeGameState Game = new();
        public readonly FakeLog Log = new();
        public readonly Configuration Config = new();
        public readonly EmoteGuard Guard;
        public readonly ExpressionEmote Emote;

        public Sched(IEmotePlayer? player = null, EmoteCatalog? catalog = null)
        {
            var p = player ?? Player;
            Guard = new EmoteGuard(p, Log);
            Emote = new ExpressionEmote(p, catalog ?? ExprCatalog, Clock, Game, Log, Guard);
        }

        public void Run(double seconds, bool hold = false, double step = 0.1)
        {
            for (double t = 0; t < seconds - 1e-9; t += step)
            {
                Clock.Advance(Math.Min(step, seconds - t));
                Emote.Tick(songPlaying: true, holdForDance: hold);
            }
        }

        public IEnumerable<string> Debug => Log.Lines.Where(l => l.Level is "Debug" or "Info").Select(l => l.Text);
    }

    [Fact] // [AC-expression-emote-1]
    public void Sched_RunsAtSettle_Once()
    {
        var s = new Sched();
        s.Emote.OnSongStarted(s.Config);
        s.Run(0.9);
        Assert.Empty(s.Player.Played);
        s.Run(0.2);
        Assert.Equal(new[] { Smile }, s.Player.Played);
        s.Run(5);
        Assert.Single(s.Player.Played);
    }

    [Fact] // [AC-expression-emote-6][EDGE-expression-emote-13]
    public void Sched_NotUnlocked_NoCanPlayNoPlay_OneLine()
    {
        var s = new Sched();
        s.Player.Unlocked = false;
        s.Emote.OnSongStarted(s.Config);
        s.Run(5);
        Assert.Equal(0, s.Player.CanPlayCalls + s.Player.PlayCalls);
        Assert.Single(s.Debug, l => l == "[Pickles] Expression 70 skipped: not unlocked.");
    }

    [Fact] // [AC-expression-emote-6][EDGE-expression-emote-14]
    public void Sched_Blocked_RetriesThenRunsBefore3s()
    {
        var s = new Sched();
        s.Player.CanRun = false;
        s.Emote.OnSongStarted(s.Config);
        s.Run(2.5);
        Assert.Empty(s.Player.Played);
        s.Player.CanRun = true;
        s.Run(0.2);
        Assert.Equal(new[] { Smile }, s.Player.Played);
    }

    [Fact] // [AC-expression-emote-6][EDGE-expression-emote-14]
    public void Sched_BlockedAtGiveUp_OneLine_NoLaterCalls()
    {
        var s = new Sched();
        s.Player.CanRun = false;
        s.Emote.OnSongStarted(s.Config);
        s.Run(2.9);
        Assert.True(s.Emote.Pending);
        s.Run(0.15);
        Assert.False(s.Emote.Pending);
        Assert.Single(s.Debug, l => l == Line(Smile, "couldn't run in time"));
        int calls = s.Player.Calls;
        s.Run(5);
        Assert.Equal(calls, s.Player.Calls);
    }

    [Fact] // [AC-expression-emote-6][EDGE-expression-emote-15]
    public void Sched_PlayFalse_OnePlay_DidNotStartLine()
    {
        var s = new Sched();
        s.Player.PlayResult = false;
        s.Emote.OnSongStarted(s.Config);
        s.Run(5);
        Assert.Equal(1, s.Player.PlayCalls);
        Assert.Single(s.Debug, l => l == Line(Smile, "didn't start"));
    }

    [Fact] // [AC-expression-emote-6][EDGE-expression-emote-3]
    public void Sched_PlayerAbsent_NoCalls_DroppedAt3s_NoCharacter()
    {
        var s = new Sched();
        s.Game.PlayerPresent = false;
        s.Emote.OnSongStarted(s.Config);
        s.Run(2.9);
        Assert.True(s.Emote.Pending);
        s.Run(0.15);
        Assert.False(s.Emote.Pending);
        Assert.Equal(0, s.Player.Calls);
        Assert.Contains("[Pickles] Expression 70 skipped: no character.", s.Debug);
    }

    [Fact] // [AC-expression-emote-4][EDGE-expression-emote-18]
    public void Sched_HoldForDance_NeverGivesUpWhileHeld_TwoSecondsAfterClear()
    {
        // Held until 2.9 s, then runs on the next frame.
        var a = new Sched();
        a.Emote.OnSongStarted(a.Config);
        a.Run(2.9, hold: true);
        Assert.Equal(0, a.Player.Calls);
        Assert.Empty(a.Debug);
        a.Run(0.1);
        Assert.Equal(new[] { Smile }, a.Player.Played);

        // Held until 2.9 s and blocked: gives up 2 s after the hold cleared, not at 3 s.
        var b = new Sched();
        b.Player.CanRun = false;
        b.Emote.OnSongStarted(b.Config);
        b.Run(2.9, hold: true);
        b.Run(1.85);
        Assert.True(b.Emote.Pending);
        b.Run(0.3);
        Assert.False(b.Emote.Pending);
        Assert.Single(b.Debug, l => l == Line(Smile, "couldn't run in time"));

        // Hold clears at 0.3 s: the deadline is still 3 s after the redraw, not 2.3 s.
        var c = new Sched();
        c.Player.CanRun = false;
        c.Emote.OnSongStarted(c.Config);
        c.Run(0.3, hold: true);
        c.Run(2.5);   // 2.8 s
        Assert.True(c.Emote.Pending);
        c.Player.CanRun = true;
        c.Run(0.1);
        Assert.Equal(new[] { Smile }, c.Player.Played);

        var d = new Sched();
        d.Player.CanRun = false;
        d.Emote.OnSongStarted(d.Config);
        d.Run(0.3, hold: true);
        d.Run(2.6);   // 2.9 s
        Assert.True(d.Emote.Pending);
        d.Run(0.2);
        Assert.False(d.Emote.Pending);
        Assert.Single(d.Debug, l => l == Line(Smile, "couldn't run in time"));
    }

    [Theory] // [EDGE-expression-emote-19]
    [InlineData("IsUnlocked")]
    [InlineData("CanPlay")]
    [InlineData("Play")]
    public void Sched_QuietFailure_DropsSilently_NoReasonLine(string member)
    {
        var quiet = new QuietFailPlayer { FailOn = member };
        var s = new Sched(quiet);
        s.Emote.OnSongStarted(s.Config);
        s.Run(5);
        Assert.False(s.Emote.Pending);
        Assert.DoesNotContain(s.Debug, l => l.Contains("Expression"));
        int calls = quiet.Calls;
        s.Emote.OnSongStarted(s.Config);
        s.Run(5);
        s.Emote.Refresh(true, true, s.Config);
        Assert.Equal(calls, quiet.Calls);
    }

    /// <summary>Like GameEmotePlayer: a failing call returns false and turns itself off, without throwing.</summary>
    private sealed class QuietFailPlayer : IEmotePlayer
    {
        public int Calls;
        public string FailOn = "";
        public bool Available { get; private set; } = true;
        private bool Answer(string member, bool ok)
        {
            Calls++;
            if (member != FailOn) return ok;
            Available = false;
            return false;
        }
        public bool IsUnlocked(ushort id) => Answer(nameof(IsUnlocked), true);
        public bool CanPlay(ushort id) => Answer(nameof(CanPlay), true);
        public bool Play(ushort id) => Answer(nameof(Play), true);
        public bool IsDoing(ushort id) => Answer(nameof(IsDoing), true);
        public bool StopIfDoing(ushort id) => Answer(nameof(StopIfDoing), false);
        public bool HasMovedOn(ushort id) => Answer(nameof(HasMovedOn), false);
        public bool RestartLoop(ushort emoteId, ushort loopTimelineId) => Answer(nameof(RestartLoop), true);
    }

    [Fact] // [AC-expression-emote-6]
    public void Expression_DebugLines_IdsOnly_NoChat()
    {
        var lines = new List<string>();
        foreach (var setup in new Action<Sched>[] { s => s.Player.Unlocked = false, s => s.Player.CanRun = false, s => s.Player.PlayResult = false, s => s.Game.PlayerPresent = false })
        {
            var s = new Sched();
            setup(s);
            s.Emote.OnSongStarted(s.Config);
            s.Run(5);
            lines.AddRange(s.Debug);
        }
        var pattern = new Regex(@"^\[Pickles\] Expression \d+ skipped: (not unlocked|couldn't run in time|no character|didn't start)\.$");
        Assert.Equal(4, lines.Count);
        Assert.All(lines, l => Assert.Matches(pattern, l));
        Assert.All(lines, l => Assert.DoesNotContain("Smile", l));
    }

    // ---------------------------------------------------------------- catalog

    [Fact] // [AC-expression-emote-2]
    public void Catalog_ExpressionChoices_OnlyCategory3_DefaultSmileByEnglish()
    {
        Assert.Equal(new ushort[] { Blush, Smile }, ExprCatalog.ExpressionChoices.Select(c => c.Id));
        Assert.Equal(Smile, ExprCatalog.ExpressionDefaultId);
        Assert.Equal("Smile", ExprCatalog.EffectiveExpression(0)!.Name);
        Assert.Equal("Blush", ExprCatalog.EffectiveExpression(Blush)!.Name);
        Assert.Null(ExprCatalog.EffectiveExpression(StepDance));
        Assert.Null(ExprCatalog.EffectiveExpression(4242));
        Assert.True(ExprCatalog.IsExpression(Smile));
        Assert.False(ExprCatalog.IsExpression(StepDance));
        Assert.Equal("Smile", ExprCatalog.Find(Smile)!.Name);
    }

    [Fact] // [AC-expression-emote-2]
    public void Catalog_SmileDefault_OnlyAmongExpressions()
    {
        var c = EmoteCatalog.Build(new[] { new EmoteRow(70, "Smile", "/smile", 1), new EmoteRow(71, "Blush", "/blush", 3) },
                                   new[] { En(70, "/smile"), En(71, "/blush") });
        Assert.Null(c.ExpressionDefaultId);
        Assert.Null(c.EffectiveExpression(0));
    }

    [Fact] // [AC-expression-emote-11]
    public void Catalog_PlayAndStopLists_ExcludeExpressions_DefaultsAmongNonExpressions()
    {
        Assert.Equal(new ushort[] { Bow, StepDance, Wave }.OrderBy(i => i), ExprCatalog.Choices.Select(c => c.Id).OrderBy(i => i));
        Assert.Null(ExprCatalog.Effective(Smile));
        Assert.Null(ExprCatalog.EffectiveStop(Smile));
        Assert.Equal(StepDance, ExprCatalog.DefaultId);
        Assert.Equal(Bow, ExprCatalog.StopDefaultId);
        var c = EmoteCatalog.Build(new[] { new EmoteRow(101, "Step Dance", "/stepdance", 3), new EmoteRow(7, "Bow", "/bow", 3) },
                                   new[] { En(101, "/stepdance"), En(7, "/bow") });
        Assert.Null(c.DefaultId);
        Assert.Null(c.StopDefaultId);
        Assert.Equal(4, FakeEmotePlayer.Catalog.Choices.Count);   // no category data: every row stays
        Assert.Empty(FakeEmotePlayer.Catalog.ExpressionChoices);
    }

    // ---------------------------------------------------------------- engine

    [Fact] // [AC-expression-emote-1]
    public void Engine_TakeSongStart_TrueOncePerSongRedraw_FalseOnSilence()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Engine.ApplyFrame(new[] { PlayCmd });
        r.Engine.Tick();
        Assert.False(r.Engine.TakeSongStart());   // selected, not redrawn
        r.Frame();
        Assert.True(r.Engine.TakeSongStart());
        Assert.False(r.Engine.TakeSongStart());
        r.Frame(new Cmd.Next());
        r.Frame();
        Assert.True(r.Engine.TakeSongStart());
        int starts = 0;
        for (int i = 0; i < 260; i++) { r.Clock.Advance(0.25); r.Frame(); if (r.Engine.TakeSongStart()) starts++; }   // autoplay to c
        Assert.Equal(1, starts);
        r.Frame(new Cmd.Stop());
        starts = 0;
        for (int i = 0; i < 8; i++) { r.Clock.Advance(0.25); r.Frame(); if (r.Engine.TakeSongStart()) starts++; }
        Assert.Equal(0, starts);   // the silence redraw
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    // ---------------------------------------------------------------- controller

    private static ControllerRig Rig(Action<ControllerRig>? setup = null)
    {
        var r = new ControllerRig();
        r.Emotes = ExprCatalog;
        setup?.Invoke(r);
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Update();
        return r;
    }

    private static int Smiles(ControllerRig r) => r.Emote.Played.Count(id => id == Smile);
    private static IEnumerable<string> Debug(ControllerRig r) => r.Log.Lines.Where(l => l.Level is "Debug" or "Info").Select(l => l.Text);

    /// <summary>Posts a song switch, runs to its redraw, then checks no Smile at +0.9 s and one more by +1.1 s.</summary>
    private static void SwitchAndExpectSmile(ControllerRig r, Cmd cmd)
    {
        int smiles = Smiles(r), redraws = r.Pen.Redraws;
        r.Controller.Post(cmd);
        r.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(0.75);
        Assert.Equal(smiles, Smiles(r));
        r.Wait(0.5);
        Assert.Equal(smiles + 1, Smiles(r));
    }

    [Fact] // [AC-expression-emote-1]
    public void Controller_EverySongStartRedraw_SmileOnceAfter1s()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        SwitchAndExpectSmile(r, PlayCmd);
        SwitchAndExpectSmile(r, new Cmd.Next());
        SwitchAndExpectSmile(r, new Cmd.Previous());
        SwitchAndExpectSmile(r, new Cmd.Play(r.Snap.Queue[2].EntryId));
        r.Controller.Post(new Cmd.Play(r.Snap.Queue[0].EntryId));
        r.Wait(3);
        int smiles = Smiles(r), redraws = r.Pen.Redraws;
        Assert.Equal(redraws, smiles);
        r.Wait(62);   // a ends; autoplay to b after the delay and its redraw
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(smiles + 1, Smiles(r));
        Assert.Equal(Smiles(r), r.Pen.Redraws);   // one per song-start redraw, all of them so far were song starts
    }

    [Fact] // [AC-expression-emote-1][EDGE-expression-emote-5]
    public void Controller_StopRedraw_NoExpression()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Wait(4);
        Assert.Equal(1, Smiles(r));
        r.Controller.Post(new Cmd.Stop());
        r.Wait(5);
        Assert.Equal(1, Smiles(r));
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Wait(0.5);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(5);
        Assert.Equal(1, Smiles(r));   // no Smile for the song stopped during its wait
    }

    [Fact] // [AC-expression-emote-1][EDGE-expression-emote-6]
    public void Controller_QueueRanOut_SilenceRedraw_NoExpression()
    {
        using var r = new ControllerRig();
        r.Emotes = ExprCatalog;
        r.Config.PlayEmoteEnabled = false;
        r.Start();
        r.Add("a (00:01:00)");
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Equal(1, Smiles(r));
        r.Wait(65);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Equal(1, Smiles(r));
    }

    [Fact] // [AC-expression-emote-2]
    public void ViewModel_PickExpression_PostsId_ClearsFilter_ToggleFlips()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        vm.ExpressionFilter = "bl";
        vm.PickExpression(Blush);
        vm.ToggleExpression(ControllerSnapshot.Initial);
        Assert.Equal(new EditCommand[] { new Edit.SetExpressionEmoteId(Blush), new Edit.SetExpressionEmoteEnabled(false) }, posted);
        Assert.Equal("", vm.ExpressionFilter);
    }

    [Fact] // [AC-expression-emote-2]
    public void Controller_PickBlush_Saved_NextSongStartUsesBlush()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        int saves = r.Saves;
        r.Controller.Post(new Edit.SetExpressionEmoteId(Blush));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 1);
        Assert.Equal(Blush, r.Config.ExpressionEmoteId);
        Assert.True(r.Saves > saves);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Equal(new[] { Blush }, r.Emote.Played);
    }

    [Fact] // [AC-expression-emote-2]
    public void Controller_ExpressionView_ChoicesAreExpressionsOnly()
    {
        using var r = Rig();
        Assert.Equal(new ushort[] { Blush, Smile }, r.Snap.ExpressionEmote!.Choices.Select(c => c.Id));
        Assert.Equal("Smile", r.Snap.ExpressionEmote.Effective!.Name);
        Assert.DoesNotContain(r.Snap.PlayEmote!.Choices, c => c.Id is Smile or Blush);
        Assert.DoesNotContain(r.Snap.StopEmote!.Choices, c => c.Id is Smile or Blush);
    }

    private static string WindowSource() => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "SettingsWindow.cs")).Replace("\r\n", "\n");   // CI checks files out with CRLF
    private static string ControllerSource() => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Playback", "PlaybackController.cs"));

    [Fact] // [AC-expression-emote-2][AC-expression-emote-8]
    public void SettingsWindow_ExpressionSection_Wired()
    {
        var src = WindowSource();
        foreach (var s in new[] { "Shiny.SectionHeading(p, Strings.Settings.HeadExpression)", "Strings.Settings.ExpressionEmoteCheck", "Messages.ExpressionEmoteHelp",
                                  "SettingsViewModel.ExpressionHints(", "vm.PickExpression", "vm.ToggleExpression(s)", "DrawExpression(s);" })
            Assert.Contains(s, src);
        // [AC-settings-tabs-2] On the Character tab, after On Stop, and drawn only there.
        string tab = src[Needle.At(src, "private void DrawCharacterTab(")..];
        tab = tab[..tab.IndexOf("\n    }\n", StringComparison.Ordinal)];
        int stop = Needle.At(tab, "DrawOnStop(s);");
        int expr = Needle.At(tab, "DrawExpression(s);");
        Assert.True(stop > 0 && stop < expr);
        Assert.Single(Regex.Matches(src, @"DrawExpression\(s\);"));
        Assert.True(Needle.At(src, "private void DrawExpression(") < Needle.At(src, "public override void Draw()"));
        Assert.Contains("vm.ToggleExpression(s);\n        Shiny.HelpMarker(p, Messages.ExpressionEmoteHelp);", src);   // [AC-settings-tabs-4]
    }

    [Fact] // [EDGE-expression-emote-21]
    public void SettingsWindow_ThreePickers_SixUniqueIds()
    {
        // The combo ids live in the derived holder fields (###emote, ###stopemote, ###expressionemote); the search boxes keep theirs.
        var src = WindowSource();
        var refs = new[] { "Strings.Settings.EmoteCombo", "\"##emotesearch\"", "Strings.Settings.StopEmoteCombo", "\"##stopemotesearch\"",
                           "Strings.Settings.ExpressionCombo", "\"##expressionsearch\"" };
        foreach (var r in refs) Assert.Single(Regex.Matches(src, Regex.Escape(r) + @"(?![A-Za-z])"));
        var ids = new[] { IdOf(Strings.Settings.EmoteCombo), "##emotesearch", IdOf(Strings.Settings.StopEmoteCombo), "##stopemotesearch",
                          IdOf(Strings.Settings.ExpressionCombo), "##expressionsearch" };
        Assert.Equal(new[] { "###emote", "###stopemote", "###expressionemote" }, new[] { ids[0], ids[2], ids[4] });
        Assert.Equal(6, ids.Distinct().Count());
        Assert.Contains("DrawEmoteCombo(Strings.Settings.ExpressionCombo, \"##expressionsearch\"", src);
    }

    private static string IdOf(string label) => label[label.IndexOf("###", StringComparison.Ordinal)..];

    [Fact] // [AC-expression-emote-3]
    public void Controller_Expression_NeverRedraws()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Update(2);
        Assert.Equal(1, r.Pen.Redraws);
        r.Wait(5);
        Assert.Equal(1, Smiles(r));
        Assert.Equal(1, r.Pen.Redraws);
        int plays = r.Emote.PlayCalls;
        r.Controller.Post(new Edit.SetExpressionEmoteEnabled(false));
        r.Update();
        r.Controller.Post(new Edit.SetExpressionEmoteEnabled(true));
        r.Controller.Post(new Edit.SetExpressionEmoteId(Blush));
        r.Wait(3);
        Assert.Equal(1, r.Pen.Redraws);
        Assert.Equal(plays, r.Emote.PlayCalls);
    }

    [Fact] // [AC-expression-emote-3]
    public void ExpressionEmote_Source_HasNoPenumbraOrRedraw()
    {
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Emotes", "ExpressionEmote.cs"));
        Assert.DoesNotContain("Redraw", src);
        Assert.DoesNotContain("Penumbra", src);
        var ctrl = ControllerSource();
        int from = ctrl.IndexOf("case EditCommand.SetExpressionEmoteEnabled", StringComparison.Ordinal);
        int to = ctrl.IndexOf("case EditCommand.SetSongMods", from, StringComparison.Ordinal);
        Assert.True(from > 0 && to > from);
        Assert.DoesNotContain("Redraw", ctrl[from..to]);
        Assert.DoesNotContain("Engine.", ctrl[from..to]);
    }

    [Fact] // [AC-expression-emote-4][EDGE-expression-emote-18]
    public void Controller_PlayFromStop_DanceFirst_ExpressionNextFrameOrLater()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        var frames = new List<int>();
        int seen = 0;
        for (int f = 0; f < 40; f++)
        {
            r.Clock.Advance(0.1);
            r.Update();
            while (r.Emote.Played.Count > seen) { frames.Add(f); seen++; }
        }
        Assert.Equal(new[] { StepDance, Smile }, r.Emote.Played);
        Assert.True(frames[1] > frames[0]);
    }

    [Fact] // [AC-expression-emote-4]
    public void Controller_ExpressionDuringDance_StopStillBows()
    {
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Equal(new[] { StepDance, Smile }, r.Emote.Played);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(new[] { StepDance, Smile, Smile }, r.Emote.Played);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Equal(new[] { StepDance, Smile, Smile, Bow }, r.Emote.Played);
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
    }

    [Fact] // [AC-expression-emote-5][EDGE-expression-emote-1]
    public void Controller_RapidNext_OneSmileAfterLastRedraw()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        int smiles = Smiles(r);
        for (int i = 0; i < 4; i++)
        {
            r.Controller.Post(i % 2 == 0 ? new Cmd.Next() : new Cmd.Previous());
            r.Update(2);   // switched and redrawn
            r.Clock.Advance(0.1);
        }
        r.Wait(0.75);
        Assert.Equal(smiles, Smiles(r));
        r.Wait(0.5);
        Assert.Equal(smiles + 1, Smiles(r));
        r.Wait(3);
        Assert.Equal(smiles + 1, Smiles(r));
    }

    [Fact] // [AC-expression-emote-7]
    public void Controller_Unticked_NoExpression_NoExpressionGameCalls()
    {
        using var r = Rig(x => { x.Config.ExpressionEmoteEnabled = false; x.Config.PlayEmoteEnabled = false; });
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        r.Controller.Post(new Cmd.Previous());
        r.Wait(3);
        Assert.Equal(0, Smiles(r));
        Assert.DoesNotContain(Smile, r.Emote.UnlockIds);
        Assert.DoesNotContain(Smile, r.Emote.CanPlayIds);
    }

    [Fact] // [AC-expression-emote-7]
    public void Config_OldJsonWithoutFields_ReadsOnAndDefault_RoundTrips()
    {
        var c = JsonConvert.DeserializeObject<Configuration>("{\"Version\":1,\"StopEmoteEnabled\":false}")!;
        Assert.True(c.ExpressionEmoteEnabled);
        Assert.Equal(0, c.ExpressionEmoteId);
        var back = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(new Configuration { ExpressionEmoteEnabled = false, ExpressionEmoteId = 71 }))!;
        Assert.False(back.ExpressionEmoteEnabled);
        Assert.Equal(71, back.ExpressionEmoteId);
        foreach (int bad in new[] { 70000, -1 })
        {
            var x = new Configuration { ExpressionEmoteId = bad };
            x.Clamp();
            Assert.Equal(0, x.ExpressionEmoteId);
        }
    }

    private static PlayEmoteView ExprView(int id = 0, bool enabled = true, bool? unlocked = null, EmoteCatalog? catalog = null, bool off = false)
    {
        var c = catalog ?? ExprCatalog;
        return new PlayEmoteView(enabled, id, c.EffectiveExpression(id), c.ExpressionChoices, c.Loaded,
                                 c.Loaded && id == 0 && c.ExpressionDefaultId == null && c.ExpressionChoices.Count > 0, unlocked, off,
                                 WrongList: id != 0 && c.Find(id) != null && !c.IsExpression(id));
    }

    [Fact] // [AC-expression-emote-8]
    public void ExpressionHints_AllCases_InOrder()
    {
        var noSmile = EmoteCatalog.Build(new[] { new EmoteRow(71, "Blush", "/blush", 3) }, new[] { En(71, "/blush") });
        Assert.Empty(SettingsViewModel.ExpressionHints(ExprView(enabled: false, unlocked: false)));
        Assert.Equal(new[] { Messages.EmotesOff }, SettingsViewModel.ExpressionHints(ExprView(unlocked: false, off: true)));
        Assert.Equal(new[] { Messages.EmoteListUnreadable }, SettingsViewModel.ExpressionHints(ExprView(catalog: EmoteCatalog.Empty)));
        Assert.Equal(new[] { Messages.ExpressionNoneFound }, SettingsViewModel.ExpressionHints(ExprView(catalog: FakeEmotePlayer.Catalog)));
        Assert.Equal(new[] { Messages.ExpressionDefaultMissing }, SettingsViewModel.ExpressionHints(ExprView(catalog: noSmile)));
        Assert.Equal(new[] { Messages.ExpressionNotExpression(101) }, SettingsViewModel.ExpressionHints(ExprView(101)));
        Assert.Equal(new[] { Messages.EmoteNotInGame(4242) }, SettingsViewModel.ExpressionHints(ExprView(4242)));
        Assert.Equal(new[] { Messages.ExpressionNotUnlocked }, SettingsViewModel.ExpressionHints(ExprView(unlocked: false)));
        Assert.Empty(SettingsViewModel.ExpressionHints(ExprView(unlocked: true)));
    }

    [Fact] // [EDGE-expression-emote-20]
    public void ExpressionHints_ListUnreadable_Only() =>
        Assert.Equal(new[] { Messages.EmoteListUnreadable }, SettingsViewModel.ExpressionHints(ExprView(unlocked: false, catalog: EmoteCatalog.Empty)));

    [Fact] // [AC-expression-emote-8]
    public void Controller_ExpressionView_UnlockRefreshed_NotAskedWhileOff()
    {
        using var r = Rig(x => x.Emote.UnlockedFor = id => id != Smile);
        Assert.False(r.Snap.ExpressionEmote!.Unlocked);
        Assert.Contains(Smile, r.Emote.UnlockIds);
        r.Controller.Post(new Edit.SetExpressionEmoteId(Blush));
        r.Update(2);
        Assert.True(r.Snap.ExpressionEmote!.Unlocked);
        r.Controller.Post(new Edit.SetExpressionEmoteEnabled(false));
        r.Update();
        r.Emote.UnlockIds.Clear();
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        Assert.DoesNotContain(Blush, r.Emote.UnlockIds);
    }

    [Fact] // [AC-expression-emote-9][EDGE-expression-emote-12]
    public void Controller_ExpressionThrow_TurnsOffAllEmotes_OneWarning()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Emote.ThrowOn = "CanPlay";
        r.Controller.Post(PlayCmd);
        r.Wait(2);
        Assert.Equal(new[] { Smile }, r.Emote.CanPlayIds);
        Assert.True(r.Snap.PlayEmote!.EmotesOff);
        Assert.True(r.Snap.StopEmote!.EmotesOff);
        Assert.True(r.Snap.ExpressionEmote!.EmotesOff);
        Assert.Single(r.Log.Lines, l => l.Level == "Warning");
        int calls = r.Emote.Calls;
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(calls, r.Emote.Calls);
    }

    [Fact] // [AC-expression-emote-9][EDGE-expression-emote-12]
    public void Controller_GuardOffBeforeSongStart_NothingArmed()
    {
        using var r = Rig(x => x.Emote.Available = false);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(0, r.Emote.Calls);
        Assert.Contains(Messages.EmotesOff, SettingsViewModel.ExpressionHints(r.Snap.ExpressionEmote!));
    }

    [Fact] // [AC-expression-emote-10]
    public void Readme_Help_Tour_DescribeExpression()
    {
        var dir = new DirectoryInfo(PlayEmoteTests.SourceRoot()).Parent!.FullName;
        var readme = Regex.Replace(File.ReadAllText(Path.Combine(dir, "README.md")), @"\s+", " ");
        foreach (var s in new[] { "Expression", "Smile by default", "after every song start", "after the On Play emote", "needs no redraw", "picked under Expression only" })
            Assert.Contains(s, readme);
        Assert.Equal("About a second after each song starts, since the redraw clears your expression. It's a normal emote: people near you see it and its chat text. Skipped if it can't run.", Messages.ExpressionEmoteHelp);   // [AC-settings-tabs-5]
        Assert.Contains("the expression after each song starts", Messages.TourSettingsBody);
    }

    [Fact] // [AC-expression-emote-11][EDGE-expression-emote-23]
    public void Controller_OnPlayIdIsExpression_NoEmote_Hint()
    {
        using var r = Rig(x => { x.Config.PlayEmoteId = Smile; x.Config.ExpressionEmoteEnabled = false; });
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
        Assert.True(r.Snap.PlayEmote!.WrongList);
        Assert.Contains(Messages.EmoteIsExpression(Smile), SettingsViewModel.EmoteHints(r.Snap.PlayEmote));
        Assert.DoesNotContain(r.Snap.PlayEmote.Choices, c => c.Id == Smile);
    }

    [Fact] // [AC-expression-emote-11][EDGE-expression-emote-23]
    public void Controller_OnStopIdIsExpression_LocalStop_Hint()
    {
        using var r = Rig(x => x.Config.StopEmoteId = Smile);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        int smiles = Smiles(r);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { StepDance }, r.Emote.Stopped);
        r.Wait(3);
        Assert.Equal(smiles, Smiles(r));
        Assert.Contains(Messages.EmoteIsExpression(Smile), SettingsViewModel.StopEmoteHints(r.Snap.StopEmote!));
    }

    [Fact] // [AC-expression-emote-11]
    public void EmoteHints_StopEmoteHints_WrongList_IsExpressionMessage()
    {
        var c = ExprCatalog;
        var play = new PlayEmoteView(true, Smile, c.Effective(Smile), c.Choices, true, false, false, WrongList: true);
        Assert.Equal(new[] { Messages.EmoteIsExpression(Smile), Messages.EmoteNotUnlocked }, SettingsViewModel.EmoteHints(play));
        var stop = play with { Unlocked = null };
        Assert.Equal(new[] { Messages.EmoteIsExpression(Smile) }, SettingsViewModel.StopEmoteHints(stop));
    }

    [Fact] // [AC-expression-emote-11][EDGE-expression-emote-23]
    public void EmotePreview_WrongList_PerPicker()
    {
        var c = ExprCatalog;
        var play = new PlayEmoteView(true, Smile, null, c.Choices, true, false, null, WrongList: true);
        Assert.Equal("Emote #70 (an expression)", SettingsViewModel.EmotePreview(play));
        using (var r = Rig(x => x.Config.StopEmoteId = Smile))   // the real On Stop view
            Assert.Equal("Emote #70 (an expression)", SettingsViewModel.EmotePreview(r.Snap.StopEmote!));
        Assert.Equal("Emote #101 (not an expression)", SettingsViewModel.EmotePreview(ExprView(101), expressionList: true));
        Assert.Equal("Unknown emote #4242", SettingsViewModel.EmotePreview(ExprView(4242), expressionList: true));
        Assert.Equal("Smile (/smile)", SettingsViewModel.EmotePreview(ExprView(), expressionList: true));
        var noSmile = EmoteCatalog.Build(new[] { new EmoteRow(71, "Blush", "/blush", 3) }, new[] { En(71, "/blush") });
        Assert.Equal("Choose an expression", SettingsViewModel.EmotePreview(ExprView(catalog: noSmile), expressionList: true));
        Assert.Equal("Choose an emote", SettingsViewModel.EmotePreview(ExprView(catalog: noSmile)));
    }

    [Fact] // [EDGE-expression-emote-2]
    public void Controller_HeldRedraw_AnchorIsActualRedraw()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        int smiles = Smiles(r), redraws = r.Pen.Redraws;
        r.Game.PlayerPresent = false;
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(smiles, Smiles(r));
        r.Game.PlayerPresent = true;
        r.Update();
        if (r.Pen.Redraws == redraws) r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Wait(0.75);
        Assert.Equal(smiles, Smiles(r));
        r.Wait(0.5);
        Assert.Equal(smiles + 1, Smiles(r));
    }

    [Fact] // [EDGE-expression-emote-4]
    public void Controller_ZoneChangeDuringWait_Dropped_NoCalls()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Wait(0.5);
        r.Game.PlayerPresent = false;
        r.Wait(1);
        Assert.Equal(PlaybackState.Interrupted, r.Snap.Playback.State);
        r.Game.PlayerPresent = true;
        r.Wait(4);
        Assert.Equal(0, Smiles(r));
        Assert.DoesNotContain(Smile, r.Emote.CanPlayIds);
        SwitchAndExpectSmile(r, PlayCmd);
    }

    [Fact] // [EDGE-expression-emote-7]
    public void Controller_DisposeDuringWait_NoGameCall()
    {
        var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Wait(0.5);
        int calls = r.Emote.Calls;
        r.Controller.FlushConfig();
        r.Controller.Dispose();
        r.Dispose();
        Assert.Equal(calls, r.Emote.Calls);
        var src = ControllerSource();
        int dispose = src.IndexOf("public void Dispose()", StringComparison.Ordinal);
        Assert.Contains("expressionEmote.Cancel();", src[dispose..(dispose + 200)]);
    }

    [Fact] // [EDGE-expression-emote-8]
    public void Controller_NoExpressionsCategory_NothingRuns_HintNoneFound()
    {
        using var r = Rig(x => { x.Emotes = FakeEmotePlayer.Catalog; x.Config.PlayEmoteEnabled = false; });
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
        Assert.Equal(new[] { Messages.ExpressionNoneFound }, SettingsViewModel.ExpressionHints(r.Snap.ExpressionEmote!));
        Assert.Equal(4, r.Snap.PlayEmote!.Choices.Count);
    }

    [Fact] // [EDGE-expression-emote-9]
    public void Controller_NoSmile_NothingAtDefault_HintMissing_BlushWorks()
    {
        var noSmile = EmoteCatalog.Build(new[] { new EmoteRow(71, "Blush", "/blush", 3), new EmoteRow(101, "Step Dance", "/stepdance", 2) },
                                         new[] { En(71, "/blush"), En(101, "/stepdance") });
        using var r = Rig(x => { x.Emotes = noSmile; x.Config.PlayEmoteEnabled = false; });
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
        Assert.Equal(new[] { Messages.ExpressionDefaultMissing }, SettingsViewModel.ExpressionHints(r.Snap.ExpressionEmote!));
        r.Controller.Post(new Edit.SetExpressionEmoteId(Blush));
        SwitchAndExpectBlush(r);
    }

    private static void SwitchAndExpectBlush(ControllerRig r)
    {
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(new[] { Blush }, r.Emote.Played);
    }

    [Fact] // [EDGE-expression-emote-10]
    public void Controller_HandEditedNonExpressionId_NothingRuns_HintNotExpression()
    {
        using var r = Rig(x => { x.Config.ExpressionEmoteId = StepDance; x.Config.PlayEmoteEnabled = false; });
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
        Assert.Equal(new[] { Messages.ExpressionNotExpression(StepDance) }, SettingsViewModel.ExpressionHints(r.Snap.ExpressionEmote!));
    }

    [Fact] // [EDGE-expression-emote-11]
    public void Controller_UnknownId_NothingRuns_HintNotInGame()
    {
        using var r = Rig(x => { x.Config.ExpressionEmoteId = 4242; x.Config.PlayEmoteEnabled = false; });
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Empty(r.Emote.Played);
        Assert.Equal(4242, r.Config.ExpressionEmoteId);
        Assert.Equal(new[] { Messages.EmoteNotInGame(4242) }, SettingsViewModel.ExpressionHints(r.Snap.ExpressionEmote!));
    }

    [Fact] // [EDGE-expression-emote-16]
    public void Controller_UntickDuringWait_Cancels_RetickWaitsForNextSong()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Wait(0.5);
        r.Controller.Post(new Edit.SetExpressionEmoteEnabled(false));
        r.Update();
        r.Controller.Post(new Edit.SetExpressionEmoteEnabled(true));
        r.Wait(3);
        Assert.Equal(0, Smiles(r));
        Assert.DoesNotContain(Smile, r.Emote.CanPlayIds);
        SwitchAndExpectSmile(r, new Cmd.Next());
    }

    [Fact] // [EDGE-expression-emote-17]
    public void Controller_PickDuringWait_PendingKeepsOldId_NextSongNewId()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Controller.Post(PlayCmd);
        r.Update(2);
        r.Wait(0.5);
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Edit.SetExpressionEmoteId(Blush));
        r.Wait(1);
        Assert.Equal(new[] { Smile }, r.Emote.Played);
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(new[] { Smile, Blush }, r.Emote.Played);
    }

    [Fact] // [EDGE-expression-emote-22]
    public void Controller_PlayWithPenumbraUnavailable_NoRedraw_NoExpression()
    {
        using var r = Rig(x => x.Config.PlayEmoteEnabled = false);
        r.Pen.NextStatus = PenumbraStatus.Missing;
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds + 1);
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        Assert.Equal(0, r.Pen.Redraws);
        Assert.Empty(r.Emote.Played);
    }

    [Fact] // [EDGE-expression-emote-24]
    public void Controller_KnownBad_ExpressionThenLoopNotReported_StopNeitherBowsNorStopsLocally()
    {
        // Pins the current, known-bad fallback (plan decisions 17 and 22): if the game stops reporting our On Play loop
        // after an expression, Stop neither bows nor ends the dance locally. Change only together with that follow-up.
        using var r = Rig();
        r.Controller.Post(PlayCmd);
        r.Wait(3);
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(new[] { StepDance, Smile, Smile }, r.Emote.Played);
        r.Emote.StillDoing = false;
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Contains("[Pickles] Stop emote 7 skipped: not dancing at Stop.", Debug(r));
        Assert.DoesNotContain(Bow, r.Emote.Played);
        Assert.Empty(r.Emote.Stopped);
        Assert.Equal(0, r.Emote.StopIfDoingCalls);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
    }
}
