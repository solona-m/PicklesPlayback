using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using Xunit;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

public class CueControllerTests
{
    /// <summary>A rig with the Pickles pack installed next to the song mod.</summary>
    internal static ControllerRig PicklesRig(bool tick = true)
    {
        var r = new ControllerRig();
        CueModCatalogTests.WritePickles(r.Mods);
        r.Pen.List!["Pickles"] = "DJ Pickles Base Mod Pack";
        if (tick) r.Config.CueMods.Add(new CueModData { ModDirectory = "Pickles" });
        return r;
    }

    [Fact] // [AC-dances-vfx-1][AC-dances-vfx-2]
    public void Controller_CueModsScopeAndCatalog_RefusalsFromMessages()
    {
        using var r = PicklesRig(tick: false);
        r.Config.SongModDirectories.Add("Muzik");
        r.Config.SongModsChosen = true;
        r.Start();
        Assert.True(r.Snap.Cues.Catalog.IsEmpty);
        Assert.Empty(r.Snap.Cues.Choices);   // only chosen mods read so far: nothing found yet
        Assert.False(r.Snap.Cues.FullScanDone);

        // A full look lists Pickles, tagged suggested, never ticked.
        r.Controller.Post(new Edit.Rescan(true));
        r.Update(3);
        var found = Assert.Single(r.Snap.Cues.Choices);
        Assert.Equal(("Pickles", false, true), (found.Directory, found.Ticked, found.Suggested));
        Assert.Empty(r.Config.CueMods);

        // Ticking adds it to the catalog at once and to every chosen-only re-read after.
        r.Controller.Post(new Edit.SetCueMods(new[] { "Pickles" }));
        r.Update(3);
        Assert.Equal(new[] { "Pickles" }, r.Config.CueMods.Select(m => m.ModDirectory));
        Assert.Equal(CueRole.Dance, r.Snap.Cues.Catalog.Find("Pickles", "Dances")!.Role);
        int scans = r.Scans;
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        Assert.Equal(scans + 1, r.Scans);
        Assert.Contains("Pickles", r.Snap.Cues.Catalog.Mods.Select(m => m.Directory));

        // Roles: an override, back to the guess, and a locked group that can't change.
        r.Controller.Post(new Edit.SetCueRole("Pickles", "Idle", CueRole.Dance));
        r.Controller.Post(new Edit.SetCueRole("Pickles", "Required to Play Music", CueRole.Vfx));
        r.Update();
        Assert.Equal(CueRole.Dance, r.Snap.Cues.Catalog.Find("Pickles", "Idle")!.Role);
        Assert.Equal(CueRole.LeaveAlone, r.Snap.Cues.Catalog.Find("Pickles", "Required to Play Music")!.Role);
        Assert.Equal(new[] { "Idle" }, r.Config.CueMods[0].Roles.Select(x => x.GroupName));
        r.Controller.Post(new Edit.SetCueRole("Pickles", "Idle", null));
        r.Update();
        Assert.Empty(r.Config.CueMods[0].Roles);

        // Caps refuse with the Messages text.
        r.Controller.Post(new Edit.SetCueMods(Enumerable.Range(0, Configuration.MaxCueMods + 1).Select(i => "m" + i).ToList()));
        r.Update();
        Assert.Equal(Messages.TooManyCueMods(Configuration.MaxCueMods), r.Snap.EditMessage);
        Assert.Equal(new[] { "Pickles" }, r.Config.CueMods.Select(m => m.ModDirectory));

        // Toggles.
        r.Controller.Post(new Edit.SetCueRerunEmote(false));
        r.Update();
        Assert.False(r.Snap.Cues.RerunEmote);

        // An Edited event for a ticked cue mod schedules a re-read.
        scans = r.Scans;
        r.Pen.EditedMods.Add("Pickles");
        r.Update();
        r.Wait(PlaybackController.ChangeQuiet.TotalSeconds + 1);
        Assert.Equal(scans + 1, r.Scans);
    }

