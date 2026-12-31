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

/// <summary>A cued dance without the DJ mod's effect calls shows its stage all the same (docs/design/dances-and-vfx.md, "The DJ mod's effects on other dances").</summary>
public class CuedDanceVfxTests
{
    private const string Bt = "chara/human/c0101/animation/a0001/bt_common/";
    private const string StepLoop = Bt + "emote/dance_male_loop.pap", HumLoop = Bt + "emote/loop_emot19_loop.pap", HumStart = Bt + "emote/loop_emot19_start.pap";
    private static readonly string HumOther = HumLoop.Replace("c0101", "c0201");
    private const string Stone = "sound/stonefly.scd", Stage16 = "vfx/pickles16.avfx";
    private const ushort Step = 101, Hum = 187;

    private static readonly CueChange Bibbidiba = Set("Milk", "Hum emote", "On"), BibOff = Set("Milk", "Hum emote", "Off"),
        Cat = Set("Cats", "Dances", "Cat"), Dog = Set("Cats", "Dances", "Dog"), Dj = Set("Cats", "Dances", "DJ"), HumCat = Set("Cats", "Hums", "HumCat"),
        StageOn = Set("Stage", "Stage", "Big"), StageOff = Set("Stage", "Stage", "Off"), WingsOn = Set("Stage", "Wings", "On"), WingsOff = Set("Stage", "Wings", "Off");

    private static readonly EmoteCatalog Emotes = EmoteCatalog.Build(
    [
        new EmoteRow(Step, "Step Dance", "/stepdance", LoopTimelineId: 1101, ModeId: 1, LoopKey: "emote/dance_male_loop", HoldsLoop: true),
        new EmoteRow(Hum, "Hum", "/hum", LoopTimelineId: 1187, ModeId: 1, LoopKey: "emote/loop_emot19_loop", HoldsLoop: true),
    ],
    [(Step, ["/stepdance"])]);

    private static string Option(string name, params (string Path, string File)[] files) =>
        $$"""{ "Name": "{{name}}", "Files": { {{string.Join(",", files.Select(f => $"\"{f.Path}\": \"{f.File}\""))}} } }""";

    internal sealed class Rig : IDisposable   // also VenueDancePlaceTests
    {
        public readonly ControllerRig R = new();
        public FakePenumbra Pen => R.Pen;
        public PlaybackController C => R.Controller;
        /// <summary>Who really has a path, when it isn't the option's own file.</summary>
        public readonly Dictionary<string, string?> Owner = new();
        public readonly FakeSeekFiles Seeks = new();

        public Rig(Action<ControllerRig>? setup = null, bool stage = true)
        {
            R.Emotes = Emotes;
            R.Emote.ById = true;
            R.Seeks = Seeks;
            R.Config.ExpressionEmoteEnabled = false;
            R.Config.SongModDirectories.Add("Muzik");
            R.Config.SongModsChosen = true;
            foreach (string s in new[] { "a.scd", "b.scd", "c.scd" }) R.Mods.WriteBytes("Muzik", s, [1]);
            R.Mods.V4("Milk", "[milk] Bibbidiba", ModFixtures.Group("Hum emote",
                Option("On", (HumLoop, "bib.pap"), (HumOther, "bib.pap"), (HumStart, "bib.pap")), Option("Off")));
            R.Mods.WriteBytes("Milk", "bib.pap", WingFixtures.Dance([new WingItem("C063", Stone, Loop: -1)]));
            R.Mods.V4("Cats", "Cats",
                ModFixtures.Group("Dances", Option("Off"), Option("Cat", (StepLoop, "cat.pap")), Option("Dog", (StepLoop, "dog.pap")), Option("DJ", (StepLoop, "dj.pap"))),
                ModFixtures.Group("Hums", Option("Off"), Option("HumCat", (HumLoop, "humcat.pap"))));
            R.Mods.WriteBytes("Cats", "cat.pap", WingFixtures.Dance([new WingItem("C042")]));
            R.Mods.WriteBytes("Cats", "dog.pap", WingFixtures.Dance(["vfx/dog.avfx"]));
            R.Mods.WriteBytes("Cats", "humcat.pap", WingFixtures.Dance(["vfx/humcat.avfx"]));
            R.Mods.WriteBytes("Cats", "dj.pap", WingFixtures.Dance(["vfx/bpmloop-others.avfx", Stage16]));
            R.Mods.V4("Stage", "DJ Pickles",
                ModFixtures.Group("Stage", Option("Off"), Option("Big", (Stage16, "stage.avfx"))),
                ModFixtures.Group("Wings", Option("Off"), Option("On", (DjEffects.StepDanceTimeline, "wings.tmb"), (DjEffects.Wings, "wings.avfx"))));
            foreach (var (dir, name) in new[] { ("Milk", "[milk] Bibbidiba"), ("Cats", "Cats"), ("Stage", "DJ Pickles") }) Pen.List![dir] = name;
            Pen.Mods["Milk"] = On(("Hum emote", ["Off"]));
            Pen.Mods["Cats"] = On(("Dances", ["Off"]), ("Hums", ["Off"]));
            Pen.Mods["Stage"] = On(("Stage", [stage ? "Big" : "Off"]), ("Wings", ["Off"]));
            foreach (var d in new[] { "Milk", "Cats", "Stage" }) R.Config.CueMods.Add(new CueModData { ModDirectory = d });
            Pen.Resolver = Resolve;
            setup?.Invoke(R);
            R.Start();
            R.Add(CueRig.Songs);
            R.Update();
        }

