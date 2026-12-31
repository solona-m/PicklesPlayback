using PicklesPlayback.Interop;
using PicklesPlayback.Library;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;
using Rig = PicklesPlayback.Tests.CuedDanceVfxTests.Rig;

namespace PicklesPlayback.Tests;

/// <summary>A cued dance stands at a venue's booth (docs/design/dances-and-vfx.md, "Standing at a venue's booth"): what Penumbra is told to map.</summary>
public class VenueDancePlaceTests
{
    private const string Bt = "chara/human/c0101/animation/a0001/bt_common/";
    private const string StepLoop = Bt + "emote/dance_male_loop.pap", HumLoop = Bt + "emote/loop_emot19_loop.pap", Stone = "sound/stonefly.scd";

    private static readonly CueChange Bibbidiba = Set("Milk", "Hum emote", "On"), Cat = Set("Cats", "Dances", "Cat"), Dog = Set("Cats", "Dances", "Dog"),
        Dj = Set("Cats", "Dances", "DJ"), DancesOff = Set("Cats", "Dances", "Off"), StageOff = Set("Stage", "Stage", "Off"),
        BoothOn = Set("Venue", "Booth", "On"), OtherTheme = Set("Venue", "Booth", "Neon"), BoothOff = Set("Venue", "Booth", "Off"),
        RefitOn = Set("Venue", "Refit", "On"), RefitOff = Set("Venue", "Refit", "Off");

    private static string Option(string name, params (string Path, string File)[] files) =>
        $$"""{ "Name": "{{name}}", "Files": { {{string.Join(",", files.Select(f => $"\"{f.Path}\": \"{f.File}\""))}} } }""";

    private static byte[] Dance(float front, string effect, float bottom = 0.9f, string? sound = null) => HavokFixtures.Dance(
        HavokFixtures.Make(Fmt.Predictive, front, bottom, bottom + 0.2f), sound == null ? [effect] : [effect, new WingItem("C063", sound, Loop: -1)]);

    /// <summary>The stage tests' rig, with dances that can be moved and a venue: "Booth" alone, and "Refit", whose option also refits a dance.</summary>
    private static Rig Venue(string booth = "On", string refit = "Off", Action<ControllerRig>? more = null, bool stage = true)
    {
        var r = new Rig(c =>
        {
            c.Mods.WriteBytes("Milk", "bib.pap", Dance(0.1f, "vfx/bib.avfx", sound: Stone));
            c.Mods.WriteBytes("Cats", "cat.pap", Dance(0.6f, "vfx/cat.avfx"));
            c.Mods.WriteBytes("Cats", "dog.pap", Dance(0f, "vfx/dog.avfx"));
            c.Mods.WriteBytes("Cats", "dj.pap", Dance(0.1f, "vfx/pickles16.avfx"));
            c.Mods.V4("Venue", "Venue",
                ModFixtures.Group("Booth", Option("Off"), Option("On", (DjEffects.Booth, "desk.avfx")), Option("Neon", (DjEffects.Booth, "neon.avfx"))),
                ModFixtures.Group("Refit", Option("Off"), Option("On", (DjEffects.Booth, "desk.avfx"), (Bt + "emote/other_loop.pap", "other.pap"))));
            c.Pen.List!["Venue"] = "Venue";
            c.Pen.Mods["Venue"] = On(("Booth", [booth]), ("Refit", [refit]));
            c.Config.CueMods.Add(new CueModData { ModDirectory = "Venue", Roles = [new CueRoleData { GroupName = "Refit", Role = CueRole.Vfx }] });
            var others = c.Pen.Resolver!;
            c.Pen.Resolver = p => p == DjEffects.Booth && (c.Pen.Selected("Venue", "Booth") != "Off" || c.Pen.Selected("Venue", "Refit") != "Off") ? "C:/mods/Venue/desk.avfx" : others(p);
            more?.Invoke(c);
        }, stage);
        return r;
    }

