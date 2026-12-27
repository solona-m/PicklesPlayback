using System;
using Dalamud.Interface;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;

namespace PicklesPlayback.Gui;

/// <summary>
/// Headphone mode's UI state (docs/design/headphone-mode.md): each library row's play/stop button, each queue row's
/// headphones/stop button and the headphone line under the songs table. One preview, whichever row started it. It only
/// forwards to <see cref="SongPreview"/> and posts the volume setting: no queue, engine or Penumbra command. Text is
/// read from <see cref="Strings"/> at call time, so a language change shows at once. The volume slider posts once, when
/// the drag ends, like the Settings sliders.
/// </summary>
internal sealed class PreviewViewModel(SongPreview? preview, Action<EditCommand> post)
{
    private bool editing;

    public int Volume { get; private set; } = Configuration.DefaultPreviewVolume;

    /// <summary>The row button's label: its glyph and a stable id, so turning Play into Stop keeps the widget.</summary>
    public static string ButtonLabel(bool stop) => (stop ? FontAwesomeIcon.Stop : FontAwesomeIcon.Play).ToIconString() + "###preview";

    /// <summary>The line's stop button label.</summary>
    public static string StopLabel() => FontAwesomeIcon.Stop.ToIconString() + "###previewstop";

    /// <summary>
    /// The row button: Stop on the song loading or playing (always pressable), otherwise Play, disabled when the song has
    /// no .scd or Penumbra's mod folder isn't known yet.
    /// </summary>
    public (bool Stop, bool Enabled, string Tip) Button(Song song, string? modRoot)
    {
        if (preview != null && preview.IsActive(song.Key)) return (true, true, Strings.Library.PreviewStopTip);
        if (preview == null || SongSource.PickSource(song.SongFiles) == null) return (false, false, Strings.Library.PreviewNoFileTip);
        if (modRoot == null) return (false, false, Strings.Library.PreviewNoRootTip);
        return (false, true, Strings.Library.PreviewPlayTip);
    }

    public void Press(Song song, string? modRoot) =>
        preview?.Toggle(song, LibraryViewModel.Safe(song.Parsed.Display), modRoot);

    /// <summary>A queue row button's label. Headphones, not the library's triangle: the row's "Play this now" triangle performs
    /// the song to everyone.</summary>
    public static string QueueButtonLabel(bool stop) => stop ? QueueStop : QueueHeadphones;

    // built once: every queue row asks each frame, up to the whole queue
    private static readonly string QueueStop = FontAwesomeIcon.Stop.ToIconString() + "###preview";
    private static readonly string QueueHeadphones = FontAwesomeIcon.Headphones.ToIconString() + "###preview";

    /// <summary>Whether a queue row's song cell has room for the button: the name (the row's click and drag target) keeps at
    /// least two button widths, otherwise the row is drawn without it.</summary>
    public static bool QueueButtonFits(float cellWidth, float size, float gap) => cellWidth - size - gap >= 2 * size;

    /// <summary>
    /// A queue row's button: Stop on every row of the song loading or playing (even one that left the library), otherwise
    /// as the library's button, or disabled with why the row has no song. After a failure its tip gives the reason too: the
    /// Dances &amp; VFX panel can cover the headphone line.
    /// </summary>
    public (bool Stop, bool Enabled, string Tip) QueueButton(QueueRow row, string? modRoot, bool libraryLoaded, bool scanning)
    {
        if (preview != null && preview.IsActive(row.Key)) return (true, true, Strings.Library.PreviewStopTip);
        if (row.Song is { } song)
        {
            var button = Button(song, modRoot);
            bool failed = preview?.View is { State: PreviewState.Failed } v && row.Key.Equals(v.Key);
            return failed ? button with { Tip = Line().Text + "\n" + button.Tip } : button;
        }
        // The mod folder can't tell these apart: the controller sets it only when the first scan is applied.
        if (!libraryLoaded) return (false, false, scanning ? Strings.Main.ReadingSongMods : Strings.Library.PreviewNoRootTip);
        return (false, false, QueueViewModel.RowReason(row) ?? Strings.Library.PreviewNoFileTip);
    }

