using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Jar gates in words: the queue line's tooltip and the Dances &amp; VFX panel's VFX rows.</summary>
public class JarGateTextTests
{
    private const string Dj = "DJ";
    private const string Jars = "v6 Event Jars";
    private const string Shows1 = "v6 Jar 1 - New Year's";
    private const string Shows2 = "v6 Jar 2 - Spring";

    private static CueGuiRig Rig(CueMod mod, params Cue?[] cues)
    {
        var r = new CueGuiRig(cues) { Catalog = Catalog(Pickles(), Mixed(), mod) };
        r.Live = Initial(r.Catalog, ("Pickles", On(("Dances", new[] { "NoiraXIV: Maitake" }))),
                         (Dj, On((Jars, new[] { "Off" }), (Shows1, new[] { "Pre-show" }))));
        return r;
    }

    [Fact] // [AC-cue-gates-try-effects-4]
    public void QueueLine_TooltipSaysAlsoSetsJar()
    {
        var cue = C(Set(Dj, Shows1, "Finale"));
        var cat = Catalog(JarGateFoldTests.Mod());
        var line = Assert.Single(CueText.Lines(cue, cat, null));
        Assert.False(line.Warn);
        Assert.Contains(string.Format(Strings.Cue.CompanionTipFmt, Jars, "Jar 1"), line.Tooltip);
        Assert.Equal("also sets v6 Event Jars: Jar 1", string.Format(Strings.Cue.CompanionTipFmt, Jars, "Jar 1"));
        // the cue sets Event Jars itself: no "also sets"
        Assert.DoesNotContain("also sets", Assert.Single(CueText.Lines(C(Set(Dj, Shows1, "Finale"), Set(Dj, Jars, "Off")), cat, null)).Tooltip);
    }

    [Fact] // [AC-cue-gates-try-effects-4][EDGE-cue-gates-try-effects-12]
    public void QueueLine_GateCantBeSet_Warns()
    {
        var line = Assert.Single(CueText.Lines(C(Set(Dj, Shows1, "Finale")), Catalog(JarGateFoldTests.Mod(jarsRole: CueRole.LeaveAlone)), null));
        Assert.True(line.Warn);
        Assert.Contains(string.Format(Strings.Cue.CompanionMissingFmt, Jars, "Jar 1", Strings.Cue.ProblemLeftAlone), line.Tooltip);
    }

    [Fact] // [AC-cue-gates-try-effects-4]
    public void Panel_JarRow_NeededBy_CountsAsChanged()
    {
        var r = Rig(JarGateFoldTests.Mod(), C(Set(Dj, Shows1, "Finale")));
        r.Queue.SelectOnly(r.Id(0));
        var rows = r.Panel.VfxRows(r.Snap());
        var jar = rows.Single(x => x.Group.Name == Jars);
        Assert.Equal(Shows1, jar.NeededBy);
        Assert.Equal("Jar 1 (needed by v6 Jar 1 - New Year's)", jar.Shown);
        Assert.False(jar.SetHere);   // the cue doesn't hold it: no ✕ to clear it
        Assert.True(jar.On);
        Assert.Contains(CuePanelViewModel.Filter(rows, VfxChip.Changed), x => x.Group.Name == Jars);
        Assert.Contains("else if (row.NeededBy != null) ImGui.TextColored(p.AccentBright, Strings.Cue.NeededTag);",
                        System.IO.File.ReadAllText(System.IO.Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "CuePanel.cs")));
    }

    [Fact] // [EDGE-cue-gates-try-effects-18]
    public void Panel_SeveralTargets_NeededByOrMixed()
    {
        // two songs whose shows need the same jar: one value, needed
        var same = Rig(JarGateFoldTests.Mod(), C(Set(Dj, Shows1, "Finale")), C(Set(Dj, Shows1, "Pre-show")));
        same.Queue.Click(same.Rows, same.Id(0), false, false);
        same.Queue.Click(same.Rows, same.Id(1), false, true);
        var row = same.Panel.VfxRows(same.Snap()).Single(x => x.Group.Name == Jars);
        Assert.Equal(Shows1, row.NeededBy);
        Assert.False(row.Mixed);

        // one song needs Jar 1, the other Jar 2: mixed
        var diff = Rig(JarGateFoldTests.Mod(), C(Set(Dj, Shows1, "Finale")), C(Set(Dj, Shows2, "Opening")));
        diff.Queue.Click(diff.Rows, diff.Id(0), false, false);
        diff.Queue.Click(diff.Rows, diff.Id(1), false, true);
        var mixed = diff.Panel.VfxRows(diff.Snap()).Single(x => x.Group.Name == Jars);
        Assert.True(mixed.Mixed);
        Assert.Null(mixed.NeededBy);
        Assert.Equal(Strings.Cue.Mixed, mixed.Shown);
    }

    [Fact] // [AC-cue-gates-try-effects-4]
    public void VfxOn_CountsTheJar()
    {
        var cat = Catalog(JarGateFoldTests.Mod());
        var before = Initial(cat, (Dj, On((Jars, new[] { "Off" }), (Shows1, new[] { "Pre-show" }))));
        var after = Initial(cat, (Dj, On((Jars, new[] { "Jar 1" }), (Shows1, new[] { "Pre-show" }))));
        Assert.Equal(CueText.VfxOn(cat, before) + 1, CueText.VfxOn(cat, after));
    }
}
