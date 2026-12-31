using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests;

/// <summary>Which files of the cued dances need the temporary mod (docs/design/dances-and-vfx.md, "Which dance wins").</summary>
public class DanceOverrideTests
{
    private const string A = "x/a.pap", B = "x/b.pap";

    private static CueOption Opt(string name, string[] paths, bool own = true) =>
        new(name, paths, true) { DanceFiles = own ? paths.ToDictionary(p => p, p => name + "/" + p) : null };

    private static CueMod Mod(string dir, GroupType type, params CueOption[] options) => new(dir, dir, false, [Group(dir, "D", CueRole.Dance, type, options)]);

    private static readonly CueModCatalog Cat = Catalog(
        Mod("Old", GroupType.Single, Opt("smexy", [A, B]), Opt("route", [A], own: false)),
        Mod("New", GroupType.Single, Opt("sway", [A]), Opt("both", [A, B]), Opt("else", ["x/c.pap"])),
        Mod("Idle", GroupType.Multi, Opt("pose", [A])));

    private static List<string> Losses(string rival, bool rivalOn, int own, int other, params CueChange[] cued)
    {
        var live = Initial(Cat, ("Old", On(("D", ["smexy"]))), ("New", On(("D", [rival])) with { Enabled = rivalOn }), ("Idle", On(("D", ["pose"]))));
        return DanceOverride.Losses(cued, Cat, live, d => d == "Old" ? own : other).Select(l => $"{l.Path}={l.Source}").ToList();
    }

    [Fact] // [AC-cued-dance-plays-2][EDGE-cued-dance-plays-6][EDGE-cued-dance-plays-17][EDGE-cued-dance-plays-28]
    public void DanceOverride_PathBelongsToNewestDance()
    {
        var smexy = Set("Old", "D", "smexy");
        Assert.Equal(["x/a.pap=smexy/x/a.pap"], Losses("sway", true, 800, 9999, smexy));                         // only the path it loses
        Assert.Equal(["x/a.pap=smexy/x/a.pap", "x/b.pap=smexy/x/b.pap"], Losses("both", true, 800, 800, smexy));   // equal priority: not known
        Assert.Empty(Losses("sway", true, 9999, 800, smexy));
        Assert.Empty(Losses("sway", false, 800, 9999, smexy));                                                    // the rival is off
        Assert.Empty(Losses("else", true, 800, 9999, smexy));                                                     // its selected option has other files
        Assert.Empty(Losses("sway", true, 800, 9999, Set("New", "D", "sway"), smexy));                            // the newer dance owns the path
        Assert.Equal(["x/b.pap=smexy/x/b.pap"], Losses("both", true, 800, 9999, Set("New", "D", "sway"), smexy));
        Assert.Equal(["x/a.pap="], Losses("sway", true, 800, 9999, Set("Old", "D", "route")));                    // a route's file: nothing to map
        Assert.Empty(Losses("sway", true, 800, 9999, Set("Idle", "D", "pose")));                                  // Multi: never
    }

    [Fact] // [EDGE-cued-dance-plays-17]
    public void MultiIdleGroup_NeverDisplaced()
    {
        var d = PanelDances.Displaces(Set("Old", "D", "smexy"), Cat, DanceIndex.Empty, _ => true);
        Assert.True(d(Set("New", "D", "else")));
        Assert.False(d(Set("Idle", "D", "pose")));
        Assert.False(PanelDances.Displaces(Set("Old", "D", "smexy"), Cat, DanceIndex.Empty, p => p.Contains(A))(Set("New", "D", "else")));
    }
}
