using System;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;
using NVorbis;

namespace PicklesPlayback.Preview;

/// <summary>
/// A song's Ogg Vorbis stream as an NAudio sample source, decoded lazily into the caller's buffer (never the whole song
/// as PCM), over the given memory without copying it. Plays once: loop points are the SCD's, not the stream's, so the
/// end of the stream is the end. <see cref="Read"/> returns 0 at the end and once disposed. A lock keeps a read on
/// NAudio's playback thread from overlapping <see cref="Dispose"/> (NAudio's Stop doesn't wait for its playback loop).
/// </summary>
internal sealed class VorbisSampleProvider : ISampleProvider, IDisposable
{
    private readonly object gate = new();
    private readonly VorbisReader reader;
    private readonly Action? onDisposed;
    private bool disposed;

    /// <summary>Throws when the stream isn't Vorbis NVorbis can open (the caller maps that to Unsupported).</summary>
    /// <param name="onDisposed">Tests only: told once, inside the lock, when the decoder is disposed.</param>
    public VorbisSampleProvider(ReadOnlyMemory<byte> ogg, Action? onDisposed = null)
    {
        this.onDisposed = onDisposed;
        var seg = MemoryMarshal.TryGetArray(ogg, out var s) ? s : new ArraySegment<byte>(ogg.ToArray());
        var stream = new MemoryStream(seg.Array!, seg.Offset, seg.Count, writable: false);
        try
        {
            reader = new VorbisReader(stream, closeOnDispose: true);
            Channels = reader.Channels;
            SampleRate = reader.SampleRate;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
        if (Channels is >= 1 and <= 2 && SampleRate > 0)
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);
        else WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);   // never played: Open refuses it
    }

    private static readonly TimeSpan EndMargin = TimeSpan.FromMilliseconds(20);

    public int Channels { get; }
    public int SampleRate { get; }
    public WaveFormat WaveFormat { get; }

    /// <summary>Samples decoded so far (per channel): for tests that check the decode is lazy.</summary>
    internal long SamplePosition
    {
        get { lock (gate) return disposed ? 0 : reader.SamplePosition; }
    }

    /// <summary>How far the decoder has got (a little ahead of what is heard: the output's buffers). Zero once disposed.</summary>
    public TimeSpan Position
    {
        get { lock (gate) { try { return disposed ? TimeSpan.Zero : reader.TimePosition; } catch (Exception) { return TimeSpan.Zero; } } }
    }

    /// <summary>The stream's length, or zero when it can't be told (or once disposed).</summary>
    public TimeSpan Length
    {
        get { lock (gate) { try { return disposed ? TimeSpan.Zero : reader.TotalTime; } catch (Exception) { return TimeSpan.Zero; } } }
    }

    /// <summary>Moves the decoder, clamped to the stream; between two reads, so the output just carries on from there.
    /// False when it couldn't (disposed, or the stream can't seek).</summary>
    public bool Seek(TimeSpan to)
    {
        lock (gate)
        {
            if (disposed) return false;
            try
            {
                var length = reader.TotalTime;
                if (length <= TimeSpan.Zero) return false;
                // the decoder can't stand on the stream's very end: the last moment instead (it then ends as usual)
                var last = length > EndMargin ? length - EndMargin : TimeSpan.Zero;
                reader.TimePosition = to < TimeSpan.Zero ? TimeSpan.Zero : to > last ? last : to;
                return true;
            }
            catch (Exception) { return false; }   // untrusted stream: a failed seek leaves it playing where it was
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (gate)
        {
            if (disposed) return 0;
            int total = 0;
            while (total < count)
            {
                int n = reader.ReadSamples(buffer, offset + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            reader.Dispose();
            onDisposed?.Invoke();
        }
    }
}
