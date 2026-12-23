using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PicklesPlayback.Effects;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

internal sealed class FakeEffectControl : IEffectControl
{
    public EffectBrowserState State { get; set; } = EffectBrowserState.Empty;
    public EffectStatus Change { get; set; } = new(EffectPhase.Idle);
    public List<string> Calls { get; } = new();
    public void Load() => Calls.Add("load");
    public void Refresh() => Calls.Add("refresh");
    public bool Add(CatalogueEffect e) { Calls.Add("add " + e.OptionId); return true; }
    public bool Uninstall(string optionId, string name) { Calls.Add("uninstall " + optionId); UninstalledName = name; return true; }
    public string? UninstalledName { get; private set; }
    public void Cancel() => Calls.Add("cancel");
    public void Retry() => Calls.Add("retry");
    public void ApplyAnyway() => Calls.Add("anyway");
    public void Dismiss() => Calls.Add("dismiss");
    public string? Preview(string published, string? sha256, long maxBytes) { Calls.Add("preview " + published); return null; }
    public TryStatus Try { get; set; } = TryStatus.Idle;
    public TryBlock Block { get; set; }
    public long DownloadSize { get; set; } = 10;
    public void TryEffect(string optionId) => Calls.Add("try " + optionId);
    public void PlayAgain() => Calls.Add("again");
    public void StopTrying(TryEnd why) => Calls.Add("stop " + why);
    public TryBlock TryBlocked(string optionId) => Block;
    public long TryDownloadSize(string optionId) => DownloadSize;
}

public class EffectBrowserViewModelTests
{
    private static int n;

    private static CatalogueEffect Fx(string name, string menu, EffectSection section = EffectSection.Pickles, string desc = "",
                                     PreviewImage? still = null, PreviewClip? clip = null) =>
        new($"e6183464-954e-5233-a444-{++n:000000000000}", name, "11111111-1111-1111-1111-111111111111", menu, 1, new string('a', 64), 10,
            section == EffectSection.Untested ? "Square Enix" : "Pickles", "packages/6.586/x.zip", new string('a', 64), 10, still, clip, desc,
            (name + " " + menu + " " + desc).ToLowerInvariant(), null, section);

    private static EffectTarget Target(params (string Id, string Kind)[] records) =>
        new("C:/mods/DJ", "DJ", "DJ", "ident", "6.586",
            records.ToDictionary(r => r.Id, r => new EffectRecord(EffectRecord.Done, EffectRecord.Add, r.Kind, false, "g", "6.586", [], new Dictionary<string, string>())));

    private static EffectBrowserState State(IEnumerable<CatalogueEffect> fx, EffectTarget? target, Dictionary<string, EffectInfo>? info = null,
                                            EffectRefusal targetProblem = EffectRefusal.None) =>
        new(false, new Catalogue("6.586", "ident", fx.ToList(), 0), false, UpdateProblem.None, target, targetProblem,
            info ?? fx.ToDictionary(e => e.OptionId, _ => new EffectInfo(EffectState.NotInstalled, true, false, EffectRefusal.None)));

