using System.Text;
using System.Text.RegularExpressions;
using PicklesPlayback.Logging;
using Xunit;
using static PicklesPlayback.Tests.LogCaptureTests;

namespace PicklesPlayback.Tests;

/// <summary>Save logs' file IO, in a temp folder. Synthetic logs only.</summary>
public sealed class LogSaverTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "PicklesLogSaverTests", Guid.NewGuid().ToString("N"));
    private readonly string launcher, output;
    private static readonly DateTimeOffset Clicked = Since + LogCapture.Window;
    private static readonly DateTimeOffset SavedAt = Clicked.AddSeconds(30);

    public LogSaverTests()
    {
        launcher = Path.Combine(root, "XIVLauncher");
        output = Path.Combine(root, "out");
        Directory.CreateDirectory(Path.Combine(launcher, "pluginConfigs"));
        Directory.CreateDirectory(output);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    private LogSaver Saver(Func<string, Stream>? createNew = null) =>
        new(LogSaver.CandidateDirectories(Path.Combine(launcher, "pluginConfigs", "PicklesPlayback.json")), 7, "1.2.3", () => SavedAt, createNew);

    private void Log(string name, params string[] lines) => File.WriteAllText(Path.Combine(launcher, name), string.Join("\r\n", lines) + "\r\n");

    private string[] Saved(LogSaveResult r) => File.ReadAllLines(Path.Combine(output, r.FileName!));

    private static readonly string[] Typical =
    [
        H(Since.AddMinutes(-30), "Dalamud", "Session start"),
        Mine(Since.AddMinutes(-5), "old plugin line"),
        H(Since.AddMinutes(1), "OtherPlugin", "not ours"),
        Mine(Since.AddMinutes(2), "Playing song"),
        H(Since.AddMinutes(3), "ERR", "Exception in window draw", "ERR"),
        "   at PicklesPlayback.Gui.SettingsWindow.Draw()",
        Mine(Since.AddMinutes(9), "Stopped"),
    ];

    [Fact] // [AC-log-capture-2]
    public void Save_WritesNamedFile_WithHeaderAndEntries()
    {
        Log("dalamud.log", Typical);
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Saved, r.Outcome);
        Assert.Equal(LogCapture.FileName(Clicked), r.FileName);
        var lines = Saved(r);
        Assert.StartsWith("Cue-cumber build 7 (1.2.3): dalamud.log entries from ", lines[0]);
        Assert.Contains(Since.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), lines[0]);
        Assert.Contains("Debug or lower", lines[1]);
        Assert.Contains("/xldev", lines[1]);
        Assert.Equal(4, r.Lines);
        Assert.Equal([Typical[3], Typical[4], Typical[5], Typical[6]], lines[^4..]);
    }

    [Fact] // [AC-log-capture-3]
    public void Save_FileHasNoForeignOrOldLines()
    {
        Log("dalamud.log", Typical);
        var text = string.Join("\n", Saved(Saver().Save(output, Clicked)));
        Assert.DoesNotContain("not ours", text);
        Assert.DoesNotContain("old plugin line", text);
        Assert.DoesNotContain("Session start", text);
    }

    [Fact] // [EDGE-log-capture-8]
    public void Save_YoungSession_ReadsOldLogFirst()
    {
        Log("dalamud.old.log", "rtial line cut by the rotation PicklesPlayback", Mine(Since.AddMinutes(-1), "too old"),
            Mine(Since.AddMinutes(1), "before the crash"), "   at PicklesPlayback.Crash()");
        Log("dalamud.log", H(Since.AddMinutes(4), "Dalamud", "Session start"), Mine(Since.AddMinutes(5), "after relaunch"));
        var r = Saver().Save(output, Clicked);
        var lines = Saved(r);
        Assert.Equal(3, r.Lines);
        Assert.Equal([Mine(Since.AddMinutes(1), "before the crash"), "   at PicklesPlayback.Crash()", Mine(Since.AddMinutes(5), "after relaunch")], lines[^3..]);
        Assert.DoesNotContain(lines, l => l.Contains("rtial line"));
    }

    [Fact] // [EDGE-log-capture-8]
    public void Save_NoOldLog_Fine()
    {
        Log("dalamud.log", H(Since.AddMinutes(4), "Dalamud", "Session start"), Mine(Since.AddMinutes(5), "after relaunch"));
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Saved, r.Outcome);
        Assert.Equal(1, r.Lines);
    }

    [Fact] // [EDGE-log-capture-9]
    public void Save_NoLog_LogNotFound_NoFile()
    {
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.LogNotFound, r.Outcome);
        Assert.Empty(Directory.GetFiles(output));
    }

    [Fact] // [EDGE-log-capture-9]
    public void CandidateDirectories_RootThenLogs()
    {
        var dirs = LogSaver.CandidateDirectories(Path.Combine(launcher, "pluginConfigs", "PicklesPlayback.json"));
        Assert.Equal([launcher, Path.Combine(launcher, "logs")], dirs);
        Directory.CreateDirectory(Path.Combine(launcher, "logs"));
        File.WriteAllText(Path.Combine(launcher, "logs", "dalamud.log"), Mine(Since.AddMinutes(1), "from logs folder") + "\n");
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Saved, r.Outcome);
        Assert.Equal(1, r.Lines);
    }

    [Fact] // [EDGE-log-capture-10]
    public void Save_WhileLogHeldOpenForWriting()
    {
        Log("dalamud.log", Typical);
        using var writer = new FileStream(Path.Combine(launcher, "dalamud.log"), FileMode.Open, FileAccess.Write, FileShare.Read);
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Saved, r.Outcome);
        Assert.Equal(4, r.Lines);
    }

    [Fact] // [EDGE-log-capture-11]
    public void Save_NoMatches_WritesHeaderAndNote_ZeroLines()
    {
        Log("dalamud.log", H(Since.AddMinutes(1), "OtherPlugin", "not ours"));
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Saved, r.Outcome);
        Assert.Equal(0, r.Lines);
        Assert.Contains("No Cue-cumber entries in this window.", Saved(r));
    }

    [Fact] // [AC-log-capture-5][EDGE-log-capture-13]
    public void Save_Collision_AppendsNumber_NeverOverwrites()
    {
        Log("dalamud.log", Typical);
        string first = Path.Combine(output, LogCapture.FileName(Clicked));
        File.WriteAllText(first, "keep me");
        var a = Saver().Save(output, Clicked);
        var b = Saver().Save(output, Clicked);
        Assert.Equal(LogCapture.FileName(Clicked).Replace(".log", " (2).log"), a.FileName);
        Assert.Equal(LogCapture.FileName(Clicked).Replace(".log", " (3).log"), b.FileName);
        Assert.Equal("keep me", File.ReadAllText(first));
    }

    [Fact] // [AC-log-capture-5][EDGE-log-capture-13]
    public void Save_AllNamesTaken_Fails()
    {
        Log("dalamud.log", Typical);
        string name = LogCapture.FileName(Clicked);
        File.WriteAllText(Path.Combine(output, name), "x");
        for (int n = 2; n <= 99; n++) File.WriteAllText(Path.Combine(output, name.Replace(".log", $" ({n}).log")), "x");
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Failed, r.Outcome);
        Assert.False(string.IsNullOrEmpty(r.Detail));
        Assert.Equal(99, Directory.GetFiles(output).Length);
        Assert.All(Directory.GetFiles(output), f => Assert.Equal("x", File.ReadAllText(f)));
    }

    [Fact] // [AC-log-capture-4][EDGE-log-capture-14]
    public void Save_MissingFolder_Failed_NoThrow()
    {
        Log("dalamud.log", Typical);
        string gone = Path.Combine(root, "gone");
        var r = Saver().Save(gone, Clicked);
        Assert.Equal(LogSaveOutcome.Failed, r.Outcome);
        Assert.StartsWith("DirectoryNotFoundException", r.Detail);
        Assert.DoesNotContain("already exist", r.Detail);
        Assert.False(Directory.Exists(gone));
    }

    [Fact] // [AC-log-capture-4][EDGE-log-capture-14]
    public void Save_FolderNotWritable_Failed_WithCause()
    {
        Log("dalamud.log", Typical);
        var r = Saver(_ => throw new UnauthorizedAccessException("Access denied")).Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Failed, r.Outcome);
        Assert.StartsWith("UnauthorizedAccessException", r.Detail);
        Assert.Empty(Directory.GetFiles(output));
    }

    [Theory] // [AC-log-capture-4][EDGE-log-capture-14] QA: an empty folder saved into the game's working folder
    [InlineData("")]
    [InlineData("C:")]
    [InlineData("out")]
    [InlineData(@"\out")]
    public void Save_NotAFullPath_Failed_NoFile(string folder)
    {
        Log("dalamud.log", Typical);
        string cwd = Directory.GetCurrentDirectory();
        var before = Directory.GetFiles(cwd, "Cue-cumber *.log").Length;
        var r = Saver().Save(folder, Clicked);
        Assert.Equal(LogSaveOutcome.Failed, r.Outcome);
        Assert.Equal("the folder isn't a full path", r.Detail);
        Assert.Equal(before, Directory.GetFiles(cwd, "Cue-cumber *.log").Length);
    }

    [Fact] // [AC-log-capture-5][EDGE-log-capture-13] QA: a folder with the file's name failed the save
    public void Save_DirectoryNamedLikeTarget_SkipsToNumbered()
    {
        Log("dalamud.log", Typical);
        Directory.CreateDirectory(Path.Combine(output, LogCapture.FileName(Clicked)));
        var r = Saver().Save(output, Clicked);
        Assert.Equal(LogSaveOutcome.Saved, r.Outcome);
        Assert.Equal(LogCapture.FileName(Clicked).Replace(".log", " (2).log"), r.FileName);
    }

    [Fact] // [AC-log-capture-6] QA: user names survived path stripping
    public void Save_RedactsUserNames()
    {
        Log("dalamud.log", Mine(Since.AddMinutes(1), @"Root is C:\Users\someone"), Mine(Since.AddMinutes(2), "Home /home/someone/.xlcore"));
        var saver = new LogSaver(LogSaver.CandidateDirectories(Path.Combine(launcher, "pluginConfigs", "PicklesPlayback.json")), 7, "1.2.3",
                                 () => SavedAt, redact: ["someone"]);
        var text = File.ReadAllText(Path.Combine(output, saver.Save(output, Clicked).FileName!));
        Assert.DoesNotContain("someone", text);
        Assert.Contains("/home/<user>/.xlcore", text);
        Assert.Contains(Environment.UserName, LogSaver.UserNames());
    }

    [Fact] // [EDGE-log-capture-21]
    public void Save_IncludesEntriesAfterTheClick()
    {
        Log("dalamud.log", Mine(Since.AddMinutes(1), "before click"), Mine(Clicked.AddSeconds(20), "after click"));
        var r = Saver().Save(output, Clicked);
        Assert.Equal(2, r.Lines);
        Assert.Equal(Mine(Clicked.AddSeconds(20), "after click"), Saved(r)[^1]);
    }

    private sealed class FailingStream(Stream inner) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); inner.Flush(); throw new IOException("disk full"); }
        public override void Write(ReadOnlySpan<byte> buffer) { inner.Write(buffer); inner.Flush(); throw new IOException("disk full"); }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Fact] // [AC-log-capture-4][EDGE-log-capture-15]
    public void Save_WriteFails_PartialFileDeleted()
    {
        Log("dalamud.log", Typical);
        bool created = false;
        var r = Saver(path => { created = true; return new FailingStream(new FileStream(path, FileMode.CreateNew, FileAccess.Write)); }).Save(output, Clicked);
        Assert.True(created);
        Assert.Equal(LogSaveOutcome.Failed, r.Outcome);
        Assert.Contains("disk full", r.Detail);
        Assert.Empty(Directory.GetFiles(output));
    }

    [Fact] // [EDGE-log-capture-12]
    public void Save_OverCap_HeaderSaysSizeLimit()
    {
        // Just over the cap: two entries of 9 Mi characters each, so the older is dropped.
        string big = new('x', 9 * 1024 * 1024);
        Log("dalamud.log", Mine(Since.AddMinutes(1), "first " + big), Mine(Since.AddMinutes(2), "second " + big));
        var r = Saver().Save(output, Clicked);
        Assert.Equal(1, r.Lines);
        var head = File.ReadLines(Path.Combine(output, r.FileName!)).Take(4).ToList();
        Assert.Contains("1 earlier entries left out (over the size limit).", head);
    }

    [Fact] // [AC-log-capture-6]
    public void Save_FileContainsNoAbsolutePaths()
    {
        Log("dalamud.log", Mine(Since.AddMinutes(1), @"Mod root C:\Users\someone\Mods\Song DJ"), @"   at PicklesPlayback.X() in D:\work\someone\X.cs:line 3",
            Mine(Since.AddMinutes(2), @"UNC \\server\share\someone\file.txt"));
        var text = File.ReadAllText(Path.Combine(output, Saver().Save(output, Clicked).FileName!), Encoding.UTF8);
        Assert.DoesNotMatch(new Regex(@"[A-Za-z]:\\|\\\\"), text);
        Assert.DoesNotContain("someone", text);
    }
}
