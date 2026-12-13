using PicklesPlayback.Audio;
using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Headphone mode's decoder and output, on a real Ogg Vorbis tone (see <see cref="VorbisFixture"/>).</summary>
public class VorbisPreviewTests
{
    private static ReadOnlyMemory<byte> OggOf(ScdLayout layout)
    {
        var (data, _, _) = ScdFixtures.Wrap(VorbisFixture.Ogg(), layout);
        Assert.True(ScdEntry.TryFindOgg(data, out int start, out int length, out _));
        return new ReadOnlyMemory<byte>(data, start, length);
    }

    [Theory] // [AC-headphone-mode-1][EDGE-headphone-mode-23]
    [InlineData("A")]
    [InlineData("B")]
    public void Provider_DecodesFixtureOggFromBothLayouts_ToEnd(string layoutName)
    {
        using var p = new VorbisSampleProvider(OggOf(Enum.Parse<ScdLayout>(layoutName)));
        Assert.Equal(2, p.Channels);
        Assert.Equal(44100, p.SampleRate);
        Assert.Equal(44100, p.WaveFormat.SampleRate);
        var buffer = new float[4096];
        long samples = 0;
        float peak = 0;
        int n;
        while ((n = p.Read(buffer, 0, buffer.Length)) > 0)
        {
            samples += n;
            for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(buffer[i]));
        }
        long frames = samples / 2;
        Assert.InRange(frames, 44100 * 99 / 100, 44100 * 101 / 100);
        Assert.InRange(peak, 0.4f, 0.6f);
        Assert.Equal(0, p.Read(buffer, 0, buffer.Length));   // plays once: the end stays the end
        Assert.Equal(0, p.Read(buffer, 0, buffer.Length));
    }

    [Fact] // [AC-headphone-mode-1]
    public void Provider_ReadsLazily_NoCopy()
    {
        var ogg = VorbisFixture.Ogg();
        using var p = new VorbisSampleProvider(ogg);
        var buffer = new float[512];
        Assert.Equal(512, p.Read(buffer, 0, 512));
        Assert.True(p.SamplePosition < 44100 / 4, "decoded far past the request");

        // the same stream at an offset inside a bigger array decodes the same
        var padded = new byte[ogg.Length + 100];
        ogg.CopyTo(padded, 37);
        using var q = new VorbisSampleProvider(new ReadOnlyMemory<byte>(padded, 37, ogg.Length));
        var other = new float[512];
        Assert.Equal(512, q.Read(other, 0, 512));
        Assert.Equal(buffer, other);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-13]
    public void NAudioOpen_GarbageOgg_Unsupported_OutputFactoryNeverCalled()
    {
        int made = 0;
        var audio = new NAudioPreviewAudio(() => { made++; return new FakeWavePlayer(new List<string>()); });
        var garbage = new byte[2000];
        new Random(5).NextBytes(garbage);
        var e = Assert.Throws<PreviewOpenException>(() => audio.Open(garbage));
        Assert.Equal(PreviewFailure.Unsupported, e.Failure);
        var empty = Assert.Throws<PreviewOpenException>(() => audio.Open(ReadOnlyMemory<byte>.Empty));
        Assert.Equal(PreviewFailure.Unsupported, empty.Failure);
        Assert.Equal(0, made);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-13]
    public void NAudioOpen_ThreeChannelHeader_Unsupported_OutputFactoryNeverCalled()
    {
        // the identification header's channel count is byte 11 of its packet; the first page holds only that packet
        var ogg = VorbisFixture.Ogg();
        var pages = ScdFixtures.ReadPages(ogg);
        int at = pages[0].Offset + 27 + pages[0].Lacing.Length + 11;
        ogg[at] = 3;
        // fix the page's CRC so only the channel count is wrong
        var raw = ogg.AsSpan(pages[0].Offset, pages[0].Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw[22..], ScdFixtures.BitwiseCrc(raw));
        int made = 0;
        var audio = new NAudioPreviewAudio(() => { made++; return new FakeWavePlayer(new List<string>()); });
        var e = Assert.Throws<PreviewOpenException>(() => audio.Open(ogg));
        Assert.Equal(PreviewFailure.Unsupported, e.Failure);
        Assert.Equal(0, made);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-14]
    public void NAudioOpen_InitThrows_DisposesOutputThenDecoder_ThrowsNoDevice()
    {
        var log = new List<string>();
        var audio = new NAudioPreviewAudio(() => new FakeWavePlayer(log) { ThrowOnInit = true }, () => log.Add("decoder dispose"));
        var e = Assert.Throws<PreviewOpenException>(() => audio.Open(VorbisFixture.Ogg()));
        Assert.Equal(PreviewFailure.NoDevice, e.Failure);
        Assert.Equal(["init", "output dispose", "decoder dispose"], log);
    }

    [Fact] // [AC-headphone-mode-1]
    public void NAudioOpen_InitsWith16BitPcmAtTheSongRate_PlaysOnlyOnPlay()
    {
        var log = new List<string>();
        FakeWavePlayer? player = null;
        var audio = new NAudioPreviewAudio(() => player = new FakeWavePlayer(log));
        using var sound = audio.Open(VorbisFixture.Ogg());
        Assert.Equal(["init"], log);
        Assert.Equal(16, player!.Source!.WaveFormat.BitsPerSample);
        Assert.Equal(44100, player.Source.WaveFormat.SampleRate);
        Assert.Equal(2, player.Source.WaveFormat.Channels);
        sound.Volume = 0.5f;
        var bytes = new byte[4000];
        Assert.Equal(4000, player.Source.Read(bytes, 0, bytes.Length));   // the chain decodes through the volume
        sound.Play();
        Assert.Equal(["init", "play"], log);
    }

    [Fact] // [EDGE-headphone-mode-29][EDGE-headphone-mode-15]
    public void PlaybackStoppedAfterDispose_NoOp_NoThrow_ReadReturnsZero()
    {
        var log = new List<string>();
        FakeWavePlayer? player = null;
        var audio = new NAudioPreviewAudio(() => player = new FakeWavePlayer(log), () => log.Add("decoder dispose"));
        var sound = (NAudioPreviewSound)audio.Open(VorbisFixture.Ogg());
        var source = player!.Source!;
        sound.Dispose();
        sound.Dispose();   // idempotent
        Assert.Equal(["init", "stop", "output dispose", "decoder dispose"], log);   // output first; the decoder after it
        Assert.Equal(0, player.Subscribers);
        sound.OnPlaybackStopped(player, new NAudio.Wave.StoppedEventArgs(new IOException("late")));
        sound.OnPlaybackStopped(player, new NAudio.Wave.StoppedEventArgs());
        Assert.False(sound.Finished);
        Assert.False(sound.Failed);
        Assert.Equal(0, source.Read(new byte[100], 0, 100));   // the decoder is gone: no data, no exception
        sound.Volume = 1f;   // no throw after dispose
        sound.Play();
        Assert.DoesNotContain("play", log);
    }

    [Fact] // [EDGE-headphone-mode-15]
    public void PlaybackStopped_WithError_FinishedAndFailed_WithoutError_FinishedOnly()
    {
        var log = new List<string>();
        FakeWavePlayer? player = null;
        var audio = new NAudioPreviewAudio(() => player = new FakeWavePlayer(log));
        using var ended = audio.Open(VorbisFixture.Ogg());
        player!.RaiseStopped();
        Assert.True(ended.Finished);
        Assert.False(ended.Failed);
        using var broken = audio.Open(VorbisFixture.Ogg());
        player.RaiseStopped(new InvalidDataException("bad packet"));
        Assert.True(broken.Finished);
        Assert.True(broken.Failed);
    }

    [Fact] // [EDGE-headphone-mode-29]
    public void Provider_ReadRacingDispose_NeverThrows()
    {
        var ogg = VorbisFixture.Ogg();
        for (int round = 0; round < 200; round++)
        {
            var p = new VorbisSampleProvider(ogg);
            using var firstRead = new ManualResetEventSlim();
            var reader = Task.Run(() =>
            {
                var b = new float[256];
                while (true)
                {
                    int n = p.Read(b, 0, b.Length);
                    firstRead.Set();
                    if (n <= 0) break;
                }
            });
            Assert.True(firstRead.Wait(TimeSpan.FromSeconds(10)));   // the reader is really reading when the dispose lands
            p.Dispose();
            Assert.True(reader.Wait(TimeSpan.FromSeconds(10)));
            Assert.True(reader.IsCompletedSuccessfully);
            Assert.Equal(0, p.Read(new float[256], 0, 256));   // every read after the dispose: nothing
        }
    }
}
