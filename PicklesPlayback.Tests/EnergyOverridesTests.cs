using Newtonsoft.Json;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

public class EnergyOverridesTests
{
    [Fact] // [AC-energy-score-6] [EDGE-energy-score-32] [EDGE-energy-score-24]
    public void SongNameParser_EnergyCases()
    {
        var p = SongNameParser.Parse("Song - Artist [E7] (128 BPM) [8A Am] (00:03:45)");
        Assert.Equal("Song - Artist", p.Base);
        Assert.Equal(7, p.Energy);
        Assert.Equal(128, p.Bpm);
        Assert.Equal("8A", p.CamelotCode);
        Assert.Equal(TimeSpan.FromSeconds(225), p.Length);
        Assert.Equal(10, SongNameParser.Parse("Song [E10]").Energy);
        Assert.Equal("Song", SongNameParser.Parse("Song [E10]").Base);
        Assert.Null(SongNameParser.Parse("Song [E10]").CamelotCode); // never a key
        Assert.Equal(3, SongNameParser.Parse("Song [e3] (00:01:00)").Energy);
        Assert.Equal(4, SongNameParser.Parse("Song [E4] [8A]").Energy);
        // "[E]" stays a key, as before (#5).
        var e = SongNameParser.Parse("Song [E]");
        Assert.Null(e.Energy);
        Assert.NotNull(e.CamelotCode);
        // Same parse as before for a name without a tag.
        var old = SongNameParser.Parse("Song - Artist (128 BPM) [8A Am] (00:03:45)");
        Assert.Equal(p with { Energy = null, Segments = old.Segments }, old);
    }

    [Theory] // [EDGE-energy-score-8] [EDGE-energy-score-9] [EDGE-energy-score-24]
    [InlineData("[E7] Song [Remix] (128 BPM)", "[E7] Song [Remix]")]
    [InlineData("Song [E7] [Remix]", "Song [E7] [Remix]")]
    [InlineData("Song [E0]", "Song [E0]")]
    [InlineData("Song [E11]", "Song [E11]")]
    [InlineData("Song [E07]", "Song [E07]")]
    [InlineData("Song [E 7]", "Song [E 7]")]
    [InlineData("Song [Energy] (120 BPM)", "Song [Energy]")]
    public void SongNameParser_EnergyNotAtPosition_OrMalformed(string name, string expectedBase)
    {
        var p = SongNameParser.Parse(name);
        Assert.Null(p.Energy);
        Assert.Equal(expectedBase, p.Base);
    }

    private static SongLibrary LibWith(params string[] names) => Lib(Mod("M", G("M", "P", [OffOpt(), .. names.Select(n => S(n))])));

    [Fact] // [AC-energy-score-10] [EDGE-energy-score-35]
    public void Resolve_FindsSongAfterTagAddedOrChanged()
    {
        var saved = new SongKey("M", "P", "Song (120 BPM) (00:03:00)");
        foreach (var renamed in new[] { "Song [E5] (120 BPM) (00:03:00)", "Song [E9] (121 BPM) [8A Am] (00:03:00)" })
        {
            var (song, to) = LibWith(renamed, "Other").Resolve(saved);
            Assert.NotNull(song);
            Assert.Equal(renamed, to!.OptionName);
        }
        // Ambiguous bases stay unresolved, as today.
        Assert.Null(LibWith("Song [E5] (00:01:00)", "Song [E6] (00:02:00)").Resolve(saved).Song);
    }

