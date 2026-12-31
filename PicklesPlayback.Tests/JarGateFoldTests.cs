using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Queues;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests;

/// <summary>Jar gates, fold and write side: a cue that picks a jar's show turns the jar on with it (docs/design/dances-and-vfx.md, "Jar gates").</summary>
public class JarGateFoldTests
{
    private const string Dj = "DJ";
    private const string Jars = "v6 Event Jars";
    private const string Shows1 = "v6 Jar 1 - New Year's";
    private const string Shows2 = "v6 Jar 2 - Spring";
    private const string Size = "v6 Event Size";

    private static CueOption Show(string name, string jar) =>
        new(name, Array.Empty<string>(), false, Refreshable: true, Companions: new[] { new OptionCompanion(Jars, jar) });

    internal static CueMod Mod(CueRole jarsRole = CueRole.Vfx, bool withJar2Option = true, bool isSongMod = false)
    {
        var jarOptions = new List<CueOption> { Empty("Off"), Vfx("Jar 1") };
        if (withJar2Option) jarOptions.Add(Vfx("Jar 2"));
        return new(Dj, "DJ Pickles Base DJ Mod", isSongMod, new[]
        {
            Group(Dj, Jars, jarsRole, GroupType.Single, jarOptions.ToArray()),
            Group(Dj, Shows1, CueRole.Vfx, GroupType.Single, Show("Pre-show", "Jar 1"), Show("Finale", "Jar 1")),
            Group(Dj, Shows2, CueRole.Vfx, GroupType.Single, Show("Opening", "Jar 2")),
            Group(Dj, Size, CueRole.Vfx, GroupType.Single, Empty("100%"), Empty("80%")),
            Group(Dj, "Flamethrower", CueRole.Vfx, GroupType.Single, Empty("Off"), Vfx("Red")),
        });
    }

    private static CueModCatalog Cat(CueMod? mod = null) => Catalog(mod ?? Mod());

    private static CueValues JarsOff(CueModCatalog cat, bool enabled = true) =>
        Initial(cat, (Dj, new ModState(enabled, new Dictionary<string, IReadOnlyList<string>> { [Jars] = new[] { "Off" }, [Shows1] = new[] { "Pre-show" } })));

    private static CueFoldResult Fold(CueModCatalog cat, int n, params Cue[] cues) => CueFolding.Fold(cues, n, cat, JarsOff(cat));

    // ------------------------------------------------------------------ fold

    [Fact] // [AC-cue-gates-try-effects-3]
    public void Fold_ShowSetsJar_CarriesForward()
    {
        var cat = Cat();
        var cues = new[] { C(Set(Dj, Shows1, "Finale")), Cue.Empty, Cue.Empty };
        var f = Fold(cat, 2, cues);
        Assert.Equal(new[] { "Jar 1" }, f.Get(Dj, Jars));
        Assert.Equal(0, f.SetAtOf(Dj, Jars));
        Assert.Equal((0, Shows1), f.CompanionOf[(Dj, Jars)]);
        Assert.Contains((Dj, Jars), f.Domain);
        Assert.Empty(f.CompanionProblems);
        Assert.Equal(new[] { "Off" }, Fold(cat, -1, cues).Get(Dj, Jars));   // before the song: as it was
    }

    [Fact] // [EDGE-cue-gates-try-effects-1]
    public void Fold_CueSetsEventJars_CueWins()
    {
        var f = Fold(Cat(), 0, C(Set(Dj, Shows1, "Finale"), Set(Dj, Jars, "Off")));
        Assert.Equal(new[] { "Off" }, f.Get(Dj, Jars));
        Assert.False(f.CompanionOf.ContainsKey((Dj, Jars)));
        Assert.Empty(f.CompanionProblems);
    }

    [Fact] // [EDGE-cue-gates-try-effects-2]
    public void Fold_GateOverridesCarriedOff()
    {
        var f = Fold(Cat(), 1, C(Set(Dj, Jars, "Off")), C(Set(Dj, Shows1, "Finale")));
        Assert.Equal(new[] { "Jar 1" }, f.Get(Dj, Jars));
        Assert.Equal(1, f.SetAtOf(Dj, Jars));
    }

    [Fact] // [EDGE-cue-gates-try-effects-3]
    public void Fold_LaterExplicitOffWins()
    {
        var f = Fold(Cat(), 2, C(Set(Dj, Shows1, "Finale")), Cue.Empty, C(Set(Dj, Jars, "Off")));
        Assert.Equal(new[] { "Off" }, f.Get(Dj, Jars));
        Assert.False(f.CompanionOf.ContainsKey((Dj, Jars)));
        Assert.Equal(new[] { "Finale" }, f.Get(Dj, Shows1));   // the show carries on; the DJ turned its jar off
    }

