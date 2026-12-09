using System.Globalization;
using System.Text;
using PicklesPlayback.Logging;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The pure core of Save logs. Every log here is synthetic, built in code; paths use placeholder user names.</summary>
public class LogCaptureTests
{
    internal static readonly DateTimeOffset Since = new(2026, 12, 9, 13, 0, 0, TimeSpan.FromHours(-5));

    internal static string H(DateTimeOffset at, string tag, string msg, string level = "INF") =>
        $"{at.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)} [{level}] [{tag}] {msg}";

    internal static string Mine(DateTimeOffset at, string msg, string level = "INF") => H(at, "PicklesPlayback", "[Pickles] " + msg, level);

    [Fact] // [AC-log-capture-2][EDGE-log-capture-1][EDGE-log-capture-2]
    public void Select_KeepsPluginEntries_WithContinuations()
    {
        var t = Since.AddMinutes(1);
        string[] log =
        [
            Mine(t, "Scanned 12 songs"),
            H(t.AddSeconds(1), "PluginManager", "Loading plugin PicklesPlayback"),
            H(t.AddSeconds(2), "ERR", "Exception in framework update", "ERR"),
            "System.NullReferenceException: Object reference not set",
            "   at PicklesPlayback.Playback.PlaybackController.Update()",
            "   at Dalamud.Game.Framework.Tick()",
            Mine(t.AddSeconds(3), "Next"),
        ];
        var got = LogCapture.Select(log, Since);
        Assert.Equal(log, got.Lines);
        Assert.Equal(0, got.DroppedEntries);
    }

    [Fact] // [AC-log-capture-3]
    public void Select_DropsOtherPluginsAndOldEntries()
    {
        var t = Since.AddMinutes(2);
        string[] log =
        [
            Mine(Since.AddMinutes(-3), "old line"),
            "   at PicklesPlayback.Old()",
            H(t, "OtherPlugin", "hello"),
            "   at OtherPlugin.Thing()",
            H(t, "Dalamud", "Something unrelated"),
            Mine(t.AddSeconds(1), "kept"),
        ];
        Assert.Equal([log[5]], LogCapture.Select(log, Since).Lines);
    }

    [Fact] // [EDGE-log-capture-3]
    public void Select_WindowBoundary_AndOffsets()
    {
        string[] log =
        [
            Mine(Since.AddMilliseconds(-1), "just before"),
            Mine(Since, "exactly at"),
            Mine(Since.ToOffset(TimeSpan.FromHours(2)).AddMilliseconds(-1), "before, other offset"),
            Mine(Since.ToOffset(TimeSpan.FromHours(2)).AddSeconds(5), "after, other offset"),
        ];
        Assert.Equal([log[1], log[3]], LogCapture.Select(log, Since).Lines);
    }

    [Fact] // [EDGE-log-capture-4]
    public void TryParseTimestamp_RejectsNearMisses()
    {
        string good = Mine(Since, "x");
        Assert.True(LogCapture.TryParseTimestamp(good, out var at));
        Assert.Equal(Since, at);
        foreach (var bad in new[]
                 {
                     good[..29], "2026-12-09 13:00:00.000 -05:00", "2026-12-09 13:00:00.000 -05:00 INF] x",
                     "\uFEFF" + good, "garbage line that is long enough to be checked at all", "2026-13-45 99:00:00.000 -05:00 [INF] x", "",
                 })
            Assert.False(LogCapture.TryParseTimestamp(bad, out _), bad);
    }

    [Fact] // [EDGE-log-capture-2]
    public void Select_LeadingContinuationsDropped()
    {
        string[] log = ["   at PicklesPlayback.Cut()", "PicklesPlayback partial", Mine(Since.AddSeconds(1), "kept")];
        Assert.Equal([log[2]], LogCapture.Select(log, Since).Lines);
    }

