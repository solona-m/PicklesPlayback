using PicklesPlayback.Emotes;
using PicklesPlayback.Interop;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>A cued dance is the one danced: its files win, and its emote is done (docs/design/dances-and-vfx.md).</summary>
public class CuedDancePlaysTests
{
    private const string Bt = "chara/human/c0101/animation/a0001/bt_common/";
    private const string Loop = Bt + "emote/dance_male_loop.pap", Start = Bt + "emote/dance_male_start.pap", HumLoop = Bt + "emote/loop_emot19_loop.pap";
    private const ushort Step = 101, Hum = 187, Harvest = 200, Bow = 7;

    private static readonly CueChange Smexy = Set("Old", "Dances", "PA: Smexy Hips V2"), Hipsway = Set("New", "V5 Dances", "Axie - Hipsway"),
        Bibbidiba = Set("Milk", "Hum emote", "On"), Nod = Set("Nod", "Moves", "Nod");

    private static readonly EmoteCatalog Emotes = EmoteCatalog.Build(
    [
        new EmoteRow(Step, "Step Dance", "/stepdance", LoopTimelineId: 1101, ModeId: 1, LoopKey: "emote/dance_male_loop", HoldsLoop: true),
        new EmoteRow(Hum, "Hum", "/hum", LoopTimelineId: 1187, ModeId: 1, LoopKey: "emote/loop_emot19_loop", HoldsLoop: true),
        new EmoteRow(Harvest, "Harvest", "/harvest", LoopTimelineId: 1200, ModeId: 1, LoopKey: "emote/harvest_loop", HoldsLoop: true),
        new EmoteRow(202, "Harvest 2", "/harvest2", LoopTimelineId: 1202, ModeId: 1, LoopKey: "emote/harvest_loop", HoldsLoop: true),
        new EmoteRow(50, "Sit", "/sit", LoopTimelineId: 1050, ModeId: 2, LoopKey: "emote/sit_loop"),
        new EmoteRow(Bow, "Bow", "/bow", LoopTimelineId: 1007),
        new EmoteRow(9, "Smile", "/smile", CategoryId: 3, LoopTimelineId: 1009, ModeId: 1, LoopKey: "emote/smile_loop", HoldsLoop: true),
    ],
    [(Step, ["/stepdance"]), (Bow, ["/bow"]), (9u, ["/smile"])]);

    private static string Option(string name, params (string Path, string File)[] files) =>
        $$"""{ "Name": "{{name}}", "Files": { {{string.Join(",", files.Select(f => $"\"{f.Path}\": \"{f.File}\""))}} } }""";

    /// <summary>The user's mods: Old (V5.0.7, off, priority 800), New (V6.54, on, 9999, no Off), Milk (/hum, On/Off) and Nod (no emote).</summary>
    private sealed class Rig : IDisposable
    {
        public readonly ControllerRig R = new();
        public FakePenumbra Pen => R.Pen;
        public PlaybackController C => R.Controller;

        public Rig(CueChange[]? restored = null, string[]? ticked = null, Action<ControllerRig>? setup = null, int newPriority = 9999)
        {
            R.Emotes = Emotes;
            R.Emote.ById = true;
            R.Config.ExpressionEmoteEnabled = false;   // the fake has one emote at a time
            R.Config.SongModDirectories.Add("Muzik");
            R.Config.SongModsChosen = true;
            R.Mods.V4("Old", "DJ Pickles Base Mod Pack V5", ModFixtures.Group("Dances", Option("Other", (Loop, "o.pap")), Option("PA: Smexy Hips V2", (Loop, "smexy.pap"), (Start, "start.pap"))));
            R.Mods.V4("New", "DJ Pickles Base Mod Pack V6", ModFixtures.Group("V5 Dances", Option("Axie - Hipsway", (Loop, "hipsway.pap")), Option("Both", (Loop, "b.pap"), (Start, "bs.pap"))));
            R.Mods.V4("Milk", "[milk] Bibbidiba", ModFixtures.Group("Hum emote", Option("On", (HumLoop, "bib.pap")), Option("Off")));
            R.Mods.V4("Nod", "Nodding", ModFixtures.Group("Moves", Option("Nod", (Bt + "emote/nod.pap", "nod.pap")), Option("Off")));
            foreach (var (mod, file) in new[] { ("Old", "o.pap"), ("Old", "smexy.pap"), ("Old", "start.pap"), ("New", "hipsway.pap"), ("New", "b.pap"), ("New", "bs.pap"), ("Milk", "bib.pap"), ("Nod", "nod.pap") })
                R.Mods.WriteBytes(mod, file, [1]);
            foreach (var (dir, name) in new[] { ("Old", "DJ Pickles Base Mod Pack V5"), ("New", "DJ Pickles Base Mod Pack V6"), ("Milk", "[milk] Bibbidiba"), ("Nod", "Nodding") }) Pen.List![dir] = name;
            Pen.Mods["Old"] = On(("Dances", ["Other"])) with { Enabled = false, Priority = 800 };
            Pen.Mods["New"] = On(("V5 Dances", ["Axie - Hipsway"])) with { Priority = newPriority };
            Pen.Mods["Milk"] = On(("Hum emote", ["On"]));
            Pen.Mods["Nod"] = On(("Moves", ["Off"]));
            foreach (var d in ticked ?? ["Old", "New", "Milk", "Nod"]) R.Config.CueMods.Add(new CueModData { ModDirectory = d });
            if (restored != null)
                for (int i = 0; i < 3; i++)
                    R.Config.CurrentQueue.Add(new QueueItemData
                    {
                        ModDirectory = "Muzik", GroupName = "Love", OptionName = CueRig.Songs[i],
                        Cue = i > 0 ? null : restored.Select(c => new CueItemData { ModDirectory = c.Mod, GroupName = c.Group, Options = c.Options.ToList() }).ToList(),
                    });
            setup?.Invoke(R);
            R.Start();
            if (restored == null) R.Add(CueRig.Songs);
            R.Update();
        }

