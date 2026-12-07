using System.Numerics;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;

namespace PicklesPlayback.Tests.Gui;

public class EnergyShapeTests
{
    [Fact] // [AC-energy-score-9] [EDGE-energy-score-30]
    public void EnergyShape_Geometry()
    {
        // Fewer than two known: hidden.
        Assert.True(EnergyShape.Layout(new int?[] { 5, null, null }, 0, Vector2.Zero, 200, 40).IsHidden);
        Assert.True(EnergyShape.Layout(System.Array.Empty<int?>(), -1, Vector2.Zero, 200, 40).IsHidden);

        // A gap splits the line; energy 10 is above energy 1; the marker sits on the playing song.
        var l = EnergyShape.Layout(new int?[] { 1, 10, null, 4, 6 }, 3, new Vector2(10, 20), 200, 40);
        Assert.Equal(2, l.Runs.Count);
        Assert.Equal(2, l.Runs[0].Count);
        Assert.True(l.Runs[0][1].Y < l.Runs[0][0].Y);
        Assert.Equal(4, l.Dots.Count);
        Assert.Equal(EnergyShape.XOf(3, 5, 10, 200, 3), l.MarkerX);
        Assert.All(l.Runs.SelectMany(r => r), pt => Assert.InRange(pt.X, 10, 210));

        // Idle: no marker.
        Assert.Null(EnergyShape.Layout(new int?[] { 3, 7 }, -1, Vector2.Zero, 100, 30).MarkerX);

        // A long queue fits the width; dots drop out when songs are too close together.
        var many = Enumerable.Range(0, 500).Select(i => (int?)(i % 10 + 1)).ToArray();
        var lm = EnergyShape.Layout(many, 499, Vector2.Zero, 300, 30);
        Assert.Single(lm.Runs);
        Assert.Empty(lm.Dots);
        Assert.All(lm.Runs[0], pt => Assert.InRange(pt.X, 0, 300));
        Assert.Equal(297, lm.MarkerX!.Value, 3);

        // Scattered known songs in a long queue: each lone one keeps its dot, so the line is never blank.
        var sparse = Enumerable.Range(0, 200).Select(i => i % 10 == 0 ? (int?)5 : null).ToArray();
        var ls = EnergyShape.Layout(sparse, 0, Vector2.Zero, 400, 30);
        Assert.Equal(20, ls.Dots.Count);
        var alt = Enumerable.Range(0, 1000).Select(i => i % 2 == 0 ? (int?)3 : null).ToArray();
        Assert.Equal(500, EnergyShape.Layout(alt, -1, Vector2.Zero, 400, 30).Dots.Count);
        Assert.Empty(lm.Dots); // a joined run still drops its dots when crowded

        // Non-finite sizes hide the line.
        Assert.True(EnergyShape.Layout(many, 0, Vector2.Zero, float.NaN, 30).IsHidden);
        Assert.True(EnergyShape.Layout(many, 0, Vector2.Zero, 300, float.PositiveInfinity).IsHidden);
    }

    [Fact] // [AC-energy-score-8] [AC-energy-score-9]
    public void QueueViewModel_SetEnergyAndEnergies()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        QueueRow R(int? e, bool current = false) =>
            new(Guid.NewGuid(), new SongKey("M", "G", "x"), "x", "", "x", null, null, EntryStatus.Ok, null, current, false, null, e);
        var rows = new[] { R(3), R(null, current: true), R(8) };
        var s = ControllerSnapshot.Initial with { Queue = rows };
        var (energies, current) = vm.Energies(s);
        Assert.Equal(new int?[] { 3, null, 8 }, energies);
        Assert.Equal(1, current);
        Assert.Same(energies, vm.Energies(s).Energies); // cached per row list
        Assert.Equal(-1, vm.Energies(ControllerSnapshot.Initial with { Queue = new[] { R(2) } }).Current);
        // The layout is cached until the queue, the playing song or the size changes.
        var layout = vm.EnergyLayout(s, 200, 34);
        Assert.Same(layout, vm.EnergyLayout(s, 200, 34));
        Assert.NotSame(layout, vm.EnergyLayout(s, 300, 34));
        Assert.Equal("", Format.Energy(null));
        Assert.Equal("10", Format.Energy(10));
        Assert.Same(Format.Energy(7), Format.Energy(7));

