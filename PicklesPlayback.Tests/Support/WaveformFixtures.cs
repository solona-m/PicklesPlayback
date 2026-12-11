using System.Security.Cryptography;
using System.Text;
using PicklesPlayback.Audio;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Tests.Support;

/// <summary>Envelope files as the editor writes them (docs/design/waveform.md), and the helpers the waveform tests share.</summary>
internal static class WaveformFixtures
{
    /// <summary>A v1 envelope's JSON. Peak/RMS default to a ramp.</summary>
    public static string Json(int buckets = 1024, int sampleRate = 44100, long frames = 44100L * 120,
                              Func<int, int>? peak = null, Func<int, int>? rms = null, string extra = "")
    {
        peak ??= i => i % 256;
        rms ??= i => (i % 256) / 2;
        var sb = new StringBuilder();
        sb.Append("{\"format\":\"pickles-waveform\",\"version\":1,");
        sb.Append("\"sampleRate\":").Append(sampleRate).Append(",\"frames\":").Append(frames).Append(',');
        sb.Append("\"peak\":[").Append(string.Join(",", Enumerable.Range(0, buckets).Select(peak))).Append("],");
        sb.Append("\"rms\":[").Append(string.Join(",", Enumerable.Range(0, buckets).Select(rms))).Append(']');
        sb.Append(extra).Append('}');
        return sb.ToString();
    }

    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    public static WaveformEnvelope Envelope(string json) =>
        WaveformEnvelope.Parse(Utf8(json), out var problem) ?? throw new InvalidOperationException(problem.ToString());

    /// <summary>An envelope of <paramref name="buckets"/> buckets lasting <paramref name="seconds"/> (sample rate 1000).</summary>
    public static WaveformEnvelope Of(double seconds, int buckets, Func<int, int> peak, Func<int, int>? rms = null) =>
        Envelope(Json(buckets, 1000, (long)Math.Round(seconds * 1000), peak, rms ?? peak));

    public static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Writes <c>&lt;sha256 of scd&gt;.json</c> into the waveform folder.</summary>
    public static string WriteFor(string waveDir, byte[] scd, string? json = null)
    {
        Directory.CreateDirectory(waveDir);
        string path = Path.Combine(waveDir, Sha256Hex(scd) + ".json");
        File.WriteAllText(path, json ?? Json(), new UTF8Encoding(false));
        return path;
    }

    public static Song SongOf(string modDir, params (string GamePath, string Source)[] files) =>
        new(new SongKey(modDir, "G", "S (00:02:00)"), modDir, SongNameParser.Parse("S (00:02:00)"),
            files.Select(f => f.GamePath).ToArray(), SongFlag.None, files.Length == 0 ? null : files.ToDictionary(f => f.GamePath, f => f.Source));
}

/// <summary>A runner that holds each lookup until the test runs it.</summary>
internal sealed class ManualRunner
{
    private readonly List<(Func<WaveformLookupResult> Work, TaskCompletionSource<WaveformLookupResult> Done)> pending = new();
    public int Invoked { get; private set; }
    public int Pending => pending.Count;

    public Task<WaveformLookupResult> Run(Func<WaveformLookupResult> work)
    {
        Invoked++;
        var tcs = new TaskCompletionSource<WaveformLookupResult>();
        pending.Add((work, tcs));
        return tcs.Task;
    }

    public void RunAll()
    {
        var now = pending.ToList();
        pending.Clear();
        foreach (var (work, done) in now)
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        }
    }

    /// <summary>Completes every held lookup with an exception instead of running it.</summary>
    public void FaultAll(Exception e)
    {
        var now = pending.ToList();
        pending.Clear();
        foreach (var (_, done) in now) done.SetException(e);
    }
}