        public Guid Id(int i) => C.Queue.Entries[i].EntryId;
        public void Cue(int i, params CueChange[] changes) { C.Post(new Edit.EditCue([Id(i)], new CueEdit.Replace(new Cue(changes)))); R.Update(); }
        public void Pick(int i, CueChange c) { C.Post(new Edit.PickDance([Id(i)], c, true)); R.Update(3); }
        /// <summary>The switch, its redraw, and the emote after it.</summary>
        public void Play(int i, double wait = 3) { C.Post(new Cmd.Play(Id(i))); R.Update(2); R.Wait(wait); }
        public void Do(Cmd c, double wait = 3) { C.Post(c); R.Update(2); R.Wait(wait); }
        public List<ushort> Played => R.Emote.Played;
        public string? File(string path) => Pen.DanceMap?.GetValueOrDefault(path) is { } f ? Path.GetFileName(f) : null;
        public bool Warned(string group) => C.Engine.Snapshot().Warnings.Contains(Messages.GroupHasNoOff(group));
        public int Sets => Pen.Calls.Count(c => c == "DanceSet");
        public void Dispose() => R.Dispose();
    }

    // ------------------------------------------------------------------ the restored queue

    [Fact] // [AC-cued-dance-plays-1][EDGE-cued-dance-plays-4]
    public void Startup_RestoredCue_UntickedMod_AdoptedAndApplied()
    {
        using var r = new Rig([Smexy], ticked: ["New"]);
        r.R.Update(6);
        Assert.True(r.R.Config.CueMods.Single(m => m.ModDirectory == "Old").AutoTicked);
        r.Play(0);
        Assert.Equal("PA: Smexy Hips V2", r.Pen.Selected("Old", "Dances"));
        Assert.True(r.Pen.Mods["Old"]!.Enabled);
        Assert.Equal("smexy.pap", r.File(Loop));

        using var full = new Rig([Smexy], ticked: ["New"], setup: c =>
        {   // the cap, held by mods the queue uses
            for (int i = 0; i < Configuration.MaxAutoCueMods; i++) c.Config.CueMods.Add(new CueModData { ModDirectory = "x" + i, AutoTicked = true });
            c.Config.CurrentQueue[1].Cue = Enumerable.Range(0, Configuration.MaxAutoCueMods)
                .Select(i => new CueItemData { ModDirectory = "x" + i, GroupName = "G", Options = ["o"] }).Take(Configuration.MaxAutoCueMods).ToList();
        });
        full.R.Update(6);
        Assert.True(full.R.Config.CueMods.Count(m => m.AutoTicked) <= Configuration.MaxAutoCueMods);
    }

    [Fact] // [EDGE-cued-dance-plays-1]
    public void Startup_PlayBeforeRead_SkipsThenNextSwitchApplies()
    {
        var gate = new TaskCompletionSource<DanceIndexPass?>();
        Func<DanceIndexPass?>? pass = null;
        using var r = new Rig([Smexy], ticked: ["New"], setup: c => c.DanceIndex = new DanceIndexStore(c.Log, null, f =>
        {
            if (gate.Task.IsCompleted) return Task.FromResult(f());
            pass = f;
            return gate.Task;
        }));
        r.Play(0);
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        Assert.Null(r.Pen.DanceMap);
        gate.SetResult(pass!());
        r.R.Update(6);
        r.Do(new Cmd.Next());
        Assert.Equal("smexy.pap", r.File(Loop));   // carried forward from the first song
    }

    [Fact] // [EDGE-cued-dance-plays-2]
    public void Startup_MissingMod_SkippedSongPlays()
    {
        using var r = new Rig([Set("Gone", "Dances", "X"), Nod]);
        r.R.Update(6);
        r.Play(0);
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        Assert.DoesNotContain(r.R.Config.CueMods, m => m.ModDirectory == "Gone");
        Assert.Contains(r.R.Log.Lines.Select(l => l.Text).Where(t => t.Contains("skipped")).ToList(), t => t.Contains("group \"Dances\" in mod \"Gone\""));
    }

    [Fact] // [EDGE-cued-dance-plays-3]
    public void Startup_NothingToAdopt_IndexNotWanted()
    {
        int passes = 0;
        using var r = new Rig([Smexy], setup: c => c.DanceIndex = new DanceIndexStore(c.Log, null, f => { passes++; return Task.FromResult(f()); }));
        r.R.Update(6);
        Assert.Equal(0, passes);
    }

    // ------------------------------------------------------------------ whose files win

