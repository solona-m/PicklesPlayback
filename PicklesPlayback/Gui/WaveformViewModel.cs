using System;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

/// <summary>
/// Whether the now-playing card shows the waveform strip this frame, and its columns. The song comes from the current
/// library's copy of the playing song (as seeking re-resolves it), so its files match the snapshot's mod root; unlike
/// seeking it ignores the song's flags (a read-only display: NotLoaded after an editor re-save changes no audio), and
/// it keeps the last copy while the same entry plays and the library briefly lacks it.
/// </summary>
internal sealed class WaveformViewModel(IWaveformSource? source)
{
    public const float StripHeight = 60;

    private Guid? lastEntry;
    private Song? lastPlaying;
    private SongLibrary? lastLibrary;
    private Song? resolved;
    private bool shownLast;
    private WaveformEnvelope? envelope;
    private TimeSpan length;
    private (WaveformEnvelope? Env, TimeSpan Length, int Count, WaveformColumns? Columns) columnsFor;

    /// <summary>The strip's height this frame: <see cref="StripHeight"/>, or 0 for no strip (the card as before).</summary>
    public float Begin(ControllerSnapshot s, bool barShown, bool indeterminate)
    {
        var pb = s.Playback;
        if (pb.CurrentEntryId != lastEntry || !ReferenceEquals(pb.Song, lastPlaying) || !ReferenceEquals(s.Library, lastLibrary))
        {
            bool sameEntry = pb.CurrentEntryId == lastEntry && ReferenceEquals(pb.Song, lastPlaying);
            Song? r = pb.Song == null ? null : s.Library.Resolve(pb.Song.Key).Song;
            resolved = pb.Song == null ? null : r ?? (sameEntry ? resolved : null);
            lastEntry = pb.CurrentEntryId;
            lastPlaying = pb.Song;
            lastLibrary = s.Library;
        }
        var lookup = source?.Get(resolved, s.ModRoot) ?? default;
        bool eligible = barShown && !indeterminate && pb.Length is { } l && l > TimeSpan.Zero;
        // While the next song's answer is pending, the space a shown strip had is kept (blank): no card-height flicker.
        bool show = eligible && (lookup.Envelope != null || (lookup.Pending && shownLast));
        shownLast = show;
        envelope = show ? lookup.Envelope : null;
        length = pb.Length ?? TimeSpan.Zero;
        return show ? StripHeight : 0;
    }

    /// <summary>The strip's columns for this width; null while the strip is held blank.</summary>
    public WaveformColumns? Columns(float width)
    {
        if (envelope == null) return null;
        int count = (int)(Math.Max(0, width) / WaveformShape.Pitch);
        if (!ReferenceEquals(columnsFor.Env, envelope) || columnsFor.Length != length || columnsFor.Count != count)
            columnsFor = (envelope, length, count, WaveformShape.Columns(envelope, length, count));
        return columnsFor.Columns;
    }

    /// <summary>What the strip adds to the card's height: it replaces the bar, so its height less the bar's; nothing without a strip.</summary>
    public static float CardExtra(float stripHeight, float barHeight) => stripHeight > 0 ? stripHeight - barHeight : 0;
}
