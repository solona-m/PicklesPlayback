using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>An engine over one mod "M" with songs of known length (1 minute each unless named otherwise).</summary>
internal sealed class EngineRig
{
    public readonly FakePenumbra Pen = new();
    public readonly FakeClock Clock = new();
    public readonly FakeGameState Game = new();
    public readonly QueueModel Queue = new();
    public SongLibrary Library;
    public TimeSpan Delay = TimeSpan.FromSeconds(2);
    public bool WindowOpen = true;   // the DJ's window (ClosedWindowTests)
    public readonly FakeLog Log = new();
    public readonly PlaybackEngine Engine;
    public readonly FakeSeekFiles? Seeks;

    public EngineRig(params OptionInfo[] songs) : this(null, songs) { }

    /// <summary>With seek files (SeekEngineTests).</summary>
    public EngineRig(FakeSeekFiles? seeks, params OptionInfo[] songs) : this(seeks, null, null, songs) { }

    /// <summary>With a song swap over <paramref name="emitter"/> (SongSwapEngineTests).</summary>
    public EngineRig(FakeSeekFiles? seeks, ISongEmitter? emitter, Func<bool>? swapAllowed, params OptionInfo[] songs)
    {
        Seeks = seeks;
        if (emitter != null) Swapper = new SongSwapper(emitter, Clock, swapAllowed ?? (() => true));
        Library = SongLibraryTests.Lib(Mod("M", G("M", "P", new[] { OffOpt() }.Concat(songs).ToArray()), G("M", "Q", OffOpt(), S("q (00:01:00)"))));
        Pen.Mods["M"] = new ModState(true, Sel(("P", "Off"), ("Q", "Off")));
        Engine = new PlaybackEngine(Queue, () => Library, new SongSwitcher(Pen), Pen, Clock, Game, () => Delay, () => WindowOpen, Log,
                                    seeks: seeks, swapper: Swapper, modRoot: () => Pen.Root);
    }

    public readonly SongSwapper? Swapper;

    public static EngineRig Abc() => new(S("a (00:01:00)"), S("b (00:01:00)"), S("c (00:01:00)"));

    public Guid Add(string option, string group = "P")
    {
        Queue.Add(new[] { new SongKey("M", group, option) });
        return Queue.Entries[^1].EntryId;
    }

    public Guid[] AddAll(params string[] options) => options.Select(o => Add(o)).ToArray();

    /// <summary>One framework update: commands, then tick.</summary>
    public void Frame(params Cmd[] commands)
    {
        Engine.ApplyFrame(commands);
        Engine.Tick();
    }

    public void Wait(double seconds, double step = 0.25)
    {
        for (double t = 0; t < seconds - 1e-9; t += step)
        {
            Clock.Advance(Math.Min(step, seconds - t));
            Frame();
        }
    }

    public string? Selected => Pen.Selected("M", "P");
    public int SetCalls => Pen.Calls.Count(c => c.StartsWith("Set M/P="));
}

public class PlaybackEngineTests
{
    private static readonly Cmd PlayCmd = new Cmd.Play();
    private static readonly Cmd NextCmd = new Cmd.Next();
    private static readonly Cmd PrevCmd = new Cmd.Previous();
    private static readonly Cmd StopCmd = new Cmd.Stop();

