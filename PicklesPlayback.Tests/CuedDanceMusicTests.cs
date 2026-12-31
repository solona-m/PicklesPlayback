using PicklesPlayback.Emotes;
using PicklesPlayback.Interop;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>A cued dance that brings its own looping music plays the queued song instead (docs/design/dances-and-vfx.md, "A dance's own music").</summary>
public class CuedDanceMusicTests
{
    private const string Bt = "chara/human/c0101/animation/a0001/bt_common/";
    private const string StepLoop = Bt + "emote/dance_male_loop.pap", HumLoop = Bt + "emote/loop_emot19_loop.pap", HumStart = Bt + "emote/loop_emot19_start.pap";
    private const string Stone = "sound/stonefly.scd", Cat = "sound/cat.scd", SongPath = "sound/bpmsolona.scd";
    private const ushort Step = 101, Hum = 187;

    private static readonly CueChange Bibbidiba = Set("Milk", "Hum emote", "On"), BibOff = Set("Milk", "Hum emote", "Off"),
        CatDance = Set("Cats", "Dances", "Cat"), Clap = Set("Cats", "Dances", "Clap"), Dj = Set("Cats", "Dances", "DJ"), Lights = Set("Lights", "Color", "Red");

    private static readonly EmoteCatalog Emotes = EmoteCatalog.Build(
    [
        new EmoteRow(Step, "Step Dance", "/stepdance", LoopTimelineId: 1101, ModeId: 1, LoopKey: "emote/dance_male_loop", HoldsLoop: true),
        new EmoteRow(Hum, "Hum", "/hum", LoopTimelineId: 1187, ModeId: 1, LoopKey: "emote/loop_emot19_loop", HoldsLoop: true),
        new EmoteRow(7, "Bow", "/bow", LoopTimelineId: 1007),
    ],
    [(Step, ["/stepdance"]), (7u, ["/bow"])]);

    private static string Option(string name, params (string Path, string File)[] files) =>
        $$"""{ "Name": "{{name}}", "Files": { {{string.Join(",", files.Select(f => $"\"{f.Path}\": \"{f.File}\""))}} } }""";

    private static byte[] Dance(string sound, int loop = -1, params WingItem[] more) => WingFixtures.Dance([new("C063", sound, Loop: loop), .. more]);

    private sealed class Rig : IDisposable
    {
        public readonly ControllerRig R = new();
        public readonly FakeSeekFiles Seeks = new();
        public FakePenumbra Pen => R.Pen;
        public PlaybackController C => R.Controller;

        public Rig(Action<ControllerRig>? setup = null)
        {
            R.Emotes = Emotes;
            R.Emote.ById = true;
            R.Seeks = Seeks;
            R.Config.ExpressionEmoteEnabled = false;
            R.Config.SongModDirectories.Add("Muzik");
            R.Config.SongModsChosen = true;
            foreach (string s in new[] { "a.scd", "b.scd", "c.scd" }) R.Mods.WriteBytes("Muzik", s, [1]);
            R.Mods.V4("Milk", "[milk] Bibbidiba",
                ModFixtures.Group("Hum emote", Option("On", (HumLoop, "bib.pap"), (HumLoop.Replace("c0101", "c0201"), "bib.pap"), (HumStart, "start.pap")), Option("Off")),
                ModFixtures.Group("Sound", Option("Off"), Option("Stone Fly", (Stone, "stone.scd"))));
            R.Mods.WriteBytes("Milk", "bib.pap", Dance("sound/StoneFly.scd"));
            R.Mods.WriteBytes("Milk", "start.pap", Dance("sound/intro.scd"));
            R.Mods.V4("Cats", "Cats", ModFixtures.Group("Dances", Option("Off"), Option("Cat", (StepLoop, "cat.pap")), Option("Clap", (StepLoop, "clap.pap")), Option("DJ", (StepLoop, "dj.pap"))));
            R.Mods.WriteBytes("Cats", "cat.pap", Dance(Cat));
            R.Mods.WriteBytes("Cats", "clap.pap", Dance("sound/clap.scd", 466));
            R.Mods.WriteBytes("Cats", "dj.pap", Dance("sound/lolo.scd", -1, "vfx/bpmloop.avfx"));
            R.Mods.V4("Lights", "Lights", ModFixtures.Group("Color", Option("Off"), Option("Red", ("vfx/red.avfx", "red.avfx"))));
            foreach (var (dir, name) in new[] { ("Milk", "[milk] Bibbidiba"), ("Cats", "Cats"), ("Lights", "Lights") }) Pen.List![dir] = name;
            Pen.Mods["Milk"] = On(("Hum emote", ["Off"]), ("Sound", ["Stone Fly"]));
            Pen.Mods["Cats"] = On(("Dances", ["Off"]));
            Pen.Mods["Lights"] = On(("Color", ["Off"]));
            foreach (var d in new[] { "Milk", "Cats", "Lights" }) R.Config.CueMods.Add(new CueModData { ModDirectory = d });
            setup?.Invoke(R);
            R.Start();
            R.Add(CueRig.Songs);
            R.Update();
        }

