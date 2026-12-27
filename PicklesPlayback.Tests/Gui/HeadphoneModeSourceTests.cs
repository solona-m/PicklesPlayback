using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>
/// What ImGui draws for headphone mode can't run headless, so the drawing code is pinned here, as the project's other
/// Gui source tests do (docs/design/headphone-mode.md).
/// </summary>
public class HeadphoneModeSourceTests
{
    private static string Read(string relative) => File.ReadAllText(Path.Combine(Repo.Root, relative)).Replace("\r\n", "\n");
    private static string MainWindow => Read("PicklesPlayback/Gui/MainWindow.cs");

    private static string Method(string src, string signature)
    {
        int start = Needle.At(src, signature);
        int next = src.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        int nextPublic = src.IndexOf("\n    public ", start + signature.Length, StringComparison.Ordinal);
        if (nextPublic >= 0 && (next < 0 || nextPublic < next)) next = nextPublic;
        return next < 0 ? src[start..] : src[start..next];
    }

    private static string SongRow => Method(MainWindow, "private void DrawSongRow(SongLibrary lib, Song song, int index, float rowHeight, string? modRoot)");

    [Fact] // [AC-headphone-mode-1][EDGE-headphone-mode-31]
    public void SongRow_PreviewButtonAfterSelectable_WithAllowItemOverlap_LabelOffset()
    {
        string row = SongRow;
        int cell = Needle.At(row, "float cellX = ImGui.GetCursorPosX();");
        int size = Needle.At(row, "float previewSize = ImGui.GetFontSize();");
        int offset = Needle.At(row, "ImGui.SetCursorPosX(cellX + previewSize + ImGui.GetStyle().ItemSpacing.X);");
        int selectable = Needle.At(row, "ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick | ImGuiSelectableFlags.AllowItemOverlap)");
        int tooltip = Needle.At(row, "ImGui.SetTooltip(reason ?? Strings.Main.SongRowTip);");
        int back = Needle.At(row, "ImGui.SetCursorPosX(cellX);", tooltip);
        int button = Needle.At(row, "ImGuiComponents.IconButton(PreviewViewModel.ButtonLabel(stop), new Vector2(previewSize / ImGuiHelpers.GlobalScale))");
        Assert.True(cell < size && size < offset && offset < selectable && selectable < tooltip && tooltip < back && back < button);
        // scaled once: the font size already is, and IconButton multiplies by GlobalScale itself
        Assert.DoesNotContain("GetFontSize() * ImGuiHelpers.GlobalScale", row);
        Assert.DoesNotContain("previewSize * ImGuiHelpers.GlobalScale", row);
        // the row keeps one height (the list clipper needs it)
        Assert.Contains("float rowHeight = Shiny.KeyChipHeight() + 2 * ImGui.GetStyle().CellPadding.Y;", MainWindow);
        Assert.Contains("ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);", row);
        // no icon font pushed by the plugin (LocalizationTests pins that for every file)
        Assert.DoesNotContain("PushFont", MainWindow);
        Assert.DoesNotContain("IconFont", MainWindow);
        // a disabled button still explains itself
        Assert.Contains("ImGui.BeginDisabled(!enabled);", row);
        Assert.Contains("if (!library.Dragging && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);", row);
    }

    [Fact] // the play button must not raise the row's text baseline (rows taller than rowHeight hid the last songs)
    public void SongRow_PreviewButton_NoVerticalFramePadding_SoRowsKeepRowHeight()
    {
        string row = SongRow;
        int push = Needle.At(row, "ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0));");
        int button = Needle.At(row, "bool pressed = ImGuiComponents.IconButton(PreviewViewModel.ButtonLabel(stop), new Vector2(previewSize / ImGuiHelpers.GlobalScale));");
        int pop = Needle.At(row, "ImGui.PopStyleVar();", button);
        int press = Needle.At(row, "if (pressed) previewVm.Press(song, modRoot);", pop);
        int tooltip = Needle.At(row, "ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);", press);
        Assert.True(push < button && button < pop && pop < press && press < tooltip);
    }

