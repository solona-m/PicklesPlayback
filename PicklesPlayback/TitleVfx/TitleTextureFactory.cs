using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback.TitleVfx;

public enum FontState
{
    NotStarted,
    Loading,
    Ready,
    NoFont,
}

/// <summary>
/// Loads the two faces on a background task: the embedded Fredoka SemiBold and Dalamud's Noto Sans CJK Medium (TTC face
/// 0). <see cref="State"/> is <see cref="FontState.Loading"/> until both are parsed, and <see cref="FontState.NoFont"/>
/// if either fails. The framework thread only reads the state; it never waits.
/// </summary>
internal sealed class FontLoader(Func<byte[]> fredokaBytes, Func<Task<Stream>> notoStream, ILogSink log) : IDisposable
{
    public const string FredokaResource = "PicklesPlayback.TitleVfx.Fonts.Fredoka-SemiBold.ttf";

    private Task<(StbFace Fredoka, StbFace Noto)?>? task;
    private (StbFace Fredoka, StbFace Noto)? faces;

    public static FontLoader ForPlugin(Func<Task<Stream>> notoStream, ILogSink log) =>
        new(() => TitleVfxTuning.ReadResource(FredokaResource), notoStream, log);

    public FontState State
    {
        get
        {
            if (faces != null) return FontState.Ready;
            if (task == null) return FontState.NotStarted;
            if (!task.IsCompleted) return FontState.Loading;
            faces = task.Result;
            return faces == null ? FontState.NoFont : FontState.Ready;
        }
    }

    public StbFace Fredoka => faces!.Value.Fredoka;
    public StbFace Noto => faces!.Value.Noto;

    /// <summary>Starts loading if it hasn't started (or was released).</summary>
    public void Start()
    {
        if (task != null) return;
        task = Task.Run(Load);
    }

    private async Task<(StbFace, StbFace)?> Load()
    {
        StbFace? fredoka = null;
        string loading = "Fredoka";
        try
        {
            fredoka = new StbFace("Fredoka", fredokaBytes());
            loading = "Noto Sans CJK";
            byte[] noto;
            await using (var stream = await notoStream().ConfigureAwait(false))
            using (var ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms).ConfigureAwait(false);
                noto = ms.ToArray();
            }
            return (fredoka, new StbFace("Noto Sans CJK", noto, 0));
        }
        catch (Exception e)
        {
            fredoka?.Dispose();
            log.Warning($"[Pickles] Title scroller: the font {loading} couldn't be loaded: " + LogText.Describe(e));
            return null;
        }
    }

    /// <summary>Lets go of the faces; the next <see cref="Start"/> loads them again.</summary>
    public void Release()
    {
        var t = task;
        task = null;
        faces = null;
        if (t == null) return;
        t.ContinueWith(done =>
        {
            if (done.Result is { } f) { f.Item1.Dispose(); f.Item2.Dispose(); }
        }, TaskScheduler.Default);
    }

    public void Dispose() => Release();
}

/// <summary>
/// Draws a title into the scroller's strip and packs it as a BC3 ATEX with its mip chain (docs/design/title-scroller.md):
/// shape (Fredoka, then Noto), lay out, render the rainbow with its glow, build the mips, encode, write. Runs on the
/// framework thread at a song switch, only once the fonts are loaded; while they load it answers NotReady.
/// </summary>
internal sealed class TitleTextureFactory(FontLoader fonts, ILogSink log, TitleStyle? style = null) : ITitleTextureFactory
{
    public const int MipCount = 11;

    private readonly TitleStyle style = style ?? TitleVfxTuning.Style;
    private readonly StbGlyphSource glyphs = new();
    private GlyphShaper? shaper;

    public void Preload() => fonts.Start();

    public TitleTexture Build(string text)
    {
        if (text.Length == 0) return new(TitleTextureStatus.Empty, null);
        fonts.Start();
        switch (fonts.State)
        {
            case FontState.NoFont: return new(TitleTextureStatus.NoFont, null);
            case not FontState.Ready: return new(TitleTextureStatus.NotReady, null);
        }

        var watch = Stopwatch.StartNew();
        shaper ??= ShaperFor(fonts.Fredoka, fonts.Noto, style);
        var atex = Draw(text, shaper, glyphs, style);
        if (atex == null) return new(TitleTextureStatus.Empty, null);
        log.Debug($"[Pickles] Title scroller: texture built in {watch.ElapsedMilliseconds} ms.");
        return TitleTexture.Of(atex);
    }

    /// <summary>Fredoka's font box fills the line box exactly.</summary>
    internal static GlyphShaper ShaperFor(IShapingFace fredoka, IShapingFace? noto, TitleStyle style)
    {
        var box = fredoka.FontBox;
        return new GlyphShaper(fredoka, noto, (float)style.LineHeight / (box.Y1 - box.Y0));
    }

    /// <summary>The baseline row: the line box's top plus Fredoka's ascent above the baseline.</summary>
    internal static float Baseline(GlyphShaper shaper, IShapingFace fredoka, TitleStyle style) =>
        style.LineTop + fredoka.FontBox.Y1 * shaper.ScaleOf(fredoka);

    /// <summary>The whole pipeline for one title, or null when nothing in it can be drawn.</summary>
    internal static byte[]? Draw(string text, GlyphShaper shaper, IGlyphSource glyphs, TitleStyle style)
    {
        var top = DrawStrip(text, shaper, glyphs, style);
        if (top == null) return null;
        var chain = MipChain.Build(top, MipCount, style.StraightRgbFill);
        var mips = new byte[chain.Count][];
        for (int i = 0; i < chain.Count; i++) mips[i] = Bc3Encoder.Encode(chain[i]);
        return AtexWriter.Write(style.Width, style.Height, mips);
    }

    /// <summary>Mip 0 as RGBA, or null when nothing in the title can be drawn.</summary>
    internal static MipLevel? DrawStrip(string text, GlyphShaper shaper, IGlyphSource glyphs, TitleStyle style)
    {
        var shaped = shaper.Shape(text);
        float em = shaper.EmPixels;   // the gap between copies: one em
        var layout = TitleStripLayout.Lay(shaped, shaper.Ellipsis(), style.Width, minGap: em);
        if (layout.Copies == 0) return null;
        var fredoka = shaper.Fredoka;
        var rgba = TitleStripRenderer.Render(layout, glyphs, style, Baseline(shaper, fredoka, style));
        return new MipLevel(style.Width, style.Height, rgba);
    }

    public void Release()
    {
        shaper = null;
        glyphs.Clear();
        fonts.Release();
    }

    public void Dispose() => Release();
}
