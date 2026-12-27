using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

/// <summary>Filter compatible with energy, the queue's total time, and the setting that runs Filter compatible on its own.</summary>
public class CompatEnergyPlaytimeTests
{
    private const int R1 = 1;   // these tests pin the widening logic at range 1 [EDGE-energy-range-setting-14]

    private static readonly string[] Names =
    {
        "A - x [E6] (120 BPM) [8B C]", "B - x [E5] (118 BPM) [8B C]", "C - x [E7] (125 BPM) [9B G]", "D - x [E8] (122 BPM) [8B C]",
        "E - x (121 BPM) [8B C]", "F - x [E1] (60 BPM) [1A]", "G - x [E10] (200 BPM) [5A]", "H - y [E6] (119 BPM) [8A Am]",
    };

    private static SongLibrary Library() =>
        Lib(Mod("M", G("M", "P", new[] { OffOpt() }.Concat(Names.Select(n => S(n))).ToArray())));

    // 20 songs at E3 and 20 at E8 (120 BPM, 8B, artist x) plus D (E8): every ±1 window the tests use holds 20+
    private static SongLibrary BigLibrary() =>
        Lib(Mod("M", G("M", "P", new[] { OffOpt(), S("D - x [E8] (120 BPM) [8B C]") }
            .Concat(Enumerable.Range(0, 20).Select(i => S($"Lo {i} - x [E3] (120 BPM) [8B C]")))
            .Concat(Enumerable.Range(0, 20).Select(i => S($"Hi {i} - x [E8] (120 BPM) [8B C]"))).ToArray())));

    // n songs "S0".."Sn-1" at 120 BPM with the given energy and key
    private static SongLibrary Many(int n, int energy, string key = "8B C", int from = 0) =>
        Lib(Mod("M", G("M", "P", new[] { OffOpt() }.Concat(Enumerable.Range(from, n).Select(i => S($"S{i} - x [E{energy}] (120 BPM) [{key}]"))).ToArray())));

    private static Song Song(SongLibrary lib, string primary) => lib.Songs.First(s => s.Parsed.Primary == primary);
    private static IEnumerable<string> Shown(LibraryViewModel vm, SongLibrary lib) => vm.Rows(lib).Select(s => s.Parsed.Primary);
    private static LibraryRow MenuRowOf(Song s) => new(LibraryViewModel.FolderKeyOf(s.Key), s.Parsed.Base, 1, true, s);

    private static QueueRow Row(TimeSpan? length = null, EntryStatus status = EntryStatus.Ok, bool current = false, bool played = false,
                                int? bpm = null, string? code = null, int? energy = null) =>
        new(Guid.NewGuid(), new SongKey("M", "P", "x"), "x", "", "x", length, code, status, null, current, played, bpm, energy);