    [Fact] // [AC-playback-plugin-5][EDGE-playback-plugin-15][EDGE-playback-plugin-138]
    public void ManualPlay_FirstEntryFails_RetryWaitsDelay()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Pen.FailSetOption["a (00:01:00)"] = 5;
        r.Frame(PlayCmd);   // a fails; the retry picks b as autoplay would
        r.Frame();
        Assert.Equal("b (00:01:00)", r.Selected);
        Assert.Equal(0, r.Pen.Redraws);
        r.Wait(1.5);
        Assert.Equal(0, r.Pen.Redraws);
        r.Wait(1);
        Assert.Equal(1, r.Pen.Redraws);
    }

    [Fact] // [AC-playback-plugin-5][EDGE-playback-plugin-14][EDGE-playback-plugin-138][AC-end-as-stop-4]
    public void AllFailedWhilePlaying_AutoplayChain_OffRedrawsNextFrame()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(1, r.Pen.Redraws);
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Pen.FailSetOption["c (00:01:00)"] = 5;
        for (int i = 0; i < 2000 && !r.Engine.Stopping; i++) { r.Clock.Advance(0.25); r.Frame(); }   // a ends; b and c fail
        Assert.True(r.Engine.Stopping);
        Assert.True(r.Engine.TakeQueueEnd());   // autoplay ran out: acts as Stop
        Assert.Equal(Messages.AllFailed, r.Engine.Message);
        Assert.Equal(1, r.Pen.Redraws);
        r.Frame();   // no clock advance
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(Messages.AllFailed, r.Engine.Message);
    }

    [Fact] // [EDGE-playback-plugin-14][EDGE-playback-plugin-138][EDGE-end-as-stop-10]
    public void CommandChainAllFailed_SilenceStillWaitsDelay()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Pen.FailSetOption["c (00:01:00)"] = 5;
        r.Frame(NextCmd);   // a command chain: b fails, its retry c fails
        for (int i = 0; i < 2000 && !r.Engine.Stopping; i++) { r.Clock.Advance(0.25); r.Frame(); }
        Assert.True(r.Engine.Stopping);
        Assert.False(r.Engine.TakeQueueEnd());
        Assert.Equal(Messages.AllFailed, r.Engine.Message);
        int redraws = r.Pen.Redraws;
        r.Wait(1.5);
        Assert.Equal(redraws, r.Pen.Redraws);   // the removal's redraw waits the autoplay delay
        r.Wait(0.75);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [AC-playback-plugin-5]
    public void Play_SelectsNow_RedrawsNextFrameWithoutDelay_ClockStartsAtRedraw()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        Assert.Equal("a (00:01:00)", r.Selected);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
        Assert.Equal(0, r.Pen.Redraws);
        r.Frame(); // no clock advance: the switch delay is only for autoplay
        Assert.Equal(1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        Assert.Equal(TimeSpan.Zero, r.Engine.Snapshot().Elapsed);
    }

    [Fact] // [AC-playback-plugin-5][EDGE-playback-plugin-25][EDGE-playback-plugin-138]
    public void ZeroDelay_RedrawNextTickNotSameTick()
    {
        var r = EngineRig.Abc();
        r.Delay = TimeSpan.Zero;
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        Assert.Equal(0, r.Pen.Redraws);
        r.Frame();
        Assert.Equal(1, r.Pen.Redraws);
    }

    [Fact] // [AC-playback-plugin-5][EDGE-playback-plugin-25]
    public void DelayChange_AppliesToNextSwitch()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        r.Delay = TimeSpan.FromSeconds(5);
        r.Wait(60); // a ends: autoplay switches to b with the new delay
        Assert.Equal("b (00:01:00)", r.Selected);
        r.Wait(4.9);
        Assert.Equal(1, r.Pen.Redraws);
        r.Wait(0.2);
        Assert.Equal(2, r.Pen.Redraws);
    }

    [Fact] // [AC-playback-plugin-6][EDGE-playback-plugin-138]
    public void SongEnds_AdvancesToNext_SameSequence()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        r.Wait(59.75);
        Assert.Equal("a (00:01:00)", r.Selected);
        r.Wait(0.25);
        Assert.Equal("b (00:01:00)", r.Selected);
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
        r.Wait(1.75);
        Assert.Equal(1, r.Pen.Redraws); // autoplay keeps the delay
        r.Wait(0.25);
        Assert.Equal(2, r.Pen.Redraws);
    }

    [Fact] // [AC-playback-plugin-6][EDGE-playback-plugin-22][AC-end-as-stop-1]
    public void LastSongEnds_SilencesAndRedrawsNextFrame_Idle()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();   // playing from t = 0
        r.Wait(60);   // a ends: Off at once, as Stop does
        Assert.Equal("Off", r.Selected);
        Assert.True(r.Engine.Snapshot().Stopping);
        Assert.Equal(1, r.Pen.Redraws);
        r.Frame();   // no clock advance: the silence redraw comes on the next frame, not after the delay
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [EDGE-playback-plugin-22]
    public void NextOnLast_Stops()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(2);
        r.Frame(NextCmd);
        Assert.Equal("Off", r.Selected);
        r.Wait(2);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [EDGE-playback-plugin-22]
    public void PreviousOnFirst_Restarts()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(10);
        int sets = r.SetCalls;
        r.Frame(PrevCmd);
        Assert.Equal(ids[0], r.Engine.CurrentEntryId);
        Assert.Equal(sets + 1, r.SetCalls);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
    }

    [Fact] // [AC-playback-plugin-6][EDGE-playback-plugin-8]
    public void UnknownLength_NeverAutoAdvances_NextWorks()
    {
        var r = new EngineRig(S("nolen"), S("b (00:01:00)"));
        r.AddAll("nolen", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(600, step: 5);
        Assert.Equal("nolen", r.Selected);
        Assert.Null(r.Engine.Snapshot().Length);
        r.Frame(NextCmd);
        Assert.Equal("b (00:01:00)", r.Selected);
    }

    [Fact] // [AC-playback-plugin-7]
    public void Stop_SetsOffAndRedrawsNextFrame()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(5);
        r.Frame(StopCmd);
        Assert.Equal("Off", r.Selected);
        Assert.Equal(1, r.Pen.Redraws);
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [AC-playback-plugin-7]
    public void Previous_GoesBackOnePlayable()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(new Cmd.Play(ids[2]));
        r.Wait(2);
        r.Frame(PrevCmd);
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-24]
    public void NextMashed_EachRedrawsNextFrame()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        Assert.Equal(1, r.Pen.Redraws);
        r.Frame(NextCmd);
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
        r.Frame(NextCmd);
        Assert.Equal(ids[2], r.Engine.CurrentEntryId);
        r.Frame();
        Assert.Equal(3, r.Pen.Redraws);
        Assert.Equal("c (00:01:00)", r.Selected);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-24]
    public void ManyCommandsInOneFrame_OneSelect()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(3);
        int before = r.SetCalls;
        r.Frame(NextCmd, NextCmd, PrevCmd);
        Assert.Equal(before + 1, r.SetCalls);
        Assert.Equal("b (00:01:00)", r.Selected);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-24]
    public void PlayDuringAutoplaySwitch_RedrawsNextFrame()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        r.Wait(60); // autoplay to b, redraw due in 2 s
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);
        r.Wait(0.5);
        Assert.Equal(1, r.Pen.Redraws);
        r.Frame(new Cmd.Play(ids[2]));
        r.Frame();
        Assert.Equal(2, r.Pen.Redraws);
        Assert.Equal("c (00:01:00)", r.Selected);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-56]
    public void SwitchingSameTarget_NoSelect_RedrawAtUnchanged()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Frame();
        r.Wait(60); // autoplay to b, redraw due in 2 s
        r.Wait(1);
        int writes = r.Pen.WriteCalls;
        r.Frame(new Cmd.Play(ids[1]));
        Assert.Equal(writes, r.Pen.WriteCalls);
        r.Wait(0.75);
        Assert.Equal(1, r.Pen.Redraws);
        r.Wait(0.25);
        Assert.Equal(2, r.Pen.Redraws);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-56]
    public void PlayFromPlaying_AlwaysSwitches()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(5);
        int sets = r.SetCalls;
        r.Frame(PlayCmd);
        Assert.Equal(sets + 1, r.SetCalls);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-56][EDGE-stop-removes-temp-18][AC-stop-removes-temp-1]
    public void StopThenNextSameFrame_SelectsNext_NoSilence()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(5);
        r.Frame(StopCmd, NextCmd);
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);
        Assert.DoesNotContain("Restore", r.Pen.Calls);
        Assert.Equal("b (00:01:00)", r.Selected);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-56][EDGE-stop-removes-temp-18][AC-stop-removes-temp-1]
    public void NextThenStopSameFrame_SilenceOnly()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(5);
        r.Frame(NextCmd, StopCmd);
        Assert.Equal("Off", r.Selected);
        Assert.Single(r.Pen.Calls, c => c == "Restore");
        Assert.DoesNotContain("Set M/P=b (00:01:00)", r.Pen.Calls);
    }

    [Fact] // [AC-playback-plugin-7][EDGE-playback-plugin-56]
    public void NextThenPreviousSameFrame_FromPlaying_RestartsCurrent()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(5);
        int sets = r.SetCalls;
        r.Frame(NextCmd, PrevCmd);
        Assert.Equal(ids[0], r.Engine.CurrentEntryId);
        Assert.Equal(sets + 1, r.SetCalls);
    }

    [Fact] // [AC-playback-plugin-8][EDGE-playback-plugin-4]
    public void PenumbraUnavailableWhilePlaying_Interrupted_NoFurtherIpc()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(5);
        r.Pen.Status = PenumbraStatus.Missing;
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        int calls = r.Pen.Calls.Count;
        r.Wait(300, step: 1);
        Assert.Equal(calls, r.Pen.Calls.Count);
    }

    [Fact] // [AC-playback-plugin-8][EDGE-playback-plugin-4]
    public void PlayAfterInterrupt_RestartsCurrent()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(new Cmd.Play(ids[1]));
        r.Wait(5);
        r.Pen.Status = PenumbraStatus.Missing;
        r.Frame();
        r.Pen.Status = PenumbraStatus.Available;
        r.Frame(PlayCmd);
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
    }

    [Fact] // [AC-playback-plugin-8][EDGE-playback-plugin-5]
    public void PlayerAbsentWhilePlaying_Interrupted()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(5);
        r.Game.PlayerPresent = false;
        r.Frame();
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Equal(Messages.ZoneChange, r.Engine.Message);
    }

    [Fact] // [EDGE-playback-plugin-6]
    public void PlayerAbsentAtRedraw_Held_FiresWhenPresent()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Game.PlayerPresent = false;
        r.Wait(5);
        Assert.Equal(0, r.Pen.Redraws);
        Assert.True(r.Engine.Snapshot().WaitingForCharacter);
        r.Game.PlayerPresent = true;
        r.Frame();
        Assert.Equal(1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
    }

    [Fact] // [EDGE-playback-plugin-6]
    public void StopCancelsHeldRedraw()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Game.PlayerPresent = false;
        r.Wait(5);
        r.Frame(StopCmd);
        Assert.Equal("Off", r.Selected);
        r.Game.PlayerPresent = true;
        r.Wait(2);
        Assert.Equal(1, r.Pen.Redraws); // the one silence redraw, never the song's
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
    }

    [Fact] // [EDGE-playback-plugin-7]
    public void PlayWithInvalidObject_NoSettingChanges_Message()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Pen.Lookup = CollectionLookup.NoCharacter;
        r.Frame(PlayCmd);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(Messages.NoCharacter, r.Engine.Message);
        Assert.Equal(new[] { "Collection" }, r.Pen.Calls);
    }

    [Fact] // [AC-playback-plugin-9][EDGE-playback-plugin-12]
    public void StaleEntries_SkippedByAutoAdvanceNextPrevious()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "gone", "c (00:01:00)");
        r.Queue.Revalidate(r.Library);
        Assert.Equal(EntryStatus.Stale, r.Queue.Entries[1].Status);
        r.Frame(PlayCmd);
        r.Wait(2);
        r.Frame(NextCmd);
        Assert.Equal(ids[2], r.Engine.CurrentEntryId);
        r.Wait(2);
        r.Frame(PrevCmd);
        Assert.Equal(ids[0], r.Engine.CurrentEntryId);
    }

    [Fact] // [EDGE-playback-plugin-12]
    public void PlayOnStaleEntry_Message()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("gone");
        r.Frame(new Cmd.Play(ids[0]));
        Assert.Equal(Messages.EntryStale, r.Engine.Message);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Empty(r.Pen.Calls);
    }

    [Fact] // [AC-playback-plugin-9][EDGE-playback-plugin-43]
    public void DuplicateFlaggedEntry_Skipped()
    {
        var r = new EngineRig(S("dup (00:01:00)"), S("dup (00:01:00)"), S("z (00:01:00)"));
        var ids = r.AddAll("dup (00:01:00)", "z (00:01:00)");
        r.Frame(PlayCmd);
        Assert.Equal(ids[0], r.Engine.CurrentEntryId); // the key resolves to the first, playable copy
        Assert.Equal("dup (00:01:00)", r.Selected);
    }

    [Fact] // [EDGE-playback-plugin-14]
    public void AllFail_BoundedAttempts_OnePerFrame_IdleWithMessage()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        foreach (var o in new[] { "a (00:01:00)", "b (00:01:00)", "c (00:01:00)" }) r.Pen.FailSetOption[o] = 5;
        r.Frame(PlayCmd);
        Assert.Equal(1, r.SetCalls);
        r.Frame();
        Assert.Equal(2, r.SetCalls);
        r.Frame();
        Assert.Equal(3, r.SetCalls);
        r.Wait(10, step: 1);
        Assert.Equal(3, r.SetCalls);
        Assert.DoesNotContain("Restore", r.Pen.Calls);   // Play from Idle that fails goes idle without a removal
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(Messages.AllFailed, r.Engine.Message);
        Assert.All(r.Queue.Entries, e => Assert.Equal(EntryStatus.Failed, e.Status));
    }

    [Fact] // [EDGE-playback-plugin-15]
    public void SetOptionError_EntryFailed_NextTried_NoRedrawForFailed()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Pen.FailSetOption["b (00:01:00)"] = 5;
        r.Frame(PlayCmd);
        r.Wait(2);
        r.Frame(NextCmd);
        Assert.Equal(EntryStatus.Failed, r.Queue.Entries[1].Status);
        Assert.Equal(1, r.Pen.Redraws);
        r.Frame();
        Assert.Equal(ids[2], r.Engine.CurrentEntryId);
        r.Wait(2);
        Assert.Equal(2, r.Pen.Redraws);
    }

    [Fact] // [EDGE-playback-plugin-15]
    public void ManualPlayOfFailingEntry_ErrorOnly()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Pen.FailSetOption["a (00:01:00)"] = 5;
        r.Frame(new Cmd.Play(ids[0]));
        r.Wait(3);
        Assert.Equal(1, r.SetCalls);
        Assert.DoesNotContain("Restore", r.Pen.Calls);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Contains("song option", r.Engine.Message);
    }

    [Fact] // [EDGE-playback-plugin-23]
    public void PlayEmptyQueue_NoIpc()
    {
        var r = EngineRig.Abc();
        r.Frame(PlayCmd);
        Assert.Empty(r.Pen.Calls);
        Assert.Equal(Messages.NothingPlayable, r.Engine.Message);
    }

    [Fact] // [EDGE-playback-plugin-23]
    public void PlayAllStale_Message()
    {
        var r = EngineRig.Abc();
        r.AddAll("x", "y");
        r.Queue.Revalidate(r.Library);
        r.Frame(PlayCmd);
        Assert.Empty(r.Pen.Calls);
        Assert.Equal(Messages.NothingPlayable, r.Engine.Message);
    }

    [Fact] // [EDGE-playback-plugin-36]
    public void LateTick_AdvancesOnce()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(2);
        r.Clock.Advance(400); // a long stall
        r.Frame();
        Assert.Equal(ids[1], r.Engine.CurrentEntryId);
        Assert.Equal(PlaybackState.Switching, r.Engine.State);
    }

    [Fact] // [AC-playback-plugin-8][EDGE-playback-plugin-55]
    public void InterruptedNext_NoNextPlayable_TurnsTheSongOff()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(3);
        r.Game.PlayerPresent = false;
        r.Frame();
        int calls = r.Pen.Calls.Count;
        r.Game.PlayerPresent = true;
        r.Frame(NextCmd);
        Assert.True(r.Engine.Stopping);
        r.Wait(3);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Equal(new[] { "Collection", "Restore", "Redraw" }, r.Pen.Calls.Skip(calls));
    }

    [Fact] // [AC-playback-plugin-8][EDGE-playback-plugin-55]
    public void InterruptedPlay_NoCollection_StaysInterruptedWithMessage()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(3);
        r.Game.PlayerPresent = false;
        r.Frame();
        r.Game.PlayerPresent = true;
        r.Pen.Lookup = CollectionLookup.Found(Guid.Empty);
        r.Frame(PlayCmd);
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Equal(Messages.NoCollection, r.Engine.Message);
    }

    [Fact] // [AC-playback-plugin-8][EDGE-playback-plugin-55]
    public void Interrupted_ManyTicks_NoIpc()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(3);
        r.Game.PlayerPresent = false;
        r.Frame();
        r.Game.PlayerPresent = true;
        int calls = r.Pen.Calls.Count;
        r.Wait(200, step: 1);
        Assert.Equal(calls, r.Pen.Calls.Count);
    }

    [Fact] // [EDGE-playback-plugin-57]
    public void Switching_SnapshotShowsNewTargetAtZero()
    {
        var r = EngineRig.Abc();
        r.AddAll("a (00:01:00)", "b (00:02:00)");
        r.Frame(PlayCmd);
        r.Wait(30);
        r.Frame(NextCmd);
        var s = r.Engine.Snapshot();
        Assert.Equal(PlaybackState.Switching, s.State);
        Assert.Equal(TimeSpan.Zero, s.Elapsed);
        Assert.Equal("b", s.Song!.Parsed.Base);
        Assert.Equal(TimeSpan.Zero, s.RedrawIn); // manual: no delay
        r.Frame(PrevCmd);
        r.Frame();
        r.Wait(60); // a ends: autoplay to b shows the delay
        s = r.Engine.Snapshot();
        Assert.Equal(PlaybackState.Switching, s.State);
        Assert.Equal("b", s.Song!.Parsed.Base);
        Assert.Equal(TimeSpan.FromSeconds(2), s.RedrawIn);
    }

    [Fact] // [AC-stop-removes-temp-3]
    public void StopOnGroupWithoutOff_RestoresAndRedraws()
    {
        var r = new EngineRig(S("a (00:01:00)"));
        r.Library = SongLibraryTests.Lib(Mod("M", G("M", "P", S("a (00:01:00)"), S("other (00:01:00)"))));
        r.AddAll("a (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(3);
        int calls = r.Pen.Calls.Count, redraws = r.Pen.Redraws;
        r.Frame(StopCmd);
        Assert.Equal(new[] { "Collection", "Restore" }, r.Pen.Calls.Skip(calls));
        Assert.Equal(redraws, r.Pen.Redraws);   // the redraw comes on the next frame
        r.Frame();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, r.Engine.State);
        Assert.Null(r.Engine.Message);
    }

    // [AC-playback-plugin-7][EDGE-playback-plugin-47] the transition table, one row per state x command
    [Theory]
    [InlineData("Idle", "Play", "Switching", 0)]
    [InlineData("Idle", "Next", "Switching", 0)]
    [InlineData("Idle", "Previous", "Idle", -1)]
    [InlineData("Idle", "Stop", "Idle", -1)]
    [InlineData("IdleAfterA", "Play", "Switching", 1)]
    [InlineData("IdleAfterA", "Next", "Switching", 1)]
    [InlineData("IdleAfterA", "Previous", "Switching", 0)]
    [InlineData("Playing", "Play", "Switching", 1)]
    [InlineData("Playing", "Next", "Switching", 2)]
    [InlineData("Playing", "Previous", "Switching", 0)]
    [InlineData("Playing", "Stop", "Switching", -1)]
    [InlineData("Interrupted", "Play", "Switching", 1)]
    [InlineData("Interrupted", "Next", "Switching", 2)]
    [InlineData("Interrupted", "Previous", "Switching", 0)]
    [InlineData("Interrupted", "Stop", "Switching", -1)]
    public void TransitionTable(string start, string command, string expectedState, int expectedIndex)
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        switch (start)
        {
            case "IdleAfterA":
                r.Frame(new Cmd.Play(ids[0])); r.Wait(3); r.Frame(StopCmd); r.Wait(3);
                break;
            case "Playing":
                r.Frame(new Cmd.Play(ids[1])); r.Wait(3);
                break;
            case "Interrupted":
                r.Frame(new Cmd.Play(ids[1])); r.Wait(3); r.Game.PlayerPresent = false; r.Frame(); r.Game.PlayerPresent = true;
                break;
        }
        Cmd cmd = command switch { "Play" => PlayCmd, "Next" => NextCmd, "Previous" => PrevCmd, _ => StopCmd };
        int callsBefore = r.Pen.Calls.Count;
        r.Engine.ApplyFrame(new[] { cmd });
        Assert.Equal(expectedState, r.Engine.State.ToString());
        if (expectedIndex >= 0) Assert.Equal(ids[expectedIndex], r.Engine.CurrentEntryId);
        if (start == "Interrupted" && command == "Stop") Assert.Equal(new[] { "Collection", "Restore" }, r.Pen.Calls.Skip(callsBefore));   // [AC-cue-issues-3] the song was left on
    }

    [Fact] // [AC-playback-plugin-12][AC-song-seek-1]
    public void TransportCommands_IncludeSeek()
    {
        var kinds = typeof(Cmd).GetNestedTypes().Where(t => t.IsSubclassOf(typeof(Cmd))).Select(t => t.Name).OrderBy(n => n);
        Assert.Equal(new[] { "Next", "Play", "Previous", "Seek", "Stop" }, kinds);
    }

    [Fact] // [EDGE-playback-plugin-59]
    public void GeneralErrorOnAutoAdvance_Interrupted_NoEntryBlamed_NoRetry()
    {
        var r = EngineRig.Abc();
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(PlayCmd);
        r.Wait(3);
        Assert.Equal(PlaybackState.Playing, r.Engine.State);
        r.Pen.FailSetOption["b (00:01:00)"] = 17; // SystemDisposed: Penumbra's fault, not the song's
        r.Wait(60);
        Assert.Equal(PlaybackState.Interrupted, r.Engine.State);
        Assert.Equal(EntryStatus.Ok, r.Queue.Find(ids[1])!.Status);
        int writes = r.Pen.WriteCalls;
        r.Wait(30);
        Assert.Equal(writes, r.Pen.WriteCalls);
        Assert.NotNull(r.Engine.Message);
    }
}