    [Fact] // [AC-cued-dance-plays-2]
    public void CuedDance_NoOffRival_FilesRedirected_RivalUntouched_NoWarning()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Play(0);
        Assert.Equal("smexy.pap", r.File(Loop));
        Assert.Null(r.File(Start));   // the selected rival option has no start file: Smexy's own wins already
        Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("SetOptions New", StringComparison.Ordinal));
        Assert.False(r.Warned("V5 Dances"));
        Assert.Contains(r.R.Log.Lines, l => l.Text.Contains("dance temporary mod") && l.Text.Contains("OK"));
    }

    [Theory] // [AC-cued-dance-plays-3][EDGE-cued-dance-plays-9]
    [InlineData("stop")]
    [InlineData("end")]
    [InlineData("baseline")]
    public void Stop_QueueEnd_RemoveDanceRedirect(string how)
    {
        using var r = new Rig();
        if (how == "baseline") r.Pen.Mods["Old"] = On(("Dances", ["PA: Smexy Hips V2"])) with { Priority = 800 };   // already on: nothing written
        r.Cue(how == "end" ? 2 : 0, Smexy);
        r.Play(how == "end" ? 2 : 0);
        Assert.NotNull(r.Pen.DanceMap);
        if (how == "baseline") Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("SetOptions", StringComparison.Ordinal));
        r.Do(how == "end" ? new Cmd.Next() : new Cmd.Stop());
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(how == "baseline" ? "PA: Smexy Hips V2" : "Other", r.Pen.Selected("Old", "Dances"));
    }

    [Fact] // [EDGE-cued-dance-plays-5][EDGE-cued-dance-plays-28]
    public void CarryForward_RedirectKept_NotRewritten()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Cue(2, Nod);   // a dance on other paths
        r.Play(0);
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Next());
        Assert.Equal("Nod", r.Pen.Selected("Nod", "Moves"));
        Assert.Equal("smexy.pap", r.File(Loop));
        Assert.Equal(1, r.Sets);
    }

    [Fact] // [EDGE-cued-dance-plays-6][EDGE-cued-dance-plays-28]
    public void LaterDance_RedirectOnlyWhenItWouldLose()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Cue(1, Hipsway);
        r.Cue(2, Smexy);
        r.Play(0);
        Assert.NotNull(r.Pen.DanceMap);
        r.Do(new Cmd.Next());
        Assert.Null(r.Pen.DanceMap);   // V6.54 wins by itself, with its own venue fit
        r.Do(new Cmd.Next());
        Assert.Equal("smexy.pap", r.File(Loop));

        using var equal = new Rig(newPriority: 800);
        equal.Cue(0, Smexy);
        equal.Play(0);
        Assert.NotNull(equal.Pen.DanceMap);   // equal: which wins isn't known

        using var lower = new Rig(newPriority: 5);
        lower.Cue(0, Smexy);
        lower.Play(0);
        Assert.Null(lower.Pen.DanceMap);
        Assert.False(lower.Warned("V5 Dances"));   // it wins, so nothing to warn about
    }

    [Theory] // [EDGE-cued-dance-plays-7][EDGE-cued-dance-plays-8]
    [InlineData("missing")]
    [InlineData("climbs")]
    [InlineData("swap")]
    [InlineData("refused")]
    public void UnusableFileOrRefused_WarningKept_SongPlays(string what)
    {
        using var r = new Rig(setup: c =>
        {
            if (what == "missing") System.IO.File.Delete(Path.Combine(c.Mods.Root, "Old", "smexy.pap"));
            if (what == "climbs") c.Mods.V4("Old", "Old", ModFixtures.Group("Dances", Option("Other"), Option("PA: Smexy Hips V2", (Loop, "../New/hipsway.pap"))));
            if (what == "swap") c.Mods.V4("Old", "Old", ModFixtures.Group("Dances", Option("Other"), $$"""{ "Name": "PA: Smexy Hips V2", "FileSwaps": { "{{Loop}}": "start.pap" } }"""));
            if (what == "refused") c.Pen.FailDanceSet = 8;
        });
        r.Cue(0, Smexy);
        r.Play(0);
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        Assert.True(r.Warned("V5 Dances"));
    }

    [Fact] // [EDGE-cued-dance-plays-10]
    public void RedirectRemovalRefused_RetriedNextTime()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Play(0);
        r.Pen.FailDanceClear = 5;
        r.Do(new Cmd.Stop());
        Assert.Equal(PlaybackState.Idle, r.C.Engine.State);
        Assert.NotNull(r.Pen.DanceMap);
        Assert.Contains(r.C.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));
        Assert.True(QueueViewModel.ShowStop(r.R.Snap));   // the window has a button for it
        r.Pen.FailDanceClear = null;
        int redraws = r.Pen.Redraws;
        r.Do(new Cmd.Stop());   // a second Stop is enough
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Empty(r.C.Engine.Snapshot().Warnings);
        Assert.False(QueueViewModel.ShowStop(r.R.Snap));
        int calls = r.Pen.WriteCalls;
        r.Do(new Cmd.Stop());
        Assert.Equal(calls, r.Pen.WriteCalls);   // nothing left to do
    }

    [Fact] // [EDGE-cued-dance-plays-8][EDGE-cued-dance-plays-10]
    public void MidQueueRefusals_Warn()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Cue(1, Hipsway);
        r.Play(0);
        r.Pen.FailDanceClear = 5;
        r.Do(new Cmd.Next());
        Assert.Contains(r.C.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));

        using var s = new Rig();
        s.Cue(0, Smexy);
        s.Cue(1, Set("New", "V5 Dances", "Both"), Smexy);
        s.Play(0);
        s.Pen.FailDanceSet = 8;   // the last map is gone, the new one refused
        s.Do(new Cmd.Next());
        Assert.Null(s.Pen.DanceMap);
        Assert.True(s.Warned("V5 Dances"));

        using var t = new Rig();
        t.Cue(0, Smexy);
        t.Cue(1, Set("New", "V5 Dances", "Both"), Smexy);
        t.Play(0);
        t.Pen.FailDanceRemove = 5;   // the last map stays
        t.Do(new Cmd.Next());
        Assert.NotNull(t.Pen.DanceMap);
        Assert.Contains(t.C.Engine.Snapshot().Warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-cued-dance-plays-10]
    public void SecondStop_NoCharacter_RemovesWithoutRedraw()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Play(0);
        r.Pen.FailDanceClear = 5;
        r.Do(new Cmd.Stop());
        r.Pen.FailDanceClear = null;
        r.R.Game.PlayerPresent = false;
        r.R.Update();
        int redraws = r.Pen.Redraws;
        r.Do(new Cmd.Stop());
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal(redraws, r.Pen.Redraws);
    }

    [Fact] // [EDGE-cued-dance-plays-10]
    public void SecondStop_JumpAlsoStuck_BothWarned()
    {
        var seeks = new FakeSeekFiles();
        using var r = new Rig(setup: c => c.Seeks = seeks);
        r.Cue(0, Smexy);
        r.Play(0);
        r.Do(new Cmd.Seek(r.Id(0), TimeSpan.FromSeconds(30)));
        Assert.NotEmpty(r.Pen.SeekMods);
        r.Pen.FailDanceClear = r.Pen.FailSeekClear = 5;
        r.Do(new Cmd.Stop());
        r.Do(new Cmd.Stop());
        var warnings = r.C.Engine.Snapshot().Warnings;
        Assert.Contains(warnings, w => w.StartsWith("Couldn't remove the dance's temporary mod", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.StartsWith("Couldn't remove the jump's temporary mod", StringComparison.Ordinal));
        r.Pen.FailDanceClear = r.Pen.FailSeekClear = null;
        r.Do(new Cmd.Stop());
        Assert.Null(r.Pen.DanceMap);
        Assert.Empty(r.Pen.SeekMods);
        Assert.Empty(r.C.Engine.Snapshot().Warnings);
    }

    [Fact] // [AC-cued-dance-plays-3]
    public void LogoutDuringSwitch_RemovalLogged()
    {
        using var r = new Rig(setup: c => c.Config.SwitchDelaySeconds = 3);
        r.Cue(0, Smexy);
        r.Play(0);
        r.C.Post(new Cmd.Next());
        r.R.Game.PlayerPresent = r.R.Game.LoggedIn = false;
        r.R.Update(3);
        Assert.Null(r.Pen.DanceMap);
        Assert.Contains(r.R.Log.Lines, l => l.Text.Contains("remove Cue-cumber's dance temporary mod"));
    }

    [Fact] // [EDGE-cued-dance-plays-7]
    public void DanceFiles_FirstKeyWins_WhateverTheCase()
    {
        string upper = Loop.ToUpperInvariant();
        using var r = new Rig(setup: c => c.Mods.V4("Old", "Old", ModFixtures.Group("Dances", Option("Other"), Option("PA: Smexy Hips V2", (Loop, "o.pap"), (upper, "smexy.pap")))));
        r.Cue(0, Smexy);
        r.Play(0);
        Assert.Equal("smexy.pap", r.File(Loop));   // capitals sort first
    }

    [Fact] // [EDGE-cued-dance-plays-17]
    public void MultiGroup_NeverPicksEmote_NeverMapped()
    {
        using var r = new Rig(setup: c =>
        {
            c.Mods.V4("Pose", "Poses", ModFixtures.TypedGroup("Moves", "Multi", Option("Hum pose", (HumLoop, "p.pap")), Option("Step pose", (Loop, "p.pap"))));
            c.Mods.WriteBytes("Pose", "p.pap", [1]);
            c.Pen.List!["Pose"] = "Poses";
            c.Pen.Mods["Pose"] = On();
            c.Config.CueMods.Add(new CueModData { ModDirectory = "Pose" });
        });
        r.Cue(0, Set("Pose", "Moves", "Hum pose"));
        r.Play(0);
        Assert.Equal("Hum pose", r.Pen.Selected("Pose", "Moves"));
        Assert.Equal([Step], r.Played);
        r.Cue(1, Set("Pose", "Moves", "Step pose"));
        r.Do(new Cmd.Next());
        Assert.Equal("Step pose", r.Pen.Selected("Pose", "Moves"));
        Assert.Null(r.Pen.DanceMap);
        Assert.True(r.Warned("V5 Dances"));   // as today
    }

    [Fact] // [EDGE-cued-dance-plays-12]
    public void CuedModWriteRefused_NoRedirectNoEmote()
    {
        using var r = new Rig();
        r.Pen.FailSetOptions["Old"] = 19;
        r.Pen.FailSetOptions["Milk"] = 19;
        r.Pen.Mods["Milk"] = On(("Hum emote", ["Off"]));
        r.Cue(0, Smexy, Bibbidiba);
        r.Play(0);
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal([Step], r.Played);
    }

    [Fact] // [EDGE-cued-dance-plays-13]
    public void Stop_OtherPluginsSetting_Kept_RedirectRemoved()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Play(0);
        r.Pen.TempSource["Old"] = "Glamourer";
        r.Do(new Cmd.Stop());
        Assert.Null(r.Pen.DanceMap);
        Assert.Equal("PA: Smexy Hips V2", r.Pen.Selected("Old", "Dances"));
    }

    [Fact] // [AC-cued-dance-plays-3][EDGE-cued-dance-plays-10][EDGE-cued-dance-plays-11]
    public void Ipc_UnchangedNotRewritten_CollectionOrRestartForgets_UnloadRemoves()
    {
        var sim = new PenumbraTempSim();
        sim.Save("Old", true, 800, ("Dances", "Other"));
        string saved = sim.SavedState();
        using var ipc = sim.Ipc();
        var map = new Dictionary<string, string> { [Loop] = "C:/mods/Old/smexy.pap" };
        int Adds() => sim.Calls(PenumbraIpc.LabelAddTemporaryMod).Count();
        SeekRedirectOutcome Set(Guid c) => ipc.SetDanceRedirect(c, map).Outcome;

        Assert.Equal(1, ipc.RemoveDanceRedirects().Code);
        Assert.Equal(SeekRedirectOutcome.Set, Set(PenumbraTempSim.C1));
        Assert.Equal(int.MaxValue - 2, sim.TempMods[(PenumbraTempSim.C1, PenumbraIpc.DanceModTag)].Priority);
        Assert.Equal(SeekRedirectOutcome.Unchanged, Set(PenumbraTempSim.C1));
        Assert.Equal(1, Adds());

        // A, B, A: also when a settings write in B notices the change first.
        sim.PlayerCollection = PenumbraTempSim.C2;
        sim.Save("Old", true, 800, ("Dances", "Other"));
        ipc.SetOptions(PenumbraTempSim.C2, "Old", "Old", new Dictionary<string, IReadOnlyList<string>?> { ["Dances"] = ["Other"] }, null);
        Assert.Empty(sim.TempMods);
        Assert.Equal(SeekRedirectOutcome.Set, Set(PenumbraTempSim.C1));

        // Penumbra restarted: its temporary mods are gone, and so is what we knew.
        sim.TempMods.Clear();
        typeof(PenumbraIpc).GetField("pendingEvents", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(ipc, (int)PenumbraEvents.Initialized);
        ipc.TakeEvents();
        Assert.False(ipc.HasDanceRedirect);
        Assert.Equal(SeekRedirectOutcome.Set, Set(PenumbraTempSim.C1));

        sim.Codes[PenumbraIpc.LabelRemoveTemporaryMod] = 2;
        Assert.Equal(2, ipc.RemoveDanceRedirects().Code);
        Assert.True(ipc.HasDanceRedirect);
        sim.Codes.Clear();
        ipc.RemoveTemporarySettings();   // the unload
        Assert.Empty(sim.TempMods);
        Assert.StartsWith(saved, sim.SavedState());
    }

    [Fact] // [EDGE-cued-dance-plays-27]
    public void CuedDanceInForce_HoldsPanelAddedMod_PrunedAfterStop()
    {
        using var r = new Rig(ticked: ["New"]);
        r.C.Post(new Edit.WantDanceIndex());
        r.R.Update(3);
        r.Pick(0, Bibbidiba);
        r.R.Update(6);
        r.Play(0);
        Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("SetOptions Milk", StringComparison.Ordinal));   // On already
        r.Cue(0);   // its song lets go of it
        r.R.Update(3);
        Assert.Contains(r.R.Config.CueMods, m => m.ModDirectory == "Milk");
        r.Do(new Cmd.Stop());
        r.R.Update(3);
        Assert.DoesNotContain(r.R.Config.CueMods, m => m.ModDirectory == "Milk");
    }

    // ------------------------------------------------------------------ which emote is danced

    [Fact] // [AC-cued-dance-plays-4]
    public void Drop_OtherEmoteDance_ReplacesSongsDance_OneOnLine()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Pick(0, Bibbidiba);
        Assert.Equal([Bibbidiba.Key], r.R.Snap.Queue[0].Cue!.Changes.Select(c => c.Key));
        var line = Assert.Single(CueText.Lines(r.R.Snap.Queue[0].Cue, r.R.Snap.Cue!.Catalog, r.R.Snap.Cue.Live, r.R.Snap.Cue.Installed));
        Assert.EndsWith("Bibbidiba", line.Text);
        r.Pick(0, Smexy);
        Assert.Equal([Smexy.Key], r.R.Snap.Queue[0].Cue!.Changes.Select(c => c.Key));
        r.Pick(0, Nod);   // no emote of its own: both stay
        Assert.Equal(2, r.R.Snap.Queue[0].Cue!.Changes.Count);
    }

    [Fact] // [AC-cued-dance-plays-5][AC-cued-dance-plays-6][AC-cued-dance-plays-8][EDGE-cued-dance-plays-15]
    public void CuedEmote_PlayedOnce_BackOnce_StopEndsIt()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Cue(1, Nod);
        r.Cue(2, Smexy);
        r.Play(0);
        Assert.Equal([Hum], r.Played);
        r.Do(new Cmd.Next());
        Assert.Equal([Hum], r.Played);   // a dance with no emote: /hum goes on
        r.Do(new Cmd.Next());
        Assert.Equal([Hum, Step], r.Played);
        r.Play(0);
        Assert.Equal([Hum, Step, Hum], r.Played);
        r.R.Emote.BusyAtStop = true;   // the On Stop emote can't run over a dance: the dance ends first
        r.Do(new Cmd.Stop());
        Assert.Equal([Hum], r.R.Emote.Stopped);
        Assert.Equal(Bow, r.Played[^1]);
    }

    [Theory] // [AC-cued-dance-plays-7]
    [InlineData("off", new ushort[0], new ushort[0])]
    [InlineData("rerun", new ushort[] { Step }, new ushort[] { Step })]
    [InlineData("locked", new ushort[] { Step }, new ushort[] { Step })]
    public void EmoteSettingsOff_OrLocked_NoCuedEmote(string what, ushort[] first, ushort[] second)
    {
        using var r = new Rig(setup: c =>
        {
            c.Config.PlayEmoteEnabled = what != "off";
            c.Config.CueRerunEmote = what != "rerun";
            if (what == "locked") c.Emote.UnlockedFor = id => id != Hum;
        });
        r.Cue(0, Smexy);
        r.Cue(1, Bibbidiba);
        r.Play(0);
        Assert.Equal(first, r.Played);
        r.Do(new Cmd.Next());
        Assert.Equal(second, r.Played);
    }

    [Fact] // [AC-cued-dance-plays-9]
    public void ApplyNow_OtherEmote_OptionAlreadyOn_RedrawsAndPlays()
    {
        using var r = new Rig();
        r.Play(0);
        int redraws = r.Pen.Redraws;
        r.Cue(0, Bibbidiba);
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        r.R.Wait(3);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal([Step, Hum], r.Played);
        Assert.DoesNotContain(r.Pen.Calls, c => c.StartsWith("SetOptions Milk", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-cued-dance-plays-14]
    public void TwoDancesInOneCue_LaterWins_OffIgnored()
    {
        using var r = new Rig();
        r.Cue(0, Smexy, Bibbidiba);
        r.Cue(1, Bibbidiba, Smexy);
        r.Cue(2, Smexy, Set("Milk", "Hum emote", "Off"));
        r.Play(0);
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Next());
        Assert.Equal([Hum, Step], r.Played);
    }

    [Fact] // [EDGE-cued-dance-plays-19]
    public void NextBeforeFirstEmote_OnlyNewestPlayed()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Cue(1, Bibbidiba);
        r.Play(0, wait: 0.25);
        r.Do(new Cmd.Next());
        Assert.Equal([Hum], r.Played);
    }

    [Theory] // [EDGE-cued-dance-plays-19][AC-cued-dance-plays-7]
    [InlineData(true, "none", Step)]
    [InlineData(false, "none", Step)]
    [InlineData(true, "hum then step", Step)]
    [InlineData(false, "hum then step", Step)]   // the setting is about changes mid-set: Play's own emote hasn't run yet
    [InlineData(false, "step then hum", Hum)]
    public void NextSoonAfterPlay_OneEmote_ForTheNewSong_1sAfterItsRedraw(bool rerun, string cues, ushort expected)
    {
        using var r = new Rig(setup: c => c.Config.CueRerunEmote = rerun);
        if (cues != "none")
        {
            r.Cue(0, cues == "hum then step" ? Bibbidiba : Smexy);
            r.Cue(1, cues == "hum then step" ? Smexy : Bibbidiba);
        }
        r.Play(0, wait: 0.75);
        r.Do(new Cmd.Next(), wait: 0.75);
        Assert.Empty(r.Played);
        r.R.Wait(1);
        Assert.Equal([expected], r.Played);
    }

    [Fact] // [AC-cued-dance-plays-7]
    public void LockedOnPlayEmote_AfterCuedEmote_NoRedrawEverySong()
    {
        var r = new EmoteRig();
        r.P.UnlockedFor = id => id != Step;
        r.Started(HumDance);
        Assert.Equal([Hum], r.P.Played);
        Assert.False(r.E.WouldSwitch(r.Config, [StepDance]));

        // ...nor is a waiting /hum sent for a song that dances something else.
        foreach (bool changed in new[] { true, false })
        {
            var w = new EmoteRig();
            w.P.UnlockedFor = id => id != Step;
            w.E.OnPlayStarted(w.Config, [HumDance]);
            if (changed) w.E.OnDanceChanged(w.Config, [StepDance]);
            else w.E.OnSongRedrawn([StepDance]);
            w.Run();
            Assert.Empty(w.P.Played);
        }
    }

    [Fact] // [EDGE-cued-dance-plays-20]
    public void EmoteBlocked_OldKept_StopEndsIt_NextSongRetries()
    {
        using var r = new Rig();
        r.Cue(1, Bibbidiba);
        r.Play(0);
        r.R.Emote.CanRun = false;
        r.Do(new Cmd.Next(), wait: 6);
        Assert.Equal([Step], r.Played);
        r.R.Emote.CanRun = true;
        r.Do(new Cmd.Next());
        Assert.Equal([Step, Hum], r.Played);

        using var s = new Rig();
        s.Cue(1, Bibbidiba);
        s.Play(0);
        s.R.Emote.CanRun = false;
        s.Do(new Cmd.Next(), wait: 6);
        s.Do(new Cmd.Stop());
        Assert.Contains(Step, s.R.Emote.Stopped);
    }

    [Fact] // [EDGE-cued-dance-plays-21]
    public void EmoteCallThrows_EmotesOff_PlaybackGoesOn()
    {
        using var r = new Rig();
        r.Cue(1, Bibbidiba);
        r.Play(0);
        r.R.Emote.Throw = true;
        r.Do(new Cmd.Next());
        Assert.Equal(PlaybackState.Playing, r.C.Engine.State);
        Assert.Equal([Step], r.Played);
    }

    [Fact] // [EDGE-cued-dance-plays-28]
    public void DanceSetAgain_IsNewest()
    {
        using var r = new Rig();
        r.Cue(0, Smexy);
        r.Cue(1, Bibbidiba);
        r.Cue(2, Smexy);
        r.Play(0);
        r.Do(new Cmd.Next());
        r.Do(new Cmd.Next());
        Assert.Equal([Step, Hum, Step], r.Played);
        Assert.Equal("smexy.pap", r.File(Loop));
    }

    // ------------------------------------------------------------------ the emote alone

    private sealed class EmoteRig
    {
        public readonly FakeEmotePlayer P = new() { ById = true };
        public readonly FakeClock Clock = new();
        public readonly Configuration Config = new();
        public readonly PlayEmote E;
        public EmoteRig() => E = new PlayEmote(P, Emotes, Clock, new FakeGameState(), new FakeLog());
        public void Run() { Clock.Advance(1.1); E.Tick(true); }
        public EmoteRig Started(params string[][] dances) { E.OnPlayStarted(Config, dances); Run(); return this; }
    }

    private static readonly string[] HumDance = [HumLoop], StepDance = [Loop], None = [Bt + "emote/nod.pap"];

    [Fact] // [EDGE-cued-dance-plays-15]
    public void DanceEmotes_NoMatch_SitAndPoseExcluded()
    {
        Assert.Equal([Hum], Emotes.DanceEmotes([HumLoop.ToUpperInvariant()]));
        Assert.Empty(Emotes.DanceEmotes([Bt + "emote/sit_loop.pap", Bt + "emote/smile_loop.pap", Bt + "emote/nod.pap", "chara/action/emote/dance_male_loop.tmb",
                                         "chara/human/c0101/animation/a0001/bt_2sw_emp/emote/dance_male_loop.pap"]));
        Assert.Empty(EmoteCatalog.Empty.DanceEmotes([Loop]));
    }

    [Fact] // [EDGE-cued-dance-plays-16]
    public void DanceEmotes_Several_OnPlayFirst_ElseLowestUnlocked()
    {
        string harvest = Bt + "emote/harvest_loop.pap";
        Assert.Equal([Step, Hum], Emotes.DanceEmotes([HumLoop, Loop]));
        Assert.Equal([Step], new EmoteRig().Started([[HumLoop, Loop]]).P.Played);
        Assert.Equal([Harvest], new EmoteRig().Started([[harvest]]).P.Played);
        var locked = new EmoteRig();
        locked.P.UnlockedFor = id => id != Harvest;
        Assert.Equal(new ushort[] { 202 }, locked.Started([[harvest]]).P.Played);
    }

    [Fact] // [EDGE-cued-dance-plays-18]
    public void NotInOurEmote_NothingSent()
    {
        var r = new EmoteRig().Started();
        r.P.Current = 50;   // the DJ sat down
        Assert.False(r.E.WouldSwitch(r.Config, [HumDance]));
        r.E.OnDanceChanged(r.Config, [HumDance]);
        r.Run();
        Assert.Equal([Step], r.P.Played);
        // ...also between the redraw and the emote
        var s = new EmoteRig().Started();
        s.E.OnDanceChanged(s.Config, [HumDance]);
        s.P.Current = 50;
        s.Run();
        Assert.Equal([Step], s.P.Played);
    }

    [Fact] // [EDGE-cued-dance-plays-19]
    public void ChangedBackBeforeTheEmoteRan_LoopRestartedOnly()
    {
        var r = new EmoteRig().Started();
        r.E.OnDanceChanged(r.Config, [HumDance]);
        r.E.OnDanceChanged(r.Config, [StepDance]);
        r.Run();
        Assert.Equal([Step], r.P.Played);
        Assert.Equal((Step, (ushort)1101), Assert.Single(r.P.Restarted));
    }

    [Fact] // [EDGE-cued-dance-plays-22]
    public void ChosenMode_NotAnotherDance_RefusedDuringCuedEmote()
    {
        var chosen = new DanceRerun(DanceRerunMode.ChosenEmote, Harvest);
        var r = new EmoteRig().Started();
        Assert.Null(r.E.CannotRunAgain(chosen));
        Assert.True(r.E.RunAgain(chosen));
        Assert.False(r.E.WouldSwitch(r.Config, [StepDance]));   // it stands in for On Play
        Assert.Equal(Harvest, r.E.OnStop());

        var c = new EmoteRig().Started(HumDance);
        Assert.NotNull(c.E.CannotRunAgain(chosen));
        Assert.Null(c.E.CannotRunAgain(new DanceRerun(DanceRerunMode.RestartLoop, 0)));
        Assert.Equal(Hum, c.E.OnStop());
    }

    [Theory] // [EDGE-cued-dance-plays-25]
    [InlineData(0, false, 200)]
    [InlineData(0, false, 187)]
    [InlineData(0, true, 187)]
    [InlineData(187, true, 101)]   // from the emote the cued dance uses
    public void OnPlayEmoteChangedMidSet_NoExtraEmote(int before, bool cued, int choice)
    {
        string[][] dances = cued ? [HumDance] : [StepDance];
        var r = new EmoteRig();
        r.Config.PlayEmoteId = before;
        r.Started(dances);
        int played = r.P.Played.Count;
        r.Config.PlayEmoteId = choice;
        Assert.False(r.E.WouldSwitch(r.Config, dances));
        r.E.OnDanceChanged(r.Config, dances);
        r.Run();
        Assert.Equal(played, r.P.Played.Count);
        Assert.Single(r.P.Restarted);
    }

    // ------------------------------------------------------------------ silence checks and the song swap

    private sealed class Probe : ISongStartProbe
    {
        public ushort Emote = Step;
        public List<LocalSound> Sounds = [];
        public SongStartScene Scene() => new(true, 6, false, 12);
        public SongStartSample Read() => new(new SongStartDance("EmoteLoop", true, Emote, (ushort)(1000 + Emote), 1, true, true), new SongStartAudio(false, 60, 100, 80, true, true, false), false, Sounds.ToList());
    }

    private static Rig Checked(Probe p, bool swap = false) => new(setup: c =>
    {
        c.SongStarts = p;
        c.SongEmitter = new FakeSongEmitter();
        c.Config.ExperimentalSongSwap = true;
        c.Config.TitleVfxEnabled = !swap;   // on: every switch redraws, the hooks stay ready
        c.Emote.AfterPlay = id => p.Emote = id;
        c.Pen.Resolver = g => g != SwapSongs.GamePath ? g
            : c.Pen.Selected("Muzik", "Love") is { Length: > 3 } s ? Path.GetFullPath(Path.Combine(c.Mods.Root, "Muzik", s[..1] + ".scd")) : g;
    });

    private static List<string> SoundWarnings(Rig r) => r.R.Log.Lines.Where(l => l.Text.Contains("Song sound check:")).Select(l => l.Text).ToList();

    [Fact] // [EDGE-cued-dance-plays-24]
    public void PlayFromStop_NoCuedDance_StillWarnsAfter8s()
    {
        using var r = Checked(new Probe());
        r.Play(0, wait: 7);
        Assert.Empty(SoundWarnings(r));
        r.R.Wait(2);
        Assert.Contains("within 8 s", Assert.Single(SoundWarnings(r)));
    }

    [Fact] // [EDGE-cued-dance-plays-24]
    public void SilentChecks_WaitForEmote_UnprovenDanceNotJudged()
    {
        var p = new Probe();
        using var r = Checked(p);
        r.Cue(0, Smexy);
        r.Cue(1, Bibbidiba);
        r.Cue(2, Smexy);
        r.Play(0, wait: 12);          // never heard: this dance may have no song effect
        r.Do(new Cmd.Next(), wait: 12);   // another emote
        r.Do(new Cmd.Next(), wait: 12);
        Assert.Empty(SoundWarnings(r));
        Assert.Empty(r.R.Emote.Restarted);
        Assert.Equal(0, r.R.SilentTold);
        Assert.Equal([Step, Hum, Step], r.Played);
    }

    [Fact] // [EDGE-cued-dance-plays-24]
    public void EmoteChangeWithNoCuedDanceLeft_NotJudged()
    {
        using var r = Checked(new Probe());
        r.Cue(0, Bibbidiba);
        r.Cue(1, Set("Milk", "Hum emote", "Off"));
        r.Play(0, wait: 12);
        r.Do(new Cmd.Next(), wait: 2);
        Assert.Equal([Hum, Step], r.Played);
        r.R.Wait(5);
        Assert.Empty(SoundWarnings(r));   // the new emote's sound came later than the check would look
        r.Do(new Cmd.Next(), wait: 5);
        Assert.Contains("within 3 s", Assert.Single(SoundWarnings(r)));   // the same emote: judged as before
    }

    [Fact] // [EDGE-cued-dance-plays-23]
    public void SongSwap_EmoteChangeRedraws_OthersSwap()
    {
        using var r = Checked(new Probe(), swap: true);
        r.Cue(1, Bibbidiba);
        r.Play(0);
        int redraws = r.Pen.Redraws;
        r.Do(new Cmd.Next());
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        r.Do(new Cmd.Next());
        Assert.Equal(redraws + 1, r.Pen.Redraws);   // same dance: swapped
        Assert.Equal([Step, Hum], r.Played);
    }

    // ------------------------------------------------------------------ names

    [Fact] // [AC-cued-dance-plays-10]
    public void GenericOnOption_ShowsModName_EverywhereDancesAreNamed()
    {
        using var r = new Rig();
        r.Cue(0, Bibbidiba);
        r.Cue(1, Set("Milk", "Hum emote", "Off"));
        r.R.Wait(6);   // the values on now are read
        var s = r.R.Snap;
        var queue = new QueueViewModel(_ => { }, _ => { });
        var vm = new CuePanelViewModel(_ => { }, queue);
        var rows = vm.DanceRows(s);
        var on = rows.Single(x => x.Key == new DanceKey("Milk", "Hum emote", "On"));
        var off = rows.Single(x => x.Key == new DanceKey("Milk", "Hum emote", "Off"));
        Assert.Equal(("Bibbidiba", "milk", "Bibbidiba: Off"), (on.Short, on.Creator, off.Short));
        Assert.Equal("Off", rows.Single(x => x.Key == new DanceKey("Nod", "Moves", "Off")).Short);
        vm.BeginDrag(on);
        Assert.Equal("Bibbidiba", vm.Dragging!.Label);
        Assert.Contains("Bibbidiba: Off", vm.Preview(s, r.Id(1)));   // what it replaces there
        vm.CancelDrag();
        vm.BeginDrag(off);
        Assert.Equal("Bibbidiba: Off", vm.Dragging!.Label);
        var line = Assert.Single(CueText.Lines(s.Queue[0].Cue, s.Cue!.Catalog, s.Cue.Live, s.Cue.Installed));
        Assert.EndsWith("Bibbidiba", line.Text);
        Assert.Contains("On", line.Tooltip);
        Assert.EndsWith("Bibbidiba: Off", Assert.Single(CueText.Lines(s.Queue[1].Cue, s.Cue.Catalog, s.Cue.Live, s.Cue.Installed)).Text);
        Assert.Contains("Bibbidiba", CueText.DanceOn(s.Cue.Catalog, s.Cue.Live));
        Assert.Contains("Bibbidiba", vm.DanceTabText(s));
        Assert.Contains("Bibbidiba", vm.NoChangeText(s));
        Assert.Equal("Bibbidiba", CueText.DanceChangeTo(s.Queue[0].Cue, s.Cue.Catalog, Initial(s.Cue.Catalog, ("Milk", On(("Hum emote", ["Off"]))))));
        Assert.Contains("Bibbidiba", vm.BarText(s));
    }

    [Theory] // [AC-cued-dance-plays-10]
    [InlineData(true)]
    [InlineData(false)]   // from the installed dances' index, not ticked
    public void SeveralOnGroupsInOneMod_ShowTheirGroups(bool ticked)
    {
        using var r = new Rig(setup: c =>
        {
            c.Mods.V4("Kpop", "K-pop Loops", ModFixtures.Group("Gambare", Option("ON", (Loop, "g.pap")), Option("OFF")),
                                             ModFixtures.Group("Anhka", Option("ON", (Loop, "a.pap")), Option("OFF")));
            c.Pen.List!["Kpop"] = "K-pop Loops";
            c.Pen.Mods["Kpop"] = On();
            if (ticked) c.Config.CueMods.Add(new CueModData { ModDirectory = "Kpop" });
        });
        r.C.Post(new Edit.WantDanceIndex());
        r.R.Wait(6);
        var s = r.R.Snap;
        Assert.Equal(ticked, s.Cue!.Catalog.Mod("Kpop") != null);
        var vm = new CuePanelViewModel(_ => { }, new QueueViewModel(_ => { }, _ => { }));
        var rows = vm.DanceRows(s).Where(x => x.Key.Mod == "Kpop").ToList();
        Assert.Equal("Gambare", rows.Single(x => x.Key.Group == "Gambare" && x.Key.Option == "ON").Short);
        Assert.Equal("Anhka", rows.Single(x => x.Key.Group == "Anhka" && x.Key.Option == "ON").Short);
        if (ticked) Assert.Equal("Anhka: Off", rows.Single(x => x.Key.Group == "Anhka" && x.Kind == DanceRowKind.Off).Short);
        Assert.Equal("Gambare", CueText.DanceValue(Set("Kpop", "Gambare", "ON"), s.Cue.Catalog, s.Cue.Installed));
        vm.Search = "gambare";   // the search box finds the name shown
        Assert.Contains(vm.DanceRows(s), x => x.Key == new DanceKey("Kpop", "Gambare", "ON"));
        Assert.DoesNotContain(vm.DanceRows(s), x => x.Key.Group == "Anhka");
        Assert.Equal("Anhka: OFF", CueText.DanceValue(Set("Kpop", "Anhka", "OFF"), s.Cue.Catalog, s.Cue.Installed));
    }

    [Fact] // [EDGE-cued-dance-plays-26]
    public void UnknownModOrOtherWord_KeepsOption()
    {
        var empty = Catalog();
        Assert.Equal("On", CueText.DanceValue(Bibbidiba, empty));
        Assert.False(CueNames.IsGenericOn("Enable"));
        Assert.True(CueNames.IsGenericOn(" on "));
        // Not read yet, but installed: the index knows its name.
        IndexedMod[] installed = [new("Milk", "[milk] Bibbidiba", new ModStamp(0, 0, 0, 0, 0, 0, 0), [new("Hum emote", GroupType.Single, true, ["On"])])];
        Assert.Equal("Bibbidiba", CueText.DanceValue(Bibbidiba, empty, installed));
        Assert.Equal("Bibbidiba: Off", CueText.DanceValue(Set("Milk", "Hum emote", "Off"), empty, installed));
    }
}