    [Fact] // [EDGE-headphone-mode-27]
    public void SongRow_ClickDragMenuAndTooltipGatedByOverPreview_ButtonBranchNoLibraryCall()
    {
        string row = SongRow;
        int over = Needle.At(row, "bool overPreview = ImGui.IsMouseHoveringRect(previewMin, previewMin + new Vector2(previewSize, previewSize));");
        int selectable = Needle.At(row, "ImGui.Selectable(");
        Assert.True(over < selectable, "the button's rect is known before the Selectable");
        Assert.Contains("ImGuiSelectableFlags.AllowItemOverlap) && !library.Dragging && !overPreview)", row);   // select, Shift, Ctrl, double-click
        Assert.Contains("if (!overPreview && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4))", row);
        Assert.Contains("if (!overPreview && ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(", row);
        Assert.Contains("if (!overPreview && !library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(reason ?? Strings.Main.SongRowTip);", row);
        string pressLine = row.Split('\n').Single(l => l.Contains("if (pressed)"));
        Assert.Equal("if (pressed) previewVm.Press(song, modRoot);", pressLine.Trim());
        Assert.DoesNotContain("library.", pressLine);
    }

    private static string QueueRow => Method(MainWindow, "private void DrawQueueRow(ControllerSnapshot s, QueueRow row, int index, bool transport)");
    private const string QueueSelectable = "bool clicked = ImGui.Selectable(";
    private const string QueueButton = "bool pressed = ImGuiComponents.IconButton(PreviewViewModel.QueueButtonLabel(stop), new Vector2(previewSize / ImGuiHelpers.GlobalScale));";

    [Fact] // [AC-headphone-queue-6][EDGE-headphone-queue-7]
    public void QueueRow_ButtonBesideTheSelectable_NoSpanAllColumns_DrawnAfterItsItemChecks()
    {
        string row = QueueRow;
        int offset = Needle.At(row, "ImGui.SetCursorPosX(cellX + previewSize + ImGui.GetStyle().ItemSpacing.X);");
        int selectable = Needle.At(row, QueueSelectable);
        int menu = Needle.At(row, "if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) QueueRightClick(s, row);", selectable);
        int back = Needle.At(row, "ImGui.SetCursorPosX(cellX);", menu);
        int button = Needle.At(row, QueueButton);
        int key = Needle.At(row, "Shiny.KeyChip(p, row.Code);");
        Assert.True(offset < selectable && selectable < menu && menu < back && back < button && button < key);
        Assert.DoesNotContain("SpanAllColumns", row);   // it would reach under the button
        string pressLine = row.Split('\n').Single(l => l.Contains("if (pressed)"));
        Assert.Equal("if (pressed) previewVm.PressQueue(row, s.ModRoot);", pressLine.Trim());
    }

    [Fact] // [AC-headphone-queue-6][EDGE-headphone-queue-7]
    public void QueueRow_DoubleClickBegunOnTheButton_NeverPerformsTheSong()
    {
        string row = QueueRow;
        int guard = Needle.At(row, "if (clicked && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && previewVm.QueueButtonJustClicked(ImGui.GetTime(), ImGui.GetIO().MouseDoubleClickTime)) clicked = false;");
        Assert.True(Needle.At(row, QueueSelectable) < guard && guard < Needle.At(row, "queue.Play(s, row.EntryId);"));
        int end = Needle.At(row, "ImGui.EndDisabled();", Needle.At(row, QueueButton));
        int clicked = Needle.At(row, "if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) previewVm.QueueButtonClicked(ImGui.GetTime());");
        Assert.True(end < clicked && clicked < Needle.At(row, "ImGui.TableNextColumn();", end), "read while the button is the last item, disabled or not");
    }

    [Fact] // [EDGE-headphone-queue-8]
    public void QueueRow_DragLeftOfTheName_CountsAsTheRow()
    {
        string row = QueueRow;
        int own = Needle.At(row, "if (queue.Dragging != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) queue.HoverDrop(index);");
        int strip = Needle.At(row, "ImGui.IsMouseHoveringRect(new Vector2(cellLeft, ImGui.GetItemRectMin().Y), new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y))) queue.HoverDrop(index);");
        Assert.True(Needle.At(row, QueueSelectable) < own && own < strip && strip < Needle.At(row, QueueButton));
        Assert.True(strip < Needle.At(row, "Shiny.DropLine("), "the line shows on the same frame");
    }

    [Fact] // [EDGE-headphone-queue-10]
    public void QueueRow_ButtonPress_DoesNotTouchTheSelection()
    {
        string row = QueueRow;
        Assert.Contains("else if (clicked && cue.Open && queue.Dragging == null) queue.Click(", row);
        Assert.Equal(1, row.Split("queue.Click(").Length - 1);
    }