        public string File(string mod, string file) => Path.GetFullPath(Path.Combine(R.Mods.Root, mod, file));

        // What Penumbra would play: the option on now, unless another mod has the path.
        private string? Resolve(string path)
        {
            if (Owner.TryGetValue(path, out var other)) return other;
            if (path is HumLoop && Pen.Selected("Cats", "Hums") == "HumCat") return File("Cats", "humcat.pap");
            if (path is HumLoop or HumStart || path == HumOther) return Pen.Selected("Milk", "Hum emote") == "On" ? File("Milk", "bib.pap") : path;
            if (path == StepLoop) return Pen.Selected("Cats", "Dances") is { } d and not "Off" ? File("Cats", d.ToLowerInvariant() + ".pap").Replace('\\', '/') : path;
            if (path == Stage16) return Pen.Selected("Stage", "Stage") == "Big" ? File("Stage", "stage.avfx") : path;
            if (path is DjEffects.StepDanceTimeline or DjEffects.Wings) return Pen.Selected("Stage", "Wings") == "On" ? File("Stage", "wings") : path;
            return path;
        }

        public Guid Id(int i) => C.Queue.Entries[i].EntryId;
        public void Cue(int i, params CueChange[] changes) { C.Post(new Edit.EditCue([Id(i)], new CueEdit.Replace(new Cue(changes)))); R.Update(2); }
        public void Play(int i, double wait = 5) { C.Post(new Cmd.Play(Id(i))); R.Update(2); R.Wait(wait); }
        public void Do(Cmd c, double wait = 5) { C.Post(c); R.Update(2); R.Wait(wait); }
        public void Next() => Do(new Cmd.Next());
        public void Apply(int i) { C.Post(new Edit.ApplyCueNow(Id(i))); R.Update(2); R.Wait(5); }
        public string? Mapped(string path) => Pen.DanceMap?.GetValueOrDefault(path);
        /// <summary>The path's mapped file is a copy with the stage's call; how often it calls the wings.</summary>
        public bool Staged(string path = HumLoop) => Mapped(path) is { } f && Path.GetFileName(f).StartsWith("dance-") && WingFixtures.Count(System.IO.File.ReadAllBytes(f), Stage16) == 1;
        public int WingCalls(string path) => WingFixtures.Count(System.IO.File.ReadAllBytes(Mapped(path)!), DjEffects.Wings);
        public int Logged(string text) => R.Log.Lines.Count(l => l.Text.Contains(text));
        public int Restarts => R.Emote.RestartCalls;
        public void Dispose() => R.Dispose();
    }

    private static void Rival(ControllerRig c)
    {
        c.Mods.V4("Rival", "Rival", ModFixtures.Group("Always", Option("X", (HumLoop, "x.pap")), Option("Y", (HumLoop, "y.pap"))));
        c.Pen.List!["Rival"] = "Rival";
        c.Pen.Mods["Rival"] = On(("Always", ["X"])) with { Priority = 9999 };
        c.Config.CueMods.Add(new CueModData { ModDirectory = "Rival" });
    }

    // ------------------------------------------------------------------ the stage shows