    private static void Cue(Rig r, int i, params CueChange[] changes) { r.Cue(i, changes); r.R.Update(8); }   // ...and its copies are made and moved

    private static float Front(string file)
    {
        byte[] b = File.ReadAllBytes(file);
        return MathF.Round(DanceFit.Hips(b.AsSpan(PapFile.Parse(b).Havok)).Forward.Max, 2);
    }

    private static float? At(Rig r, string path = StepLoop) => r.Mapped(path) is { } f ? Front(f) : null;

    private static DanceCopy Copy(Rig r, string mod = "Cats", string file = "cat.pap") => r.R.DanceCopies!.Of(mod, file)!;
    private static void Ready(Rig r, string mod = "Cats", string file = "cat.pap") => Assert.NotNull(Copy(r, mod, file).Move!.File);

    // ------------------------------------------------------------------ at the booth, or not

    [Fact] // [AC-venue-dance-place-1]
    public void VenueOn_DanceStartsMoved_WithStageAndSong()
    {
        using var r = Venue();
        Cue(r, 0, Bibbidiba);
        r.Play(0);
        Assert.True(r.Staged());
        Assert.Equal((0.32f, "a.scd"), (At(r, HumLoop), Path.GetFileName(r.Mapped(Stone))));
        Assert.Equal(1, r.Logged("and it stands at the venue's booth"));
        Assert.Single(r.Pen.DanceMaps);
        Cue(r, 1, Cat);
        r.Next();
        Assert.Equal(0.32f, At(r));   // back from 0.6
    }

    [Fact] // [AC-venue-dance-place-2]
    public void OtherThemeAndSong_SameFile()
    {
        using var r = Venue();
        Cue(r, 0, Cat);
        Cue(r, 1, OtherTheme);
        r.Play(0);
        string file = r.Mapped(StepLoop)!;
        r.Next();
        Assert.Equal("Neon", r.Pen.Selected("Venue", "Booth"));
        Assert.Equal(file, r.Mapped(StepLoop));
        r.Do(new Cmd.Stop());
        r.Play(1);
        Assert.Equal(file, r.Mapped(StepLoop));
        Assert.Equal(0.32f, Front(file));
    }

    [Theory] // [AC-venue-dance-place-3][EDGE-venue-dance-place-13]
    [InlineData(true)]
    [InlineData(false)]
    public void NoBooth_Build40Copy_AlthoughAMovedOneIsReady(bool stage)
    {
        using var r = Venue(booth: "Off", stage: stage);
        Cue(r, 0, Cat);
        Ready(r);
        r.Play(0);
        if (stage) Assert.Equal((Copy(r).File, 0.6f), (r.Mapped(StepLoop), At(r)));
        else Assert.Null(r.Pen.DanceMap);
        Assert.Equal(0, r.Logged("venue's booth"));
    }

    [Fact] // [AC-venue-dance-place-4]
    public void StandsRight_Build40Copy_NothingLogged_ControlMoves()
    {
        using var r = Venue(more: c => c.Mods.WriteBytes("Cats", "cat.pap", Dance(0.343f, "vfx/cat.avfx")));
        Cue(r, 0, Cat);
        Cue(r, 1, Dog);
        r.Play(0);
        Assert.Equal((Copy(r).File, 0), (r.Mapped(StepLoop), r.Logged("venue's booth")));
        r.Next();
        Assert.Equal(0.32f, At(r));
    }

