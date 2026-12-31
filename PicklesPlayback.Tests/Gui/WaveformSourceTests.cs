using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>ImGui can't run headless: the waveform strip's wiring is pinned in the source (the SeekBarSourceTests style).</summary>
public class WaveformSourceTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { PlayEmoteTests.SourceRoot() }.Concat(parts).ToArray())).Replace("\r\n", "\n");

    private static string Between(string src, string from, string to)
    {
        int a = src.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, from);
        int b = src.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b >= 0, to);
        return src[a..b];
    }

    private static string NowPlaying => Between(Src("Gui", "MainWindow.cs"), "private void DrawNowPlaying(", "// transport under the song info");
    private static string SeekBar => Between(Src("Gui", "Shiny.cs"), "public static (Guid EntryId, TimeSpan Position)? SeekBar(", "private static void DrawBar(");
    private static string Store => Src("Playback", "WaveformStore.cs");
    private static string GetBody => Between(Store, "public WaveformLookup Get(", "public void Dispose()");
    private static string LookupBody => Between(Store, "private WaveformLookupResult Lookup(", "private static byte[] Hash(");

    [Fact] // [AC-waveform-1][AC-waveform-4]
    public void DrawNowPlaying_PassesStripToSeekBar_DisplayPathDrawsWaveform()
    {
        var np = NowPlaying;
        Assert.Contains("float strip = wave.Begin(s, vm.ShowBar, vm.Indeterminate);", np);
        Assert.Contains("Shiny.SeekBar(p, vm.Progress, time, 10, playing, length, ref seekDrag, strip,\n                              strip > 0 ? wave.Columns(ImGui.GetContentRegionAvail().X) : null)", np);
        int strip = np.IndexOf("if (strip > 0) Shiny.Waveform(p, wave.Columns(ImGui.GetContentRegionAvail().X), vm.Progress, strip);", StringComparison.Ordinal);
        int bar = np.IndexOf("else Shiny.ProgressBar(p, vm.Progress, vm.Indeterminate, time, 10);", StringComparison.Ordinal);
        Assert.True(strip >= 0 && bar > strip);   // the waveform replaces the bar
        Assert.Contains("else ImGui.Dummy(new Vector2(0, 10));", np);   // no bar: as before
    }

    [Fact] // [AC-waveform-2]
    public void CardHeight_AddsCardExtraOnly()
    {
        Assert.Contains("float height = lines * (2 + warnLines) + 10 + 2 * orb + 8 + ImGui.GetStyle().WindowPadding.Y * 2 + 8\n                       + ImGui.GetStyle().FramePadding.Y * 2   // the title line is a frame tall: the minimize button sits on it\n                       + WaveformViewModel.CardExtra(strip, 10);", NowPlaying);
        Assert.True(NowPlaying.IndexOf("float strip = wave.Begin(", StringComparison.Ordinal) < NowPlaying.IndexOf("ImGui.BeginChild(\"##now\"", StringComparison.Ordinal));
    }

    [Fact] // [AC-waveform-3][EDGE-waveform-27]
    public void SeekBar_WaveformReplacesBar_WithDragPreview()
    {
        var bar = SeekBar;
        int wave = bar.IndexOf("if (stripHeight > 0) DrawWaveform(p, strip, drag.Active ? drag.Fraction : progress, stripHeight);", StringComparison.Ordinal);
        int draw = bar.IndexOf("else DrawBar(p, drag.Active ? drag.Fraction : progress, false, time, height);", StringComparison.Ordinal);
        Assert.True(wave >= 0 && draw > wave);   // one or the other, never both
        var body = Between(Src("Gui", "Shiny.cs"), "private static void DrawWaveform(", "public static void EnergyLine(");
        Assert.Contains("bool before = WaveformShape.Played(i, width, progress);", body);
        Assert.Contains("before ? playedPeak : restPeak", body);
        Assert.Contains("before ? played : rest", body);
        Assert.Contains("uint played = U32(p.Accent)", body);   // played columns in the accent colour
    }

    [Fact] // [AC-waveform-4][EDGE-waveform-27]
    public void SeekBar_HitAreaUsesHitHeight_OneInvisibleButton()
    {
        var bar = SeekBar;
        Assert.Contains("ImGui.InvisibleButton(\"##seek\", new Vector2(Math.Max(width, 1), WaveformShape.HitHeight(height, pad, stripHeight)));", bar);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(bar, "InvisibleButton\\("));   // the strip has no button of its own
    }

    [Fact] // [EDGE-waveform-28]
    public void Waveform_DisplayOnly()
    {
        var shiny = Src("Gui", "Shiny.cs");
        var display = Between(shiny, "public static void ProgressBar(", "public struct SeekDrag");
        Assert.Contains("public static void Waveform(", display);
        int drawBar = shiny.IndexOf("private static void DrawBar(", StringComparison.Ordinal);
        int drawWave = shiny.IndexOf("private static void DrawWaveform(", StringComparison.Ordinal);
        Assert.True(drawWave > drawBar);
        Assert.DoesNotContain("private static void DrawWaveform(", SeekBar);
        var body = Between(shiny, "private static void DrawWaveform(", "public static void EnergyLine(");
        foreach (var input in new[] { "InvisibleButton", "SetMouseCursor", "SetTooltip", "IsItem" })
        {
            Assert.DoesNotContain(input, display);
            Assert.DoesNotContain(input, body);
        }
    }

    [Fact] // [AC-waveform-9]
    public void MiniAndCuePanel_NoWaveform()
    {
        var mini = Between(Src("Gui", "MainWindow.cs"), "private void DrawMini(", "\n    private ");
        Assert.DoesNotContain("Waveform", mini);
        Assert.DoesNotContain("wave.", mini);
        Assert.Contains("Shiny.ProgressBar(", mini);
        Assert.DoesNotContain("SeekBar", mini);
        Assert.DoesNotContain("Waveform", Src("Gui", "CuePanel.cs"));
    }

    [Fact] // [AC-waveform-6]
    public void Plugin_ConstructsPassesAndDisposesStore()
    {
        var plugin = Src("Plugin.cs");
        Assert.Contains("waveforms = new WaveformStore(WaveformStore.DefaultDirectory(), clock, log);", plugin);
        Assert.Contains("new MainWindow(() => controller.Snapshot, controller.Post, controller.Post, settingsWindow.Toggle, waveforms, preview)", plugin);
        Assert.Contains("waveforms.Dispose();", Between(plugin, "ShutdownSequence.Run(", "controller.FlushConfig,"));
    }

    [Fact] // [AC-waveform-6]
    public void Store_GetHasNoFileSystemCalls_LookupDelegateOnly()
    {
        foreach (var io in new[] { "File.", "FileStream", "Directory.", "FileInfo", "stat(", "SongSource.TryResolve", "ReadCapped" })
            Assert.DoesNotContain(io, GetBody);
        Assert.Contains("running = run(() => Lookup(k, token));", Store);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Store, @"\bLookup\(k, token\)"));
    }

    [Fact] // [EDGE-waveform-2]
    public void Store_KeyUsesPickSource()
    {
        Assert.Contains("SongSource.PickSource(song.SongFiles)", Store);
        foreach (var f in Directory.GetFiles(PlayEmoteTests.SourceRoot(), "*.cs", SearchOption.AllDirectories))
            Assert.DoesNotContain("FirstSource", File.ReadAllText(f));
    }

    [Fact] // [EDGE-waveform-39]
    public void Store_StatBeforeOpen_StatAfterHash()
    {
        var body = LookupBody;
        int s1 = body.IndexOf("var s1 = stat(full);", StringComparison.Ordinal);
        int cap = body.IndexOf("if (s1.Length > maxSourceBytes)", StringComparison.Ordinal);
        int open = Math.Max(body.IndexOf("new FileStream(", StringComparison.Ordinal), body.IndexOf("File.OpenHandle(", StringComparison.Ordinal));
        int hash = body.IndexOf("digest = Hash(fs, token);", StringComparison.Ordinal);
        int s2 = body.IndexOf("var s2 = stat(full);", StringComparison.Ordinal);
        Assert.True(s1 >= 0 && cap > s1 && open > cap && hash > open && s2 > hash, $"{s1} {cap} {open} {hash} {s2}");
        Assert.True(body.LastIndexOf('}', s2) > hash);   // s2 after the using block closed the handle
        Assert.Contains("if (s2 != s1) return WaveformLookupResult.Retry(WaveformOutcome.Changed);", body);
        Assert.True(body.IndexOf("if (s2 != s1)", StringComparison.Ordinal) < body.IndexOf("hashes[full] =", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-waveform-35]
    public void Store_JsonHandleClosedBeforeParse()
    {
        var body = LookupBody;
        Assert.True(body.IndexOf("ReadCapped(json,", StringComparison.Ordinal) < body.IndexOf("WaveformEnvelope.Parse(bytes,", StringComparison.Ordinal));
        var read = Between(Store, "internal static byte[]? ReadCapped(", "private static (long Length, DateTime LastWriteUtc) StatFile(");
        Assert.Contains("using (var fs = new FileStream(path,", read);
        Assert.DoesNotContain("Parse", read);
    }

    [Fact] // [EDGE-waveform-35]
    public void Store_ScdHandleOnlyForHash()
    {
        var body = LookupBody;
        var block = Between(body, "using (var fs = new FileStream(full,", "var s2 = stat(full);");
        foreach (var other in new[] { "stat(", "Path.Combine", "ReadCapped", "Parse", "hashes[" }) Assert.DoesNotContain(other, block);
    }

    [Fact] // [EDGE-waveform-34]
    public void ViewModel_DoesNotRequireIsPlayable()
    {
        var vm = Src("Gui", "WaveformViewModel.cs");
        Assert.Contains("s.Library.Resolve(pb.Song.Key).Song", vm);
        Assert.DoesNotContain("IsPlayable", vm);
    }

    [Fact] // [EDGE-waveform-35]
    public void Store_OpensWithReadWriteDeleteSharing()
    {
        Assert.Contains("private const FileShare Sharing = FileShare.ReadWrite | FileShare.Delete;", Store);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(Store, @"new FileStream\(").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(Store, @"FileAccess\.Read, Sharing").Count);
        Assert.Contains("FileShare.Read)", Src("Playback", "SeekFiles.cs"));   // seek keeps its stable read (D20)
    }

    [Fact] // [EDGE-waveform-37]
    public void Store_NeverUsesDescribeOrMessage()
    {
        Assert.DoesNotContain("LogText.Describe", Store);
        Assert.DoesNotContain(".Message", Store);
        Assert.DoesNotContain(".Message", Src("Audio", "WaveformEnvelope.cs"));
    }

    [Fact] // [AC-waveform-6]
    public void NoAudioDecodingOrIpc()
    {
        foreach (var file in new[] { Store, Src("Gui", "WaveformViewModel.cs"), Src("Gui", "WaveformShape.cs"), Src("Audio", "WaveformEnvelope.cs") })
            foreach (var banned in new[] { "penumbra", "Penumbra", "ScdCutter", "Vorbis", "OggPage" })
                Assert.DoesNotContain(banned, file);
    }

    [Fact] // [EDGE-waveform-41]
    public void ModReader_ReadOption_TracksOriginalKeyOnCollision()
    {
        var reader = Src("Library", "ModReader.cs");
        Assert.Contains("if (keys.TryGetValue(lower, out string? kept) && string.CompareOrdinal(path, kept) >= 0) return;", reader);
        Assert.Contains("KeepSource(ref songFiles, ref songKeys, path, f.Value);", reader);
    }

    [Fact] // [EDGE-waveform-32]
    public void SeekFileStore_UsesSongSource_TryReadKeepsFileShareRead()
    {
        var seek = Src("Playback", "SeekFiles.cs");
        Assert.Contains("SongSource.TryResolveIn(modPath, source, out string full)", seek);
        Assert.Contains("public const long MaxSourceBytes = SongSource.MaxBytes;", seek);
        Assert.DoesNotContain("ThroughLink", seek);
        Assert.Contains("new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)", seek);
    }
}
