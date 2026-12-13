using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Headphone mode's state machine (docs/design/headphone-mode.md), with fake audio, runner and disposer.</summary>
public class SongPreviewTests
{
    private const string Root = "C:\\mods";
    private readonly FakePreviewAudio audio = new();
    private readonly FakeLog log = new();
    private readonly PreviewRunner runner = new();
    private readonly PreviewDisposer disposer = new();
    private readonly byte[] scd;
    private readonly int oggStart, oggLength;
    private Func<Song, string, CancellationToken, PreviewRead> read;

    public SongPreviewTests()
    {
        (scd, oggStart, oggLength) = ScdFixtures.Wrap(VorbisFixture.Ogg(), ScdLayout.A);
        read = (_, _, _) => new PreviewRead(scd, PreviewFailure.None);
    }

    private SongPreview Make(TimeSpan? wait = null) =>
        new(audio, log, runner.Run, (s, r, t) => read(s, r, t), disposer.Dispose, wait);

    private static Song SongN(int n) => VorbisFixture.SongOf("M", "s.scd", $"Song {n} - Test (00:00:01)");

    /// <summary>Press, run the job, apply it.</summary>
    private static void PlayNow(SongPreview p, PreviewRunner runner, Song song, int volume = 50)
    {
        p.Toggle(song, song.Parsed.Base, Root);
        runner.RunAll();
        p.Update(volume);
    }

    [Fact] // [AC-headphone-mode-1]
    public void Toggle_IdleSong_ReadsExtractsOpensAndPlays()
    {
        var p = Make();
        var song = SongN(1);
        p.Toggle(song, "Song 1", Root);
        Assert.Equal(PreviewState.Loading, p.View.State);
        Assert.Empty(audio.Opened);   // nothing on the UI thread
        runner.RunAll();
        Assert.Equal(scd.AsSpan(oggStart, oggLength).ToArray(), Assert.Single(audio.Opened));
        Assert.Equal(0, audio.Sounds[0].Plays);   // opened, not played, until the frame applies it
        p.Update(50);
        Assert.Equal(1, audio.Sounds[0].Plays);
        Assert.Equal(0.5f, audio.Sounds[0].LastVolume);
        Assert.Equal(new PreviewView(PreviewState.Playing, song.Key, "Song 1", PreviewFailure.None), p.View);
        Assert.True(p.IsActive(song.Key));
    }

    [Fact] // [AC-headphone-mode-3][EDGE-headphone-mode-2]
    public void Toggle_ActiveKey_Stops_RetiresSound()
    {
        var p = Make();
        var song = SongN(1);
        PlayNow(p, runner, song);
        p.Toggle(song, "Song 1", Root);
        Assert.Equal(PreviewState.Idle, p.View.State);
        Assert.Equal(0f, audio.Sounds[0].LastVolume);   // silent at once
        Assert.Equal(0, audio.Sounds[0].Disposals);     // not on the frame
        disposer.RunAll();
        Assert.Equal(1, audio.Sounds[0].Disposals);

        // pressed again while its device opens: stop; the job closes the sound it opened, never played
        p.Toggle(song, "Song 1", Root);
        audio.DuringOpen = () => p.Toggle(song, "Song 1", Root);
        runner.RunAll();
        Assert.Equal(PreviewState.Idle, p.View.State);
        p.Update(50);
        disposer.RunAll();
        Assert.Equal(2, audio.Sounds.Count);
        Assert.Equal(0, audio.Sounds[1].Plays);
        Assert.Equal(1, audio.Sounds[1].Disposals);
        Assert.Equal(1, audio.Sounds[0].Plays);
    }