    [Fact] // [AC-effect-browser-1]
    public void Sections_EventJarsHiddenWhenNone()
    {
        var fx = new[] { Fx("Back Red", "v6 Back"), Fx("Ifrit flame", "V5 VFX", EffectSection.Untested) };
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State(fx, Target()) });
        Assert.Equal([Strings.Effects.SectionPickles, Strings.Effects.SectionUntested], vm.Sections().Select(s => s.Title));
        var withJar = fx.Append(Fx("Jar 1 - New Year's", "v6 Event Jars", EffectSection.Event)).ToList();
        vm = new EffectBrowserViewModel(new FakeEffectControl { State = State(withJar, Target()) });
        Assert.Equal([Strings.Effects.SectionPickles, Strings.Effects.SectionEvents, Strings.Effects.SectionUntested], vm.Sections().Select(s => s.Title));
    }

    [Fact] // [AC-effect-browser-1]
    public void Search_SpansAllSections_WithBadges_MenuFilterCombines()
    {
        var fx = new[] { Fx("Red Laser", "v6 Lasers"), Fx("Red Fireworks", "v6 Event Jars", EffectSection.Event), Fx("red glow", "V5 VFX", EffectSection.Untested), Fx("Blue", "v6 Lasers") };
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State(fx, Target()) }) { Search = "RED" };
        var results = Assert.Single(vm.Sections());
        Assert.Equal(3, results.Tiles.Count);
        Assert.Equal([EffectSection.Pickles, EffectSection.Event, EffectSection.Untested], results.Tiles.Select(t => t.Section).Order());
        Assert.Equal(Strings.Effects.BadgeUntested, EffectBrowserViewModel.SectionBadge(EffectSection.Untested));
        Assert.Equal(Strings.Effects.BadgeEvent, EffectBrowserViewModel.SectionBadge(EffectSection.Event));
        vm.Menu = "v6 Lasers";
        Assert.Equal(["Red Laser"], vm.Sections().Single().Tiles.Select(t => t.Name));
        vm.Search = "";
        Assert.Equal(2, vm.Sections().Single(s => s.Title == Strings.Effects.SectionPickles).Tiles.Count);
        Assert.Contains("v6 Lasers", vm.Menus);
    }

    [Fact] // [AC-effect-browser-2]
    public void TileStates_InstalledRecorded_PartOfMod_FilesMissing()
    {
        var a = Fx("A", "m"); var b = Fx("B", "m"); var c = Fx("C", "m");
        var info = new Dictionary<string, EffectInfo>
        {
            [a.OptionId] = new(EffectState.Installed, false, true, EffectRefusal.PartOfMod),
            [b.OptionId] = new(EffectState.PartOfMod, false, false, EffectRefusal.PartOfMod),
            [c.OptionId] = new(EffectState.FilesMissing, false, true, EffectRefusal.PartOfMod),
        };
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([a, b, c], Target((a.OptionId, "effect")), info) });
        var tiles = vm.Sections()[0].Tiles.ToDictionary(t => t.Name);
        Assert.Equal(Strings.Effects.StateInstalled, tiles["A"].StateText);
        Assert.True(tiles["A"].CanUninstall);
        Assert.Equal(Strings.Effects.StatePartOfMod, tiles["B"].StateText);
        Assert.False(tiles["B"].CanUninstall || tiles["B"].CanAdd);
        Assert.Equal(Strings.Effects.StateFilesMissing, tiles["C"].StateText);
    }

    [Fact] // [AC-effect-browser-4]
    public void Uninstall_RequiresConfirm_OnlyForRecorded()
    {
        var a = Fx("A", "m"); var b = Fx("B", "m");
        var info = new Dictionary<string, EffectInfo>
        {
            [a.OptionId] = new(EffectState.Installed, false, true, EffectRefusal.PartOfMod),
            [b.OptionId] = new(EffectState.PartOfMod, false, false, EffectRefusal.PartOfMod),
        };
        var control = new FakeEffectControl { State = State([a, b], Target((a.OptionId, "effect")), info) };
        var vm = new EffectBrowserViewModel(control);
        var tiles = vm.Sections()[0].Tiles.ToDictionary(t => t.Name);
        vm.AskUninstall(tiles["B"]);
        Assert.Null(vm.ConfirmUninstall);
        vm.AskUninstall(tiles["A"]);
        Assert.Equal(a.OptionId, vm.ConfirmUninstall);
        Assert.Contains("A", vm.ConfirmText);
        Assert.DoesNotContain(control.Calls, c => c.StartsWith("uninstall"));
        vm.KeepIt();
        Assert.Null(vm.ConfirmUninstall);
        vm.AskUninstall(tiles["A"]);
        vm.Confirm();
        Assert.Equal(["uninstall " + a.OptionId], control.Calls.Where(c => c.StartsWith("uninstall")));
    }

    [Fact] // [AC-cue-issues-14][EDGE-cue-issues-14]
    public void AddedBefore_ShowsName_TileConfirmChat()
    {
        const string id = "e6183464-954e-5233-a444-1c7c60a9961a";
        var info = new Dictionary<string, EffectInfo> { [id] = new(EffectState.OptionDeleted, false, true, EffectRefusal.None, "Aurora") };
        var control = new FakeEffectControl { State = State([Fx("A", "m")], Target((id, "effect")), info) };
        var vm = new EffectBrowserViewModel(control);
        var tile = vm.Sections().Single(s => s.Title == Strings.Effects.SectionAdded).Tiles.Single();
        Assert.Equal(("Aurora", Strings.Effects.StateLeftover, true), (tile.Name, tile.StateText, tile.CanUninstall));
        vm.AskUninstall(tile);
        Assert.Contains("Aurora", vm.ConfirmText);
        vm.Confirm();
        Assert.Equal("Aurora", control.UninstalledName);   // the name the chat line uses
    }

    [Fact] // [AC-cue-issues-11][EDGE-cue-issues-42]
    public void KeptMenus_Listed_KeptHelperRefusalNamesIt()
    {
        var control = new FakeEffectControl { State = State([Fx("A", "m")], Target()) };
        var vm = new EffectBrowserViewModel(control);
        control.Change = new EffectStatus(EffectPhase.Applied, EffectAction.Remove, "x", "A", Kept: ["a.avfx"], KeptMenus: ["My lights"]);
        Assert.Equal(string.Format(Strings.Effects.KeptMenusFmt, "My lights") + "\n" + string.Format(Strings.Effects.KeptFmt, "a.avfx"), vm.KeptLine);
        control.Change = new EffectStatus(EffectPhase.Refused, EffectAction.Add, "x", "A", Refusal: EffectRefusal.HelperKept, Detail: "My lights");
        Assert.Contains("My lights", vm.ChangeLine);
    }

    [Fact] // [AC-effect-browser-5]
    public void OneChangeAtATime_OtherButtonsDisabled_WaitText()
    {
        var a = Fx("A", "m"); var b = Fx("B", "m");
        var control = new FakeEffectControl
        {
            State = State([a, b], Target()),
            Change = new EffectStatus(EffectPhase.Waiting, EffectAction.Add, a.OptionId, "A", WaitReason.OtherTemp, "Glamourer"),
        };
        var vm = new EffectBrowserViewModel(control);
        Assert.True(vm.Busy);
        Assert.True(vm.IsChanging(a.OptionId));
        Assert.False(vm.IsChanging(b.OptionId));
        vm.Add(vm.Sections()[0].Tiles.Single(t => t.Name == "B"));
        Assert.DoesNotContain(control.Calls, c => c.StartsWith("add"));
        Assert.Contains("Glamourer", vm.ChangeLine);
        Assert.True(vm.ShowCancel && vm.ShowRetry);
        Assert.False(vm.ShowApplyAnyway);
        control.Change = control.Change with { OverrideAvailable = true };
        Assert.True(vm.ShowApplyAnyway);
        Assert.Contains("Glamourer", vm.OverrideWarning);
        control.Change = new EffectStatus(EffectPhase.Waiting, EffectAction.Add, a.OptionId, "A", WaitReason.Song);
        Assert.Equal(Strings.Effects.WaitSong, vm.ChangeLine);
        control.Change = new EffectStatus(EffectPhase.Applied, EffectAction.Add, a.OptionId, "A", Kept: ["vfx/a.avfx"]);
        Assert.False(vm.Busy);
        Assert.True(vm.ShowDismiss);
        Assert.Contains("vfx/a.avfx", vm.KeptLine);
    }

    [Fact] // [AC-effect-browser-10]
    public void Unavailable_DisablesAdd_WithReason()
    {
        var jar = Fx("Jar 1", "v6 Event Jars", EffectSection.Event);
        var info = new Dictionary<string, EffectInfo> { [jar.OptionId] = new(EffectState.NotInstalled, false, false, EffectRefusal.NeedsMenus) };
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([jar], Target(), info) });
        var tile = vm.Sections().SelectMany(s => s.Tiles).Single();
        Assert.False(tile.CanAdd);
        Assert.Equal(Strings.Effects.RefusalNeedsFramework, tile.Blocked);
        Assert.Equal(Strings.Effects.RefusalNeedsMenus, EffectBrowserViewModel.RefusalText(EffectRefusal.NeedsMenus, jar: false));
    }

    [Fact] // [EDGE-effect-browser-27]
    public void Unavailable_PointsToSettings()
    {
        var a = Fx("A", "m");
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([a], null, null, EffectRefusal.SeveralCopies) });
        Assert.Equal(Strings.Effects.SeveralCopies, vm.TopLine);
        Assert.True(vm.ShowOpenSettings);
        Assert.False(vm.Sections()[0].Tiles[0].CanAdd);
        vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([a], null, null, EffectRefusal.NoMod) });
        Assert.Equal(Strings.Effects.NoMod, vm.TopLine);
        Assert.False(vm.ShowOpenSettings);
    }

    [Fact] // [AC-effect-browser-11] [EDGE-effect-browser-47]
    public void UntestedSection_BadgeWarning_InSearchMarked()
    {
        var g = Fx("Ifrit flame", "V5 VFX", EffectSection.Untested);
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([g], Target()) });
        var section = vm.Sections().Single(s => s.Title == Strings.Effects.SectionUntested);
        Assert.Equal(EffectSection.Untested, section.Tiles[0].Section);
        vm.Search = "ifrit";
        Assert.Equal(EffectSection.Untested, vm.Sections().Single().Tiles[0].Section);
        Assert.NotEmpty(Strings.Effects.UntestedWarning);
    }

    [Fact] // [EDGE-effect-browser-48]
    public void JarOptionOnlyInEventJarsSection()
    {
        var jar = Fx("Jar 1 - New Year's", "v6 Event Jars", EffectSection.Event);
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([Fx("A", "m"), jar], Target()) });
        var where = vm.Sections().Where(s => s.Tiles.Any(t => t.OptionId == jar.OptionId)).Select(s => s.Title).ToList();
        Assert.Equal([Strings.Effects.SectionEvents], where);
    }

    [Fact] // [AC-effect-browser-10]
    public void NotMatched_HasItsOwnReason()
    {
        Assert.Equal(Strings.Effects.RefusalNotMatched, EffectBrowserViewModel.RefusalText(EffectRefusal.NotMatched, jar: false));
        Assert.NotEqual(Strings.Effects.RefusalVersionMismatch, Strings.Effects.RefusalNotMatched);
    }

    [Fact] // [EDGE-effect-browser-25]
    public void VersionMismatch_AddDisabled_UninstallEnabled()
    {
        var a = Fx("A", "m"); var b = Fx("B", "m");
        var info = new Dictionary<string, EffectInfo>
        {
            [a.OptionId] = new(EffectState.NotInstalled, false, false, EffectRefusal.VersionMismatch),
            [b.OptionId] = new(EffectState.Installed, false, true, EffectRefusal.PartOfMod),
        };
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([a, b], Target((b.OptionId, "effect")), info) });
        var tiles = vm.Sections()[0].Tiles.ToDictionary(t => t.Name);
        Assert.False(tiles["A"].CanAdd);
        Assert.Equal(Strings.Effects.RefusalVersionMismatch, tiles["A"].Blocked);
        Assert.True(tiles["B"].CanUninstall);
    }

    [Fact] // [EDGE-effect-browser-25]
    public void AddedBefore_NotInCatalogue_StillListed_CanUninstall()
    {
        var a = Fx("A", "m");
        const string gone = "e6183464-954e-5233-a444-999999999999";
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([a], Target((gone, "effect"))) });
        var added = vm.Sections().Single(s => s.Title == Strings.Effects.SectionAdded);
        Assert.True(added.Tiles.Single().CanUninstall);
        Assert.Null(added.Tiles.Single().Entry);
    }

    [Fact] // [EDGE-effect-browser-3]
    public void NoStillPlaceholder_NoClipNoHoverPlay()
    {
        var a = Fx("A", "m");
        var control = new FakeEffectControl { State = State([a], Target()) };
        var vm = new EffectBrowserViewModel(control);
        var tile = vm.Sections()[0].Tiles[0];
        Assert.Null(vm.Preview(tile, clip: false));
        Assert.Null(vm.Preview(tile, clip: true));
        Assert.DoesNotContain(control.Calls, c => c.StartsWith("preview"));
        var b = Fx("B", "m", still: new PreviewImage("previews/files/x/0123456789abcdef.still.jpg", null, null));
        control.State = State([b], Target());
        vm.Preview(vm.Sections()[0].Tiles[0], clip: false);
        Assert.Contains("preview previews/files/x/0123456789abcdef.still.jpg", control.Calls);
    }

    [Fact] // [AC-effect-browser-12]
    public void EffectsStrings_PresentInAllLocales_JarWording()
    {
        var dir = Path.Combine(PlayEmoteTests.SourceRoot(), "Localization");
        foreach (var lang in new[] { "en", "ja", "de", "fr", "zh", "ko", "es", "ru" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, lang + ".json")));
            foreach (var key in new[] { "Effects.Title", "Effects.Add", "Effects.Uninstall", "Effects.SectionEvents", "Effects.RefusalNeedsFramework", "Effects.UntestedWarning" })
                Assert.True(doc.RootElement.TryGetProperty(key, out var v) && v.GetProperty("message").GetString()!.Length > 0, $"{lang}: {key}");
        }
        Assert.Equal("Update your DJ mod to use event jars.", Strings.Effects.RefusalNeedsFramework);
        Assert.Equal("Event jars", Strings.Effects.SectionEvents);
    }

    [Fact] // [AC-effect-browser-12]
    public void CatalogueText_CannotTakeOverWidgetIds()
    {
        Assert.False(EffectText.Safe("Laser###evil").Contains("##", StringComparison.Ordinal));
        Assert.Equal("abc…", EffectText.Clip("abcdef", 4));
    }

    // ------------------------------------------------------------------ trying an effect

    [Theory] // [AC-cue-gates-try-effects-10][EDGE-cue-gates-try-effects-52]
    [InlineData(TryBlock.Playing)]
    [InlineData(TryBlock.Penumbra)]
    [InlineData(TryBlock.GameVersion)]
    [InlineData(TryBlock.NoCharacter)]
    [InlineData(TryBlock.TexturesOnly)]
    [InlineData(TryBlock.NotListed)]
    public void Vm_TryBlocked_Reasons(TryBlock block)
    {
        var fx = Fx("Back Red", "v6 Back");
        var control = new FakeEffectControl { State = State([fx], Target()), Block = block };
        var vm = new EffectBrowserViewModel(control);
        var tile = vm.Sections().SelectMany(s => s.Tiles).Single();
        Assert.Equal(EffectBrowserViewModel.BlockText(block), vm.TryTip(tile));
        vm.ClickPreview(tile);
        Assert.DoesNotContain(control.Calls, c => c.StartsWith("try "));
    }

    [Fact] // [AC-cue-gates-try-effects-13][EDGE-cue-gates-try-effects-47]
    public void Vm_TooltipAndConfirmShowPackageSize_Over50MbConfirms()
    {
        var jar = Fx("Jar 1 - New Year's", "v6 Event Jars", EffectSection.Event);
        var control = new FakeEffectControl { State = State([jar], Target()), DownloadSize = 97_474_454 };
        var vm = new EffectBrowserViewModel(control);
        var tile = vm.Sections().SelectMany(s => s.Tiles).Single();
        Assert.Contains("97 MB", vm.TryTip(tile));
        vm.ClickPreview(tile);
        Assert.Equal(jar.OptionId, vm.ConfirmTry);
        Assert.Contains("97 MB", vm.ConfirmTryText);
        Assert.DoesNotContain(control.Calls, c => c.StartsWith("try "));
        vm.ConfirmTryNo();   // declining starts nothing
        Assert.Null(vm.ConfirmTry);
        Assert.DoesNotContain(control.Calls, c => c.StartsWith("try "));
        vm.ClickPreview(tile);
        vm.ConfirmTryYes();
        Assert.Contains("try " + jar.OptionId, control.Calls);

        control.DownloadSize = 50_000_000;   // at the line: no question (only above it asks)
        control.Calls.Clear();
        vm.ClickPreview(tile);
        Assert.Null(vm.ConfirmTry);
        Assert.Contains("try " + jar.OptionId, control.Calls);
        control.DownloadSize = 0;
        Assert.StartsWith(Strings.Effects.TryLocalTip, vm.TryTip(tile));
    }

    [Theory] // [AC-cue-gates-try-effects-11][EDGE-cue-gates-try-effects-40] adversarial QA: Pickles' own effects share paths too
    [InlineData(EffectSection.Untested)]
    [InlineData(EffectSection.Pickles)]
    [InlineData(EffectSection.Event)]
    public void Vm_EveryTileTooltip_EveryCharacterNote(EffectSection section)
    {
        var fx = Fx("Some effect", "v6 Back", section);
        var vm = new EffectBrowserViewModel(new FakeEffectControl { State = State([fx], Target()) });
        var tile = vm.Sections().SelectMany(s => s.Tiles).Single();
        Assert.EndsWith(Strings.Effects.TryGameEffectNote, vm.TryTip(tile));
    }

    [Fact] // adversarial QA: a song started while the big-download question was open; closing the window drops the question
    public void Vm_ConfirmYesAfterSongStarted_StartsNothing_WindowCloseClearsQuestion()
    {
        var jar = Fx("Jar 1 - New Year's", "v6 Event Jars", EffectSection.Event);
        var control = new FakeEffectControl { State = State([jar], Target()), DownloadSize = 97_474_454 };
        var vm = new EffectBrowserViewModel(control);
        var tile = vm.Sections().SelectMany(s => s.Tiles).Single();
        vm.ClickPreview(tile);
        control.Block = TryBlock.Playing;
        vm.ConfirmTryYes();
        Assert.DoesNotContain(control.Calls, c => c.StartsWith("try "));
        Assert.Null(vm.ConfirmTry);
        control.Block = TryBlock.None;
        vm.ClickPreview(tile);
        vm.WindowClosed();
        Assert.Null(vm.ConfirmTry);
        control.Try = new TryStatus(TryPhase.Failed, jar.OptionId, jar.OptionName, Problem: TryProblem.Playing);
        Assert.Contains(Strings.Effects.TryBlockedPlaying, vm.TryLine!.Value.Text);
        control.Try = new TryStatus(TryPhase.Ended, jar.OptionId, jar.OptionName, Ended: TryEnd.Applying);
        Assert.Equal(string.Format(Strings.Effects.TryEndedApplyingFmt, jar.OptionName), vm.TryLine!.Value.Text);
    }

    [Theory] // adversarial QA: the unit edges go by what is shown
    [InlineData(9_949_999L, "9.9 MB")]
    [InlineData(9_950_000L, "10 MB")]
    [InlineData(10_000_000L, "10 MB")]
    [InlineData(999_499L, "999 KB")]
    [InlineData(999_500L, "1.0 MB")]
    [InlineData(97_474_454L, "97 MB")]
    public void Size_UnitEdges(long bytes, string shown)
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("en-US");
        try { Assert.Equal(shown, EffectBrowserViewModel.Size(bytes)); }
        finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
    }

    [Fact] // [EDGE-cue-gates-try-effects-62][EDGE-cue-gates-try-effects-43]
    public void Vm_TryLine_PlayAgainStop_SameTileStops_WindowCloseStops()
    {
        var fx = Fx("Jar 1 - New Year's", "v6 Event Jars", EffectSection.Event);
        var control = new FakeEffectControl { State = State([fx], Target()) };
        var vm = new EffectBrowserViewModel(control);
        var tile = vm.Sections().SelectMany(s => s.Tiles).Single();
        Assert.Null(vm.TryLine);
        control.Try = new TryStatus(TryPhase.Preparing, fx.OptionId, fx.OptionName);
        Assert.Equal(string.Format(Strings.Effects.TryPreparingFmt, fx.OptionName), vm.TryLine!.Value.Text);
        Assert.True(vm.ShowStopTrying);
        Assert.False(vm.ShowPlayAgain);
        control.Try = new TryStatus(TryPhase.Trying, fx.OptionId, fx.OptionName, ["Midnight Clock - Pre-show"], 3);
        Assert.Equal(string.Format(Strings.Effects.TryingChoicesFmt, fx.OptionName, "Midnight Clock - Pre-show"), vm.TryLine!.Value.Text);
        Assert.True(vm.IsTrying(fx.OptionId));
        Assert.Equal(Strings.Effects.TryStopTip, vm.TryTip(tile));
        vm.PlayAgain();
        vm.ClickPreview(tile);   // the same tile again: the controller stops it
        vm.StopTrying();
        vm.WindowClosed();
        Assert.Equal(["again", "try " + fx.OptionId, "stop Stopped", "stop WindowClosed"], control.Calls);
        control.Try = new TryStatus(TryPhase.Failed, fx.OptionId, fx.OptionName, Problem: TryProblem.Unsafe);
        Assert.Equal((string.Format(Strings.Effects.TryFailedFmt, fx.OptionName, Strings.Effects.TryUnsafe), true), vm.TryLine!.Value);
        control.Try = new TryStatus(TryPhase.Ended, fx.OptionId, fx.OptionName, Ended: TryEnd.SongStarted);
        Assert.Equal(string.Format(Strings.Effects.TryEndedSongFmt, fx.OptionName), vm.TryLine!.Value.Text);
        control.Try = control.Try with { Ended = TryEnd.Stopped };
        Assert.Null(vm.TryLine);
    }
}