    [Fact] // [EDGE-cue-gates-try-effects-4]
    public void Fold_TwoJarsInOneCue_LaterWins_Conflict()
    {
        var f = Fold(Cat(), 0, C(Set(Dj, Shows1, "Finale"), Set(Dj, Shows2, "Opening")));
        Assert.Equal(new[] { "Jar 2" }, f.Get(Dj, Jars));
        var issue = Assert.Single(f.CompanionProblems);
        Assert.Equal(CompanionProblem.Conflict, issue.Problem);
        Assert.Equal(Shows1, issue.Other);
        Assert.Equal(Shows2, issue.NeededBy.Group);
    }

    [Fact] // [EDGE-cue-gates-try-effects-5]
    public void Fold_EventSizeOrBoothPick_AfterOff_JarStaysOff()
    {
        var f = Fold(Cat(), 1, C(Set(Dj, Jars, "Off")), C(Set(Dj, Size, "80%")));
        Assert.Equal(new[] { "Off" }, f.Get(Dj, Jars));
        Assert.Equal(0, f.SetAtOf(Dj, Jars));
    }

    [Fact] // [EDGE-cue-gates-try-effects-12]
    public void Fold_EventJarsLeftAloneOrGoneOrOptionGone_Problem()
    {
        var alone = Fold(Cat(Mod(jarsRole: CueRole.LeaveAlone)), 0, C(Set(Dj, Shows1, "Finale")));
        Assert.Equal(CompanionProblem.LeftAlone, Assert.Single(alone.CompanionProblems).Problem);
        Assert.Null(alone.Get(Dj, Jars));   // Leave alone: not in the fold's values at all
        Assert.DoesNotContain((Dj, Jars), alone.Domain);

        var noJar2 = Fold(Cat(Mod(withJar2Option: false)), 0, C(Set(Dj, Shows2, "Opening")));
        Assert.Equal(CompanionProblem.Gone, Assert.Single(noJar2.CompanionProblems).Problem);
        Assert.Equal(new[] { "Off" }, noJar2.Get(Dj, Jars));

        var gone = Mod();
        gone = gone with { Groups = gone.Groups.Where(g => g.Name != Jars).ToList() };
        Assert.Equal(CompanionProblem.Gone, Assert.Single(Fold(Cat(gone), 0, C(Set(Dj, Shows1, "Finale"))).CompanionProblems).Problem);
    }

    [Fact] // [EDGE-cue-gates-try-effects-19]
    public void Fold_UsesOnlyCatalogCompanions()
    {
        // the same cue over a catalog without companions sets no jar: the fold never reads conditions itself
        var plain = Mod();
        plain = plain with
        {
            Groups = plain.Groups.Select(g => g with { Options = g.Options.Select(o => o with { Companions = null }).ToList() }).ToList(),
        };
        Assert.Equal(new[] { "Off" }, Fold(Cat(plain), 0, C(Set(Dj, Shows1, "Finale"))).Get(Dj, Jars));
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Playback", "Cue.cs"));
        Assert.DoesNotContain("ModConditions", src);
    }

    // ------------------------------------------------------------------ write

    private sealed class Rig
    {
        public readonly FakePenumbra Pen = new();
        public readonly QueueModel Queue = new();
        public readonly CueModCatalog Cat;
        public readonly CueApplier Applier;

        public Rig(CueMod? mod = null, bool enabled = true, string jars = "Off")
        {
            Cat = Catalog(mod ?? Mod());
            Pen.Mods[Dj] = new ModState(enabled, new Dictionary<string, IReadOnlyList<string>> { [Jars] = new[] { jars }, [Shows1] = new[] { "Pre-show" } });
            Applier = new CueApplier(Pen, () => Cat);
        }

        public Guid Add(Cue cue)
        {
            Queue.Add(new[] { new SongKey("Muzik", "Songs", "s" + Queue.Entries.Count) });
            var id = Queue.Entries[^1].EntryId;
            if (!cue.IsEmpty) Queue.EditCue(new[] { id }, new CueEdit.Replace(cue), Cat, 0);
            return id;
        }
    }

