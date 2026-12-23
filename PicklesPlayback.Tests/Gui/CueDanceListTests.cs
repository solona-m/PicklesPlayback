using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The Dance tab's flat list of every installed dance (docs/design/installed-dances.md).</summary>
public class CueDanceListTests
{
    private static readonly ModStamp Stamp = new(1, 1, 1, 0, 0, 0, 0);

    private static IndexedMod Installed(string dir, string name, params IndexedDanceGroup[] groups) => new(dir, name, Stamp, groups);

    /// <summary>Two installed mods not ticked: Solo (Single, no Off) and Bundle (Multi), plus Pickles, ticked and installed.</summary>
    private static readonly IReadOnlyList<IndexedMod> Index =
    [
        Installed("Solo", "Solo Dances by Ann", new IndexedDanceGroup("Dance", GroupType.Single, false, ["[Ann] Wave", "Twirl"])),
        Installed("Bundle", "Bundle", new IndexedDanceGroup("Extras", GroupType.Multi, true, ["Clap"])),
        Installed("Pickles", "DJ Pickles Base Mod Pack", new IndexedDanceGroup("Dances", GroupType.Single, false, ["Stale"])),
    ];

    private static ControllerSnapshot Snap(CueGuiRig r, IReadOnlyList<IndexedMod>? index = null, DanceIndexState state = DanceIndexState.Ready,
                                           IReadOnlyList<DanceKey>? recent = null, bool emptyCatalog = false) =>
        r.Snap(emptyCatalog) with { Cue = r.View(emptyCatalog) with { InstalledDances = index ?? Index, IndexState = state, Recent = recent } };

