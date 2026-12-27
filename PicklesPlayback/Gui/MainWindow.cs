using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;

namespace PicklesPlayback.Gui;

internal sealed class MainWindow : Window
{
    private readonly Func<ControllerSnapshot> snapshot;
    private readonly Action openSettings;
    private float settingsWidth = 120;
    private float clearWidth = 80;
    private float autoMixWidth = 90;
    private float mixShapeWidth = 24;
    private readonly LibraryViewModel library;
    private readonly QueueViewModel queue;
    private Shiny.SeekDrag seekDrag;   // the progress bar's press, while held
    private readonly WaveformViewModel wave;
    private readonly CuePanelViewModel cue;
    private readonly CuePanel cuePanel;
    private float libraryReserve = 1;    // the songs table leaves the cue bar's height free under it
    private float previewLineHeight;     // the headphone line and its seek bar as drawn last frame, from the table's bottom
    private float? previewSeekDrag;      // the headphone seek bar's press, while held: where it will jump on release
    private Guid? cueHover;              // the queue song a dance or VFX drag is over (from last frame's blocks)
    private Guid? cueDropTarget;         // the same, from this frame's blocks: where a release lands
    private readonly CueLineCache cueLines = new();
    private float rowMin;                // the queue row just drawn: its top, for its block
    private readonly ThemePalette p = PickleTheme.Palette;
    private ThemeScope? scope;
    private bool confirmDelete;
    private int lastDrawFrame = -10;
    private readonly TourViewModel tour;
    private float tourCardHeight;   // measured last frame; 0 until the card first draws
    private int tourCardStep = -1;
    private int titleGeneration = -1;
    private readonly MiniMode mini = new();
    private float miniWidth;   // the minimize button's width last frame, to place it at the card's top right
    private Vector2 windowSize;          // the whole window's, captured at the top of Draw (inside a child it'd be the child's)
    private float miniHeight;            // measured after drawing; 0 until the mini player first draws
    private float miniEstimate;
    private (string Title, string Status, string? KeyCode, int? Bpm, string? UpNext, int Generation)? miniEstimateKey;
    private ((string Text, float Width) For, (string Text, bool Cut) Result) upNextCut;
    private float maximizeButtonWidth = 24;  // measured last frame
    private float closeButtonWidth = 24;     // measured last frame
    private float noticeCloseWidth = 24;     // measured last frame

    /// <summary>The "DJ mod updated" strip; set by the plugin after construction.</summary>
    public ModUpdateNoticeViewModel? ModUpdateNotice { get; set; }

    /// <summary>Opens Effects; set by the plugin after construction.</summary>
    public Action? OpenEffects { get; set; }
    /// <summary>The "Open settings" buttons: opens Settings on its Mods tab and never closes it. The cog toggles.</summary>
    public Action? ShowSettings { get; set; }
    private float effectsButtonWidth = 80;   // measured last frame
    private readonly CueNoticeViewModel notice;
    private readonly PreviewViewModel previewVm;   // headphone mode: the library and queue rows' buttons and the line under the songs
    private float collapseButtonWidth = 24;  // measured last frame
    private float sortButtonWidth = 24;      // measured last frame
    private Vector2 windowPos, workPos, workSize;   // the top-level window's, from the last Draw
    private bool ownViewports;               // multi-monitor windows: positions are OS screen coordinates
    private float miniWidthLimit;            // the settled mini window width, from the last mini frame
    private int miniStyleVars;               // what PreDraw pushed, so PostDraw pops exactly that even if the mode changed in Draw

    private static readonly WindowSizeConstraints FullConstraints = new() { MinimumSize = new Vector2(760, 480), MaximumSize = new Vector2(3000, 3000) };

    public MainWindow(Func<ControllerSnapshot> snapshot, Action<EditCommand> postEdit, Action<PlaybackCommand> postPlayback, Action openSettings,
                      IWaveformSource? waveforms, SongPreview? preview = null)
        : base(Strings.Main.TitleText + "###PicklesPlaybackMain")
    {
        this.snapshot = snapshot;
        this.openSettings = openSettings;
        library = new LibraryViewModel(postEdit);
        queue = new QueueViewModel(postEdit, postPlayback);
        cue = new CuePanelViewModel(postEdit, queue);
        cuePanel = new CuePanel(p, cue, ShowModSettings);
        tour = new TourViewModel(postEdit);
        notice = new CueNoticeViewModel(postEdit, ShowModSettings);
        wave = new WaveformViewModel(waveforms);
        previewVm = new PreviewViewModel(preview, postEdit);
        SizeConstraints = FullConstraints;
        Size = new Vector2(1100, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    private void ShowModSettings() => (ShowSettings ?? openSettings)();

    public override void PreDraw()
    {
        if (titleGeneration != Strings.Generation)   // a language change: once, not every frame
        {
            WindowName = Strings.Main.TitleText + "###PicklesPlaybackMain";
            titleGeneration = Strings.Generation;
        }
        // The mini player sizes itself to its content and draws its own borderless panel (no title bar, no window
        // background); NoSavedSettings keeps the full size in imgui.ini. Blur would fill the square behind its round corners.
        Flags = mini.IsMini ? ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBackground : ImGuiWindowFlags.None;
        AllowBackgroundBlur = !mini.IsMini;
        RespectCloseHotkey = !(cue.Open && !mini.IsMini);   // Esc closes the Dances & VFX panel first
        SizeConstraints = mini.IsMini ? null : FullConstraints;
        ownViewports = (ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) != 0;
        // Each window comes back where it was, on the first frame after a switch. Before Begin, so that frame is drawn
        // there; Dalamud's Position is left unset (its scaling and offset are its own).
        if (mini.TakePlace(ownViewports, windowPos) is { } place) ImGui.SetNextWindowPos(MiniMode.PlaceAt(place, workPos, workSize), ImGuiCond.Always);
        scope = new ThemeScope(p);
        if (mini.IsMini)
        {
            var look = MiniMode.Look(ImGuiHelpers.GlobalScale);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, look.Padding);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, look.ItemSpacing);
            miniStyleVars = 3;
        }
    }

    public override void PostDraw()
    {
        if (miniStyleVars > 0) { ImGui.PopStyleVar(miniStyleVars); miniStyleVars = 0; }
        scope?.Dispose();
        scope = null;
    }

    /// <summary>Replay: also expands a collapsed window, or the card would never draw.</summary>
    public void StartTour()
    {
        Collapsed = false;
        CollapsedCondition = ImGuiCond.Always;
        mini.Maximize(new WindowPlace(windowPos, windowSize, ownViewports), miniWidthLimit);
        cue.Collapse();   // the tour points at the library
        tour.Start();
    }

    /// <summary>The window went from closed to open, by any route (command, installer, tour). A mini/full switch isn't one.</summary>
    public event Action? Opened;

    public override void OnOpen() => Opened?.Invoke();

    public override void OnClose()
    {
        if (!mini.IsMini) tour.WindowClosed();   // a tour paused in the mini player (it can't show there) waits for the full window
        library.CancelDrag();
        queue.CancelDrag();
        cue.CancelDrag();
        seekDrag = default;
        previewVm.Stop();   // closed: nothing left to stop it from
    }

