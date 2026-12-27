using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The queue header's Auto mix button: when it's enabled, its two-click arming, and its place in DrawQueue.</summary>
public class AutoMixButtonTests
{
    private static QueueRow Row(bool current = false, bool played = false, EntryStatus status = EntryStatus.Ok,
                                string? code = "8A", int? bpm = null, int? energy = null) =>
        new(Guid.NewGuid(), new SongKey("M", "G", "x"), "x", "", "x", null, code, status, null, current, played, bpm, energy);

    private static ControllerSnapshot Snap(params QueueRow[] rows) => ControllerSnapshot.Initial with { Queue = rows };

    private static readonly ControllerSnapshot Mixable = Snap(Row(), Row());

    [Fact] // [AC-auto-mix-1][EDGE-auto-mix-1][EDGE-auto-mix-8][EDGE-auto-mix-27]
    public void CanAutoMix_CountsPlayableUpcomingRowsWithData()
    {
        Assert.False(QueueViewModel.CanAutoMix(Snap()));
        Assert.False(QueueViewModel.CanAutoMix(Snap(Row())));
        Assert.True(QueueViewModel.CanAutoMix(Snap(Row(), Row())));
        Assert.True(QueueViewModel.CanAutoMix(Snap(Row(code: null, bpm: 120), Row(code: null, energy: 4))));
        Assert.False(QueueViewModel.CanAutoMix(Snap(Row(played: true), Row(current: true), Row())));
        Assert.False(QueueViewModel.CanAutoMix(Snap(Row(status: EntryStatus.Stale), Row(status: EntryStatus.Failed), Row(status: EntryStatus.Unplayable), Row())));
        Assert.False(QueueViewModel.CanAutoMix(Snap(Row(code: null), Row())));   // two playable, one with data
    }

    [Fact] // [AC-cue-issues-25]
    public void CanAutoMix_AllPlayedAndStopped_CountsTheWholeQueue()
    {
        var all = Snap(Row(played: true), Row(played: true), Row(status: EntryStatus.Stale));
        Assert.True(QueueViewModel.CanAutoMix(all));
        Assert.False(QueueViewModel.CanAutoMix(all with { Playback = all.Playback with { State = PlaybackState.Playing } }));
        Assert.False(QueueViewModel.CanAutoMix(Snap(Row(played: true), Row(played: true), Row())));   // one is left: only those to play
        Assert.False(QueueViewModel.CanAutoMix(Snap(Row(played: true), Row(played: true, code: null))));
    }

    [Fact] // [EDGE-cue-issues-28]
    public void LastSongPlaying_Disabled()
    {
        var s = Snap(Row(played: true), Row(played: true), Row(current: true));
        Assert.False(QueueViewModel.CanAutoMix(s with { Playback = s.Playback with { State = PlaybackState.Playing } }));
        Assert.False(QueueViewModel.CanAutoMix(s with { Playback = s.Playback with { State = PlaybackState.Switching } }));
    }