    private static ControllerSnapshot Snap(bool loaded, params QueueRow[] rows) =>
        ControllerSnapshot.Initial with { Queue = rows, LibraryLoaded = loaded };

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    private static string Method(string src, string signature)
    {
        int start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int open = src.IndexOf('{', start), depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0) return src[start..(i + 1)];
        }
        throw new InvalidOperationException(signature);
    }

    // ---------------------------------------------------------------- energy in Filter compatible

    [Fact] // [AC-compat-energy-playtime-1][EDGE-compat-energy-playtime-1]
    public void FilterCompatible_Energy_SetsPlusMinusOne_Clamped()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(SongLibrary.Empty, 120, "8B", 6, R1);
        Assert.Equal((5, 7), (vm.EnergyMin, vm.EnergyMax));
        Assert.Equal((110, 130), (vm.BpmMin, vm.BpmMax));
        Assert.Equal(new[] { "8B" }, vm.Keys);
        Assert.True(vm.Compatible);
        vm.FilterCompatible(SongLibrary.Empty, null, null, 1, R1);
        Assert.Equal((1, 2), (vm.EnergyMin, vm.EnergyMax));
        vm.FilterCompatible(SongLibrary.Empty, null, null, 10, R1);
        Assert.Equal((9, 10), (vm.EnergyMin, vm.EnergyMax));
    }

    [Fact] // [AC-compat-energy-playtime-1][EDGE-compat-energy-playtime-2]
    public void FilterCompatible_NoOrBadEnergy_ClearsEnergyRange()
    {
        foreach (int? bad in new int?[] { null, 0, 11 })
        {
            var vm = new LibraryViewModel(_ => { });
            vm.SetEnergy(3, 4);
            vm.FilterCompatible(SongLibrary.Empty, 120, null, bad, R1);
            Assert.Equal((0, 0), (vm.EnergyMin, vm.EnergyMax));
            Assert.Equal((110, 130), (vm.BpmMin, vm.BpmMax));
            Assert.Null(vm.Filter.EnergyMin);
        }
    }

    [Fact] // [AC-compat-energy-playtime-1][EDGE-compat-energy-playtime-10]
    public void FilterCompatible_Energy_ShowsOnlyMatchingSongs_SourceStaysVisible()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.SetArtist("x");
        var a = Song(lib, "A");
        vm.FilterCompatible(lib, a.Parsed.Bpm, a.Parsed.CamelotCode, a.Parsed.Energy, R1);
        // small library: ±1 shows 3 songs, so energy widens to 4-8 on purpose (AC-9); H is artist y, E has no energy
        Assert.Equal((4, 8), (vm.EnergyMin, vm.EnergyMax));
        Assert.Equal(new[] { "A", "B", "C", "D" }, Shown(vm, lib).OrderBy(n => n));
        Assert.Equal("x", vm.Artist);
    }

    [Fact] // [AC-compat-energy-playtime-2][EDGE-compat-energy-playtime-3][EDGE-energy-range-setting-14]
    public void CompatibleHint_SetsClearsHidesAndStays()
    {
        const string cleared = " This song has no energy, so the energy range is cleared.";
        Assert.Equal("Sets BPM to 110-130, energy to 5-7 (4-8 if that shows fewer than 20 songs) and keys to 8B plus compatible keys. Songs with no BPM, key or energy are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(120, "8B", 6, R1));
        Assert.Equal("Sets BPM to 110-130 and energy to 5-7 (4-8 if that shows fewer than 20 songs). This song has no key, so the key filter is cleared. Songs with no BPM or energy are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(120, null, 6, R1));
        Assert.Equal("Sets energy to 5-7 (4-8 if that shows fewer than 20 songs) and keys to 8B plus compatible keys. This song has no BPM, so the BPM range is cleared. Songs with no key or energy are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(null, "8B", 6, R1));
        Assert.Equal("Sets energy to 4-6 (3-7 if that shows fewer than 20 songs). This song has no BPM, so the BPM range is cleared. This song has no key, so the key filter is cleared. Songs with no energy are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(null, null, 5, R1));
        Assert.Equal("Sets BPM to 110-130 and keys to 8B plus compatible keys." + cleared + " Songs with no BPM or key are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(120, "8B", null, R1));
        Assert.Equal("Sets BPM to 110-130. This song has no key, so the key filter is cleared." + cleared + " Songs with no BPM are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(120, null, null, R1));
        Assert.Equal("Sets keys to 8B plus compatible keys. This song has no BPM, so the BPM range is cleared." + cleared + " Songs with no key are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(null, "8B", null, R1));
        Assert.Null(LibraryViewModel.CompatibleHint(null, null, null, R1));
        Assert.Null(LibraryViewModel.CompatibleHint(null, "13C", 0, R1));
    }

    [Fact] // [EDGE-compat-energy-playtime-3][AC-cue-issues-23]
    public void FilterCompatible_NoKeyOrBpm_ClearsThatFilter_HintSaysSo()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.SetBpm(50, 60);
        vm.ToggleKey("3A");
        vm.FilterCompatible(SongLibrary.Empty, null, null, 5, R1);
        Assert.Equal((4, 6), (vm.EnergyMin, vm.EnergyMax));
        Assert.Equal((0, 0), (vm.BpmMin, vm.BpmMax));   // the old filters would hide this song
        Assert.Empty(vm.Keys);
        Assert.False(vm.Compatible);
        Assert.Contains(" This song has no BPM, so the BPM range is cleared. This song has no key, so the key filter is cleared.",
            LibraryViewModel.CompatibleHint(null, null, 5, R1));
    }

    [Fact] // [AC-compat-energy-playtime-2][EDGE-compat-energy-playtime-5]
    public void CompatibleBlockedReason_OnlyWhenAllThreeMissing()
    {
        Assert.Null(LibraryViewModel.CompatibleBlockedReason(null, null, 4));
        Assert.Equal("This song has no BPM, key or energy.", Messages.NoBpmKeyOrEnergy);
        Assert.Equal(Messages.NoBpmKeyOrEnergy, LibraryViewModel.CompatibleBlockedReason(null, null, null));
        Assert.Equal(Messages.NoBpmKeyOrEnergy, LibraryViewModel.CompatibleBlockedReason(null, "13C", 11));
        var vm = new LibraryViewModel(_ => { });
        vm.SetEnergy(3, 4);
        vm.SetBpm(50, 60);
        vm.FilterCompatible(SongLibrary.Empty, null, null, null, R1);
        Assert.Equal((3, 4), (vm.EnergyMin, vm.EnergyMax));
        Assert.Equal((50, 60), (vm.BpmMin, vm.BpmMax));
    }

    [Fact] // [AC-compat-energy-playtime-2]
    public void QueueMenu_PassesRowEnergy()
    {
        var menu = Method(Src("MainWindow.cs"), "private void DrawQueueMenu");
        Assert.Contains("LibraryViewModel.CompatibleBlockedReason(row.Bpm, row.Code, row.Energy)", menu);
        Assert.Contains("library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange)", menu);
        Assert.Contains("LibraryViewModel.CompatibleHint(row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange)", menu);
    }

    [Fact] // [EDGE-compat-energy-playtime-4]
    public void QueueRow_Energy_IsOverride_UsedForRange()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Add("a (00:01:00)");
        r.Update();
        r.Controller.Post(new Edit.SetEnergyOverride(new[] { r.Key("a (00:01:00)") }, 3));
        r.Update();
        var row = r.Snap.Queue.Single();
        Assert.Equal(3, row.Energy);
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(SongLibrary.Empty, row.Bpm, row.Code, row.Energy, R1);
        Assert.Equal((2, 4), (vm.EnergyMin, vm.EnergyMax));

        // A library add uses the DJ's own energy over the [E8] tag too (20+ songs in 2-4, so ±1 holds).
        var lib = BigLibrary();
        var d = Song(lib, "D");
        var lvm = new LibraryViewModel(_ => { });
        lvm.UseOverrides(EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = d.Parsed.Base, Energy = 3 }]));
        lvm.UseQueueState(true, R1, 0, true);
        lvm.Add(lib, d.Key);
        Assert.Equal((2, 4), (lvm.EnergyMin, lvm.EnergyMax));
    }

    [Fact] // [EDGE-compat-energy-playtime-19]
    public void EnergyRange_HidesSongsWithNoEnergy_OnPurpose()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.FilterCompatible(SongLibrary.Empty, null, null, 5, R1);
        Assert.Equal(new[] { "A", "B", "H" }, Shown(vm, lib).OrderBy(n => n));
        Assert.DoesNotContain("E", Shown(vm, lib));   // no [E] tag
        Assert.Contains("Songs with no energy are hidden.", LibraryViewModel.CompatibleHint(null, null, 5, R1));
        Assert.Contains("Songs missing any of these are hidden.", Messages.AutoFilterCompatibleHelp);
    }

    [Fact] // [EDGE-compat-energy-playtime-21]
    public void QueueRightClick_NoEnergySong_ClearsRange_SongShown()
    {
        var vm = new LibraryViewModel(_ => { });
        var lib = Library();
        vm.SetEnergy(8, 9);
        var qvm = new QueueViewModel(_ => { }, _ => { });
        var e = Song(lib, "E");
        var row = Row(bpm: e.Parsed.Bpm, code: e.Parsed.CamelotCode, energy: null);
        Assert.True(qvm.RightClick(row, true));
        vm.FilterCompatible(lib, row.Bpm, row.Code, row.Energy, R1);
        Assert.Equal((0, 0), (vm.EnergyMin, vm.EnergyMax));
        Assert.Contains("E", Shown(vm, lib));
    }

    // ---------------------------------------------------------------- total time

    [Fact] // [AC-compat-energy-playtime-3][EDGE-compat-energy-playtime-12]
    public void FormatTotal_EmptyAndHours()
    {
        Assert.Equal("Total 0:00", Format.Total(TimeSpan.Zero, 0));
        Assert.Equal("Total 1:02:03", Format.Total(new TimeSpan(1, 2, 3), 0));
        Assert.Equal("Total ?:??", Format.Total(null, 0));
        Assert.Equal("Total 0:00", Format.Total(new QueueViewModel(_ => { }, _ => { }).Total(Snap(false)).Known, 0));   // empty queue, library not read
    }

    [Fact] // [AC-compat-energy-playtime-3][EDGE-compat-energy-playtime-13]
    public void FormatTotal_Unknown_TextAndTooltip()
    {
        Assert.Equal("Total 5:00 + 2 unknown", Format.Total(TimeSpan.FromMinutes(5), 2));
        Assert.Null(Format.TotalTooltip(0));
        Assert.Equal("1 song has no length in its name, so it isn't counted.", Format.TotalTooltip(1));
        Assert.Equal("2 songs have no length in their names, so they aren't counted.", Format.TotalTooltip(2));
    }

    [Fact] // [AC-compat-energy-playtime-3][EDGE-compat-energy-playtime-20]
    public void HeaderRemaining_IsShortLeft()
    {
        Assert.Equal("5:00 left", Format.Left(TimeSpan.FromMinutes(5)));
        var s = Snap(true, Row(TimeSpan.FromMinutes(5))) with { RemainingKnown = TimeSpan.FromMinutes(5), RemainingUnknown = 0 };
        Assert.Equal("5:00 left", QueueViewModel.Remaining(s));
        Assert.Equal("?:?? left", QueueViewModel.Remaining(s with { LibraryLoaded = false }));
        Assert.Equal("0:00 left", QueueViewModel.Remaining(Snap(false)));
    }

    [Fact] // [AC-compat-energy-playtime-3][EDGE-compat-energy-playtime-14]
    public void QueueTotal_CountsOkRowsOnly_IncludesPlayedAndCurrent()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var s = Snap(true,
            Row(TimeSpan.FromMinutes(3), played: true),
            Row(TimeSpan.FromMinutes(4), current: true),
            Row(TimeSpan.FromMinutes(5)),
            Row(null),
            Row(TimeSpan.FromMinutes(9), EntryStatus.Stale),
            Row(null, EntryStatus.Unplayable),
            Row(TimeSpan.FromMinutes(9), EntryStatus.Failed)) with { DelaySeconds = 0f };
        Assert.Equal((TimeSpan.FromMinutes(12), 1), vm.Total(s));
        Assert.Equal(("Total 12:00 + 1 unknown", "1 song has no length in its name, so it isn't counted."), vm.TotalLabel(s));
        // a changed delay counts at once, on the same row list: three gaps between the four songs that can play
        Assert.Equal((new TimeSpan(0, 12, 6), 1), vm.Total(s with { DelaySeconds = 2f }));
    }

    [Fact] // [EDGE-compat-energy-playtime-20]
    public void QueueTotal_BeforeLibraryLoads_NoUnknown()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var before = Snap(false, Row(null), Row(TimeSpan.FromMinutes(2)));
        var (known, unknown) = vm.Total(before);
        Assert.Equal(("Total ?:??", (string?)null), vm.TotalLabel(before));
        Assert.Null(known);
        Assert.Equal(0, unknown);
        Assert.Equal("Total ?:??", Format.Total(known, unknown));
        Assert.Null(Format.TotalTooltip(unknown));
    }

    [Fact] // [EDGE-compat-energy-playtime-17]
    public void QueueTotal_CachedPerRowListAndLoaded()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var rows = new[] { Row(TimeSpan.FromMinutes(2)) };
        var s = Snap(true, rows);
        Assert.Equal((TimeSpan.FromMinutes(2), 0), vm.Total(s));
        var label = vm.TotalLabel(s);
        rows[0] = Row(TimeSpan.FromMinutes(30));   // same list, changed behind the cache's back
        Assert.Equal((TimeSpan.FromMinutes(2), 0), vm.Total(s));   // same list: cached
        Assert.Same(label.Text, vm.TotalLabel(s).Text);   // formatted once
        Assert.Equal("Total 2:00", label.Text);
        Assert.Equal(((TimeSpan?)null, 0), vm.Total(s with { LibraryLoaded = false }));   // flag flipped: recomputed
        Assert.Equal((TimeSpan.FromMinutes(7), 0), vm.Total(Snap(true, Row(TimeSpan.FromMinutes(7)))));   // new list: recomputed
    }

    [Fact] // [AC-compat-energy-playtime-3]
    public void QueueHeader_AlwaysDrawsTotal_ThenShortLeft()
    {
        var body = Method(Src("MainWindow.cs"), "private void DrawQueue(ControllerSnapshot s)");
        int title = Needle.At(body, "string.Format(Strings.Main.QueueTitleFmt, s.Queue.Count)");
        int total = Needle.At(body, "ImGui.TextColored(p.TextDim, totalText);");
        int left = Needle.At(body, "ImGui.TextColored(p.TextDim, \"·  \" + QueueViewModel.Remaining(s));");
        Assert.True(title >= 0 && title < total && total < left, "Queue (N), then Total, then left");
        Assert.Contains("if (totalTip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(totalTip);", body);
        Assert.Contains("var (totalText, totalTip) = queue.TotalLabel(s);", body);
        var before = body[..total];
        Assert.DoesNotContain("if (", before[title..]);   // drawn unconditionally
    }

    // ---------------------------------------------------------------- the setting

    [Fact] // [AC-compat-energy-playtime-4][EDGE-compat-energy-playtime-15]
    public void Config_AutoFilterCompatible_DefaultsOn_MissingKeyOn()
    {
        Assert.True(new Configuration().AutoFilterCompatible);
        Assert.True(JsonConvert.DeserializeObject<Configuration>("{\"Version\": 1}")!.AutoFilterCompatible);
        var off = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(new Configuration { AutoFilterCompatible = false }))!;
        Assert.False(off.AutoFilterCompatible);
        Assert.True(ControllerSnapshot.Initial.AutoFilterCompatible);
    }

    [Fact] // [AC-compat-energy-playtime-4][EDGE-compat-energy-playtime-15]
    public void Controller_SetAutoFilterCompatible_SnapshotAndThrottledSave()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;
        Assert.True(r.Snap.AutoFilterCompatible);
        r.Controller.Post(new Edit.SetAutoFilterCompatible(true));   // same value
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(saves, r.Saves);
        r.Controller.Post(new Edit.SetAutoFilterCompatible(false));
        r.Update();
        Assert.False(r.Snap.AutoFilterCompatible);
        Assert.False(r.Config.AutoFilterCompatible);
        r.Controller.Post(new Edit.SetAutoFilterCompatible(true));
        r.Update();
        r.Controller.Post(new Edit.SetAutoFilterCompatible(false));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.InRange(r.Saves - saves, 1, 2);   // throttled: never one per toggle
        Assert.True(r.SaveTimes.Zip(r.SaveTimes.Skip(1), (a, b) => b - a).All(d => d >= PlaybackController.SaveInterval));
    }

    [Fact] // [AC-compat-energy-playtime-4]
    public void Settings_Toggle_PostsInverse_SectionPlacement()
    {
        var edits = new List<EditCommand>();
        var vm = new SettingsViewModel(edits.Add);
        vm.ToggleAutoFilterCompatible(ControllerSnapshot.Initial);
        Assert.Equal(new Edit.SetAutoFilterCompatible(false), Assert.Single(edits));
        vm.ToggleAutoFilterCompatible(ControllerSnapshot.Initial with { AutoFilterCompatible = false });
        Assert.Equal(new Edit.SetAutoFilterCompatible(true), edits[1]);

        Assert.Equal("Filter compatible on right-click and when adding songs", Messages.AutoFilterCompatibleLabel);
        Assert.Equal("Right-clicking a queued song, or adding songs to the end of the queue, shows songs that mix well with it: within 10 BPM, the energy range below and a compatible key. Songs missing any of these are hidden.",
            Messages.AutoFilterCompatibleHelp);   // [AC-settings-tabs-5]
        var src = Src("SettingsWindow.cs");
        int tab = Needle.At(src, "private void DrawPlaybackTab(");   // [AC-settings-tabs-2] on the Playback tab
        int heading = Needle.At(src, "Shiny.SectionHeading(p, Strings.Settings.HeadFilterCompatible);");
        int box = Needle.At(src, "ImGui.Checkbox(Strings.Settings.AutoFilterCompatibleCheck, ref auto)) vm.ToggleAutoFilterCompatible(s);");
        int help = Needle.At(src, "Shiny.HelpMarker(p, Messages.AutoFilterCompatibleHelp);");
        int end = Needle.At(src, "private void DrawCharacterTab(");
        Assert.True(tab >= 0 && tab < heading && heading < box && box < help && help < end, "Playback tab, Filter compatible heading, checkbox, (?)");
    }

    // ---------------------------------------------------------------- right-click on queue rows

    [Fact] // [AC-compat-energy-playtime-5][AC-compat-energy-playtime-7]
    public void QueueRightClick_OpensMenu_FiltersOnlyWhenOn()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var row = Row(bpm: 120);
        Assert.True(vm.RightClick(row, true));
        Assert.Equal(row.EntryId, vm.MenuEntry);
        Assert.True(vm.TakeMenuRequest());
        vm.CloseMenu();
        Assert.False(vm.RightClick(row, false));
        Assert.Equal(row.EntryId, vm.MenuEntry);   // the menu still opens
        Assert.True(vm.TakeMenuRequest());
    }

    [Fact] // [AC-compat-energy-playtime-5]
    public void QueueRow_AllFiveCells_UseQueueRightClick()
    {
        var src = Src("MainWindow.cs");
        var row = Method(src, "private void DrawQueueRow");
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(row, @"IsItemClicked\(ImGuiMouseButton\.Right\)\) QueueRightClick\(s, row\);").Count);
        Assert.DoesNotContain("queue.OpenMenu(", row);
        var click = Method(src, "private void QueueRightClick(ControllerSnapshot s, QueueRow row)");
        Assert.Contains("if (queue.RightClick(row, s.AutoFilterCompatible)) library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange, reopen: false);", click);
    }

    [Fact] // [EDGE-compat-energy-playtime-6]
    public void QueueRightClick_WhileDragging_NoMenuNoFilter()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var row = Row(bpm: 120);
        vm.BeginDrag(row.EntryId);
        Assert.False(vm.RightClick(row, true));
        Assert.Null(vm.MenuEntry);
        Assert.False(vm.OpenMenu(row.EntryId));
    }

    [Fact] // [AC-compat-energy-playtime-8]
    public void QueueRowHint_DependsOnSetting()
    {
        Assert.Equal("Double-click to play it now. Drag to reorder. Right-click to see songs that mix well with it and open the menu.", QueueViewModel.RowHint(true));
        Assert.Equal("Double-click to play it now. Drag to reorder. Right-click for more.", QueueViewModel.RowHint(false));
        Assert.Contains("ImGui.SetTooltip(info + \"\\n\" + QueueViewModel.RowHint(s.AutoFilterCompatible));", Method(Src("MainWindow.cs"), "private void DrawQueueRow"));
    }

    // ---------------------------------------------------------------- filter after adding songs

    private static (LibraryViewModel Vm, List<EditCommand> Edits, SongLibrary Lib) AddRig(bool on, int queued = 0, bool nextAtEnd = true)
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        vm.UseQueueState(on, R1, queued, nextAtEnd);
        return (vm, edits, Library());
    }

    // the same library and a clean filter state, so the expected width is counted the same way
    private static void AssertFilteredBy(LibraryViewModel vm, SongLibrary lib, Song s)
    {
        var exp = new LibraryViewModel(_ => { });
        exp.FilterCompatible(lib, s.Parsed.Bpm, s.Parsed.CamelotCode, s.Parsed.Energy, R1);
        Assert.Equal((exp.BpmMin, exp.BpmMax, exp.EnergyMin, exp.EnergyMax), (vm.BpmMin, vm.BpmMax, vm.EnergyMin, vm.EnergyMax));
        Assert.Equal(exp.Keys.OrderBy(k => k), vm.Keys.OrderBy(k => k));
        Assert.Equal(exp.Compatible, vm.Compatible);
    }

    [Fact] // [AC-compat-energy-playtime-6][EDGE-compat-energy-playtime-7]
    public void AutoAdd_EachEndOfQueueAdd_FiltersByLastPosted()
    {
        var (vm, edits, lib) = AddRig(true);
        vm.Add(lib, Song(lib, "C").Key);
        AssertFilteredBy(vm, lib, Song(lib, "C"));

        (vm, edits, lib) = AddRig(true);
        vm.ToggleSelected(Song(lib, "F").Key, true);
        vm.ToggleSelected(Song(lib, "G").Key, true);
        vm.AddSelected(lib);
        var posted = Assert.IsType<Edit.AddToQueue>(Assert.Single(edits)).Keys;
        AssertFilteredBy(vm, lib, lib.Get(posted[^1])!);

        (vm, edits, lib) = AddRig(true);
        vm.AddAllShown(lib);
        AssertFilteredBy(vm, lib, lib.Get(Assert.IsType<Edit.AddToQueue>(Assert.Single(edits)).Keys[^1])!);

        (vm, edits, lib) = AddRig(true);
        vm.AddFolder(lib, "M/P");
        AssertFilteredBy(vm, lib, lib.Get(Assert.IsType<Edit.AddToQueue>(Assert.Single(edits)).Keys[^1])!);

        (vm, edits, lib) = AddRig(true);
        vm.OpenMenu(MenuRowOf(Song(lib, "D")));
        vm.QueueAtEnd(lib);
        AssertFilteredBy(vm, lib, Song(lib, "D"));
    }

    [Fact] // [AC-compat-energy-playtime-6][EDGE-compat-energy-playtime-18]
    public void AutoAdd_QueueNext_LandsAtEnd_Filters()
    {
        Assert.True(QueueViewModel.NextLandsAtEnd(Snap(true)));
        var a = Row();
        var b = Row();
        var playingLast = Snap(true, a, b) with { Playback = PlaybackSnapshot.Initial with { CurrentEntryId = b.EntryId } };
        Assert.True(QueueViewModel.NextLandsAtEnd(playingLast));
        var stoppedLast = Snap(true, a, b) with { Playback = PlaybackSnapshot.Initial with { LastPlayedEntryId = b.EntryId } };
        Assert.True(QueueViewModel.NextLandsAtEnd(stoppedLast));

        var (vm, edits, lib) = AddRig(true, 2, true);
        vm.OpenMenu(MenuRowOf(Song(lib, "C")));
        vm.QueueNext(lib);
        Assert.IsType<Edit.QueueNext>(Assert.Single(edits));
        AssertFilteredBy(vm, lib, Song(lib, "C"));
    }

    [Fact] // [AC-compat-energy-playtime-7]
    public void AutoAdd_SettingOff_FiltersUnchanged()
    {
        var (vm, edits, lib) = AddRig(false);
        var before = (vm.BpmMin, vm.BpmMax, vm.EnergyMin, vm.EnergyMax, vm.Keys.Count, vm.Compatible);
        vm.Add(lib, Song(lib, "C").Key);
        vm.ToggleSelected(Song(lib, "F").Key, true);
        vm.AddSelected(lib);
        vm.AddAllShown(lib);
        vm.AddFolder(lib, "M/P");
        vm.OpenMenu(MenuRowOf(Song(lib, "D")));
        vm.QueueAtEnd(lib);
        vm.OpenMenu(MenuRowOf(Song(lib, "D")));
        vm.QueueNext(lib);
        Assert.Equal(6, edits.Count);
        Assert.Equal(before, (vm.BpmMin, vm.BpmMax, vm.EnergyMin, vm.EnergyMax, vm.Keys.Count, vm.Compatible));
    }

    [Fact] // [EDGE-compat-energy-playtime-8]
    public void AutoAdd_WouldPassQueueCap_NoFilter()
    {
        var (vm, edits, lib) = AddRig(true, QueueModel.MaxEntries, true);
        vm.Add(lib, Song(lib, "C").Key);
        vm.OpenMenu(MenuRowOf(Song(lib, "D")));
        vm.QueueNext(lib);
        Assert.Equal(2, edits.Count);
        Assert.Equal((0, 0, 0, 0), (vm.BpmMin, vm.BpmMax, vm.EnergyMin, vm.EnergyMax));
        Assert.Empty(vm.Keys);

        (vm, _, lib) = AddRig(true, QueueModel.MaxEntries - 1, true);   // exactly fills the queue: accepted
        vm.Add(lib, Song(lib, "C").Key);
        AssertFilteredBy(vm, lib, Song(lib, "C"));
    }

    [Fact] // [EDGE-compat-energy-playtime-9]
    public void AutoAdd_QueueNext_MidQueue_NoFilter()
    {
        var a = Row();
        var b = Row();
        Assert.False(QueueViewModel.NextLandsAtEnd(Snap(true, a, b) with { Playback = PlaybackSnapshot.Initial with { CurrentEntryId = a.EntryId } }));
        Assert.False(QueueViewModel.NextLandsAtEnd(Snap(true, a, b)));   // no anchor: goes to the top

        var (vm, edits, lib) = AddRig(true, 2, false);
        vm.OpenMenu(MenuRowOf(Song(lib, "C")));
        vm.QueueNext(lib);
        Assert.Single(edits);
        Assert.Equal((0, 0), (vm.BpmMin, vm.EnergyMin));

        var qedits = new List<EditCommand>();
        var q = new QueueViewModel(qedits.Add, _ => { }) { SelectedSaved = "set" };
        q.Load(ControllerSnapshot.Initial);
        q.Append();
        Assert.Equal(2, qedits.Count);   // saved queues only post edits; the library isn't touched
    }

    [Fact] // [EDGE-compat-energy-playtime-10][EDGE-energy-range-setting-14]
    public void AutoAdd_AddedSongStillShown()
    {
        var (vm, _, _) = AddRig(true);
        var lib = BigLibrary();
        vm.SetArtist("x");
        vm.SetEnergy(8, 10);   // an E8 song is shown under the old range
        var d = Song(lib, "Hi 0");
        Assert.Contains("Hi 0", Shown(vm, lib));
        vm.Add(lib, d.Key);
        Assert.Equal((7, 9), (vm.EnergyMin, vm.EnergyMax));   // 20+ songs in 7-9: ±1 holds
        Assert.Contains("Hi 0", Shown(vm, lib));
        Assert.Equal("x", vm.Artist);
    }

    [Fact] // [EDGE-compat-energy-playtime-11]
    public void AutoAdd_NothingToAdd_NoPostNoFilter()
    {
        var (vm, edits, lib) = AddRig(true);
        vm.AddSelected(lib);
        vm.SetName("no such song");
        vm.AddAllShown(lib);
        Assert.Empty(edits);
        Assert.Equal((0, 0), (vm.BpmMin, vm.EnergyMin));
        Assert.Empty(vm.Keys);
    }

    [Fact] // [EDGE-compat-energy-playtime-16]
    public void FilterCompatible_Energy_BeforeLibraryLoads_AppliesLater()
    {
        var vm = new LibraryViewModel(_ => { });
        Assert.Empty(vm.Rows(SongLibrary.Empty));
        vm.FilterCompatible(SongLibrary.Empty, null, null, 6, R1);
        Assert.Equal(new[] { "A", "B", "C", "H" }, Shown(vm, Library()).OrderBy(n => n));
        Assert.Equal((5, 7), (vm.EnergyMin, vm.EnergyMax));   // [EDGE-compat-energy-playtime-25] not widened when songs load
    }

    [Fact] // [AC-compat-energy-playtime-6]
    public void DrawLibrary_CallsUseQueueState_DrawSongRowPassesLibrary()
    {
        var src = Src("MainWindow.cs");
        int state = src.IndexOf("library.UseQueueState(s.AutoFilterCompatible, s.CompatibleEnergyRange, s.Queue.Count, QueueViewModel.NextLandsAtEnd(s));", StringComparison.Ordinal);
        Assert.True(state >= 0 && state < src.IndexOf("library.Rows(s.Library)", StringComparison.Ordinal));
        Assert.Contains("DrawSongRow(s.Library, folders[i].Song!, i, rowHeight, s.ModRoot)", src);
        Assert.Contains("library.Add(lib, song.Key)", Method(src, "private void DrawSongRow(SongLibrary lib, Song song, int index, float rowHeight, string? modRoot)"));
    }

    [Fact] // [AC-compat-energy-playtime-6]
    public void TourAndReadme_MentionTheSetting()
    {
        Assert.EndsWith("With Filter compatible on (in Settings), adding songs shows the ones that mix well with the last.", Messages.TourSongsBody);
        var readme = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "README.md")), @"\s+", " ");
        Assert.Contains("within 10 BPM and the Energy either side setting (3 by default, one wider if fewer than 20 songs show)", readme);
        Assert.Contains("songs missing any of these are hidden", readme);
        Assert.Contains("Filter compatible on right-click and when adding songs (on by default", readme);
        Assert.Contains("total time", readme);
    }

    // ---------------------------------------------------------------- wider energy when few songs show

    private static (int, int) EnergyAfter(SongLibrary lib, int? bpm, string? code, int? energy, Action<LibraryViewModel>? setup = null)
    {
        var vm = new LibraryViewModel(_ => { });
        setup?.Invoke(vm);
        vm.FilterCompatible(lib, bpm, code, energy, R1);
        return (vm.EnergyMin, vm.EnergyMax);
    }

    [Fact] // [AC-compat-energy-playtime-9][EDGE-compat-energy-playtime-22][EDGE-energy-range-setting-14]
    public void Widen_ThresholdIs20()
    {
        Assert.Equal(20, LibraryViewModel.CompatibleWidenBelow);
        Assert.Equal((4, 6), EnergyAfter(Many(20, 5), 120, "8B", 5));   // exactly 20 shown: ±1
        Assert.Equal((3, 7), EnergyAfter(Many(19, 5), 120, "8B", 5));   // 19 shown: ±2
    }

    [Fact] // [AC-compat-energy-playtime-9][EDGE-compat-energy-playtime-23]
    public void Widen_StaysAtTwo_SourceCounts()
    {
        Assert.Equal((3, 7), EnergyAfter(Many(3, 5), 120, "8B", 5));   // still under 20 at ±2: no third step
        Assert.Equal((3, 7), EnergyAfter(Many(1, 5), null, null, 5));  // just the source song
    }

    [Fact] // [EDGE-compat-energy-playtime-24][EDGE-energy-range-setting-14]
    public void Widen_ClampedTo1And10()
    {
        Assert.Equal((1, 3), EnergyAfter(Many(1, 1), null, null, 1));
        Assert.Equal((1, 4), EnergyAfter(Many(1, 2), null, null, 2));
        Assert.Equal((8, 10), EnergyAfter(Many(1, 10), null, null, 10));
        Assert.Equal((7, 10), EnergyAfter(Many(1, 9), null, null, 9));
    }

    [Fact] // [EDGE-compat-energy-playtime-25]
    public void Widen_NotLoaded_KeepsOne_LoadedSmallWidens()
    {
        Assert.Equal((4, 6), EnergyAfter(SongLibrary.Empty, 120, "8B", 5));
        Assert.Equal((3, 7), EnergyAfter(Many(5, 5), 120, "8B", 5));
    }

    [Fact] // [EDGE-compat-energy-playtime-26]
    public void Widen_DecidedOnce_ReRunRecounts()
    {
        var lib = Many(20, 5);
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(lib, 120, "8B", 5, R1);
        Assert.Equal((4, 6), (vm.EnergyMin, vm.EnergyMax));
        vm.SetName("S1");   // now far fewer show; the range stays
        vm.UseOverrides(EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "S0 - x", Energy = 9 }]));
        vm.Rows(lib);
        vm.Rows(Many(5, 5));   // a rebuild and a rescanned library
        Assert.Equal((4, 6), (vm.EnergyMin, vm.EnergyMax));
        vm.FilterCompatible(lib, 120, "8B", 5, R1);
        Assert.Equal((3, 7), (vm.EnergyMin, vm.EnergyMax));
    }

    [Fact] // [EDGE-compat-energy-playtime-27]
    public void Widen_CountUsesOtherFiltersAndOverrides()
    {
        Assert.Equal((3, 7), EnergyAfter(Many(25, 5), 120, "8B", 5, vm => vm.SetName("S1")));   // S1, S10-S19: 11
        Assert.Equal((4, 6), EnergyAfter(Many(25, 5), 120, "8B", 5));
        var lib = Many(25, 5);
        var moved = lib.Songs.Take(10).Select(s => new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = s.Parsed.Base, Energy = 9 }).ToList();
        Assert.Equal((3, 7), EnergyAfter(lib, 120, "8B", 5, vm => vm.UseOverrides(EnergyOverrides.From(moved))));   // 15 left at E5
    }

    [Fact] // [EDGE-compat-energy-playtime-28]
    public void Widen_NoEnergyOrBlocked_NoCount()
    {
        Assert.Equal((0, 0), EnergyAfter(Many(1, 5), 120, "8B", null));
        Assert.Equal((2, 3), EnergyAfter(Many(1, 5), null, null, null, vm => vm.SetEnergy(2, 3)));   // blocked: unchanged
    }

    [Fact] // [EDGE-compat-energy-playtime-30]
    public void FilterCompatible_CountTakenAfterKeysSet()
    {
        var lib = Lib(Mod("M", G("M", "P", new[] { OffOpt() }
            .Concat(Enumerable.Range(0, 15).Select(i => S($"S{i} - x [E5] (120 BPM) [8B C]")))
            .Concat(Enumerable.Range(15, 10).Select(i => S($"S{i} - x [E5] (120 BPM) [3A]"))).ToArray())));
        Assert.Equal((3, 7), EnergyAfter(lib, 120, "8B", 5));   // only the 8B set (15) counts
        Assert.Equal((4, 6), EnergyAfter(lib, 120, null, 5));   // keys untouched: all 25 count
        var bpm = Lib(Mod("M", G("M", "P", new[] { OffOpt() }
            .Concat(Enumerable.Range(0, 15).Select(i => S($"S{i} - x [E5] (120 BPM) [8B C]")))
            .Concat(Enumerable.Range(15, 10).Select(i => S($"S{i} - x [E5] (150 BPM) [8B C]"))).ToArray())));
        Assert.Equal((3, 7), EnergyAfter(bpm, 120, null, 5));   // only the new BPM range (15) counts
        Assert.Equal((4, 6), EnergyAfter(bpm, null, null, 5));
    }

    [Fact] // [AC-compat-energy-playtime-9]
    public void AutoAdd_And_RightClick_Widen()
    {
        // small library on purpose: 3 songs show at ±1, so both paths widen
        var (vm, _, lib) = AddRig(true);
        vm.Add(lib, Song(lib, "C").Key);
        Assert.Equal((5, 9), (vm.EnergyMin, vm.EnergyMax));
        var qvm = new QueueViewModel(_ => { }, _ => { });
        var c = Song(lib, "A");
        var row = Row(bpm: c.Parsed.Bpm, code: c.Parsed.CamelotCode, energy: c.Parsed.Energy);
        var lvm = new LibraryViewModel(_ => { });
        if (qvm.RightClick(row, true)) lvm.FilterCompatible(lib, row.Bpm, row.Code, row.Energy, R1);
        Assert.Equal((4, 8), (lvm.EnergyMin, lvm.EnergyMax));
    }

    [Fact] // [AC-compat-energy-playtime-10]
    public void Hint_ShowsBothRanges_HelpSays20()
    {
        Assert.StartsWith("Sets energy to 5-7 (4-8 if that shows fewer than 20 songs).", LibraryViewModel.CompatibleHint(null, null, 6, R1));
        Assert.StartsWith("Sets energy to 1-2 (1-3 if that shows fewer than 20 songs).", LibraryViewModel.CompatibleHint(null, null, 1, R1));
        Assert.DoesNotContain("1 energy (2", Messages.AutoFilterCompatibleHelp);
        Assert.Contains("If fewer than 20 songs show, the range goes one wider.", Messages.CompatibleEnergyRangeHelp);
    }

    [Fact] // [EDGE-compat-energy-playtime-29]
    public void HeaderLeft_PlusWhenSongsToPlayHaveNoLength()
    {
        Assert.Equal("5:00+ left", Format.Left(TimeSpan.FromMinutes(5), true));
        Assert.Equal("?:?? left", Format.Left(null, true));
        var s = Snap(true, Row(null), Row(null), Row(null)) with { RemainingKnown = TimeSpan.Zero, RemainingUnknown = 3 };
        Assert.Equal("0:00+ left", QueueViewModel.Remaining(s));
        Assert.Equal("?:?? left", QueueViewModel.Remaining(s with { LibraryLoaded = false }));
    }

    [Fact] // [AC-compat-energy-playtime-4]
    public void TourText_NamesFilterCompatible()
    {
        Assert.Equal("Plays top to bottom. Drag to reorder, double-click a song to play it now, right-click for Filter compatible. With Filter compatible on in Settings, one right-click shows the songs that mix well with it. Once queued songs have energy, a line above shows how the set rises and falls.", Messages.TourQueueBody);
        Assert.Equal("Your mods, the autoplay delay, the emotes on Play and Stop, the expression after each song starts, and Filter compatible on right-click and when adding songs, split into tabs. /pickles play, next, prev and stop work from chat. \"Show the tour again\" is on the Help tab.", Messages.TourSettingsBody);   // [AC-settings-tabs-9]
        Assert.Contains("With Filter compatible on (in Settings)", Messages.TourSongsBody);
    }
}
