using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.Gui;

internal sealed class FakeUpdateControl : IModUpdateControl
{
    public UpdateStatus Status { get; set; } = new(UpdatePhase.Idle);
    public AppliedNotice? Notice { get; set; }
    public List<string> Calls { get; } = new();
    public Configuration? Config { get; set; }
    public void CheckNow() => Calls.Add("check");
    public void UpdateNow() => Calls.Add("now");
    public void ChooseCopy(string folder) => Calls.Add("copy " + folder);
    public void DismissNotice() { Calls.Add("dismiss"); Notice = null; }
    public void RemoveOldWings() => Calls.Add("old wings");
}

/// <summary>Settings → DJ mod updates, as its view model drives it.</summary>
public class ModUpdateViewModelTests
{
    private readonly Configuration config = new();
    private readonly FakeUpdateControl control = new();
    private int saves;
    private readonly ModUpdateViewModel vm;

    public ModUpdateViewModelTests()
    {
        control.Config = config;
        vm = new ModUpdateViewModel(control, config, () => saves++);
    }

    [Fact] // [AC-booth-realign-4]
    public void ReviewLineShowsOnlyWhenNeeded()
    {
        control.Status = new UpdateStatus(UpdatePhase.UpToDate);
        Assert.Null(vm.ReviewText);
        foreach (var phase in Enum.GetValues<UpdatePhase>())
        {
            control.Status = new UpdateStatus(phase, Review: 4);
            Assert.StartsWith("4 booth effects", vm.ReviewText);
        }
    }

    [Fact] // [AC-booth-realign-6]
    public void NoticeSaysHowManyBoothEffectsMoved()
    {
        control.Notice = new AppliedNotice("6.587", 6, true, "", [], [], 0, []);
        Assert.DoesNotContain(new ModUpdateNoticeViewModel(control).Lines, l => l.Text.Contains("booth"));
        control.Notice = control.Notice with { Rebased = 12 };
        Assert.Contains(new ModUpdateNoticeViewModel(control).Lines, l => l.Text == "Moved your booth pictures onto the current booth in 12 effects." && !l.Warn);
    }

    private static OldWingDance Dance(string name, bool fixable = true) => new(name, [], fixable);

    [Fact] // [AC-old-dance-wings-1]
    public void OldWingsOffer_ShowsOnlyWhenNothingIsPending()
    {
        foreach (var phase in Enum.GetValues<UpdatePhase>())
        {
            control.Status = new UpdateStatus(phase, OldWings: [Dance("Waltz"), Dance("Tango"), Dance("Kept", false)]);
            bool shown = phase is UpdatePhase.UpToDate or UpdatePhase.Applied or UpdatePhase.Failed;
            Assert.Equal(shown, vm.ShowRemoveOldWings);
            Assert.Equal(shown ? "2 dances you added still have the old wings, which show as a second pair: Waltz, Tango" : null, vm.OldWingsText);
        }
        control.Status = new UpdateStatus(UpdatePhase.UpToDate);
        Assert.False(vm.ShowRemoveOldWings);
        Assert.Null(vm.OldWingsText);
    }

    [Fact] // [AC-old-dance-wings-1]
    public void RemoveOldWings_CallsTheUpdater()
    {
        vm.RemoveOldWings();
        Assert.Equal(["old wings"], control.Calls);
    }

    [Fact] // [AC-old-dance-wings-6]
    public void KeptDances_SayWhatToDo()
    {
        control.Status = new UpdateStatus(UpdatePhase.UpToDate, OldWings: [Dance("Waltz", false)]);
        Assert.False(vm.ShowRemoveOldWings);
        Assert.Contains("Waltz", vm.OldWingsKeptText);
        Assert.Contains("Playlist Editor", vm.OldWingsKeptText);
    }

    [Fact] // [EDGE-old-dance-wings-22]
    public void LongLists_AreCapped_TipHasAll()
    {
        control.Status = new UpdateStatus(UpdatePhase.UpToDate, OldWings: Enumerable.Range(1, 30).Select(i => Dance($"Dance{i:00}")).ToList());
        Assert.StartsWith("30 dances", vm.OldWingsText);
        Assert.EndsWith("Dance08, …", vm.OldWingsText);
        Assert.EndsWith("Dance30", vm.RemoveOldWingsTip);
    }