    [Fact] // [AC-cued-dance-vfx-1][EDGE-cued-dance-vfx-6][EDGE-cued-dance-vfx-7]
    public void OwnMusicDance_StageOn_MapsCopyAndSong_BeforeRedraw()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.True(r.Staged());
        Assert.Equal(r.Mapped(HumLoop), r.Mapped(HumOther));   // one file for both races
        Assert.Equal("a.scd", Path.GetFileName(r.Mapped(Stone)));
        Assert.Equal(new[] { HumLoop, HumOther, Stone }.Order(), r.Pen.DanceMap!.Keys.Order());   // not the start
        Assert.True(r.Pen.Calls.LastIndexOf("DanceSet") < r.Pen.Calls.LastIndexOf("Redraw"));
        Assert.Equal([Hum], r.R.Emote.Played);
        Assert.Equal(1, r.Logged("shows the DJ mod's effects"));
        Assert.Single(r.Pen.DanceMaps);
    }

    [Fact] // [AC-cued-dance-vfx-2][AC-cued-dance-vfx-3]
    public void SilentDance_Mapped_DanceWithSlots_LeftAlone()
    {
        using var r = new Rig();
        r.Cue(0, Cat);
        r.Cue(1, Dj);
        r.Play(0);
        Assert.True(r.Staged(StepLoop));
        Assert.Equal([StepLoop], r.Pen.DanceMap!.Keys);
        r.Next();
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(0, r.Logged("may not show"));
    }

    [Fact] // [AC-cued-dance-vfx-4]
    public void NoEffectOn_OnlyTodaysMap()
    {
        using var r = new Rig(stage: false);
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
        Assert.Equal(0, r.Logged("may not show"));
    }

    [Fact] // [AC-cued-dance-vfx-7]
    public void ThreeSongs_SameCopy_OneMapEach_NoLoopRestart()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        var file = r.Mapped(HumLoop);
        int restarts = r.Restarts, redraws = r.Pen.Redraws;
        foreach (string song in new[] { "b.scd", "c.scd" })
        {
            r.Next();
            Assert.Equal((file, song), (r.Mapped(HumLoop), Path.GetFileName(r.Mapped(Stone))));
        }
        Assert.Equal(3, r.Pen.DanceMaps.Count);
        Assert.Equal((restarts, redraws + 2), (r.Restarts, r.Pen.Redraws));
    }

    [Theory] // [AC-cued-dance-vfx-8]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void StepDance_WingsCalledOnce(bool wings, int calls)
    {
        using var r = new Rig();
        r.Cue(0, Cat, wings ? WingsOn : WingsOff);
        r.Cue(1, BibOff, Bibbidiba);
        r.Play(0);
        Assert.Equal(calls, r.WingCalls(StepLoop));
        r.Next();
        Assert.Equal(1, r.WingCalls(HumLoop));   // no shared timeline there
    }

    [Theory] // [AC-cued-dance-vfx-6]
    [InlineData("stop")]
    [InlineData("end")]
    [InlineData("unload")]
    public void StopQueueEndUnload_RemoveMap_CopiesStay(string how)
    {
        using var r = new Rig();
        r.Cue(2, Bibbidiba);
        r.Play(2);
        string file = r.Mapped(HumLoop)!;
        if (how == "stop") r.Do(new Cmd.Stop());
        else if (how == "end") r.R.Wait(70);
        else r.C.CancelScan();
        if (how != "unload") Assert.Null(r.Pen.DanceMap);   // the unload's removal is PenumbraIpc's
        Assert.True(File.Exists(file));
    }

    // ------------------------------------------------------------------ not ready, failed, refused

    [Fact] // [AC-cued-dance-vfx-5]
    public void NotReady_PlaysAsToday_Logged_ApplyNowMaps()
    {
        Action? pass = null;
        using var r = new Rig(c => c.DanceCopies = new DanceCopyStore(c.Log, f =>
        {
            var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), DanceCopy>?>();
            var before = pass;
            pass = () => { before?.Invoke(); done.TrySetResult(f()); };
            return done.Task;
        }));
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
        Assert.Equal(1, r.Logged("its copy with them isn't ready yet"));
        for (int i = 0; i < 4; i++) { pass!(); r.R.Update(); }
        r.Apply(0);
        Assert.True(r.Staged());
    }

    [Fact] // [AC-cued-dance-vfx-5][EDGE-cued-dance-vfx-26]
    public void FailedCopy_PlaysAsToday_Logged_NotTriedEveryFrame()
    {
        int passes = 0;
        using var r = new Rig(c =>
        {
            File.WriteAllText(Path.Combine(c.Mods.Root, DanceCopyStore.FolderName), "in the way");
            c.DanceCopies = new DanceCopyStore(c.Log, f => { passes++; return Task.FromResult(f()); });
        });
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
        Assert.Equal(1, r.Logged("a copy with them couldn't be made"));
        int before = passes;
        r.R.Update(300);
        Assert.Equal(before, passes);
        Assert.Equal(1, r.Logged("one couldn't be made"));
    }

    [Fact] // [EDGE-cued-dance-vfx-15]
    public void CopyDeleted_PlaysAsToday_ThenBack()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        File.Delete(Directory.GetFiles(Path.Combine(r.R.Mods.Root, DanceCopyStore.FolderName)).Single());
        r.Play(0);
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
        r.Next();
        Assert.True(r.Staged());
    }

    [Theory] // [EDGE-cued-dance-vfx-9]
    [InlineData("effects")]
    [InlineData("music")]
    [InlineData("always")]
    public void Refused_TodaysMapNext_ThenOriginals(string what)
    {
        using var r = new Rig(Rival);
        bool Copies(IReadOnlyDictionary<string, string> m) => m.Values.Any(f => Path.GetFileName(f).StartsWith("dance-"));
        r.Cue(0, Bibbidiba);
        r.Pen.FailDanceSet = 7;
        r.Pen.FailDanceSetFor = m => what switch { "music" => m.ContainsKey(Stone), "always" => true, _ => Copies(m) };
        r.Play(0);
        if (what == "always") Assert.Null(r.Pen.DanceMap);
        else Assert.Equal("bib.pap", Path.GetFileName(r.Mapped(HumLoop)));
        Assert.Equal(what == "effects", r.Mapped(Stone) != null);
        Assert.Equal(what == "effects" ? 2 : 3, r.Pen.DanceMaps.Count);
        r.Pen.FailDanceSet = null;
        r.Play(0);
        Assert.True(r.Staged());
        Assert.NotNull(r.Mapped(Stone));
    }

    [Theory] // [EDGE-cued-dance-vfx-9][EDGE-cued-dance-vfx-23]
    [InlineData("copies")]
    [InlineData("every map")]
    [InlineData("removal")]
    public void ExtraStep_Refusals_NeverAnotherDancesCopy(string what)
    {
        using var r = new Rig(c => c.Mods.WriteBytes("Cats", "humcat.pap", WingFixtures.Dance(["vfx/humcat.avfx", new WingItem("C063", Stone, Loop: -1)])));
        r.Cue(0, Bibbidiba);
        r.Cue(1, HumCat);   // the same emote's loop, with music of its own: the step sets a map
        r.Play(0);
        string bib = r.Mapped(HumLoop)!;
        if (what == "removal") r.Pen.FailDanceRemove = 5;
        else r.Pen.FailDanceSet = 7;
        r.Pen.FailDanceSetFor = m => what != "copies" || m.Values.Any(f => Path.GetFileName(f).StartsWith("dance-"));
        r.Next();
        switch (what)
        {
            case "copies":
                Assert.Equal([Stone], r.Pen.DanceMaps[1].Keys);   // the step itself
                Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
                Assert.Equal("b.scd", Path.GetFileName(r.Mapped(Stone)));
                break;
            case "every map":
                Assert.Null(r.Pen.DanceMap);
                break;
            default:
                Assert.Equal(bib, r.Mapped(HumLoop));   // Penumbra keeps it: said once
                Assert.Single(r.C.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));
                break;
        }
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        (r.Pen.FailDanceSet, r.Pen.FailDanceRemove) = (null, null);
        r.Next();
        Assert.True(r.Staged());
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(r.Mapped(HumLoop)!), "vfx/humcat.avfx"));
        Assert.Equal("c.scd", Path.GetFileName(r.Mapped(Stone)));
    }

    [Fact] // [EDGE-cued-dance-vfx-9][EDGE-cued-dance-vfx-23]
    public void ExtraStep_NothingToMap_RemovalRefused_Warned_NextSwitchRepairs()
    {
        using var r = new Rig();
        r.Cue(0, Cat);
        r.Cue(1, Dog);
        r.Play(0);
        string cat = r.Mapped(StepLoop)!;
        r.Pen.FailDanceClear = 5;
        r.Next();
        Assert.Equal(cat, r.Mapped(StepLoop));
        Assert.Single(r.C.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));
        r.Pen.FailDanceClear = null;
        r.Next();
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(r.Mapped(StepLoop)!), "vfx/dog.avfx"));
    }

    [Fact] // [EDGE-cued-dance-vfx-10][EDGE-cued-dance-vfx-15]
    public void CopyGoesDuringTheDance_OneRedraw_OneLoopRestart()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        int restarts = r.Restarts, redraws = r.Pen.Redraws;
        File.Delete(r.Mapped(HumLoop)!);
        r.Next();
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
        Assert.Equal((restarts + 1, redraws + 1), (r.Restarts, r.Pen.Redraws));
    }

    [Fact] // [EDGE-cued-dance-vfx-15]
    public void DancesOwnFileGone_ItsCopyIsNotUsed()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        File.Delete(r.File("Milk", "bib.pap"));
        r.Play(0);
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
    }

    [Fact] // [EDGE-cued-dance-vfx-9]
    public void RemoveRefused_LastMapStays_Warned_NextSwitchRepairs()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        r.Pen.FailDanceRemove = 5;
        r.Next();
        Assert.Equal("a.scd", Path.GetFileName(r.Mapped(Stone)));
        Assert.Single(r.C.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));
        r.Pen.FailDanceRemove = null;
        r.Next();
        Assert.Equal("c.scd", Path.GetFileName(r.Mapped(Stone)));
        Assert.True(r.Staged());
    }

    // ------------------------------------------------------------------ the loop's restart

    [Fact] // [EDGE-cued-dance-vfx-10][EDGE-cued-dance-vfx-28]
    public void CopyComesOn_OneRedraw_OneLoopRestart_StaysWhenEffectsGoOff()
    {
        using var r = new Rig(stage: false);
        r.Cue(0, Bibbidiba);
        r.Cue(1, StageOn);
        r.Cue(2, StageOff);
        r.Play(0);
        int restarts = r.Restarts, redraws = r.Pen.Redraws;
        r.Next();
        Assert.True(r.Staged());
        Assert.Equal((restarts + 1, redraws + 1), (r.Restarts, r.Pen.Redraws));
        r.Next();
        Assert.True(r.Staged());
        Assert.Equal((restarts + 1, redraws + 2), (r.Restarts, r.Pen.Redraws));
    }

    [Fact] // [EDGE-cued-dance-vfx-10][EDGE-cued-dance-vfx-28] (amendment C)
    public void StepDanceVariant_ChangesOnlyWhenTheOtherIsNeeded()
    {
        using var r = new Rig();
        r.Owner[DjEffects.StepDanceTimeline] = "C:/mods/wings.tmb";
        r.Cue(0, Cat);
        r.Cue(1, StageOff);
        r.Play(0);
        Assert.Equal(0, r.WingCalls(StepLoop));
        var file = r.Mapped(StepLoop);
        int restarts = r.Restarts;
        r.Owner[DjEffects.StepDanceTimeline] = DjEffects.StepDanceTimeline;   // the wings go off, and the stage
        r.Next();
        Assert.Equal(file, r.Mapped(StepLoop));
        Assert.Equal(restarts, r.Restarts);
        r.Owner[DjEffects.Wings] = "C:/mods/stage.avfx";   // V5.0.7: a part of its stage is on the wings' slot
        r.Next();
        Assert.Equal(1, r.WingCalls(StepLoop));
        Assert.Equal(restarts + 1, r.Restarts);
    }

    [Fact] // [EDGE-cued-dance-vfx-19]
    public void ApplyNow_StageOn_MapsWithRedraw_OneLoopRestart()
    {
        using var r = new Rig(stage: false);
        r.Cue(0, Bibbidiba);
        r.Play(0);
        int restarts = r.Restarts, redraws = r.Pen.Redraws;
        r.Cue(0, Bibbidiba, StageOn);
        r.Apply(0);
        Assert.True(r.Staged());
        Assert.Equal((restarts + 1, redraws + 1), (r.Restarts, r.Pen.Redraws));
    }

    [Fact] // [EDGE-cued-dance-vfx-11]
    public void Jump_KeepsCopy_SoundGetsCut()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        int sets = r.Pen.DanceMaps.Count;
        r.Do(new Cmd.Seek(r.Id(0), TimeSpan.FromSeconds(30)));
        Assert.True(r.Staged());
        Assert.Equal(sets, r.Pen.DanceMaps.Count);
        Assert.StartsWith("cut-", r.Pen.SeekMods.Values.Single()[Stone]);
    }

    // ------------------------------------------------------------------ whose dance plays there

    [Fact] // [EDGE-cued-dance-vfx-8]
    public void RivalDance_CopyWins()
    {
        using var r = new Rig(Rival);
        r.Owner[HumLoop] = "C:/mods/Rival/x.pap";
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.True(r.Staged());
        Assert.Single(r.Pen.DanceMaps);
    }

    [Theory] // [EDGE-cued-dance-vfx-21][EDGE-cued-dance-vfx-22][EDGE-cued-dance-vfx-17]
    [InlineData("race.pap")]
    [InlineData(null)]
    public void AnotherFilePlaysThere_Skipped_OthersMapped(string? owner)
    {
        using var r = new Rig();
        r.Owner[HumLoop] = owner == null ? null : r.File("Milk", owner);   // the same mod's race selector, or a mod Cue-cumber doesn't list
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Null(r.Mapped(HumLoop));
        Assert.True(r.Staged(HumOther));
        Assert.Equal(1, r.Logged("another dance has its place"));
    }

    [Fact] // [EDGE-cued-dance-vfx-17]
    public void ResolveNull_CountsAsOff()
    {
        using var r = new Rig();
        foreach (string s in DjEffects.Slots) r.Owner[s] = null;
        r.Cue(0, Bibbidiba);
        r.Play(0);
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
    }

    [Fact] // [EDGE-cued-dance-vfx-23][EDGE-cued-dance-vfx-18]
    public void TwoDancesSameEmote_LastMapLiftedBeforeAsking()
    {
        using var r = new Rig();
        r.Cue(0, Cat);
        r.Cue(1, Dog);
        r.Play(0);
        string cat = r.Mapped(StepLoop)!;
        r.Next();
        Assert.True(r.Staged(StepLoop));
        Assert.NotEqual(cat, r.Mapped(StepLoop));
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(r.Mapped(StepLoop)!), "vfx/dog.avfx"));
        r.Play(0);
        r.Owner[StepLoop] = "C:/mods/Unlisted/x.pap";
        r.Next();
        Assert.Null(r.Pen.DanceMap);   // the last song's copy doesn't hide the owner
    }

    [Fact] // [EDGE-cued-dance-vfx-18]
    public void TwoDancesOnePath_NewestOwns()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba, HumCat);
        r.Play(0);
        Assert.Equal(1, WingFixtures.Count(File.ReadAllBytes(r.Mapped(HumLoop)!), "vfx/humcat.avfx"));
        Assert.True(r.Staged(HumOther));
    }

    [Fact] // [EDGE-cued-dance-vfx-23]
    public void SameDance_ExtraStepOnlyWhenASettingWasWritten_NeverARestart()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Cue(2, StageOff);
        r.Play(0);
        int restarts = r.Restarts;
        r.Next();
        Assert.Equal(2, r.Pen.DanceMaps.Count);
        r.Next();
        Assert.Equal(4, r.Pen.DanceMaps.Count);
        Assert.True(r.Staged());
        Assert.Equal(restarts, r.Restarts);
    }

    [Fact] // [EDGE-cued-dance-vfx-12]
    public void CollectionChange_AsksAgain_MapsInNew()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Play(0);
        var other = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
        r.Pen.Lookup = CollectionLookup.Found(other);
        r.Next();
        Assert.True(r.Staged());
        Assert.Equal(other, r.Pen.DanceCollection);
    }

    [Fact] // [EDGE-cued-dance-vfx-20]
    public void MultiGroup_NeverCopied()
    {
        using var r = new Rig(c => c.Mods.V4("Cats", "Cats", ModFixtures.TypedGroup("Dances", "Multi", Option("Cat", (StepLoop, "cat.pap")))));
        r.Cue(0, Cat);
        r.Play(0);
        Assert.Null(r.Pen.DanceMap);
        Assert.False(Directory.Exists(Path.Combine(r.R.Mods.Root, DanceCopyStore.FolderName)));
    }

    [Fact] // [EDGE-cued-dance-vfx-16]
    public void CancelScan_WaitsForCopyPass()
    {
        var gate = new TaskCompletionSource<Dictionary<(string Mod, string Source), DanceCopy>?>();
        using var r = new Rig(c => c.DanceCopies = new DanceCopyStore(c.Log, f => gate.Task));
        r.Cue(0, Bibbidiba);
        var task = r.C.CancelScan();
        Assert.False(task!.IsCompleted);
        gate.SetResult(null);
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)));
    }
}
