using System.Text;
using PicklesPlayback.Audio;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.WaveformFixtures;

namespace PicklesPlayback.Tests;

public class WaveformEnvelopeTests
{
    [Fact] // [AC-waveform-1]
    public void Parse_ValidV1_ReadsFieldsLengthMaxPeak()
    {
        var env = WaveformEnvelope.Parse(Utf8(Json(1024, 48000, 48000L * 200, i => i % 200, i => i % 100)), out var problem);
        Assert.NotNull(env);
        Assert.Equal(WaveformProblem.None, problem);
        Assert.Equal(48000, env!.SampleRate);
        Assert.Equal(48000L * 200, env.Frames);
        Assert.Equal(1024, env.Buckets);
        Assert.Equal(200.0, env.LengthSeconds, 9);
        Assert.Equal(199, env.MaxPeak);
        Assert.Equal(5, env.Peak[5]);
        Assert.Equal(99, env.Rms[99]);
    }

    public static TheoryData<string, string, WaveformProblem> Invalid()
    {
        string ok = Json(16);
        string peak16 = "\"peak\":[" + string.Join(",", Enumerable.Range(0, 16).Select(i => i % 256)) + "]";
        string rms16 = "\"rms\":[" + string.Join(",", Enumerable.Range(0, 16).Select(i => (i % 256) / 2)) + "]";
        string Arr(int n) => "[" + string.Join(",", Enumerable.Repeat("1", n)) + "]";
        return new TheoryData<string, string, WaveformProblem>
        {
            { "not json", "not json at all", WaveformProblem.NotJson },
            { "empty", "", WaveformProblem.NotJson },
            { "comment", ok.Replace("{\"format\"", "{/*c*/\"format\""), WaveformProblem.NotJson },
            { "trailing comma", ok[..^1] + ",}", WaveformProblem.NotJson },
            { "array root", "[1,2]", WaveformProblem.NotObject },
            { "format case", ok.Replace("pickles-waveform", "Pickles-Waveform"), WaveformProblem.Format },
            { "format value", ok.Replace("pickles-waveform", "other"), WaveformProblem.Format },
            { "format missing", ok.Replace("\"format\":\"pickles-waveform\",", ""), WaveformProblem.Format },
            { "version 2", ok.Replace("\"version\":1", "\"version\":2"), WaveformProblem.Version },
            { "version string", ok.Replace("\"version\":1", "\"version\":\"1\""), WaveformProblem.Version },
            { "version 1.0", ok.Replace("\"version\":1", "\"version\":1.0"), WaveformProblem.Version },
            { "version missing", ok.Replace("\"version\":1,", ""), WaveformProblem.Version },
            { "sampleRate 0", ok.Replace("\"sampleRate\":44100", "\"sampleRate\":0"), WaveformProblem.SampleRate },
            { "sampleRate negative", ok.Replace("\"sampleRate\":44100", "\"sampleRate\":-1"), WaveformProblem.SampleRate },
            { "sampleRate fraction", ok.Replace("\"sampleRate\":44100", "\"sampleRate\":44100.5"), WaveformProblem.SampleRate },
            { "frames 0", ok.Replace("\"frames\":5292000", "\"frames\":0"), WaveformProblem.Frames },
            { "frames fraction", ok.Replace("\"frames\":5292000", "\"frames\":1.5"), WaveformProblem.Frames },
            { "frames beyond int64", ok.Replace("\"frames\":5292000", "\"frames\":99999999999999999999"), WaveformProblem.Frames },
            { "frames string", ok.Replace("\"frames\":5292000", "\"frames\":\"5\""), WaveformProblem.Frames },
            { "peak missing", ok.Replace(peak16 + ",", ""), WaveformProblem.Peak },
            { "peak not array", ok.Replace(peak16, "\"peak\":5"), WaveformProblem.Peak },
            { "rms missing", ok.Replace("," + rms16, ""), WaveformProblem.Rms },
            { "peak 15", ok.Replace(peak16, "\"peak\":" + Arr(15)), WaveformProblem.PeakLength },
            { "rms 8193", ok.Replace(rms16, "\"rms\":" + Arr(8193)), WaveformProblem.RmsLength },
            { "unequal", ok.Replace(rms16, "\"rms\":" + Arr(17)), WaveformProblem.LengthMismatch },
            { "item -1", ok.Replace(peak16, "\"peak\":[-1" + Arr(15)[..^1].Replace("[", ",") + "]"), WaveformProblem.ItemRange },
            { "item 256", ok.Replace(peak16, "\"peak\":[256" + Arr(15)[..^1].Replace("[", ",") + "]"), WaveformProblem.ItemRange },
            { "item 12.5", ok.Replace(rms16, "\"rms\":[12.5" + Arr(15)[..^1].Replace("[", ",") + "]"), WaveformProblem.ItemRange },
            { "item string", ok.Replace(rms16, "\"rms\":[\"1\"" + Arr(15)[..^1].Replace("[", ",") + "]"), WaveformProblem.ItemRange },
            { "item null", ok.Replace(rms16, "\"rms\":[null" + Arr(15)[..^1].Replace("[", ",") + "]"), WaveformProblem.ItemRange },
        };
    }

