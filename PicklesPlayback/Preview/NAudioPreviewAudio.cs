using System;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace PicklesPlayback.Preview;

/// <summary>
/// Headphone mode's real output: NVorbis decodes, NAudio's <see cref="WaveOutEvent"/> plays on the Windows default output
/// (the waveOut mapper converts the rate; 16-bit PCM avoids float-format quirks). The decoder is built and checked
/// before any device is opened. Called on a background thread, so <c>PlaybackStopped</c> is raised on NAudio's own
/// playback thread (no UI synchronization context is captured).
/// </summary>
/// <param name="onDecoderDisposed">Tests only: told when an opened decoder is disposed (to observe the close order).</param>
internal sealed class NAudioPreviewAudio(Func<IWavePlayer>? outputFactory = null, Action? onDecoderDisposed = null) : IPreviewAudio
{
    private readonly Func<IWavePlayer> outputFactory = outputFactory ?? (() => new WaveOutEvent { DesiredLatency = 200, NumberOfBuffers = 2 });

    public IPreviewSound Open(ReadOnlyMemory<byte> ogg)
    {
        VorbisSampleProvider provider;
        try { provider = new VorbisSampleProvider(ogg, onDecoderDisposed); }
        catch (Exception) { throw new PreviewOpenException(PreviewFailure.Unsupported); }   // untrusted input: any failure is "not Vorbis"
        if (provider.Channels is < 1 or > 2 || provider.SampleRate <= 0)
        {
            provider.Dispose();
            throw new PreviewOpenException(PreviewFailure.Unsupported);
        }

        IWavePlayer? output = null;
        try
        {
            var volume = new VolumeSampleProvider(provider);
            output = outputFactory();
            output.Init(new SampleToWaveProvider16(volume));
            return new NAudioPreviewSound(output, provider, volume);
        }
        catch (Exception)
        {
            try { output?.Dispose(); } catch (Exception) { /* closing what never opened */ }
            provider.Dispose();
            throw new PreviewOpenException(PreviewFailure.NoDevice);
        }
    }
}

/// <summary>
/// An opened preview. The <c>PlaybackStopped</c> handler only writes volatile fields, catches everything and does nothing
/// once disposed (an exception there would be unhandled on NAudio's thread). <see cref="Dispose"/> stops and closes the
/// output first, then the decoder; each step is guarded, and it is idempotent.
/// </summary>
internal sealed class NAudioPreviewSound : IPreviewSound
{
    private readonly IWavePlayer output;
    private readonly VorbisSampleProvider provider;
    private readonly VolumeSampleProvider volume;
    private volatile bool finished, failed, disposed;
    private int disposing;

    public NAudioPreviewSound(IWavePlayer output, VorbisSampleProvider provider, VolumeSampleProvider volume)
    {
        this.output = output;
        this.provider = provider;
        this.volume = volume;
        output.PlaybackStopped += OnPlaybackStopped;
    }

    public bool Finished => finished;
    public bool Failed => failed;
    public TimeSpan Position => disposed ? TimeSpan.Zero : provider.Position;
    public TimeSpan Length => disposed ? TimeSpan.Zero : provider.Length;
    public bool Seek(TimeSpan to) => !disposed && !finished && provider.Seek(to);

    public float Volume
    {
        set
        {
            if (disposed) return;
            volume.Volume = Math.Clamp(value, 0f, 1f);
        }
    }

    public void Play()
    {
        if (disposed) return;
        try { output.Play(); }
        catch (Exception)
        {
            failed = true;
            finished = true;
        }
    }

    internal void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        try
        {
            if (disposed) return;
            if (e?.Exception != null) failed = true;
            finished = true;
        }
        catch (Exception) { /* never out of NAudio's thread */ }
    }

    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref disposing, 1) != 0) return;
        disposed = true;
        try { output.PlaybackStopped -= OnPlaybackStopped; } catch (Exception) { }
        try { output.Stop(); } catch (Exception) { }
        try { output.Dispose(); } catch (Exception) { }
        provider.Dispose();
    }
}
