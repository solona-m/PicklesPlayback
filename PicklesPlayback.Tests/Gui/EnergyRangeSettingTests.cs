using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The Energy either side setting: how far Filter compatible reaches in energy.</summary>
public class EnergyRangeSettingTests
{
    // n songs "S0".."Sn-1" at 120 BPM with the given energy and key
    private static SongLibrary Many(int n, int energy, string key = "8B C") =>
        Lib(Mod("M", G("M", "P", new[] { OffOpt() }.Concat(Enumerable.Range(0, n).Select(i => S($"S{i} - x [E{energy}] (120 BPM) [{key}]"))).ToArray())));

    private static (int, int) EnergyAfter(SongLibrary lib, int? bpm, string? code, int? energy, int range, Action<LibraryViewModel>? setup = null)
    {
        var vm = new LibraryViewModel(_ => { });
        setup?.Invoke(vm);
        vm.FilterCompatible(lib, bpm, code, energy, range);
        return (vm.EnergyMin, vm.EnergyMax);
    }

    private static QueueRow Row(int? bpm = null, string? code = null, int? energy = null) =>
        new(Guid.NewGuid(), new SongKey("M", "P", "x"), "x", "", "x", null, code, EntryStatus.Ok, null, false, false, bpm, energy);

    private static string Src(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    // ---------------------------------------------------------------- config and controller

    [Fact] // [AC-energy-range-setting-1][EDGE-energy-range-setting-5]
    public void Config_EnergyRange_Default3_MissingKey3_Clamped()
    {
        Assert.Equal(3, new Configuration().CompatibleEnergyRange);
        Assert.Equal(9, Configuration.MaxCompatibleEnergyRange);
        Assert.Equal(3, JsonConvert.DeserializeObject<Configuration>("{\"Version\": 1}")!.CompatibleEnergyRange);
        Assert.Equal(5, JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(new Configuration { CompatibleEnergyRange = 5 }))!.CompatibleEnergyRange);
        foreach (var (raw, want) in new[] { (-2, 0), (12, 9), (0, 0), (9, 9) })
        {
            var c = JsonConvert.DeserializeObject<Configuration>($"{{\"Version\": 1, \"CompatibleEnergyRange\": {raw}}}")!;
            c.Clamp();
            Assert.Equal(want, c.CompatibleEnergyRange);
        }
        Assert.Equal(3, ControllerSnapshot.Initial.CompatibleEnergyRange);
    }

