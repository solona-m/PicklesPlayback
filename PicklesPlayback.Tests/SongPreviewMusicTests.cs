using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Headphone mode mutes the game's music (/bgm) while a song plays, and brings it back (docs/design/headphone-mode.md).</summary>
public class SongPreviewMusicTests
{
    private const string Root = "C:\\mods";
    private readonly FakePreviewAudio audio = new();
    private readonly FakeLog log = new();
    private readonly PreviewRunner runner = new();
    private readonly PreviewDisposer disposer = new() { Immediate = true };
    private readonly FakeGameMusic music;
    private readonly byte[] scd;
    private Func<Song, string, CancellationToken, PreviewRead> read;

    public SongPreviewMusicTests()
    {
        music = new FakeGameMusic(audio.Events);
        (scd, _, _) = ScdFixtures.Wrap(VorbisFixture.Ogg(), ScdLayout.A);
        read = (_, _, _) => new PreviewRead(scd, PreviewFailure.None);
    }

    private SongPreview Make(TimeSpan? wait = null, bool withMusic = true) =>
        new(audio, log, runner.Run, (s, r, t) => read(s, r, t), disposer.Dispose, wait, withMusic ? music : null);

    private static Song SongN(int n) => VorbisFixture.SongOf("M", "s.scd", $"Song {n} - Test (00:00:01)");

    private void PlayNow(SongPreview p, int n)
    {
        p.Toggle(SongN(n), $"Song {n}", Root);
        runner.RunAll();
        p.Update(50);
    }

    private int Index(string e) => audio.Events.IndexOf(e);

