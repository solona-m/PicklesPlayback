using System;
using System.Collections.Generic;
using System.Text.Json;

namespace PicklesPlayback.Audio;

/// <summary>Why an envelope file was refused. Logged by name: never the file's own text.</summary>
public enum WaveformProblem
{
    None, TooBig, NotJson, NotObject, Format, Version, SampleRate, Frames, Peak, Rms, PeakLength, RmsLength, LengthMismatch,
    ItemRange,
}

/// <summary>
/// A song's loudness envelope as the Pickles Playlist Editor writes it (docs/design/waveform.md, version 1): per bucket,
/// the peak and RMS amplitude as 0–255. The file is untrusted, so <see cref="Parse"/> checks every rule and refuses the
/// whole file on the first one broken.
/// </summary>
internal sealed class WaveformEnvelope
{
    public const string FormatName = "pickles-waveform";
    public const int Version = 1;
    /// <summary>The raw file's size cap, a leading BOM included.</summary>
    public const int MaxFileBytes = 64 * 1024;
    public const int MinBuckets = 16;
    public const int MaxBuckets = 8192;

    public int SampleRate { get; }
    public long Frames { get; }
    public IReadOnlyList<byte> Peak { get; }
    public IReadOnlyList<byte> Rms { get; }
    public int Buckets => Peak.Count;
    /// <summary>The audio's length in seconds: frames / sample rate, in double (no TimeSpan overflow).</summary>
    public double LengthSeconds => (double)Frames / SampleRate;
    public byte MaxPeak { get; }

    private WaveformEnvelope(int sampleRate, long frames, byte[] peak, byte[] rms)
    {
        SampleRate = sampleRate;
        Frames = frames;
        Peak = peak;
        Rms = rms;
        byte max = 0;
        foreach (byte b in peak) if (b > max) max = b;
        MaxPeak = max;
    }

    /// <summary>The envelope, or null and the first rule the file breaks. Never throws, does no IO.</summary>
    public static WaveformEnvelope? Parse(ReadOnlyMemory<byte> raw, out WaveformProblem problem)
    {
        problem = WaveformProblem.None;
        if (raw.Length > MaxFileBytes) return Fail(WaveformProblem.TooBig, out problem);
        var data = raw;
        if (data.Length >= 3 && data.Span[0] == 0xEF && data.Span[1] == 0xBB && data.Span[2] == 0xBF) data = data[3..];

        JsonDocument doc;
        try { doc = JsonDocument.Parse(data); }
        catch (JsonException) { return Fail(WaveformProblem.NotJson, out problem); }   // the message quotes the file: never kept
        catch (ArgumentException) { return Fail(WaveformProblem.NotJson, out problem); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Fail(WaveformProblem.NotObject, out problem);
            if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String
                || !string.Equals(format.GetString(), FormatName, StringComparison.Ordinal))
                return Fail(WaveformProblem.Format, out problem);
            if (!TryInt(root, "version", out int version) || version != Version) return Fail(WaveformProblem.Version, out problem);
            if (!TryInt(root, "sampleRate", out int sampleRate) || sampleRate <= 0) return Fail(WaveformProblem.SampleRate, out problem);
            if (!root.TryGetProperty("frames", out var framesEl) || framesEl.ValueKind != JsonValueKind.Number
                || !framesEl.TryGetInt64(out long frames) || frames <= 0)
                return Fail(WaveformProblem.Frames, out problem);
            if (!root.TryGetProperty("peak", out var peakEl) || peakEl.ValueKind != JsonValueKind.Array) return Fail(WaveformProblem.Peak, out problem);
            if (!root.TryGetProperty("rms", out var rmsEl) || rmsEl.ValueKind != JsonValueKind.Array) return Fail(WaveformProblem.Rms, out problem);
            int n = peakEl.GetArrayLength(), m = rmsEl.GetArrayLength();
            if (n < MinBuckets || n > MaxBuckets) return Fail(WaveformProblem.PeakLength, out problem);
            if (m < MinBuckets || m > MaxBuckets) return Fail(WaveformProblem.RmsLength, out problem);
            if (n != m) return Fail(WaveformProblem.LengthMismatch, out problem);
            if (!TryBytes(peakEl, n, out var peak) || !TryBytes(rmsEl, n, out var rms)) return Fail(WaveformProblem.ItemRange, out problem);
            return new WaveformEnvelope(sampleRate, frames, peak, rms);
        }
    }

    private static WaveformEnvelope? Fail(WaveformProblem p, out WaveformProblem problem)
    {
        problem = p;
        return null;
    }

    private static bool TryInt(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value);
    }

    private static bool TryBytes(JsonElement array, int count, out byte[] values)
    {
        values = new byte[count];
        int i = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int v) || v < 0 || v > 255) return false;
            values[i++] = (byte)v;
        }
        return true;
    }
}
