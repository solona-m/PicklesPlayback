using System;
using System.Collections.Generic;
using PicklesPlayback.Playback;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

/// <summary>What the now-playing card shows. Read-only: the progress bar can't be dragged or seeked.</summary>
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

    public NowPlayingViewModel(PlaybackSnapshot s)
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
                    : string.Format(s.Stopping ? Strings.NowPlaying.StoppingRedrawFmt : Strings.NowPlaying.SwitchingRedrawFmt,
                                    (int)Math.Ceiling(Math.Max(0, (s.RedrawIn ?? TimeSpan.Zero).TotalSeconds)));
                break;
            case PlaybackState.Playing:
                ShowBar = true;
                Indeterminate = s.Length == null;
                Progress = ShimmerMath.Progress(s.Elapsed, s.Length);
                ElapsedText = Format.Time(s.Elapsed);
                StateText = s.Length == null ? Strings.NowPlaying.PlayingUnknown : Strings.NowPlaying.Playing;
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
}