        public Guid Id(int i) => C.Queue.Entries[i].EntryId;
        public void Cue(int i, params CueChange[] changes) { C.Post(new Edit.EditCue([Id(i)], new CueEdit.Replace(new Cue(changes)))); R.Update(2); }
        public void Play(int i, double wait = 3) { C.Post(new Cmd.Play(Id(i))); R.Update(2); R.Wait(wait); }
        public void Do(Cmd c, double wait = 3) { C.Post(c); R.Update(2); R.Wait(wait); }
        public void Jump(int i, double at = 30) => Do(new Cmd.Seek(Id(i), TimeSpan.FromSeconds(at)));
        public string? Song(string path = Stone) => Pen.DanceMap?.GetValueOrDefault(path) is { } f ? Path.GetFileName(f) : null;
        public string? Cut(string path = Stone) => Pen.SeekMods.Values.SingleOrDefault()?.GetValueOrDefault(path);
        public int Logged(string text) => R.Log.Lines.Count(l => l.Text.Contains(text));
        public void NoLoopRestart() => Assert.Empty(R.Emote.Restarted);
        public void Dispose() => R.Dispose();
    }

    // ------------------------------------------------------------------ the song is heard

    [Theory] // [AC-cued-dance-music-1]
    [InlineData("Stone Fly")]
    [InlineData("Off")]
    [InlineData(null)]
    public void OwnMusic_PlaysQueuedSong_SoundOnOffOrMissing(string? sound)
    {
        using var r = new Rig(c =>
        {
            if (sound != null) { c.Pen.Mods["Milk"] = On(("Hum emote", ["Off"]), ("Sound", [sound])); return; }
            c.Mods.V4("Milk", "[milk] Bibbidiba", ModFixtures.Group("Hum emote", Option("On", (HumLoop, "bib.pap")), Option("Off")));
            c.Pen.Mods["Milk"] = On(("Hum emote", ["Off"]));
        });
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal("a.scd", r.Song());
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);   // nothing else, and not the intro's
        Assert.True(r.Pen.Calls.IndexOf("DanceSet") < r.Pen.Calls.LastIndexOf("Redraw"));
        Assert.Equal(sound, r.Pen.Selected("Milk", "Sound"));
        Assert.Equal([Hum], r.R.Emote.Played);
    }

    [Fact] // [AC-cued-dance-music-2]
    public void NextSong_SameDance_FollowsSong_OneRedraw_NoEmoteOrLoopRestart()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0, wait: 5);
        int redraws = r.Pen.Redraws, restarts = r.R.Emote.RestartCalls;
        r.Do(new Cmd.Next(), wait: 5);
        Assert.Equal("b.scd", r.Song());
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal([Hum], r.R.Emote.Played);
        Assert.Equal(restarts, r.R.Emote.RestartCalls);
        r.NoLoopRestart();
    }

    [Fact] // [AC-cued-dance-music-4]
    public void EffectOrDjDance_NothingMapped()
    {
        using var r = new Rig();
        r.Cue(0, Clap);
        r.Cue(1, Dj);
        r.Play(0);
        Assert.Null(r.Pen.DanceMap);
        r.Do(new Cmd.Next());
        Assert.Null(r.Pen.DanceMap);
        Assert.DoesNotContain("DanceSet", r.Pen.Calls);
    }

    [Theory] // [AC-cued-dance-music-5]
    [InlineData("stop")]
    [InlineData("end")]
    public void StopOrQueueEnd_RemovesMusic(string how)
    {
        using var r = new Rig();
        r.Cue(2, Bibbidiba);
        r.Play(2);
        Assert.Equal("c.scd", r.Song());
        if (how == "stop") r.Do(new Cmd.Stop());
        else r.R.Wait(70);
        Assert.Null(r.Pen.DanceMap);
        Assert.False(r.C.Engine.DanceLeftOn);
    }

    [Theory] // [AC-cued-dance-music-5][EDGE-cued-dance-music-14]
    [InlineData(true)]
    [InlineData(false)]
    public void CollectionChange_NextSwitchMapsNew_AsDanceChangeOnlyWithDanceFiles(bool rival)
    {
        using var r = new Rig(rival ? Rival : null);
        r.Cue(0, Bibbidiba);
        r.Play(0);
        var other = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
        r.Pen.Lookup = CollectionLookup.Found(other);
        int restarts = r.R.Emote.RestartCalls;
        r.Do(new Cmd.Next());
        Assert.Equal(("b.scd", other), (r.Song(), r.Pen.DanceCollection));
        Assert.Equal(rival, r.R.Emote.RestartCalls > restarts);
    }

    [Fact] // [AC-cued-dance-music-8]
    public void PenumbraAway_AskedRarely_ReadOnceItIsBack()
    {
        using var r = new Rig();
        string? root = r.Pen.Root;
        r.Pen.Root = null;
        r.Cue(0, Bibbidiba);
        int asks = r.Pen.RootAsks;
        r.R.Update(200);
        Assert.Equal(asks, r.Pen.RootAsks);
        r.Pen.Status = r.Pen.NextStatus = PenumbraStatus.Missing;
        asks = r.Pen.RootAsks;
        r.Cue(1, Bibbidiba);
        r.R.Wait(12);   // past the retry time: not asked at all while it is away
        Assert.Equal(asks, r.Pen.RootAsks);
        (r.Pen.Root, r.Pen.NextStatus) = (root, PenumbraStatus.Available);
        r.R.Wait(12);
        r.Play(0);
        Assert.Equal("a.scd", r.Song());
    }

    [Fact] // [EDGE-cued-dance-music-17]
    public void CancelScan_IncludesDanceMusicPass()
    {
        var gate = new TaskCompletionSource<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>();
        using var r = new Rig(c => c.DanceMusic = new DanceMusicStore(c.Log, f => gate.Task));
        r.Cue(0, Bibbidiba);
        var task = r.C.CancelScan();
        Assert.False(task!.IsCompleted);   // the unload waits for it
        gate.SetResult(null);
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact] // [AC-cued-dance-music-5][EDGE-cued-dance-music-14]
    public void Ipc_CollectionChange_OldMapGone_UnloadRemoves_NothingSaved()
    {
        var sim = new PenumbraTempSim();
        sim.Save("Milk", true, 1, ("Sound", "Stone Fly"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        ipc.SetDanceRedirect(PenumbraTempSim.C1, new Dictionary<string, string> { [Stone] = "C:/mods/Muzik/a.scd" });
        sim.PlayerCollection = PenumbraTempSim.C2;
        ipc.SetDanceRedirect(PenumbraTempSim.C2, new Dictionary<string, string> { [Stone] = "C:/mods/Muzik/b.scd" });
        Assert.Equal((PenumbraTempSim.C2, PenumbraIpc.DanceModTag), Assert.Single(sim.TempMods).Key);
        ipc.RemoveTemporarySettings();   // the unload
        Assert.Empty(sim.TempMods);
        Assert.StartsWith(saved, sim.SavedState());
    }

    [Fact] // [AC-cued-dance-music-8][EDGE-cued-dance-music-8]
    public void NotReadYet_SongNotDelayed_LoggedOnce_NextSwitchOrApplyNowApplies()
    {
        Action? pass = null;
        using var r = new Rig(c => c.DanceMusic = new DanceMusicStore(c.Log, f =>
        {
            var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), IReadOnlyList<string>>?>();
            pass = () => done.SetResult(f());
            return done.Task;
        }));
        r.Cue(0, Bibbidiba);
        int redraws = r.Pen.Redraws;
        r.C.Post(new Cmd.Play(r.Id(0)));
        r.R.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(1, r.Logged("isn't read yet"));
        r.R.Wait(3);
        pass!();
        r.R.Update();
        Assert.Null(r.Pen.DanceMap);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        Assert.Equal("a.scd", r.Song());
        r.Do(new Cmd.Next());
        Assert.Equal("b.scd", r.Song());
        Assert.Equal(1, r.Logged("isn't read yet"));
    }

    // ------------------------------------------------------------------ jumps

    [Fact] // [AC-cued-dance-music-3][EDGE-cued-dance-music-11]
    public void Jump_SeekModMapsCut_StartOrNextSongPutsSongBack_NoDanceMapNamesACut()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        r.Jump(0);
        Assert.Equal(("cut-1", "cut-1"), (r.Cut(), r.Cut(SongPath)));
        Assert.Equal("a.scd", r.Song());
        r.Jump(0, 40);
        Assert.Equal("cut-2", r.Cut());
        r.Pen.FailSeekAdd = 8;
        r.Jump(0, 20);   // the add refused after the last one went
        Assert.Empty(r.Pen.SeekMods);
        r.Pen.FailSeekAdd = null;
        r.Jump(0);
        r.Jump(0, 0);
        Assert.Empty(r.Pen.SeekMods);
        r.Jump(0);
        r.Do(new Cmd.Next());
        Assert.Empty(r.Pen.SeekMods);
        Assert.Equal("b.scd", r.Song());
        r.Jump(1);
        r.Cue(1, CatDance);
        r.C.Post(new Edit.ApplyCueNow(r.Id(1)));   // both mods in one frame
        r.R.Update(3);
        Assert.StartsWith("cut-", r.Cut(Cat));
        r.R.Game.PlayerPresent = false;   // a zone change
        r.R.Update(2);
        Assert.All(r.Pen.DanceMaps, m => Assert.DoesNotContain(m.Values, f => f.Contains("cut-")));
    }

    [Theory] // [EDGE-cued-dance-music-10]
    [InlineData("accepted")]
    [InlineData("remove refused")]
    [InlineData("add refused")]
    public void ApplyNowDuringJump_JumpSetAgain_OrDropped(string how)
    {
        using var r = new Rig();
        r.Play(0);
        r.Jump(0);
        Assert.Null(r.Cut());
        r.Cue(0, Bibbidiba);
        if (how == "remove refused") r.Pen.FailSeekRemove = 5;
        if (how == "add refused") r.Pen.FailSeekAdd = 8;
        int ops = r.Seeks.Ops.Count, redraws = r.Pen.Redraws;
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update();
        Assert.DoesNotContain(r.Seeks.Ops.Skip(ops), o => o is "Discard 1" or "KeepOnly null");   // in use until the redraw
        r.R.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal("a.scd", r.Song());
        Assert.Equal(how switch { "accepted" => "cut-1", _ => null }, r.Cut());
        if (how == "add refused")
        {
            Assert.Empty(r.Pen.SeekMods);
            Assert.Contains("KeepOnly null", r.Seeks.Ops);
            Assert.True(r.C.Engine.Snapshot().Elapsed < TimeSpan.FromSeconds(5));   // from the start
        }
        else
        {
            Assert.Equal("cut-1", r.Cut(SongPath));
            Assert.DoesNotContain("Discard 1", r.Seeks.Ops);
        }
    }

    [Fact] // [EDGE-cued-dance-music-10]
    public void ApplyNowDuringJump_DanceTurnedOff_ItsMusicLeavesTheJump()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        r.Jump(0);
        r.Cue(0, BibOff);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(3);
        Assert.Equal((null, "cut-1"), (r.Cut(), r.Cut(SongPath)));
        Assert.Null(r.Pen.DanceMap);
    }

    [Fact] // [EDGE-cued-dance-music-10]
    public void ApplyNowDuringJump_RemoveRefused_TimedFromTheStart_RepairedByTheNextJump()
    {
        using var r = new Rig();
        r.Play(0);
        r.Jump(0);
        r.Cue(0, Bibbidiba);
        r.Pen.FailSeekRemove = 5;
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(3);
        Assert.True(r.C.Engine.Snapshot().Elapsed < TimeSpan.FromSeconds(5));   // the dance plays the song's own file
        r.Jump(0);   // refused too: still not counted as mapped
        Assert.Null(r.Cut());
        r.Pen.FailSeekRemove = null;
        r.Cue(0, Bibbidiba, Lights);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(3);
        Assert.Equal("cut-1", r.Cut());
    }

    [Fact] // [EDGE-cued-dance-music-10]
    public void ApplyNow_AfterARefusedCleanup_NeverMapsTheLastSongsCut()
    {
        using var r = new Rig();
        r.Play(0);
        r.Jump(0);
        r.Pen.FailSeekClear = 5;
        r.Do(new Cmd.Next());
        Assert.NotEmpty(r.Pen.SeekMods);
        r.Pen.FailSeekClear = null;
        r.Cue(1, Bibbidiba);
        r.C.Post(new Edit.ApplyCueNow(r.Id(1)));
        r.R.Update(3);
        Assert.Empty(r.Pen.SeekMods);
        Assert.Equal("b.scd", r.Song());
    }

    [Fact] // [EDGE-cued-dance-music-10]
    public void ApplyNowDuringJump_NoCollectionAtTheSecondLookup_JumpLeftAlone()
    {
        using var r = new Rig();
        r.Play(0);
        r.Jump(0);
        r.Cue(0, Bibbidiba);
        r.Pen.AfterDanceSet = () => r.Pen.Lookup = CollectionLookup.Failed;
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(3);
        Assert.Equal((null, "cut-1"), (r.Cut(), r.Cut(SongPath)));
        Assert.DoesNotContain("Discard 1", r.Seeks.Ops);
    }

    [Fact] // [EDGE-cued-dance-music-10][EDGE-cued-dance-music-15]
    public void ApplyNow_CueSwapOn_RemovesTheLastSongsJump_Redraws()
    {
        using var r = Swapping(c => c.Config.ExperimentalCueSwap = true);
        r.Cue(0, Bibbidiba);
        r.Cue(1, BibOff);
        r.Play(0, wait: 5);
        r.Jump(0);
        Assert.Equal("cut-1", r.Cut());
        r.Pen.FailSeekClear = 5;
        r.Do(new Cmd.Next(), wait: 5);
        Assert.NotEmpty(r.Pen.SeekMods);
        r.Pen.FailSeekClear = null;
        int redraws = r.Pen.Redraws;
        r.Cue(1, BibOff, Lights);   // VFX only: without the jump's removal nothing would redraw
        r.C.Post(new Edit.ApplyCueNow(r.Id(1)));
        r.R.Update(2);
        r.R.Wait(5);
        Assert.Empty(r.Pen.SeekMods);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    // ------------------------------------------------------------------ which dance, which song

    [Fact] // [EDGE-cued-dance-music-1]
    public void RivalAndMusic_OneMap()
    {
        using var r = new Rig(Rival);
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal(("a.scd", "bib.pap"), (r.Song(), r.Song(HumLoop)));
        Assert.Single(r.Pen.DanceMaps);
        int restarts = r.R.Emote.RestartCalls;
        r.Do(new Cmd.Next());
        Assert.Equal(("b.scd", "bib.pap"), (r.Song(), r.Song(HumLoop)));
        Assert.Equal(restarts, r.R.Emote.RestartCalls);   // the same dance files: not another dance
    }

    private static void Rival(ControllerRig c)
    {
        c.Mods.V4("Rival", "Rival", ModFixtures.Group("Always", Option("X", (HumLoop, "x.pap")), Option("Y", (HumLoop, "y.pap"))));
        c.Pen.List!["Rival"] = "Rival";
        c.Pen.Mods["Rival"] = On(("Always", ["X"])) with { Priority = 9999 };
        c.Config.CueMods.Add(new CueModData { ModDirectory = "Rival" });
    }

    [Fact] // [EDGE-cued-dance-music-2]
    public void SameSongFileOrNothingNew_NotRewritten()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        int redraws = r.Pen.Redraws;
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(3);
        Assert.Equal(redraws, r.Pen.Redraws);
        r.Play(0);
        Assert.Single(r.Pen.DanceMaps);
    }

    [Fact] // [EDGE-cued-dance-music-3]
    public void OtherDanceOrOff_MusicPathGoesOrFollows()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Cue(1, CatDance);
        r.Cue(2, Clap, BibOff);
        r.Play(0);
        r.Do(new Cmd.Next());
        Assert.Equal("b.scd", r.Song(Cat));
        Assert.Equal("b.scd", r.Song());   // still in force on its own emote, and never the last song
        int redraws = r.Pen.Redraws;
        r.Do(new Cmd.Next());
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
    }

    [Fact] // [EDGE-cued-dance-music-5]
    public void SongOwnsThePath_LeftAlone()
    {
        using var r = new Rig(c => c.Mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off(),
            ModFixtures.SongOption("a (00:01:00)", "a.scd", Stone), ModFixtures.SongOption("b (00:01:00)", "b.scd"), ModFixtures.SongOption("c (00:01:00)", "c.scd"))));
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Null(r.Pen.DanceMap);
    }

    [Theory] // [EDGE-cued-dance-music-6]
    [InlineData("path")]
    [InlineData("malformed")]
    [InlineData("missing")]
    public void HostileOrBrokenDance_MusicNeverMapped_DanceFilesStillAre(string what)
    {
        using var r = new Rig(c =>
        {
            Rival(c);
            if (what == "missing") c.Mods.V4("Milk", "[milk] Bibbidiba", ModFixtures.Group("Hum emote",
                Option("On", (HumLoop, "bib.pap"), (HumLoop.Replace("c0101", "c0201"), "../Cats/cat.pap")), Option("Off")));
            c.Mods.WriteBytes("Milk", "bib.pap", what == "malformed" ? [1, 2, 3] : Dance(what == "path" ? "sound/../../x.scd" : "sound/clap.scd", what == "path" ? -1 : 5));
        });
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal([HumLoop], r.Pen.DanceMap!.Keys);
        Assert.Equal("bib.pap", r.Song(HumLoop));
    }

    [Theory] // [EDGE-cued-dance-music-7]
    [InlineData(false)]
    [InlineData(true)]
    public void SongFileUnusable_OwnMusicStays_LoggedOnce_SongPlays(bool outside)
    {
        using var r = new Rig(c =>
        {
            if (!outside) { File.Delete(Path.Combine(c.Mods.Root, "Muzik", "a.scd")); return; }
            c.Mods.WriteBytes("Cats", "secret.scd", [1]);
            c.Mods.V4("Muzik", "Muzik Mod", ModFixtures.Group("Love", ModFixtures.Off(),
                ModFixtures.SongOption("a (00:01:00)", "../Cats/secret.scd"), ModFixtures.SongOption("b (00:01:00)", "b.scd"), ModFixtures.SongOption("c (00:01:00)", "c.scd")));
        });
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(1, r.Logged("plays its own music"));
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        r.Do(new Cmd.Next());
        Assert.Equal("b.scd", r.Song());
    }

    [Fact] // [EDGE-cued-dance-music-16]
    public void PlayedRowRemoved_MusicFollowsNextSong()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        r.Do(new Cmd.Next());
        r.C.Post(new Edit.RemoveEntry(r.Id(0)));
        r.R.Update(2);
        r.Do(new Cmd.Next());
        Assert.Equal("c.scd", r.Song());
    }

    // ------------------------------------------------------------------ refusals and restarts

    [Fact] // [EDGE-cued-dance-music-12]
    public void RemoveRefused_OldMapStays_Warned_NextSwitchRepairs()
    {
        using var r = Swapping();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        r.Pen.FailDanceRemove = 5;
        r.Do(new Cmd.Next());
        Assert.Equal(2, r.Pen.DanceMaps.Count);   // one try, not two
        Assert.Equal("a.scd", r.Song());
        Assert.Contains(r.C.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));
        Assert.Equal(0, r.Logged("(no redraw)"));   // the music counts as mapped: no swap
        r.Pen.FailDanceRemove = null;
        r.Do(new Cmd.Next());
        Assert.Equal("c.scd", r.Song());
    }

    [Fact] // [EDGE-cued-dance-music-12]
    public void MapRefused_DanceFilesAloneOnce_BothLogged_RetriedNextSwitch()
    {
        using var r = new Rig(Rival);
        r.Pen.FailDanceSet = 7;
        r.Pen.FailDanceSetFor = m => m.ContainsKey(Stone);
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal([HumLoop], r.Pen.DanceMap!.Keys);
        Assert.Equal(2, r.Pen.DanceMaps.Count);
        Assert.Equal(2, r.Logged("dance temporary mod"));
        Assert.Equal(1, r.Logged("and its music is the song"));   // not the second one: the music is left out
        int restarts = r.R.Emote.RestartCalls;
        r.Pen.FailDanceSet = null;
        r.Do(new Cmd.Next());
        Assert.Equal("b.scd", r.Song());
        r.Pen.FailDanceSet = 7;   // the add after the remove: the dance files come back as they were
        r.Do(new Cmd.Next());
        Assert.Equal([HumLoop], r.Pen.DanceMap!.Keys);
        Assert.Equal(restarts, r.R.Emote.RestartCalls);
    }

    [Theory] // [EDGE-cued-dance-music-13]
    [InlineData(true)]
    [InlineData(false)]
    public void PenumbraRestart_RemappedAsDanceChange_OnlyWithDanceFiles(bool rival)
    {
        using var r = new Rig(rival ? Rival : null);
        r.Cue(0, Bibbidiba);
        r.Play(0);
        r.Pen.DanceMap = null;   // forgotten with the restart
        int restarts = r.R.Emote.RestartCalls;
        r.Do(new Cmd.Next());
        Assert.Equal("b.scd", r.Song());
        Assert.Equal(rival, r.R.Emote.RestartCalls > restarts);
    }

    // ------------------------------------------------------------------ the experimental shortcuts and the checks

    private sealed class Probe : ISongStartProbe
    {
        public ushort Emote = Step;
        public Func<string?> Heard = () => null;
        public SongStartScene Scene() => new(true, 6, false, 12);
        public SongStartSample Read() => new(new SongStartDance("EmoteLoop", true, Emote, (ushort)(1000 + Emote), 1, true, true), new SongStartAudio(false, 60, 100, 80, true, true, false), false,
            Heard() is { } f ? [new LocalSound(1, 1, f, false, 1, 1)] : []);
    }

    private static Rig Swapping(Action<ControllerRig>? more = null) => new(c =>
    {
        var p = new Probe();
        c.SongStarts = p;
        p.Heard = () => c.Pen.DanceMap?.GetValueOrDefault(Stone)?.Replace('\\', '/');   // the dance plays the song: a proven dance
        c.SongEmitter = new FakeSongEmitter();
        c.Config.ExperimentalSongSwap = true;
        c.Config.TitleVfxEnabled = false;   // or nothing would swap
        c.Emote.AfterPlay = id => p.Emote = id;
        c.Pen.Resolver = g => g != SwapSongs.GamePath ? g
            : c.Pen.Selected("Muzik", "Love") is { Length: > 3 } s ? Path.GetFullPath(Path.Combine(c.Mods.Root, "Muzik", s[..1] + ".scd")) : g;
        more?.Invoke(c);
    });

    [Fact] // [AC-cued-dance-music-6][AC-cued-dance-music-7]
    public void SongSwapOn_OwnMusic_SwitchAndJumpRedraw_NoFalseWarnings()
    {
        using var r = Swapping();
        r.Cue(0, Bibbidiba);
        r.Play(0, wait: 12);
        int redraws = r.Pen.Redraws;
        r.Jump(0);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(0, r.Logged("(no redraw) for jump"));   // not even tried: it would hold the jump for 2 s
        r.Do(new Cmd.Next(), wait: 12);
        Assert.Equal(redraws + 2, r.Pen.Redraws);
        r.Do(new Cmd.Previous(), wait: 12);
        Assert.Equal(redraws + 3, r.Pen.Redraws);
        Assert.Equal(0, r.Logged("Song sound check:"));
        Assert.Equal(0, r.R.SilentTold);
        r.NoLoopRestart();
    }

    [Fact] // [EDGE-cued-dance-music-15]
    public void CueSwapOn_MusicMappedOrMapRemoved_Redraws()
    {
        using var r = Swapping(c => c.Config.ExperimentalCueSwap = true);
        r.Cue(0, Bibbidiba);
        r.Play(0, wait: 5);
        int redraws = r.Pen.Redraws;
        r.Cue(0, Bibbidiba, Lights);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        r.R.Wait(5);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Cue(0, Lights, BibOff);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        r.R.Wait(5);
        Assert.Equal(redraws + 2, r.Pen.Redraws);
        Assert.Null(r.Pen.DanceMap);
    }
}
