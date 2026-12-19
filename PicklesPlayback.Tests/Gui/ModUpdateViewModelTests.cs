using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;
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
    public bool SetLink(string link)
    {
        Calls.Add("link");
        if (link.Length > 0 && !UpdateFormats.IsChannelUrl(link)) return false;
        if (Config != null) Config.ModUpdateLink = link;
        return true;
    }
    public void ChooseCopy(string folder) => Calls.Add("copy " + folder);
    public void DismissNotice() { Calls.Add("dismiss"); Notice = null; }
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
    public void LinkValidated()
    {
        vm.LinkInput = "https://dl.example.test/latest.json";
        vm.SaveLink();
        Assert.True(vm.LinkInvalid);
        Assert.Equal("", config.ModUpdateLink);
        vm.LinkInput = UpdateEnv.Link;
        vm.SaveLink();
        Assert.False(vm.LinkInvalid);
        Assert.Equal(UpdateEnv.Link, config.ModUpdateLink);
    }

    [Fact] // [AC-dj-mod-autoupdate-11] [EDGE-dj-mod-autoupdate-60]
    public void LinkMaskedAfterSave()
    {
        vm.LinkInput = "https://dl.example.test/u/abcdefgh1234/channel.json";
        vm.SaveLink();
        Assert.False(vm.EditingLink);
        Assert.DoesNotContain("abcdefgh1234", vm.MaskedLink);
        vm.ChangeLink();
        Assert.True(vm.EditingLink);
        Assert.Equal("", vm.LinkInput);   // never refilled with the saved link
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