    // The one-time Dances & VFX notice: a strip, never a popup; the text wraps and the strip grows with it.
    private void DrawCueNotice()
    {
        var style = ImGui.GetStyle();
        string text = Strings.Cue.Notice;
        float icon = ImGui.GetTextLineHeight();
        // this frame's label, translated: no frame where the text runs under the button
        float noticeButtonWidth = ImGui.CalcTextSize(Strings.Cue.OpenSettings).X + style.FramePadding.X * 2;
        float inner = ImGui.GetContentRegionAvail().X - style.WindowPadding.X * 2;
        float wrap = Math.Max(ImGui.GetFontSize() * 6, inner - icon - noticeButtonWidth - noticeCloseWidth - style.ItemSpacing.X * 3);
        // the text is aligned to the frame padding (level with the buttons), so the padding counts on every line count
        float height = ImGui.CalcTextSize(text, false, wrap).Y + style.FramePadding.Y * 2 + style.WindowPadding.Y * 2;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, p.SurfaceActive);
        if (ImGui.BeginChild("##cuenotice", new Vector2(0, height), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            float top = ImGui.GetCursorPosY();
            ImGui.AlignTextToFramePadding();   // a one-line text sits level with the buttons' labels
            Shiny.SparkleIcon(p.Highlight);
            ImGui.SameLine();
            float textX = ImGui.GetCursorPosX();
            ImGui.PushTextWrapPos(textX + wrap);
            ImGui.TextColored(p.Highlight, text);
            ImGui.PopTextWrapPos();
            float buttonsY = top + (height - style.WindowPadding.Y * 2 - ImGui.GetFrameHeight()) / 2;
            float right = ImGui.GetWindowContentRegionMax().X;
            ImGui.SetCursorPos(new Vector2(right - noticeCloseWidth - style.ItemSpacing.X - noticeButtonWidth, buttonsY));
            if (ImGui.Button(Strings.Cue.NoticeOpenSettingsButton)) notice.OpenSettings();
            ImGui.SameLine();
            ImGui.PushID("cue-notice-close");
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) notice.Close();
            ImGui.PopID();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Cue.NoticeCloseTip);
            noticeCloseWidth = ImGui.GetItemRectSize().X;
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.Spacing();
    }

    private void DrawModUpdateNotice(ModUpdateNoticeViewModel n)
    {
        var style = ImGui.GetStyle();
        var lines = n.Lines;
        float wrap = ImGui.GetContentRegionAvail().X - style.WindowPadding.X * 2;
        float height = ImGui.GetFrameHeight() + style.WindowPadding.Y * 2 + style.ItemSpacing.Y;
        foreach (var (text, _) in lines) height += ImGui.CalcTextSize(LibraryViewModel.Safe(text), false, wrap).Y + style.ItemSpacing.Y;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, p.SurfaceActive);
        if (ImGui.BeginChild("##modupdatenotice", new Vector2(0, Math.Min(height, ImGui.GetFontSize() * 16)), true, ImGuiWindowFlags.None))
        {
            ImGui.AlignTextToFramePadding();
            Shiny.SparkleIcon(p.Highlight);
            ImGui.SameLine();
            ImGui.TextColored(p.Highlight, n.Title);
            ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - ImGui.GetFrameHeight());
            ImGui.PushID("modupdate-notice-close");
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) n.Close();
            ImGui.PopID();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.ModUpdate.NoticeCloseTip);
            foreach (var (text, warn) in lines)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, warn ? p.Warn : p.Text);
                ImGui.TextWrapped(LibraryViewModel.Safe(text));
                ImGui.PopStyleColor();
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.Spacing();
    }

    public override void Draw()
    {
        var s = snapshot();
        Collapsed = null;   // expanded now: the DJ can collapse it again
        windowSize = ImGui.GetWindowSize();
        windowPos = ImGui.GetWindowPos();
        var vp = ImGui.GetWindowViewport();
        (workPos, workSize) = (vp.WorkPos, vp.WorkSize);
        cue.Advance(ImGui.GetIO().DeltaTime);
        previewVm.Frame(s);   // before any early return: a finished or failed preview is noticed whatever is drawn
        if (mini.IsMini) { DrawMini(s); return; }   // the tour waits, at its step, until the full window is back
        if (CuePanelViewModel.EscCollapses(cue.Open, mini.IsMini, ImGui.IsKeyPressed(ImGuiKey.Escape, false),
                                           ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows), ImGui.IsAnyItemActive(),
                                           ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel)))
            cue.Collapse();
        if (tour.Active && cue.Open) cue.Collapse();
        if (cue.Open) library.CancelDrag();   // the library is covered: no drag from it
        Shiny.PickleSkin(p);   // both fill the square window: full window only, or they'd show in the mini panel's corners
        Shiny.WindowGlow(p);
        // the size here, not in PreDraw: Dalamud's own SetNextWindowSize(Size, FirstUseEver) after PreDraw would win
        if (mini.TakeRestoreSize() is { } size) ImGui.SetWindowSize(size);
        tour.Sync(s.LibraryLoaded && s.Library.Songs.Count > 0, s.TourSeen);
        tour.BeginFrame();
        var (status, tone) = StatusLine.For(s.Status, s.Collection);
        if (tone != Tone.Ok) ImGui.TextColored(ToneColor(tone), status);
        if (notice.Visible(s)) DrawCueNotice();
        if (ModUpdateNotice is { Visible: true } mu) DrawModUpdateNotice(mu);

        if (ImGui.GetFrameCount() != lastDrawFrame + 1) seekDrag = default;   // a press held while the window wasn't drawn
        DrawNowPlaying(s);
        ImGui.Spacing();

        // a drag left over from frames this window wasn't drawn (UI hidden mid-drag) mustn't drop on return
        if (ImGui.GetFrameCount() != lastDrawFrame + 1) cue.CancelDrag();
        if (ImGui.GetFrameCount() != lastDrawFrame + 1) { library.CancelDrag(); queue.CancelDrag(); }
        lastDrawFrame = ImGui.GetFrameCount();
        library.ClearDropSlot();
        if (ImGui.BeginTable("##panes", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Library", ImGuiTableColumnFlags.WidthStretch, 0.55f);
            ImGui.TableSetupColumn("Queue", ImGuiTableColumnFlags.WidthStretch, 0.45f);
            ImGui.TableNextColumn();
            DrawLibraryColumn(s);
            ImGui.TableNextColumn();
            DrawQueue(s);
            ImGui.EndTable();
        }
        if (library.Dragging) Shiny.DragCard(p, library.DragLabel);
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) library.MouseUp(s.Library, s.Queue, s.LibraryLoaded);
        if (cue.Dragging is { } held)
        {
            Shiny.DragCard(p, held.Label);
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (cueDropTarget is { } target) cue.Drop(s, target);
                else cue.CancelDrag();   // released off the songs: nothing changes
            }
        }
        if (tour.Active) DrawTour();
    }

    private void MarkItem(TourTarget t) => tour.Mark(t, ImGui.GetItemRectMin(), ImGui.GetItemRectMax());

    // The last child of the window, so it draws over the panes and gets the clicks there.
    private void DrawTour()
    {
        var fullMin = ImGui.GetWindowPos();
        var fullMax = fullMin + ImGui.GetWindowSize();
        var winMin = fullMin + ImGui.GetWindowContentRegionMin();
        var winMax = fullMin + ImGui.GetWindowContentRegionMax();
        var style = ImGui.GetStyle();
        float width = TourLayout.CardWidth(ImGui.GetFontSize() * 24, winMin, winMax);
        if (tourCardHeight <= 0 || tourCardStep != tour.Step)
        {
            // A new step: estimate from its own text, so the first frame isn't sized for the last step.
            float body = ImGui.CalcTextSize(tour.Current.Body, false, width - style.WindowPadding.X * 2).Y;
            tourCardHeight = ImGui.GetTextLineHeightWithSpacing() * 2 + body + style.ItemSpacing.Y * 2 + ImGui.GetFrameHeightWithSpacing() + style.WindowPadding.Y * 2;
            tourCardStep = tour.Step;
        }
        var size = new Vector2(width, TourLayout.CardHeight(tourCardHeight, winMin, winMax));
        TourRect? target = tour.Spotlight is { } t ? TourLayout.Clamp(t, winMin, winMax) : null;
        ImGui.SetCursorScreenPos(TourLayout.PlaceCard(size, target, winMin, winMax, 8));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, p.Surface with { W = 1f });
        ImGui.PushID(tour.Step);   // a fresh child per step, so a scrolled card starts at the top
        // Capped at a large font scale: let it scroll, so the buttons stay reachable.
        var cardFlags = tourCardHeight > size.Y ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (ImGui.BeginChild("##tour", size, true, cardFlags))
        {
            var dl = ImGui.GetWindowDrawList();
            var cardMin = ImGui.GetWindowPos();
            dl.PushClipRect(fullMin, fullMax, false);   // the shadow and outline sit outside the card
            Shiny.TourCard(p, dl, cardMin, cardMin + ImGui.GetWindowSize());
            if (target is { } r) Shiny.Spotlight(p, dl, r);
            dl.PopClipRect();
            ImGui.TextColored(p.TextDim, tour.Counter);
            ImGui.TextColored(p.Highlight, tour.Current.Title);
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(tour.Current.Body);
            ImGui.PopTextWrapPos();
            ImGui.Spacing();
            ImGui.BeginDisabled(!tour.CanGoBack);
            if (ImGui.Button(Strings.Tour.BackButton)) tour.Back();
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button(tour.NextLabel + "###tournext")) tour.Next();
            RightAlign(ImGui.CalcTextSize(Messages.TourSkip).X + style.FramePadding.X * 2);
            if (ImGui.Button(Strings.Tour.SkipButton)) tour.Skip();
            tourCardHeight = ImGui.GetCursorPosY() + style.WindowPadding.Y;
        }
        ImGui.EndChild();
        ImGui.PopID();
        ImGui.PopStyleColor();
    }

    private Vector4 ToneColor(Tone t) => t switch
    {
        Tone.Danger => p.Danger,
        Tone.Warn => p.Warn,
        Tone.Info => p.TextDim,
        _ => p.AccentBright,
    };

    // ------------------------------------------------------------------ now playing

    private void DrawNowPlaying(ControllerSnapshot s)
    {
        var vm = new NowPlayingViewModel(s.Playback, QueueViewModel.TransportEnabled(s));
        float lines = ImGui.GetTextLineHeightWithSpacing();
        float orb = MathF.Round(ImGui.GetFontSize() * 1.35f);
        int warnLines = Math.Min(vm.Warnings.Count, 2);
        float strip = wave.Begin(s, vm.ShowBar, vm.Indeterminate);
        float height = lines * (2 + warnLines) + 10 + 2 * orb + 8 + ImGui.GetStyle().WindowPadding.Y * 2 + 8
                       + ImGui.GetStyle().FramePadding.Y * 2   // the title line is a frame tall: the minimize button sits on it
                       + WaveformViewModel.CardExtra(strip, 10);
        bool cardShown = ImGui.BeginChild("##now", new Vector2(0, height), true, ImGuiWindowFlags.NoScrollbar);
        if (!cardShown) seekDrag = default;   // the seek bar isn't drawn this frame
        if (!cardShown) { ImGui.EndChild(); MarkItem(TourTarget.NowPlaying); return; }
        Shiny.Equalizer(p, ImGui.GetTime(), vm.Bpm, s.Playback.State == PlaybackState.Playing);
        Shiny.PanelGlow(p);

        // minimize, top right of the card (asked for on 2026-12-22); the title line stops short of it
        var lineStart = ImGui.GetCursorScreenPos();
        float lineWidth = ImGui.GetContentRegionAvail().X;
        if (miniWidth <= 0) miniWidth = ImGui.GetFrameHeight();   // first frame: about square; measured from then on
        ImGui.SetCursorScreenPos(new Vector2(lineStart.X + lineWidth - miniWidth, lineStart.Y));
        ImGui.PushID("mini-button");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.WindowMinimize)) EnterMini();
        ImGui.PopID();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.MiniTip);
        miniWidth = ImGui.GetItemRectSize().X;
        float reserve = miniWidth + ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetCursorScreenPos(lineStart);
        ImGui.PushClipRect(lineStart, new Vector2(lineStart.X + lineWidth - reserve, lineStart.Y + ImGui.GetFrameHeight()), true);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(p.Highlight, vm.Title);
        if (vm.KeyCode != null || vm.Bpm != null)
        {
            ImGui.SameLine();
            Shiny.KeyChip(p, vm.KeyCode);
            if (vm.Bpm != null) { ImGui.SameLine(); ImGui.TextColored(p.TextDim, string.Format(Strings.Main.BpmValueFmt, vm.Bpm)); }
        }
        if (vm.Rest.Length > 0) { ImGui.SameLine(); ImGui.TextColored(p.TextDim, "  " + vm.Rest); }
        if (s.Cue is { } cv && QueueViewModel.IsActive(s) && CueText.NowPlaying(cv.Catalog, cv.Live) is { } dance)
            RightText(dance, p.Highlight, reserve);
        ImGui.PopClipRect();

        double time = ImGui.GetTime();
        if (vm.CanSeek && s.Playback.CurrentEntryId is { } playing && s.Playback.Length is { } length)
        {
            if (Shiny.SeekBar(p, vm.Progress, time, 10, playing, length, ref seekDrag, strip,
                              strip > 0 ? wave.Columns(ImGui.GetContentRegionAvail().X) : null) is { } jump)
                queue.Seek(s, jump.EntryId, jump.Position);
        }
        else
        {
            seekDrag = default;   // a drag doesn't outlive the seek bar: no stale commit when it comes back
            if (vm.ShowBar)
            {
                if (strip > 0) Shiny.Waveform(p, wave.Columns(ImGui.GetContentRegionAvail().X), vm.Progress, strip);
                else Shiny.ProgressBar(p, vm.Progress, vm.Indeterminate, time, 10);
            }
            else ImGui.Dummy(new Vector2(0, 10));
        }
        string elapsed = seekDrag.Active ? NowPlayingViewModel.PreviewText(seekDrag.Fraction, seekDrag.Length) : vm.ElapsedText;
        ImGui.TextColored(p.TextDim, vm.TotalText.Length > 0 ? $"{elapsed} / {vm.TotalText}" : "");
        ImGui.SameLine();
        ImGui.TextColored(p.TextDim, "   " + vm.StateText);
        if (queue.UpNextText(s) is { } upNext) RightText(upNext, p.TextDim);
        foreach (var w in vm.Warnings.Take(2)) ImGui.TextColored(p.Warn, LibraryViewModel.Safe(w));

        // transport under the song info
        var rowStart = ImGui.GetCursorScreenPos();
        float rowWidth = ImGui.GetContentRegionAvail().X;
        DrawTransport(s, orb);
        var afterRow = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(rowStart.X + rowWidth - settingsWidth, rowStart.Y + orb + 3 - ImGui.GetFrameHeight() / 2));
        ImGui.PushID("settings-button");   // IconButtonWithText draws its whole label, so the id comes from a scope
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Cog, Strings.Main.Settings)) openSettings();
        ImGui.PopID();
        MarkItem(TourTarget.Settings);
        settingsWidth = ImGui.GetItemRectSize().X;
        // after the cog's MarkItem and width, which read the last item
        if (OpenEffects is { } openEffects)
        {
            float spacing = ImGui.GetStyle().ItemSpacing.X;
            ImGui.SetCursorScreenPos(new Vector2(rowStart.X + rowWidth - settingsWidth - effectsButtonWidth - spacing,
                                                 rowStart.Y + orb + 3 - ImGui.GetFrameHeight() / 2));
            ImGui.PushID("effects-button");
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Magic, Strings.Effects.Open)) openEffects();
            ImGui.PopID();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Effects.OpenTip);
            effectsButtonWidth = ImGui.GetItemRectSize().X;
        }
        ImGui.SetCursorScreenPos(afterRow);
        ImGui.Dummy(Vector2.Zero);   // an item after moving the cursor, so the child's bounds come from items
        ImGui.EndChild();
        MarkItem(TourTarget.NowPlaying);
    }

    /// <summary>Text at the right end of the current line, cut to the room left; the whole text on hover.</summary>
    /// <summary>Text at the right of the current line, cut to fit; <paramref name="reserve"/> keeps that much free at the right edge.</summary>
    private static void RightText(string text, Vector4 color, float reserve = 0)
    {
        ImGui.SameLine();
        float room = ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X * 2 - reserve;
        if (room < ImGui.GetFontSize() * 3) { ImGui.NewLine(); return; }
        var (shown, cut) = MiniMode.Ellipsize(text, room, t => ImGui.CalcTextSize(t).X);
        RightAlign(ImGui.CalcTextSize(shown).X + reserve);
        ImGui.TextColored(color, shown);
        if (cut && ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    /// <summary>Prev, Play/Stop and Next: the same controls, rules and tooltips in the full window and the mini player.</summary>
    private void DrawTransport(ControllerSnapshot s, float orb)
    {
        var (center, centerEnabled) = QueueViewModel.Center(s);
        var row = ImGui.GetCursorScreenPos();
        switch (Shiny.Transport(p, orb, QueueViewModel.TransportEnabled(s), center, centerEnabled))
        {
            case Shiny.TransportHit.Prev: queue.Previous(s); break;
            case Shiny.TransportHit.Next: queue.Next(s); break;
            case Shiny.TransportHit.Center: queue.PressCenter(s); break;
        }
        if (!QueueViewModel.ShowStop(s)) return;
        // stopped, but a song is still on: the big button is Play then, so Stop gets its own at the row's left end
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(row.X, row.Y + orb + 3 - ImGui.GetFrameHeight() / 2));
        ImGui.PushID("stop-left-on");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Stop)) queue.Stop();
        ImGui.PopID();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.NowPlaying.StopTip);
        ImGui.SetCursorScreenPos(after);
    }

    private void EnterMini()
    {
        mini.Minimize(new WindowPlace(windowPos, windowSize, ownViewports));
        seekDrag = default;
        library.CancelDrag();
        queue.CancelDrag();
        previewVm.Stop();   // the mini player has no headphone controls
    }

    // ------------------------------------------------------------------ mini player

    // A fixed-width child: Shiny's bar and transport size from the space available, which would feed back into
    // AlwaysAutoResize. Text wraps instead, so the window grows taller, never wider.
    private void DrawMini(ControllerSnapshot s)
    {
        var vm = new NowPlayingViewModel(s.Playback);
        var (status, tone) = StatusLine.For(s.Status, s.Collection);
        var style = ImGui.GetStyle();
        float w = ImGui.GetFontSize() * 22;
        float orb = MathF.Round(ImGui.GetFontSize() * 1.35f);
        string timeText = vm.TotalText.Length > 0 ? $"{vm.ElapsedText} / {vm.TotalText}   {vm.StateText}" : vm.StateText;
        string? upNext = queue.UpNextText(s);
        bool chips = vm.KeyCode != null || vm.Bpm != null;
        string? bpmText = vm.Bpm != null ? string.Format(Strings.Main.BpmValueFmt, vm.Bpm) : null;
        float chipsWidth = chips ? Shiny.KeyChipWidth(vm.KeyCode) + (bpmText != null ? style.ItemSpacing.X + ImGui.CalcTextSize(bpmText).X : 0) : 0;
        float scale = ImGuiHelpers.GlobalScale;
        var look = MiniMode.Look(scale);
        miniWidthLimit = w + look.Padding.X * 2;
        if (miniEstimateKey != (vm.Title, status, vm.KeyCode, vm.Bpm, upNext, Strings.Generation))
        {
            miniEstimate = EstimateMiniHeight(vm, status, tone != Tone.Ok, timeText, upNext != null, chips, chipsWidth, w, orb);
            miniEstimateKey = (vm.Title, status, vm.KeyCode, vm.Bpm, upNext, Strings.Generation);
        }
        var childSize = new Vector2(w, MathF.Max(miniHeight, miniEstimate));
        // From the size the window settles at (the child plus padding), not the window's current size: on the first
        // mini frame the window is still full-size, and the panel would flash that big.
        var (panelMin, panelMax) = MiniMode.PanelRect(ImGui.GetWindowPos(), childSize + look.Padding * 2, look.Margin);
        Shiny.MiniPanel(p, ImGui.GetWindowDrawList(), panelMin, panelMax, look, scale, ShimmerMath.BeatPulse(ImGui.GetTime(), vm.Bpm, s.Playback.State == PlaybackState.Playing));
        // an invisible child: the panel is the only frame. ImGui drops a borderless child's padding, so ask for it.
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        if (!ImGui.BeginChild("##mini", childSize, true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysUseWindowPadding)) { ImGui.EndChild(); ImGui.PopStyleVar(); ImGui.PopStyleColor(); return; }
        float contentWidth = ImGui.GetContentRegionAvail().X;
        Shiny.Equalizer(p, ImGui.GetTime(), vm.Bpm, s.Playback.State == PlaybackState.Playing);
        Shiny.PanelGlow(p);

        if (tone != Tone.Ok)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(ToneColor(tone), status);
            ImGui.PopTextWrapPos();
        }
        // the key chip and BPM beside the title when they fit, else on the line below: the window never widens
        if (chips && MiniMode.ChipsBesideTitle(ImGui.CalcTextSize(vm.Title).X, chipsWidth, style.ItemSpacing.X, contentWidth))
        {
            ImGui.TextColored(p.Highlight, vm.Title);
            ImGui.SameLine();
            DrawMiniChips(vm, bpmText);
        }
        else
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(p.Highlight, vm.Title);
            ImGui.PopTextWrapPos();
            if (chips) DrawMiniChips(vm, bpmText);
        }
        if (vm.ShowBar) Shiny.ProgressBar(p, vm.Progress, vm.Indeterminate, ImGui.GetTime(), 10);
        else ImGui.Dummy(new Vector2(0, 10));

        // the controls before the wrapped text, so a short frame clips text, never the buttons
        var rowStart = ImGui.GetCursorScreenPos();
        float rowWidth = ImGui.GetContentRegionAvail().X;
        DrawTransport(s, orb);
        var afterRow = ImGui.GetCursorScreenPos();
        float buttonY = rowStart.Y + orb + 3 - ImGui.GetFrameHeight() / 2;
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);   // icons on the panel; hover still lights them
        ImGui.SetCursorScreenPos(new Vector2(rowStart.X + rowWidth - closeButtonWidth - style.ItemSpacing.X - maximizeButtonWidth, buttonY));
        ImGui.PushID("maximize-button");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.WindowMaximize)) mini.Maximize(new WindowPlace(windowPos, windowSize, ownViewports), miniWidthLimit);
        ImGui.PopID();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.MaximizeTip);
        maximizeButtonWidth = ImGui.GetItemRectSize().X;
        // no title bar, so no Dalamud X: the same close, and /pickles brings it back
        ImGui.SetCursorScreenPos(new Vector2(rowStart.X + rowWidth - closeButtonWidth, buttonY));
        ImGui.PushID("close-button");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) IsOpen = false;
        ImGui.PopID();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.CloseTip);
        closeButtonWidth = ImGui.GetItemRectSize().X;
        ImGui.PopStyleColor();
        ImGui.SetCursorScreenPos(afterRow);

        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(p.TextDim, timeText);
        ImGui.PopTextWrapPos();
        // one line, cut to fit; the full name on hover
        if (upNext is { } next)
        {
            if (upNextCut.For != (next, contentWidth))
                upNextCut = ((next, contentWidth), MiniMode.Ellipsize(next, contentWidth, t => ImGui.CalcTextSize(t).X));
            var (shown, cut) = upNextCut.Result;
            ImGui.TextColored(p.TextDim, shown);
            if (cut && ImGui.IsItemHovered()) ImGui.SetTooltip(next);
        }
        miniHeight = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        // no title bar: drag any empty part of the panel to move it
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && !ImGui.IsAnyItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
    }

    /// <summary>The mini player's height from its text before it draws; DrawMini's rows, in the same order. The measured height corrects it.</summary>
    private static float EstimateMiniHeight(NowPlayingViewModel vm, string status, bool showStatus, string timeText, bool hasUpNext, bool hasChips, float chipsWidth, float w, float orb)
    {
        var style = ImGui.GetStyle();
        float wrap = w - style.WindowPadding.X * 2;   // the child's content width: it isn't open yet
        float line = ImGui.GetTextLineHeight();
        float titleBlock = !hasChips ? ImGui.CalcTextSize(vm.Title, false, wrap).Y
            : MiniMode.ChipsBesideTitle(ImGui.CalcTextSize(vm.Title).X, chipsWidth, style.ItemSpacing.X, wrap) ? MathF.Max(line, Shiny.KeyChipHeight())
            : ImGui.CalcTextSize(vm.Title, false, wrap).Y + style.ItemSpacing.Y + Shiny.KeyChipHeight();
        float text = titleBlock + ImGui.CalcTextSize(timeText, false, wrap).Y
                     + (showStatus ? ImGui.CalcTextSize(status, false, wrap).Y + style.ItemSpacing.Y : 0)
                     + (hasUpNext ? line + style.ItemSpacing.Y : 0);
        return text + 10 + 2 * orb + 8 + style.ItemSpacing.Y * 4 + style.WindowPadding.Y * 2;
    }

    // the same chip and BPM text as the full panel
    private void DrawMiniChips(NowPlayingViewModel vm, string? bpmText)
    {
        Shiny.KeyChip(p, vm.KeyCode);
        if (bpmText != null) { ImGui.SameLine(); ImGui.TextColored(p.TextDim, bpmText); }
    }

    // ------------------------------------------------------------------ library

    /// <summary>
    /// The library, with the Dances &amp; VFX bar pinned under it. The panel slides up from the bar over the library;
    /// once it covers the column the library isn't drawn.
    /// </summary>
    private void DrawLibraryColumn(ControllerSnapshot s)
    {
        var top = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        float bar = CuePanel.BarHeight();
        // the cue bar, and the headphone line with its seek bar: measured last frame (so the last songs are never under
        // it), estimated on the first
        libraryReserve = bar + (previewLineHeight > 0 ? previewLineHeight : PreviewLineEstimate());
        if (!cue.FullyOpen) DrawLibrary(s);
        float height = cue.Height(bar, avail.Y);
        ImGui.SetCursorScreenPos(new Vector2(top.X, top.Y + avail.Y - height));
        cuePanel.Draw(s, new Vector2(avail.X, height));
    }

    private void DrawLibrary(ControllerSnapshot s)
    {
        Shiny.SectionHeading(p, Strings.Main.Library);
        if (!s.LibraryLoaded)
        {
            ImGui.TextColored(p.TextDim, s.Scanning ? Strings.Main.ReadingSongMods : Strings.Main.WaitingForPenumbra);
            return;
        }
        if (s.Library.Songs.Count == 0)
        {
            ImGui.TextWrapped(s.SongModsChosen || s.SongMods.Count > 0
                ? Strings.Main.NoSongs
                : Strings.Main.NoSongMod);
            if (ImGui.Button(Strings.Main.OpenSettingsButton)) ShowModSettings();
            return;
        }

        library.UseOverrides(s.Energies);
        library.UseQueueState(s.AutoFilterCompatible, s.CompatibleEnergyRange, s.Queue.Count, QueueViewModel.NextLandsAtEnd(s));
        float w = ImGui.GetContentRegionAvail().X;
        string name = library.Name, artist = library.Artist;
        var filtersTop = ImGui.GetCursorScreenPos();
        ImGui.SetNextItemWidth(w * 0.5f - 4);
        if (ImGui.InputTextWithHint("##name", Strings.Main.SongNameHint, ref name, 128)) library.SetName(name);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##artist", Strings.Main.ArtistHint, ref artist, 128)) library.SetArtist(artist);

        int min = library.BpmMin, max = library.BpmMax;
        ImGui.SetNextItemWidth(70);
        bool bpm = ImGui.InputInt("##bpmmin", ref min, 0);
        ImGui.SameLine(); ImGui.TextColored(p.TextDim, Strings.Main.RangeTo); ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        bpm |= ImGui.InputInt("##bpmmax", ref max, 0);
        if (bpm) library.SetBpm(min, max);
        ImGui.SameLine(); ImGui.TextColored(p.TextDim, Strings.Main.FilterBpm); ImGui.SameLine();
        Shiny.FilterDivider(p); ImGui.SameLine();

        int emin = library.EnergyMin, emax = library.EnergyMax;
        ImGui.SetNextItemWidth(40);
        bool energy = ImGui.InputInt("##emin", ref emin, 0);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.EnergyMinTip);
        ImGui.SameLine(); ImGui.TextColored(p.TextDim, Strings.Main.RangeTo); ImGui.SameLine();
        ImGui.SetNextItemWidth(40);
        energy |= ImGui.InputInt("##emax", ref emax, 0);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.EnergyMaxTip);
        if (energy) library.SetEnergy(emin, emax);
        ImGui.SameLine(); ImGui.TextColored(p.TextDim, Strings.Main.FilterEnergy); ImGui.SameLine();
        Shiny.FilterDivider(p); ImGui.SameLine();

        string keyLabel = library.Keys.Count == 0 ? Strings.Main.Keys : string.Format(Strings.Main.KeysFmt, string.Join(" ", library.Keys.OrderBy(Camelot.SortIndex)));
        if (ImGui.Button(keyLabel + "###keys")) ImGui.OpenPopup("##wheel");
        if (ImGui.BeginPopup("##wheel"))
        {
            var clicked = CamelotWheel.Draw(p, library.Keys, library.CompatibleKeys, 260);
            if (clicked != null) library.ToggleKey(clicked);
            bool compat = library.Compatible;
            if (ImGui.Checkbox(Strings.Main.IncludeCompatibleKeysCheck, ref compat)) library.SetCompatible(compat);
            if (ImGui.Button(Strings.Main.ClearKeysButton)) foreach (var k in library.Keys.ToList()) library.ToggleKey(k);
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button(Strings.Main.ClearFiltersButton)) library.ClearFilters();
        tour.Mark(TourTarget.Filters, filtersTop, new Vector2(filtersTop.X + w, ImGui.GetCursorScreenPos().Y));

        var rows = library.Rows(s.Library);
        var songsTop = ImGui.GetCursorScreenPos();
        ImGui.TextColored(p.TextDim, string.Format(Strings.Main.SongCountFmt, rows.Count, s.Library.Songs.Count));
        if (library.CachedNotLoadedHint(s.Library) is { } hint) ImGui.TextColored(p.Warn, hint);
        ImGui.SameLine();
        int selectedShown = library.SelectedShown(s.Library);
        ImGui.BeginDisabled(selectedShown == 0);
        if (ImGui.Button(string.Format(Strings.Main.AddSelectedFmt, selectedShown) + "###addsel")) library.AddSelected(s.Library);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(rows.Count == 0);
        if (ImGui.Button(Strings.Main.AddAllShownButton)) library.AddAllShown(s.Library);
        ImGui.EndDisabled();
        // the two icons right-aligned as a pair, wrapping together when the row is full
        RightAlignOrWrap(sortButtonWidth + ImGui.GetStyle().ItemSpacing.X + collapseButtonWidth);
        ImGui.BeginDisabled(library.InPenumbraOrder);
        ImGui.PushID("penumbra-order");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.UndoAlt)) library.ResetSort();
        ImGui.PopID();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Main.PenumbraOrderTip);
        sortButtonWidth = ImGui.GetItemRectSize().X;
        ImGui.SameLine();
        ImGui.BeginDisabled(!library.AnyFolderOpen(s.Library));
        ImGui.PushID("collapse-folders");
        if (ImGuiComponents.IconButton(FontAwesomeIcon.AngleDoubleUp)) library.CollapseAll(s.Library);
        ImGui.PopID();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Main.CollapseFoldersTip);
        collapseButtonWidth = ImGui.GetItemRectSize().X;

        // SortTristate: unsorted is a state (Penumbra's order), so no first-frame sort and a third header click goes back
        var flags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortTristate | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.NoBordersInBody
                    | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings;
        if (!ImGui.BeginTable("##songs", 5, flags, new Vector2(0, -libraryReserve))) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        var m = Strings.Main;
        ImGui.TableSetupColumn(m.ColSong, ImGuiTableColumnFlags.WidthStretch, 3f, (uint)SongSort.Name);
        // Resizable for the session; widths aren't saved.
        const ImGuiTableColumnFlags Fixed = ImGuiTableColumnFlags.WidthFixed;
        ImGui.TableSetupColumn(m.ColKey, Fixed, ColumnWidth(m.ColKey, "12A"), (uint)SongSort.Key);
        ImGui.TableSetupColumn(m.ColBpm, Fixed, ColumnWidth(m.ColBpm, "000"), (uint)SongSort.Bpm);
        ImGui.TableSetupColumn(m.ColEnergy, Fixed, ColumnWidth(m.ColEnergy, "10"), (uint)SongSort.Energy);
        ImGui.TableSetupColumn(m.ColLength, Fixed, ColumnWidth(m.ColLength, "00:00:00"), (uint)SongSort.Length);
        ImGui.TableHeadersRow();
        // the Penumbra-order button: clear the header's sort too, or its arrow stays and a later spec brings it back
        if (library.TakeSortReset()) ImGuiP.TableSetColumnSortDirection(0, ImGuiSortDirection.None, false);
        var sort = ImGui.TableGetSortSpecs();
        if (sort.SpecsDirty)
        {
            if (sort.SpecsCount > 0) { var spec = sort.Specs; library.SetSort((SongSort)spec.ColumnUserID, spec.SortDirection == ImGuiSortDirection.Descending); }
            else library.SetSort(SongSort.Library, false);   // no header sorted: Penumbra's order
            sort.SpecsDirty = false;
        }

        var folders = library.FolderRows(s.Library);
        // The clipper sizes the list from the first row's height, so every row must be equally tall:
        // song rows hold a key chip (taller than text), so folder rows get the same minimum height.
        float rowHeight = Shiny.KeyChipHeight() + 2 * ImGui.GetStyle().CellPadding.Y;
        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(folders.Count, rowHeight);
        while (clipper.Step())
        {
            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                if (folders[i].IsFolder) DrawFolderRow(folders[i], s.Library, i, rowHeight);
                else DrawSongRow(s.Library, folders[i].Song!, i, rowHeight, s.ModRoot);
            }
        }
        clipper.End();
        clipper.Destroy();
        ImGui.EndTable();
        float tableBottom = ImGui.GetItemRectMax().Y;
        tour.Mark(TourTarget.Songs, songsTop, ImGui.GetItemRectMax());
        DrawLibraryMenu(s);
        DrawPreviewLine(s);
        DrawPreviewSeek();
        previewLineHeight = Math.Max(0, ImGui.GetCursorScreenPos().Y - tableBottom);
    }

    /// <summary>The headphone line and its seek bar, before they have been drawn once.</summary>
    private static float PreviewLineEstimate() =>
        ImGui.GetStyle().ItemSpacing.Y + ImGui.GetFrameHeightWithSpacing() + ImGui.GetTextLineHeightWithSpacing();

    /// <summary>
    /// Headphone mode's seek bar, a thin line under the headphone line with the time at its right. Click or drag to jump
    /// in the song playing on the PC (not the set): the jump happens on release. Empty and inert when nothing plays.
    /// </summary>
    private void DrawPreviewSeek()
    {
        var progress = previewVm.Progress();
        if (progress == null) previewSeekDrag = null;
        string time = progress?.Text ?? "";
        var style = ImGui.GetStyle();
        float timeWidth = ImGui.CalcTextSize("00:00:00 / 00:00:00").X;
        float width = Math.Max(ImGui.GetFontSize() * 4, ImGui.GetContentRegionAvail().X - timeWidth - style.ItemSpacing.X);
        float lineHeight = ImGui.GetTextLineHeight();
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##previewseek", new Vector2(width, lineHeight));
        bool hovered = ImGui.IsItemHovered();
        if (progress != null)
        {
            float at = Math.Clamp((ImGui.GetIO().MousePos.X - min.X) / width, 0, 1);
            if (ImGui.IsItemActive()) previewSeekDrag = at;
            if (ImGui.IsItemDeactivated() && previewSeekDrag is { } to)
            {
                previewSeekDrag = null;
                previewVm.Seek(to);
            }
            if (hovered) ImGui.SetTooltip(Strings.Library.PreviewSeekTip);
        }
        float fraction = previewSeekDrag ?? progress?.Fraction ?? 0;
        float thickness = Math.Max(3, MathF.Round(ImGui.GetFontSize() * 0.3f));
        float y = min.Y + (lineHeight - thickness) / 2;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(new Vector2(min.X, y), new Vector2(min.X + width, y + thickness), ImGui.GetColorU32(ImGuiCol.FrameBg), thickness / 2);
        if (progress != null)
        {
            var fill = ImGui.GetColorU32(hovered || previewSeekDrag != null ? p.AccentBright : p.Accent);
            float end = min.X + width * fraction;
            if (end > min.X) dl.AddRectFilled(new Vector2(min.X, y), new Vector2(end, y + thickness), fill, thickness / 2);
            dl.AddCircleFilled(new Vector2(end, y + thickness / 2), thickness * 1.2f, fill);
        }
        ImGui.SameLine();
        ImGui.TextColored(p.TextDim, time);
    }

    /// <summary>
    /// Headphone mode's line under the songs: what is previewing (or why it couldn't), its volume, and a stop button. The
    /// preview plays on the PC's own output only (docs/design/headphone-mode.md).
    /// </summary>
    private void DrawPreviewLine(ControllerSnapshot s)
    {
        var style = ImGui.GetStyle();
        var (text, tone, stopEnabled) = previewVm.Line();
        // the library column's right edge (the line is drawn in a table column, not a child window), and what sits
        // against it: the slider, its visible label, and the stop button
        float right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        float stopWidth = ImGui.GetFrameHeight();
        float sliderWidth = ImGui.GetFontSize() * 7;
        float labelWidth = ImGui.CalcTextSize(Strings.Library.PreviewVolume).X + style.ItemInnerSpacing.X;
        float controls = sliderWidth + labelWidth + style.ItemSpacing.X + stopWidth;
        float textWidth = Math.Max(0, ImGui.GetContentRegionAvail().X - controls - style.ItemSpacing.X);
        ImGui.AlignTextToFramePadding();
        var (shown, cut) = MiniMode.Ellipsize(text, textWidth, t => ImGui.CalcTextSize(t).X);
        ImGui.TextColored(ToneColor(tone), shown);
        if (cut && ImGui.IsItemHovered()) ImGui.SetTooltip(text);
        ImGui.SameLine(0, 0);
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX() + style.ItemSpacing.X, right - controls));
        int volume = previewVm.Volume;
        ImGui.SetNextItemWidth(sliderWidth);
        if (ImGui.SliderInt(Strings.Library.PreviewVolumeSlider, ref volume, 0, 100, "%d", ImGuiSliderFlags.AlwaysClamp)) previewVm.VolumeChanged(volume);
        if (ImGui.IsItemDeactivatedAfterEdit()) previewVm.VolumeDeactivated(s);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Library.PreviewVolumeTip);
        ImGui.SameLine();
        ImGui.BeginDisabled(!stopEnabled);
        if (ImGuiComponents.IconButton(PreviewViewModel.StopLabel(), new Vector2(stopWidth / ImGuiHelpers.GlobalScale))) previewVm.Stop();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Library.PreviewStopTip);
    }

    private void DrawLibraryMenu(ControllerSnapshot s)
    {
        if (library.TakeMenuRequest()) ImGui.OpenPopup("##libmenu");
        if (!ImGui.BeginPopup("##libmenu")) return;
        int n = library.MenuKeys(s.Library).Count;
        if (ImGui.MenuItem(LibraryViewModel.MenuLabel(Strings.Library.QueueAtEnd, n) + "###queueatend", "", false, n > 0)) library.QueueAtEnd(s.Library);
        if (ImGui.MenuItem(LibraryViewModel.MenuLabel(Strings.Library.QueueNext, n) + "###queuenext", "", false, n > 0)) library.QueueNext(s.Library);
        if (n > 0 && EnergyMenu(LibraryViewModel.MenuLabel(Strings.Library.EnergyVerb, n), library.MenuHasOverride(s.Library)) is { } pick) library.SetMenuEnergy(s.Library, pick.Energy);
        ImGui.EndPopup();
    }

    /// <summary>The "Energy" submenu: 1..10, and "Clear my energy" when one is set. Null when nothing was picked.</summary>
    private static (int? Energy, bool Picked)? EnergyMenu(string label, bool hasOverride)
    {
        if (!ImGui.BeginMenu(label + "###energy")) return null;
        (int?, bool)? result = null;
        for (int e = 1; e <= 10; e++)
            if (ImGui.MenuItem(e.ToString())) result = (e, true);
        ImGui.Separator();
        if (ImGui.MenuItem(Strings.Main.ClearMyEnergyItem, "", false, hasOverride)) result = (null, true);
        ImGui.EndMenu();
        return result;
    }

    /// <summary>Puts the next item at the right edge of the current column (or window) on this line.</summary>
    private static void RightAlign(float width)
    {
        ImGui.SameLine();
        float x = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width;
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), x));
    }

    /// <summary>Like <see cref="RightAlign"/>, but on a line of its own when the row has no room left.</summary>
    private static void RightAlignOrWrap(float width)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < width) ImGui.NewLine();
        float x = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width;
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), x));
    }

    /// <summary>Wide enough for the header (with its sort arrow) and the widest expected value.</summary>
    private static float ColumnWidth(string header, string sample) =>
        Math.Max(ImGui.CalcTextSize(header).X + ImGui.GetFontSize() + 6, ImGui.CalcTextSize(sample).X + 8);

    private void DrawFolderRow(LibraryRow folder, SongLibrary lib, int index, float rowHeight)
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
        ImGui.TableNextColumn();
        Shiny.RowGlow(p, ImGui.GetFrameHeight());
        ImGui.PushID(index);
        string arrow = folder.Open ? "v" : ">";
        ImGui.PushStyleColor(ImGuiCol.Text, p.AccentBright);
        // A double-click only opens and closes: a whole folder is queued from the right-click menu, never by accident.
        if (ImGui.Selectable($"{arrow}  {folder.Label}##folder", false, ImGuiSelectableFlags.SpanAllColumns) && !library.Dragging)
            library.ToggleFolder(folder.FolderKey);
        ImGui.PopStyleColor();
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)) library.BeginDrag(lib, folder);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(folder);
        if (!library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.FolderRowTip);
        ImGui.PopID();
        ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        ImGui.TextColored(p.TextDim, folder.Count.ToString());
    }

    private void DrawSongRow(SongLibrary lib, Song song, int index, float rowHeight, string? modRoot)
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
        ImGui.TableNextColumn();
        ImGui.Indent(14);
        ImGui.PushID(index);
        // Headphone mode's play button sits at the start of the cell, drawn over the row's Selectable after it; the name
        // starts after the button. Its square is the font size: already scaled, so IconButton (which scales again) gets
        // it divided back. While the mouse is on it, none of the row's own click, drag, menu or tooltip happens.
        float cellX = ImGui.GetCursorPosX();
        float previewSize = ImGui.GetFontSize();
        var previewMin = ImGui.GetCursorScreenPos();
        bool overPreview = ImGui.IsMouseHoveringRect(previewMin, previewMin + new Vector2(previewSize, previewSize));
        ImGui.SetCursorPosX(cellX + previewSize + ImGui.GetStyle().ItemSpacing.X);
        string? reason = LibraryViewModel.Reason(song);
        if (reason != null) ImGui.PushStyleColor(ImGuiCol.Text, p.Warn);
        bool sel = library.Selected.Contains(song.Key);
        if (ImGui.Selectable(LibraryViewModel.Label(song.Parsed.Display) + "##row", sel, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick | ImGuiSelectableFlags.AllowItemOverlap) && !library.Dragging && !overPreview)
        {
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) library.Add(lib, song.Key);
            else if (ImGui.GetIO().KeyShift) library.SelectRange(lib, song.Key);
            else library.ToggleSelected(song.Key, ImGui.GetIO().KeyCtrl);
        }
        if (reason != null) ImGui.PopStyleColor();
        if (!overPreview && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4))
            library.BeginDrag(lib, new LibraryRow(LibraryViewModel.FolderKeyOf(song.Key), song.Parsed.Display, 1, true, song));
        if (!overPreview && ImGui.IsItemClicked(ImGuiMouseButton.Right)) library.OpenMenu(new LibraryRow(LibraryViewModel.FolderKeyOf(song.Key), song.Parsed.Display, 1, true, song));
        if (!overPreview && !library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(reason ?? Strings.Main.SongRowTip);
        ImGui.SameLine();
        ImGui.SetCursorPosX(cellX);
        var (stop, enabled, tip) = previewVm.Button(song, modRoot);
        ImGui.BeginDisabled(!enabled);
        // No vertical frame padding: a button's padding becomes the row's text baseline, which pushes the text of the later
        // columns down and makes the row taller than rowHeight. The list clipper sizes the scroll from rowHeight, so the
        // last songs ended up out of reach. The button's size is explicit and its icon centred, so it looks the same.
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0));
        bool pressed = ImGuiComponents.IconButton(PreviewViewModel.ButtonLabel(stop), new Vector2(previewSize / ImGuiHelpers.GlobalScale));
        ImGui.PopStyleVar();
        if (pressed) previewVm.Press(song, modRoot);
        ImGui.EndDisabled();
        if (!library.Dragging && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);
        ImGui.PopID();
        ImGui.Unindent(14);
        ImGui.TableNextColumn();
        Shiny.KeyChip(p, song.Parsed.CamelotCode);
        ImGui.TableNextColumn();
        ImGui.TextColored(p.TextDim, Format.Bpm(song.Parsed.Bpm));
        ImGui.TableNextColumn();
        var (energy, own) = library.EnergyCell(song);
        if (energy != null) ImGui.TextColored(own ? p.Highlight : p.TextDim, Format.Energy(energy));
        else ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight()));
        if (!library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(LibraryViewModel.EnergyTooltip(energy, own));
        ImGui.TableNextColumn();
        ImGui.TextColored(p.TextDim, song.Parsed.Length == null ? "" : Format.Time(song.Parsed.Length));
    }

    // ------------------------------------------------------------------ queue

    private void DrawQueue(ControllerSnapshot s)
    {
        queue.Prune(s.Queue);
        cueDropTarget = null;
        ImGui.TextColored(p.AccentBright, string.Format(Strings.Main.QueueTitleFmt, s.Queue.Count));
        ImGui.SameLine();
        var (totalText, totalTip) = queue.TotalLabel(s);
        ImGui.TextColored(p.TextDim, totalText);
        if (totalTip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(totalTip);
        ImGui.SameLine();
        ImGui.TextColored(p.TextDim, "·  " + QueueViewModel.Remaining(s));
        var now = TimeSpan.FromSeconds(ImGui.GetTime());
        bool armed = queue.ClearArmed(now);
        bool canMix = QueueViewModel.CanAutoMix(s);
        bool mixArmed = canMix && queue.AutoMixArmed(now);
        // RightAlign, not ...OrWrap: arming widens the label, and a wrap would move the button out from under the second click.
        RightAlign(autoMixWidth + ImGui.GetStyle().ItemInnerSpacing.X + mixShapeWidth + ImGui.GetStyle().ItemSpacing.X + clearWidth);
        ImGui.BeginDisabled(!canMix);
        if (mixArmed) ImGui.PushStyleColor(ImGuiCol.Button, p.Accent);
        ImGui.PushID("queue-automix");
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Magic, mixArmed ? Strings.Main.ReallyMix : Strings.Main.AutoMix)) queue.AutoMixClicked(s, now);
        ImGui.PopID();
        if (mixArmed) ImGui.PopStyleColor();
        ImGui.EndDisabled();
        autoMixWidth = ImGui.GetItemRectSize().X;
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Shiny.WrappedTooltip(QueueViewModel.AutoMixTooltip(s));
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        ImGui.PushID("queue-automix-shape");
        bool pickShape = ImGuiComponents.IconButton(FontAwesomeIcon.CaretDown);
        ImGui.PopID();
        mixShapeWidth = ImGui.GetItemRectSize().X;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Format(Strings.Main.MixShapeFmt, QueueViewModel.ShapeName(s.AutoMixShape)));
        if (pickShape) ImGui.OpenPopup("##mixshape");
        if (ImGui.BeginPopup("##mixshape"))
        {
            if (ImGui.MenuItem(Strings.Main.ShapeMountainItem, "", s.AutoMixShape == MixShape.Mountain)) queue.PickMixShape(s, MixShape.Mountain);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.ShapeMountainTip);
            if (ImGui.MenuItem(Strings.Main.ShapeExplosiveItem, "", s.AutoMixShape == MixShape.ExplosiveStart)) queue.PickMixShape(s, MixShape.ExplosiveStart);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.ShapeExplosiveTip);
            if (ImGui.MenuItem(Strings.Main.ShapeBigFinishItem, "", s.AutoMixShape == MixShape.BigFinish)) queue.PickMixShape(s, MixShape.BigFinish);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.ShapeBigFinishTip);
            if (ImGui.MenuItem(Strings.Main.ShapeWavesItem, "", s.AutoMixShape == MixShape.Waves)) queue.PickMixShape(s, MixShape.Waves);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Main.ShapeWavesTip);
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(s.Queue.Count == 0);
        if (armed) ImGui.PushStyleColor(ImGuiCol.Button, p.Danger);
        ImGui.PushID("queue-clear");   // IconButtonWithText's id is its label: "Clear" would clash with the library's Clear
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Trash, armed ? Strings.Main.ReallyClear : Strings.Main.ClearQueue)) queue.ClearClicked(now);
        ImGui.PopID();
        if (armed) ImGui.PopStyleColor();
        ImGui.EndDisabled();
        clearWidth = ImGui.GetItemRectSize().X;
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(QueueViewModel.IsActive(s) ? Strings.Main.ClearTipActive : Strings.Main.ClearTip);
        Shiny.SectionHeading(p, "");

        var savedTop = ImGui.GetCursorScreenPos();
        float savedWidth = ImGui.GetContentRegionAvail().X;
        DrawSavedQueues(s);
        tour.Mark(TourTarget.SavedQueues, savedTop, new Vector2(savedTop.X + savedWidth, ImGui.GetCursorScreenPos().Y));

        if (QueueViewModel.MessageText(s) is { } msg) ImGui.TextColored(p.TextDim, msg);
        DrawCueQueueHeader(s);

        var queueTop = ImGui.GetCursorScreenPos();
        Shiny.EnergyLine(p, queue.EnergyLayout(s, ImGui.GetContentRegionAvail().X, EnergyLineHeight), EnergyLineHeight);

        // Tristate: no sort until a header is clicked, so opening the window never reorders the queue.
        var flags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.SizingStretchProp
                    | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortTristate | ImGuiTableFlags.NoSavedSettings
                    | ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.NoBordersInBody;
        if (ImGui.BeginTable("##queue", 6, flags, new Vector2(0, -1)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            var m = Strings.Main;
            ImGui.TableSetupColumn(m.ColSong, ImGuiTableColumnFlags.WidthStretch, 3f, (uint)SongSort.Name);
            ImGui.TableSetupColumn(m.ColKey, ImGuiTableColumnFlags.WidthFixed, ColumnWidth(m.ColKey, "12A"), (uint)SongSort.Key);
            ImGui.TableSetupColumn(m.ColBpm, ImGuiTableColumnFlags.WidthFixed, ColumnWidth(m.ColBpm, "000"), (uint)SongSort.Bpm);
            ImGui.TableSetupColumn(m.ColEnergy, ImGuiTableColumnFlags.WidthFixed, ColumnWidth(m.ColEnergy, "10"), (uint)SongSort.Energy);
            ImGui.TableSetupColumn(m.ColLength, ImGuiTableColumnFlags.WidthFixed, ColumnWidth(m.ColLength, "00:00:00"), (uint)SongSort.Length);
            ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort, 110);
            ImGui.TableHeadersRow();
            float bodyTop = ImGui.GetItemRectMax().Y;
            queue.RowSpans.Clear();
            var qsort = ImGui.TableGetSortSpecs();
            if (qsort.SpecsDirty)
            {
                if (qsort.SpecsCount > 0) queue.HeaderSort((SongSort)qsort.Specs.ColumnUserID, qsort.Specs.SortDirection == ImGuiSortDirection.Descending);
                else queue.HeaderSortCleared();
                qsort.SpecsDirty = false;
            }
            queue.BeginBlocks();
            bool cueDrag = cue.Dragging != null;
            bool overQueue = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            float mouseY = ImGui.GetMousePos().Y;
            cueHover = cueDrag && overQueue ? QueueViewModel.BlockAt(queue.LastBlocks, mouseY) : null;
            bool transport = QueueViewModel.TransportEnabled(s);
            for (int i = 0; i < s.Queue.Count; i++)
            {
                DrawQueueRow(s, s.Queue[i], i, transport);
                DrawCueLines(s, s.Queue[i], i);
            }
            if (library.Dragging && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) DrawLibraryDrop(bodyTop);
            if (cueDrag && overQueue)
            {
                cueDropTarget = QueueViewModel.BlockAt(queue.Blocks, mouseY);
                var win = ImGui.GetWindowPos();
                ImGui.SetScrollY(ImGui.GetScrollY() + QueueViewModel.AutoScrollDelta(mouseY, bodyTop, win.Y + ImGui.GetWindowSize().Y, ImGui.GetFrameHeight(), ImGui.GetIO().DeltaTime));
            }
            ImGui.EndTable();
            tour.Mark(TourTarget.Queue, queueTop, ImGui.GetItemRectMax());
        }
        DrawQueueMenu(s);
        if (queue.Dragging != null && !ImGui.IsMouseDown(ImGuiMouseButton.Left)) queue.EndDrag(s);

    }

    private void DrawQueueMenu(ControllerSnapshot s)
    {
        if (queue.TakeMenuRequest()) ImGui.OpenPopup("##qmenu");
        if (!ImGui.BeginPopup("##qmenu")) return;
        if (QueueViewModel.MenuRow(s, queue.MenuEntry) is not { } row) { ImGui.CloseCurrentPopup(); ImGui.EndPopup(); return; }
        string? blocked = QueueViewModel.RemoveBlockedReason(row);
        if (ImGui.MenuItem(Strings.Main.DeleteItem, "", false, blocked == null)) { queue.Remove(row); queue.CloseMenu(); }
        if (blocked != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(blocked);
        string? noFilter = LibraryViewModel.CompatibleBlockedReason(row.Bpm, row.Code, row.Energy);
        if (ImGui.MenuItem(Strings.Main.FilterCompatibleItem, "", false, noFilter == null)) { library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange); queue.CloseMenu(); }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(noFilter ?? LibraryViewModel.CompatibleHint(row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange)!);
        if (EnergyMenu(Strings.Main.QueueEnergy, row.EnergyOverridden) is { } pick) { queue.SetEnergy(row, pick.Energy); queue.CloseMenu(); }
        if (s.Cue is { } cv && !cv.Catalog.IsEmpty)
        {
            ImGui.Separator();
            if (ImGui.MenuItem(Strings.Cue.EditItem)) { cue.OpenOn(row.EntryId, CueTab.Dance); library.CancelDrag(); queue.CloseMenu(); }
            if (ImGui.MenuItem(Strings.Cue.CopyCueItem)) { cue.CopyRow(row); queue.CloseMenu(); }
            if (ImGui.MenuItem(Strings.Cue.PasteCueItem, "", false, cue.Clipboard != null)) { cue.PasteOn(queue.ActOn(s.Queue, row.EntryId)); queue.CloseMenu(); }
        }
        ImGui.EndPopup();
    }

    // a library song held over the queue: where it lands, the line there, and scrolling at the edges
    private void DrawLibraryDrop(float bodyTop)
    {
        float mouseY = ImGui.GetMousePos().Y;
        var mids = queue.RowSpans.Select(r => (r.Min + r.Max) / 2).ToList();
        int slot = QueueViewModel.InsertSlot(mouseY, bodyTop, mids);
        library.HoverSlot(slot);
        var win = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        float x0 = win.X + ImGui.GetWindowContentRegionMin().X, x1 = win.X + ImGui.GetWindowContentRegionMax().X;
        ImGui.PushClipRect(win, win + size, false);
        Shiny.DropLine(p, QueueViewModel.DropLineY(slot, queue.RowSpans, bodyTop), x0, x1);
        ImGui.PopClipRect();
        ImGui.SetScrollY(ImGui.GetScrollY() + QueueViewModel.AutoScrollDelta(mouseY, bodyTop, win.Y + size.Y, ImGui.GetFrameHeight(), ImGui.GetIO().DeltaTime));
    }

    // with the setting on, a right-click also shows the songs that mix well with this one
    private void QueueRightClick(ControllerSnapshot s, QueueRow row)
    {
        if (library.Dragging) return;
        if (queue.RightClick(row, s.AutoFilterCompatible)) library.FilterCompatible(s.Library, row.Bpm, row.Code, row.Energy, s.CompatibleEnergyRange, reopen: false);   // automatic: closed folders stay closed
    }

    private void DrawQueueRow(ControllerSnapshot s, QueueRow row, int index, bool transport)
    {
        ImGui.TableNextRow();
        ImGui.PushID(row.EntryId.GetHashCode());
        ImGui.TableNextColumn();
        var color = row.IsCurrent ? p.Highlight : row.Status != EntryStatus.Ok ? p.Warn : row.IsPlayed ? p.TextDim : p.Text;
        if (row.IsCurrent) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(p.Accent with { W = 0.35f }));
        if (cueHover == row.EntryId) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Shiny.DropHighlight(p));   // a dance held over it
        bool dragged = queue.Dragging == row.EntryId;
        bool picked = cue.Open && queue.Selection.Contains(row.EntryId);   // the panel's target
        if (dragged) color = color with { W = 0.35f };   // its slot shows as a ghost while it floats
        // Headphone mode's button sits at the start of the cell, beside the Selectable (which covers only this cell), never
        // under it: a press can't reach the row. It is drawn after everything that reads the Selectable as the last item.
        // A cell too narrow for both keeps the name only.
        float cellX = ImGui.GetCursorPosX();
        float cellLeft = ImGui.GetCursorScreenPos().X - ImGui.GetStyle().CellPadding.X;
        float previewSize = ImGui.GetFontSize();
        bool headphones = PreviewViewModel.QueueButtonFits(ImGui.GetContentRegionAvail().X, previewSize, ImGui.GetStyle().ItemSpacing.X);
        if (headphones) ImGui.SetCursorPosX(cellX + previewSize + ImGui.GetStyle().ItemSpacing.X);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        bool clicked = ImGui.Selectable((row.IsCurrent ? "> " : "") + LibraryViewModel.Label(row.Shown) + "##q", dragged || picked, ImGuiSelectableFlags.AllowDoubleClick);
        // a double-click whose first click was on a headphones button and slid over here isn't one on the song
        if (clicked && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && previewVm.QueueButtonJustClicked(ImGui.GetTime(), ImGui.GetIO().MouseDoubleClickTime)) clicked = false;
        if (clicked && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (transport && row.Status == EntryStatus.Ok) queue.Play(s, row.EntryId);   // double-click skips to this song
        }
        else if (clicked && cue.Open && queue.Dragging == null) queue.Click(s.Queue, row.EntryId, ImGui.GetIO().KeyCtrl, ImGui.GetIO().KeyShift);
        ImGui.PopStyleColor();
        rowMin = ImGui.GetItemRectMin().Y;
        if (!queue.ShowChanges && s.Cue is { } cv && !cv.Catalog.IsEmpty) DrawCueIcons(cueLines.For(row.EntryId, row.Cue, cv));
        if (library.Dragging) queue.RowSpans.Add((ImGui.GetItemRectMin().Y, ImGui.GetItemRectMax().Y));
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4)) queue.BeginDrag(row.EntryId);
        if (queue.Dragging != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) queue.HoverDrop(index);
        // a drag over the headphones button is still over this row
        if (headphones && queue.Dragging != null && ImGui.IsMouseHoveringRect(new Vector2(cellLeft, ImGui.GetItemRectMin().Y), new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y))) queue.HoverDrop(index);
        if (dragged) Shiny.DragCard(p, LibraryViewModel.Safe(row.Shown));
        if (queue.Dragging != null && queue.DropIndex == index && !dragged && QueueViewModel.DropBelow(s, queue.Dragging.Value, index) is { } below)
        {
            var win = ImGui.GetWindowPos();
            float x0 = win.X + ImGui.GetWindowContentRegionMin().X, x1 = win.X + ImGui.GetWindowContentRegionMax().X;
            ImGui.PushClipRect(win, win + ImGui.GetWindowSize(), false);   // across every column, not just Song
            // below a song's cue lines too: they move with it
            float bottom = queue.LastBlocks.FirstOrDefault(b => b.EntryId == row.EntryId) is { EntryId: var bid } last && bid == row.EntryId ? last.Max : ImGui.GetItemRectMax().Y;
            Shiny.DropLine(p, below ? bottom + 1 : ImGui.GetItemRectMin().Y - 1, x0, x1);
            ImGui.PopClipRect();
        }
        if (queue.Dragging == null && !library.Dragging && ImGui.IsItemHovered())
        {
            string info = QueueViewModel.RowInfo(row);
            ImGui.SetTooltip(info + "\n" + QueueViewModel.RowHint(s.AutoFilterCompatible));
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) QueueRightClick(s, row);
        if (headphones)
        {
            var (stop, enabled, tip) = previewVm.QueueButton(row, s.ModRoot, s.LibraryLoaded, s.Scanning);
            ImGui.SameLine();
            ImGui.SetCursorPosX(cellX);
            ImGui.BeginDisabled(!enabled);
            // no vertical padding: it would push down the text of the cells after this one
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0));
            bool pressed = ImGuiComponents.IconButton(PreviewViewModel.QueueButtonLabel(stop), new Vector2(previewSize / ImGuiHelpers.GlobalScale));
            ImGui.PopStyleVar();
            if (pressed) previewVm.PressQueue(row, s.ModRoot);
            ImGui.EndDisabled();
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) previewVm.QueueButtonClicked(ImGui.GetTime());
            if (queue.Dragging == null && !library.Dragging && cue.Dragging == null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);
        }
        ImGui.TableNextColumn();
        Shiny.KeyChip(p, row.Code);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) QueueRightClick(s, row);
        ImGui.TableNextColumn();
        if (row.Bpm is { } bpm) ImGui.TextColored(p.TextDim, bpm.ToString());
        else ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight()));   // a blank cell still takes the right-click
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) QueueRightClick(s, row);
        ImGui.TableNextColumn();
        if (row.Energy is { } e)
        {
            ImGui.TextColored(row.EnergyOverridden ? p.Highlight : p.TextDim, Format.Energy(e));
            if (!library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(LibraryViewModel.EnergyTooltip(e, row.EnergyOverridden));
        }
        else
        {
            ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight()));
            if (!library.Dragging && ImGui.IsItemHovered()) ImGui.SetTooltip(LibraryViewModel.EnergyTooltip(null, false));
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) QueueRightClick(s, row);
        ImGui.TableNextColumn();
        ImGui.TextColored(p.TextDim, Format.Time(row.Length));
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) QueueRightClick(s, row);
        ImGui.TableNextColumn();
        ImGui.BeginDisabled(!transport || row.Status != EntryStatus.Ok);
        if (ImGuiComponents.IconButton(1, FontAwesomeIcon.Play)) queue.Play(s, row.EntryId);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(Strings.Main.PlayNowTip);
        ImGui.SameLine();
        ImGui.BeginDisabled(index == 0);
        if (ImGuiComponents.IconButton(2, FontAwesomeIcon.ArrowUp)) queue.Move(row.EntryId, -1);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(index == s.Queue.Count - 1);
        if (ImGuiComponents.IconButton(3, FontAwesomeIcon.ArrowDown)) queue.Move(row.EntryId, +1);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!QueueViewModel.CanRemove(row));
        if (ImGuiComponents.IconButton(4, FontAwesomeIcon.Times)) queue.Remove(row);
        ImGui.EndDisabled();
        if (QueueViewModel.RemoveBlockedReason(row) is { } why && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(why);
        ImGui.PopID();
    }

    // ------------------------------------------------------------------ dances & VFX in the queue

    /// <summary>"Show changes", and while the panel is open the hint (or, while a dance is held, where to drop it).</summary>
    private void DrawCueQueueHeader(ControllerSnapshot s)
    {
        if (s.Cue is not { } cv || cv.Catalog.IsEmpty) return;   // no dance & VFX mods: the queue looks as it always did
        bool show = queue.ShowChanges;
        if (ImGui.Checkbox(Strings.Cue.ShowChangesCheck, ref show)) queue.ShowChanges = show;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Cue.ShowChangesTip);
        if (!cue.Open) return;
        ImGui.SameLine();
        ImGui.TextColored(cue.Dragging != null ? p.Highlight : p.TextDim, cue.Dragging != null ? Strings.Cue.QueueDragHint : Strings.Cue.QueueHint);
    }

    /// <summary>"Show changes" off: small marks at the end of the song cell instead of the lines.</summary>
    private void DrawCueIcons(System.Collections.Generic.IReadOnlyList<CueLine> lines)
    {
        if (lines.Count == 0) return;
        float h = ImGui.GetTextLineHeight();
        var max = ImGui.GetItemRectMax();
        float x = max.X - lines.Count * (h + 2) - 2;
        float y = ImGui.GetItemRectMin().Y + (max.Y - ImGui.GetItemRectMin().Y - h) / 2;
        foreach (var line in lines)
        {
            var color = line.Warn ? p.Warn : line.Kind == CueLineKind.Dance ? p.Highlight : p.AccentBright;
            if (line.Kind == CueLineKind.Dance) Shiny.DrawDance(new Vector2(x, y), color);
            else Shiny.DrawSparkle(new Vector2(x, y), color);
            x += h + 2;
        }
        if (ImGui.IsItemHovered() && queue.Dragging == null && cue.Dragging == null && !library.Dragging && ImGui.GetMousePos().X >= max.X - lines.Count * (h + 2) - 2)
            ImGui.SetTooltip(string.Join("\n", lines.Select(l => l.Tooltip)));
    }

    /// <summary>
    /// The song's dance and VFX lines, as extra rows of the song (same id scope, not queue entries), and while a dance
    /// is held over the song, the preview line. Records the song's whole block for drops.
    /// </summary>
    private void DrawCueLines(ControllerSnapshot s, QueueRow row, int index)
    {
        float blockMax = ImGui.GetItemRectMax().Y;
        float rowTop = rowMin;
        var view = s.Cue;
        bool hover = cueHover == row.EntryId;
        ImGui.PushID(row.EntryId.GetHashCode());
        if (view != null && !view.Catalog.IsEmpty && queue.ShowChanges && row.Cue != null)
        {
            var lines = cueLines.For(row.EntryId, row.Cue, view);
            foreach (var line in lines)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (hover) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Shiny.DropHighlight(p));
                if (row.IsCurrent) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(p.Accent with { W = 0.2f }));
                ImGui.PushID(10 + (int)line.Kind);
                var color = line.Warn ? p.Warn : line.Kind == CueLineKind.Dance ? p.Highlight : p.AccentBright;
                ImGui.Indent(12);
                Shiny.Elbow(color);
                ImGui.SameLine(0, 2);
                if (line.Kind == CueLineKind.Dance) Shiny.DanceIcon(color);
                else Shiny.SparkleIcon(color);
                ImGui.SameLine(0, 4);
                var (shown, _) = MiniMode.Ellipsize(line.Text, ImGui.GetContentRegionAvail().X, t => ImGui.CalcTextSize(t).X);
                ImGui.PushStyleColor(ImGuiCol.Text, color);
                bool open = ImGui.Selectable(LibraryViewModel.Label(shown) + "##line", false);
                ImGui.PopStyleColor();
                blockMax = ImGui.GetItemRectMax().Y;
                if (open && queue.Dragging == null && cue.Dragging == null) { cue.OpenOn(row.EntryId, line.Kind == CueLineKind.Dance ? CueTab.Dance : CueTab.Vfx); library.CancelDrag(); }
                if (queue.Dragging != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)) queue.HoverDrop(index);
                if (queue.Dragging == null && cue.Dragging == null && !library.Dragging && ImGui.IsItemHovered())
                    ImGui.SetTooltip(line.Tooltip + "\n" + Strings.Cue.LineTip);
                ImGui.Unindent(12);
                ImGui.TableSetColumnIndex(5);
                if (ImGuiComponents.IconButton(5, FontAwesomeIcon.Times)) cue.ClearLine(row.EntryId, line.Kind, view.Catalog, row.Cue, view.Installed);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Cue.ClearLineTip);
                ImGui.PopID();
            }
        }
        if (hover && cue.Preview(s, row.EntryId) is { } preview)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Shiny.DropHighlight(p));
            ImGui.Indent(12);
            Shiny.Elbow(p.Highlight);
            ImGui.SameLine(0, 2);
            var (shown, _) = MiniMode.Ellipsize(preview, ImGui.GetContentRegionAvail().X, t => ImGui.CalcTextSize(t).X);
            ImGui.TextColored(p.Highlight, shown);
            blockMax = ImGui.GetItemRectMax().Y;
            ImGui.Unindent(12);
        }
        ImGui.PopID();
        queue.Blocks.Add((row.EntryId, rowTop, blockMax));
        if (library.Dragging && queue.RowSpans.Count > 0) queue.RowSpans[^1] = (queue.RowSpans[^1].Min, blockMax);   // drops land between songs
    }

    private void DrawSavedQueues(ControllerSnapshot s)
    {
        string save = queue.SaveName;
        ImGui.SetNextItemWidth(150);
        if (ImGui.InputTextWithHint("##savename", Strings.Main.QueueNameHint, ref save, SavedQueueStoreMax)) queue.SaveName = save;
        ImGui.SameLine();
        ImGui.BeginDisabled(queue.SaveName.Trim().Length == 0 || s.Queue.Count == 0);
        if (ImGui.Button(Strings.Main.SaveButton)) queue.Save(s);
        ImGui.EndDisabled();
        if (queue.PendingOverwrite is { } pending)
        {
            ImGui.SameLine();
            ImGui.TextColored(p.Warn, string.Format(Strings.Main.ReplaceFmt, pending));
            ImGui.SameLine();
            if (ImGui.Button(Strings.Main.ReplaceButton)) queue.ConfirmOverwrite();
            ImGui.SameLine();
            if (ImGui.Button(Strings.Main.CancelButton)) queue.CancelOverwrite();
        }

        if (s.SavedQueueNames.Count == 0) return;
        if (queue.SelectedSaved != null && !s.SavedQueueNames.Contains(queue.SelectedSaved)) queue.SelectedSaved = null;
        ImGui.SetNextItemWidth(150);
        if (ImGui.BeginCombo("##saved", queue.SelectedSaved is { } picked ? LibraryViewModel.Label(picked) : Strings.Main.SavedQueues))
        {
            for (int i = 0; i < s.SavedQueueNames.Count; i++)
            {
                var n = s.SavedQueueNames[i];
                if (ImGui.Selectable(LibraryViewModel.Label(n) + "##saved" + i, n == queue.SelectedSaved)) { queue.SelectedSaved = n; confirmDelete = false; }
            }
            ImGui.EndCombo();
        }
        bool has = queue.SelectedSaved != null;
        ImGui.SameLine();
        ImGui.BeginDisabled(!has || !QueueViewModel.CanLoad(s));
        if (ImGui.Button(Strings.Main.LoadButton)) queue.Load(s);
        ImGui.EndDisabled();
        if (has && !QueueViewModel.CanLoad(s) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Strings.Queue.StopFirst);
        ImGui.SameLine();
        ImGui.BeginDisabled(!has);
        if (ImGui.Button(Strings.Main.AppendButton)) queue.Append();
        ImGui.SameLine();
        if (!confirmDelete)
        {
            if (ImGui.Button(Strings.Main.DeleteButton)) confirmDelete = true;
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, p.Danger with { W = 0.7f });
            if (ImGui.Button(string.Format(Strings.Main.DeleteSavedFmt, LibraryViewModel.Label(queue.SelectedSaved!)) + "###delsaved")) { queue.Delete(); confirmDelete = false; }
            ImGui.PopStyleColor();
            ImGui.SameLine();
            if (ImGui.Button(Strings.Main.KeepButton)) confirmDelete = false;
        }
        ImGui.EndDisabled();
    }

    private const float EnergyLineHeight = 34;

    private const int SavedQueueStoreMax = Queues.SavedQueueStore.MaxNameLength + 1;
}