    [Theory] // [AC-venue-dance-place-6]
    [InlineData("Unreadable", "this app can't move it")]
    [InlineData("Low", "it is danced low, or made in Lalafell size")]
    [InlineData("LimitReached", "this session's limit for moved copies is reached")]
    [InlineData("NotWritten", "its moved copy couldn't be written")]
    [InlineData("not ready", "its moved copy isn't ready yet")]
    public void NotMoved_StageShows_ReasonLogged(string why, string words)
    {
        int runs = 0;
        using var r = Venue(more: c =>
        {
            if (why == "Unreadable") c.Mods.WriteBytes("Cats", "cat.pap", WingFixtures.Dance(["vfx/cat.avfx"]));
            if (why == "Low") c.Mods.WriteBytes("Cats", "cat.pap", Dance(0.6f, "vfx/cat.avfx", bottom: 0.2f));
            var never = new TaskCompletionSource<Dictionary<(string Mod, string Source), DanceCopy>?>();
            c.DanceCopies = new DanceCopyStore(c.Log, f =>
            {
                var result = f();
                var copy = result?.Values.FirstOrDefault(x => x.File != null);
                if (copy == null) return Task.FromResult(result);
                runs++;
                return runs > 1 && why == "not ready" ? never.Task : Task.FromResult(result);
            }, maxMoved: why == "LimitReached" ? 10 : DanceCopyStore.MaxMovedBytes);
        });
        FileStream? locked = null;
        if (why == "NotWritten")
        {
            r.Cue(1, Cat);   // its copy is made; the file is in use while it would be moved
            string dir = Path.Combine(r.R.Mods.Root, DanceCopyStore.FolderName);
            foreach (string f in Directory.GetFiles(dir)) File.Delete(f);
            r.R.DanceCopies!.Request(r.R.Mods.Root, [("Cats", "cat.pap", true)]);
            r.R.DanceCopies.Poll();
            locked = File.Open(Copy(r).File!, FileMode.Open, FileAccess.Read, FileShare.None);
            r.R.DanceCopies.Poll();
            locked.Dispose();
        }
        Cue(r, 0, Cat);
        r.Play(0);
        Assert.Equal(Copy(r).File, r.Mapped(StepLoop));
        Assert.True(r.Staged(StepLoop));
        Assert.Equal(1, r.Logged("isn't moved to the venue's booth: " + words));
    }

    [Fact] // [AC-venue-dance-place-8]
    public void DanceWithSlots_MapUnchanged_ControlMoves()
    {
        using var r = Venue();
        Cue(r, 0, Dj);
        Cue(r, 1, Cat);
        r.Play(0);
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(0, r.Logged("venue's booth"));
        r.Next();
        Assert.Equal(0.32f, At(r));
    }

    [Fact] // [AC-venue-dance-place-9]
    public void LowDance_StaysPut_ControlMoves()
    {
        using var r = Venue(more: c => c.Mods.WriteBytes("Cats", "cat.pap", Dance(0.6f, "vfx/cat.avfx", bottom: 0.2f)));
        Cue(r, 0, Cat);
        Cue(r, 1, Dog);
        r.Play(0);
        Assert.Equal(0.6f, At(r));
        r.Next();
        Assert.Equal(0.32f, At(r));
    }

    [Fact] // [EDGE-venue-dance-place-14]
    public void BoothUnknown_NotMoved_AlthoughReady()
    {
        using var r = Venue(more: c => { var all = c.Pen.Resolver!; c.Pen.Resolver = p => p == DjEffects.Booth ? null : all(p); });
        Cue(r, 0, Cat);
        Ready(r);
        r.Play(0);
        Assert.Equal(Copy(r).File, r.Mapped(StepLoop));
    }

    // ------------------------------------------------------------------ a dance that goes on keeps its place