    [Fact] // [AC-auto-mix-2][EDGE-auto-mix-17]
    public void AutoMixButton_TwoClicksWithinWindowPosts_OtherwiseRearms_DisabledIgnored()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var t = TimeSpan.FromSeconds(100);
        vm.AutoMixClicked(Mixable, t);
        Assert.True(vm.AutoMixArmed(t + TimeSpan.FromSeconds(1)));
        Assert.Empty(edits);
        vm.AutoMixClicked(Mixable, t + TimeSpan.FromSeconds(2));
        Assert.Equal(new EditCommand[] { new EditCommand.AutoMixQueue() }, edits);
        Assert.False(vm.AutoMixArmed(t + TimeSpan.FromSeconds(2)));
        vm.AutoMixClicked(Mixable, t + TimeSpan.FromSeconds(10));
        vm.AutoMixClicked(Mixable, t + TimeSpan.FromSeconds(10) + QueueViewModel.ClearConfirmWindow);   // too late: arms again
        Assert.Single(edits);
        Assert.True(vm.AutoMixArmed(t + TimeSpan.FromSeconds(15)));
        vm.AutoMixClicked(Snap(Row()), t + TimeSpan.FromSeconds(15));   // can't mix now: nothing posted, disarmed
        Assert.Single(edits);
        Assert.False(vm.AutoMixArmed(t + TimeSpan.FromSeconds(15)));
    }

    [Fact] // [AC-auto-mix-2][EDGE-auto-mix-24]
    public void ArmingAutoMixDisarmsClear_AndViceVersa()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var t = TimeSpan.FromSeconds(50);
        vm.ClearClicked(t);
        vm.AutoMixClicked(Mixable, t + TimeSpan.FromSeconds(1));
        Assert.False(vm.ClearArmed(t + TimeSpan.FromSeconds(1)));
        Assert.True(vm.AutoMixArmed(t + TimeSpan.FromSeconds(1)));
        vm.ClearClicked(t + TimeSpan.FromSeconds(2));
        Assert.True(vm.ClearArmed(t + TimeSpan.FromSeconds(2)));
        Assert.False(vm.AutoMixArmed(t + TimeSpan.FromSeconds(2)));
        Assert.Empty(edits);
    }

    [Fact] // [AC-auto-mix-1]
    public void QueueHeader_AutoMixButtonBeforeClear_ScopedDisabledWithTooltips()
    {
        var src = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", "MainWindow.cs")).Replace("\r\n", "\n");
        int start = Needle.At(src, "private void DrawQueue(ControllerSnapshot s)");
        var head = src[start..Needle.At(src, "Shiny.SectionHeading(p, \"\");", start)];
        Assert.True(Needle.At(head, "RightAlign(autoMixWidth + ImGui.GetStyle().ItemInnerSpacing.X + mixShapeWidth + ImGui.GetStyle().ItemSpacing.X + clearWidth);") < Needle.At(head, "PushID(\"queue-automix\")"));
        Assert.DoesNotContain("RightAlignOrWrap", head);   // arming widens the label: a wrap would move the button from under the second click
        Assert.Contains("bool mixArmed = canMix && queue.AutoMixArmed(now);", head);   // no "Really mix?" on a disabled button
        Assert.True(Needle.At(head, "PushID(\"queue-automix\")") < Needle.At(head, "PushID(\"queue-clear\")"));
        Assert.Contains("bool canMix = QueueViewModel.CanAutoMix(s);", head);
        Assert.True(Needle.At(head, "ImGui.BeginDisabled(!canMix);") < Needle.At(head, "PushID(\"queue-automix\")"));
        Assert.Contains("IconButtonWithText(FontAwesomeIcon.Magic, mixArmed ? Strings.Main.ReallyMix : Strings.Main.AutoMix)) queue.AutoMixClicked(s, now);", head);
        Assert.Contains("autoMixWidth = ImGui.GetItemRectSize().X;", head);
        Assert.Contains("if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))\n            Shiny.WrappedTooltip(QueueViewModel.AutoMixTooltip(s));", head);
        Assert.DoesNotContain("RightAlign(clearWidth)", head);
        Assert.Contains("private float autoMixWidth = 90;", src);
    }

    // ------------------------------------------------------------------ the energy shape

    private static string Source(string file) => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Gui", file)).Replace("\r\n", "\n");

    private static string Header()
    {
        var src = Source("MainWindow.cs");
        int start = Needle.At(src, "private void DrawQueue(ControllerSnapshot s)");
        return src[start..Needle.At(src, "Shiny.SectionHeading(p, \"\");", start)];
    }

    [Fact] // [AC-mix-shapes-7]
    public void QueueHeader_ArrowRightOfAutoMix_FourTickedShapes()
    {
        var head = Header();
        int arrow = Needle.At(head, "PushID(\"queue-automix-shape\")");
        Assert.True(Needle.At(head, "PushID(\"queue-automix\")") < arrow && arrow < Needle.At(head, "PushID(\"queue-clear\")"));
        Assert.Contains("ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);\n        ImGui.PushID(\"queue-automix-shape\");\n"
                        + "        bool pickShape = ImGuiComponents.IconButton(FontAwesomeIcon.CaretDown);\n        ImGui.PopID();\n"
                        + "        mixShapeWidth = ImGui.GetItemRectSize().X;", head);   // measured before a tooltip or the popup draws
        int width = Needle.At(head, "mixShapeWidth = ImGui.GetItemRectSize().X;");
        int tip = Needle.At(head, "string.Format(Strings.Main.MixShapeFmt, QueueViewModel.ShapeName(s.AutoMixShape))");
        int open = Needle.At(head, "if (pickShape) ImGui.OpenPopup(\"##mixshape\");");   // after PopID: the same id level as BeginPopup
        int begin = Needle.At(head, "ImGui.BeginPopup(\"##mixshape\")");
        Assert.True(width < tip && tip < open && open < begin);
        foreach (var (item, shape, hint) in new[] { ("ShapeMountainItem", "Mountain", "ShapeMountainTip"), ("ShapeExplosiveItem", "ExplosiveStart", "ShapeExplosiveTip"),
                                                    ("ShapeBigFinishItem", "BigFinish", "ShapeBigFinishTip"), ("ShapeWavesItem", "Waves", "ShapeWavesTip") })
        {
            Assert.Contains($"ImGui.MenuItem(Strings.Main.{item}, \"\", s.AutoMixShape == MixShape.{shape})) queue.PickMixShape(s, MixShape.{shape});", head);
            Assert.Contains($"ImGui.SetTooltip(Strings.Main.{hint});", head);
        }
    }

    [Fact] // [EDGE-mix-shapes-13]
    public void ArrowIsOutsideAutoMixDisabledBlock()
    {
        var head = Header();
        int arrow = Needle.At(head, "PushID(\"queue-automix-shape\")");
        Assert.Equal(head[..arrow].Split("ImGui.BeginDisabled(").Length, head[..arrow].Split("ImGui.EndDisabled()").Length);
        var edits = new List<EditCommand>();
        new QueueViewModel(edits.Add, _ => { }).PickMixShape(Snap(), MixShape.Waves);
        Assert.Equal(new EditCommand[] { new EditCommand.SetAutoMixShape(MixShape.Waves) }, edits);
    }

    [Fact] // [AC-mix-shapes-7]
    public void AutoMixTooltip_NamesTheShape_OnlyWhenAvailable()
    {
        foreach (var shape in Enum.GetValues<MixShape>())
        {
            var tip = QueueViewModel.AutoMixTooltip(Mixable with { AutoMixShape = shape });
            Assert.Equal(Strings.Main.AutoMixTip + "\n\n" + string.Format(Strings.Main.MixShapeFmt, QueueViewModel.ShapeName(shape)), tip);
            Assert.Equal(Strings.Main.AutoMixNeedsSongs, QueueViewModel.AutoMixTooltip(Snap() with { AutoMixShape = shape }));
        }
        Assert.Equal(new[] { "Mountain", "Explosive start", "Big finish", "Waves" }, Enum.GetValues<MixShape>().Select(QueueViewModel.ShapeName));
    }

    [Fact] // [AC-mix-shapes-7]
    public void AutoMixTooltip_IsWrapped()
    {
        var src = Source("Shiny.cs");
        int at = Needle.At(src, "public static void WrappedTooltip(string text)");
        var body = src[at..Needle.At(src, "\n    }", at)];
        int last = -1;
        foreach (var call in new[] { "ImGui.BeginTooltip();", "ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);", "ImGui.TextUnformatted(text);", "ImGui.PopTextWrapPos();", "ImGui.EndTooltip();" })
        {
            int i = Needle.At(body, call);
            Assert.True(i > last, call);
            last = i;
        }
    }

    [Fact] // [AC-mix-shapes-8]
    public void PickingAShape_DisarmsAndNeverMixes()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var t = TimeSpan.FromSeconds(10);
        vm.AutoMixClicked(Mixable, t);
        vm.PickMixShape(Mixable, MixShape.ExplosiveStart);
        Assert.False(vm.AutoMixArmed(t));
        vm.AutoMixClicked(Mixable, t + TimeSpan.FromSeconds(1));   // arms again: no mix yet
        Assert.Equal(new EditCommand[] { new EditCommand.SetAutoMixShape(MixShape.ExplosiveStart) }, edits);
        Assert.True(vm.AutoMixArmed(t + TimeSpan.FromSeconds(1)));
    }

    [Fact] // [EDGE-mix-shapes-11]
    public void PickingTheSameShape_PostsNothing_Disarms()
    {
        var edits = new List<EditCommand>();
        var vm = new QueueViewModel(edits.Add, _ => { });
        var t = TimeSpan.FromSeconds(10);
        vm.AutoMixClicked(Mixable, t);
        vm.PickMixShape(Mixable, MixShape.Mountain);
        Assert.Empty(edits);
        Assert.False(vm.AutoMixArmed(t));
    }

    [Fact] // [EDGE-mix-shapes-12]
    public void PickingAShape_LeavesClearArmed()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var t = TimeSpan.FromSeconds(10);
        vm.ClearClicked(t);
        vm.PickMixShape(Mixable, MixShape.Waves);
        Assert.True(vm.ClearArmed(t));
    }

    [Fact] // [AC-mix-shapes-10]
    public void EnglishTextAndReadme_DescribeLimitAndShapes()
    {
        Assert.Contains("more than 2 songs in a row in one key", Strings.Main.AutoMixTip);
        Assert.Contains("the shape picked with the arrow", Strings.Main.AutoMixTip);
        var readme = System.Text.RegularExpressions.Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        Assert.Contains("more than 2 songs in a row in one key", readme);
        foreach (var name in new[] { "Mountain", "Explosive start", "Big finish", "Waves" }) Assert.Contains(name, readme);
        Assert.Contains("follow a shape more loosely", readme);
        Assert.Contains("may start roughly", readme);
        Assert.Contains("treat a song without energy as a quiet one", readme);
        Assert.Contains("Songs with no key, BPM or energy still play after that", Strings.Main.ShapeBigFinishTip);
        Assert.Contains("go after the mixed ones, so after Big finish's finale too", readme);
    }

    [Fact] // [AC-auto-mix-1][AC-auto-mix-9]
    public void EnglishText_TooltipUndoWarning_MessageAndReadme()
    {
        Assert.Contains("Can't be undone", Strings.Main.AutoMixTip);
        Assert.Contains("save the queue", Strings.Main.AutoMixTip);
        var msg = string.Format(Strings.Queue.MixedFmt, 5, 1);
        Assert.Contains("5", msg);
        Assert.Contains("1", msg);
        Assert.Contains("known", msg);
        var readme = Repo.Read("README.md");
        Assert.Contains("Auto mix (two clicks)", readme);
        Assert.Contains("known key or BPM jumps", readme);
        Assert.Contains("can't be undone", readme);
    }
}
