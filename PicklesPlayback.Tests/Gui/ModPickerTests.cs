using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Settings' Song mods and Dances &amp; VFX pickers: searchable dropdowns, Dances &amp; VFX sorted by dance + VFX count.</summary>
public class ModPickerTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    private static string Src(params string[] path) =>
        File.ReadAllText(Path.Combine([PlayEmoteTests.SourceRoot(), .. path])).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int depth = 0;
        for (int i = src.IndexOf('{', start); i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        throw new InvalidOperationException("unbalanced: " + signature);
    }

    /// <summary>Each needle is found after the previous one.</summary>
    private static void InOrder(string text, params string[] needles)
    {
        int at = 0;
        foreach (var n in needles) at = Needle.At(text, n, at) + n.Length;
    }

    private static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

    private static string Window() => Src("Gui", "SettingsWindow.cs");
    private static string Helper() => Method(Window(), "private void DrawModPicker(");
    private static string CueBody() => Method(Window(), "private void DrawCueMods(");

    private static string SongSlice()
    {
        var src = Window();
        int from = Needle.At(src, "Shiny.SectionHeading(p, Strings.Settings.HeadSongMods);");
        return src[from..Needle.At(src, "DrawCueMods(s);", from)];
    }

    private static string Between(string text, string from, string to)
    {
        int a = Needle.At(text, from);
        return text[a..Needle.At(text, to, a)];
    }

    private static string CueDrawer() => Between(CueBody(), "DrawModPicker(\"##cuemods\"", "ImGui.PushID(\"cueticked\")");
    private static string CueList() => Between(CueBody(), "ImGui.PushID(\"cueticked\")", "Wrapped(p.Warn, refused)");
    private static string SongDrawer() => Between(SongSlice(), "DrawModPicker(\"##songmods\"", "ImGui.PushID(\"songchosen\")");
    private static string SongList() => Between(SongSlice(), "ImGui.PushID(\"songchosen\")", "Wrapped(p.Warn, refused)");

    private static CueModChoice C(string dir, int options, bool ticked = false, bool suggested = false, bool missing = false, bool song = false,
                                  string? name = null, int groups = 0)
    {
        var g = new CueGroup(dir, "G", GroupType.Single, CueRole.Dance, false, true, Array.Empty<CueOption>(), null, Array.Empty<string>(), CueRole.Dance);
        return new(dir, name ?? dir, ticked, suggested, missing, song, song ? 30 : 0, 2, Enumerable.Repeat(g, groups).ToList(), options);
    }

    private static SongModChoice S(string dir, int songs, bool selected = false, bool missing = false, string? name = null) =>
        new(dir, name ?? dir, songs, selected, missing);

    private static string[] Dirs(IEnumerable<CueModChoice> c) => c.Select(x => x.Directory).ToArray();
    private static string[] Dirs(IEnumerable<SongModChoice> c) => c.Select(x => x.Directory).ToArray();

    // ---------------------------------------------------------------- the count

    [Fact] // [AC-mod-pickers-1]
    public void ModReader_CueOptionCount_CountsDanceAndVfxOptions()
    {
        CueModCatalogTests.WritePickles(mods);
        CueModCatalogTests.WriteMixed(mods);
        Assert.Equal(7, ModReader.Read(mods.Root, "Pickles", CancellationToken.None).CueOptionCount);
        Assert.Equal(4, ModReader.Read(mods.Root, "Mixed", CancellationToken.None).CueOptionCount);
    }

    [Fact] // [EDGE-mod-pickers-13]
    public void CueOptionCount_SkipsOffNoFileSongAndOneOptionGroups_CountsMultiOnce()
    {
        const string both = """{ "Name": "Both", "Files": { "chara/x/a.pap": "a.pap", "vfx/x/b.avfx": "b.avfx" } }""";
        mods.V4("Count", "Count test",
            Group("Fx", Off(), VfxOption("A"), VfxOption("B")),
            TypedGroup("Mix", "Multi", both, DanceOption("Hips"), PlainOption("Plain")),
            Group("Songs", Off(), SongOption("S", "s.scd"), DanceOption("SongDance")),
            Group("Solo", DanceOption("Only")),
            Group("Plain", PlainOption("A"), PlainOption("B")));
        var r = ModReader.Read(mods.Root, "Count", CancellationToken.None);
        Assert.Equal(4, r.CueOptionCount);
        Assert.Equal(2, r.CueGroupCount);
    }

    [Fact] // [AC-mod-pickers-1]
    public void Controller_CueChoices_CarryCueOptions_SameTickedOrNot()
    {
        using var r = CueControllerTests.PicklesRig(tick: false);
        CueModCatalogTests.WriteMixed(r.Mods);
        r.Pen.List!["Mixed"] = "other dj mod";
        r.Start();
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        Assert.Equal(7, r.Snap.Cues.Choices.Single(c => c.Directory == "Pickles").CueOptions);
        Assert.Equal(4, r.Snap.Cues.Choices.Single(c => c.Directory == "Mixed").CueOptions);

        r.Controller.Post(new Edit.SetCueMods(new[] { "Mixed" }));
        r.Update(3);
        var mixed = r.Snap.Cues.Choices.Single(c => c.Directory == "Mixed");
        Assert.True(mixed.Ticked);
        Assert.Equal(4, mixed.CueOptions);
        Assert.Equal(new[] { "Pickles", "Mixed" }, Dirs(SettingsViewModel.CuePickerOrder(r.Snap.Cues.Choices)));
    }

    [Fact] // [EDGE-mod-pickers-14]
    public void Controller_RoleOverride_DoesNotChangeCount()
    {
        using var r = CueControllerTests.PicklesRig();
        r.Start();
        r.Update(3);
        Assert.Equal(7, r.Snap.Cues.Choices.Single(c => c.Directory == "Pickles").CueOptions);
        r.Controller.Post(new Edit.SetCueRole("Pickles", "Flamethrower", CueRole.LeaveAlone));
        r.Controller.Post(new Edit.SetCueRole("Pickles", "Idle", CueRole.Dance));
        r.Update(3);
        Assert.Equal(CueRole.Dance, r.Snap.Cues.Catalog.Find("Pickles", "Idle")!.Role);
        Assert.Equal(7, r.Snap.Cues.Choices.Single(c => c.Directory == "Pickles").CueOptions);
    }

    [Fact] // [EDGE-mod-pickers-6]
    public void Controller_TickedMissingMod_CountZero_SortsLast_NoteNotFound()
    {
        using var r = CueControllerTests.PicklesRig();
        r.Start();
        r.Update(3);
        r.Controller.Post(new Edit.SetCueMods(new[] { "Pickles", "Gone" }));
        r.Update(3);
        var gone = r.Snap.Cues.Choices.Single(c => c.Directory == "Gone");
        Assert.True(gone.Missing);
        Assert.Equal(0, gone.CueOptions);
        Assert.Equal("Gone", SettingsViewModel.CuePickerOrder(r.Snap.Cues.Choices).Last().Directory);
        Assert.Contains("Gone", Dirs(SettingsViewModel.TickedCueMods(r.Snap.Cues.Choices)));
        Assert.Equal("not found", SettingsViewModel.CueModNote(gone));
        Assert.Equal("not found", SettingsViewModel.CueModNote(gone, withCount: false));
    }

    // ---------------------------------------------------------------- order

    [Fact] // [AC-mod-pickers-1]
    public void CuePickerOrder_MostFirst_ThenName_ThenFolder_ListsEveryChoice()
    {
        var choices = new[]
        {
            C("Low", 1, ticked: true, groups: 1), C("Plain", 5), C("Sugg", 9, suggested: true), C("High", 20), C("Mid", 5, ticked: true, groups: 1),
        };
        var order = SettingsViewModel.CuePickerOrder(choices);
        Assert.Equal(choices.Length, order.Count);
        Assert.Equal(new[] { "High", "Sugg", "Mid", "Plain", "Low" }, Dirs(order));
        Assert.True(Array.IndexOf(Dirs(order), "Plain") < Array.IndexOf(Dirs(order), "Low"));   // unticked high count above ticked low
    }

    [Fact] // [EDGE-mod-pickers-5]
    public void CuePickerOrder_EqualCounts_ByNameThenFolder()
    {
        var choices = new[] { C("d3", 4, name: "beta"), C("d2", 4, name: "Alpha"), C("d1", 4, name: "alpha") };
        // Alpha and alpha tie ignoring case: the folder decides (Ordinal).
        Assert.Equal(new[] { "d1", "d2", "d3" }, Dirs(SettingsViewModel.CuePickerOrder(choices)));
    }

    [Fact] // [EDGE-mod-pickers-4]
    public void CuePickerOrder_SameNameTieByFolder()
    {
        var choices = new[] { C("b", 2, name: "Same"), C("a", 2, name: "Same") };
        Assert.Equal(new[] { "a", "b" }, Dirs(SettingsViewModel.CuePickerOrder(choices)));
        Assert.Equal(new[] { "a", "b" }, Dirs(SettingsViewModel.CuePickerOrder(choices.Reverse().ToArray())));
    }

    [Fact] // [EDGE-mod-pickers-11]
    public void CuePickerOrder_TickingDoesNotReorder()
    {
        var choices = new[] { C("A", 3), C("B", 8, ticked: true, groups: 1), C("C", 3, suggested: true), C("D", 0) };
        var before = Dirs(SettingsViewModel.CuePickerOrder(choices));
        for (int i = 0; i < choices.Length; i++)
        {
            var flipped = choices.Select((c, j) => j == i ? c with { Ticked = !c.Ticked } : c).ToArray();
            Assert.Equal(before, Dirs(SettingsViewModel.CuePickerOrder(flipped)));
        }
    }

    [Fact] // [AC-mod-pickers-5]
    public void TickedCueMods_OnlyTicked_SameOrderAsPicker()
    {
        // Tick order (config order) is Low, High, Mid; count order is High, Mid, Low.
        var choices = new[] { C("Low", 1, ticked: true, groups: 1), C("High", 9, ticked: true, groups: 1), C("Free", 20), C("Mid", 4, ticked: true, groups: 1) };
        var ticked = SettingsViewModel.TickedCueMods(choices);
        Assert.Equal(Dirs(SettingsViewModel.CuePickerOrder(choices).Where(c => c.Ticked)), Dirs(ticked));
        Assert.Equal(new[] { "High", "Mid", "Low" }, Dirs(ticked));
    }

    [Fact] // [AC-mod-pickers-6]
    public void SongPickerOrder_MostSongsThenNameThenFolder()
    {
        var songs = new[] { S("d1", 2, name: "Small"), S("d2", 60, name: "Big"), S("d3", 4, selected: true, name: "Mine"), S("d4", 20, selected: true, name: "Also"), S("d5", 2, name: "Alpha") };
        Assert.Equal(new[] { "Big", "Also", "Mine", "Alpha", "Small" }, SettingsViewModel.SongPickerOrder(songs).Select(m => m.Name));
    }

    [Fact] // [EDGE-mod-pickers-4]
    public void SongPickerOrder_SameNameTieByFolder()
    {
        var songs = new[] { S("b", 5, name: "Same"), S("a", 5, name: "Same") };
        Assert.Equal(new[] { "a", "b" }, Dirs(SettingsViewModel.SongPickerOrder(songs)));
    }

    [Fact] // [EDGE-mod-pickers-12]
    public void SongPickerOrder_TickingDoesNotReorder()
    {
        var songs = new[] { S("a", 3), S("b", 10, selected: true), S("c", 3), S("d", 1, missing: true, selected: true) };
        var before = Dirs(SettingsViewModel.SongPickerOrder(songs));
        for (int i = 0; i < songs.Length; i++)
        {
            var flipped = songs.Select((m, j) => j == i ? m with { Selected = !m.Selected } : m).ToArray();
            Assert.Equal(before, Dirs(SettingsViewModel.SongPickerOrder(flipped)));
        }
    }

    [Fact] // [EDGE-mod-pickers-19]
    public void SongPickerOrder_NotFoundChosenLast()
    {
        var songs = new[] { S("gone", 0, selected: true, missing: true, name: "Gone"), S("one", 1, name: "One"), S("many", 40, selected: true, name: "Many") };
        Assert.Equal("gone", SettingsViewModel.SongPickerOrder(songs).Last().Directory);
        foreach (var slice in new[] { SongDrawer(), SongList() })
            Assert.Contains("m.Missing ? string.Format(Strings.Settings.NotFoundFmt, m.Name)", slice);
        Assert.Contains("DrawCountCell(m.Songs, m.Missing)", SongDrawer());
    }

    // ---------------------------------------------------------------- notes and the count cell

    [Fact] // [AC-mod-pickers-2]
    public void CueModNote_WithAndWithoutCount()
    {
        var plain = C("P", 7);
        var song = C("S", 2, suggested: true, song: true);
        var missing = C("M", 0, ticked: true, missing: true);
        Assert.Equal("dances & VFX: 7", SettingsViewModel.CueModNote(plain));
        Assert.Equal("song mod · 30 songs · dances & VFX: 2 · suggested", SettingsViewModel.CueModNote(song));
        Assert.Equal("", SettingsViewModel.CueModNote(plain, withCount: false));
        Assert.Equal("song mod · 30 songs · suggested", SettingsViewModel.CueModNote(song, withCount: false));
        Assert.Equal("not found", SettingsViewModel.CueModNote(missing));
        Assert.Equal("not found", SettingsViewModel.CueModNote(missing, withCount: false));
        var tickedSong = song with { Ticked = true, Groups = C("S", 2, groups: 1).Groups };
        Assert.Equal("song mod · 30 songs · dances & VFX: 2", SettingsViewModel.CueModNote(tickedSong));   // suggested dropped once ticked
        Assert.Equal("song mod · 30 songs", SettingsViewModel.CueModNote(tickedSong, withCount: false));
    }

    [Fact] // [EDGE-mod-pickers-7]
    public void TickedUnread_BlankCount_NoZeroNote()
    {
        var unread = C("U", 0, ticked: true);
        Assert.Null(SettingsViewModel.CueCountCell(unread));
        Assert.Equal("", SettingsViewModel.CueModNote(unread));
        Assert.DoesNotContain("dances & VFX", SettingsViewModel.CueModNote(unread));
        Assert.DoesNotContain("not found", SettingsViewModel.CueModNote(unread));
        Assert.Equal(new[] { "A", "U" }, Dirs(SettingsViewModel.CuePickerOrder(new[] { unread, C("A", 1) })));

        var read = C("U", 3, ticked: true, groups: 1);
        Assert.Equal(3, SettingsViewModel.CueCountCell(read));
        Assert.Equal("dances & VFX: 3", SettingsViewModel.CueModNote(read));
        Assert.Equal(4, SettingsViewModel.CueCountCell(C("F", 4)));   // unticked found: empty Groups, still counted
        var missing = C("M", 0, ticked: true, missing: true);
        Assert.Equal(0, SettingsViewModel.CueCountCell(missing));
        Assert.Equal("not found", SettingsViewModel.CueModNote(missing));

        Assert.Contains("DrawCountCell(SettingsViewModel.CueCountCell(m), m.Missing)", CueDrawer());
        Assert.Contains("private void DrawCountCell(int? n, bool warn)", Window());
    }

    [Fact] // [AC-mod-pickers-2]
    public void SettingsWindow_CueRows_CountCellFirst_TickedListFullNote()
    {
        var drawer = CueDrawer();
        Assert.True(Needle.At(drawer, "DrawCountCell(SettingsViewModel.CueCountCell(m), m.Missing)") < Needle.At(drawer, "ImGui.Checkbox("));
        Assert.Contains("SettingsViewModel.CueModNote(m, withCount: false)", drawer);
        var body = CueBody();
        int list = Needle.At(body, "foreach (var m in ticked)");
        Assert.True(Needle.At(body, "SettingsViewModel.CueModNote(m)", list) > list);
    }

    [Fact] // [EDGE-mod-pickers-23]
    public void SettingsWindow_CountCellBeforeCheckbox_BothPickers()
    {
        foreach (var drawer in new[] { CueDrawer(), SongDrawer() })
            Assert.True(Needle.At(drawer, "DrawCountCell(") < Needle.At(drawer, "ImGui.Checkbox("));
        var cell = Method(Window(), "private void DrawCountCell(int? n, bool warn)");
        string afterBrace = cell[(cell.IndexOf('{') + 1)..].TrimStart();
        Assert.StartsWith("ImGui.AlignTextToFramePadding();", afterBrace);
        InOrder(cell, "ImGui.AlignTextToFramePadding();", "ImGui.GetCursorPosX()", "ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight()))", "ImGui.SameLine(");
        Assert.Contains("ImGui.TextColored(", cell);
        Assert.Contains("ImGui.CalcTextSize(\"0000\")", cell);
        Assert.Contains("warn ? p.Warn : p.TextDim", cell);   // [EDGE-mod-pickers-6][EDGE-mod-pickers-19] a missing mod's count in Warn
        Assert.Equal(1, Count(cell, "SameLine("));
        Assert.True(Needle.At(cell, "ImGui.TextColored(") < Needle.At(cell, "ImGui.SameLine("));
    }

    // ---------------------------------------------------------------- filters

    [Fact] // [AC-mod-pickers-3]
    public void FilterCueMods_NameOrFolder_IgnoringCase()
    {
        var choices = new[] { C("Pickles", 7, name: "DJ Pickles Base Mod Pack"), C("Mixed", 4, name: "other dj mod") };
        Assert.Equal(new[] { "Pickles" }, Dirs(SettingsViewModel.FilterCueMods(choices, "pick")));
        Assert.Equal(new[] { "Pickles", "Mixed" }, Dirs(SettingsViewModel.FilterCueMods(choices, "DJ")));
        Assert.Same(choices, SettingsViewModel.FilterCueMods(choices, ""));
    }

    [Fact] // [EDGE-mod-pickers-1]
    public void FilterCueMods_NoMatch_Empty()
    {
        Assert.Empty(SettingsViewModel.FilterCueMods(new[] { C("Pickles", 7) }, "zzz"));
        var helper = Helper();
        Assert.Contains("if (rows == 0)", helper);
        Assert.True(Needle.At(helper, "Strings.Settings.NoModMatches") < Needle.At(helper, "ImGui.BeginChild(listId"));
    }

    [Fact] // [EDGE-mod-pickers-2]
    public void Filter_WhitespaceShowsAll_PaddedTrimmed()
    {
        var cues = new[] { C("Pickles", 7), C("Mixed", 4) };
        Assert.Same(cues, SettingsViewModel.FilterCueMods(cues, "   "));
        Assert.Equal(new[] { "Mixed" }, Dirs(SettingsViewModel.FilterCueMods(cues, "  mix  ")));
        var songs = new[] { S("Muzik", 3), S("Other", 4) };
        Assert.Same(songs, SettingsViewModel.FilterSongMods(songs, " \t "));
        Assert.Equal(new[] { "Muzik" }, Dirs(SettingsViewModel.FilterSongMods(songs, " muz ")));
    }

    [Fact] // [EDGE-mod-pickers-3]
    public void Filter_MatchesFolderNotName()
    {
        Assert.Equal(new[] { "SolonaDances" }, Dirs(SettingsViewModel.FilterCueMods(new[] { C("SolonaDances", 3, name: "Pack"), C("x", 1, name: "Other") }, "solona")));
        Assert.Equal(new[] { "SolonaSongs" }, Dirs(SettingsViewModel.FilterSongMods(new[] { S("SolonaSongs", 3, name: "Muzik"), S("y", 1, name: "Other") }, "solona")));
    }

    [Fact] // [AC-mod-pickers-6]
    public void FilterSongMods_NameOrFolder()
    {
        var songs = new[] { S("Muzik", 3, name: "Muzik Mod"), S("dir2", 4, name: "Other Songs") };
        Assert.Equal(new[] { "dir2" }, Dirs(SettingsViewModel.FilterSongMods(songs, "OTHER")));
        Assert.Equal(new[] { "Muzik" }, Dirs(SettingsViewModel.FilterSongMods(songs, "muzik")));
        Assert.Same(songs, SettingsViewModel.FilterSongMods(songs, ""));
    }

    // ---------------------------------------------------------------- the dropdown helper

    [Fact] // [AC-mod-pickers-3][EDGE-mod-pickers-21]
    public void SettingsWindow_ModPicker_HelperOrder()
    {
        InOrder(Helper(),
            "ImGui.SetNextWindowSizeConstraints(",
            "using var disabledScope = ImRaii.Disabled(disabled);",
            "ImGui.BeginCombo(comboLabel, preview)",
            "setFilter(\"\")",
            "ImGui.IsWindowAppearing()",
            "ImGui.SetKeyboardFocusHere()",
            "ImGui.InputTextWithHint(searchId, Strings.Settings.Search, ref filter, 64)",
            "Wrapped(p.TextDim, noScanHint)",
            "vm.Rescan(full: true)",
            "Strings.Settings.NoModMatches",
            "ImGui.BeginChild(listId",
            "drawRow(i)",
            "ImGui.EndChild();",
            "Wrapped(p.Warn, refusal)",   // QA: under the rows, so a refusal appearing never shifts them
            "ImGui.EndCombo();");
        var src = Window();
        Assert.True(Needle.At(src, "private void DrawModPicker(") < Needle.At(src, "public override void Draw()"));
        // The rescan button comes right after the hint.
        var helper = Helper();
        int hint = Needle.At(helper, "Wrapped(p.TextDim, noScanHint)");
        Assert.True(Needle.At(helper, "rescanButton?.Invoke()", hint) < Needle.At(helper, "Strings.Settings.NoModMatches"));
    }

    [Fact] // [EDGE-mod-pickers-24][EDGE-settings-tabs-7]
    public void SettingsWindow_ModPicker_ClosedComboClearsFilter()
    {
        var helper = Helper();
        int closed = Needle.At(helper, "if (!ImGui.BeginCombo(comboLabel, preview))");
        int ret = Needle.At(helper, "return;", closed);
        Assert.True(Needle.At(helper, "if (filter.Length > 0) setFilter(\"\");", closed) < ret);
        Assert.True(Needle.At(helper, "using var disabledScope") < closed);
        Assert.True(ret < Needle.At(helper, "ImGui.IsWindowAppearing()"));
    }

    [Fact] // [EDGE-mod-pickers-17]
    public void PickerHeights_ListCapsAt12_PopupFitsAllParts()
    {
        Assert.Equal(12, SettingsViewModel.PickerRowsShown);
        Assert.Equal(100f, SettingsViewModel.PickerListHeight(5, 20));
        Assert.Equal(240f, SettingsViewModel.PickerListHeight(40, 20));
        float s = 24, t = 30, b = 24, l = 240, pad = 8, r = 20;
        float h = SettingsViewModel.PickerPopupMaxHeight(s, t, b, l, pad, r);
        Assert.True(h >= s + t + b + l + 2 * pad);
        Assert.True(SettingsViewModel.PickerPopupMaxHeight(s + 1, t, b, l, pad, r) > h);
        Assert.True(SettingsViewModel.PickerPopupMaxHeight(s, t + 1, b, l, pad, r) > h);
        Assert.True(SettingsViewModel.PickerPopupMaxHeight(s, t, b + 1, l, pad, r) > h);
        Assert.True(SettingsViewModel.PickerPopupMaxHeight(s, t, b, l + 1, pad, r) > h);
        Assert.True(SettingsViewModel.PickerPopupMaxHeight(s, t, b, l, pad + 1, r) > h);
        Assert.Equal(s + t + b + l + 2 * pad + r, h);   // one row of slack over the parts
        Assert.True(SettingsViewModel.PickerPopupMaxHeight(s, t, b, l, pad, r + 1) > h);

        var helper = Helper();
        Assert.Contains("WrappedHeight(refusal", helper);
        Assert.Contains("WrappedHeight(noScanHint", helper);
        int max = Needle.At(helper, "float maxH = SettingsViewModel.PickerPopupMaxHeight(");
        int constraint = Needle.At(helper, "ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(float.MaxValue, maxH));");
        int combo = Needle.At(helper, "ImGui.BeginCombo(");
        Assert.True(max < constraint && constraint < combo);
        Assert.DoesNotContain("Begin", helper[(constraint + 1)..combo]);
        Assert.DoesNotContain("if (ImGui.BeginChild(", helper);
    }

    [Fact] // [EDGE-mod-pickers-8]
    public void SettingsWindow_EmptyPickers_Disabled_OnlyWhenUnfilteredEmpty()
    {
        Assert.Contains("s.SongMods.Count == 0, vm.SongModFilter", Between(SongSlice(), "DrawModPicker(\"##songmods\"", "i =>"));
        Assert.Contains("cues.Choices.Count == 0, vm.CueModFilter", Between(CueBody(), "DrawModPicker(\"##cuemods\"", "i =>"));
        var helper = Helper();
        Assert.True(Needle.At(helper, "using var disabledScope = ImRaii.Disabled(disabled);") < Needle.At(helper, "ImGui.BeginCombo(comboLabel, preview)"));
        Assert.DoesNotContain("using (ImRaii.Disabled(", helper);
        var src = Window();
        foreach (var s in new[] { "Strings.Settings.LookingForSongMods", "Strings.Settings.NoSongModFound", "Strings.Cue.NoneFound", "Strings.Cue.NoneTicked" })
            Assert.Contains(s, src);
    }

    [Fact] // [EDGE-mod-pickers-15]
    public void SettingsWindow_PickerIds_UniqueAndSeparateFilters()
    {
        var src = Window();
        var ids = new[] { "##cuemods", "##cuemodsearch", "##cuemodlist", "##songmods", "##songmodsearch", "##songmodlist" };
        foreach (var id in ids) Assert.Equal(1, Count(src, "\"" + id + "\""));
        foreach (var emote in new[] { "##emotesearch", "##stopemotesearch", "##expressionsearch", "###emote", "###stopemote", "###expressionemote" })
            Assert.DoesNotContain(emote, ids);
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Contains("vm.CueModFilter, f => vm.CueModFilter = f", CueBody());
        Assert.Contains("vm.SongModFilter, f => vm.SongModFilter = f", SongSlice());

        var vm = new SettingsViewModel(_ => { });
        vm.CueModFilter = "pick";
        Assert.Equal("", vm.SongModFilter);
        vm.SongModFilter = "muz";
        Assert.Equal("pick", vm.CueModFilter);
    }

    [Fact] // [EDGE-mod-pickers-16]
    public void SettingsVm_WindowClosed_ClearsModFilters()
    {
        var posted = new List<Edit>();
        var vm = new SettingsViewModel(posted.Add);
        var snap = ControllerSnapshot.Initial;
        vm.CueModFilter = "pick";
        vm.SongModFilter = "muz";
        vm.DelayChanged(5f);
        vm.WindowClosed();
        Assert.Equal("", vm.CueModFilter);
        Assert.Equal("", vm.SongModFilter);
        vm.DelayDeactivated(snap);   // the drag was dropped: nothing posts
        Assert.Empty(posted);
        vm.Sync(snap);
        Assert.Equal(snap.DelaySeconds, vm.Delay);
    }

    // ---------------------------------------------------------------- sections

    [Fact] // [AC-mod-pickers-3][AC-mod-pickers-5]
    public void SettingsWindow_CueSection_PickerThenTickedListThenRefusal()
    {
        var body = CueBody();
        int picker = Needle.At(body, "DrawModPicker(\"##cuemods\", \"##cuemodsearch\", \"##cuemodlist\"");
        InOrder(body,
            "var refused = SettingsViewModel.CueModMessage(s);",
            "var ticked = SettingsViewModel.TickedCueMods(cues.Choices);",
            "DrawModPicker(\"##cuemods\", \"##cuemodsearch\", \"##cuemodlist\"");
        Assert.True(Needle.At(body, "SettingsViewModel.PickerPreview(ticked.Count, cues.Choices.Count)", picker) > picker);
        int filter = Needle.At(body, "vm.CueModFilter", picker);
        InOrder(body[filter..],
            "vm.ToggleCueMod(s, m.Directory)",
            "ImGui.PushID(\"cueticked\")",
            "foreach (var m in ticked)",
            "DrawCueGroups(m)",
            "Wrapped(p.Warn, refused)");
        int refused = Needle.At(body, "Wrapped(p.Warn, refused)");
        int rescan = Needle.Last(body, "ImGui.Button(Strings.Cue.RescanButton)");
        Assert.True(refused < rescan && rescan < Needle.At(body, "RerunEmoteCheck"));
        Assert.Contains("vm.ToggleCueMod(s, m.Directory)", CueList());
    }

    [Fact] // [AC-mod-pickers-6]
    public void SettingsWindow_SongSection_PickerThenChosenListThenRefusal()
    {
        var slice = SongSlice();
        InOrder(slice,
            "var refused = SettingsViewModel.SongModMessage(s);",
            "SettingsViewModel.SongPickerOrder(s.SongMods)",
            "DrawModPicker(\"##songmods\", \"##songmodsearch\", \"##songmodlist\"",
            "vm.SongModFilter",
            "DrawCountCell(m.Songs, m.Missing)",
            "vm.ToggleSongMod(s, m.Directory)",
            "SettingsViewModel.OrderSongMods(s.SongMods).Where(m => m.Selected)",
            "Wrapped(p.Warn, refused)");
        int refused = Needle.At(slice, "Wrapped(p.Warn, refused)");
        int rescan = Needle.Last(slice, "ImGui.Button(Strings.Settings.RescanButton)");
        Assert.True(refused < rescan && rescan < Needle.At(slice, "Strings.Settings.ScanProblemsFmt"));
    }

    [Fact] // [AC-mod-pickers-4]
    public void SettingsWindow_PickerRows_AreCheckboxes()
    {
        var cue = CueDrawer();
        var song = SongDrawer();
        Assert.Contains("ImGui.Checkbox(", cue);
        Assert.Contains("vm.ToggleCueMod(s, m.Directory)", cue);
        Assert.Contains("ImGui.Checkbox(", song);
        Assert.Contains("vm.ToggleSongMod(s, m.Directory)", song);
        Assert.DoesNotContain("ImGui.Selectable(", cue);
        Assert.DoesNotContain("ImGui.Selectable(", song);

        var posted = new List<Edit>();
        var vm = new SettingsViewModel(posted.Add);
        var first = ControllerSnapshot.Initial with { Cue = CueView.Empty with { Choices = new[] { C("A", 3, ticked: true), C("B", 2), C("C", 1) } } };
        vm.ToggleCueMod(first, "B");
        Assert.Equal(new[] { "A", "B" }, ((Edit.SetCueMods)posted[0]).ModDirectories);
        var second = ControllerSnapshot.Initial with { Cue = CueView.Empty with { Choices = new[] { C("A", 3, ticked: true), C("B", 2, ticked: true), C("C", 1) } } };
        vm.ToggleCueMod(second, "C");
        Assert.Equal(new[] { "A", "B", "C" }, ((Edit.SetCueMods)posted[1]).ModDirectories);
    }

    [Fact] // [AC-mod-pickers-7]
    public void PickerPreview_TickedOfTotal()
    {
        Assert.Equal("Ticked: 2 of 5", SettingsViewModel.PickerPreview(2, 5));
        var src = Window();
        Assert.Equal(2, Count(src, "SettingsViewModel.PickerPreview("));
        Assert.Matches(@"SettingsViewModel\.PickerPreview\(\w+, s\.SongMods\.Count\)", src);
        Assert.Contains("SettingsViewModel.PickerPreview(ticked.Count, cues.Choices.Count)", src);
    }

    [Fact] // [AC-mod-pickers-8]
    public void ShowAllToggle_Gone()
    {
        foreach (var file in new[] { "SettingsWindow.cs", "SettingsViewModel.cs" })
        {
            var src = Src("Gui", file);
            foreach (var gone in new[] { "cueshowall", "ShowAllCueMods", "CueChecklist" }) Assert.DoesNotContain(gone, src);
        }
        foreach (var json in Directory.GetFiles(Path.Combine(PlayEmoteTests.SourceRoot(), "Localization"), "*.json"))
        {
            var text = File.ReadAllText(json);
            foreach (var key in new[] { "\"Cue.ShowAll.Fmt\"", "\"Cue.HideOthers\"", "\"Cue.Groups.Fmt\"" }) Assert.DoesNotContain(key, text);
        }
    }

    [Fact] // [AC-mod-pickers-9][EDGE-mod-pickers-21]
    public void SettingsWindow_NoFullScan_HintAndRescanInBothPickers()
    {
        var cue = Between(CueBody(), "DrawModPicker(\"##cuemods\"", "DrawCountCell(");
        Assert.Contains("cues.FullScanDone ? null : Strings.Cue.NoFullScan", cue);
        Assert.Contains("() => ImGui.Button(Strings.Cue.RescanButton)", cue);
        var song = Between(SongSlice(), "DrawModPicker(\"##songmods\"", "DrawCountCell(");
        Assert.Contains("s.Cues.FullScanDone ? null : Strings.Cue.NoFullScan", song);
        Assert.Contains("() => ImGui.Button(Strings.Settings.RescanButton)", song);
        var helper = Helper();
        InOrder(helper, "Wrapped(p.TextDim, noScanHint)", "ImGui.BeginChild(listId", "Wrapped(p.Warn, refusal)");
    }

    [Fact] // [AC-mod-pickers-9][EDGE-mod-pickers-21]
    public void Controller_NoFullScan_BothListsPartial_RescanFillsThem()
    {
        using var r = CueControllerTests.PicklesRig(tick: true);
        CueModCatalogTests.WriteMixed(r.Mods);
        r.Pen.List!["Mixed"] = "other dj mod";
        r.Config.SongModDirectories.Add("Muzik");
        r.Config.SongModsChosen = true;
        r.Start();
        r.Update(3);
        Assert.False(r.Snap.Cues.FullScanDone);
        Assert.Equal(new[] { "Pickles" }, Dirs(r.Snap.Cues.Choices));
        Assert.DoesNotContain("Mixed", Dirs(r.Snap.SongMods));

        var vm = new SettingsViewModel(r.Controller.Post);
        vm.Rescan(true);
        r.Update(3);
        Assert.True(r.Snap.Cues.FullScanDone);
        Assert.Contains("Mixed", Dirs(r.Snap.Cues.Choices));
        Assert.Contains("Mixed", Dirs(r.Snap.SongMods));
    }

    [Fact] // [EDGE-mod-pickers-18]
    public void Controller_UntickWithoutFullScan_RowGone()
    {
        using var r = CueControllerTests.PicklesRig(tick: true);
        r.Config.SongModDirectories.Add("Muzik");
        r.Config.SongModsChosen = true;
        r.Start();
        r.Update(3);
        Assert.Equal(new[] { "Pickles" }, Dirs(r.Snap.Cues.Choices));
        r.Controller.Post(new Edit.SetCueMods(Array.Empty<string>()));
        r.Update(3);
        Assert.Empty(r.Snap.Cues.Choices);
        Assert.False(r.Snap.Cues.FullScanDone);

        var body = CueBody();
        int ticked = Needle.At(body, "ImGui.PushID(\"cueticked\")");
        Assert.True(Needle.At(body, "Wrapped(p.TextDim, cues.FullScanDone ? Strings.Cue.SuggestHint : Strings.Cue.NoFullScan)") > ticked);
        Assert.True(Needle.Last(body, "if (ImGui.Button(Strings.Cue.RescanButton)) vm.Rescan(full: true);") > ticked);
        var slice = SongSlice();
        Assert.True(Needle.Last(slice, "if (ImGui.Button(Strings.Settings.RescanButton)) vm.Rescan(full: true);") > Needle.At(slice, "ImGui.PushID(\"songchosen\")"));
    }

    [Fact] // [EDGE-mod-pickers-9]
    public void SettingsWindow_NoneTicked_ShownUnderPicker()
    {
        var body = CueBody();
        int picker = Needle.At(body, "DrawModPicker(\"##cuemods\"");
        Assert.True(Needle.At(body, "if (ticked.Count == 0 && cues.Choices.Count > 0) ImGui.TextColored(p.TextDim, Strings.Cue.NoneTicked);", picker) > picker);
    }

    [Fact] // [EDGE-mod-pickers-10]
    public void SettingsWindow_CapRefusal_InsideOpenPicker_AndBelow()
    {
        var body = CueBody();
        Assert.Contains("var refused = SettingsViewModel.CueModMessage(s);", body);
        Assert.Contains("f => vm.CueModFilter = f, refused,", body);
        var slice = SongSlice();
        Assert.Contains("var refused = SettingsViewModel.SongModMessage(s);", slice);
        Assert.Contains("f => vm.SongModFilter = f, refused,", slice);
        var helper = Helper();
        Assert.True(Needle.At(helper, "ImGui.InputTextWithHint(") < Needle.At(helper, "Wrapped(p.Warn, refusal)"));
        // QA: the refusal comes and goes with each tick, so it sits under the rows and never moves one under the cursor.
        Assert.True(Needle.At(helper, "ImGui.EndChild();") < Needle.At(helper, "Wrapped(p.Warn, refusal)"));
        Assert.Equal(1, Count(helper, "Wrapped(p.Warn, refusal)"));
        Assert.True(Needle.At(body, "Wrapped(p.Warn, refused)") > Needle.At(body, "foreach (var m in ticked)"));
        Assert.True(Needle.At(slice, "Wrapped(p.Warn, refused)") > Needle.At(slice, "ImGui.PushID(\"songchosen\")"));
    }

    [Fact] // [EDGE-mod-pickers-4]
    public void SettingsWindow_PickerRowsAndLists_PushedByFolder_SafeLabels()
    {
        foreach (var slice in new[] { CueDrawer(), CueList(), SongDrawer(), SongList() })
        {
            Assert.Contains("ImGui.PushID(m.Directory)", slice);
            Assert.Contains("LibraryViewModel.Label(LibraryViewModel.Safe(", slice);
            Assert.Matches(@"ImGui\.Checkbox\([^\n]*\+ ""###tick"", ref on\)", slice);
        }
    }

    [Fact] // [EDGE-mod-pickers-22]
    public void SettingsWindow_ListsUnderPickers_ScopedIds()
    {
        var slice = SongSlice();
        InOrder(slice, "ImGui.PushID(\"songchosen\")", "foreach (var m in SettingsViewModel.OrderSongMods(s.SongMods).Where(m => m.Selected))", "ImGui.PushID(m.Directory)");
        var body = CueBody();
        InOrder(body, "ImGui.PushID(\"cueticked\")", "foreach (var m in ticked)", "ImGui.PushID(m.Directory)");
        foreach (var text in new[] { slice, body })
            Assert.Equal(Count(text, "ImGui.PushID("), Count(text, "ImGui.PopID();"));
    }

    [Fact] // [EDGE-mod-pickers-20]
    public void SettingsVm_Pickers_PostOnlyEditCommands()
    {
        var posted = new List<Edit>();
        var vm = new SettingsViewModel(posted.Add);
        var snap = ControllerSnapshot.Initial with
        {
            SongMods = new[] { S("Muzik", 3, selected: true) },
            Cue = CueView.Empty with { Choices = new[] { C("Pickles", 7, ticked: true) } },
        };
        vm.ToggleCueMod(snap, "Mixed");
        vm.ToggleSongMod(snap, "Other");
        var g = new CueGroup("Pickles", "Idle", GroupType.Single, CueRole.LeaveAlone, false, true, Array.Empty<CueOption>(), null, Array.Empty<string>(), CueRole.LeaveAlone);
        vm.PickRole(g, CueRole.Dance);
        vm.Rescan(true);
        Assert.Collection(posted,
            e => Assert.IsType<Edit.SetCueMods>(e),
            e => Assert.IsType<Edit.SetSongMods>(e),
            e => Assert.IsType<Edit.SetCueRole>(e),
            e => Assert.IsType<Edit.Rescan>(e));
        foreach (var file in new[] { "SettingsWindow.cs", "SettingsViewModel.cs" })
        {
            var src = Src("Gui", file);
            Assert.DoesNotContain("TrySetMod", src);
            Assert.DoesNotContain("Penumbra.", src);
        }
    }

    // ---------------------------------------------------------------- text

    [Fact] // [AC-mod-pickers-10]
    public void NewKeys_InAllEightLanguages_Translated()
    {
        string dir = Path.Combine(PlayEmoteTests.SourceRoot(), "Localization");
        var keys = new[] { "Settings.PickerCount.Fmt", "Settings.NoModMatches", "Cue.DancesVfx.Fmt" };
        var en = JObject.Parse(File.ReadAllText(Path.Combine(dir, "en.json")));
        Assert.Equal("Ticked: {0} of {1}", (string?)en["Settings.PickerCount.Fmt"]?["message"]);
        Assert.Equal("No mod matches.", (string?)en["Settings.NoModMatches"]?["message"]);
        Assert.Equal("dances & VFX: {0}", (string?)en["Cue.DancesVfx.Fmt"]?["message"]);
        foreach (var lang in new[] { "de", "es", "fr", "ja", "ko", "ru", "zh" })
        {
            var j = JObject.Parse(File.ReadAllText(Path.Combine(dir, lang + ".json")));
            foreach (var key in keys)
            {
                string? text = (string?)j[key]?["message"];
                Assert.False(string.IsNullOrWhiteSpace(text), $"{lang}: {key} missing");
                Assert.NotEqual((string?)en[key]!["message"], text);
            }
        }
    }

    [Fact] // [AC-mod-pickers-10]
    public void Readme_DescribesModPickers()
    {
        string r = Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        foreach (var s in new[] { "search box", "most dances and VFX first", "number before each mod", "listed under it",
                                  "never ticks one for you", "Dance, VFX or Leave alone", "a strip at the top of the window points to the Dances & VFX panel",
                                  "open Settings, and it doesn't come back", "Look for song mods again" })
            Assert.Contains(s, r);
    }
}
