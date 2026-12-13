using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Headphone mode's hold on the game's music (/bgm): it only ever undoes its own mute.</summary>
public class GameMusicGuardTests
{
    private readonly FakeGameMusic music = new();
    private readonly FakeLog log = new();
    private GameMusicGuard Guard() => new(music, log);

    [Fact] // [AC-headphone-bgm-mute-1]
    public void Hold_MusicOn_WritesMuted_Claims()
    {
        var g = Guard();
        g.Hold();
        Assert.Equal([true], music.Writes);
        Assert.True(g.MutedByUs);
        Assert.True(g.Held);
        Assert.Contains(log.Lines, l => l.Level == "Debug" && l.Text == "[Pickles] Headphone mode: muted the game's music.");
    }

    [Fact] // [AC-headphone-bgm-mute-2]
    public void Release_AfterOwnMute_WritesUnmuted()
    {
        var g = Guard();
        g.Hold();
        g.Release();
        Assert.Equal([true, false], music.Writes);
        Assert.False(music.Muted);
        Assert.False(g.MutedByUs);
        Assert.False(g.Held);
    }

    [Fact] // [AC-headphone-bgm-mute-5][EDGE-headphone-bgm-mute-1]
    public void Hold_AlreadyMuted_NoWrite_ReleaseLeavesMuted()
    {
        music.Muted = true;
        var g = Guard();
        g.Hold();
        Assert.False(g.MutedByUs);
        g.Release();
        Assert.Empty(music.Writes);
        Assert.True(music.Muted);
    }

    [Fact] // [AC-headphone-bgm-mute-6][EDGE-headphone-bgm-mute-2]
    public void Watch_SeesUnmuted_DropsClaim_NoRemute_ReleaseNoWrite()
    {
        var g = Guard();
        g.Hold();
        music.Muted = false;   // the DJ typed /bgm
        g.Watch();
        Assert.False(g.MutedByUs);
        g.Watch();
        g.Hold();              // still the same hold: no re-mute
        g.Release();
        Assert.Equal([true], music.Writes);
        Assert.False(music.Muted);
        Assert.Contains(log.Lines, l => l.Text == "[Pickles] Headphone mode: the game's music was turned back on; leaving it to you.");
    }

    [Fact] // [AC-headphone-bgm-mute-6][EDGE-headphone-bgm-mute-3]
    public void UserUnmuteThenRemute_ReleaseLeavesTheirMute()
    {
        var g = Guard();
        g.Hold();
        music.Muted = false;
        g.Watch();
        music.Muted = true;    // the DJ muted it again: theirs now
        g.Watch();
        g.Release();
        Assert.Equal([true], music.Writes);
        Assert.True(music.Muted);
    }

    [Fact] // [EDGE-headphone-bgm-mute-14]
    public void Release_Twice_OrWithoutHold_NoReadNoWrite()
    {
        var g = Guard();
        g.Release();
        Assert.Equal(0, music.Reads);
        g.Hold();
        g.Release();
        int reads = music.Reads;
        g.Release();
        Assert.Equal(reads, music.Reads);
        Assert.Equal([true, false], music.Writes);
    }

    [Fact] // [EDGE-headphone-bgm-mute-14]
    public void Release_NotClaimed_AfterAlreadyMutedHold_NoReadNoWrite()
    {
        music.Muted = true;
        var g = Guard();
        g.Hold();
        int reads = music.Reads;
        g.Release();
        Assert.Equal(reads, music.Reads);
        Assert.Empty(music.Writes);
    }