    [Fact] // [AC-log-capture-6][EDGE-log-capture-22]
    public void Select_StripsPaths()
    {
        string[] log =
        [
            Mine(Since.AddSeconds(1), @"Loaded C:\Users\someone\AppData\Roaming\XIVLauncher\installedPlugins\x.dll"),
            @"   at PicklesPlayback.Foo() in E:\repos\someone\PicklesPlayback\Foo.cs:line 12",
        ];
        var got = LogCapture.Select(log, Since).Lines;
        Assert.EndsWith(@"Loaded …\x.dll", got[0]);
        Assert.Equal(@"   at PicklesPlayback.Foo() in …\Foo.cs:line 12", got[1]);
        Assert.DoesNotContain(got, l => l.Contains("someone"));
    }

    [Fact] // [AC-log-capture-6][EDGE-log-capture-22] QA: path stripping alone left user names behind
    public void Select_RedactsUserNames()
    {
        string[] log =
        [
            Mine(Since.AddSeconds(1), @"Loaded C:\Users\O'Brien\AppData\Roaming\XIVLauncher\x.dll"),
            Mine(Since.AddSeconds(2), @"Root is C:\Users\Jane Doe"),
            Mine(Since.AddSeconds(3), "Home /home/janedoe/.xlcore/dalamud.log, msys /c/Users/JaneDoe/x"),
            Mine(Since.AddSeconds(4), "Brienne and Janedoes stay, as does jo"),
        ];
        var got = LogCapture.Select(log, Since, redact: ["O'Brien", "Jane Doe", "janedoe", "jo", " "]).Lines;
        Assert.EndsWith(@"Loaded …\<user>\AppData\Roaming\XIVLauncher\x.dll", got[0]);   // the apostrophe stops path stripping; the name still goes
        Assert.EndsWith(@"Root is …\<user>", got[1]);
        Assert.EndsWith("Home /home/<user>/.xlcore/dalamud.log, msys /c/Users/<user>/x", got[2]);
        Assert.EndsWith("Brienne and Janedoes stay, as does jo", got[3]);
        Assert.Equal(log[0][..30], got[0][..30]);
    }

    [Fact] // [AC-log-capture-6] QA: "s:/" in https:// was taken for a drive
    public void Select_KeepsUrls()
    {
        string[] log = [Mine(Since.AddSeconds(1), "See https://github.com/owner/repo/issues/3 for details, redraw at http://localhost:42/api/redraw failed")];
        Assert.Equal(log, LogCapture.Select(log, Since).Lines);
    }

    [Fact] // [EDGE-log-capture-12]
    public void Select_OverCap_DropsOldest_CountsDropped()
    {
        var log = Enumerable.Range(0, 10).Select(i => Mine(Since.AddSeconds(i), $"entry {i}")).ToArray();
        int each = log[0].Length + 1;
        var got = LogCapture.Select(log, Since, maxChars: each * 3);
        Assert.Equal(log[7..], got.Lines);
        Assert.Equal(7, got.DroppedEntries);
    }