    [Fact] // [AC-energy-range-setting-6]
    public void Controller_SetEnergyRange_SnapshotAndThrottledSave()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;
        r.Controller.Post(new Edit.SetCompatibleEnergyRange(3));   // same value
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(saves, r.Saves);
        r.Controller.Post(new Edit.SetCompatibleEnergyRange(5));
        r.Update();
        Assert.Equal(5, r.Snap.CompatibleEnergyRange);
        Assert.Equal(5, r.Config.CompatibleEnergyRange);
        r.Controller.Post(new Edit.SetCompatibleEnergyRange(6));
        r.Update();
        r.Controller.Post(new Edit.SetCompatibleEnergyRange(4));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.InRange(r.Saves - saves, 1, 2);   // throttled: never one per change
        Assert.True(r.SaveTimes.Zip(r.SaveTimes.Skip(1), (a, b) => b - a).All(d => d >= PlaybackController.SaveInterval));
        Assert.Equal(4, r.Config.CompatibleEnergyRange);
    }

    // ---------------------------------------------------------------- the range in Filter compatible

    [Fact] // [AC-energy-range-setting-2]
    public void FilterCompatible_DefaultRange_Is3EitherSide()
    {
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(Many(20, 5), 120, "8B", 5, 3);
        Assert.Equal((2, 8), (vm.EnergyMin, vm.EnergyMax));
        Assert.Equal((110, 130), (vm.BpmMin, vm.BpmMax));
        Assert.True(vm.Compatible);
        Assert.Equal((2, 8), EnergyAfter(SongLibrary.Empty, null, null, 5, Configuration.DefaultCompatibleEnergyRange));
    }

    [Fact] // [AC-energy-range-setting-2][EDGE-energy-range-setting-11]
    public void AutoAdd_UsesFrameRange()
    {
        var lib = Many(20, 5);
        var song = lib.Songs[0];
        var vm = new LibraryViewModel(_ => { });
        vm.UseQueueState(true, 3, 0, true);
        vm.Add(lib, song.Key);
        Assert.Equal((2, 8), (vm.EnergyMin, vm.EnergyMax));

        vm = new LibraryViewModel(_ => { });
        vm.UseQueueState(true, 0, 0, true);
        vm.Add(lib, song.Key);
        Assert.Equal((5, 5), (vm.EnergyMin, vm.EnergyMax));

        vm = new LibraryViewModel(_ => { });
        vm.UseQueueState(true, 3, 0, true);
        vm.OpenMenu(new LibraryRow(LibraryViewModel.FolderKeyOf(song.Key), song.Parsed.Base, 1, true, song));
        vm.QueueAtEnd(lib);
        Assert.Equal((2, 8), (vm.EnergyMin, vm.EnergyMax));
    }

    [Fact] // [AC-energy-range-setting-2][EDGE-energy-range-setting-10]
    public void MainWindow_PassesSnapshotRange()
    {
        var src = Src("MainWindow.cs");
        const string filter = "library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange";
        Assert.Equal(2, Regex.Matches(src, Regex.Escape(filter)).Count);   // the menu item and QueueRightClick
        Assert.Contains("LibraryViewModel.CompatibleHint(row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange)", src);
        Assert.Contains("if (queue.RightClick(row, s.AutoFilterCompatible)) " + filter + ", reopen: false);", src);   // [EDGE-shift-select-mini-mode-70] automatic: closed folders stay closed
        int state = src.IndexOf("library.UseQueueState(s.AutoFilterCompatible, s.CompatibleEnergyRange, s.Queue.Count, QueueViewModel.NextLandsAtEnd(s));", StringComparison.Ordinal);
        Assert.True(state >= 0 && state < src.IndexOf("library.Rows(", state, StringComparison.Ordinal));
    }

    [Fact] // [EDGE-energy-range-setting-10]
    public void FilterCompatible_EmptyLibrary_UsesGivenRange_NoWiden()
    {
        Assert.Equal((1, 10), EnergyAfter(SongLibrary.Empty, null, null, 5, 5));
        Assert.Equal((2, 8), EnergyAfter(SongLibrary.Empty, null, null, 5, 3));
        var snap = ControllerSnapshot.Initial with { CompatibleEnergyRange = 4 };
        var row = Row(energy: 5);
        var qvm = new QueueViewModel(_ => { }, _ => { });
        var vm = new LibraryViewModel(_ => { });
        Assert.True(qvm.RightClick(row, true));
        vm.FilterCompatible(SongLibrary.Empty, row.Bpm, row.Code, row.Energy, snap.CompatibleEnergyRange);
        Assert.Equal((1, 9), (vm.EnergyMin, vm.EnergyMax));
    }

    [Fact] // [AC-energy-range-setting-3][EDGE-energy-range-setting-13]
    public void Widen_DefaultRange_GoesToFour()
    {
        Assert.Equal(4, LibraryViewModel.WideEnergyRange(3));
        Assert.Equal((2, 8), EnergyAfter(Many(20, 5), 120, "8B", 5, 3));
        Assert.Equal((1, 9), EnergyAfter(Many(19, 5), 120, "8B", 5, 3));
        Assert.Equal((1, 9), EnergyAfter(Many(3, 5), 120, "8B", 5, 3));   // no third step
    }

    [Fact] // [AC-energy-range-setting-3][EDGE-energy-range-setting-9]
    public void RangeChange_DoesNotReapply_NextRunUsesIt()
    {
        var lib = Many(20, 5);
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(lib, 120, "8B", 5, 3);
        Assert.Equal((2, 8), (vm.EnergyMin, vm.EnergyMax));
        vm.UseQueueState(true, 1, 0, true);
        vm.Rows(lib);
        Assert.Equal((2, 8), (vm.EnergyMin, vm.EnergyMax));
        vm.FilterCompatible(lib, 120, "8B", 5, 1);
        Assert.Equal((4, 6), (vm.EnergyMin, vm.EnergyMax));
    }

    [Fact] // [AC-energy-range-setting-4][EDGE-energy-range-setting-4]
    public void Range0_ExactEnergy_WidensToOne()
    {
        Assert.Equal(1, LibraryViewModel.WideEnergyRange(0));
        var lib = Many(20, 5);
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(lib, 120, "8B", 5, 0);
        Assert.Equal((5, 5), (vm.EnergyMin, vm.EnergyMax));
        Assert.Equal(20, vm.Rows(lib).Count(s => s.Parsed.Energy == 5));
        Assert.Equal((4, 6), EnergyAfter(Many(19, 5), 120, "8B", 5, 0));
    }

    [Fact] // [AC-energy-range-setting-5][EDGE-energy-range-setting-4]
    public void Hint_UsesRange_SingleValueAtZero()
    {
        Assert.Equal("Sets energy to 2-8 (1-9 if that shows fewer than 20 songs). This song has no BPM, so the BPM range is cleared. This song has no key, so the key filter is cleared. Songs with no energy are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(null, null, 5, 3));
        Assert.Equal("Sets BPM to 110-130, energy to 2-8 (1-9 if that shows fewer than 20 songs) and keys to 8B plus compatible keys. Songs with no BPM, key or energy are hidden. Name and artist stay.",
            LibraryViewModel.CompatibleHint(120, "8B", 5, 3));
        Assert.StartsWith("Sets energy to 5 (4-6 if that shows fewer than 20 songs).", LibraryViewModel.CompatibleHint(null, null, 5, 0));
        Assert.StartsWith("Sets energy to 1 (1-2 if that shows fewer than 20 songs).", LibraryViewModel.CompatibleHint(null, null, 1, 0));
    }

    [Fact] // [AC-energy-range-setting-5][EDGE-energy-range-setting-2][EDGE-energy-range-setting-3]
    public void Hint_NoBracket_WhenWideIsSame()
    {
        Assert.Equal("Sets energy to 1-10. This song has no BPM, so the BPM range is cleared. This song has no key, so the key filter is cleared. Songs with no energy are hidden. Name and artist stay.", LibraryViewModel.CompatibleHint(null, null, 5, 9));
        Assert.StartsWith("Sets energy to 1-10.", LibraryViewModel.CompatibleHint(null, null, 5, 5));
        Assert.StartsWith("Sets energy to 1-9 (1-10 if that shows fewer than 20 songs).", LibraryViewModel.CompatibleHint(null, null, 5, 4));
    }

    [Fact] // [EDGE-energy-range-setting-1]
    public void DefaultRange_ClampedAtEnds()
    {
        foreach (var (e, wide, narrow) in new[] { (1, (1, 5), (1, 4)), (2, (1, 6), (1, 5)), (9, (5, 10), (6, 10)), (10, (6, 10), (7, 10)) })
        {
            Assert.Equal(wide, EnergyAfter(Many(1, e), null, null, e, 3));            // one song: always widened
            Assert.Equal(narrow, EnergyAfter(SongLibrary.Empty, null, null, e, 3));   // not loaded: never widened
        }
    }

    [Fact] // [EDGE-energy-range-setting-2]
    public void Range9_AlwaysOneToTen_StillHidesNoEnergy()
    {
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("S0 - x [E5] (120 BPM) [8B C]"), S("U - x (120 BPM) [8B C]"))));
        var vm = new LibraryViewModel(_ => { });
        vm.FilterCompatible(lib, 120, "8B", 5, 9);
        Assert.Equal((1, 10), (vm.EnergyMin, vm.EnergyMax));
        Assert.DoesNotContain("U", vm.Rows(lib).Select(s => s.Parsed.Primary));
        Assert.Equal((1, 10), EnergyAfter(Many(1, 1), null, null, 1, 9));
        Assert.Equal((1, 10), EnergyAfter(Many(1, 10), null, null, 10, 9));
    }

    [Fact] // [EDGE-energy-range-setting-3]
    public void NarrowEqualsWide_SameResult()
    {
        Assert.Equal((1, 10), EnergyAfter(Many(1, 5), null, null, 5, 5));
        Assert.Equal((1, 10), EnergyAfter(Many(1, 5), null, null, 5, 4));    // widened
        Assert.Equal((1, 9), EnergyAfter(Many(20, 5), null, null, 5, 4));
    }

    [Fact] // [EDGE-energy-range-setting-6]
    public void OutOfRangeValues_Clamped()
    {
        Assert.Equal((5, 5), EnergyAfter(Many(20, 5), 120, "8B", 5, -1));
        Assert.Equal((1, 10), EnergyAfter(Many(20, 5), 120, "8B", 5, 50));
        Assert.StartsWith("Sets energy to 5 (", LibraryViewModel.CompatibleHint(null, null, 5, -1));
        Assert.Equal(1, LibraryViewModel.WideEnergyRange(-5));
        Assert.Equal(10, LibraryViewModel.WideEnergyRange(9));

        using var r = new ControllerRig();
        r.Start();
        r.Controller.Post(new Edit.SetCompatibleEnergyRange(99));
        r.Update();
        Assert.Equal(9, r.Snap.CompatibleEnergyRange);
        r.Controller.Post(new Edit.SetCompatibleEnergyRange(-1));
        r.Update();
        Assert.Equal(0, r.Snap.CompatibleEnergyRange);
    }

    [Fact] // [EDGE-energy-range-setting-12]
    public void NoEnergyOrBlocked_RangeIgnored()
    {
        foreach (int r in new[] { 0, 3, 9 })
        {
            Assert.Equal((0, 0), EnergyAfter(Many(1, 5), 120, "8B", null, r));
            Assert.Equal((2, 3), EnergyAfter(Many(1, 5), null, null, null, r, vm => vm.SetEnergy(2, 3)));
            Assert.Equal(LibraryViewModel.CompatibleHint(120, null, null, 1), LibraryViewModel.CompatibleHint(120, null, null, r));
        }
    }

    [Fact] // [EDGE-energy-range-setting-15]
    public void ManualMenuItem_UsesRange_WhenAutoOff()
    {
        Assert.False(new QueueViewModel(_ => { }, _ => { }).RightClick(Row(energy: 5), false));
        var menuLine = Src("MainWindow.cs").Split('\n')
            .Single(l => l.Contains("library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange)") && !l.Contains("queue.RightClick"));
        Assert.DoesNotContain("AutoFilterCompatible", menuLine);
        Assert.Equal((3, 7), EnergyAfter(Many(20, 5), 120, "8B", 5, 2));
    }

    // ---------------------------------------------------------------- settings

    [Fact] // [AC-energy-range-setting-1][EDGE-energy-range-setting-15][AC-settings-tabs-7]
    public void SettingsWindow_EnergyRangeSlider_Placement()
    {
        var src = Src("SettingsWindow.cs");
        int heading = Needle.At(src, "Shiny.SectionHeading(p, Strings.Settings.HeadFilterCompatible);");
        int help = Needle.At(src, "Shiny.HelpMarker(p, Messages.AutoFilterCompatibleHelp);");
        int start = Needle.At(src, "int range = vm.EnergyRange;");
        int slider = Needle.At(src, "ImGui.SliderInt(Strings.Settings.EnergyRangeSlider, ref range, 0, Configuration.MaxCompatibleEnergyRange, \"%d\", ImGuiSliderFlags.AlwaysClamp)) vm.EnergyRangeChanged(range);");
        int commit = Needle.At(src, "if (ImGui.IsItemDeactivatedAfterEdit()) vm.EnergyRangeDeactivated(s);");
        const string rangeHelp = "Shiny.HelpMarker(p, Messages.CompatibleEnergyRangeHelp);";
        int end = Needle.At(src, rangeHelp);
        int tabEnd = Needle.At(src, "private void DrawCharacterTab(");   // [AC-settings-tabs-2] the Playback tab ends here
        Assert.True(Needle.At(src, "private void DrawPlaybackTab(") < heading);
        Assert.True(heading >= 0 && heading < help && help < start && start < slider && slider < commit && commit < end && end < tabEnd, "heading, help, slider, commit, help, end of the Playback tab");

        Assert.DoesNotContain("Disabled", src[heading..tabEnd]);   // never greyed out, auto on or off
        var block = src[start..(end + rangeHelp.Length)];
        Assert.DoesNotContain("s.AutoFilterCompatible", block);
        Assert.DoesNotMatch(@"\bauto\b", block);
        Assert.Equal("Energy either side", Messages.CompatibleEnergyRangeLabel);
    }

    [Fact] // [AC-energy-range-setting-6][EDGE-energy-range-setting-7][EDGE-settings-tabs-7]
    public void SettingsVm_RangeDrag_NoPostUntilRelease_OnePost()
    {
        var edits = new List<EditCommand>();
        var vm = new SettingsViewModel(edits.Add);
        vm.Sync(ControllerSnapshot.Initial);
        foreach (int v in new[] { 4, 5, 6 })
        {
            vm.EnergyRangeChanged(v);
            vm.Sync(ControllerSnapshot.Initial);
        }
        Assert.Empty(edits);
        Assert.Equal(6, vm.EnergyRange);
        vm.EnergyRangeDeactivated(ControllerSnapshot.Initial);
        Assert.Equal(new Edit.SetCompatibleEnergyRange(6), Assert.Single(edits));
        vm.EnergyRangeDeactivated(ControllerSnapshot.Initial);
        Assert.Single(edits);

        vm.EnergyRangeChanged(15);
        Assert.Equal(9, vm.EnergyRange);
        vm.EnergyRangeChanged(-3);
        Assert.Equal(0, vm.EnergyRange);
    }

    [Fact] // [AC-energy-range-setting-6]
    public void SettingsVm_RangeReleasedOnSameValue_NoPost()
    {
        var edits = new List<EditCommand>();
        var vm = new SettingsViewModel(edits.Add);
        vm.Sync(ControllerSnapshot.Initial);
        vm.EnergyRangeChanged(3);
        vm.EnergyRangeDeactivated(ControllerSnapshot.Initial);
        Assert.Empty(edits);
    }

    [Fact] // [EDGE-energy-range-setting-8]
    public void SettingsVm_Sync_FollowsSnapshotOnlyWhenIdle()
    {
        var vm = new SettingsViewModel(_ => { });
        var seven = ControllerSnapshot.Initial with { CompatibleEnergyRange = 7 };
        vm.Sync(seven);
        Assert.Equal(7, vm.EnergyRange);
        vm.EnergyRangeChanged(2);
        vm.Sync(seven);
        Assert.Equal(2, vm.EnergyRange);
        vm.EnergyRangeDeactivated(seven);
        vm.Sync(ControllerSnapshot.Initial with { CompatibleEnergyRange = 2 });
        Assert.Equal(2, vm.EnergyRange);
    }

    [Fact] // [EDGE-energy-range-setting-8] QA: closing Settings mid-drag must not leave an unsaved value showing
    public void SettingsVm_WindowClosedMidDrag_ShowsSavedValuesAgain()
    {
        var edits = new List<EditCommand>();
        var vm = new SettingsViewModel(edits.Add);
        vm.Sync(ControllerSnapshot.Initial);
        vm.EnergyRangeChanged(7);
        vm.DelayChanged(9f);
        vm.WindowClosed();
        vm.Sync(ControllerSnapshot.Initial);
        Assert.Equal(3, vm.EnergyRange);
        Assert.Equal(ControllerSnapshot.Initial.DelaySeconds, vm.Delay);
        vm.EnergyRangeDeactivated(ControllerSnapshot.Initial);
        vm.DelayDeactivated(ControllerSnapshot.Initial);
        Assert.Empty(edits);
        var window = Src("SettingsWindow.cs");
        Assert.Contains("vm.WindowClosed();", LogSaveButtonTests.Body(window, "public override void OnClose()"));
        Assert.DoesNotContain("Reset()", LogSaveButtonTests.Body(window, "public override void PostDraw()"));
    }

    [Fact] // [AC-energy-range-setting-7]
    public void HelpAndReadme_DescribeConfigurableRange()
    {
        Assert.Equal("Right-clicking a queued song, or adding songs to the end of the queue, shows songs that mix well with it: within 10 BPM, the energy range below and a compatible key. Songs missing any of these are hidden.",
            Messages.AutoFilterCompatibleHelp);   // [AC-settings-tabs-5]
        Assert.Equal("How far energy can be from the song, either side: 3 shows 2-8 for a song at 5. If fewer than 20 songs show, the range goes one wider. Also used by the queue menu's Filter compatible.",
            Messages.CompatibleEnergyRangeHelp);
        Assert.DoesNotContain("1 energy (2", Messages.AutoFilterCompatibleHelp);
        var readme = Regex.Replace(File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "README.md")), @"\s+", " ");
        Assert.Contains("within 10 BPM and the Energy either side setting (3 by default, one wider if fewer than 20 songs show)", readme);
        Assert.Contains("its Energy either side setting (0 to 9, 3 by default; 0 shows only the same energy)", readme);
        Assert.DoesNotContain("1 energy (2 if fewer than 20 songs show)", readme);
    }
}