    [Fact] // [AC-old-dance-wings-9] [EDGE-old-dance-wings-21]
    public void NoticeCountsDances_NotAsBoothPictures()
    {
        control.Notice = new AppliedNotice("6.588", 7, true, "", [], [], 0, [], OldWings: 3);
        Assert.Equal([("Removed the old wings from 3 dances.", false)], new ModUpdateNoticeViewModel(control).Lines);
    }

    [Theory] // [AC-dj-mod-autoupdate-11]
    [InlineData(UpdatePhase.Idle, false)]
    [InlineData(UpdatePhase.NotEnrolled, false)]
    [InlineData(UpdatePhase.UpToDate, false)]
    [InlineData(UpdatePhase.Ambiguous, true)]
    [InlineData(UpdatePhase.Unsupported, true)]
    [InlineData(UpdatePhase.NoMatch, true)]
    [InlineData(UpdatePhase.Failed, true)]
    public void StatusPerState(UpdatePhase phase, bool warn)
    {
        control.Status = new UpdateStatus(phase, Version: "6.46");
        var (text, w) = vm.StatusText();
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Equal(warn, w);
    }

    [Theory] // [AC-dj-mod-autoupdate-11]
    [InlineData(WaitReason.Song)]
    [InlineData(WaitReason.Editor)]
    [InlineData(WaitReason.Penumbra)]
    [InlineData(WaitReason.OtherTemp)]
    public void StatusPerWaitReason(WaitReason reason)
    {
        control.Status = new UpdateStatus(UpdatePhase.Waiting, reason, "Glamourer");
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusText().Text));
        if (reason == WaitReason.Editor) Assert.Equal(Strings.ModUpdate.WaitEditor, vm.StatusText().Text);
        if (reason == WaitReason.OtherTemp) Assert.Contains("Glamourer", vm.StatusText().Text);
    }

    [Fact] // [AC-dj-mod-autoupdate-11]
    public void EveryProblemHasItsOwnText()
    {
        foreach (var p in Enum.GetValues<UpdateProblem>().Where(p => p != UpdateProblem.None))
            Assert.False(string.IsNullOrWhiteSpace(ModUpdateViewModel.ProblemText(new UpdateStatus(UpdatePhase.Failed, Problem: p, NeedBytes: 5 << 20))));
        Assert.Contains("69", ModUpdateViewModel.ProblemText(new UpdateStatus(UpdatePhase.Failed, Problem: UpdateProblem.DiskFull, NeedBytes: 69L << 20)));
    }

    [Fact] // [AC-dj-mod-autoupdate-11]
    public void CheckNowDisabledWhileChecking()
    {
        control.Status = new UpdateStatus(UpdatePhase.Checking);
        Assert.False(vm.CheckNowEnabled);
        control.Status = new UpdateStatus(UpdatePhase.UpToDate);
        Assert.True(vm.CheckNowEnabled);
        vm.CheckNow();
        Assert.Equal(["check"], control.Calls);
    }

    [Fact] // [AC-dj-mod-autoupdate-11]
    public void UpdateNowOnlyWhenStagedAndAutoOff()
    {
        control.Status = new UpdateStatus(UpdatePhase.Ready, Version: "6.46");
        Assert.False(vm.ShowUpdateNow);
        config.ModUpdateAuto = false;
        Assert.True(vm.ShowUpdateNow);
        control.Status = new UpdateStatus(UpdatePhase.UpToDate);
        Assert.False(vm.ShowUpdateNow);
    }

    [Fact] // [AC-dj-mod-autoupdate-11] [EDGE-dj-mod-autoupdate-68]
    public void UpdateNowWarnsItClearsSourcesTempSetting()
    {
        control.Status = new UpdateStatus(UpdatePhase.Waiting, WaitReason.OtherTemp, "Glamourer", OverrideAvailable: true);
        Assert.True(vm.ShowUpdateNow);
        Assert.Contains("Glamourer", vm.UpdateNowWarning);
        control.Status = control.Status with { OverrideAvailable = false };
        Assert.False(vm.ShowUpdateNow);
    }

    [Fact] // [AC-dj-mod-autoupdate-11]
    public void CopyPickerOnlyWhenAmbiguous()
    {
        Assert.Empty(vm.Copies);
        control.Status = new UpdateStatus(UpdatePhase.Ambiguous, Copies: ["A", "B"]);
        Assert.Equal(["A", "B"], vm.Copies);
        vm.ChooseCopy("B");
        Assert.Contains("copy B", control.Calls);
    }

    [Fact] // [AC-dj-mod-autoupdate-11]
    public void TogglingPersistsAuto()
    {
        Assert.True(vm.Auto);
        vm.ToggleAuto();
        Assert.False(config.ModUpdateAuto);
        Assert.Equal(1, saves);
    }
}

