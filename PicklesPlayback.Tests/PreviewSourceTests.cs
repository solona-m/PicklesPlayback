using PicklesPlayback.Library;
using PicklesPlayback.Preview;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>How headphone mode reads a song's file: the seek/waveform rules (docs/design/headphone-mode.md).</summary>
public class PreviewSourceTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    private byte[] Write(string modDir, string relative, int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        string path = Path.Combine(mods.Root, modDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return data;
    }

    private static Song SongWith(string modDir, params (string GamePath, string Source)[] files) =>
        new(new SongKey(modDir, "G", "S"), modDir, SongNameParser.Parse("S"), files.Select(f => f.GamePath).ToArray(), SongFlag.None,
            files.Length == 0 ? null : files.ToDictionary(f => f.GamePath, f => f.Source));

    private static void Junction(string link, string target)
    {
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.GetFullPath(target)}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J failed");
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-11]
    public void Read_ExactBytes_PrefersBpmloop()
    {
        var song = Write("M", "a.scd", 5000);
        Write("M", "b.scd", 300);
        var r = PreviewSource.Read(SongWith("M", ("sound/aaa.scd", "b.scd"), ("sound/bpmloop.scd", "a.scd")), mods.Root, default);
        Assert.Equal(PreviewFailure.None, r.Failure);
        Assert.Equal(song, r.Data);

        // no bpmloop: the ordinally first game path
        var r2 = PreviewSource.Read(SongWith("M", ("sound/zzz.scd", "a.scd"), ("sound/aaa.scd", "b.scd")), mods.Root, default);
        Assert.Equal(300, r2.Data!.Length);
    }

    [Fact] // [EDGE-headphone-mode-7]
    public void Read_NoScd_NoSongFile()
    {
        Assert.Equal(PreviewFailure.NoSongFile, PreviewSource.Read(SongWith("M"), mods.Root, default).Failure);
    }

    [Theory] // [AC-headphone-mode-7][EDGE-headphone-mode-8]
    [InlineData("..\\Other\\x.scd")]
    [InlineData("../Other/x.scd")]
    [InlineData("\\x.scd")]
    [InlineData("C:\\x.scd")]
    [InlineData("C:x.scd")]
    public void Read_OutsideTheModFolder_UnsafeSource(string source)
    {
        Write("Other", "x.scd", 100);
        var r = PreviewSource.Read(SongWith("M", ("sound/bpmloop.scd", source)), mods.Root, default);
        Assert.Equal(PreviewFailure.UnsafeSource, r.Failure);
        Assert.Null(r.Data);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-8]
    public void Read_ThroughJunction_UnsafeSource()
    {
        Write("Other", "x.scd", 100);
        Directory.CreateDirectory(Path.Combine(mods.Root, "M"));
        Junction(Path.Combine(mods.Root, "M", "link"), Path.Combine(mods.Root, "Other"));
        var r = PreviewSource.Read(SongWith("M", ("sound/bpmloop.scd", "link\\x.scd")), mods.Root, default);
        Assert.Equal(PreviewFailure.UnsafeSource, r.Failure);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-9]
    public void Read_OverTheCap_TooBig()
    {
        Write("M", "a.scd", 2000);
        var song = SongWith("M", ("sound/bpmloop.scd", "a.scd"));
        Assert.Equal(PreviewFailure.TooBig, PreviewSource.Read(song, mods.Root, default, cap: 1999).Failure);
        Assert.Equal(PreviewFailure.None, PreviewSource.Read(song, mods.Root, default, cap: 2000).Failure);
    }

    [Fact] // [AC-headphone-mode-7][EDGE-headphone-mode-10]
    public void Read_Missing_ReadFailed()
    {
        Directory.CreateDirectory(Path.Combine(mods.Root, "M"));
        var r = PreviewSource.Read(SongWith("M", ("sound/bpmloop.scd", "gone.scd")), mods.Root, default);
        Assert.Equal(PreviewFailure.ReadFailed, r.Failure);
    }

    [Fact] // [EDGE-headphone-mode-10]
    public void Read_LeavesTheFileWritableAndDeletable()
    {
        Write("M", "a.scd", 3000);
        string path = Path.Combine(mods.Root, "M", "a.scd");
        // a writer holding the file open (the editor saving) doesn't stop the read
        using (var w = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            var r = PreviewSource.Read(SongWith("M", ("sound/bpmloop.scd", "a.scd")), mods.Root, default);
            Assert.Equal(3000, r.Data!.Length);
        }
        File.Delete(path);   // and nothing is left holding it
        Assert.False(File.Exists(path));
    }

    [Fact] // [EDGE-headphone-mode-10]
    public void Read_Cancelled_Throws()
    {
        Write("M", "a.scd", 3 * 1024 * 1024);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            PreviewSource.Read(SongWith("M", ("sound/bpmloop.scd", "a.scd")), mods.Root, cts.Token));
    }
}
