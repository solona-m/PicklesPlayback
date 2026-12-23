using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>With the DJ's window closed, nothing automatic changes Penumbra: a song's end stops the queue; commands still work.</summary>
public class ClosedWindowTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)", D = "d (00:01:00)";
    private static readonly Cmd PlayCmd = new Cmd.Play(), NextCmd = new Cmd.Next(), PrevCmd = new Cmd.Previous(), StopCmd = new Cmd.Stop();

    private static bool IsWrite(string call) => FakePenumbra.IsPenumbraWrite(call) || call == "Redraw";

    private static List<string> Writes(FakePenumbra pen, int mark) => pen.Calls.Skip(mark).Where(IsWrite).ToList();

    /// <summary>Frame by frame until the entry's attempt has failed: its retry is then due on the next frame.</summary>
    private static void UntilFailed(EngineRig r, int index)
    {
        for (int i = 0; i < 2000 && r.Queue.Entries[index].Status != EntryStatus.Failed; i++)
        {
            r.Clock.Advance(0.25);
            r.Frame();
        }
        Assert.Equal(EntryStatus.Failed, r.Queue.Entries[index].Status);
    }

    /// <summary>Play the first entry and let it redraw: Playing from t = 0.</summary>
    private static EngineRig Playing(params string[] songs)
    {
        var r = new EngineRig(songs.Select(n => S(n)).ToArray());
        r.AddAll(songs);
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        return r;
    }

    // ------------------------------------------------------------------ the song's end

    [Fact] // [AC-closed-no-switch-1]
    public void Engine_Closed_SongEnds_NoWrite_GoesIdleWithMessage()
    {
        var r = Playing(A, B);
        var a = r.Queue.Entries[0].EntryId;
        r.WindowOpen = false;
        r.Wait(59);
        int mark = r.Pen.Calls.Count;
        r.Wait(11);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal(A, r.Selected);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(Messages.StoppedWhileClosed, r.Engine.Message);
        Assert.Equal(a, r.Engine.LastPlayedEntryId);
    }

    [Fact] // [AC-closed-no-switch-2][EDGE-closed-no-switch-4]
    public void Engine_Closed_LastSongEnds_NoRemoval()
    {
        var r = Playing(A);
        r.WindowOpen = false;
        r.Wait(59);
        int mark = r.Pen.Calls.Count;
        r.Wait(11);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal(A, r.Selected);
        Assert.Equal((PlaybackState.Idle, Messages.StoppedWhileClosed), (r.Engine.State, r.Engine.Message));
        r.WindowOpen = true;
        mark = r.Pen.Calls.Count;
        r.Frame(PlayCmd);   // Play wraps to the first song, as from Idle today
        Assert.Contains($"Set M/P={A}", r.Pen.Calls.Skip(mark));
    }

    [Fact] // [AC-closed-no-switch-4][EDGE-closed-no-switch-14]
    public void Engine_ClosedThenReopenedBeforeEnd_AutoplayAdvances()
    {
        var r = Playing(A, B);
        r.Wait(10);
        r.WindowOpen = false;
        r.Wait(20);
        r.WindowOpen = true;   // only the state at the song's end counts
        r.Wait(35);
        Assert.Equal(B, r.Selected);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        Assert.Equal(r.Queue.Entries[1].EntryId, r.Engine.CurrentEntryId);
    }

    [Fact] // [AC-closed-no-switch-4][EDGE-closed-no-switch-14]
    public void Engine_ReopenedThenClosedAgainBeforeEnd_Stops()
    {
        var r = Playing(A, B);
        r.WindowOpen = false;
        r.Wait(10);
        r.WindowOpen = true;
        r.Wait(20);
        r.WindowOpen = false;
        r.Wait(40);
        Assert.Equal(A, r.Selected);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [AC-closed-no-switch-6]
    public void Engine_Open_SongEnds_AdvancesAfterDelay_OffAtEnd()
    {
        var r = Playing(A, B);
        r.Wait(61);
        Assert.Equal(B, r.Selected);   // after the 2 s delay
        r.Wait(65);
        Assert.Equal("Off", r.Selected);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    // ------------------------------------------------------------------ commands

    private static List<string> CommandRun(bool open)
    {
        var r = new EngineRig(S(A), S(B), S(C)) { WindowOpen = open };
        r.AddAll(A, B, C);
        foreach (var (cmd, song) in new[] { (PlayCmd, A), (NextCmd, B), (PrevCmd, A) })
        {
            int mark = r.Pen.Calls.Count;
            r.Frame(cmd);
            r.Frame();
            Assert.Equal(song, r.Selected);
            Assert.Contains("Redraw", r.Pen.Calls.Skip(mark));
            Assert.Equal(PlaybackState.Playing, r.Engine.State);
            r.Wait(5);
        }
        int stop = r.Pen.Calls.Count;
        r.Frame(StopCmd);
        r.Wait(3);
        Assert.Equal("Off", r.Selected);
        Assert.Contains("Redraw", r.Pen.Calls.Skip(stop));
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        return r.Pen.Calls;   // all before any song's end
    }

    [Fact] // [AC-closed-no-switch-5]
    public void Engine_Closed_CommandsStillSwitch() => Assert.Equal(CommandRun(open: true), CommandRun(open: false));

    [Fact] // [EDGE-closed-no-switch-6]
    public void Engine_CommandRetry_WhileClosed_SkipsToNextPlayable()
    {
        var r = Playing(A, B, C);
        r.WindowOpen = false;
        r.Pen.FailSetOption[B] = 5;
        r.Frame(NextCmd);   // b fails; the command's own retry goes on to c
        r.Wait(5);
        Assert.Equal(C, r.Selected);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
    }

    [Fact] // [EDGE-closed-no-switch-6][EDGE-stop-removes-temp-16]
    public void Engine_CommandRetry_WhileClosed_AllFail_EndsInRestore()
    {
        var r = Playing(A, B, C);
        r.WindowOpen = false;
        r.Pen.FailSetOption[B] = 5;
        r.Pen.FailSetOption[C] = 5;
        r.Frame(NextCmd);
        for (int i = 0; i < 400 && !r.Engine.Stopping; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.Single(r.Pen.Calls, c => c == "Restore");
        int redraws = r.Pen.Redraws;
        r.Wait(1.5);
        Assert.Equal(redraws, r.Pen.Redraws);   // the redraw waits the autoplay delay
        r.Wait(8);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal("Off", r.Selected);   // as with the window open
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    // ------------------------------------------------------------------ a switch already under way

    [Fact] // [EDGE-closed-no-switch-1]
    public void Engine_ClosedDuringManualSwitch_RedrawCompletes_ThenNoWrite()
    {
        var r = new EngineRig(S(A), S(B));
        r.AddAll(A, B);
        r.Frame(PlayCmd);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Frame();
        Assert.Equal(new[] { "Redraw" }, Writes(r.Pen, mark));
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        mark = r.Pen.Calls.Count;
        r.Wait(70);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [EDGE-closed-no-switch-2]
    public void Engine_ClosedDuringAutoplayDelay_RedrawCompletes_ThenStopsAtEnd()
    {
        var r = Playing(A, B, C);
        r.Wait(60.25);   // a ended: b is selected, waiting the delay
        Assert.Equal((PlaybackState.Switching, B), (r.Engine.State, r.Selected));
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Wait(3);
        Assert.Equal(new[] { "Redraw" }, Writes(r.Pen, mark));
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        mark = r.Pen.Calls.Count;
        r.Wait(70);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal((PlaybackState.Idle, B), (r.Engine.State, r.Selected));
    }

    [Fact] // [EDGE-closed-no-switch-3][EDGE-end-as-stop-8]
    public void Engine_ClosedBetweenQueueEndAndRedraw_RedrawCompletes_Idle_NoMoreSets()
    {
        var r = Playing(A);
        r.Wait(60);   // the queue ran out: Off is selected, its redraw is due next frame
        Assert.True(r.Engine.Stopping);
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Frame();   // no clock advance: the redraw completes on the next frame
        Assert.Equal(new[] { "Redraw" }, Writes(r.Pen, mark));
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        mark = r.Pen.Calls.Count;
        r.Wait(30);
        Assert.Empty(Writes(r.Pen, mark));
    }

    [Fact] // [EDGE-closed-no-switch-3][EDGE-end-as-stop-10]
    public void Engine_ClosedDuringCommandChainOffDelay_RedrawCompletes_Idle_NoMoreSets()
    {
        var r = Playing(A, B, C);
        r.Pen.FailSetOption[B] = 5;
        r.Pen.FailSetOption[C] = 5;
        r.Frame(NextCmd);
        int redraws = r.Pen.Redraws;
        for (int i = 0; i < 2000 && !r.Engine.Stopping; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.True(r.Engine.Stopping);
        Assert.Equal(redraws, r.Pen.Redraws);   // the Off waits the 2 s delay
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Wait(3);
        Assert.Equal(new[] { "Redraw" }, Writes(r.Pen, mark));
        Assert.Equal((PlaybackState.Idle, Messages.AllFailed), (r.Engine.State, r.Engine.Message));
        mark = r.Pen.Calls.Count;
        r.Wait(30);
        Assert.Empty(Writes(r.Pen, mark));
    }

    // ------------------------------------------------------------------ retries

    [Fact] // [EDGE-closed-no-switch-5]
    public void Engine_AutoplayRetry_ClosedBeforeRetry_Dropped()
    {
        var r = Playing(A, B, C, D);
        r.Wait(63);   // autoplay: b plays
        Assert.Equal((PlaybackState.Playing, B), (r.Engine.State, r.Selected));
        r.Pen.FailSetOption[C] = 5;
        UntilFailed(r, 2);   // b ends; autoplay's attempt on c fails, its retry is due next frame
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Wait(5);
        Assert.Empty(Writes(r.Pen, mark));   // no d, no removal, no redraw
        Assert.Equal((PlaybackState.Idle, Messages.StoppedWhileClosed), (r.Engine.State, r.Engine.Message));
    }

    [Fact] // [EDGE-closed-no-switch-19]
    public void Engine_CommandStartedSongEnds_AutoplayFails_ClosedBeforeRetry_Dropped()
    {
        var r = Playing(A, B, C);   // a was started by a command
        r.Pen.FailSetOption[B] = 5;
        UntilFailed(r, 1);   // a ends with the window open; autoplay's attempt on b fails
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Wait(5);
        Assert.DoesNotContain(r.Pen.Calls.Skip(mark), c => c == $"Set M/P={C}" || c == "Set M/P=Off");
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal((PlaybackState.Idle, Messages.StoppedWhileClosed), (r.Engine.State, r.Engine.Message));
    }

    // ------------------------------------------------------------------ other states while closed

    [Fact] // [EDGE-closed-no-switch-11]
    public void Engine_Closed_PenumbraStopsOrZoneChange_InterruptsWithoutWrite()
    {
        var r = Playing(A, B);
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Pen.Status = PenumbraStatus.Missing;
        r.Frame();
        Assert.Equal((PlaybackState.Interrupted, Messages.PenumbraStopped), (r.Engine.State, r.Engine.Message));
        Assert.Empty(Writes(r.Pen, mark));

        var z = Playing(A, B);
        z.WindowOpen = false;
        mark = z.Pen.Calls.Count;
        z.Game.PlayerPresent = false;
        z.Frame();
        Assert.Equal((PlaybackState.Interrupted, Messages.ZoneChange), (z.Engine.State, z.Engine.Message));
        Assert.Empty(Writes(z.Pen, mark));
    }

    [Fact] // [EDGE-closed-no-switch-15]
    public void Engine_ClosedStopMessage_ClearedByNextPlay()
    {
        var r = Playing(A, B);
        r.WindowOpen = false;
        r.Wait(65);
        Assert.Equal(Messages.StoppedWhileClosed, r.Engine.Message);
        r.WindowOpen = true;
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        Assert.Null(r.Engine.Message);
    }

    [Fact] // [EDGE-closed-no-switch-16]
    public void Engine_Closed_UnknownLengthSong_StaysPlaying_NoWrite()
    {
        var r = Playing("u", B);
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Wait(200, step: 1);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
    }

    [Fact] // [EDGE-closed-no-switch-17]
    public void Engine_IdleAfterClosedStop_StopTurnsTheSongOff_PlayPicksNext()
    {
        var r = Playing(A, B);
        r.WindowOpen = false;
        r.Wait(65);
        int mark = r.Pen.Calls.Count;
        r.Frame(StopCmd);
        r.Wait(3);
        Assert.Equal(new[] { "Collection", "Restore", "Redraw" }, r.Pen.Calls.Skip(mark));
        r.Frame(PlayCmd);
        Assert.Equal(B, r.Selected);
    }

    // ------------------------------------------------------------------ controller

    private static ControllerRig Rig(bool open = true)
    {
        var r = new ControllerRig { WindowOpen = open };
        r.Start();
        r.Add(A, B, C);
        r.Update();
        return r;
    }

    [Fact] // [AC-closed-no-switch-3]
    public void Controller_ClosedSongEnd_ReopenShowsStoppedReadyToPlay()
    {
        using var r = Rig();
        r.Controller.Post(new Cmd.Play());
        r.Wait(1);
        r.WindowOpen = false;
        r.Wait(65);
        r.WindowOpen = true;
        r.Update();
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        Assert.Equal(Messages.StoppedWhileClosed, new NowPlayingViewModel(r.Snap.Playback).StateText);
        Assert.Equal((CenterAction.Play, true), QueueViewModel.Center(r.Snap));
        Assert.Equal(B, QueueViewModel.UpNext(r.Snap)?.Key.OptionName);
        Assert.Equal(A, r.Pen.Selected("Muzik", "Love"));
        r.Controller.Post(new Cmd.Play());
        r.Update();
        Assert.Equal(B, r.Pen.Selected("Muzik", "Love"));
    }

    [Fact] // [AC-closed-no-switch-5][EDGE-closed-no-switch-7]
    public void Controller_StartsClosed_ChatPlayWorks_NoAdvance()
    {
        using var r = Rig(open: false);
        r.Controller.Post(new Cmd.Play());   // as /pickles play does
        r.Wait(1);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        Assert.Equal(A, r.Pen.Selected("Muzik", "Love"));
        r.Wait(58);
        int mark = r.Pen.Calls.Count;
        r.Wait(10);
        Assert.Empty(Writes(r.Pen, mark));
        Assert.Equal((PlaybackState.Idle, Messages.StoppedWhileClosed), (r.Snap.Playback.State, r.Snap.Playback.Message));
    }

    [Fact] // [EDGE-closed-no-switch-12]
    public void Controller_Closed_RefreshScanModEvents_NoWrite()
    {
        using var r = Rig(open: false);
        r.Controller.Post(new Cmd.Play());
        r.Wait(1);
        int mark = r.Pen.Calls.Count, scans = r.Scans;
        r.Pen.PendingEvents = PenumbraEvents.ModsChanged;
        r.Controller.Post(new Edit.Rescan(true));
        r.Wait(PlaybackController.RefreshInterval.TotalSeconds * 3);
        r.Wait(60);   // and past the song's end
        Assert.Empty(Writes(r.Pen, mark));
        Assert.True(r.Scans > scans);
    }

    [Fact] // [EDGE-closed-no-switch-13]
    public void Controller_DisposeAndFlush_NoPenumbraWrite()
    {
        var r = Rig();
        r.Controller.Post(new Cmd.Play());
        r.Wait(1);
        r.WindowOpen = false;
        int mark = r.Pen.Calls.Count;
        r.Controller.FlushConfig();
        r.Controller.Dispose();
        Assert.Empty(Writes(r.Pen, mark));
        r.Dispose();
    }

    // ------------------------------------------------------------------ views, wiring, text

    private static string Src(params string[] path) => File.ReadAllText(Path.Combine(new[] { PlayEmoteTests.SourceRoot() }.Concat(path).ToArray())).Replace("\r\n", "\n");

    [Fact] // [AC-closed-no-switch-3]
    public void NowPlaying_IdleWithClosedMessage_ShowsIt()
    {
        var vm = new NowPlayingViewModel(PlaybackSnapshot.Initial with { LastPlayedEntryId = Guid.NewGuid(), Message = Messages.StoppedWhileClosed });
        Assert.Equal(Messages.StoppedWhileClosed, vm.StateText);
        Assert.Equal("", vm.TotalText);
    }

    [Fact] // [AC-closed-no-switch-3]
    public void MiniPlayer_StatusUsesStateText()
    {
        var src = Src("Gui", "MainWindow.cs");
        int mini = Needle.At(src, "private void DrawMini(ControllerSnapshot s)");
        Assert.True(Needle.At(src, "vm.StateText", mini) < Needle.At(src, "\n    private ", mini + 10));
        Assert.Contains("ImGui.TextColored(p.TextDim, \"   \" + vm.StateText);", src);   // the full window's state line
    }

    [Fact] // [AC-closed-no-switch-6][EDGE-closed-no-switch-8][EDGE-closed-no-switch-9]
    public void Plugin_PassesMainWindowIsOpen()
    {
        var src = Src("Plugin.cs");
        int ctor = Needle.At(src, "controller = new PlaybackController(");
        var call = src[ctor..Needle.At(src, ";", Needle.At(src, "windowOpen:", ctor))];
        Assert.Contains("windowOpen: () => mainWindow!.IsOpen", call);
        Assert.DoesNotContain("settingsWindow", call);
        Assert.DoesNotContain("Collapsed", call);
        Assert.True(Needle.At(src, "mainWindow = new MainWindow(") < Needle.At(src, "Framework.Update += OnUpdate;"));   // assigned before the first read
    }

    [Fact] // [EDGE-closed-no-switch-10]
    public void MiniMode_MinimizeKeepsOpen_CloseButtonCloses()
    {
        var src = Src("Gui", "MainWindow.cs");
        int enter = Needle.At(src, "private void EnterMini()");
        Assert.DoesNotContain("IsOpen", src[enter..Needle.At(src, "\n    }", enter)]);
        int mini = Needle.At(src, "private void DrawMini(ControllerSnapshot s)");
        Assert.True(Needle.At(src, "ImGui.PushID(\"close-button\");\n        if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) IsOpen = false;", mini) > mini);
        Assert.Contains("RespectCloseHotkey = !(cue.Open && !mini.IsMini);", src);   // Esc keeps closing the mini player; only the full window's open Dances & VFX panel takes Esc first [EDGE-dances-vfx-56]
    }

    [Fact] // [AC-closed-no-switch-7]
    public void Readme_AutoplayOnlyWhileOpen_ChatWorksClosed()
    {
        var readme = System.Text.RegularExpressions.Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        Assert.Contains("When a song ends while the window is open, it picks the next song's option", readme);
        Assert.Contains("They work with the window closed too; autoplay runs only while it's open.", readme);
        Assert.Contains("While the window is closed (Esc can close it too), Cue-cumber changes no songs on its own: when a song ends it stays selected in Penumbra and the queue stops.", readme);
        Assert.Contains("Esc can close it", readme);
    }

    [Fact] // [AC-closed-no-switch-3]
    public void StoppedWhileClosed_IsShort()
    {
        Assert.True(Messages.StoppedWhileClosed.Length <= Messages.ZoneChange.Length + 5, Messages.StoppedWhileClosed);
        Assert.Contains("Play", Messages.StoppedWhileClosed);
    }

    [Fact] // [EDGE-closed-no-switch-18]
    public void StoppedWhileClosed_InEveryLocale()
    {
        var en = LocalizationTests.Load("en")["Messages.StoppedWhileClosed"].Message;
        Assert.Equal(Messages.StoppedWhileClosed, en);
        foreach (var lang in LocalizationTests.Locales.Where(l => l != "en"))
        {
            var tr = LocalizationTests.Load(lang);
            Assert.True(tr.TryGetValue("Messages.StoppedWhileClosed", out var e) && e.Message.Length > 0 && e.Message != en, lang);
        }
    }
}