    [Theory] // [AC-venue-dance-place-5][AC-venue-dance-place-10][EDGE-venue-dance-place-1]
    [InlineData(true)]
    [InlineData(false)]
    public void VenueComesOrGoes_SameDance_KeepsPlace_NoRestart_LoggedOnce(bool comes)
    {
        using var r = Venue(booth: comes ? "Off" : "On");
        Cue(r, 0, Cat);
        Cue(r, 1, comes ? BoothOn : BoothOff);
        Ready(r);
        r.Play(0);
        string file = r.Mapped(StepLoop)!;
        Assert.Equal(comes ? 0.6f : 0.32f, Front(file));
        int restarts = r.Restarts, redraws = r.Pen.Redraws;
        string came = "keeps its own place although a venue's booth is on now", went = "keeps its place at the booth although none is on now";
        r.Next();
        r.Next();
        Assert.Equal((file, restarts, redraws + 2), (r.Mapped(StepLoop), r.Restarts, r.Pen.Redraws));
        Assert.Equal(comes ? (1, 0) : (0, 1), (r.Logged(came), r.Logged(went)));
        r.Play(0);   // as at the start: it stands right again
        Cue(r, 1, comes ? BoothOn : BoothOff);
        r.Next();
        Assert.Equal((file, restarts), (r.Mapped(StepLoop), r.Restarts));
        Assert.Equal(comes ? (2, 0) : (0, 2), (r.Logged(came), r.Logged(went)));
    }

    [Fact] // [AC-venue-dance-place-10]
    public void VenueAndStageGo_StillLogged()
    {
        using var r = Venue();
        Cue(r, 0, Cat);
        Cue(r, 1, BoothOff, StageOff);
        r.Play(0);
        r.Next();
        Assert.Equal(0.32f, At(r));
        Assert.Equal(1, r.Logged("keeps its place at the booth"));
    }

    [Theory] // [EDGE-venue-dance-place-2]
    [InlineData(true)]
    [InlineData(false)]
    public void RefitRestartsTheLoop_FollowsTheBooth(bool comes)
    {
        using var r = Venue(booth: "Off", refit: comes ? "Off" : "On");
        Cue(r, 0, Cat);
        Cue(r, 1, comes ? RefitOn : RefitOff);
        r.Play(0);
        Assert.Equal(comes ? 0.6f : 0.32f, At(r));
        int restarts = r.Restarts, redraws = r.Pen.Redraws;
        r.Next();
        Assert.Equal(comes ? 0.32f : 0.6f, At(r));
        Assert.Equal((restarts + 1, redraws + 1), (r.Restarts, r.Pen.Redraws));
        Assert.Equal(0, r.Logged("keeps its"));
    }

    [Theory] // [EDGE-venue-dance-place-2][EDGE-venue-dance-place-11]
    [InlineData(true)]
    [InlineData(false)]
    public void WingsVariantChanges_FollowsTheBooth(bool comes)
    {
        using var r = Venue(booth: comes ? "Off" : "On");
        Cue(r, 0, Cat);
        Cue(r, 1, comes ? BoothOn : BoothOff);
        r.Play(0);
        Assert.Equal(1, r.WingCalls(StepLoop));
        int restarts = r.Restarts;
        r.Owner[DjEffects.StepDanceTimeline] = "C:/mods/wings.tmb";
        r.Next();
        Assert.Equal((0, comes ? 0.32f : 0.6f, restarts + 1), (r.WingCalls(StepLoop), At(r), r.Restarts));
    }

    [Fact] // [EDGE-venue-dance-place-11]
    public void StepDance_SharedWings_MovedWithoutWings()
    {
        using var r = Venue();
        r.Owner[DjEffects.StepDanceTimeline] = r.Owner[DjEffects.Wings] = "C:/mods/wings";
        Cue(r, 0, Cat);
        r.Play(0);
        Assert.Equal((0, 0.32f), (r.WingCalls(StepLoop), At(r)));
        string file = r.Mapped(StepLoop)!;
        int restarts = r.Restarts;
        r.Owner.Clear();   // the wings go off: the variant without them stays
        r.Next();
        Assert.Equal((file, restarts), (r.Mapped(StepLoop), r.Restarts));
    }

