using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Every Penumbra change Cue-cumber makes is logged once, at Info/Warning, with what caused it.</summary>
public class PenumbraChangeLogTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)";
    private const string Prefix = "[Pickles] Penumbra";
    private static readonly Cmd PlayCmd = new Cmd.Play(), NextCmd = new Cmd.Next(), PrevCmd = new Cmd.Previous(), StopCmd = new Cmd.Stop();

    private static List<(string Level, string Text)> PenLines(FakeLog log, int from = 0) =>
        log.Lines.Skip(from).Where(l => l.Text.StartsWith(Prefix, StringComparison.Ordinal)).ToList();

    private static List<(string Level, string Text)> Writes(FakeLog log, int from = 0) =>
        PenLines(log, from).Where(l => l.Text.StartsWith(Prefix + " change:", StringComparison.Ordinal) && l.Text.Contains("Result:")).ToList();

    private static List<(string Level, string Text)> Redraws(FakeLog log, int from = 0) =>
        PenLines(log, from).Where(l => l.Text.StartsWith(Prefix + " redraw", StringComparison.Ordinal)).ToList();

    private static int WriteCalls(FakePenumbra pen, int from = 0) => pen.Calls.Skip(from).Count(FakePenumbra.IsPenumbraWrite);

    private static string[] Songs(int n) => Enumerable.Range(0, n).Select(i => $"s{i:00} (00:01:00)").ToArray();

    private static EngineRig Rig(params string[] songs) => new(songs.Select(n => S(n)).ToArray());

    /// <summary>Play the first entry and let it redraw: Playing from t = 0, log cleared.</summary>
    private static EngineRig Playing(params string[] songs)
    {
        var r = Rig(songs);
        r.AddAll(songs);
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        r.Log.Lines.Clear();
        return r;
    }

    private static void Until(EngineRig r, Func<bool> done, int max = 4000)
    {
        for (int i = 0; i < max && !done(); i++)
        {
            r.Clock.Advance(0.25);
            r.Frame();
        }
        Assert.True(done(), "condition not reached");
    }

    private static int Failed(EngineRig r) => r.Queue.Entries.Count(e => e.Status == EntryStatus.Failed);

    // ------------------------------------------------------------------ AC-1: what changed, and the action

    [Fact] // [AC-penumbra-change-log-1]
    public void ButtonPlay_LogsEveryWrite_WithModOptionCodeAndCause()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B);
        r.Pen.Mods["M"] = new ModState(false, Sel(("P", "Off"), ("Q", "q (00:01:00)")));
        r.Frame(PlayCmd);
        var w = Writes(r.Log);
        Assert.Equal(3, w.Count);
        Assert.Equal(WriteCalls(r.Pen), w.Count);
        Assert.Contains("enable mod \"M\"", w[0].Text);
        Assert.Contains("mod \"M\" group \"Q\" -> \"Off\"", w[1].Text);
        Assert.Contains($"mod \"M\" group \"P\" -> \"{A}\"", w[2].Text);
        Assert.All(w, l =>
        {
            Assert.Equal("Info", l.Level);
            Assert.Contains("in the character's collection", l.Text);
            Assert.Contains("Result: OK (0 success)", l.Text);
            Assert.Contains("Trigger: Play button.", l.Text);
        });
    }

    [Fact] // [AC-penumbra-change-log-1]
    public void RowPlay_Next_Previous_Stop_NameTheirButton()
    {
        var r = Playing(A, B, C);
        var ids = r.Queue.Entries.Select(e => e.EntryId).ToArray();
        void Expect(Cmd cmd, string cause)
        {
            int mark = r.Log.Lines.Count;
            r.Frame(cmd);
            Until(r, () => r.Engine.State is PlaybackState.Playing or PlaybackState.Idle);
            var lines = PenLines(r.Log, mark);
            Assert.NotEmpty(Writes(r.Log, mark));
            Assert.All(lines, l => Assert.Contains($"Trigger: {cause}.", l.Text));
        }
        Expect(NextCmd, "Next button");
        Expect(PrevCmd, "Previous button");
        Expect(new Cmd.Play(ids[2]), "Play on a queue row");
        Expect(StopCmd, "Stop button");
    }

    [Fact] // [AC-penumbra-change-log-1][EDGE-penumbra-change-log-3]
    public void ChatCommand_IsToldApartFromButton()
    {
        var r = Playing(A, B, C);
        r.Frame(CommandParser.Parse("next").Command!);
        Assert.All(PenLines(r.Log), l => Assert.Contains("Trigger: /pickles next.", l.Text));
        Assert.NotEmpty(Writes(r.Log));
        int mark = r.Log.Lines.Count;
        r.Frame(NextCmd);
        Assert.NotEmpty(Writes(r.Log, mark));
        Assert.All(PenLines(r.Log, mark), l => Assert.Contains("Trigger: Next button.", l.Text));

        var cause = ChangeCause.Of(CommandParser.Parse("stop").Command!);
        Assert.Equal("/pickles stop", cause.Describe());
        Assert.Equal("/pickles prev", ChangeCause.Of(CommandParser.Parse("previous").Command!).Describe());
        Assert.Equal("/pickles play", ChangeCause.Of(CommandParser.Parse("play").Command!).Describe());
    }

    // ------------------------------------------------------------------ AC-2: automatic causes

    [Fact] // [AC-penumbra-change-log-2]
    public void SongEnd_Autoplay_LogsSongEndedCause()
    {
        var r = Playing(A, B);
        Until(r, () => r.Engine.CurrentEntryId == r.Queue.Entries[1].EntryId);
        var w = Assert.Single(Writes(r.Log));
        Assert.Contains($"-> \"{B}\"", w.Text);
        Assert.Contains("Trigger: song ended (autoplay).", w.Text);
    }

    [Fact] // [AC-penumbra-change-log-2][EDGE-penumbra-change-log-26]
    public void QueueEnd_Autoplay_And_NextAtEnd_HaveDistinctCauses()
    {
        var natural = Playing(A);
        Until(natural, () => natural.Engine.State == PlaybackState.Idle);
        var w = Assert.Single(Writes(natural.Log));
        Assert.Contains("remove Cue-cumber's temporary settings in the character's collection. Trigger: queue ran out (autoplay). Result: OK (0 success).", w.Text);   // [AC-stop-removes-temp-8]
        Assert.Contains("Trigger: queue ran out (autoplay).", Assert.Single(Redraws(natural.Log)).Text);

        var next = Playing(A);
        next.Frame(NextCmd);
        var w2 = Assert.Single(Writes(next.Log));
        Assert.Contains("remove Cue-cumber's temporary settings", w2.Text);
        Assert.Contains("Trigger: Next button.", w2.Text);
    }

    [Fact] // [AC-penumbra-change-log-2][EDGE-penumbra-change-log-16]
    public void Retry_NamesChainOrigin()
    {
        var r = Playing(A, B, C);
        r.Pen.FailSetOption[B] = 5;
        r.Frame(NextCmd);
        var fail = Assert.Single(Writes(r.Log));
        Assert.Equal("Warning", fail.Level);
        Assert.Contains("Result: failed (5 option missing)", fail.Text);
        Assert.Contains("Trigger: Next button.", fail.Text);
        Until(r, () => r.Engine.CurrentEntryId == r.Queue.Entries[2].EntryId);
        var ok = Writes(r.Log).Last();
        Assert.Contains($"-> \"{C}\"", ok.Text);
        Assert.Contains("Trigger: retry after a failed song (chain started by: Next button).", ok.Text);

        // A skip before any Penumbra call: an Info "skipped" line, then the retry.
        var s = Playing(A, B);
        s.Queue.Add(new[] { new SongKey("M", "P", "gone") });
        s.Queue.Move(s.Queue.Entries[2].EntryId, -1);   // a, gone, b
        int mark = s.Log.Lines.Count;
        s.Frame(NextCmd);
        var skip = Assert.Single(PenLines(s.Log, mark));
        Assert.Equal("Info", skip.Level);
        Assert.Contains("change for \"gone\" skipped: not in the library. Trigger: Next button.", skip.Text);
        Until(s, () => s.Engine.CurrentEntryId == s.Queue.Entries[2].EntryId);
        Assert.Contains("Trigger: retry after a failed song (chain started by: Next button).", Writes(s.Log).Last().Text);
    }

    [Fact] // [AC-penumbra-change-log-2][EDGE-penumbra-change-log-5]
    public void AllFailed_LogsSilenceWithAllFailedCause_AfterHeldSummary()
    {
        var songs = Songs(13);
        var r = Playing(songs);
        foreach (var s in songs.Skip(1)) r.Pen.FailSetOption[s] = 5;
        Until(r, () => r.Engine.State == PlaybackState.Idle);
        var lines = PenLines(r.Log);
        Assert.Equal(10, lines.Count(l => l.Level == "Warning" && l.Text.Contains("failed (5 option missing)")));
        int summary = lines.FindIndex(l => l.Text.Contains("2 more failed song attempts not logged. Trigger: song ended (autoplay)."));
        int silence = lines.FindIndex(l => l.Text.Contains("remove Cue-cumber's temporary settings") && l.Text.Contains("Trigger: every song failed (chain started by: song ended (autoplay))."));
        Assert.True(summary >= 0 && silence > summary, string.Join("\n", lines.Select(l => l.Text)));
    }

    // ------------------------------------------------------------------ AC-3: redraws

    [Fact] // [AC-penumbra-change-log-3]
    public void Redraw_LoggedOnce_PerSwitch_WithCause()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B);
        r.Frame(PlayCmd);
        r.Frame();
        var d = Assert.Single(Redraws(r.Log));
        Assert.Equal("Info", d.Level);
        Assert.Contains($"redraw (song start \"{A}\"). Trigger: Play button. Result: OK.", d.Text);
        int mark = r.Log.Lines.Count;
        r.Frame(StopCmd);
        Until(r, () => r.Engine.State == PlaybackState.Idle);
        Assert.Contains("redraw (silence). Trigger: Stop button. Result: OK.", Assert.Single(Redraws(r.Log, mark)).Text);
        Assert.Equal(r.Pen.Redraws, Redraws(r.Log).Count);
    }

    [Fact] // [AC-penumbra-change-log-3][EDGE-penumbra-change-log-28]
    public void FailedCommandDuringPendingAutoplayRedraw_KeepsRedrawCause()
    {
        var r = Playing(A, B, C);
        Until(r, () => r.Engine.State == PlaybackState.Switching);   // the song ended; b selected, redraw pending
        int redraws = r.Pen.Redraws;
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        r.Engine.ApplyFrame(new[] { NextCmd });
        Assert.Contains(PenLines(r.Log), l => l.Level == "Warning" && l.Text.Contains("not made: no character. Trigger: Next button."));
        r.Pen.Lookup = CollectionLookup.Found(FakePenumbra.Collection);
        for (int i = 0; i < 40; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.All(Redraws(r.Log), l => Assert.DoesNotContain("Next button", l.Text));
        Assert.Equal(redraws + 1, r.Pen.Redraws);   // the pending autoplay redraw still fires, once
        Assert.Contains("Trigger: song ended (autoplay).", Assert.Single(Redraws(r.Log)).Text);
    }

    [Fact] // [AC-penumbra-change-log-3][EDGE-penumbra-change-log-13]
    public void RedrawFailure_IsWarning()
    {
        var r = EngineRig.Abc();
        r.AddAll(A);
        r.Pen.RedrawOk = false;
        r.Frame(PlayCmd);
        r.Frame();
        var d = Assert.Single(Redraws(r.Log));
        Assert.Equal("Warning", d.Level);
        Assert.Contains("Result: failed.", d.Text);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
    }

    [Fact] // [AC-penumbra-change-log-3][EDGE-penumbra-change-log-14]
    public void HeldRedraw_LogsOnceWhenCharacterReturns()
    {
        var r = EngineRig.Abc();
        r.AddAll(A);
        r.Game.PlayerPresent = false;
        r.Frame(PlayCmd);
        for (int i = 0; i < 20; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.Empty(Redraws(r.Log));
        r.Game.PlayerPresent = true;
        for (int i = 0; i < 20; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.Contains("Trigger: Play button.", Assert.Single(Redraws(r.Log)).Text);
    }

    // ------------------------------------------------------------------ AC-4: failures and changes not made

    [Theory] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-9]
    [InlineData(CollectionProblem.NoCharacter, "no character")]
    [InlineData(CollectionProblem.NoCollection, "no collection")]
    [InlineData(CollectionProblem.Failed, "collection lookup failed")]
    public void CollectionLookupFailure_WarnsNotMade(CollectionProblem problem, string reason)
    {
        var r = EngineRig.Abc();
        r.AddAll(A);
        r.Pen.Lookup = new CollectionLookup(Guid.Empty, problem);
        r.Frame(PlayCmd);
        var line = Assert.Single(PenLines(r.Log));
        Assert.Equal("Warning", line.Level);
        Assert.Contains($"change for \"{A}\" not made: {reason}. Trigger: Play button.", line.Text);
        Assert.Empty(Writes(r.Log));
    }

    [Fact] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-10]
    public void SettingsReadFailure_WarnsWithCode()
    {
        var r = EngineRig.Abc();
        r.AddAll(A);
        r.Pen.FailRead["M"] = 3;
        r.Frame(new Cmd.Play(r.Queue.Entries[0].EntryId));
        var line = Assert.Single(PenLines(r.Log));
        Assert.Equal("Warning", line.Level);
        Assert.Contains("not made: reading mod \"M\" settings failed (3 mod missing). Trigger: Play on a queue row.", line.Text);
    }

    [Fact] // [AC-penumbra-change-log-4][AC-stop-removes-temp-8] (EDGE-penumbra-change-log-31 reversed: Stop reads nothing)
    public void Stop_NoSettingsRead_LogsRemoval()
    {
        var r = Playing(A, B);
        r.Pen.FailRead["M"] = 2;   // Stop doesn't read, so a failing read changes nothing
        int from = r.Pen.Calls.Count;
        r.Frame(StopCmd);
        Assert.DoesNotContain(r.Pen.Calls.Skip(from), c => c.StartsWith("Read "));
        Assert.DoesNotContain(PenLines(r.Log), l => l.Text.Contains("settings failed"));
        var w = Assert.Single(Writes(r.Log));
        Assert.Equal("[Pickles] Penumbra change: remove Cue-cumber's temporary settings in the character's collection. Trigger: Stop button. Result: OK (0 success).", w.Text);
    }

    [Fact] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-11]
    public void EnableRefused_WarnsAndStops()
    {
        var r = EngineRig.Abc();
        r.AddAll(A);
        r.Pen.Mods["M"] = new ModState(false, Sel(("P", "Off")));
        r.Pen.FailEnable["M"] = 2;
        r.Frame(PlayCmd);
        var w = Assert.Single(Writes(r.Log));
        Assert.Equal("Warning", w.Level);
        Assert.Contains("enable mod \"M\" in the character's collection (temporary). Trigger: Play button. Result: failed (2 collection missing).", w.Text);   // [AC-penumbra-temp-settings-9]
        Assert.Equal("19 locked by another plugin", PenumbraChangeLog.Code(19));
        Assert.Equal("20 temporary settings impossible", PenumbraChangeLog.Code(20));
        Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("Set ") || c == "Restore");   // only the refused Enable
    }

    [Fact] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-12]
    public void OtherModOffRefused_WarnsButSongPlays()
    {
        var r = EngineRig.Abc();
        r.Library = Lib(Mod("M", G("M", "P", OffOpt(), S(A), S(B))), Mod("N", G("N", "X", OffOpt(), S("x1"))));
        r.Pen.Mods["N"] = new ModState(true, Sel(("X", "x1")));
        r.Pen.FailSetOption["Off"] = 17;
        r.AddAll(A);
        r.Frame(PlayCmd);
        var w = Writes(r.Log);
        Assert.Equal(2, w.Count);
        Assert.Equal("Info", w[0].Level);   // the song's own mod first (#41)
        Assert.Contains($"-> \"{A}\"", w[0].Text);
        Assert.Equal("Warning", w[1].Level);
        Assert.Contains("mod \"N\" group \"X\" -> \"Off\"", w[1].Text);
        Assert.Contains("failed (17 Penumbra shutting down)", w[1].Text);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
    }

    [Fact] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-27]
    public void ConflictingGroupWithoutOff_LogsInfoNotMade()
    {
        var r = EngineRig.Abc();
        r.Library = Lib(Mod("M", G("M", "P", OffOpt(), S(A), S(B)), G("M", "NoOff", S("n1"))));
        r.Pen.Mods["M"] = new ModState(true, Sel(("P", "Off"), ("NoOff", "n1")));
        r.AddAll(A);
        r.Frame(PlayCmd);
        var lines = PenLines(r.Log);
        int noOff = lines.FindIndex(l => l.Level == "Info" && l.Text.Contains("group \"NoOff\" in mod \"M\" has no Off option, left as is. Trigger: Play button."));
        Assert.True(noOff >= 0, string.Join("\n", lines.Select(l => l.Text)));
        Assert.Contains(Writes(r.Log), l => l.Text.Contains($"-> \"{A}\""));
    }

    [Fact] // [AC-penumbra-change-log-4][AC-stop-removes-temp-8] (EDGE-penumbra-change-log-8 reversed: no Off option needed)
    public void StopWithoutOffOption_LogsRemoval()
    {
        var r = EngineRig.Abc();
        r.Library = Lib(Mod("M", G("M", "P", S(A), S(B))));
        r.Pen.Mods["M"] = new ModState(true, Sel(("P", B)));
        r.AddAll(A);
        r.Frame(PlayCmd);
        r.Frame();
        int mark = r.Log.Lines.Count;
        r.Frame(StopCmd);
        var line = PenLines(r.Log, mark).First();
        Assert.Equal("Info", line.Level);
        Assert.Contains("remove Cue-cumber's temporary settings in the character's collection. Trigger: Stop button. Result: OK (0 success).", line.Text);
        Assert.DoesNotContain(PenLines(r.Log, mark), l => l.Text.Contains("no Off option"));
    }

    [Fact] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-18]
    public void CodeLabels()
    {
        Assert.Equal("0 success", PenumbraChangeLog.Code(0));
        Assert.Equal("1 nothing changed", PenumbraChangeLog.Code(1));
        Assert.Equal("-1 call threw or no answer", PenumbraChangeLog.Code(-1));
        Assert.Equal("2 collection missing", PenumbraChangeLog.Code(2));
        Assert.Equal("3 mod missing", PenumbraChangeLog.Code(3));
        Assert.Equal("4 group missing", PenumbraChangeLog.Code(4));
        Assert.Equal("5 option missing", PenumbraChangeLog.Code(5));
        Assert.Equal("17 Penumbra shutting down", PenumbraChangeLog.Code(17));
        Assert.Equal("code 42", PenumbraChangeLog.Code(42));

        var log = new FakeLog();
        var song = Lib(Mod("M", G("M", "P", OffOpt(), S(A)))).Get(new SongKey("M", "P", A))!;
        var writes = new[] { 1, -1, 42 }.Select(c => new PenumbraWrite(PenumbraWriteKind.SetOption, Guid.NewGuid(), "M", "P", A, new IpcResult(c))).ToArray();
        new PenumbraChangeLog(log).Switched(new ChangeCause(ChangeReason.Play), song, SwitchResult.Success([]) with { Writes = writes }, new HashSet<(string, string)>());
        Assert.Equal(new[] { "Info", "Warning", "Warning" }, log.Lines.Select(l => l.Level));
        Assert.Contains("Result: OK (1 nothing changed)", log.Lines[0].Text);
        Assert.Contains("Result: failed (-1 call threw or no answer)", log.Lines[1].Text);
        Assert.Contains("Result: failed (code 42)", log.Lines[2].Text);
    }

    // ------------------------------------------------------------------ AC-5 / AC-7: level and safe text

    [Fact] // [AC-penumbra-change-log-5][AC-penumbra-change-log-7]
    public void AllChangeLines_AreInfoOrAbove_HoldNoCollectionId_SayCharactersCollection()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B, C);
        r.Pen.Mods["M"] = new ModState(false, Sel(("P", "Off"), ("Q", "q (00:01:00)")));
        r.Pen.FailSetOption[B] = 5;   // a failing retry
        r.Frame(PlayCmd);
        Until(r, () => r.Engine.CurrentEntryId == r.Queue.Entries[2].EntryId && r.Engine.State == PlaybackState.Playing, 8000);
        r.Pen.RedrawOk = false;
        r.Frame(StopCmd);
        Until(r, () => r.Engine.State == PlaybackState.Idle);
        var lines = PenLines(r.Log);
        Assert.Contains(lines, l => l.Level == "Warning");
        Assert.All(lines, l => Assert.True(l.Level is "Info" or "Warning", l.Level));
        string id = FakePenumbra.Collection.ToString();
        Assert.DoesNotContain(r.Log.Lines, l => l.Level != "Debug" && (l.Text.Contains(id, StringComparison.OrdinalIgnoreCase)
                                                                        || l.Text.Contains(FakePenumbra.Collection.ToString("N"), StringComparison.OrdinalIgnoreCase)));
        Assert.All(Writes(r.Log), l => Assert.Contains("in the character's collection", l.Text));
        Assert.DoesNotContain("w.Collection", File.ReadAllText(SourcePath("Playback", "PenumbraChangeLog.cs")));   // never formats the write's collection
    }

    [Fact] // [AC-penumbra-change-log-7][EDGE-penumbra-change-log-20]
    public void PathLikeNames_AreStripped()
    {
        var log = new FakeLog();
        var song = Lib(Mod("M", G("M", "P", OffOpt(), S(A)))).Get(new SongKey("M", "P", A))!;
        var w = new PenumbraWrite(PenumbraWriteKind.SetOption, Guid.NewGuid(), "M", "P", @"C:\Users\someone\x.scd", IpcResult.Success);
        new PenumbraChangeLog(log).Switched(new ChangeCause(ChangeReason.Play), song, SwitchResult.Success([]) with { Writes = [w] }, new HashSet<(string, string)>());
        var text = Assert.Single(log.Lines).Text;
        Assert.DoesNotContain(@"C:\", text);
        Assert.DoesNotContain("someone", text);
        Assert.Contains(@"\x.scd", text);
    }

    // ------------------------------------------------------------------ AC-6: no spam

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-23]
    public void NoLines_OnIdleOrSteadyFrames()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B);
        for (int i = 0; i < 600; i++) { r.Clock.Advance(1.0 / 60); r.Frame(); }
        Assert.Empty(PenLines(r.Log));
        r.Frame(PlayCmd);
        r.Frame();
        int count = r.Log.Lines.Count;
        Assert.Equal(2, PenLines(r.Log).Count);   // the song's write and its redraw
        for (int i = 0; i < 600; i++) { r.Clock.Advance(1.0 / 60); r.Frame(); }   // 10 s into a 60 s song
        Assert.Equal(count, r.Log.Lines.Count);
    }

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-15]
    public void AutoplayDelay_NoLinesBetweenWriteAndRedraw()
    {
        var r = Playing(A, B);
        r.Delay = TimeSpan.FromSeconds(3);
        Until(r, () => Writes(r.Log).Count == 1);
        Assert.Empty(Redraws(r.Log));
        int count = r.Log.Lines.Count;
        for (int i = 0; i < 8; i++) { r.Clock.Advance(0.25); r.Frame(); }   // 2 s: still waiting
        Assert.Equal(count, r.Log.Lines.Count);
        Until(r, () => r.Engine.State == PlaybackState.Playing);
        Assert.Contains("Trigger: song ended (autoplay).", Assert.Single(Redraws(r.Log)).Text);
    }

    [Theory] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-4][EDGE-penumbra-change-log-29][EDGE-penumbra-change-log-32]
    [InlineData("play")]
    [InlineData("next")]
    public void LongFailingChain_CapsAt10_ThenSummary_ThenSuccess(string start)
    {
        var songs = Songs(17);   // s00 plays first in the "next" variant; s01..s15 fail; s16 plays
        var r = Rig(songs);
        r.Library = Lib(Mod("M", G("M", "P", new[] { OffOpt() }.Concat(songs.Select(n => S(n))).ToArray()),
                                 G("M", "Q", OffOpt(), S("q (00:01:00)")), G("M", "NoOff", S("n1"))));
        r.Pen.Mods["M"] = new ModState(true, Sel(("P", "Off"), ("Q", "Off"), ("NoOff", "n1")));
        string cause;
        if (start == "play")
        {
            r.AddAll(songs.Skip(1).ToArray());
            cause = "Play button";
            foreach (var s in songs.Skip(1).Take(15)) r.Pen.FailSetOption[s] = 5;
            r.Frame(PlayCmd);
        }
        else
        {
            r.AddAll(songs);
            r.Frame(PlayCmd);
            r.Frame();
            Assert.Equal(PlaybackState.Playing, r.Engine.State);
            r.Log.Lines.Clear();
            cause = "Next button";
            foreach (var s in songs.Skip(1).Take(15)) r.Pen.FailSetOption[s] = 5;
            r.Frame(NextCmd);
        }
        Until(r, () => Failed(r) >= 11, 8000);
        Assert.Equal(11, Failed(r));
        // Before the 12th attempt: the mod is off and Q is on, so that held attempt makes two accepted writes first.
        r.Pen.Mods["M"] = new ModState(false, Sel(("P", "Off"), ("Q", "q (00:01:00)"), ("NoOff", "n1")));
        Until(r, () => r.Engine.CurrentEntryId == r.Queue.Entries.First(e => e.Key.OptionName == songs[16]).EntryId, 8000);
        Assert.Equal(15, Failed(r));

        var lines = PenLines(r.Log);
        string dump = string.Join("\n", lines.Select(l => l.Level + " " + l.Text));
        Assert.Equal(10, lines.Count(l => l.Level == "Warning" && l.Text.Contains("failed (5 option missing)")));
        Assert.Contains(lines, l => l.Level == "Info" && l.Text.Contains("enable mod \"M\"") && l.Text.Contains("chain started by: " + cause));
        Assert.Contains(lines, l => l.Level == "Info" && l.Text.Contains("group \"Q\" -> \"Off\""));
        Assert.DoesNotContain(lines, l => l.Text.Contains($"-> \"{songs[12]}\""));   // the 12th attempt's failure line is held
        int summary = lines.FindIndex(l => l.Text.Contains($"5 more failed song attempts not logged. Trigger: {cause}."));
        int success = lines.FindIndex(l => l.Level == "Info" && l.Text.Contains($"-> \"{songs[16]}\""));
        Assert.True(summary >= 0 && success > summary, dump);
        Assert.Single(lines, l => l.Text.Contains("group \"NoOff\" in mod \"M\" has no Off option"));
    }

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-30][EDGE-penumbra-change-log-2]
    public void NonSongFailurePastCap_AlwaysLogged()
    {
        var songs = Songs(16);
        var r = Playing(songs);
        foreach (var s in songs.Skip(1).Take(12)) r.Pen.FailSetOption[s] = 5;
        Until(r, () => Failed(r) >= 12, 8000);
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        Until(r, () => r.Engine.State == PlaybackState.Interrupted, 400);
        var lines = PenLines(r.Log);
        int summary = lines.FindIndex(l => l.Text.Contains("2 more failed song attempts not logged. Trigger: song ended (autoplay)."));
        int warn = lines.FindIndex(l => l.Level == "Warning" && l.Text.Contains("not made: no character. Trigger: retry after a failed song (chain started by: song ended (autoplay))."));
        Assert.True(summary >= 0 && warn > summary, string.Join("\n", lines.Select(l => l.Text)));

        // [EDGE-penumbra-change-log-2] Stop while Interrupted: one removal, logged.
        int mark = r.Log.Lines.Count, calls = r.Pen.Calls.Count;
        r.Frame(StopCmd);
        r.Frame();
        Assert.Contains(PenLines(r.Log, mark), l => l.Text.Contains("remove Cue-cumber's temporary settings") && l.Text.Contains("Trigger: Stop button."));
        Assert.Single(r.Pen.Calls.Skip(calls), c => c == "RestoreAll");
    }

    [Theory] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-6]
    [InlineData("stop")]
    [InlineData("window")]
    public void DroppedChain_FlushesHeldSummary(string how)
    {
        var songs = Songs(18);
        var r = Playing(songs);
        foreach (var s in songs.Skip(1)) r.Pen.FailSetOption[s] = 5;
        Until(r, () => Failed(r) >= 13, 8000);
        Assert.DoesNotContain(PenLines(r.Log), l => l.Text.Contains("more failed song attempts not logged"));
        if (how == "stop") r.Frame(StopCmd);
        else { r.WindowOpen = false; r.Clock.Advance(5); r.Frame(); }
        Assert.Contains(PenLines(r.Log), l => l.Text.Contains("3 more failed song attempts not logged. Trigger: song ended (autoplay)."));
    }

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-24]
    public void UnchangedTarget_NoNewLines()
    {
        var r = EngineRig.Abc();
        r.Delay = TimeSpan.FromSeconds(3);
        r.AddAll(A, B);
        var id = r.Queue.Entries[0].EntryId;
        r.Engine.ApplyFrame(new Cmd[] { new Cmd.Play(id) });
        int count = r.Log.Lines.Count, calls = r.Pen.Calls.Count;
        r.Engine.ApplyFrame(new Cmd[] { new Cmd.Play(id) });
        Assert.Equal(count, r.Log.Lines.Count);
        Assert.Equal(calls, r.Pen.Calls.Count);
        r.Engine.Tick();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        r.Engine.ApplyFrame(new[] { StopCmd });
        count = r.Log.Lines.Count;
        calls = r.Pen.Calls.Count;
        r.Engine.ApplyFrame(new[] { StopCmd });
        Assert.Equal(count, r.Log.Lines.Count);
        Assert.Equal(calls, r.Pen.Calls.Count);
    }

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-17]
    public void ExplicitBadRow_LogsFailureOnly_NoRetry()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B);
        r.Pen.FailSetOption[A] = 5;
        r.Frame(new Cmd.Play(r.Queue.Entries[0].EntryId));
        for (int i = 0; i < 40; i++) { r.Clock.Advance(0.25); r.Frame(); }
        var lines = PenLines(r.Log);
        var w = Assert.Single(lines);
        Assert.Equal("Warning", w.Level);
        Assert.Contains("Trigger: Play on a queue row.", w.Text);
        Assert.DoesNotContain(lines, l => l.Text.Contains("retry"));
    }

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-1]
    public void FoldedCommands_LogOnlyAppliedTargetWithLastCause()
    {
        var r = EngineRig.Abc();
        r.AddAll(A, B, C);
        r.Frame(PlayCmd, NextCmd);
        var lines = PenLines(r.Log);
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Contains("Trigger: Next button.", l.Text));
        Assert.Contains(Writes(r.Log), l => l.Text.Contains($"-> \"{B}\""));
        Assert.DoesNotContain(lines, l => l.Text.Contains($"\"{A}\""));
    }

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-1]
    public void FoldedCommands_NoOpAfterTarget_KeepsFirstCause()
    {
        var r = Playing(A);
        r.Frame(NextCmd, StopCmd);
        Until(r, () => r.Engine.State == PlaybackState.Idle);
        var lines = PenLines(r.Log);
        Assert.Contains(Writes(r.Log), l => l.Text.Contains("remove Cue-cumber's temporary settings") && l.Text.Contains("Trigger: Next button."));
        Assert.Contains(Redraws(r.Log), l => l.Text.Contains("redraw (silence). Trigger: Next button."));
        Assert.DoesNotContain(lines, l => l.Text.Contains("Stop button"));
    }

    [Fact] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-9]
    public void SilenceWithoutCharacter_RemovalLogged()
    {
        var r = Playing(A, B);
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        r.Frame(StopCmd);
        var line = Assert.Single(PenLines(r.Log));
        Assert.Equal("Info", line.Level);
        Assert.Contains("remove Cue-cumber's temporary settings", line.Text);
        Assert.Contains("Trigger: Stop button.", line.Text);
    }

    [Theory] // [AC-penumbra-change-log-4][EDGE-penumbra-change-log-16]
    [InlineData(SongFlag.DuplicateName, "duplicate song name")]
    [InlineData(SongFlag.NotLoaded, "not loaded by Penumbra yet")]
    public void Skipped_NamesEachReason(SongFlag flag, string reason)
    {
        var log = new FakeLog();
        var song = Lib(Mod("M", G("M", "P", OffOpt(), S(A)))).Get(new SongKey("M", "P", A))! with { Flags = flag };
        new PenumbraChangeLog(log).Skipped(new ChangeCause(ChangeReason.Next), song.Key, song);
        var line = Assert.Single(log.Lines);
        Assert.Equal("Info", line.Level);
        Assert.Contains($"change for \"{A}\" skipped: {reason}. Trigger: Next button.", line.Text);
    }

    [Fact] // [AC-penumbra-change-log-6][EDGE-penumbra-change-log-4][EDGE-penumbra-change-log-16]
    public void LongSkipChain_CapsAt10_ThenSummary()
    {
        var r = Playing(A, B);
        for (int i = 0; i < 11; i++) r.Queue.Add(new[] { new SongKey("M", "P", $"gone{i}") });
        for (int i = 0; i < 11; i++) r.Queue.Move(r.Queue.Entries[^1].EntryId, -11);   // a, gone0..gone10, b
        Assert.Equal(B, r.Queue.Entries[^1].Key.OptionName);
        r.Frame(NextCmd);
        Until(r, () => r.Engine.CurrentEntryId == r.Queue.Entries[^1].EntryId && r.Engine.State == PlaybackState.Playing, 8000);
        var lines = PenLines(r.Log);
        Assert.Equal(10, lines.Count(l => l.Text.Contains("skipped: not in the library")));
        int summary = lines.FindIndex(l => l.Text.Contains("1 more failed song attempts not logged. Trigger: Next button."));
        int success = lines.FindIndex(l => l.Text.Contains($"-> \"{B}\""));
        Assert.True(summary >= 0 && success > summary, string.Join("\n", lines.Select(l => l.Text)));
    }

    [Fact] // [EDGE-penumbra-change-log-1] Decided: a target rebuilt by a later command takes that command's cause, matching the attempt kind.
    public void FoldedCommands_PlayAfterNext_TakesPlayCause()
    {
        var r = Playing(A, B, C);
        r.Frame(NextCmd, PlayCmd);
        Assert.NotEmpty(Writes(r.Log));
        Assert.All(PenLines(r.Log), l => Assert.Contains("Trigger: Play button.", l.Text));
    }

    // ------------------------------------------------------------------ AC-8: nothing else writes

    [Fact] // [AC-penumbra-change-log-8][EDGE-penumbra-change-log-21]
    public void Startup_RestoredQueue_NoWritesNoChangeLines()
    {
        var config = new Configuration();
        config.CurrentQueue.Add(new QueueItemData { ModDirectory = "Muzik", GroupName = "Love", OptionName = A });
        config.CurrentQueue.Add(new QueueItemData { ModDirectory = "Muzik", GroupName = "Love", OptionName = B });
        using var r = new ControllerRig(config);
        r.Start();
        r.Wait(12);
        Assert.Equal(2, r.Snap.Queue.Count);
        Assert.DoesNotContain(r.Pen.Calls, c => FakePenumbra.IsPenumbraWrite(c) || c == "Redraw");
        Assert.DoesNotContain(r.Log.Lines, l => l.Text.StartsWith(Prefix + " change") || l.Text.StartsWith(Prefix + " redraw"));
    }

    [Fact] // [AC-penumbra-change-log-8][EDGE-penumbra-change-log-21]
    public void QueueEdits_NoWritesNoChangeLines()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add(A, B, C);
        r.Update();
        foreach (Edit e in new Edit[]
                 {
                     new Edit.SortQueue(SongSort.Name, true), new Edit.AutoMixQueue(), new Edit.SaveQueueAs("x", false),
                     new Edit.RemoveEntry(r.Snap.Queue[0].EntryId), new Edit.ClearQueue(), new Edit.LoadQueue("x"),
                 })
        {
            r.Controller.Post(e);
            r.Update(3);
        }
        r.Wait(6);
        Assert.DoesNotContain(r.Pen.Calls, c => FakePenumbra.IsPenumbraWrite(c) || c == "Redraw");
        Assert.DoesNotContain(r.Log.Lines, l => l.Text.StartsWith(Prefix + " change") || l.Text.StartsWith(Prefix + " redraw"));
    }

    [Fact] // [AC-penumbra-change-log-8][EDGE-penumbra-change-log-21]
    public void ClosedWindowSongEnd_NoWritesNoChangeLines()
    {
        var r = Playing(A, B);
        r.WindowOpen = false;
        int calls = r.Pen.Calls.Count;
        r.Wait(70);
        Assert.Equal(0, WriteCalls(r.Pen, calls));
        Assert.Empty(PenLines(r.Log));
    }

    [Fact] // [AC-stop-removes-temp-6][EDGE-stop-removes-temp-1][AC-stop-removes-temp-8]
    public void StopNothingToRemove_LogsNothingChanged_ThenRedraw()
    {
        var r = Playing(A, B);
        r.Pen.DropTemporary();   // Penumbra dropped Cue-cumber's settings already
        int mark = r.Log.Lines.Count;
        r.Frame(StopCmd);
        Until(r, () => r.Engine.State == PlaybackState.Idle);
        var lines = PenLines(r.Log, mark);
        Assert.Equal(2, lines.Count);
        Assert.Equal("Info", lines[0].Level);
        Assert.Contains("remove Cue-cumber's temporary settings in the character's collection. Trigger: Stop button. Result: OK (1 nothing changed).", lines[0].Text);
        Assert.DoesNotContain("none needed", lines[0].Text);
        Assert.Contains("redraw (silence). Trigger: Stop button. Result: OK.", lines[1].Text);
    }

    [Fact] // [EDGE-penumbra-change-log-22]
    public void PenumbraUnavailable_CommandRefused_NoChangeLine()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add(A, B);
        r.Update();
        r.Pen.NextStatus = PenumbraStatus.Missing;
        r.Pen.PendingEvents = PenumbraEvents.Initialized;
        r.Wait(6);
        Assert.False(r.Snap.TransportEnabled);
        int calls = r.Pen.Calls.Count, lines = r.Log.Lines.Count;
        r.Controller.Post(new Cmd.Play());
        r.Update(3);
        Assert.Equal(0, r.Pen.Calls.Skip(calls).Count(c => FakePenumbra.IsPenumbraWrite(c) || c == "Redraw"));
        Assert.DoesNotContain(r.Log.Lines.Skip(lines), l => l.Text.StartsWith(Prefix + " change") || l.Text.StartsWith(Prefix + " redraw"));
    }

    private static string SourcePath(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "PicklesPlayback", "Playback"))) dir = dir.Parent;
        return Path.Combine(new[] { dir!.FullName, "PicklesPlayback" }.Concat(parts).ToArray());
    }
}
