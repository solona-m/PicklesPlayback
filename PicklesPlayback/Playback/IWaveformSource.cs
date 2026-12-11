using PicklesPlayback.Audio;
using PicklesPlayback.Library;

namespace PicklesPlayback.Playback;

/// <summary>The playing song's envelope, if found yet. <see cref="Pending"/>: no answer yet for this song.</summary>
internal readonly record struct WaveformLookup(WaveformEnvelope? Envelope, bool Pending);

/// <summary>Where the full window gets the playing song's waveform. Called from the UI thread every frame.</summary>
internal interface IWaveformSource
{
    /// <summary>Never blocks, never touches the disk, never throws.</summary>
    WaveformLookup Get(Song? song, string? modRoot);
}