    [Theory] // [EDGE-venue-dance-place-17]
    [InlineData(true)]
    [InlineData(false)]
    public void StopThenPlay_FollowsTheBooth(bool comes)
    {
        using var r = Venue(booth: comes ? "Off" : "On");
        Cue(r, 0, Cat);
        r.Play(0);
        Assert.Equal(comes ? 0.6f : 0.32f, At(r));
        r.Pen.Mods["Venue"] = On(("Booth", [comes ? "On" : "Off"]), ("Refit", ["Off"]));
        r.Next();
        Assert.Equal(comes ? 0.6f : 0.32f, At(r));
        r.Do(new Cmd.Stop());
        r.Play(0);
        Assert.Equal(comes ? 0.32f : 0.6f, At(r));
    }

    // ------------------------------------------------------------------ files and passes

    [Fact] // [EDGE-venue-dance-place-6]
    public void MovedFileDeleted_UnmovedMapped()
    {
        using var r = Venue();
        Cue(r, 0, Cat);
        Ready(r);
        File.Delete(Copy(r).Move!.File!);
        r.Play(0);
        Assert.Equal(Copy(r).File, r.Mapped(StepLoop));
        Assert.Equal(1, r.Logged("its moved copy isn't ready yet"));
    }

    [Fact] // [EDGE-venue-dance-place-9]
    public void MoveNotReady_StartsUnmoved_StaysSo_NextStartMoves()
    {
        var waiting = new Queue<Action>();
        using var r = Venue(more: c =>
        {
            int runs = 0;
            c.DanceCopies = new DanceCopyStore(c.Log, f =>
            {
                var done = new TaskCompletionSource<Dictionary<(string Mod, string Source), DanceCopy>?>();
                var result = f();
                if (runs == 0 && result?.Count is not > 0) return Task.FromResult(result);   // the sweep
                if (runs++ == 0) return Task.FromResult(result);
                waiting.Enqueue(() => done.SetResult(result));
                return done.Task;
            });
        });
        Cue(r, 0, Cat);
        r.Play(0);
        string file = r.Mapped(StepLoop)!;
        Assert.Equal(0.6f, Front(file));
        int restarts = r.Restarts;
        while (waiting.TryDequeue(out var finish)) { finish(); r.R.Update(3); }
        Ready(r);
        r.Next();
        Assert.Equal((file, restarts), (r.Mapped(StepLoop), r.Restarts));
        r.Do(new Cmd.Stop());
        r.Play(0);
        Assert.Equal(0.32f, At(r));
    }

    [Fact] // [EDGE-venue-dance-place-10]
    public void PassWhileDancing_NoRestart()
    {
        using var r = Venue();
        Cue(r, 0, Cat);
        r.Play(0);
        string file = r.Mapped(StepLoop)!;
        int restarts = r.Restarts;
        r.C.Post(new Edit.EditCue([r.Id(2)], new CueEdit.Replace(new Cue([Bibbidiba]))));   // another pass...
        r.C.Post(new Cmd.Next());   // ...and the switch right after it, in the same frame
        r.R.Update();
        Assert.Null(Copy(r, "Milk", "bib.pap").Move);   // so no move has run since
        r.R.Wait(5);
        Assert.Equal((file, restarts), (r.Mapped(StepLoop), r.Restarts));
        Assert.Equal(0.32f, Front(file));
    }

    [Fact] // [EDGE-venue-dance-place-16]
    public void Refused_TodaysOrder()
    {
        using var r = Venue();
        Cue(r, 0, Bibbidiba);
        r.Pen.FailDanceSet = 7;
        r.Pen.FailDanceSetFor = m => m.ContainsKey(HumLoop);
        r.Play(0);
        Assert.Equal(0.32f, Front(r.Pen.DanceMaps[0][HumLoop]));
        Assert.Equal([Stone], r.Pen.DanceMap!.Keys);
        Assert.Equal(2, r.Pen.DanceMaps.Count);
    }

    // ------------------------------------------------------------------ dances and VFX without a redraw

