using Newtonsoft.Json;
using PicklesPlayback.Emotes;
using PicklesPlayback.Gui;
using PicklesPlayback.Interop;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Dances and VFX without a redraw (docs/design/dance-vfx-swap.md): a dance/VFX-only cue runs the dance emote
/// again instead of redrawing, after the song's swap or on Apply now; every miss redraws as before.</summary>
public class DanceVfxSwapTests
{
    private const ushort StepDance = 101, DanceId = 5, Wave = 16, Smile = 6;
    private static readonly CueChange RunItDown = Set("Pickles", "Dances", "PA: Run It Down");
    private static readonly CueChange Red = Set("Pickles", "Flamethrower", "Red");

    /// <summary>The emotes with an expression (Smile) and a one-shot (Wave), for the expression and loop checks.</summary>
    private static EmoteCatalog CatalogWith(bool loopTimeline = true, bool modes = true) => EmoteCatalog.Build(
        new[]
        {
            new EmoteRow(StepDance, "Step Dance", "/stepdance", LoopTimelineId: loopTimeline ? 1101u : 0, ModeId: modes ? 1u : 0),
            new EmoteRow(DanceId, "Dance", "/dance", LoopTimelineId: 1005, ModeId: modes ? 1u : 0),
            new EmoteRow(Wave, "Wave", "/wave", LoopTimelineId: 1016),
            new EmoteRow(7, "Bow", "/bow", LoopTimelineId: 1007),
            new EmoteRow(Smile, "Smile", "/smile", CategoryId: EmoteCatalog.ExpressionsCategoryId),
        },
        new (uint, IReadOnlyList<string>)[] { (StepDance, new[] { "/stepdance" }), (7, new[] { "/bow" }), (Smile, new[] { "/smile" }) });

    /// <summary>A second cue mod whose "Model" option changes other files (not dance or VFX), given the VFX role.</summary>
    private static void AddLights(ControllerRig r)
    {
        r.Mods.V4("Lights", "lights", ModFixtures.Group("Model", ModFixtures.Off(), ModFixtures.PlainOption("Big")));
        r.Pen.List!["Lights"] = "lights";
        r.Pen.Mods["Lights"] = On(("Model", new[] { "Off" }));
        r.Config.CueMods.Add(new CueModData { ModDirectory = "Lights", Roles = new() { new CueRoleData { GroupName = "Model", Role = CueRole.Vfx } } });
    }

    private sealed class Rig : IDisposable
    {
        public readonly FakeSongEmitter E;
        public readonly CueRig R;

        public Rig(DanceRerunMode mode = DanceRerunMode.RestartLoop, ushort chosen = DanceId, bool on = true, bool mixed = false,
                   FakeSeekFiles? seeks = null, EmoteCatalog? emotes = null, FakeSongEmitter? emitter = null, bool lights = false)
        {
            E = emitter ?? new FakeSongEmitter();
            R = new CueRig(mixed: mixed, seeks: seeks, emotes: emotes, emitter: E, setup: lights ? AddLights : null);
            Config.ExperimentalCueSwap = on;
            Config.CueSwapMode = mode;
            Config.CueSwapEmoteId = chosen;
        }

        public Configuration Config => R.R.Config;
        public FakeEmotePlayer Emote => R.R.Emote;
        public FakeLog Log => R.R.Log;
        public int Redraws => R.Pen.Redraws;
        public PlaybackSnapshot Snap => R.Snap.Playback;

        /// <summary>a playing after its Play-from-stop redraw, the On Play emote (Step Dance) done.</summary>
        public Rig Playing()
        {
            R.Play(0);
            R.R.Wait(1.5);
            Assert.Equal(new[] { StepDance }, Danced);
            E.Calls.Clear();
            return this;
        }

        public void Do(Cmd cmd, int frames = 8) => R.Do(cmd, frames);
        public void Next(int frames = 8) => Do(new Cmd.Next(), frames);

        public void ApplyNow(int i = 0, int frames = 2)
        {
            R.C.Post(new Edit.ApplyCueNow(R.Id(i)));
            R.R.Update(frames);
        }

        public void Wait(double seconds) => R.R.Wait(seconds);

        public List<string> Lines(string part) => Log.Lines.Select(l => l.Text).Where(t => t.Contains(part, StringComparison.Ordinal)).ToList();
        public List<string> Ran => Lines("ran instead of a redraw");
        public List<string> Warnings => Log.Lines.Where(l => l.Level == "Warning").Select(l => l.Text).ToList();

        /// <summary>The emotes played, without the expression (it runs again at each song start).</summary>
        public List<ushort> Danced => Emote.Played.Where(id => id != Smile).ToList();

        /// <summary>No Stop emote: Stop ends the dance locally, so <see cref="FakeEmotePlayer.Stopped"/> shows the handover.</summary>
        public void LocalStopOnly() => Config.StopEmoteEnabled = false;

        public void Dispose() => R.Dispose();
    }

    // ------------------------------------------------------------------ runs