public class SpriteSheetTests
{
    [Fact] // [AC-effect-browser-1]
    public void FrameUv_WrapsAndLaysOutColumns()
    {
        var clip = new PreviewClip("p", new string('a', 64), 1, FrameWidth: 160, FrameHeight: 90, Frames: 6, Columns: 4, Fps: 10);
        Assert.Equal(0, SpriteSheet.Frame(clip, 0));
        Assert.Equal(5, SpriteSheet.Frame(clip, 0.55));
        Assert.Equal(0, SpriteSheet.Frame(clip, 0.6));   // wraps
        var (u0, v0, u1, v1) = SpriteSheet.Uv(clip, 5, 640, 180);
        Assert.Equal(0.25f, u0, 3);
        Assert.Equal(0.5f, v0, 3);
        Assert.Equal(0.5f, u1, 3);
        Assert.Equal(1f, v1, 3);
        Assert.Equal((0f, 0f, 1f, 1f), SpriteSheet.Uv(clip, 0, 0, 0));
        Assert.Equal(0, SpriteSheet.Frame(clip with { Frames = 1 }, 5));
    }
}

public class EffectBrowserSourceTests
{
    private static string Source => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "EffectBrowserWindow.cs"));

    [Fact] // [EDGE-effect-browser-32]
    public void ClipperAndVisibleOnlyRequests()
    {
        var src = Source;
        Assert.Contains("ImGui.ImGuiListClipper()", src);
        Assert.Contains("clipper.Destroy();", src);
        // previews are asked for only while a tile is drawn, i.e. only for rows the clipper shows
        int grid = src.IndexOf("private void DrawGrid(", StringComparison.Ordinal);
        Assert.True(grid > 0);
        Assert.DoesNotContain("vm.Preview(", src[..grid]);
        Assert.Contains("textures.GetFromFile(", src);   // Dalamud's shared cache frees textures that go unused
    }

    [Fact] // [EDGE-effect-browser-32]
    public void TileText_NeverWraps_FitCutsToWidth()
    {
        var src = Source;
        Assert.DoesNotContain("PushTextWrapPos(ImGui.GetCursorPosX() + w)", src);   // a wrapped name pushed the button into the next row
        Func<string, float> m = s => s.Length * 10f;
        Assert.Equal("short", PicklesPlayback.Gui.EffectText.Fit("short", 100, m));
        var cut = PicklesPlayback.Gui.EffectText.Fit("Tendo Kaeshi Setsugekka (mgc_2kt013c4x)", 100, m);
        Assert.True(m(cut) <= 100);
        Assert.EndsWith("…", cut);
        Assert.StartsWith("Tendo", cut);
        Assert.Equal("abcde…", PicklesPlayback.Gui.EffectText.Fit("abcdef", 59, s => s.Sum(ch => ch == '…' ? 5f : 10f)));   // cut by one: same length, still cut
        Assert.DoesNotContain("shown.Length != tile.Name.Length", Source);
        var emoji = PicklesPlayback.Gui.EffectText.Fit("ab\U0001F389cdef", 40, m);   // never half of a surrogate pair
        Assert.False(char.IsHighSurrogate(emoji[^2]));
    }

    [Fact] // [EDGE-effect-browser-35]
    public void AllLabelsFromStringsEffects()
    {
        var src = Source;
        Assert.Contains("WindowName = Strings.Effects.TitleText", src);   // follows a language change on the next frame
        Assert.DoesNotMatch(@"ImGui\.(Button|SmallButton|Text|TextUnformatted|TextColored)\([^)]*""[A-Za-z]", src);
    }
}