/// <summary>The "DJ mod updated" strip.</summary>
public class ModUpdateNoticeTests
{
    private static AppliedNotice N(string notes = "New nebula.", bool same = false, IReadOnlyList<string>? panels = null) =>
        new("6.46", 3, same, notes, ["venue/nebula.avfx"], panels ?? [], 0, []);

    [Fact] // [AC-dj-mod-autoupdate-4]
    public void ShowsVersionNotesAndKeptList()
    {
        var c = new FakeUpdateControl { Notice = N() };
        var vm = new ModUpdateNoticeViewModel(c);
        Assert.True(vm.Visible);
        Assert.Contains("6.46", vm.Title);
        Assert.Contains(vm.Lines, l => l.Text == "New nebula.");
        Assert.Contains(vm.Lines, l => l.Text.Contains("venue/nebula.avfx", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-1]
    public void SameVersionShowsUpdateNumber()
    {
        var vm = new ModUpdateNoticeViewModel(new FakeUpdateControl { Notice = N(same: true) });
        Assert.Contains(string.Format(Strings.ModUpdate.NoticeSameVersionFmt, "6.46", 3), vm.Title);
    }

    [Fact] // [AC-dj-mod-autoupdate-7] [EDGE-dj-mod-autoupdate-30]
    public void ShowsRedoPictureLine()
    {
        var vm = new ModUpdateNoticeViewModel(new FakeUpdateControl { Notice = N(panels: ["table"]) });
        Assert.Contains(vm.Lines, l => l.Warn && l.Text == string.Format(Strings.ModUpdate.NoticePictureFmt, Strings.ModUpdate.PanelTable));
    }

    [Fact] // [AC-dj-mod-autoupdate-4]
    public void CloseMarksSeen()
    {
        using var env = ModUpdateEndToEndTestsAccess.Applied();
        Assert.NotNull(env.Updater.Notice);
        new ModUpdateNoticeViewModel(new ModUpdaterControl(env.Updater)).Close();
        Assert.Null(env.Updater.Notice);
        Assert.Equal(2, env.Config.ModUpdateNoticeSeenSeq);
    }

    [Fact] // [AC-dj-mod-autoupdate-4]
    public void NotShownAgainAfterSeen()
    {
        using var env = ModUpdateEndToEndTestsAccess.Applied();
        env.Updater.DismissNotice();
        env.Updater.CheckNow();
        env.Run();
        Assert.Null(env.Updater.Notice);
    }

    [Fact] // [AC-dj-mod-autoupdate-4]
    public void ChatLinePrintedOnce()
    {
        using var env = ModUpdateEndToEndTestsAccess.Applied();
        env.Updater.CheckNow();
        env.Run(8);
        Assert.Single(env.Chat);
        Assert.Contains("6.46", env.Chat[0]);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-37]
    public void NotesSanitisedAndCapped()
    {
        var raw = "Hi\u0007\u001b[31m there\n" + new string('x', 5000);
        var clean = ModUpdater.Sanitize(raw);
        Assert.DoesNotContain('\u0007', clean);
        Assert.DoesNotContain('\u001b', clean);
        Assert.Contains('\n', clean);
        Assert.True(clean.Length <= UpdateFormats.MaxNotes);
    }
}

internal static class ModUpdateEndToEndTestsAccess
{
    public static UpdateEnv Applied()
    {
        var env = PicklesPlayback.Tests.ModUpdate.ModUpdateEndToEndTests.Setup((_, f) => f["venue/nebula.avfx"] = B("nebula v2"));
        env.Run();
        return env;
    }
}