    [Fact] // [EDGE-headphone-queue-14]
    public void QueueRow_ButtonTooltip_HiddenDuringDrags_ShownWhenDisabled()
    {
        string row = QueueRow;
        int disabled = Needle.At(row, "ImGui.BeginDisabled(!enabled);");
        int button = Needle.At(row, QueueButton);
        int end = Needle.At(row, "ImGui.EndDisabled();", button);
        int tip = Needle.At(row, "if (queue.Dragging == null && !library.Dragging && cue.Dragging == null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);");
        Assert.True(disabled < button && button < end && end < tip);
    }

    [Fact] // [EDGE-headphone-queue-15]
    public void QueueRow_Button_NoVerticalFramePadding()
    {
        string row = QueueRow;
        int push = Needle.At(row, "ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0));");
        int button = Needle.At(row, QueueButton);
        int pop = Needle.At(row, "ImGui.PopStyleVar();", button);
        Assert.True(push < button && button < pop && pop < Needle.At(row, "if (pressed)"));
    }

    [Fact] // [AC-headphone-queue-8][EDGE-headphone-queue-16]
    public void QueueRow_NarrowCell_NoButtonNoOffset()
    {
        string row = QueueRow;
        int fits = Needle.At(row, "bool headphones = PreviewViewModel.QueueButtonFits(ImGui.GetContentRegionAvail().X, previewSize, ImGui.GetStyle().ItemSpacing.X);");
        int offset = Needle.At(row, "if (headphones) ImGui.SetCursorPosX(cellX + previewSize + ImGui.GetStyle().ItemSpacing.X);");
        int strip = Needle.At(row, "if (headphones && queue.Dragging != null && ImGui.IsMouseHoveringRect(");
        int block = Needle.At(row, "if (headphones)\n        {", strip);
        Assert.True(fits < offset && offset < strip && strip < block && block < Needle.At(row, QueueButton));
    }

    [Fact] // [AC-headphone-queue-7]
    public void Docs_CoverTheQueue_AndNoLongerDenySeeking()
    {
        string readme = Read("README.md"), design = Read("docs/design/headphone-mode.md");
        string bullet = readme[Needle.At(readme, "- **Headphone mode**")..Needle.At(readme, "- **Queue** (right)")];
        Assert.Contains("headphones button", bullet);
        Assert.Contains("Play this now", bullet);
        Assert.Contains("queued song", design);
        Assert.Contains("headphones button", design);
        Assert.DoesNotContain("No pause or jump", readme);
        Assert.DoesNotContain("no pause or seek", design);
    }

    [Fact] // [AC-headphone-mode-5]
    public void AfterTable_Order_EndTable_TourMark_Menu_PreviewLine()
    {
        string src = MainWindow;
        string library = Method(src, "private void DrawLibrary(ControllerSnapshot s)");
        int end = Needle.At(library, "ImGui.EndTable();");
        int tour = Needle.At(library, "tour.Mark(TourTarget.Songs", end);
        int menu = Needle.At(library, "DrawLibraryMenu(s);", tour);
        int line = Needle.At(library, "DrawPreviewLine(s);", menu);
        Assert.True(end < tour && tour < menu && menu < line);
        Assert.Contains("libraryReserve = bar + (previewLineHeight > 0 ? previewLineHeight : PreviewLineEstimate());", src);
        Assert.True(line < Needle.At(library, "DrawPreviewSeek();", line), "the seek bar is under the line");
        string draw = Method(src, "private void DrawPreviewLine(ControllerSnapshot s)");
        Assert.Contains("ImGui.SliderInt(Strings.Library.PreviewVolumeSlider, ref volume, 0, 100,", draw);
        Assert.Contains("if (ImGui.IsItemDeactivatedAfterEdit()) previewVm.VolumeDeactivated(s);", draw);
        Assert.Contains("ImGuiComponents.IconButton(PreviewViewModel.StopLabel(), new Vector2(stopWidth / ImGuiHelpers.GlobalScale))) previewVm.Stop();", draw);
        Assert.Contains("ImGui.BeginDisabled(!stopEnabled);", draw);
        // placed against the library column, not the window (the line is in a table column), with the slider's label counted
        Assert.Contains("float right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;", draw);
        Assert.Contains("float labelWidth = ImGui.CalcTextSize(Strings.Library.PreviewVolume).X + style.ItemInnerSpacing.X;", draw);
        Assert.Contains("ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX() + style.ItemSpacing.X, right - controls));", draw);
        Assert.DoesNotContain("GetWindowContentRegionMax", draw);
        Assert.Contains("PreviewVolumeSlider = PreviewVolume + \"###previewvolume\";", Read("PicklesPlayback/Localization/Strings.cs"));
    }

