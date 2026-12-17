using System;
using Dalamud.Interface;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;

namespace PicklesPlayback.Gui;

/// <summary>
/// Headphone mode's UI state (docs/design/headphone-mode.md): each library row's play/stop button and the headphone line
/// under the songs table. It only forwards to <see cref="SongPreview"/> and posts the volume setting: no queue, engine
/// or Penumbra command. Text is read from <see cref="Strings"/> at call time, so a language change shows at once. The
/// volume slider posts once, when the drag ends, like the Settings sliders.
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