    [Fact] // [AC-cue-gates-try-effects-1]
    public void Apply_ShowCue_WritesJarInSameTemporaryWrite()
    {
        var r = new Rig();
        var id = r.Add(C(Set(Dj, Shows1, "Finale")));
        var result = r.Applier.Apply(r.Queue, id);
        var write = Assert.Single(r.Pen.OptionWrites);
        Assert.Equal(new[] { "Jar 1" }, write.Groups[Jars]);
        Assert.Equal(new[] { "Finale" }, write.Groups[Shows1]);
        Assert.Contains(Jars, r.Applier.Baseline[Dj].Touched);
        var w = Assert.Single(result.Writes);
        Assert.Equal(PenumbraWriteKind.SetOptions, w.Kind);   // a temporary setting: nothing else is ever written
        Assert.Empty(result.Warnings);
    }

    [Fact] // [EDGE-cue-gates-try-effects-13]
    public void Apply_GateAlreadySet_NotWritten()
    {
        var r = new Rig(jars: "Jar 1");
        var id = r.Add(C(Set(Dj, Shows1, "Finale")));
        r.Applier.Apply(r.Queue, id);
        var write = Assert.Single(r.Pen.OptionWrites);
        Assert.False(write.Groups.ContainsKey(Jars));
    }

    [Fact] // [EDGE-cue-gates-try-effects-14]
    public void Apply_ModOff_TurnedOnWithGate()
    {
        var r = new Rig(enabled: false);
        var id = r.Add(C(Set(Dj, Shows1, "Finale")));
        r.Applier.Apply(r.Queue, id);
        var write = Assert.Single(r.Pen.OptionWrites);
        Assert.True(write.Enabled);
        Assert.Equal(new[] { "Jar 1" }, write.Groups[Jars]);
    }

    [Fact] // [EDGE-cue-gates-try-effects-15]
    public void Stop_RemovesAllTemporary_IncludingGate()
    {
        var r = new Rig();
        var id = r.Add(C(Set(Dj, Shows1, "Finale")));
        r.Applier.Apply(r.Queue, id);
        Assert.Equal(new[] { "Jar 1" }, r.Pen.Mods[Dj]!.Selected[Jars]);
        r.Applier.Restore(_ => false);
        Assert.Empty(r.Pen.TemporaryMods);
        Assert.Equal(new[] { "Off" }, r.Pen.Mods[Dj]!.Selected[Jars]);
    }

    [Fact] // [EDGE-cue-gates-try-effects-16]
    public void ApplyNow_WritesGate()
    {
        // Apply now goes through the same CueApplier.Apply as a song switch
        var engine = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Playback", "PlaybackEngine.cs"));
        int now = Needle.At(engine, "public ApplyNowResult ApplyCueNow(Guid entryId)");
        Assert.True(Needle.At(engine, "var r = cues.Apply(queue, entryId, song, RerunReady);", now) > now);
        var r = new Rig();
        r.Add(Cue.Empty);
        var id = r.Add(C(Set(Dj, Shows1, "Finale")));
        r.Applier.Apply(r.Queue, id);
        Assert.Equal(new[] { "Jar 1" }, Assert.Single(r.Pen.OptionWrites).Groups[Jars]);
    }

    [Fact] // [EDGE-cue-gates-try-effects-17]
    public void OldQueueData_GetsGates_DataUnchanged()
    {
        var r = new Rig();
        var data = new List<QueueItemData>
        {
            new() { ModDirectory = "Muzik", GroupName = "Songs", OptionName = "a", Cue = [new CueItemData { ModDirectory = Dj, GroupName = Shows1, Options = ["Finale"] }] },
        };
        r.Queue.Replace(data, null);
        string before = Newtonsoft.Json.JsonConvert.SerializeObject(r.Queue.ToData());
        r.Applier.Apply(r.Queue, r.Queue.Entries[0].EntryId);
        Assert.Equal(new[] { "Jar 1" }, Assert.Single(r.Pen.OptionWrites).Groups[Jars]);
        Assert.Equal(before, Newtonsoft.Json.JsonConvert.SerializeObject(r.Queue.ToData()));   // the gate is never stored in the cue
    }

    [Fact] // [AC-cue-gates-try-effects-4]
    public void Apply_GateCantBeSet_Warns()
    {
        var r = new Rig(Mod(jarsRole: CueRole.LeaveAlone));
        var id = r.Add(C(Set(Dj, Shows1, "Finale")));
        var result = r.Applier.Apply(r.Queue, id);
        Assert.False(Assert.Single(r.Pen.OptionWrites).Groups.ContainsKey(Jars));
        Assert.Contains(result.Warnings, w => w.Contains(Jars, StringComparison.Ordinal) && w.Contains(Shows1, StringComparison.Ordinal));
        var skip = Assert.Single(result.Skipped, s => s.Kind == CueSkipKind.Companion);
        Assert.Equal(CompanionProblem.LeftAlone, skip.CompanionProblem);
    }
}