    private static List<DanceRow> Dances(IEnumerable<DanceRow> rows) => rows.Where(x => x.Kind != DanceRowKind.Heading).ToList();

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), file)).Replace("\r\n", "\n");

    [Fact] // [AC-cue-all-dances-9][EDGE-cue-all-dances-28]
    public void Source_DanceIndexFilesNeverReferencePenumbraWrites()
    {
        foreach (var f in new[] { "Library/DanceIndex.cs", "Library/DanceIndexFile.cs", "Library/DanceIndexStore.cs", "Playback/PanelDances.cs" })
        {
            var src = Src(f);
            foreach (var call in new[] { "SetOptions", "TrySetMod", "TrySetModSetting", "SetTemporary", "Redraw", "IPenumbraService" })
                Assert.DoesNotContain(call, src);
        }
    }

    [Fact] // [AC-cue-all-dances-1]
    public void Rows_CatalogPlusInstalledIndex_OneRowPerDance_SourceShowsNoOff()
    {
        var r = new CueGuiRig();
        var rows = Dances(r.Panel.DanceRows(Snap(r)));
        Assert.Equal(rows.Count, rows.Select(x => (x.Key, x.Kind)).Distinct().Count());
        var wave = rows.Single(x => x.Key == new DanceKey("Solo", "Dance", "[Ann] Wave"));
        Assert.Equal(("Ann", "Wave"), (wave.Creator, wave.Short));
        Assert.Null(wave.Group);
        Assert.Equal("Solo Dances by Ann › Dance · no Off option", wave.Source);
        Assert.Contains("drag one onto a song", wave.Tip);
        var clap = rows.Single(x => x.Key.Mod == "Bundle");
        Assert.DoesNotContain("no Off option", clap.Source);
        Assert.Equal(GroupType.Multi, clap.Type);
        Assert.Contains(rows, x => x.Key.Mod == "Mixed");   // the ticked mods' dances too
    }

    [Fact] // [EDGE-cue-all-dances-12]
    public void CatalogWinsOverIndex_LeaveAloneHidden_TickedReadUsesCatalog()
    {
        var r = new CueGuiRig();
        var rows = Dances(r.Panel.DanceRows(Snap(r)));
        Assert.DoesNotContain(rows, x => x.Key.Option == "Stale");   // Pickles is read: its catalog groups win
        Assert.Contains(rows, x => x.Key == new DanceKey("Pickles", "Dances", "PA: Run It Down") && x.Group != null);
        Assert.DoesNotContain(rows, x => x.Key.Group is "Flamethrower" or "Required to Play Music");   // VFX and Leave alone aren't dances

        // A group the DJ set to Dance in Settings is listed; one set to Leave alone isn't.
        var poses = new CueMod("Poses", "Pose pack", false, new[]
        {
            Group("Poses", "Sits", CueRole.Dance, GroupType.Single, Dance("Sit A"), Dance("Sit B")),
            Group("Poses", "Waves", CueRole.LeaveAlone, GroupType.Single, Dance("Wave A"), Dance("Wave B")),
        });
        var catalog = Catalog(Pickles(), Mixed(), poses);
        var withOverrides = Dances(new CueGuiRig().Panel.DanceRows(Snap(r) with { Cue = Snap(r).Cues with { Catalog = catalog } }));
        Assert.Contains(withOverrides, x => x.Key.Option == "Sit A");
        Assert.DoesNotContain(withOverrides, x => x.Key.Option == "Wave A");

        // A mod ticked but not read yet (not in the catalog) is listed from the index.
        var unread = Dances(new CueGuiRig().Panel.DanceRows(Snap(r, Index.Append(Installed("Ticked", "Ticked mod",
            new IndexedDanceGroup("Dance", GroupType.Single, false, ["Hop", "Skip"]))).ToList())));
        Assert.Contains(unread, x => x.Key == new DanceKey("Ticked", "Dance", "Hop") && x.Group == null);
    }

    [Fact] // [AC-cue-all-dances-6][EDGE-cue-all-dances-24]
    public void Search_MatchesNameCreatorOrMod_NoMatchText_WhitespaceIgnored()
    {
        var r = new CueGuiRig();
        r.Panel.Search = "ann";
        Assert.Equal(new[] { "[Ann] Wave", "Twirl" }.Order(), Dances(r.Panel.DanceRows(Snap(r))).Select(x => x.Key.Option).Order());   // creator, and mod name
        r.Panel.Search = "  twirl ";
        Assert.Equal(new[] { "Twirl" }, Dances(r.Panel.DanceRows(Snap(r))).Select(x => x.Key.Option));
        r.Panel.Search = "zzz";
        Assert.Empty(r.Panel.DanceRows(Snap(r)));
        Assert.Contains("vm.Search.Trim().Length > 0 ? Strings.Cue.NoMatches : Strings.Cue.NoDancesFound", Src("Gui/CuePanel.cs"));
    }

    [Fact] // [AC-cue-all-dances-7][EDGE-cue-all-dances-19]
    public void Order_RecentByRank_ThenAZ_OffRowsLast_HeadingsOnlyWhenRecent()
    {
        var r = new CueGuiRig();
        var plain = r.Panel.DanceRows(Snap(r));
        Assert.DoesNotContain(plain, x => x.Short == Strings.Cue.RecentHeading || x.Short == Strings.Cue.AllDancesHeading);
        var shorts = Dances(plain).Where(x => x.Kind == DanceRowKind.Dance).Select(x => x.Short).ToList();
        Assert.Equal(shorts.Order(StringComparer.CurrentCultureIgnoreCase), shorts);
        var all = Dances(plain);
        int firstOff = all.FindIndex(x => x.Kind == DanceRowKind.Off);
        Assert.True(firstOff < 0 || all.Skip(firstOff).All(x => x.Kind == DanceRowKind.Off));

        var r2 = new CueGuiRig();
        var recent = new[] { new DanceKey("Solo", "Dance", "Twirl"), new DanceKey("Bundle", "Extras", "Clap") };
        var rows = r2.Panel.DanceRows(Snap(r2, recent: recent));
        Assert.Equal(Strings.Cue.RecentHeading, rows[0].Short);
        Assert.Equal(new[] { "Twirl", "Clap" }, rows.Skip(1).Take(2).Select(x => x.Key.Option));
        Assert.Equal(Strings.Cue.AllDancesHeading, rows[3].Short);
        int off = rows.ToList().FindIndex(x => x.Short == Strings.Cue.TurnOffHeading && x.Kind == DanceRowKind.Heading);
        Assert.True(off < 0 || rows.Skip(off + 1).All(x => x.Kind == DanceRowKind.Off));
    }

    [Fact] // [AC-cue-all-dances-8][EDGE-cue-all-dances-21]
    public void Order_FrozenAcrossChanges_NewRowsAppended_ResortsOnExpandSearchOrTarget_SelectionUpdatesAtOnce()
    {
        var r = new CueGuiRig();
        r.Panel.Expand();
        var first = r.Panel.DanceRows(Snap(r)).Select(x => (x.Key, x.Kind)).ToList();
        // A pick becomes recently used and the index grows: the existing order stays, the new row goes last in its section.
        r.Version++;
        r.SetCue(0, C(Set("Solo", "Dance", "Twirl")));   // the next song, which the panel edits
        var grown = Index.Append(Installed("Zed", "Aardvark", new IndexedDanceGroup("Moves", GroupType.Single, false, ["Aa first", "Ab second"]))).ToList();
        var recent = new[] { new DanceKey("Solo", "Dance", "Twirl") };
        var after = r.Panel.DanceRows(Snap(r, grown, recent: recent));
        var keys = after.Select(x => (x.Key, x.Kind)).ToList();
        Assert.Equal(first, keys.Where(first.Contains));   // same relative order
        int lastDance = keys.FindLastIndex(k => k.Kind == DanceRowKind.Dance);
        Assert.Equal("Ab second", keys[lastDance].Key.Option);   // appended, A–Z among the new ones
        Assert.True(after.Single(x => x.Key.Option == "Twirl").Selected);   // the selection shows at once
        // A search change starts a new order: Twirl is now recently used, first.
        r.Panel.Search = "t";
        r.Panel.DanceRows(Snap(r, grown, recent: recent));   // drawn with the search typed
        r.Panel.Search = "";
        var resorted = r.Panel.DanceRows(Snap(r, grown, recent: recent));
        Assert.Equal(Strings.Cue.RecentHeading, resorted[0].Short);
        Assert.Equal("Twirl", resorted[1].Key.Option);
        // So does closing and opening the panel, and other songs.
        r.Panel.Collapse();
        r.Panel.Expand();
        Assert.Equal("Twirl", r.Panel.DanceRows(Snap(r, grown, recent: recent))[1].Key.Option);
    }

    [Fact] // [AC-cue-all-dances-8][EDGE-cue-all-dances-21]
    public void Order_NewEpochWhenTargetSongsChange()
    {
        var r = new CueGuiRig();
        r.Panel.Expand();
        r.Queue.SelectOnly(r.Id(1));
        r.Panel.DanceRows(Snap(r));
        var recent = new[] { new DanceKey("Solo", "Dance", "Twirl") };
        r.Version++;
        Assert.NotEqual("Twirl", r.Panel.DanceRows(Snap(r, recent: recent))[1].Key.Option);   // same songs: no reorder
        r.Queue.SelectOnly(r.Id(2));
        var rows = r.Panel.DanceRows(Snap(r, recent: recent));
        Assert.Equal(Strings.Cue.RecentHeading, rows[0].Short);
        Assert.Equal("Twirl", rows[1].Key.Option);
    }

    [Fact] // [AC-cue-all-dances-8][EDGE-cue-all-dances-21]
    public void Source_RowIdsPushedByDanceKey()
    {
        var src = Src("Gui/CuePanel.cs");
        Assert.Contains("ImGui.PushID(row.Id);", src);
        var a = new DanceRow(new DanceKey("m", "g", "o"), DanceRowKind.Dance, "o", null, "", "", GroupType.Single, null, false, false, null);
        Assert.Equal(a.Id, (a with { Selected = true, Short = "x" }).Id);
        Assert.NotEqual(a.Id, (a with { Key = new DanceKey("m", "g", "p") }).Id);
    }

    [Fact] // [AC-cue-all-dances-11][EDGE-cue-all-dances-25]
    public void PickRowAndDropSingleDance_PostPickDanceReplace_IndexMultiNotReplace_VfxDropStillEditCue()
    {
        var r = new CueGuiRig();
        r.Queue.SelectOnly(r.Id(1));
        var s = Snap(r);
        var rows = Dances(r.Panel.DanceRows(s));
        r.Panel.PickRow(s, rows.Single(x => x.Key.Option == "Twirl"));
        var pick = Assert.IsType<EditCommand.PickDance>(r.Edits[^1]);
        Assert.Equal(new[] { r.Id(1) }, pick.EntryIds);
        Assert.Equal(("Solo", "Dance", true), (pick.Change.Mod, pick.Change.Group, pick.Replace));
        r.Panel.PickRow(s, rows.Single(x => x.Key.Option == "Clap"));
        Assert.False(Assert.IsType<EditCommand.PickDance>(r.Edits[^1]).Replace);   // an index Multi group adds
        Assert.True(Assert.IsType<EditCommand.PickDance>(r.Edits[^1]).AddToCurrent);
        // Drag and drop: a pick too.
        r.Panel.BeginDrag(rows.Single(x => x.Key.Option == "Twirl"));
        r.Panel.Drop(s, r.Id(3));
        var dropped = Assert.IsType<EditCommand.PickDance>(r.Edits[^1]);
        Assert.True(dropped.Replace);
        Assert.Equal(new[] { r.Id(3) }, dropped.EntryIds);
        // VFX drag: as before.
        var flame = r.Catalog.Find("Pickles", "Flamethrower")!;
        r.Panel.BeginDrag(flame, new[] { "Red" });
        r.Panel.Drop(s, r.Id(2));
        Assert.IsType<CueEdit.Set>(r.LastEdit.Edit);
    }

    [Fact] // [EDGE-cue-all-dances-18]
    public void CatalogMultiCheckbox_PostsOneToggleDanceWithPerSongValues_UsedOnlyWhenTickedOn()
    {
        var r = new CueGuiRig(null, C(Set("Mixed", "Dance Animations", "Spin")));
        r.Panel.Expand();
        r.Queue.Click(r.Rows, r.Id(0), false, false);
        r.Queue.Click(r.Rows, r.Id(1), true, false);
        r.Edits.Clear();
        var spin = Dances(r.Panel.DanceRows(Snap(r))).Single(x => x.Key.Option == "Spin");
        r.Panel.PickRow(Snap(r), spin);
        var toggle = Assert.IsType<EditCommand.ToggleDance>(Assert.Single(r.Edits));
        Assert.Equal(2, toggle.Edits.Count);
        Assert.Equal(new DanceKey("Mixed", "Dance Animations", "Spin"), toggle.Used);   // mixed, so not selected: ticked on
    }

    [Fact] // [EDGE-cue-all-dances-19]
    public void OffRowPick_PostsEditCueSet()
    {
        var r = new CueGuiRig();
        var idle = new CueMod("Idle", "Idle pack", false, new[] { Group("Idle", "Idle", CueRole.Dance, GroupType.Single, Empty("Off"), Dance("Lean")) });
        var catalog = Catalog(Pickles(), Mixed(), idle);
        var s = Snap(r) with { Cue = Snap(r).Cues with { Catalog = catalog } };
        var off = r.Panel.DanceRows(s).Single(x => x.Kind == DanceRowKind.Off && x.Key.Mod == "Idle");
        Assert.Equal(Strings.Cue.OffValue, off.Short);
        r.Panel.PickRow(s, off);
        Assert.Equal(new[] { "Off" }, Assert.IsType<CueEdit.Set>(r.LastEdit.Edit).Change.Options);
    }

    [Fact] // [EDGE-cue-all-dances-23]
    public void MixedTargets_RowMixedNoSelection_PickPostsToAll()
    {
        var r = new CueGuiRig(C(Set("Solo", "Dance", "Twirl")), null);
        r.Panel.Expand();
        r.Queue.Click(r.Rows, r.Id(0), false, false);
        r.Queue.Click(r.Rows, r.Id(1), true, false);
        var rows = Dances(r.Panel.DanceRows(Snap(r)));
        var twirl = rows.Single(x => x.Key.Option == "Twirl");
        Assert.True(twirl.Mixed);
        Assert.False(twirl.Selected);
        r.Panel.PickRow(Snap(r), twirl);
        Assert.Equal(new[] { r.Id(0), r.Id(1) }, Assert.IsType<EditCommand.PickDance>(r.Edits[^1]).EntryIds);
    }

    [Fact] // [EDGE-cue-all-dances-1]
    public void Expand_PostsWantDanceIndexOnce()
    {
        var r = new CueGuiRig();
        r.Panel.Expand();
        r.Panel.Collapse();
        r.Panel.Expand();
        r.Panel.OpenOn(r.Id(0), CueTab.Dance);
        Assert.Single(r.Edits.OfType<EditCommand.WantDanceIndex>());
        r.Panel.RescanDances();
        Assert.Single(r.Edits.OfType<EditCommand.RescanDances>());
    }

    [Fact] // [EDGE-cue-all-dances-2]
    public void EmptyStates_Looking_NoDancesFound_CatalogEmptyButIndexHasDances_CanEdit()
    {
        var r = new CueGuiRig();
        var looking = Snap(r, Array.Empty<IndexedMod>(), DanceIndexState.Looking, emptyCatalog: true);
        Assert.Equal(DanceListState.Looking, r.Panel.DanceState(looking));
        Assert.False(r.Panel.CanEdit(looking));
        var none = Snap(r, Array.Empty<IndexedMod>(), DanceIndexState.Ready, emptyCatalog: true);
        Assert.Equal(DanceListState.NoDances, r.Panel.DanceState(none));
        var some = Snap(r, Index, DanceIndexState.Ready, emptyCatalog: true);
        Assert.Equal(DanceListState.Rows, r.Panel.DanceState(some));
        Assert.True(r.Panel.CanEdit(some));
        Assert.NotEmpty(r.Panel.DanceRows(some));
        Assert.True(CuePanelViewModel.LookingForDances(Snap(r, Index, DanceIndexState.Looking)));
        var src = Src("Gui/CuePanel.cs");
        Assert.Contains("if (view.Catalog.IsEmpty && vm.DanceState(s) != DanceListState.Rows)", src);
        Assert.Contains("if (looking) DimWrapped(Strings.Cue.LookingForDances);", src);
    }

    [Fact] // [EDGE-cue-all-dances-11]
    public void Source_WholeModHintLineDrawnUnderList()
    {
        var src = Src("Gui/CuePanel.cs");
        Assert.Contains("DimWrapped(Strings.Cue.WholeModHint);", src);   // wraps at the panel edge (it was clipped in game)
        Assert.Contains("ImGui.CalcTextSize(Strings.Cue.WholeModHint, false, wrap)", src);   // and the list leaves room for it
        Assert.True(src.IndexOf("DimWrapped(Strings.Cue.WholeModHint)", StringComparison.Ordinal) > src.IndexOf("clipper.Destroy();", src.IndexOf("##cuedancelist", StringComparison.Ordinal), StringComparison.Ordinal));
    }

    [Fact] // [EDGE-cue-all-dances-22]
    public void Source_DanceListUsesClipper_UniformRowHeight_RefreshButtonCallsRescanDances()
    {
        var src = Src("Gui/CuePanel.cs");
        Assert.Contains("clipper.Begin(rows.Count, rowHeight);", src);
        Assert.Contains("ImGui.SetCursorPosY(top + rowHeight);", src);
        Assert.Contains("if (ImGuiComponents.IconButton(FontAwesomeIcon.Sync)) vm.RescanDances();", src);
    }

    [Fact] // [EDGE-cue-all-dances-22]
    public void Rows_CachedUntilKeyChanges()
    {
        var r = new CueGuiRig();
        var s = Snap(r);
        var a = r.Panel.DanceRows(s);
        Assert.Same(a, r.Panel.DanceRows(s));
        r.Version++;
        Assert.NotSame(a, r.Panel.DanceRows(Snap(r)));
    }

    [Fact] // [AC-cue-all-dances-1] found in game: an old queue's dance from a mod that isn't ticked read as VFX
    public void QueueLine_DanceFromModNotInCatalog_ReadsAsDanceWhenIndexListsIt()
    {
        var cue = new Cue(new[] { new CueChange("Old pack", "Dances", new[] { "Hips" }), new CueChange("Old pack", "Glow", new[] { "On" }) });
        var installed = new[] { DanceIndexFileTests.Mod("Old pack", ("Dances", new[] { "Hips", "Sway" })) };
        var lines = CueText.Lines(cue, CueModCatalog.Empty, null, installed);
        Assert.Equal(new[] { CueLineKind.Dance, CueLineKind.Vfx }, lines.Select(l => l.Kind));
        Assert.Equal(CueLineKind.Vfx, Assert.Single(CueText.Lines(new Cue(new[] { cue.Changes[0] }), CueModCatalog.Empty, null)).Kind);   // no index: as before
    }

    [Fact] // [AC-cue-all-dances-1] review: one Dance rule for the line, its ✕, the tabs and No change
    public void DanceFromModNotInCatalog_LineClearsAndTabsAllTreatItAsDance()
    {
        var solo = new CueChange("Solo", "Dance", new[] { "Twirl" });
        var red = new CueChange("Pickles", "Flamethrower", new[] { "Red" });
        var r = new CueGuiRig(new Cue(new[] { solo, red }));
        var s = Snap(r);
        var cue = r.Rows[0].Cue!;
        Assert.Equal(new[] { CueLineKind.Dance, CueLineKind.Vfx }, CueText.Lines(cue, r.Catalog, null, Index).Select(l => l.Kind));
        Assert.Equal(string.Format(Strings.Cue.DanceTabFmt, "Twirl"), r.Panel.DanceTabText(s));
        Assert.Equal(string.Format(Strings.Cue.VfxTabFmt, 1), r.Panel.VfxTabText(s));
        Assert.False(r.Panel.NoDanceChange(s, out _));

        r.Panel.ClearLine(r.Id(0), CueLineKind.Dance, r.Catalog, cue, Index);   // the Dance line's ✕ takes the dance
        Assert.Equal(new[] { red }, r.LastEdit.Edit.ApplyTo(cue, r.Catalog).Changes);
        r.Panel.ClearLine(r.Id(0), CueLineKind.Vfx, r.Catalog, cue, Index);     // the VFX line's ✕ keeps it
        Assert.Equal(new[] { solo }, r.LastEdit.Edit.ApplyTo(cue, r.Catalog).Changes);
        r.Panel.ClearDances(s);                                                  // No change takes it too
        Assert.Equal(new[] { red }, r.LastEdit.Edit.ApplyTo(cue, r.Catalog).Changes);

        // A ticked mod's own read wins: a group it no longer has isn't a dance, even when the installed list names it.
        var gone = new CueChange("Pickles", "Gone", new[] { "X" });
        var stale = Index.Append(Installed("Pickles", "DJ Pickles Base Mod Pack", new IndexedDanceGroup("Gone", GroupType.Single, false, ["X"]))).ToList();
        Assert.False(PanelDances.IsDance(gone, r.Catalog, stale));
        var r2 = new CueGuiRig(new Cue(new[] { gone }));
        var s2 = Snap(r2, stale);
        Assert.Equal(CueLineKind.Vfx, Assert.Single(CueText.Lines(r2.Rows[0].Cue, r2.Catalog, null, stale)).Kind);
        Assert.True(r2.Panel.NoDanceChange(s2, out _));
        r2.Panel.ClearLine(r2.Id(0), CueLineKind.Dance, r2.Catalog, r2.Rows[0].Cue!, stale);
        Assert.Equal(new[] { gone }, r2.LastEdit.Edit.ApplyTo(r2.Rows[0].Cue!, r2.Catalog).Changes);
    }
}