    private double? queueButtonClickedAt;

    /// <summary>The mouse went down on a queue row's button, enabled or not (ImGui's clock).</summary>
    public void QueueButtonClicked(double now) => queueButtonClickedAt = now;

    /// <summary>
    /// Whether a double-click now had its first click on a queue row's button. ImGui lets the two be a few pixels apart, so the
    /// second can land on the name beside it, where a double-click performs the song to everyone.
    /// </summary>
    public bool QueueButtonJustClicked(double now, double doubleClickTime) => queueButtonClickedAt is { } at && now - at <= doubleClickTime;

    /// <summary>A queue row's button: hears or stops its song. The queue and the performed song don't change.</summary>
    public void PressQueue(QueueRow row, string? modRoot)
    {
        if (preview != null && preview.IsActive(row.Key)) preview.Stop();
        else if (row.Song is { } song) Press(song, modRoot);
    }

    /// <summary>The headphone line: its text, colour and whether its stop button does anything.</summary>
    public (string Text, Tone Tone, bool StopEnabled) Line()
    {
        var v = preview?.View ?? default;
        string title = v.Title ?? "";
        return v.State switch
        {
            PreviewState.Loading => (string.Format(Strings.Library.PreviewLoadingFmt, title), Tone.Info, true),
            PreviewState.Playing => (string.Format(Strings.Library.PreviewPlayingFmt, title), Tone.Ok, true),
            PreviewState.Failed => (string.Format(Strings.Library.PreviewFailedFmt, title, Reason(v.Failure)), Tone.Warn, true),
            _ => (Strings.Library.PreviewIdle, Tone.Info, false),
        };
    }

    /// <summary>The seek bar under the line: how far the playing song is (0..1), and its time as "elapsed / length";
    /// null when nothing is playing (the bar shows empty and does nothing).</summary>
    public (float Fraction, string Text)? Progress()
    {
        if (preview?.Progress is not { } p) return null;
        float fraction = (float)Math.Clamp(p.Position.TotalSeconds / p.Length.TotalSeconds, 0, 1);
        return (fraction, Format.Time(p.Position) + " / " + Format.Time(p.Length));
    }

    /// <summary>A click or a finished drag on the seek bar.</summary>
    public void Seek(float fraction) => preview?.Seek(fraction);

    public static string Reason(PreviewFailure failure) => failure switch
    {
        PreviewFailure.NoSongFile => Strings.Library.PreviewReasonNoSongFile,
        PreviewFailure.UnsafeSource => Strings.Library.PreviewReasonUnsafeSource,
        PreviewFailure.TooBig => Strings.Library.PreviewReasonTooBig,
        PreviewFailure.ReadFailed => Strings.Library.PreviewReasonReadFailed,
        PreviewFailure.Unsupported => Strings.Library.PreviewReasonUnsupported,
        PreviewFailure.NoDevice => Strings.Library.PreviewReasonNoDevice,
        PreviewFailure.PlaybackFailed => Strings.Library.PreviewReasonPlaybackFailed,
        _ => Strings.Library.PreviewReasonFault,
    };

    /// <summary>Follows the saved volume while the slider isn't being dragged.</summary>
    public void Sync(ControllerSnapshot s)
    {
        if (!editing) Volume = Configuration.ClampPreviewVolume(s.PreviewVolume);
    }

    /// <summary>A drag applies to the playing preview at once; it is saved when the drag ends.</summary>
    public void VolumeChanged(int value)
    {
        editing = true;
        Volume = Configuration.ClampPreviewVolume(value);
    }

    public void VolumeDeactivated(ControllerSnapshot s)
    {
        if (!editing) return;
        editing = false;
        if (Volume != s.PreviewVolume) post(new EditCommand.SetPreviewVolume(Volume));
    }

    /// <summary>Each frame, before anything is drawn (the mini player and a covered library included).</summary>
    public void Frame(ControllerSnapshot s)
    {
        Sync(s);
        preview?.Update(Volume);
    }

    /// <summary>Stops the preview. Also ends a volume drag the window closed under (its release never comes).</summary>
    public void Stop()
    {
        editing = false;
        preview?.Stop();
    }
}