    [Fact] // [AC-energy-score-8] [EDGE-energy-score-25] [EDGE-energy-score-31]
    public void EnergyOverrides_KeyedByParsedBase()
    {
        var ov = EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "Song", Energy = 2 }]);
        var lib = LibWith("Song [E9] (120 BPM)", "Song (00:01:00)", "Plain [E6]", "Untagged");
        Assert.All(lib.Songs.Where(s => s.Parsed.Base == "Song"), s => Assert.Equal(2, ov.EnergyOf(s)));
        Assert.Equal(6, ov.EnergyOf(lib.Songs.Single(s => s.Parsed.Base == "Plain")));
        Assert.Null(ov.EnergyOf(lib.Songs.Single(s => s.Parsed.Base == "Untagged")));
        Assert.Null(ov.OverrideOf("M", "Other group", "Song"));
        Assert.Null(ov.OverrideOf("M", "P", "song")); // ordinal
        Assert.Equal(1, ov.Count);
    }

    [Fact] // [AC-energy-score-4] [AC-energy-score-10] [EDGE-energy-score-25]
    public void Rerank_SavedQueueKeyAndOverrideSurvive()
    {
        var ov = EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "Song", Energy = 4 }]);
        var hand = new SongKey("M", "P", "[E7] Hand [Remix] (128 BPM)");
        // The three re-rank cases: tag replaced at its place, tag appended, hand-placed tag kept.
        var cases = new[] { ("Song [E9] (121 BPM)", "Song [E3] (121 BPM)"), ("Song (121 BPM)", "Song [E6] (121 BPM)") };
        foreach (var (before, after) in cases)
        {
            Assert.Equal(SongNameParser.BaseName(before), SongNameParser.BaseName(after));
            var lib = LibWith(after, hand.OptionName);
            var (song, _) = lib.Resolve(new SongKey("M", "P", before));
            Assert.NotNull(song);
            Assert.Equal(4, ov.EnergyOf(song!));
        }
        Assert.NotNull(LibWith(hand.OptionName).Resolve(hand).Song);
    }

    [Fact] // [AC-energy-score-8] [EDGE-energy-score-27]
    public void Configuration_EnergyOverrides_ClampAndLoad()
    {
        var c = JsonConvert.DeserializeObject<Configuration>(
            """{"Version":1,"EnergyOverrides":[null,{"ModDirectory":"M","GroupName":"P","BaseName":"A","Energy":3},""" +
            """{"ModDirectory":"M","GroupName":"P","BaseName":"A","Energy":8},{"ModDirectory":"M","GroupName":"P","BaseName":"B","Energy":11},""" +
            """{"ModDirectory":"","GroupName":"P","BaseName":"C","Energy":5}]}""")!;
        c.Clamp();
        var o = Assert.Single(c.EnergyOverrides);
        Assert.Equal(8, o.Energy); // last one wins
        var older = JsonConvert.DeserializeObject<Configuration>("""{"Version":1,"SwitchDelaySeconds":2.0}""")!;
        older.Clamp();
        Assert.Empty(older.EnergyOverrides);
        var nulled = new Configuration { EnergyOverrides = null! };
        nulled.Clamp();
        Assert.Empty(nulled.EnergyOverrides);
    }

    private static List<SongKey> Keys(ControllerRig r, params string[] options) => options.Select(r.Key).ToList();

    [Fact] // [AC-energy-score-8] [EDGE-energy-score-26] [EDGE-energy-score-34]
    public void Controller_SetEnergyOverride_ApplyClearCapNoop()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)", "b (00:01:00)");
        r.Update();
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "a (00:01:00)"), 7));
        r.Update();
        Assert.Equal("a", Assert.Single(r.Config.EnergyOverrides).BaseName);
        var row = r.Snap.Queue.First(q => q.Key.OptionName == "a (00:01:00)");
        Assert.Equal(7, row.Energy);
        Assert.True(row.EnergyOverridden);
        Assert.Equal(7, r.Snap.Energies.EnergyOf(r.Snap.Library.Get(r.Key("a (00:01:00)"))!));

        // Same value again, clearing a missing one, or an out-of-range value: nothing changes.
        var before = r.Snap.Energy;
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "a (00:01:00)"), 7));
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "b (00:01:00)"), null));
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "b (00:01:00)"), 11));
        r.Update();
        Assert.Same(before, r.Snap.Energy);
        Assert.Single(r.Config.EnergyOverrides);

        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "a (00:01:00)"), null));
        r.Update();
        Assert.Empty(r.Config.EnergyOverrides);
        Assert.False(r.Snap.Queue.First().EnergyOverridden);

        // At the cap: a new song is refused, an existing one can still change.
        for (int i = 0; i < Configuration.MaxEnergyOverrides - 1; i++)
            r.Config.EnergyOverrides.Add(new EnergyOverrideData { ModDirectory = "X", GroupName = "G", BaseName = "s" + i, Energy = 5 });
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "a (00:01:00)"), 3));
        r.Update();
        Assert.Equal(Configuration.MaxEnergyOverrides, r.Config.EnergyOverrides.Count);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int savesAtCap = r.Saves;
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "b (00:01:00)"), 3));
        r.Update();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        Assert.Equal(savesAtCap, r.Saves); // refused: nothing written
        Assert.Equal(Messages.TooManyEnergyOverrides(Configuration.MaxEnergyOverrides, 1), r.Snap.EditMessage);
        Assert.Contains("Clear at least 1 first", r.Snap.EditMessage);
        Assert.Equal(Configuration.MaxEnergyOverrides, r.Config.EnergyOverrides.Count);
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "a (00:01:00)"), 9));
        r.Update();
        Assert.Equal(9, r.Config.EnergyOverrides.Single(o => o.BaseName == "a").Energy);
    }

    [Fact] // [AC-energy-score-8] [EDGE-energy-score-33]
    public void Controller_EnergyOverride_ThrottledSave()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;
        for (int i = 1; i <= 6; i++)
        {
            r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "a (00:01:00)"), i));
            r.Update();
        }
        Assert.Equal(saves + 1, r.Saves);
        r.Controller.FlushConfig(); // unload writes the pending change
        Assert.Equal(saves + 2, r.Saves);
        Assert.Equal(6, r.Config.EnergyOverrides.Single().Energy);
        // A clear with nothing set writes nothing.
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int settled = r.Saves;
        r.Controller.Post(new Edit.SetEnergyOverride(Keys(r, "b (00:01:00)"), null));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        Assert.Equal(settled, r.Saves);
    }

    private static readonly SongLibrary Tagged = LibWith("One [E1] (100 BPM)", "Five [E5]", "Nine [E9]", "None (00:01:00)");

    [Fact] // [AC-energy-score-7] [EDGE-energy-score-28]
    public void LibraryFilter_EnergyBounds()
    {
        string[] Names(int? min, int? max, EnergyOverrides? ov = null) =>
            (LibraryFilter.None with { EnergyMin = min, EnergyMax = max }).Apply(Tagged.Songs, ov).Select(s => s.Parsed.Base).ToArray();
        Assert.Equal(new[] { "Five", "Nine" }, Names(5, null));
        Assert.Equal(new[] { "One", "Five" }, Names(null, 5));
        Assert.Empty(Names(8, 3)); // min > max matches nothing
        Assert.DoesNotContain("None", Names(1, 10)); // no energy: hidden while the filter is on
        Assert.True((LibraryFilter.None with { EnergyMin = 1 }).IsActive);
        var ov = EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "None", Energy = 6 },
                                       new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "Nine", Energy = 2 }]);
        Assert.Equal(new[] { "Five", "None" }, Names(5, 7, ov));
        Assert.Equal(4, LibraryFilter.None.Apply(Tagged.Songs).Count());
    }

    [Fact] // [AC-energy-score-7] [EDGE-energy-score-29]
    public void SongSorter_Energy_MissingLast_UsesOverride()
    {
        string[] Sorted(bool desc, EnergyOverrides? ov = null) =>
            SongSorter.Sort(Tagged.Songs, SongSort.Energy, desc, ov).Select(s => s.Parsed.Base).ToArray();
        Assert.Equal(new[] { "One", "Five", "Nine", "None" }, Sorted(false));
        Assert.Equal(new[] { "Nine", "Five", "One", "None" }, Sorted(true));
        var ov = EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "Nine", Energy = 3 }]);
        Assert.Equal(new[] { "One", "Nine", "Five", "None" }, Sorted(false, ov));
    }

    [Fact] // [AC-energy-score-7] [EDGE-energy-score-29]
    public void QueueModel_SortBy_Energy_UsesOverrides()
    {
        var q = new QueueModel();
        q.Replace(new[] { "None", "Nine [E9]", "One [E1]", "Five [E5]" }.Select(n => new SongKey("M", "P", n)).ToList());
        Assert.True(q.SortBy(SongSort.Energy, false));
        Assert.Equal(new[] { "One [E1]", "Five [E5]", "Nine [E9]", "None" }, q.Entries.Select(e => e.Key.OptionName));
        var ov = EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "None", Energy = 2 }]);
        Assert.True(q.SortBy(SongSort.Energy, true, ov));
        Assert.Equal(new[] { "Nine [E9]", "Five [E5]", "None", "One [E1]" }, q.Entries.Select(e => e.Key.OptionName));
    }
}