    [Theory] // [AC-waveform-7][EDGE-waveform-11]
    [MemberData(nameof(Invalid))]
    public void Parse_Invalid_ReturnsNullWithExpectedProblem(string name, string json, WaveformProblem expected)
    {
        Assert.NotNull(name);
        var env = WaveformEnvelope.Parse(Utf8(json), out var problem);
        Assert.Null(env);
        Assert.Equal(expected, problem);
    }

    private static byte[] Padded(int total, bool bom)
    {
        byte[] body = Utf8(Json(16));
        int prefix = bom ? 3 : 0;
        var data = new byte[total];
        if (bom) { data[0] = 0xEF; data[1] = 0xBB; data[2] = 0xBF; }
        body.CopyTo(data, prefix);
        for (int i = prefix + body.Length; i < total; i++) data[i] = (byte)' ';
        return data;
    }

    [Fact] // [EDGE-waveform-10]
    public void Parse_Over64KiB_TooBig_Exactly64KiB_Ok()
    {
        Assert.NotNull(WaveformEnvelope.Parse(Padded(65536, bom: false), out _));
        Assert.Null(WaveformEnvelope.Parse(Padded(65537, bom: false), out var problem));
        Assert.Equal(WaveformProblem.TooBig, problem);
    }

    [Fact] // [EDGE-waveform-38]
    public void Parse_CapCountsRawBytesIncludingBom()
    {
        Assert.NotNull(WaveformEnvelope.Parse(Padded(65536, bom: true), out _));
        Assert.Null(WaveformEnvelope.Parse(Padded(65537, bom: true), out var problem));
        Assert.Equal(WaveformProblem.TooBig, problem);
    }

    [Fact] // [EDGE-waveform-12]
    public void Parse_UnknownPropertiesIgnored()
    {
        var env = WaveformEnvelope.Parse(Utf8(Json(16, extra: ",\"tool\":\"editor\",\"nested\":{\"a\":[1,{\"b\":null}]}")), out _);
        Assert.NotNull(env);
    }

    [Fact] // [EDGE-waveform-13]
    public void Parse_LeadingBom_Accepted()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Utf8(Json(16))).ToArray();
        Assert.NotNull(WaveformEnvelope.Parse(bytes, out _));
    }

    [Theory] // [EDGE-waveform-11]
    [InlineData(16, true)]
    [InlineData(8192, true)]
    [InlineData(15, false)]
    [InlineData(8193, false)]
    public void Parse_BucketBounds_16And8192Ok_15And8193Rejected(int buckets, bool ok)
    {
        // small values keep 8192 buckets under the 64 KiB cap
        var env = WaveformEnvelope.Parse(Utf8(Json(buckets, peak: _ => 1, rms: _ => 1)), out var problem);
        Assert.Equal(ok, env != null);
        if (!ok) Assert.Equal(WaveformProblem.PeakLength, problem);
    }

    [Fact] // [AC-waveform-7][EDGE-waveform-37]
    public void Parse_NeverThrows_OnGarbage()
    {
        var rnd = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            var data = new byte[rnd.Next(0, 300)];
            rnd.NextBytes(data);
            WaveformEnvelope.Parse(data, out _);
        }
        WaveformEnvelope.Parse(Encoding.UTF8.GetBytes(new string('[', 5000)), out var deep);
        Assert.Equal(WaveformProblem.NotJson, deep);
    }
}
