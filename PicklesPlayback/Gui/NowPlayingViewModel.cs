using System;
using System.Collections.Generic;
using PicklesPlayback.Playback;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

/// <summary>
/// What the now-playing card shows. Read-only: the progress bar's seek is drawn by <see cref="Shiny.SeekBar"/> and posted
/// as a command; the statics here map a point on the bar to a time.
/// </summary>
internal sealed class NowPlayingViewModel
{
    public string Title { get; }
    public string Rest { get; }
    public string? KeyCode { get; }
    public int? Bpm { get; }
    public float Progress { get; }
    public bool Indeterminate { get; }
    public string ElapsedText { get; }
    public string TotalText { get; }
    public string StateText { get; }
    public IReadOnlyList<string> Warnings { get; }
    public bool ShowBar { get; }
    /// <summary>The bar can be clicked or dragged: a song playing, its length known, the transport enabled.</summary>
    public bool CanSeek { get; }

    /// <param name="transportEnabled">The transport buttons work (Penumbra and the character ready); the mini player passes false.</param>
    public NowPlayingViewModel(PlaybackSnapshot s, bool transportEnabled = false)
    {
        var parsed = s.Song?.Parsed;
        Title = parsed?.Primary ?? "";   // idle: the panel stays quiet
        Rest = parsed?.Rest ?? "";
        KeyCode = parsed?.CamelotCode;
        Bpm = parsed?.Bpm;
        Warnings = s.Warnings;
        TotalText = Format.Time(s.Length);
        switch (s.State)
        {
            case PlaybackState.Switching:
                Progress = 0;
                ShowBar = !s.Stopping;
                ElapsedText = Format.Time(TimeSpan.Zero);
                if (s.Stopping) Title = Strings.NowPlaying.Stopping;
                StateText = s.WaitingForCharacter ? Messages.WaitingForCharacter
                    : s.Swapping ? Strings.NowPlaying.Swapping   // a song swap: no redraw is counted down
                    : string.Format(s.Stopping ? Strings.NowPlaying.StoppingRedrawFmt : Strings.NowPlaying.SwitchingRedrawFmt,
                                    (int)Math.Ceiling(Math.Max(0, (s.RedrawIn ?? TimeSpan.Zero).TotalSeconds)));
                break;
            case PlaybackState.Playing:
                ShowBar = true;
                Indeterminate = s.Length == null;
                Progress = ShimmerMath.Progress(s.Elapsed, s.Length);
                ElapsedText = Format.Time(s.Elapsed);
                StateText = s.Length == null ? Strings.NowPlaying.PlayingUnknown : Strings.NowPlaying.Playing;
                CanSeek = transportEnabled && s.Length is { } len && len > TimeSpan.Zero;
                break;
            case PlaybackState.Interrupted:
                ShowBar = false;
                ElapsedText = Format.Time(s.Elapsed);
                StateText = s.Message ?? Strings.NowPlaying.Interrupted;
                break;
            default:
                ShowBar = false;
                ElapsedText = Format.Time(TimeSpan.Zero);
                TotalText = "";
                StateText = s.Message ?? "";
                break;
        }
    }

    /// <summary>A point on the bar (0 to 1) as a time in the song, never past a second before its end.</summary>
    public static TimeSpan PositionAt(float fraction, TimeSpan length)
    {
        if (float.IsNaN(fraction) || length <= TimeSpan.Zero) return TimeSpan.Zero;
        var at = TimeSpan.FromTicks((long)(length.Ticks * (double)Math.Clamp(fraction, 0f, 1f)));
        var max = length - TimeSpan.FromSeconds(1);
        if (max < TimeSpan.Zero) max = TimeSpan.Zero;
        return at > max ? max : at;
    }

    /// <summary>The time shown while dragging (and in the bar's tooltip).</summary>
    public static string PreviewText(float fraction, TimeSpan length) => Format.Time(PositionAt(fraction, length));
}