    [Theory] // [EDGE-venue-dance-place-18]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void EmoteRunInsteadOfRedraw_KeepsPlace(bool on, bool applyNow)
    {
        var emitter = new FakeSongEmitter();
        using var r = Venue(booth: "Off", more: c =>
        {
            c.SongEmitter = emitter;
            c.Config.ExperimentalSongSwap = true;
            c.Config.ExperimentalCueSwap = on;
            c.Config.TitleVfxEnabled = false;
            var all = c.Pen.Resolver!;
            c.Pen.Resolver = p => p != SwapSongs.GamePath ? all(p)
                : c.Pen.Selected("Muzik", "Love") is { Length: > 3 } s ? Path.GetFullPath(Path.Combine(c.Mods.Root, "Muzik", s[..1] + ".scd")) : p;
        });
        Cue(r, 0, Cat);
        if (!applyNow) Cue(r, 1, RefitOn);
        r.Play(0);
        Ready(r);
        string file = r.Mapped(StepLoop)!;
        int redraws = r.Pen.Redraws, restarts = r.R.Emote.Restarted.Count;
        if (applyNow) Cue(r, 0, Cat, RefitOn);
        emitter.Calls.Clear();
        var before = r.C.Engine.Snapshot().Elapsed;
        if (applyNow) r.Apply(0);
        else r.Next();
        Assert.Equal("On", r.Pen.Selected("Venue", "Refit"));
        if (on)
        {
            Assert.Equal((file, redraws, restarts + 1), (r.Mapped(StepLoop), r.Pen.Redraws, r.R.Emote.Restarted.Count));
            Assert.Equal(1, r.Logged("ran instead of a redraw"));
            Assert.Equal(1, r.Logged("keeps its own place"));
            Assert.Equal(applyNow ? [] : ["Hold", "Resume"], emitter.Writes);   // the switch's own swap; Apply now leaves the song alone
            if (applyNow) Assert.Equal(before + TimeSpan.FromSeconds(5), r.C.Engine.Snapshot().Elapsed);
        }
        else Assert.Equal((0.32f, redraws + 1), (At(r), r.Pen.Redraws));
    }

    [Fact] // [EDGE-venue-dance-place-18][AC-venue-dance-place-5]
    public void OwnMusicDance_RedrawsAnyway_SoItMoves()
    {
        using var r = Venue(booth: "Off", more: c =>
        {
            c.SongEmitter = new FakeSongEmitter();
            c.Config.ExperimentalSongSwap = c.Config.ExperimentalCueSwap = true;
            c.Config.TitleVfxEnabled = false;
        });
        Cue(r, 0, Bibbidiba);
        r.Play(0);
        Assert.Equal(0.1f, At(r, HumLoop));
        int redraws = r.Pen.Redraws;
        Cue(r, 0, Bibbidiba, RefitOn);
        r.Apply(0);
        Assert.Equal((0.32f, redraws + 1), (At(r, HumLoop), r.Pen.Redraws));
    }

    [Theory] // [AC-venue-dance-place-1][AC-venue-dance-place-5]
    [InlineData(true)]
    [InlineData(false)]
    public void EmotesTakeTurns_EachStartFollowsTheBooth(bool comes)
    {
        using var r = Venue(booth: comes ? "Off" : "On");
        Cue(r, 0, Cat);
        Cue(r, 1, Bibbidiba);
        Cue(r, 2, comes ? [Cat, BoothOn] : [Cat, BoothOff]);   // no dance setting is written from here on, but the other emote starts
        r.Play(0);
        r.Next();
        Assert.Equal(comes ? (0.6f, 0.1f) : (0.32f, 0.32f), (At(r), At(r, HumLoop)));
        int redraws = r.Pen.Redraws, plays = r.R.Emote.PlayCalls;
        r.Next();
        Assert.Equal(comes ? (0.32f, 0.32f) : (0.6f, 0.1f), (At(r), At(r, HumLoop)));
        Assert.Equal((redraws + 1, plays + 1), (r.Pen.Redraws, r.R.Emote.PlayCalls));   // what the other emote needs anyway
        Assert.Equal(0, r.Logged("keeps its"));
    }
}