    /// <summary>Counts every byte read, whichever Read overload the reader uses.</summary>
    internal sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { int n = inner.Read(buffer, offset, count); BytesRead += n; return n; }
        public override int Read(Span<byte> buffer) { int n = inner.Read(buffer); BytesRead += n; return n; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static MemoryStream Bytes(IEnumerable<string> lines)
    {
        var sb = new StringBuilder();
        foreach (var l in lines) sb.Append(l).Append("\r\n");
        return new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static List<string> FromOffset(Stream s, long offset) => LogCapture.Select(LogCapture.ReadLines(s, offset), Since).Lines.ToList();

    // Lines every 50 ms, ending a little after the window opens, the plugin's every fifth.
    private static IEnumerable<string> Steady(DateTimeOffset end, int count)
    {
        for (int i = count; i > 0; i--)
        {
            var at = end.AddMilliseconds(-50.0 * i);
            yield return i % 5 == 0 ? Mine(at, $"tick {i}") : H(at, "Dalamud", $"Some other line {i} with padding to make it longer");
        }
    }

    [Fact] // [AC-log-capture-10][EDGE-log-capture-5]
    public void StartOffset_ReadsOnlyTail_SameResultAsFullScan()
    {
        using var counting = new CountingStream(Bytes(Steady(Since.AddMinutes(10), 320_000)));
        Assert.True(counting.Length > 25_000_000, counting.Length.ToString());
        long offset = LogCapture.StartOffset(counting, Since);
        Assert.True(offset > 0);
        var tail = FromOffset(counting, offset);
        Assert.True(counting.BytesRead < counting.Length / 10, $"{counting.BytesRead} of {counting.Length}");
        Assert.NotEmpty(tail);
        Assert.Equal(FromOffset(counting, 0), tail);
    }

    [Fact] // [EDGE-log-capture-6]
    public void StartOffset_WholeFileInWindow_ReturnsZero()
    {
        string[] log = [Mine(Since.AddSeconds(1), "first"), Mine(Since.AddSeconds(2), "second")];
        using var s = Bytes(log);
        Assert.Equal(0, LogCapture.StartOffset(s, Since));
        Assert.Equal(log, FromOffset(s, 0));
    }

    [Fact] // [EDGE-log-capture-7]
    public void StartOffset_OutOfOrderNearBoundary_StillCaptured()
    {
        string early = Mine(Since.AddSeconds(5), "written before slightly older lines");
        var lines = new List<string>();
        lines.AddRange(Enumerable.Range(0, 30_000).Select(i => H(Since.AddHours(-2), "Dalamud", $"old line {i} padded out to some length")));
        lines.Add(early);
        lines.AddRange(Enumerable.Range(0, 22_000).Select(i => H(Since.AddSeconds(-20), "Dalamud", $"late line {i} padded out to some length")));
        lines.Add(Mine(Since.AddMinutes(1), "recent"));
        using var s = Bytes(lines);
        long offset = LogCapture.StartOffset(s, Since);
        var got = FromOffset(s, offset);
        Assert.Contains(early, got);
        Assert.Equal(FromOffset(s, 0), got);
    }

    [Fact] // [EDGE-log-capture-23]
    public void StartOffset_HeaderlessStretchOver64KiB_KeepsBackingOff()
    {
        string header = Mine(Since.AddMinutes(1), "Exception with a huge dump");
        var lines = new List<string>();
        lines.AddRange(Enumerable.Range(0, 30_000).Select(i => H(Since.AddHours(-2), "Dalamud", $"old line {i} padded out to some length")));
        lines.Add(header);
        lines.AddRange(Enumerable.Range(0, 40_000).Select(i => $"    dump {i:D8} 00 11 22 33 44 55 66 77 88 99 aa bb cc dd"));
        lines.Add(Mine(Since.AddMinutes(2), "after the dump"));
        using var s = Bytes(lines);
        Assert.True(s.Length - 2 * 1024 * 1024 > 0);
        long offset = LogCapture.StartOffset(s, Since);
        var got = FromOffset(s, offset);
        Assert.Equal(header, got[0]);
        Assert.Equal(40_002, got.Count);
        Assert.Equal(FromOffset(s, 0), got);
    }

    [Fact] // [AC-log-capture-2][EDGE-log-capture-16]
    public void FileName_FormatAndInvariant()
    {
        var at = new DateTimeOffset(new DateTime(2026, 12, 9, 13, 5, 42, DateTimeKind.Local));
        const string expected = "Cue-cumber 2026-12-09 13-05-42.log";
        Assert.Equal(expected, LogCapture.FileName(at));
        Assert.Equal(expected, LogCapture.FileName(at.ToUniversalTime()));
        var saved = CultureInfo.CurrentCulture;
        try
        {
            foreach (var c in new[] { "th-TH", "ar-SA", "fa-IR" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(c);
                Assert.Equal(expected, LogCapture.FileName(at));
            }
        }
        finally { CultureInfo.CurrentCulture = saved; }
        Assert.Equal(-1, expected.IndexOfAny(Path.GetInvalidFileNameChars()));
    }
}