    [Fact] // [AC-headphone-mode-8][EDGE-headphone-mode-20][EDGE-headphone-queue-13]
    public void OnCloseAndEnterMini_StopPreview()
    {
        string src = MainWindow;
        Assert.Contains("previewVm.Stop();", Method(src, "public override void OnClose()"));
        Assert.Contains("previewVm.Stop();", Method(src, "private void EnterMini()"));
    }

    [Fact] // [EDGE-headphone-mode-28][EDGE-headphone-mode-19]
    public void Frame_CalledFromDraw_BeforeMiniBranch()
    {
        string draw = Method(MainWindow, "public override void Draw()");
        Assert.True(Needle.At(draw, "previewVm.Frame(s);") < Needle.At(draw, "if (mini.IsMini)"));
    }

    [Fact] // [AC-headphone-mode-8]
    public void Plugin_PassesPreviewDisposeToShutdown_AndPreviewToMainWindow()
    {
        string plugin = Read("PicklesPlayback/Plugin.cs");
        Assert.Contains("preview = new SongPreview(new NAudioPreviewAudio(), log, music: GameMusic.For(GameConfig, Framework, log));", plugin);
        Assert.Contains("settingsWindow.Toggle, waveforms, preview);", plugin);
        int run = Needle.At(plugin, "ShutdownSequence.Run(");
        int updates = Needle.At(plugin, "() => Framework.Update -= OnUpdate,", run);
        int dispose = Needle.At(plugin, "preview.Dispose,", updates);
        Assert.True(dispose < Needle.At(plugin, "controller.ClearHonorificTitle()", run));
        Assert.Contains("Step(\"headphone preview\", stopPreview, log);", Read("PicklesPlayback/ShutdownSequence.cs"));
    }