    [Fact] // [AC-headphone-bgm-mute-1]
    public void Playing_MutesMusic_BeforePlay()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        Assert.Empty(music.Writes);   // not while loading from idle
        runner.RunAll();
        p.Update(50);
        Assert.True(music.Muted);
        Assert.True(Index("bgm true") >= 0 && Index("bgm true") < Index("play 1"));
    }

    [Fact] // [AC-headphone-bgm-mute-2][EDGE-headphone-bgm-mute-26]
    public void Stop_WhilePlaying_RestoresMusic()
    {
        var p = Make();
        PlayNow(p, 1);
        p.Stop();
        Assert.Equal([true, false], music.Writes);
        p.Stop();   // stopping again: nothing more
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-2][EDGE-headphone-bgm-mute-26]
    public void Stop_WhileLoadingFromIdle_NoReadNoWrite()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        p.Stop();
        runner.RunAll();
        p.Update(50);
        Assert.Equal(0, music.Reads);
        Assert.Empty(music.Writes);
    }

    [Fact] // [EDGE-headphone-bgm-mute-26]
    public void Stop_WhileFailedAfterHeldSwitch_NoSecondWrite()
    {
        var p = Make();
        PlayNow(p, 1);
        read = (_, _, _) => new PreviewRead(null, PreviewFailure.ReadFailed);
        PlayNow(p, 2);   // the switch fails: released
        Assert.Equal([true, false], music.Writes);
        int reads = music.Reads;
        p.Stop();        // dismissing the failure
        Assert.Equal([true, false], music.Writes);
        Assert.Equal(reads, music.Reads);
    }

    [Fact] // [AC-headphone-bgm-mute-2][EDGE-headphone-bgm-mute-27]
    public void ToggleSameSong_Stops_RestoresMusic_OneUnmuteWrite()
    {
        var p = Make();
        PlayNow(p, 1);
        p.Toggle(SongN(1), "Song 1", Root);
        Assert.Equal(PreviewState.Idle, p.View.State);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-2][EDGE-headphone-bgm-mute-8]
    public void SongEnds_RestoresMusic()
    {
        var p = Make();
        PlayNow(p, 1);
        audio.Sounds[0].Finished = true;
        p.Update(50);
        Assert.Equal(PreviewState.Idle, p.View.State);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-2][EDGE-headphone-bgm-mute-9]
    public void PlaybackFails_RestoresMusic()
    {
        var p = Make();
        PlayNow(p, 1);
        audio.Sounds[0].Failed = true;
        p.Update(50);
        Assert.Equal(PreviewState.Failed, p.View.State);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [EDGE-headphone-bgm-mute-10]
    public void UpdateFault_RestoresMusic()
    {
        var p = Make();
        PlayNow(p, 1);
        audio.Sounds[0].ThrowOnVolume = true;
        p.Update(50);   // throws inside: the catch fails it, the finally releases
        Assert.Equal(PreviewState.Failed, p.View.State);
        Assert.Equal(PreviewFailure.Fault, p.View.Failure);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-3][EDGE-headphone-bgm-mute-4]
    public void SwitchSong_StaysMutedWhileLoading_OneMuteWrite()
    {
        var p = Make();
        PlayNow(p, 1);
        p.Toggle(SongN(2), "Song 2", Root);
        Assert.Equal(PreviewState.Loading, p.View.State);
        Assert.Equal([true], music.Writes);
        Assert.True(music.Muted);
        p.Update(50);   // still loading
        Assert.Equal([true], music.Writes);
        runner.RunAll();
        p.Update(50);
        Assert.Equal(PreviewState.Playing, p.View.State);
        Assert.Equal([true], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-3][EDGE-headphone-bgm-mute-5][EDGE-headphone-bgm-mute-28]
    public void SwitchSong_FailsInDrain_RestoredOnThatUpdate_StaysRestored()
    {
        var p = Make();
        PlayNow(p, 1);
        read = (_, _, _) => new PreviewRead(null, PreviewFailure.ReadFailed);
        p.Toggle(SongN(2), "Song 2", Root);
        runner.RunAll();
        p.Update(50);   // drains the failure: sound is null, the early return still reaches the finally
        Assert.Equal(PreviewState.Failed, p.View.State);
        Assert.Equal([true, false], music.Writes);
        for (int i = 0; i < 3; i++) p.Update(50);
        p.Tick();
        Assert.Equal([true, false], music.Writes);
        Assert.False(music.Muted);
    }

    [Fact] // [AC-headphone-bgm-mute-6][EDGE-headphone-bgm-mute-29]
    public void UserUnmutesWhileSwitchLoads_WatchRunsViaFinally_NoRemuteOnPlay()
    {
        var p = Make();
        PlayNow(p, 1);
        p.Toggle(SongN(2), "Song 2", Root);
        music.Muted = false;   // /bgm while song 2 loads
        p.Update(50);          // loading, no sound: Watch still runs
        Assert.Contains(log.Lines, l => l.Text == "[Pickles] Headphone mode: the game's music was turned back on; leaving it to you.");
        music.Muted = true;    // and muted again by the DJ: theirs, so it stays at the end
        runner.RunAll();
        p.Update(50);
        Assert.Equal(PreviewState.Playing, p.View.State);
        audio.Sounds[^1].Finished = true;
        p.Update(50);
        Assert.Equal([true], music.Writes);
        Assert.True(music.Muted);
    }

    [Fact] // [AC-headphone-bgm-mute-4][EDGE-headphone-bgm-mute-6]
    public void LoadFails_FromIdle_NeverMutes()
    {
        var p = Make();
        read = (_, _, _) => new PreviewRead(null, PreviewFailure.ReadFailed);
        PlayNow(p, 1);
        Assert.Equal(PreviewState.Failed, p.View.State);
        read = (_, _, _) => new PreviewRead(scd, PreviewFailure.None);
        audio.Throw = new PreviewOpenException(PreviewFailure.NoDevice);
        PlayNow(p, 2);   // from Failed
        Assert.Equal(PreviewFailure.NoDevice, p.View.Failure);
        Assert.Empty(music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-4][EDGE-headphone-bgm-mute-7]
    public void NoModRoot_NeverMutes()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", null);
        p.Update(50);
        Assert.Equal(PreviewState.Failed, p.View.State);
        Assert.Empty(music.Writes);
        Assert.Equal(0, music.Reads);
    }

    [Fact] // [AC-headphone-bgm-mute-6][EDGE-headphone-bgm-mute-2]
    public void UserUnmutesDuringPreview_SwitchDoesNotRemute_EndLeavesFlag()
    {
        var p = Make();
        PlayNow(p, 1);
        music.Muted = false;
        p.Update(50);
        PlayNow(p, 2);   // a switch within the same hold
        p.Stop();
        Assert.Equal([true], music.Writes);
        Assert.False(music.Muted);
    }

    [Fact] // [AC-headphone-bgm-mute-6][EDGE-headphone-bgm-mute-32][EDGE-headphone-bgm-mute-3]
    public void ExternalUnmuteDuringPlay_TreatedAsUser_NoWriteAtEnd()
    {
        var p = Make();
        PlayNow(p, 1);
        music.Muted = false;   // the settings window, or /bgm
        p.Tick();
        music.Muted = true;    // muted again by them: theirs
        p.Tick();
        audio.Sounds[0].Finished = true;
        p.Tick();
        Assert.Equal([true], music.Writes);
        Assert.True(music.Muted);
    }

    [Fact] // [AC-headphone-bgm-mute-5][EDGE-headphone-bgm-mute-1]
    public void AlreadyMuted_PreviewEnds_StillMuted_NoWrites()
    {
        music.Muted = true;
        var p = Make();
        PlayNow(p, 1);
        audio.Sounds[0].Finished = true;
        p.Update(50);
        Assert.Empty(music.Writes);
        Assert.True(music.Muted);
    }

    [Fact] // [AC-headphone-bgm-mute-7][EDGE-headphone-bgm-mute-12]
    public void Dispose_WhilePlaying_RestoresBeforeSoundCloses()
    {
        var p = Make();
        PlayNow(p, 1);
        p.Dispose();
        Assert.True(Index("bgm false") >= 0 && Index("bgm false") < Index("dispose 1"));
        Assert.False(music.Muted);
    }

    [Fact] // [AC-headphone-bgm-mute-7][EDGE-headphone-bgm-mute-12]
    public void Dispose_SoundThrows_DeviceWaitTimesOut_StillRestored()
    {
        var slow = new PreviewDisposer { Never = true };
        var p = new SongPreview(audio, log, runner.Run, (s, r, t) => read(s, r, t), slow.Dispose, TimeSpan.FromMilliseconds(30), music);
        PlayNow(p, 1);
        PlayNow(p, 2);              // song 1's close is outstanding forever
        audio.Sounds[1].ThrowOnDispose = true;
        p.Dispose();
        Assert.Equal([true, false], music.Writes);
        Assert.True(Index("bgm false") < Index("dispose 2 threw"));
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text.Contains("didn't close in time"));
    }

    [Fact] // [AC-headphone-bgm-mute-7][EDGE-headphone-bgm-mute-13]
    public void Dispose_WhileLoadingAfterSwitch_Restores_LateSoundNeverRemutes()
    {
        var p = Make(TimeSpan.FromMilliseconds(30));
        PlayNow(p, 1);
        p.Toggle(SongN(2), "Song 2", Root);   // held through the load
        runner.BeforeComplete = p.Dispose;    // unload lands while song 2's job completes
        runner.RunAll();
        p.Update(50);
        p.Tick();
        p.Toggle(SongN(3), "Song 3", Root);
        Assert.Equal([true, false], music.Writes);
        Assert.All(audio.Sounds.Skip(1), s => Assert.Equal(0, s.Plays));
    }

    [Fact] // [EDGE-headphone-bgm-mute-14]
    public void Dispose_Idle_NoReadNoWrite()
    {
        var p = Make();
        p.Dispose();
        Assert.Equal(0, music.Reads);
        var q = Make();
        PlayNow(q, 1);
        q.Stop();
        int reads = music.Reads;
        q.Dispose();
        Assert.Equal(reads, music.Reads);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-8][EDGE-headphone-bgm-mute-19]
    public void Tick_NoticesEnd_WithoutUpdate_RestoresMusic_UsesLastVolume()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        runner.RunAll();
        p.Update(30);
        p.Tick();
        Assert.Equal(0.3f, audio.Sounds[0].LastVolume);
        audio.Sounds[0].Finished = true;   // the window is collapsed: no Update from the draw
        p.Tick();
        Assert.Equal(PreviewState.Idle, p.View.State);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-8][EDGE-headphone-bgm-mute-33]
    public void Tick_DrainsFinishedJob_PlaysAndMutes()
    {
        var p = Make();
        p.Toggle(SongN(1), "Song 1", Root);
        runner.RunAll();
        p.Tick();   // no Update(int) at all
        Assert.Equal(PreviewState.Playing, p.View.State);
        Assert.True(Index("bgm true") >= 0 && Index("bgm true") < Index("play 1"));
    }

    [Fact] // [EDGE-headphone-bgm-mute-20]
    public void Tick_BeforeAnyUpdate_UsesDefaultVolume_NoThrow()
    {
        var p = Make();
        p.Tick();
        p.Toggle(SongN(1), "Song 1", Root);
        runner.RunAll();
        p.Tick();
        Assert.Equal(Configuration.DefaultPreviewVolume / 100f, audio.Sounds[0].LastVolume);
    }

    [Fact] // [AC-headphone-bgm-mute-9][EDGE-headphone-bgm-mute-16]
    public void MuteWriteThrows_PreviewStillPlays()
    {
        music.WriteThrows = new InvalidOperationException("config");
        var p = Make();
        PlayNow(p, 1);
        Assert.Equal(PreviewState.Playing, p.View.State);
        Assert.Equal(1, audio.Sounds[0].Plays);
        p.Stop();
        Assert.DoesNotContain(log.Lines, l => l.Level == "Warning");   // nothing of ours to bring back
    }

    [Fact] // [EDGE-headphone-bgm-mute-21]
    public void NoGameMusic_BehavesAsBefore()
    {
        var p = Make(withMusic: false);
        PlayNow(p, 1);
        audio.Sounds[0].Finished = true;
        p.Tick();
        Assert.Equal(PreviewState.Idle, p.View.State);
        p.Dispose();
        Assert.Equal(1, audio.Sounds[0].Plays);
    }
}
