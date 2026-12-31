using PicklesPlayback.Library;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Which music a dance file brings, and the background reads of it (docs/design/dances-and-vfx.md, "A dance's own music").</summary>
public class DanceMusicTests
{
    private const string Stone = "sound/stonefly.scd";
    private static WingItem Snd(string path, int loop = -1) => new("C063", path, Loop: loop);
    private static IReadOnlyList<string> Of(params WingItem[] items) => DanceMusic.Of(WingFixtures.Tmb(WingFixtures.Anim, items));

    [Fact] // [AC-cued-dance-music-1]
    public void LoopingSound_IsMusic() => Assert.Equal([Stone], Of(Snd("sound/StoneFly.scd")));

    [Theory] // [AC-cued-dance-music-4]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(466)]
    [InlineData(960)]
    [InlineData(5932)]
    public void SoundOfASetLength_LeftAlone(int frames) => Assert.Empty(Of(Snd(Stone, frames)));

    [Fact] // [AC-cued-dance-music-4]
    public void DjDances_LeftAlone()
    {
        Assert.Empty(Of(Snd("sound/bpmloop.scd")));
        Assert.Empty(Of(Snd(Stone), "vfx/bpmloopSmallF.avfx"));   // would play the song twice
        Assert.Empty(Of(Snd("sound/lolo.scd"), Snd("sound/BPMsolona.scd", 1)));
        Assert.Equal([Stone], Of(Snd(Stone), "vfx/lights.avfx"));
    }

    [Theory] // [EDGE-cued-dance-music-6]
    [InlineData("sound/a.avfx")]
    [InlineData("a.scd")]
    [InlineData("/sound/a.scd")]
    [InlineData("sound//a.scd")]
    [InlineData("sound/../a.scd")]
    [InlineData("./a.scd")]
    [InlineData("sound\\a.scd")]
    [InlineData("c:/a.scd")]
    [InlineData("sound/a|b.scd")]
    [InlineData("sound/a\u00e9.scd")]
    [InlineData("sound/a\u0001.scd")]
    [InlineData("music/ffxiv/bgm.scd")]
    [InlineData("")]
    public void BadPath_NeverMusic(string path)
    {
        Assert.False(DanceMusic.ValidPath(path));
        Assert.Empty(Of(Snd(path)));
    }

    [Fact] // [EDGE-cued-dance-music-6]
    public void PathLength_Limit()
    {
        Assert.True(DanceMusic.ValidPath("sound/" + new string('a', 245) + ".scd"));
        Assert.False(DanceMusic.ValidPath("sound/" + new string('a', 246) + ".scd"));
    }

    [Fact] // [EDGE-cued-dance-music-6]
    public void TooManySounds_OrAHugeName_NotMusic()
    {
        Assert.Empty(Of(Enumerable.Repeat(Snd(Stone), 1025).ToArray()));
        Assert.Equal([Stone], Of(Snd("sound/" + new string('a', 100_000) + ".scd"), Snd(Stone)));
    }

    [Fact] // [EDGE-cued-dance-music-4]
    public void TwoLoopingSounds_SuppliedElseFirst()
    {
        var music = Of(Snd("vfx/one.scd"), Snd("vfx/two.scd"));
        Assert.Equal(["vfx/one.scd", "vfx/two.scd"], music);
        CueMod Mod(params string[] sounds) => new("M", "M", false, []) { Sounds = sounds.ToHashSet() };
        Assert.Equal("vfx/two.scd", DanceMusic.Pick(music, Mod("vfx/two.scd")));
        Assert.Equal("vfx/one.scd", DanceMusic.Pick(music, Mod()));
        Assert.Null(DanceMusic.Pick([], Mod("vfx/two.scd")));
    }

    [Fact] // [AC-cued-dance-music-8][EDGE-cued-dance-music-9][EDGE-cued-dance-music-6]
    public void Store_ReadsInTheRunnerOnly_LastResultsStay_OnlyChangedFilesAgain()
    {
        using var mods = new ModFixtures();
        byte[] Dance(string sound) => WingFixtures.Dance([Snd(sound)]);
        mods.WriteBytes("M", "a.pap", Dance(Stone));
        mods.WriteBytes("M", "b.pap", Dance("sound/b.scd"));
        mods.WriteBytes("M", "bad.pap", [1, 2, 3]);
        mods.WriteBytes("Other", "c.pap", Dance("sound/c.scd"));
        var log = new FakeLog();
        var reads = new List<string>();
        Action? pass = null;
        var store = new DanceMusicStore(log, f =>
        {
            var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>();
            pass = () => done.SetResult(f());
            return done.Task;
        }, p => { reads.Add(Path.GetFileName(p)); return PapFile.ReadTimeline(p); });
        (string, string)[] files = [("M", "a.pap"), ("M", "b.pap"), ("M", "bad.pap"), ("M", "gone.pap"), ("M", "..\\Other\\c.pap")];

        store.Request(mods.Root, files);
        store.Poll();
        Assert.Empty(reads);
        Assert.Null(store.Of("M", "a.pap"));   // not read yet
        pass!();
        store.Poll();
        Assert.Equal([Stone], store.Of("M", "A.pap"));
        foreach (string none in new[] { "bad.pap", "gone.pap", "..\\Other\\c.pap" }) Assert.Empty(store.Of("M", none)!);
        Assert.Equal(["a.pap", "b.pap", "bad.pap"], reads);

        reads.Clear();
        mods.WriteBytes("M", "b.pap", Dance("sound/longer-name.scd"));
        store.Request(mods.Root, files);
        store.Poll();
        Assert.Equal(["sound/b.scd"], store.Of("M", "b.pap"));   // while the pass runs
        pass!();
        store.Poll();
        Assert.Equal(["b.pap"], reads);
        Assert.Equal(["sound/longer-name.scd"], store.Of("M", "b.pap"));
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains(".pap") || l.Text.Contains("stonefly"));
    }

    [Fact] // [EDGE-cued-dance-music-17]
    public void Unload_CancelsRead()
    {
        using var mods = new ModFixtures();
        mods.WriteBytes("M", "a.pap", WingFixtures.Dance([Snd(Stone)]));
        Func<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>? pass = null;
        var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>();
        var store = new DanceMusicStore(new FakeLog(), f => { pass = f; return done.Task; });
        store.Request(mods.Root, [("M", "a.pap")]);
        store.Poll();
        Assert.Same(done.Task, store.Cancel());
        Assert.Null(pass!());   // stops at its next file
        done.SetResult(null);
        store.Request(mods.Root, [("M", "a.pap")]);
        store.Poll();
        Assert.Null(store.Of("M", "a.pap"));
    }
}