        vm.SetEnergy(rows[0], 9);
        vm.SetEnergy(rows[0], null);
        Assert.Equal(new EditCommand[] { new EditCommand.SetEnergyOverride(new[] { rows[0].Key }, 9),
                                         new EditCommand.SetEnergyOverride(new[] { rows[0].Key }, null) },
                     edits, new EditComparer());
    }

    [Fact] // [AC-energy-score-7] [AC-energy-score-8]
    public void LibraryViewModel_EnergyFilterMenuAndOverrides()
    {
        var edits = new List<EditCommand>();
        var vm = new LibraryViewModel(edits.Add);
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("Low [E2]"), S("High [E9]"), S("None"))));
        Assert.Equal(3, vm.Rows(lib).Count);

        vm.SetEnergy(5, 0);
        Assert.Equal(new[] { "High" }, vm.Rows(lib).Select(s => s.Parsed.Base));
        Assert.True(vm.Filter.IsActive);
        vm.SetEnergy(-3, 99); // clamped to 0..10
        Assert.Equal((0, 10), (vm.EnergyMin, vm.EnergyMax));
        vm.ClearFilters();
        Assert.Equal((0, 0), (vm.EnergyMin, vm.EnergyMax));

        // New overrides re-filter; the same instance doesn't recompute.
        var ov = EnergyOverrides.From([new EnergyOverrideData { ModDirectory = "M", GroupName = "P", BaseName = "None", Energy = 7 }]);
        vm.SetEnergy(6, 0);
        vm.UseOverrides(ov);
        Assert.Equal(new[] { "High", "None" }, vm.Rows(lib).Select(s => s.Parsed.Base));
        int recomputes = vm.Recomputes;
        vm.UseOverrides(ov);
        vm.Rows(lib);
        Assert.Equal(recomputes, vm.Recomputes);
        var none = lib.Songs.Single(s => s.Parsed.Base == "None");
        Assert.Equal(7, vm.EnergyOf(none));
        Assert.True(vm.IsOverridden(none));
        Assert.Equal((7, true), vm.EnergyCell(none));
        Assert.Equal((9, false), vm.EnergyCell(lib.Songs.Single(s => s.Parsed.Base == "High")));
        Assert.Equal(((int?)null, false), vm.EnergyCell(Lib(Mod("M", G("M", "Q", OffOpt(), S("Bare")))).Songs[0]));

        // The menu posts one command for its songs and keeps the selection.
        vm.ClearFilters();
        vm.ToggleSelected(none.Key, false);
        vm.OpenMenu(new LibraryRow(LibraryViewModel.FolderKeyOf(none.Key), "None", 1, true, none));
        Assert.True(vm.MenuHasOverride(lib));
        vm.SetMenuEnergy(lib, 4);
        Assert.Contains(none.Key, vm.Selected);
        var cmd = Assert.IsType<EditCommand.SetEnergyOverride>(Assert.Single(edits));
        Assert.Equal(4, cmd.Energy);
        Assert.Equal(new[] { none.Key }, cmd.Keys);
        Assert.Null(vm.MenuRow);

        Assert.Contains("Your energy: 7", LibraryViewModel.EnergyTooltip(7, true));
        Assert.Contains("from the song name", LibraryViewModel.EnergyTooltip(2, false));
    }

    // Records holding lists compare by reference; compare the contents.
    private sealed class EditComparer : IEqualityComparer<EditCommand>
    {
        public bool Equals(EditCommand? a, EditCommand? b) =>
            a is EditCommand.SetEnergyOverride x && b is EditCommand.SetEnergyOverride y && x.Energy == y.Energy && x.Keys.SequenceEqual(y.Keys);
        public int GetHashCode(EditCommand e) => 0;
    }
}