    [Fact] // [EDGE-headphone-bgm-mute-4]
    public void Hold_Twice_OneWrite()
    {
        var g = Guard();
        g.Hold();
        g.Hold();
        Assert.Equal([true], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-9][EDGE-headphone-bgm-mute-15]
    public void Hold_ReadFails_NoWrite_NoClaim_NoRetryUntilReleased()
    {
        music.ReadFails = true;
        var g = Guard();
        g.Hold();
        g.Hold();
        Assert.Equal(1, music.Reads);
        Assert.Empty(music.Writes);
        Assert.False(g.MutedByUs);
        Assert.Contains(log.Lines, l => l.Text == "[Pickles] Headphone mode: couldn't read the game's music setting.");
        g.Release();
        music.ReadFails = false;
        g.Hold();   // a new hold tries again
        Assert.Equal([true], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-9][EDGE-headphone-bgm-mute-16]
    public void Hold_WriteThrows_NoClaim_LogsDebug_DoesNotThrow()
    {
        music.WriteThrows = new InvalidOperationException("config");
        var g = Guard();
        g.Hold();
        Assert.False(g.MutedByUs);
        Assert.Contains(log.Lines, l => l.Level == "Debug" && l.Text == "[Pickles] Headphone mode: couldn't mute the game's music (InvalidOperationException).");
        g.Release();
        Assert.Empty(music.Writes);
    }

    [Fact] // [EDGE-headphone-bgm-mute-30]
    public void Hold_RefusedOffThreadMute_NoClaim_ReleaseNoWrite()
    {
        music.MuteThrows = new InvalidOperationException("[Pickles] Headphone mode: muting needs the framework thread.");
        var g = Guard();
        g.Hold();
        Assert.False(g.MutedByUs);
        Assert.Contains(log.Lines, l => l.Level == "Debug" && l.Text.Contains("couldn't mute"));
        g.Release();
        Assert.Empty(music.Writes);
    }

    [Fact] // [EDGE-headphone-bgm-mute-17]
    public void Release_ReadFails_WhileClaimed_WritesUnmuted()
    {
        var g = Guard();
        g.Hold();
        music.ReadFails = true;
        g.Release();
        Assert.Equal([true, false], music.Writes);
        var g2 = new GameMusicGuard(music, log);
        music.ReadFails = false;
        g2.Hold();
        music.ReadThrows = true;   // a read that throws counts the same
        g2.Release();
        Assert.Equal([true, false, true, false], music.Writes);
    }

    [Fact] // [EDGE-headphone-bgm-mute-2]
    public void Release_Claimed_ReadShowsUnmuted_NoWrite()
    {
        var g = Guard();
        g.Hold();
        music.Muted = false;   // turned on between the last Watch and the release
        g.Release();
        Assert.Equal([true], music.Writes);
    }

    [Fact] // [AC-headphone-bgm-mute-9][EDGE-headphone-bgm-mute-18]
    public void Release_WriteThrows_WarnsWithBgm_ClearsClaim_DoesNotThrow()
    {
        var g = Guard();
        g.Hold();
        music.WriteThrows = new IOException("config");
        g.Release();
        Assert.False(g.MutedByUs);
        var warning = Assert.Single(log.Lines, l => l.Level == "Warning");
        Assert.Equal("[Pickles] Headphone mode: couldn't bring the game's music back (IOException); type /bgm.", warning.Text);
        g.Release();   // cleared: no second try
        Assert.Single(log.Lines, l => l.Level == "Warning");
    }

    [Fact] // [EDGE-headphone-bgm-mute-25]
    public void GuardLogLines_PrefixedAndNameNoSong()
    {
        string[] fixedSet =
        [
            "[Pickles] Headphone mode: muted the game's music.",
            "[Pickles] Headphone mode: the game's music was already muted; leaving it.",
            "[Pickles] Headphone mode: the game's music was turned back on; leaving it to you.",
            "[Pickles] Headphone mode: the game's music is back.",
            "[Pickles] Headphone mode: couldn't read the game's music setting.",
        ];
        var g = Guard();
        g.Hold(); g.Release();                                   // muted, back
        music.Muted = true; g.Hold(); g.Release();               // already muted
        music.Muted = false; g.Hold(); music.Muted = false; g.Watch(); g.Release();   // turned back on
        music.ReadFails = true; g.Hold(); g.Release(); music.ReadFails = false;       // couldn't read
        music.WriteThrows = new IOException("C:\\mods\\Song 1.scd"); g.Hold(); g.Release();
        music.WriteThrows = null; g.Hold(); music.WriteThrows = new IOException("C:\\mods\\Song 1.scd"); g.Release();
        Assert.NotEmpty(log.Lines);
        foreach (var (_, text) in log.Lines)
        {
            Assert.StartsWith("[Pickles] Headphone mode: ", text);
            Assert.DoesNotContain("Song", text);
            Assert.DoesNotContain("\\", text);
            Assert.DoesNotContain(".scd", text);
            Assert.True(fixedSet.Contains(text) || text.Contains("(IOException)"), text);
        }
    }
}
