using System;

namespace PicklesPlayback.Preview;

/// <summary>Why a headphone preview didn't play (or stopped early).</summary>
internal enum PreviewFailure { None, NoSongFile, UnsafeSource, TooBig, ReadFailed, Unsupported, NoDevice, PlaybackFailed, Fault }

/// <summary>
/// One opened preview: decoder and output ready, not yet playing. Every member is safe to call from any thread and never
/// throws; <see cref="IDisposable.Dispose"/> is idempotent and may be slow (the device closes), so it runs off the frame.
/// </summary>
internal interface IPreviewSound : IDisposable
{
    void Play();
    /// <summary>Linear gain, 0..1.</summary>
    float Volume { set; }
    /// <summary>Playback ended by itself (the end of the song, or an error).</summary>
    bool Finished { get; }
    /// <summary>It ended with an error (decoding failed partway, or the device stopped).</summary>
    bool Failed { get; }
    /// <summary>Where the song is (the decoder's position: a little ahead of what is heard).</summary>
    TimeSpan Position { get; }
    /// <summary>The song's length; zero when it can't be told (then it can't seek either).</summary>
    TimeSpan Length { get; }
    /// <summary>Carries on from <paramref name="to"/> (clamped to the song). False when it couldn't.</summary>
    bool Seek(TimeSpan to);
}

/// <summary>Opens a song's Ogg Vorbis stream on the PC's output. Called on a background thread.</summary>
internal interface IPreviewAudio
{
    /// <summary>Throws <see cref="PreviewOpenException"/> (Unsupported or NoDevice) when it can't.</summary>
    IPreviewSound Open(ReadOnlyMemory<byte> ogg);
}

internal sealed class PreviewOpenException(PreviewFailure failure) : Exception("Headphone mode: " + failure)
{
    public PreviewFailure Failure { get; } = failure;
}