    [Fact] // [AC-headphone-mode-4][EDGE-headphone-mode-1]
    public void Toggle_OtherSongWhilePlaying_SwitchesAndRetiresOld()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        PlayNow(p, runner, SongN(2));
        disposer.RunAll();
        Assert.Equal(1, audio.Sounds[0].Disposals);
        Assert.Equal(1, audio.Sounds[1].Plays);
        Assert.Equal(SongN(2).Key, p.View.Key);
        Assert.False(p.IsActive(SongN(1).Key));
    }

    [Fact] // [AC-headphone-mode-4][EDGE-headphone-mode-1]
    public void Toggle_OtherSongWhileLoading_StaleSoundNeverPlays_LatestPlays()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        audio.DuringOpen = () => p.Toggle(SongN(2), "Song 2", Root);   // pressed while song 1's device opens
        runner.RunAll();   // the first job, cancelled after Open
        Assert.Equal(1, runner.Invoked);   // one job at a time: the second waits
        Assert.Equal(SongN(2).Key, p.View.Key);
        p.Update(50);      // drains it, starts the queued one
        Assert.Equal(2, runner.Invoked);
        runner.RunAll();
        p.Update(50);
        disposer.RunAll();
        Assert.Equal(2, audio.Sounds.Count);
        Assert.Equal(0, audio.Sounds[0].Plays);
        Assert.Equal(1, audio.Sounds[0].Disposals);
        Assert.Equal(1, audio.Sounds[1].Plays);
        Assert.Equal(PreviewState.Playing, p.View.State);
        Assert.Equal("Song 2", p.View.Title);
    }

    [Fact] // [EDGE-headphone-mode-3]
    public void RapidToggles_OneJobAtATime_OnlyLastSurvives_AllStaleRetired()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        audio.DuringOpen = () => { for (int i = 2; i <= 8; i++) p.Toggle(SongN(i), $"Song {i}", Root); };
        runner.RunAll();
        Assert.Equal(1, runner.Invoked);
        for (int round = 0; round < 4; round++) { runner.RunAll(); p.Update(50); }
        disposer.RunAll();
        Assert.Equal(2, runner.Invoked);   // the first (cancelled) and the last; the ones between never ran
        Assert.Equal(SongN(8).Key, p.View.Key);
        Assert.Equal(PreviewState.Playing, p.View.State);
        var played = audio.Sounds.Where(s => s.Plays > 0).ToList();
        Assert.Single(played);
        Assert.Equal(2, audio.Sounds.Count);   // song 1's, opened before the presses, and song 8's
        Assert.All(audio.Sounds.Except(played), s => Assert.Equal(1, s.Disposals));
    }

    [Fact] // [EDGE-headphone-mode-4]
    public void IsActive_NewSongInstanceSameKey_True()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        var rescanned = SongN(1);   // a new record with the same key
        Assert.True(p.IsActive(rescanned.Key));
        p.Toggle(rescanned, "Song 1", Root);   // and pressing it stops
        Assert.Equal(PreviewState.Idle, p.View.State);
    }

    [Fact] // [AC-headphone-mode-5][EDGE-headphone-mode-16]
    public void Update_AppliesVolumeEachFrame_ZeroKeepsPlaying()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        p.Update(80);
        Assert.Equal(0.8f, audio.Sounds[0].LastVolume);
        p.Update(0);
        Assert.Equal(0f, audio.Sounds[0].LastVolume);
        Assert.Equal(PreviewState.Playing, p.View.State);
        p.Update(250);
        Assert.Equal(1f, audio.Sounds[0].LastVolume);
        p.Update(-5);
        Assert.Equal(0f, audio.Sounds[0].LastVolume);
    }

    [Fact] // [AC-headphone-mode-6]
    public void Update_SoundFinished_GoesIdle_RetiresSound_ButtonBackToPlay()
    {
        var p = Make();
        var song = SongN(1);
        PlayNow(p, runner, song);
        audio.Sounds[0].Finished = true;
        p.Update(50);
        Assert.Equal(PreviewState.Idle, p.View.State);
        Assert.False(p.IsActive(song.Key));
        disposer.RunAll();
        Assert.Equal(1, audio.Sounds[0].Disposals);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-15]
    public void Update_SoundFailedMidway_FailedPlaybackFailed_Retired()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        audio.Sounds[0].Failed = true;
        audio.Sounds[0].Finished = true;
        p.Update(50);
        Assert.Equal(PreviewState.Failed, p.View.State);
        Assert.Equal(PreviewFailure.PlaybackFailed, p.View.Failure);
        Assert.Equal(SongN(1).Parsed.Base, p.View.Title);
        disposer.RunAll();
        Assert.Equal(1, audio.Sounds[0].Disposals);
        Assert.Contains(log.Lines, l => l.Level == "Info" && l.Text.Contains("PlaybackFailed"));
    }

    [Theory] // [AC-headphone-mode-7][EDGE-headphone-mode-14]
    [InlineData("NoDevice")]
    [InlineData("Unsupported")]
    public void Open_ThrowsPreviewOpen_FailedWithThatReason(string failureName)
    {
        var failure = Enum.Parse<PreviewFailure>(failureName);
        audio.Throw = new PreviewOpenException(failure);
        var p = Make();
        PlayNow(p, runner, SongN(1));
        Assert.Equal(PreviewState.Failed, p.View.State);
        Assert.Equal(failure, p.View.Failure);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-26]
    public void Open_ThrowsUnexpected_FailedFault_UpdateNeverThrows()
    {
        audio.Throw = new InvalidCastException("boom");
        var p = Make();
        PlayNow(p, runner, SongN(1));
        Assert.Equal(PreviewFailure.Fault, p.View.Failure);
        p.Update(50);   // still fine
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("boom"));   // no exception message in the log
    }

    [Theory] // [AC-headphone-mode-7][EDGE-headphone-mode-10][EDGE-headphone-mode-12]
    [InlineData("NoSongFile")]
    [InlineData("UnsafeSource")]
    [InlineData("TooBig")]
    [InlineData("ReadFailed")]
    public void ReadFailure_FailedWithThatReason_NothingOpened(string failureName)
    {
        var failure = Enum.Parse<PreviewFailure>(failureName);
        read = (_, _, _) => new PreviewRead(null, failure);
        var p = Make();
        PlayNow(p, runner, SongN(1));
        Assert.Equal(failure, p.View.Failure);
        Assert.Empty(audio.Opened);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-12]
    public void NotAnScd_Unsupported_NothingOpened()
    {
        read = (_, _, _) => new PreviewRead(new byte[500], PreviewFailure.None);
        var p = Make();
        PlayNow(p, runner, SongN(1));
        Assert.Equal(PreviewFailure.Unsupported, p.View.Failure);
        Assert.Empty(audio.Opened);
    }

    [Fact] // [EDGE-headphone-mode-6]
    public void Toggle_NoModRoot_FailedFault_NoJob()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", null);
        Assert.Equal(PreviewFailure.Fault, p.View.Failure);
        Assert.Equal(0, runner.Invoked);
    }

    [Fact] // [AC-headphone-mode-8][EDGE-headphone-mode-20]
    public void Stop_WhileLoading_JobSoundNeverPlays()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        audio.DuringOpen = p.Stop;   // stopped while the device opens
        runner.RunAll();             // the job sees the cancel after Open and closes its own sound
        Assert.Equal(PreviewState.Idle, p.View.State);
        var sound = Assert.Single(audio.Sounds);
        Assert.Equal(1, sound.Disposals);   // by the job itself, before any frame
        p.Update(50);
        disposer.RunAll();
        Assert.Equal(0, sound.Plays);
        Assert.Equal(1, sound.Disposals);
        Assert.Equal(PreviewState.Idle, p.View.State);
    }

    [Fact] // [AC-headphone-mode-8][EDGE-headphone-mode-20]
    public void Stop_AfterJobFinishedButBeforeFrame_SoundRetiredNeverPlayed()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        runner.RunAll();   // opened while still current
        p.Stop();          // then stopped before a frame applied it
        p.Update(50);
        disposer.RunAll();
        Assert.Equal(0, audio.Sounds[0].Plays);
        Assert.Equal(1, audio.Sounds[0].Disposals);
    }

    [Fact] // [AC-headphone-mode-8][EDGE-headphone-mode-17]
    public void Dispose_DuringLoad_LateJobSoundDisposedNeverPlayed()
    {
        var p = Make(TimeSpan.FromMilliseconds(50));
        p.Toggle(SongN(1), "Song 1", Root);
        audio.DuringOpen = p.Dispose;   // unloaded while the device opens: the job closes its own sound
        runner.RunAll();
        p.Update(50);
        var sound = Assert.Single(audio.Sounds);
        Assert.Equal(0, sound.Plays);
        Assert.Equal(1, sound.Disposals);
    }

    [Fact] // [AC-headphone-mode-8][EDGE-headphone-mode-17]
    public void Dispose_AfterOpenBeforeJobCompletes_LateContinuationDisposes_WaitCoversIt()
    {
        var p = Make(TimeSpan.FromMilliseconds(50));
        p.Toggle(SongN(1), "Song 1", Root);
        runner.BeforeComplete = p.Dispose;   // the job got its sound past every cancel check; unload lands before it completes
        runner.RunAll();
        var sound = Assert.Single(audio.Sounds);
        Assert.Equal(0, sound.Plays);
        Assert.Equal(1, sound.Disposals);   // by the late continuation
        // the unload waited on that continuation (the job hadn't finished, so the bounded wait ran out)
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("didn't close in time"));
        p.Update(50);
        Assert.Equal(0, sound.Plays);
    }

    [Fact] // [AC-headphone-mode-8][EDGE-headphone-mode-17]
    public void Dispose_WhilePlaying_DisposesSynchronously()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        int me = Environment.CurrentManagedThreadId;
        p.Dispose();
        Assert.Equal(1, audio.Sounds[0].Disposals);
        Assert.Equal(me, audio.Sounds[0].DisposeThread);
    }

    [Fact] // [EDGE-headphone-mode-18]
    public void DisposeTwice_AndCallsAfterDispose_NoOp()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        p.Dispose();
        p.Dispose();
        p.Toggle(SongN(2), "Song 2", Root);
        p.Update(50);
        p.Stop();
        Assert.Equal(1, runner.Invoked);
        Assert.Equal(1, audio.Sounds[0].Disposals);
    }

    [Fact] // [EDGE-headphone-mode-19]
    public void Update_AfterGap_FinishedMeanwhile_Idle()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        audio.Sounds[0].Finished = true;   // ended while no frame ran (the UI was hidden)
        p.Update(50);
        Assert.Equal(PreviewState.Idle, p.View.State);
    }

    [Fact] // [EDGE-headphone-mode-24]
    public void Failed_PersistsUntilStopOrNextPress_PressSameRetries()
    {
        audio.Throw = new PreviewOpenException(PreviewFailure.NoDevice);
        var p = Make();
        var song = SongN(1);
        PlayNow(p, runner, song);
        p.Update(50);
        p.Update(50);
        Assert.Equal(PreviewState.Failed, p.View.State);
        Assert.False(p.IsActive(song.Key));
        audio.Throw = null;
        PlayNow(p, runner, song);   // the failed song pressed again: retried
        Assert.Equal(PreviewState.Playing, p.View.State);

        audio.Throw = new PreviewOpenException(PreviewFailure.NoDevice);
        PlayNow(p, runner, SongN(2));
        p.Stop();   // Stop dismisses a failure
        Assert.Equal(PreviewState.Idle, p.View.State);
    }

    [Fact] // [EDGE-headphone-mode-30]
    public void Stop_Switch_Finish_DisposeOnDisposer_NotOnCaller()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        PlayNow(p, runner, SongN(2));    // switch
        p.Stop();                         // stop
        PlayNow(p, runner, SongN(3));
        audio.Sounds[2].Finished = true;  // finish
        p.Update(50);
        Assert.All(audio.Sounds, s => Assert.Equal(0, s.Disposals));   // none on the frame
        Assert.Equal(3, disposer.Pending);
        disposer.RunAll();
        Assert.All(audio.Sounds, s => Assert.Equal(1, s.Disposals));
    }

    [Fact] // [EDGE-headphone-mode-30]
    public void Dispose_WaitsForOutstandingDisposals_BoundedByShutdownWait()
    {
        disposer.Never = true;   // a device that never closes
        var p = Make(TimeSpan.FromMilliseconds(50));
        PlayNow(p, runner, SongN(1));
        p.Stop();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        p.Dispose();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("Headphone mode"));
    }

    [Fact] // [AC-headphone-mode-2]
    public void LogLines_CarryNoNameOrPath()
    {
        var p = Make();
        PlayNow(p, runner, SongN(1));
        audio.Sounds[0].Failed = true;
        p.Update(50);
        Assert.NotEmpty(log.Lines);
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("Song 1") || l.Text.Contains(Root) || l.Text.Contains("s.scd"));
    }
}