    [Fact] // [AC-dances-vfx-1][AC-dances-vfx-2]
    public void SettingsVm_CueChecklist_SuggestedTaggedNotTicked_RoleCombo_Toggles_Rescan()
    {
        var posted = new List<Edit>();
        var vm = new SettingsViewModel(posted.Add);
        CueModChoice C(string dir, bool ticked, bool suggested, bool song = false, int options = 0) =>
            new(dir, dir, ticked, suggested, false, song, song ? 30 : 0, 2, Array.Empty<CueGroup>(), options);
        var choices = new[] { C("Zed", false, false, options: 5), C("Pickles", true, true), C("Alpha", false, true, song: true, options: 3), C("Beta", false, false) };
        // Every choice, most dances and VFX first, then by name: ticked or suggested doesn't move a row.
        Assert.Equal(new[] { "Zed", "Alpha", "Beta", "Pickles" }, SettingsViewModel.CuePickerOrder(choices).Select(c => c.Directory));
        Assert.Equal("song mod · 30 songs · dances & VFX: 3 · suggested", SettingsViewModel.CueModNote(choices[2]));
        Assert.Equal("song mod · 30 songs · suggested", SettingsViewModel.CueModNote(choices[2], withCount: false));
        // Ticked but not read yet (no groups): no count, rather than a wrong 0.
        Assert.Equal("", SettingsViewModel.CueModNote(choices[1]));
        Assert.Null(SettingsViewModel.CueCountCell(choices[1]));

        var snap = ControllerSnapshot.Initial with { Cue = CueView.Empty with { Choices = choices } };
        vm.ToggleCueMod(snap, "Alpha");
        vm.ToggleCueMod(snap, "Pickles");
        Assert.Equal(new[] { "Pickles", "Alpha" }, ((Edit.SetCueMods)posted[0]).ModDirectories);
        Assert.Empty(((Edit.SetCueMods)posted[1]).ModDirectories);

        var g = new CueGroup("Pickles", "Idle", GroupType.Single, CueRole.LeaveAlone, false, true, Array.Empty<CueOption>(), null, Array.Empty<string>(), CueRole.LeaveAlone);
        vm.PickRole(g, CueRole.Dance);
        vm.PickRole(g with { Role = CueRole.Dance, Guessed = false }, CueRole.LeaveAlone);
        Assert.Equal(new Edit.SetCueRole("Pickles", "Idle", CueRole.Dance), posted[2]);
        Assert.Equal(new Edit.SetCueRole("Pickles", "Idle", null), posted[3]);   // the guess again: override cleared

        vm.ToggleCueRerun(snap);
        vm.Rescan(true);
        Assert.Equal(new Edit[] { new Edit.SetCueRerunEmote(false), new Edit.Rescan(true) }, posted.Skip(4));

        var opts = new[] { new CueOption("A", Array.Empty<string>(), true), new CueOption("B", Array.Empty<string>(), true) };
        Assert.Equal("1 option, always on", SettingsViewModel.CueGroupInfo(g with { Locked = true, Options = opts.Take(1).ToList() }));
        Assert.Equal("2 options · no Off", SettingsViewModel.CueGroupInfo(g with { Role = CueRole.Dance, Options = opts }));
        Assert.Equal("2 options · pick any number", SettingsViewModel.CueGroupInfo(g with { Type = GroupType.Multi, Role = CueRole.Vfx, Options = opts }));
    }

    [Fact] // [EDGE-dances-vfx-14]
    public void SettingsSource_NoRestoreOnStopCheckbox()
    {
        string root = PlayEmoteTests.SourceRoot();
        string settings = File.ReadAllText(Path.Combine(root, "Gui", "SettingsWindow.cs"));
        Assert.DoesNotContain("cuerestore", settings);
        Assert.DoesNotContain("RestoreOnStop", settings);
        Assert.Contains("RerunEmoteCheck", settings);   // the one Dances & VFX checkbox left
        foreach (var json in Directory.GetFiles(Path.Combine(root, "Localization"), "*.json"))
            Assert.DoesNotContain("Cue.RestoreOnStop", File.ReadAllText(json));
    }
}