    [Fact] // [AC-headphone-mode-2]
    public void PreviewCode_ReferencesNoPlaybackOrPenumbra()
    {
        string[] forbidden = ["PlaybackCommand", "EditCommand", "IPenumbra", "PenumbraIpc", "PlaybackController", "PlaybackEngine", "Gui.", "LibraryViewModel",
                              "Dalamud.Game.Config", "IGameConfig"];   // [AC-headphone-bgm-mute-10]: the music seam stays Dalamud-free
        var files = Directory.GetFiles(Path.Combine(Repo.Root, "PicklesPlayback", "Preview"), "*.cs");
        Assert.True(files.Length >= 5, "the Preview folder's files");
        foreach (var f in files)
        {
            string src = File.ReadAllText(f);
            foreach (var word in forbidden) Assert.False(src.Contains(word, StringComparison.Ordinal), $"{Path.GetFileName(f)} uses {word}");
        }
        string vm = Read("PicklesPlayback/Gui/PreviewViewModel.cs");
        foreach (var word in forbidden.Where(w => w is not ("EditCommand" or "Gui." or "LibraryViewModel")))
            Assert.DoesNotContain(word, vm);
        // its only edit is the volume setting
        var edits = System.Text.RegularExpressions.Regex.Matches(vm, @"EditCommand\.(\w+)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Equal(["SetPreviewVolume"], edits);
    }

    [Fact] // [AC-headphone-bgm-mute-1]
    public void Plugin_InjectsGameConfig_PassesGameMusicToPreview()
    {
        string plugin = Read("PicklesPlayback/Plugin.cs");
        Assert.Contains("[PluginService] public static IGameConfig GameConfig { get; private set; } = null!;", plugin);
        Assert.Contains("preview = new SongPreview(new NAudioPreviewAudio(), log, music: GameMusic.For(GameConfig, Framework, log));", plugin);
    }

    [Fact] // [AC-headphone-bgm-mute-1]
    public void GameMusicAdapter_UsesIsSndBgm_AndFrameworkThread()
    {
        string adapter = Read("PicklesPlayback/Interop/GameMusic.cs");
        Assert.Contains("SystemConfigOption.IsSndBgm", adapter);
        Assert.Contains("IsInFrameworkUpdateThread", adapter);
        Assert.Contains("RunOnFrameworkThread", adapter);
        foreach (var chat in new[] { "ProcessCommand", "SendMessage", "ProcessChatBox", "\"/bgm\"" }) Assert.DoesNotContain(chat, adapter);
    }

    [Fact] // [AC-headphone-bgm-mute-8][EDGE-headphone-bgm-mute-19]
    public void OnUpdate_TicksPreview()
    {
        Assert.Contains("try { preview.Tick(); }", Method(Read("PicklesPlayback/Plugin.cs"), "private void OnUpdate(IFramework framework)"));
    }

    [Fact] // [AC-headphone-bgm-mute-9][EDGE-headphone-bgm-mute-24][EDGE-headphone-bgm-mute-31]
    public void Plugin_NeverTouchesGameConfigAtLoad()
    {
        // The plugin users get: without the blocks only a QA harness build compiles (check-package.ps1 refuses to ship one).
        string source = Read("PicklesPlayback/Plugin.cs");
        string plugin = System.Text.RegularExpressions.Regex.Replace(source, @"^#if QA_HARNESS\r?\n(?:(?!#).*\n)*#endif\r?$", "", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.DoesNotContain("#if QA_HARNESS", plugin);
        Assert.DoesNotContain("Qa.", plugin);
        Assert.Contains("GameMusic.For(GameConfig", plugin);
        foreach (var eager in new[] { "GameConfig.System", "GameConfig.TryGet", "GameConfig.Set", "SetMuted", "IsSndBgm" })
            Assert.DoesNotContain(eager, plugin);
        // Only GameMusic.For(GameConfig, …) and the song start probe, which reads nothing until a song starts.
        Assert.Contains("new GameSongStartProbe(GameConfig,", plugin);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(plugin, @"\bGameConfig\b(?! \{ get)").Count);
        string probe = Read("PicklesPlayback/Interop/GameSongStartProbe.cs");
        foreach (var line in probe.Split('\n').Where(l => l.Contains("config.")))
            Assert.Contains("private ", line);   // the two readers, called from Read only
        string adapter = Read("PicklesPlayback/Interop/GameMusic.cs");
        string forBody = adapter[Needle.At(adapter, "public static GameMusic For(")..Needle.At(adapter, "public bool TryGetMuted")];
        Assert.DoesNotContain("config.System", forBody);
        foreach (var line in forBody.Split('\n').Where(l => l.Contains("config.")))
            Assert.True(line.IndexOf("=>", StringComparison.Ordinal) is >= 0 and var arrow && arrow < line.IndexOf("config.", StringComparison.Ordinal), line);
        string ctor = Method(Read("PicklesPlayback/Preview/SongPreview.cs"), "public SongPreview(");
        Assert.DoesNotContain("guard.", ctor);
        Assert.DoesNotContain("guard?.", ctor);
    }

    [Fact] // [AC-headphone-bgm-mute-3][EDGE-headphone-bgm-mute-28][EDGE-headphone-bgm-mute-29]
    public void SongPreview_MusicSyncInFinally()
    {
        string src = Read("PicklesPlayback/Preview/SongPreview.cs");
        foreach (var sig in new[] { "public void Toggle(", "public void Stop()", "public void Update(int volumePercent)" })
            Assert.Contains("finally { AfterTransition(); }", Method(src, sig));
        string update = Method(src, "public void Update(int volumePercent)");
        Assert.True(Needle.At(update, "if (sound == null) return;") < Needle.At(update, "finally { AfterTransition(); }"));
        string after = Method(src, "private void AfterTransition()");
        Assert.True(Needle.At(after, "guard.Watch();") < Needle.At(after, "SyncMusic();"));
        string drain = Method(src, "private void Drain()");
        Assert.True(Needle.At(drain, "guard?.Hold();") < Needle.At(drain, "sound.Play();"));
    }

    [Fact] // [AC-headphone-bgm-mute-7]
    public void Shutdown_PreviewStepStillBeforeSongSwap_ReleaseFirstInDispose()
    {
        Assert.True(Needle.At(Read("PicklesPlayback/ShutdownSequence.cs"), "Step(\"headphone preview\"")
                    < Needle.At(Read("PicklesPlayback/ShutdownSequence.cs"), "Step(\"song swap\""));
        string dispose = Method(Read("PicklesPlayback/Preview/SongPreview.cs"), "public void Dispose()");
        Assert.True(Needle.At(dispose, "guard?.Release();") < Needle.At(dispose, "root.Cancel();"));
    }

    [Fact] // [AC-headphone-bgm-mute-10][EDGE-headphone-bgm-mute-24][EDGE-headphone-bgm-mute-32]
    public void Readme_DocumentsMusicMuteCloseCrashAndSettingsWindow()
    {
        string readme = Read("README.md");
        string bullet = readme[Needle.At(readme, "- **Headphone mode**")..Needle.At(readme, "- **Queue** (right)")];
        Assert.Contains("/bgm", bullet);
        Assert.Contains("game's music", bullet);
        string limits = readme[Needle.At(readme, "## Limits")..];
        foreach (var s in new[] { "closes or crashes", "System Configuration", "OK or Apply there may write the mute back", "type /bgm" })
            Assert.Contains(s, limits);
    }

    [Fact] // [AC-headphone-bgm-mute-10]
    public void DesignDoc_RecordsIsSndBgm_Tick_PersistedState()
    {
        string design = Read("docs/design/headphone-mode.md");
        foreach (var s in new[] { "IsSndBgm", "/bgm", "crash", "System Configuration", "first write to persisted game state",
                                  "`Tick` can start a sound while the window isn't drawn" })
            Assert.Contains(s, design);
    }

    [Fact] // [AC-headphone-bgm-mute-10][AC-headphone-bgm-mute-9]
    public void MusicCode_NoStrings_NoChat()
    {
        foreach (var f in new[] { "PicklesPlayback/Preview/GameMusicGuard.cs", "PicklesPlayback/Interop/GameMusic.cs" })
        {
            string src = Read(f);
            Assert.DoesNotContain("Strings.", src);
            Assert.DoesNotContain("Chat", src);
        }
    }

    [Fact] // [AC-headphone-mode-9]
    public void Readme_DocumentsHeadphoneModeAndLimits()
    {
        string readme = Read("README.md");
        Assert.Contains("- **Headphone mode**", readme);
        Assert.Contains("THIRD-PARTY-NOTICES.txt", readme);
        int limits = Needle.At(readme, "## Limits");
        string after = readme[limits..];
        Assert.Contains("Headphone mode", after);
        Assert.Contains("default", after);
        Assert.Contains("no choice of device", after);
        Assert.Contains("stream", after);
        Assert.Contains("volume mixer", after);
    }

    [Fact] // [AC-headphone-mode-9]
    public void DesignDocs_HeadphoneModeAcknowledgesWaveformException_WaveformSentenceNarrowed()
    {
        string design = Read("docs/design/headphone-mode.md");
        Assert.Contains("waveform.md", design);
        Assert.Contains("decodes audio", design);
        string waveform = Read("docs/design/waveform.md");
        Assert.DoesNotContain("It never decodes audio itself.", waveform);
        Assert.Contains("headphone-mode.md", waveform);
    }

    [Fact] // [AC-headphone-mode-10]
    public void Csproj_ShipsNotices_ReferencesExactlyTheThreePackages()
    {
        string csproj = Read("PicklesPlayback/PicklesPlayback.csproj");
        Assert.Contains("<PackageReference Include=\"NVorbis\" Version=\"0.10.5\" />", csproj);
        Assert.Contains("<PackageReference Include=\"NAudio.Core\" Version=\"2.4.0\" />", csproj);
        Assert.Contains("<PackageReference Include=\"NAudio.WinMM\" Version=\"2.4.0\" />", csproj);
        Assert.Contains("<None Include=\"THIRD-PARTY-NOTICES.txt\" CopyToOutputDirectory=\"PreserveNewest\" />", csproj);
        var packages = System.Text.RegularExpressions.Regex.Matches(csproj, "<PackageReference Include=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Order().ToList();
        Assert.Equal(["NAudio.Core", "NAudio.WinMM", "NVorbis", "StbTrueTypeSharp"], packages);
        string notices = Read("PicklesPlayback/THIRD-PARTY-NOTICES.txt");
        Assert.Contains("NVorbis", notices);
        Assert.Contains("NAudio", notices);
        Assert.True(System.Text.RegularExpressions.Regex.Matches(notices, "MIT License").Count >= 2);
    }
}