    [Theory] // [AC-dance-vfx-swap-1][EDGE-dance-vfx-swap-35]
    [InlineData("next")]
    [InlineData("prev")]
    [InlineData("row")]
    [InlineData("autoplay")]
    public void Switch_DanceCueOnly_SwapsSongThenRestartsLoop_NoRedraw(string how)
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        if (how == "prev")
        {
            x.R.Cue(0, Set("Pickles", "Dances", "NoiraXIV: Maitake"));
            x.R.Play(1);   // b first; Prev goes back to a, whose cue puts the dance back
            x.R.R.Wait(1.5);
            x.E.Calls.Clear();
        }
        else x.Playing();
        int redraws = x.Redraws;
        if (how == "prev") x.Do(new Cmd.Previous());
        else if (how == "next") x.Next();
        else if (how == "row") x.Do(new Cmd.Play(x.R.Id(1)));
        else
        {
            x.Wait(70);   // a ends; the autoplay delay; b swaps in
            x.R.R.Update(8);
        }
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);   // the swap's own resume: not a song restart
        Assert.Equal(new[] { (StepDance, (ushort)1101) }, x.Emote.Restarted);
        Assert.Equal(new[] { StepDance }, x.Danced);
        Assert.Single(x.Ran);
        Assert.Equal(how == "prev" ? "NoiraXIV: Maitake" : "PA: Run It Down", x.R.Sel("Pickles", "Dances"));
    }

    [Fact] // [EDGE-dance-vfx-swap-2]
    public void CueWritesNothing_NoRun_SongOnlySwitchSwaps()
    {
        using var x = new Rig();
        x.R.Cue(1, Set("Pickles", "Dances", "NoiraXIV: Maitake"));   // what Penumbra already has
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Empty(x.Ran);
        Assert.Empty(x.Emote.Restarted);
    }

    [Fact] // [AC-dance-vfx-swap-2]
    public void ApplyNow_DanceVfxOnly_RunsAgain_NoRedraw_SongNotRestarted()
    {
        using var x = new Rig().Playing();
        x.Wait(10);
        x.R.Cue(0, RunItDown);
        int redraws = x.Redraws;
        var before = x.Snap.Elapsed;
        x.ApplyNow();
        Assert.Equal(redraws, x.Redraws);
        Assert.Single(x.Emote.Restarted);
        Assert.Equal(before, x.Snap.Elapsed);   // the song carries on: not restarted
        x.Wait(1);
        Assert.Equal(before + TimeSpan.FromSeconds(1), x.Snap.Elapsed);
        Assert.Equal(redraws, x.Redraws);
    }

    [Theory] // [AC-dance-vfx-swap-3][EDGE-dance-vfx-swap-1]
    [InlineData(false)]
    [InlineData(true)]
    public void VfxOnlyCue_RunsAgain(bool applyNow)
    {
        using var x = new Rig();
        if (!applyNow) x.R.Cue(1, Red);
        x.Playing();
        int redraws = x.Redraws;
        if (applyNow)
        {
            x.R.Cue(0, Red);
            x.ApplyNow();
        }
        else x.Next();
        Assert.Equal(redraws, x.Redraws);
        Assert.Single(x.Emote.Restarted);
        Assert.Equal("Red", x.R.Sel("Pickles", "Flamethrower"));
    }

    [Fact] // [AC-dance-vfx-swap-4][EDGE-dance-vfx-swap-38]
    public void ChosenEmote_PlaysChosen_BecomesPlayed_StopHandsItOver()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote, DanceId);
        x.LocalStopOnly();
        x.R.Cue(1, RunItDown);
        x.R.Cue(2, Red);
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(new[] { StepDance, DanceId }, x.Emote.Played);
        Assert.Empty(x.Emote.Restarted);
        Assert.Equal(redraws, x.Redraws);
        Assert.Contains(x.Ran, l => l.Contains("emote 5 played, sent to the server"));

        x.Next();   // the next run plays the chosen emote again (it is the one running now)
        Assert.Equal(new[] { StepDance, DanceId, DanceId }, x.Emote.Played);

        x.Do(new Cmd.Stop(), 3);
        Assert.Equal(new[] { DanceId }, x.Emote.Stopped);
    }

    [Fact] // [AC-dance-vfx-swap-4][EDGE-dance-vfx-swap-38]
    public void ChosenEmote_AfterRedrawFallback_LoopRestartUsesChosen()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote, DanceId);
        x.R.Cue(1, Red);
        x.R.Cue(2, RunItDown);
        x.Playing();
        x.Next();
        Assert.Equal(DanceId, x.Emote.Played.Last());
        x.E.Covers = null;   // the song can't swap: the switch redraws, then the dance's loop restarts
        x.Next();
        x.Wait(1.5);
        Assert.Contains((DanceId, (ushort)1005), x.Emote.Restarted);
    }

    [Fact] // [AC-dance-vfx-swap-4][EDGE-dance-vfx-swap-32]
    public void Config_CueSwap_Defaults_RoundTrip_BadValues()
    {
        var c = new Configuration();
        Assert.False(c.ExperimentalCueSwap);
        Assert.Equal(DanceRerunMode.RestartLoop, c.CueSwapMode);
        Assert.Equal(0, c.CueSwapEmoteId);
        c.ExperimentalCueSwap = true;
        c.CueSwapMode = DanceRerunMode.ChosenEmote;
        c.CueSwapEmoteId = 5;
        string json = JsonConvert.SerializeObject(c);
        Assert.Contains("\"CueSwapMode\":\"ChosenEmote\"", json);
        var back = JsonConvert.DeserializeObject<Configuration>(json)!;
        Assert.True(back.ExperimentalCueSwap);
        Assert.Equal(DanceRerunMode.ChosenEmote, back.CueSwapMode);
        Assert.Equal(5, back.CueSwapEmoteId);

        static Configuration Read(string body) => JsonConvert.DeserializeObject<Configuration>("{" + body + "}")!;
        foreach (var bad in new[] { "\"yes\"", "1", "null", "{}" }) Assert.False(Read("\"ExperimentalCueSwap\":" + bad).ExperimentalCueSwap);
        Assert.Equal(DanceRerunMode.ChosenEmote, Read("\"CueSwapMode\":\"chosenemote\"").CueSwapMode);
        foreach (var bad in new[] { "\"bogus\"", "7", "\"7\"", "null", "\"RestartLoop, ChosenEmote\"" }) Assert.Equal(DanceRerunMode.RestartLoop, Read("\"CueSwapMode\":" + bad).CueSwapMode);
        foreach (var bad in new[] { "\"x\"", "-1", "70000", "null", "1.5" }) Assert.Equal(0, Read("\"CueSwapEmoteId\":" + bad).CueSwapEmoteId);
    }

    [Fact] // [AC-dance-vfx-swap-4]
    public void Controller_SetCueSwap_Mode_EmoteId_PersistAndPublish()
    {
        using var x = new Rig(on: false);
        x.R.R.Update();
        int saves = x.R.R.Saves;
        x.R.C.Post(new Edit.SetCueSwap(true));
        x.R.C.Post(new Edit.SetCueSwapMode(DanceRerunMode.ChosenEmote));
        x.R.C.Post(new Edit.SetCueSwapEmoteId(70000));   // out of range: none
        x.R.C.Post(new Edit.SetCueSwapEmoteId(DanceId));
        x.R.R.Update();
        x.R.R.Wait(5);
        Assert.True(x.Config.ExperimentalCueSwap);
        Assert.Equal(DanceRerunMode.ChosenEmote, x.Config.CueSwapMode);
        Assert.Equal(DanceId, x.Config.CueSwapEmoteId);
        Assert.True(x.R.Snap.CueSwapEnabled);
        Assert.Equal(DanceRerunMode.ChosenEmote, x.R.Snap.CueSwapMode);
        Assert.Equal(DanceId, x.R.Snap.CueSwapEmote!.ConfiguredId);
        Assert.True(x.R.Snap.CueSwapEmote.Enabled);
        Assert.True(x.R.Snap.CueSwapEmoteLoops);
        Assert.True(x.R.R.Saves > saves);

        int after = x.R.R.Saves;
        x.R.C.Post(new Edit.SetCueSwap(true));   // unchanged: nothing to save
        x.R.C.Post(new Edit.SetCueSwapMode(DanceRerunMode.ChosenEmote));
        x.R.C.Post(new Edit.SetCueSwapMode((DanceRerunMode)7));   // not a mode: ignored
        x.R.C.Post(new Edit.SetCueSwapEmoteId(DanceId));
        x.R.R.Update();
        x.R.R.Wait(5);
        Assert.Equal(after, x.R.R.Saves);
        Assert.Equal(DanceRerunMode.ChosenEmote, x.Config.CueSwapMode);
    }

    // ------------------------------------------------------------------ gates and refusals

    [Theory] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-19][EDGE-dance-vfx-swap-20][EDGE-dance-vfx-swap-21]
    [InlineData("off")]
    [InlineData("songswap")]
    [InlineData("scroller")]
    [InlineData("unavailable")]
    [InlineData("notready")]
    [InlineData("offduringdelay")]
    public void Gates_RedrawAsToday(string gate)
    {
        using var x = new Rig(on: gate != "off");
        x.R.Cue(1, RunItDown);
        x.Playing();
        int redraws = x.Redraws;
        switch (gate)
        {
            case "songswap": x.Config.ExperimentalSongSwap = false; break;
            case "scroller": x.Config.TitleVfxEnabled = true; break;
            case "unavailable": x.E.Status = SongEmitterStatus.Unavailable; break;
            case "notready": x.E.Status = SongEmitterStatus.Off; break;
        }
        if (gate == "offduringdelay")
        {
            x.Config.SwitchDelaySeconds = 3;
            while (x.Snap.State != PlaybackState.Switching) x.Wait(0.25);   // a ended: the autoplay delay runs
            x.Config.ExperimentalCueSwap = false;
            x.Wait(4);
            x.R.R.Update(8);
        }
        else x.Next();
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
        Assert.Empty(x.E.Writes);
    }

    [Theory] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-3][EDGE-dance-vfx-swap-4][EDGE-dance-vfx-swap-6][EDGE-dance-vfx-swap-7]
    [InlineData("dance", true)]
    [InlineData("vfx", true)]
    [InlineData("modon", false)]
    [InlineData("other", false)]
    [InlineData("unknown", false)]
    [InlineData("refused", false)]
    [InlineData("partial", false)]
    [InlineData("nothing", false)]
    public void CueApplier_Refreshable(string what, bool refreshable)
    {
        var pen = new FakePenumbra();
        var fx = new CueMod("Fx", "fx", false, new[]
        {
            Group("Fx", "Model", CueRole.Vfx, GroupType.Single, Empty("Off"), new CueOption("Big", Array.Empty<string>(), true), Empty("Glow")),
        });
        var cat = Catalog(Pickles(), fx);
        pen.Mods["Pickles"] = what == "modon" ? null : On(("Dances", new[] { "NoiraXIV: Maitake" }), ("Flamethrower", new[] { "Off" }));
        pen.Mods["Fx"] = On(("Model", new[] { "Off" }));
        if (what == "refused") pen.FailSetOptions["Pickles"] = 5;
        if (what == "partial") pen.FailSetOptions["Fx"] = 5;   // Pickles accepted, Fx refused: not every write went in
        var q = new QueueModel();
        q.Add(new[] { new SongKey("Muzik", "Love", "a") });
        var change = what switch
        {
            "vfx" or "modon" => Red,
            "other" => Set("Fx", "Model", "Big"),
            "unknown" => Set("Pickles", "Dances", "No Such Dance"),
            "nothing" => Set("Pickles", "Dances", "NoiraXIV: Maitake"),
            _ => RunItDown,
        };
        var changes = what == "partial" ? new[] { RunItDown, Set("Fx", "Model", "Glow") } : new[] { change };   // both dance/VFX only
        q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Replace(new Cue(changes)), cat, 0);
        var r = new CueApplier(pen, () => cat).Apply(q, q.Entries[0].EntryId);
        Assert.Equal(refreshable, r.Refreshable);
        if (what is "modon" or "other" or "dance" or "vfx" or "partial") Assert.True(r.Wrote);   // false for the right reason: a write happened
        if (what == "refused") Assert.NotEmpty(r.Writes);
    }

    [Fact] // [EDGE-dance-vfx-swap-6]
    public void CueApplier_Refreshable_UnknownSelectedOption_False()
    {
        var pen = new FakePenumbra();
        var cat = Catalog(Pickles());
        pen.Mods["Pickles"] = On(("Dances", new[] { "Ghost Option" }), ("Flamethrower", new[] { "Off" }));   // renamed by a mod update
        var q = new QueueModel();
        q.Add(new[] { new SongKey("Muzik", "Love", "a") });
        q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Replace(new Cue(new[] { RunItDown })), cat, 0);
        var r = new CueApplier(pen, () => cat).Apply(q, q.Entries[0].EntryId);
        Assert.True(r.Wrote);
        Assert.False(r.Refreshable);
    }

    [Theory] // [EDGE-dance-vfx-swap-5]
    [InlineData(new[] { "Lasers", "Smoke", "Model" }, true)]
    [InlineData(new[] { "Lasers", "Model", "Glow" }, true)]
    [InlineData(new[] { "Lasers" }, false)]
    public void CueApplier_Refreshable_MultiChecksOnlyChangedOptions(string[] target, bool refreshable)
    {
        var pen = new FakePenumbra();
        var fx = new CueMod("Fx", "fx", false, new[]
        {
            Group("Fx", "VFX Options", CueRole.Vfx, GroupType.Multi, Vfx("Lasers"), Vfx("Smoke"), Vfx("Glow"),
                  new CueOption("Model", Array.Empty<string>(), true)),
        });
        var cat = Catalog(fx);
        pen.Mods["Fx"] = On(("VFX Options", new[] { "Lasers", "Model" }));
        var q = new QueueModel();
        q.Add(new[] { new SongKey("Muzik", "Love", "a") });
        q.EditCue(new[] { q.Entries[0].EntryId }, new CueEdit.Replace(new Cue(new[] { Set("Fx", "VFX Options", target) })), cat, 0);
        var r = new CueApplier(pen, () => cat).Apply(q, q.Entries[0].EntryId);
        Assert.True(r.Wrote);
        Assert.Equal(refreshable, r.Refreshable);
    }

    [Fact] // [EDGE-dance-vfx-swap-4]
    public void ModReader_Atch_IsVfxAndAttach_NotDanceVfxOnly()
    {
        using var mods = new ModFixtures();
        mods.V4("M", "m",
            ModFixtures.Group("Attach", ModFixtures.Off(), ModFixtures.AtchOption("Wings")),
            ModFixtures.Group("Mixed", ModFixtures.Off(), ModFixtures.PlainOption("Other"), ModFixtures.ManipOption("Manip"),
                              ModFixtures.VfxOption("Fx"), ModFixtures.DanceOption("Dance"), ModFixtures.EmptyOption("Empty")));
        var r = ModReader.Read(mods.Root, "M", CancellationToken.None);
        var atch = r.Groups[0].Options[1];
        Assert.Equal(FileKinds.Vfx | FileKinds.Attach, atch.Kinds);
        Assert.False(atch.DanceVfxOnly);
        Assert.Equal(CueRole.Vfx, CueModCatalog.Guess(r.Groups[0]).Role);   // the group still guesses VFX
        var o = r.Groups[1].Options;
        Assert.Equal(new[] { true, false, false, true, true, true }, o.Select(x => x.DanceVfxOnly));
    }

    [Theory] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-8][EDGE-dance-vfx-swap-9]
    [InlineData("notdoing")]
    [InlineData("onplayoff")]
    [InlineData("pending")]
    public void NotInOurEmote_WholeSwitchRedrawsAtTurn(string why)
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        if (why == "onplayoff") x.Config.PlayEmoteEnabled = false;
        x.R.Play(0);
        if (why != "pending") x.Wait(1.5);   // pending: the On Play emote is still waiting for its settle
        if (why == "notdoing") x.Emote.StillDoing = false;
        x.E.Calls.Clear();
        int redraws = x.Redraws;
        int restarts = x.Emote.Restarted.Count;
        x.Next();
        Assert.Empty(x.E.Writes);   // no swap first
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Equal(restarts, x.Emote.Restarted.Count);
        Assert.Empty(x.Ran);
        Assert.Single(x.Lines("need a redraw"));
    }

    [Theory] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-12][EDGE-dance-vfx-swap-36][EDGE-dance-vfx-swap-37]
    [InlineData("noloop", "the emote has no loop animation")]
    [InlineData("none", "no emote chosen")]
    [InlineData("unknown", "the chosen emote isn't in the emote list")]
    [InlineData("expression", "the chosen emote isn't in the emote list")]
    [InlineData("locked", "the chosen emote isn't unlocked")]
    [InlineData("cantplay", "the chosen emote can't play now")]
    public void PredictableRefusals_WholeSwitchRedrawsAtTurn(string what, string reason)
    {
        bool chosen = what != "noloop";
        ushort id = what switch { "none" => 0, "unknown" => 999, "expression" => Smile, _ => DanceId };
        using var x = new Rig(chosen ? DanceRerunMode.ChosenEmote : DanceRerunMode.RestartLoop, id, emotes: CatalogWith(loopTimeline: what != "noloop"));
        x.R.Cue(1, RunItDown);
        x.Playing();
        if (what == "locked") x.Emote.Unlocked = false;
        if (what == "cantplay") x.Emote.CanRun = false;
        int redraws = x.Redraws;
        x.Next();
        Assert.Empty(x.E.Writes);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Equal(new[] { StepDance }, x.Danced);
        Assert.Empty(x.Emote.Restarted);
        Assert.Contains(x.Lines("need a redraw"), l => l.Contains(reason));
    }

    [Fact] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-10]
    public void RunTimeRefusal_ApplyNow_RedrawsSameTick()
    {
        using var x = new Rig().Playing();
        x.R.Cue(0, RunItDown);
        x.Emote.RestartResult = false;
        int redraws = x.Redraws;
        x.R.C.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        x.R.R.Update();   // edits drain first, then the engine's tick: the refused run and its redraw, one Update
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Contains(x.Lines("need a redraw"), l => l.Contains("the game didn't run the emote"));
        Assert.Empty(x.Ran);
    }

    [Theory] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-10]
    [InlineData(false)]
    [InlineData(true)]
    public void RunTimeRefusal_Switch_SwapsThenCueRedrawNextFrame(bool chosen)
    {
        using var x = new Rig(chosen ? DanceRerunMode.ChosenEmote : DanceRerunMode.RestartLoop);
        x.R.Cue(1, RunItDown);
        x.Playing();
        if (chosen) x.Emote.PlayResult = false;
        else x.Emote.RestartResult = false;
        int redraws = x.Redraws;
        x.Wait(2);
        x.Next();
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Equal(redraws + 1, x.Redraws);   // the cue redraw after the swap
        Assert.Equal(TimeSpan.Zero, x.Snap.Elapsed);   // timed from that redraw
        Assert.Empty(x.Ran);
    }

    [Theory] // [EDGE-dance-vfx-swap-11]
    [InlineData("IsDoing")]
    [InlineData("RestartLoop")]
    public void EmoteThrows_GuardOff_Redraws(string method)
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.R.Cue(2, Red);
        x.Playing();
        x.Emote.ThrowOn = method;
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
        x.Emote.ThrowOn = null;
        int calls = x.Emote.Calls;
        x.Next();   // emotes are off for the session: a redraw, no emote calls
        Assert.Equal(redraws + 2, x.Redraws);
        Assert.Equal(calls, x.Emote.Calls);
    }

    [Fact] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-13][EDGE-dance-vfx-swap-29]
    public void SongCantSwap_WholeSwitchRedraws_NoRun()
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.E.Covers = null;
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
        Assert.Contains(x.Lines("need a redraw"), l => l.Contains("the song couldn't swap"));
    }

    [Fact] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-13]
    public void PlayFromStop_WithDanceCue_Redraws_NoRun()
    {
        using var x = new Rig();
        x.R.Cue(0, RunItDown);
        x.R.Play(0);
        Assert.Equal(1, x.Redraws);
        Assert.Empty(x.Ran);
    }

    [Fact] // [EDGE-dance-vfx-swap-29]
    public void SongModAlsoCueMod_DanceAnimations_SwapsAndRuns()
    {
        using var x = new Rig(mixed: true);
        x.R.Cue(1, Set("Mixed", "Dance Animations", "Spin"));
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Single(x.Ran);
    }

    [Fact] // [EDGE-dance-vfx-swap-14]
    public void SwapFails_SwitchRedrawCoversCue_NoRun()
    {
        using var x = new Rig(emitter: new FakeSongEmitter { StartOnResume = false });
        x.R.Cue(1, RunItDown);
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        x.Wait(2.5);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
        Assert.Empty(x.Emote.Restarted);   // no run; only the loop restart after the redraw, once it settles
        x.Wait(1.5);
        Assert.Single(x.Emote.Restarted);
    }

    [Fact] // [EDGE-dance-vfx-swap-15][EDGE-dance-vfx-swap-18]
    public void CommandWhileRunDue_NewSwitchRedraws()
    {
        using var x = new Rig(emitter: new FakeSongEmitter { StartOnResume = false });
        x.R.Cue(1, RunItDown);
        x.Playing();
        int redraws = x.Redraws;
        x.Next(2);   // b's swap holds; its run is still due
        Assert.Contains("Hold", x.E.Writes);
        x.Next();
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Contains(x.Lines("song swap not tried"), l => l.Contains("a dance or VFX change wasn't shown yet"));
        Assert.Empty(x.Ran);
    }

    [Fact] // [EDGE-dance-vfx-swap-18]
    public void ApplyNowThenNext_SameFrame_OneRedraw()
    {
        using var x = new Rig().Playing();
        x.R.Cue(0, RunItDown);
        int redraws = x.Redraws;
        x.R.C.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        x.R.C.Post(new Cmd.Next());
        x.R.R.Update(8);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
    }

    [Fact] // [EDGE-dance-vfx-swap-16][AC-dance-vfx-swap-7]
    public void StopDuringRunDue_SilenceRedraw_HandOver()
    {
        using var x = new Rig(emitter: new FakeSongEmitter { StartOnResume = false });
        x.LocalStopOnly();
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next(2);
        x.Do(new Cmd.Stop(), 3);
        Assert.Empty(x.Ran);
        Assert.Empty(x.Emote.Restarted);
        Assert.Equal(new[] { StepDance }, x.Emote.Stopped);
    }

    [Fact] // [EDGE-dance-vfx-swap-16]
    public void StopWithApplyNowRunDue_NoRun()
    {
        using var x = new Rig();
        x.LocalStopOnly();
        x.Playing();
        x.R.Cue(0, RunItDown);
        x.R.C.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        x.R.C.Post(new Cmd.Stop());
        x.R.R.Update(3);
        Assert.Empty(x.Ran);
        Assert.Equal(new[] { StepDance }, x.Emote.Stopped);
    }

    [Theory] // [AC-dance-vfx-swap-7]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterQuietRun_StopAndQueueEnd_HandOver(bool queueEnd)
    {
        using var x = new Rig();
        x.LocalStopOnly();
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        if (queueEnd)
        {
            x.Next();   // c, then the queue ends
            x.Wait(65);
        }
        else x.Do(new Cmd.Stop(), 3);
        Assert.Equal(new[] { StepDance }, x.Emote.Stopped);
    }

    [Fact] // [EDGE-dance-vfx-swap-17]
    public void ApplyNowDuringSeekSwap_RedrawsAsToday()
    {
        using var x = new Rig(seeks: new FakeSeekFiles(), emitter: new FakeSongEmitter { StartOnResume = false });
        x.Playing();
        x.R.Cue(0, RunItDown);
        int redraws = x.Redraws;
        x.Do(new Cmd.Seek(x.R.Id(0), TimeSpan.FromSeconds(30)), 2);
        Assert.Equal(new[] { "Hold" }, x.E.Writes);
        x.ApplyNow();
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Contains("Forget", x.E.Calls);
        Assert.Empty(x.Ran);
    }

    // ------------------------------------------------------------------ the song restart watch

    [Fact] // [AC-dance-vfx-swap-6][EDGE-dance-vfx-swap-22]
    public void RunRestartsSong_RetimedFromNewEmitter()
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        x.Wait(1);
        Assert.Equal(TimeSpan.FromSeconds(1), x.Snap.Elapsed);
        x.E.Record();   // the run re-created the dance's effect: the song started again
        x.R.R.Update();
        Assert.Equal(TimeSpan.Zero, x.Snap.Elapsed);
        Assert.Single(x.Lines("restarted with the dance"));
    }

    [Fact] // [AC-dance-vfx-swap-6][EDGE-dance-vfx-swap-22]
    public void RunRestartsSong_WithJumpMapped_TimedFromCutStart()
    {
        using var x = new Rig(seeks: new FakeSeekFiles());
        x.Playing();
        x.Do(new Cmd.Seek(x.R.Id(0), TimeSpan.FromSeconds(30)));
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        x.R.Cue(0, RunItDown);
        x.ApplyNow();
        Assert.Single(x.Ran);
        x.Wait(1);
        x.E.Record();
        x.R.R.Update();
        Assert.Equal(TimeSpan.FromSeconds(29.9), x.Snap.Elapsed);
    }

    [Theory] // [AC-dance-vfx-swap-6][EDGE-dance-vfx-swap-23]
    [InlineData(DanceRerunMode.RestartLoop, 0, false)]
    [InlineData(DanceRerunMode.RestartLoop, 4, false)]
    [InlineData(DanceRerunMode.ChosenEmote, 4, true)]
    [InlineData(DanceRerunMode.ChosenEmote, 6, false)]
    public void RestartWindow_PerMode(DanceRerunMode mode, double at, bool retimed)
    {
        using var x = new Rig(mode);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        if (at > 0)
        {
            x.Wait(at);
            x.E.Record();
        }
        else x.Wait(4);   // no new emitter at all
        x.R.R.Update();
        var expect = retimed ? TimeSpan.Zero : TimeSpan.FromSeconds(at > 0 ? at : 4);
        Assert.Equal(expect, x.Snap.Elapsed);
    }

    [Fact] // [EDGE-dance-vfx-swap-40]
    public void NewEmitterOtherPath_NotCounted()
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        x.Wait(1);
        x.E.Record("sound/bpmother.scd");
        x.R.R.Update();
        Assert.Equal(TimeSpan.FromSeconds(1), x.Snap.Elapsed);
        Assert.Empty(x.Lines("restarted with the dance"));
    }

    [Theory] // [EDGE-dance-vfx-swap-24]
    [InlineData("next")]
    [InlineData("stop")]
    [InlineData("seek")]
    [InlineData("interrupt")]
    public void WatchDroppedOnCommandSeekStopInterrupt(string what)
    {
        using var x = new Rig(seeks: new FakeSeekFiles());
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        switch (what)
        {
            case "next": x.Next(); break;
            case "stop": x.Do(new Cmd.Stop(), 3); break;
            case "seek": x.Do(new Cmd.Seek(x.R.Id(1), TimeSpan.FromSeconds(20))); break;
            case "interrupt": x.R.R.Game.PlayerPresent = false; x.R.R.Update(); x.R.R.Game.PlayerPresent = true; break;
        }
        x.E.Record();
        x.R.R.Update(2);
        Assert.Empty(x.Lines("restarted with the dance"));
    }

    [Fact] // [EDGE-dance-vfx-swap-25]
    public void FallbackRedrawRefused_StaysOwed()
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Emote.RestartResult = false;
        x.R.Pen.RedrawOk = false;
        x.Next();   // swapped, then the cue redraw is refused
        x.R.Pen.RedrawOk = true;
        x.E.Calls.Clear();
        int redraws = x.Redraws;
        x.Next();   // c has no cue: still redraws, the dance change is owed
        Assert.Empty(x.E.Writes);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.NotEmpty(x.Lines("song swap not tried"));
    }

    [Fact] // [EDGE-dance-vfx-swap-42]
    public void FallbackRedrawAccepted_NextSongOnlySwitchSwaps()
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Emote.StillDoing = false;   // a predictable refusal at the turn
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(redraws + 1, x.Redraws);
        x.Emote.StillDoing = true;
        x.E.Calls.Clear();
        x.Next();   // c: song only
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Equal(redraws + 1, x.Redraws);
    }

    [Fact] // [EDGE-dance-vfx-swap-41]
    public void TwoApplyNowsOneFrame_RefreshableThenNot_OneRedrawWithDanceChange()
    {
        using var x = new Rig(lights: true).Playing();
        int redraws = x.Redraws;
        var c = x.R.C;
        c.Post(new Edit.EditCue(new[] { x.R.Id(0) }, new CueEdit.Replace(new Cue(new[] { RunItDown }))));
        c.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        c.Post(new Edit.EditCue(new[] { x.R.Id(0) }, new CueEdit.Replace(new Cue(new[] { RunItDown, Set("Lights", "Model", "Big") }))));
        c.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        x.R.R.Update(3);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
        Assert.Empty(x.Emote.Restarted);   // the loop restart after the redraw waits for its settle
        x.Wait(1.5);
        Assert.Single(x.Emote.Restarted);   // the dance changed: its loop restarts after the redraw
    }

    [Fact] // [AC-dance-vfx-swap-5][EDGE-dance-vfx-swap-6]
    public void OtherFilesCue_Redraws()
    {
        using var x = new Rig(lights: true);
        x.R.Cue(1, Set("Lights", "Model", "Big"));
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
        Assert.Empty(x.E.Writes);
    }

    [Fact] // [EDGE-dance-vfx-swap-26]
    public void ChosenRun_StopWhileNotDoing_SkippedAsToday()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        x.Emote.StillDoing = false;
        x.Do(new Cmd.Stop(), 3);
        x.Wait(2);
        Assert.Contains(x.Log.Lines, l => l.Level == "Info" && l.Text.Contains(StopEmote.NotDancingAtStop));
    }

    [Fact] // [EDGE-dance-vfx-swap-27]
    public void ApplyNow_NoCharacter_InterruptsNoRun()
    {
        using var x = new Rig().Playing();
        x.R.Cue(0, RunItDown);
        int redraws = x.Redraws;
        int calls = x.Emote.Calls;
        x.R.R.Game.PlayerPresent = false;
        x.ApplyNow(frames: 3);
        Assert.Equal(PlaybackState.Interrupted, x.Snap.State);
        Assert.Empty(x.Ran);
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(calls, x.Emote.Calls);

        x.R.R.Game.PlayerPresent = true;
        x.Do(new Cmd.Play(x.R.Id(0)), 3);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
    }

    [Fact] // [EDGE-dance-vfx-swap-28]
    public void WindowClosed_AutoplayNoRun_CommandMayRun()
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.R.Cue(2, Red);
        x.Playing();
        x.R.R.WindowOpen = false;
        x.Next();   // a command: allowed with the window closed
        Assert.Single(x.Ran);
        x.Wait(70);   // b ends with the window closed: nothing switches
        Assert.Single(x.Ran);
        Assert.Single(x.Emote.Restarted);
    }

    [Fact] // [EDGE-dance-vfx-swap-30]
    public void CueRerunEmoteOff_RunUnaffected()
    {
        using var x = new Rig();
        x.Config.CueRerunEmote = false;
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        Assert.Single(x.Emote.Restarted);
    }

    [Fact] // [EDGE-dance-vfx-swap-31]
    public void Unload_RunDue_NoGameCall()
    {
        using var x = new Rig(seeks: new FakeSeekFiles(), emitter: new FakeSongEmitter { StartOnResume = false }).Playing();
        x.R.Cue(0, RunItDown);
        x.R.C.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        x.R.C.Post(new Cmd.Seek(x.R.Id(0), TimeSpan.FromSeconds(30)));   // the run waits for the jump's swap
        x.R.R.Update(4);
        Assert.Empty(x.Ran);
        Assert.Contains("Hold", x.E.Writes);
        int calls = x.Emote.Calls;
        x.R.C.Dispose();
        Assert.Equal(calls, x.Emote.Calls);
    }

    [Fact] // [EDGE-dance-vfx-swap-33]
    public void DanceFilesTheRunDoesNotLoad_RunThenStopRedraws()
    {
        using var x = new Rig(mixed: true);
        x.R.Cue(1, Set("Mixed", "Dance Animations", "Spin"));   // another .pap than the running emote's
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        Assert.Single(x.Ran);
        Assert.Equal(redraws, x.Redraws);
        x.Do(new Cmd.Stop(), 3);
        x.Wait(1);
        Assert.Equal(redraws + 1, x.Redraws);   // only Stop's silence redraw shows it
    }

    [Theory] // [AC-dance-vfx-swap-7][EDGE-dance-vfx-swap-34]
    [InlineData(false)]
    [InlineData(true)]
    public void Expression_ChosenRunReruns_QuietRunDoesNot(bool chosen)
    {
        using var x = new Rig(chosen ? DanceRerunMode.ChosenEmote : DanceRerunMode.RestartLoop, emotes: CatalogWith());
        x.R.Play(0);
        x.Wait(4);
        int smiles = x.Emote.Played.Count(id => id == Smile);
        Assert.Equal(1, smiles);
        int sets = x.R.R.Honorific.Calls.Count;
        x.R.Cue(0, RunItDown);
        x.ApplyNow();   // a song start re-runs the expression anyway; Apply now shows the run's own effect
        x.Wait(4);
        Assert.Single(x.Ran);
        Assert.Equal(chosen ? 2 : 1, x.Emote.Played.Count(id => id == Smile));
        Assert.Equal(sets, x.R.R.Honorific.Calls.Count);
    }

    [Fact] // [EDGE-dance-vfx-swap-39]
    public void ChosenEqualsOnPlay_Allowed()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote, StepDance);
        x.R.Cue(1, RunItDown);
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(new[] { StepDance, StepDance }, x.Emote.Played);
        Assert.Equal(redraws, x.Redraws);
    }

    [Fact] // [AC-dance-vfx-swap-8]
    public void ChangeLog_RanAgainFallbackRestartLines()
    {
        using var x = new Rig();
        x.R.Cue(1, RunItDown);
        x.R.Cue(2, Red);
        x.Playing();
        x.Next();
        Assert.Contains(x.Ran, l => l.Contains("(its loop restarted, this client only)") && l.Contains("\"b"));
        x.E.Record();
        x.R.R.Update();
        Assert.Single(x.Lines("restarted with the dance"));
        x.Emote.StillDoing = false;
        x.Next();
        Assert.Contains(x.Lines("need a redraw"), l => l.Contains("not in the emote Cue-cumber started"));
        x.Config.CueSwapMode = DanceRerunMode.ChosenEmote;
        x.Emote.StillDoing = true;
        x.R.Cue(0, RunItDown);
        x.Do(new Cmd.Play(x.R.Id(0)));
        foreach (var line in x.Lines("[Pickles] Penumbra").Where(l => l.Contains("dance") || l.Contains("dances")))
        {
            Assert.DoesNotContain(FakePenumbra.Collection.ToString(), line);
            Assert.DoesNotContain(x.R.R.Mods.Root, line);
        }
    }

    [Fact] // [AC-dance-vfx-swap-8]
    public void ChangeLog_ChosenLine()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Contains(x.Ran, l => l.Contains("(emote 5 played, sent to the server)") && l.Contains("Trigger: "));
    }

    // ------------------------------------------------------------------ the post-run check (chosen emotes)

    [Fact] // [AC-dance-vfx-swap-6][EDGE-dance-vfx-swap-44]
    public void PostRunCheck_ChosenEmoteNotRunning_Warns()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.R.Cue(3 - 1, Red);
        x.Playing();
        x.Next();
        x.Emote.StillDoing = false;
        x.Wait(5.25);
        Assert.Contains(x.Warnings, w => w.Contains("pick a looping dance emote your DJ mod replaces"));
        int redraws = x.Redraws;
        x.Next();   // c has a VFX cue: refused at its turn (not doing), redraws
        Assert.Equal(redraws + 1, x.Redraws);
    }

    [Fact] // [AC-dance-vfx-swap-6][EDGE-dance-vfx-swap-44]
    public void PostRunCheck_ChosenEmoteNotRunning_NoOwe_SongOnlySwitchSwaps()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        x.Emote.StillDoing = false;
        x.Wait(5.25);
        Assert.Single(x.Warnings);
        x.E.Calls.Clear();
        int redraws = x.Redraws;
        x.Next();   // c: song only
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
    }

    [Fact] // [AC-dance-vfx-swap-6][EDGE-dance-vfx-swap-45]
    public void PostRunCheck_SongLost_WarnsAndOwes()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        x.E.Covers = null;
        x.Wait(5.25);
        Assert.Contains(x.Warnings, w => w.Contains("with its song effect"));
        x.E.Covers = SwapSongs.GamePath;
        x.E.Calls.Clear();
        int redraws = x.Redraws;
        x.Next();
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.E.Writes);
        Assert.Contains(x.Lines("song swap not tried"), l => l.Contains("the song stopped after a chosen emote"));
    }

    [Fact] // [AC-dance-vfx-swap-6][EDGE-dance-vfx-swap-51]
    public void ApplyNow_WhileOwed_Redraws()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        x.E.Covers = null;
        x.Wait(5.25);
        Assert.Contains(x.Warnings, w => w.EndsWith("The next switch, or Apply now with a changed cue, redraws you.", StringComparison.Ordinal));
        x.E.Covers = SwapSongs.GamePath;
        x.R.Cue(1, Red);
        int redraws = x.Redraws;
        int played = x.Emote.Played.Count;
        int restarts = x.Emote.RestartCalls;
        x.ApplyNow(1);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Equal(played, x.Emote.Played.Count);
        Assert.Equal(restarts, x.Emote.RestartCalls);
        x.E.Calls.Clear();
        x.Next();   // the redraw paid the owed one: c swaps
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
    }

    [Theory] // [EDGE-dance-vfx-swap-52]
    [InlineData(57, false)]
    [InlineData(10, true)]
    public void PostRunCheck_SkippedNearSongEnd(double at, bool warns)
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote).Playing();
        x.Wait(at - 1.5);
        x.R.Cue(0, RunItDown);
        x.ApplyNow();
        Assert.Single(x.Ran);
        x.E.Covers = null;
        x.Wait(warns ? 5.25 : 2.75);
        Assert.Equal(warns, x.Warnings.Any(w => w.Contains("with its song effect")));
    }

    [Theory] // [EDGE-dance-vfx-swap-46]
    [InlineData("passes")]
    [InlineData("next")]
    [InlineData("stop")]
    [InlineData("quiet")]
    public void PostRunCheck_Passes_OrDropped(string what)
    {
        using var x = new Rig(what == "quiet" ? DanceRerunMode.RestartLoop : DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        if (what == "next") x.Next();
        if (what == "stop") x.Do(new Cmd.Stop(), 3);
        if (what is "next" or "stop" or "quiet") x.E.Covers = null;
        x.Wait(6);
        Assert.Empty(x.Warnings);
    }

    // ------------------------------------------------------------------ the silent song check (song-swap.md)

    private static List<string> SoundCheck(Rig x) => x.Lines("[Pickles] Song sound check:");

    [Fact] // [AC-silent-song-warning-7]
    public void ApplyNowRedraw_NoSoundCheckLine()
    {
        using var x = new Rig(lights: true);
        x.R.Pen.OnRedraw = () => x.E.Record();   // a's Play redraw re-creates the dance's sound: its check passes
        x.Playing();
        x.Wait(10);
        x.R.Pen.OnRedraw = null;
        x.R.Cue(0, Set("Lights", "Model", "Big"));
        int redraws = x.Redraws;
        x.ApplyNow();   // not dance/VFX only: a redraw
        Assert.Equal(redraws + 1, x.Redraws);
        x.E.Covers = null;
        x.Wait(10);
        Assert.Empty(SoundCheck(x));
    }

    [Theory] // [EDGE-silent-song-warning-5]
    [InlineData("redraw")]
    [InlineData("run-restarts")]
    [InlineData("run-silent")]
    public void ApplyNowInsideWindow(string how)
    {
        using var x = new Rig(lights: true);
        x.R.Pen.OnRedraw = () => x.E.Record();
        x.R.Cue(1, Set("Lights", "Model", "Big"));
        x.Playing();
        x.Wait(10);
        x.R.Pen.OnRedraw = null;
        int redraws = x.Redraws;
        x.Next(1);   // b's cue isn't dance/VFX only: the switch redraws
        x.R.R.Update(1);
        Assert.Equal(redraws + 1, x.Redraws);
        x.Wait(1);
        redraws = x.Redraws;
        if (how == "redraw")
        {
            x.R.Cue(1, Set("Lights", "Model", "Off"));
            x.ApplyNow(1);
            Assert.Equal(redraws + 1, x.Redraws);
            x.E.Covers = null;
        }
        else
        {
            x.R.Cue(1, Set("Lights", "Model", "Big"), RunItDown);
            x.ApplyNow(1);   // dance/VFX only: a run, no redraw; the check carries on
            Assert.Equal(redraws, x.Redraws);
            Assert.Single(x.Ran);
            if (how == "run-restarts") x.E.Record();   // the run re-created the song's effect, playing
            else x.E.Covers = null;
        }
        x.Wait(10);
        if (how == "run-silent") Assert.Contains("never started", Assert.Single(SoundCheck(x)));
        else Assert.Empty(SoundCheck(x));
    }

    [Fact] // [EDGE-dance-vfx-swap-46]
    public void PostRunCheck_DroppedByAcceptedRedraw()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote, lights: true);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        x.Wait(2);
        x.R.Cue(1, RunItDown, Set("Lights", "Model", "Big"));
        int redraws = x.Redraws;
        x.ApplyNow(1);   // not dance/VFX only: a redraw, which drops the watch and the check
        Assert.Equal(redraws + 1, x.Redraws);
        x.E.Covers = null;
        x.E.Record();
        x.Wait(4);
        Assert.Empty(x.Warnings);
        Assert.Empty(x.Lines("restarted with the dance"));
        x.E.Covers = SwapSongs.GamePath;
        x.E.Calls.Clear();
        x.Next();   // nothing owed: c swaps
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
    }

    [Theory] // [EDGE-dance-vfx-swap-46]
    [InlineData("unavailable")]
    [InlineData("songswapoff")]
    public void PostRunCheck_SkippedWhenSongCantBeSeen(string what)
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote);
        x.R.Cue(1, RunItDown);
        x.Playing();
        x.Next();
        Assert.Single(x.Ran);
        if (what == "unavailable") x.E.Status = SongEmitterStatus.Unavailable;
        else x.Config.ExperimentalSongSwap = false;
        x.E.Covers = null;
        x.Wait(6);
        Assert.Empty(x.Warnings);
    }

    [Fact] // [EDGE-dance-vfx-swap-49]
    public void ApplyNowAndRedrawingSeek_SameFrame_NoRunAfter()
    {
        using var x = new Rig(seeks: new FakeSeekFiles()).Playing();
        x.E.Covers = null;   // the seek can't swap
        x.R.Cue(0, RunItDown);
        int redraws = x.Redraws;
        x.R.C.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        x.R.C.Post(new Cmd.Seek(x.R.Id(0), TimeSpan.FromSeconds(30)));
        x.R.R.Update(4);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Empty(x.Ran);
        Assert.Empty(x.Emote.Restarted);
        x.Wait(1.5);
        Assert.Single(x.Emote.Restarted);   // the dance changed: the loop restart after that redraw, not a run
        Assert.Empty(x.Ran);
    }

    [Fact] // [EDGE-dance-vfx-swap-49]
    public void ApplyNowAndSwappingSeek_RunAfterSwapStarts()
    {
        using var x = new Rig(seeks: new FakeSeekFiles()).Playing();
        x.R.Cue(0, RunItDown);
        int redraws = x.Redraws;
        x.R.C.Post(new Edit.ApplyCueNow(x.R.Id(0)));
        x.R.C.Post(new Cmd.Seek(x.R.Id(0), TimeSpan.FromSeconds(30)));
        x.R.R.Update(10);
        Assert.Equal(redraws, x.Redraws);
        Assert.Equal(new[] { "Hold", "Resume" }, x.E.Writes);
        Assert.Single(x.Ran);
    }

    // ------------------------------------------------------------------ the emitter count

    [Fact] // [AC-dance-vfx-swap-1][EDGE-dance-vfx-swap-35][EDGE-dance-vfx-swap-40]
    public void Registry_Recorded_PerPath_NewEmittersOnly()
    {
        var memory = new FakeEmitterMemory();
        var reg = new SongEmitterRegistry(memory);
        string a = SwapSongs.GamePath, b = "sound/bpmother.scd";
        memory.Clips[10] = 0x1010;
        reg.OnCue(10, a, 1);
        Assert.Equal(1, reg.Recorded(new[] { a }));
        Assert.Equal(0, reg.Recorded(new[] { b }));
        Assert.Equal(1, reg.Recorded(new[] { a, a.ToUpperInvariant() }));
        reg.OnCue(10, a, 1);   // known: not counted
        Assert.True(reg.Hold());
        reg.OnCue(10, a, 1);
        Assert.True(reg.Resume());
        reg.OnCue(10, a, 1);   // the swap's own resume
        Assert.Equal(1, reg.Recorded(new[] { a }));
        reg.Clear();
        reg.Prune(0);
        Assert.Equal(1, reg.Recorded(new[] { a }));
        memory.Clips[11] = 0x1011;
        reg.OnCue(11, a, 1);
        Assert.Equal(2, reg.Recorded(new[] { a }));
    }

    // ------------------------------------------------------------------ PlayEmote's runs

    private sealed class Runner
    {
        public readonly FakeEmotePlayer Player = new();
        public readonly FakeClock Clock = new();
        public readonly FakeGameState Game = new();
        public readonly FakeLog Log = new();
        public readonly Configuration Config = new();
        public readonly PlayEmote Emote;

        public Runner(EmoteCatalog? catalog = null, bool played = true)
        {
            Emote = new PlayEmote(Player, catalog ?? FakeEmotePlayer.Catalog, Clock, Game, Log);
            if (!played) return;
            Emote.OnPlayStarted(Config);
            for (int i = 0; i < 20; i++)
            {
                Clock.Advance(0.1);
                Emote.Tick(true);
            }
            Assert.Equal(new[] { StepDance }, Player.Played);
        }
    }

    [Theory] // [AC-dance-vfx-swap-1][AC-dance-vfx-swap-4]
    [InlineData("notplayed", DanceRerunMode.RestartLoop, 0, "not in the emote Cue-cumber started")]
    [InlineData("nochar", DanceRerunMode.RestartLoop, 0, "no character")]
    [InlineData("notdoing", DanceRerunMode.RestartLoop, 0, "not in the emote Cue-cumber started")]
    [InlineData("noloop", DanceRerunMode.RestartLoop, 0, "the emote has no loop animation")]
    [InlineData("ok", DanceRerunMode.RestartLoop, 0, null)]
    [InlineData("ok", DanceRerunMode.ChosenEmote, 0, "no emote chosen")]
    [InlineData("ok", DanceRerunMode.ChosenEmote, 999, "the chosen emote isn't in the emote list")]
    [InlineData("ok", DanceRerunMode.ChosenEmote, Smile, "the chosen emote isn't in the emote list")]
    [InlineData("ok", DanceRerunMode.ChosenEmote, Wave, "the chosen emote doesn't loop")]
    [InlineData("locked", DanceRerunMode.ChosenEmote, DanceId, "the chosen emote isn't unlocked")]
    [InlineData("cantplay", DanceRerunMode.ChosenEmote, DanceId, "the chosen emote can't play now")]
    [InlineData("ok", DanceRerunMode.ChosenEmote, DanceId, null)]
    [InlineData("throw", DanceRerunMode.RestartLoop, 0, "emotes are off")]
    [InlineData("throwunlock", DanceRerunMode.ChosenEmote, DanceId, "emotes are off")]
    [InlineData("throwcanplay", DanceRerunMode.ChosenEmote, DanceId, "emotes are off")]
    public void PlayEmote_CannotRunAgain_Reasons(string state, DanceRerunMode mode, int id, string? reason)
    {
        var x = new Runner(CatalogWith(loopTimeline: state != "noloop"), played: state != "notplayed");
        if (state == "nochar") x.Game.PlayerPresent = false;
        if (state == "notdoing") x.Player.StillDoing = false;
        if (state == "locked") x.Player.Unlocked = false;
        if (state == "cantplay") x.Player.CanRun = false;
        if (state == "throw") x.Player.ThrowOn = "IsDoing";
        if (state == "throwunlock") x.Player.ThrowOn = "IsUnlocked";
        if (state == "throwcanplay") x.Player.ThrowOn = "CanPlay";
        Assert.Equal(reason, x.Emote.CannotRunAgain(new DanceRerun(mode, (ushort)id)));
        if (state.StartsWith("throw", StringComparison.Ordinal)) Assert.Equal("emotes are off", x.Emote.CannotRunAgain(new DanceRerun(mode, 0)));   // off for the session
    }

    [Fact] // [AC-dance-vfx-swap-1][AC-dance-vfx-swap-4]
    public void PlayEmote_CannotRunAgain_LoopInfoUnknown_NoLoopRefusal()
    {
        var x = new Runner(CatalogWith(modes: false));
        Assert.Null(x.Emote.CannotRunAgain(new DanceRerun(DanceRerunMode.ChosenEmote, Wave)));
    }

    [Fact] // [AC-dance-vfx-swap-1][AC-dance-vfx-swap-4]
    public void PlayEmote_RunAgain_Modes()
    {
        var x = new Runner();
        int plays = x.Player.PlayCalls;
        Assert.True(x.Emote.RunAgain(new DanceRerun(DanceRerunMode.RestartLoop, 0)));
        Assert.Equal(1, x.Player.RestartCalls);
        Assert.Equal(plays, x.Player.PlayCalls);

        x.Player.PlayResult = false;   // a refused chosen emote keeps the one running
        Assert.False(x.Emote.RunAgain(new DanceRerun(DanceRerunMode.ChosenEmote, DanceId)));
        x.Player.PlayResult = true;
        Assert.True(x.Emote.RunAgain(new DanceRerun(DanceRerunMode.ChosenEmote, DanceId)));
        Assert.Contains(DanceId, x.Player.CanPlayIds);
        Assert.Equal(DanceId, x.Player.Played.Last());
        Assert.True(x.Emote.StillRunning());
        Assert.Equal(DanceId, x.Emote.OnStop());
    }

    [Fact] // [EDGE-dance-vfx-swap-11]
    public void PlayEmote_ChosenPlayThrows_GuardOff_NoThrowOut()
    {
        var x = new Runner();
        x.Player.ThrowOn = "Play";
        Assert.False(x.Emote.RunAgain(new DanceRerun(DanceRerunMode.ChosenEmote, DanceId)));
        x.Player.ThrowOn = null;
        Assert.Equal("emotes are off", x.Emote.CannotRunAgain(new DanceRerun(DanceRerunMode.RestartLoop, 0)));
        Assert.False(x.Emote.StillRunning());
    }

    [Fact] // [AC-dance-vfx-swap-4]
    public void PlayEmote_FailedChosenPlay_KeepsPlayed()
    {
        var x = new Runner();
        x.Player.PlayResult = false;
        Assert.False(x.Emote.RunAgain(new DanceRerun(DanceRerunMode.ChosenEmote, DanceId)));
        Assert.Equal(StepDance, x.Emote.OnStop());
        Assert.False(x.Emote.StillRunning());   // handed over: nothing running for Cue-cumber
    }

    // ------------------------------------------------------------------ settings

    [Fact] // [AC-dance-vfx-swap-9]
    public void SettingsVm_CueSwap_Posts()
    {
        var posted = new List<EditCommand>();
        var vm = new SettingsViewModel(posted.Add);
        var s = new ControllerSnapshot(null!, Array.Empty<QueueRow>(), null!, PenumbraStatus.Available, CollectionState.Unknown, null, false,
                                       Array.Empty<SongModChoice>(), Array.Empty<string>(), 0, TimeSpan.Zero, 0, 0, true, true);
        vm.ToggleCueSwap(s);
        vm.PickCueSwapMode(DanceRerunMode.ChosenEmote);
        vm.CueSwapEmoteFilter = "da";
        vm.PickCueSwapEmote(DanceId);
        Assert.Equal(new EditCommand[] { new Edit.SetCueSwap(true), new Edit.SetCueSwapMode(DanceRerunMode.ChosenEmote), new Edit.SetCueSwapEmoteId(DanceId) }, posted);
        Assert.Equal("", vm.CueSwapEmoteFilter);
    }

    [Fact] // [AC-dance-vfx-swap-9][EDGE-dance-vfx-swap-36][EDGE-dance-vfx-swap-37][EDGE-dance-vfx-swap-47]
    public void CueSwapEmoteHints()
    {
        var choice = new EmoteChoice(DanceId, "Dance", "/dance");
        PlayEmoteView V(bool enabled = true, int id = DanceId, bool? unlocked = true, bool off = false, bool loaded = true, bool wrong = false) =>
            new(enabled, id, id == DanceId ? choice : null, new[] { choice }, loaded, false, unlocked, off, wrong);
        Assert.Empty(SettingsViewModel.CueSwapEmoteHints(V(enabled: false, id: 0), null));
        Assert.Equal(new[] { Messages.EmotesOff }, SettingsViewModel.CueSwapEmoteHints(V(off: true), true));
        Assert.Equal(new[] { Messages.EmoteListUnreadable }, SettingsViewModel.CueSwapEmoteHints(V(loaded: false), true));
        Assert.Equal(new[] { Strings.Settings.CueSwapEmoteNone }, SettingsViewModel.CueSwapEmoteHints(V(id: 0, unlocked: null), null));
        Assert.Equal(new[] { Strings.Settings.CueSwapEmoteNotLooping }, SettingsViewModel.CueSwapEmoteHints(V(), false));
        Assert.Equal(new[] { Strings.Settings.CueSwapEmoteNotUnlocked }, SettingsViewModel.CueSwapEmoteHints(V(unlocked: false), true));
        Assert.Empty(SettingsViewModel.CueSwapEmoteHints(V(), true));
        Assert.Empty(SettingsViewModel.CueSwapEmoteHints(V(), null));
        Assert.Equal(new[] { Messages.EmoteIsExpression(Smile) }, SettingsViewModel.CueSwapEmoteHints(V(id: Smile, wrong: true, unlocked: null), null));
        Assert.Equal(new[] { Messages.EmoteNotInGame(999) }, SettingsViewModel.CueSwapEmoteHints(V(id: 999, unlocked: null), null));
    }

    [Fact] // [AC-dance-vfx-swap-9][EDGE-dance-vfx-swap-50][EDGE-dance-vfx-swap-47][EDGE-dance-vfx-swap-48]
    public void CueSwapEmote_View_WrongList_Effective_Choices()
    {
        var player = new FakeEmotePlayer();
        var cat = CatalogWith();
        var e = new CueSwapEmote(player, cat, new EmoteGuard(player, new FakeLog()));
        var c = new Configuration { ExperimentalCueSwap = true, CueSwapMode = DanceRerunMode.ChosenEmote };
        var v = e.View(c);
        Assert.Null(v.Effective);
        Assert.False(v.WrongList);
        Assert.True(v.Enabled);
        Assert.Equal(new[] { DanceId, StepDance }, v.Choices.Select(x => x.Id));   // looping only: no Wave or Bow

        c.CueSwapEmoteId = Smile;
        v = e.View(c);
        Assert.Null(v.Effective);
        Assert.True(v.WrongList);
        Assert.Equal(string.Format(Strings.Settings.PreviewIsExpressionFmt, Smile), SettingsViewModel.EmotePreview(v));

        c.CueSwapEmoteId = DanceId;
        e.Refresh(true, true, c);
        v = e.View(c);
        Assert.Equal(DanceId, v.Effective!.Id);
        Assert.True(v.Unlocked);
        Assert.True(e.Loops(c));
        c.CueSwapEmoteId = Wave;
        Assert.False(e.Loops(c));

        c.CueSwapMode = DanceRerunMode.RestartLoop;
        Assert.False(e.View(c).Enabled);
        c.CueSwapMode = DanceRerunMode.ChosenEmote;
        c.ExperimentalCueSwap = false;
        Assert.False(e.View(c).Enabled);

        var unknown = new CueSwapEmote(player, CatalogWith(modes: false), new EmoteGuard(player, new FakeLog()));
        Assert.Equal(4, unknown.View(c).Choices.Count);   // no loop info: every non-expression emote
        Assert.Null(unknown.Loops(new Configuration { CueSwapEmoteId = Wave }));
    }

    [Fact] // [EDGE-dance-vfx-swap-47][EDGE-dance-vfx-swap-48]
    public void EmoteCatalog_Loops_LoopInfoKnown()
    {
        var cat = CatalogWith();
        Assert.True(cat.LoopInfoKnown);
        Assert.True(cat.Loops(DanceId));
        Assert.False(cat.Loops(Wave));
        Assert.DoesNotContain(cat.LoopingChoices, c => c.Id == Wave);
        var none = CatalogWith(modes: false);
        Assert.False(none.LoopInfoKnown);
        Assert.Equal(none.Choices, none.LoopingChoices);
        Assert.Contains("e.EmoteMode.RowId", Src("Emotes/EmoteSheet.cs"));
    }

    [Fact] // [EDGE-dance-vfx-swap-47]
    public void ChosenOneShot_SwitchRedraws()
    {
        using var x = new Rig(DanceRerunMode.ChosenEmote, Wave, emotes: CatalogWith());
        x.R.Cue(1, RunItDown);
        x.Playing();
        int redraws = x.Redraws;
        x.Next();
        Assert.Empty(x.E.Writes);
        Assert.Equal(redraws + 1, x.Redraws);
        Assert.Contains(x.Lines("need a redraw"), l => l.Contains("the chosen emote doesn't loop"));
    }

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");

    [Fact] // [AC-dance-vfx-swap-9][AC-settings-tabs-7]
    public void SettingsWindow_CueSwapNestedUnderSongSwap()
    {
        string src = Src("Gui/SettingsWindow.cs");
        int swap = src.IndexOf("DrawSongSwap(ControllerSnapshot s)", StringComparison.Ordinal);
        int hint = src.IndexOf("SettingsViewModel.SongSwapHint(s)", swap, StringComparison.Ordinal);
        int call = src.IndexOf("DrawCueSwap(s);", hint, StringComparison.Ordinal);
        Assert.True(swap > 0 && hint > swap && call > hint);
        string body = src[src.IndexOf("private void DrawCueSwap(ControllerSnapshot s)", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("\n    }\n", StringComparison.Ordinal)];
        int outer = body.IndexOf("ImRaii.Disabled(!s.SongSwapEnabled)", StringComparison.Ordinal);
        int check = body.IndexOf("Strings.Settings.CueSwapCheck", StringComparison.Ordinal);
        int inner = body.IndexOf("ImRaii.Disabled(!s.CueSwapEnabled)", StringComparison.Ordinal);
        int loop = body.IndexOf("ImGui.RadioButton(Strings.Settings.CueSwapLoopRadio", StringComparison.Ordinal);
        int chosen = body.IndexOf("ImGui.RadioButton(Strings.Settings.CueSwapChosenRadio", StringComparison.Ordinal);
        int combo = body.IndexOf("DrawEmoteCombo(Strings.Settings.CueSwapEmoteCombo, \"##cueswapemotesearch\"", StringComparison.Ordinal);
        Assert.True(outer >= 0 && check > outer && inner > check && loop > inner && chosen > loop && combo > chosen, body);
        Assert.Contains("SettingsViewModel.CueSwapEmoteHints(", body);
        Assert.Contains("Strings.Settings.CueSwapHelp", body);
    }

    [Fact] // [AC-dance-vfx-swap-9][EDGE-dance-vfx-swap-43]
    public void CuePanel_ApplyNowTip_Variant()
    {
        ControllerSnapshot S(bool song, bool cue) => new(null!, Array.Empty<QueueRow>(), null!, PenumbraStatus.Available, CollectionState.Unknown, null, false,
            Array.Empty<SongModChoice>(), Array.Empty<string>(), 0, TimeSpan.Zero, 0, 0, true, true, SongSwapEnabled: song, CueSwapEnabled: cue);
        Assert.Equal(Strings.Cue.ApplyNowTipMaybeNoRedraw, CuePanelViewModel.ApplyNowTip(S(true, true)));
        Assert.Equal(Strings.Cue.ApplyNowTip, CuePanelViewModel.ApplyNowTip(S(false, true)));
        Assert.Equal(Strings.Cue.ApplyNowTip, CuePanelViewModel.ApplyNowTip(S(true, false)));
        string panel = Src("Gui/CuePanel.cs");
        Assert.Equal(2, panel.Split("CuePanelViewModel.ApplyNowTip(s)").Length - 1);
        Assert.DoesNotContain("Strings.Cue.ApplyNowTip ", panel);
    }

    [Fact] // [AC-dance-vfx-swap-9]
    public void Localization_CueSwapHelp_English()
    {
        string help = Strings.Settings.CueSwapHelp;
        Assert.Contains("try the other mode", help);
        Assert.Contains("PlayerSync", help);
        Assert.Contains("redraws you on their side", help);
    }
}
