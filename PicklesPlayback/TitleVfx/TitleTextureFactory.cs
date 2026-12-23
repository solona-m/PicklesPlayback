using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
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

    /// <summary>Lets go of the faces, once <paramref name="after"/> (a drawing that uses them) is done; the next
    /// <see cref="Start"/> loads them again.</summary>
    public void Release(Task? after = null)
    {
        var t = task;
        task = null;
        faces = null;
        if (t == null) return;
        Task.WhenAll(t, after ?? Task.CompletedTask).ContinueWith(_ =>
        {
            if (t.Result is { } f) { f.Item1.Dispose(); f.Item2.Dispose(); }
        }, TaskScheduler.Default);
    }

    public void Dispose() => Release();
}

/// <summary>
/// Draws a title into the scroller's strip and packs it as a BC3 ATEX with its mip chain (docs/design/title-scroller.md):
/// shape (Fredoka, then Noto), lay out, render the rainbow with its glow, build the mips, encode, write. That takes
/// around 100 ms, so it runs on one worker; <see cref="Build"/> answers Drawing until it's done, and NotReady while the
/// fonts load. The song's title and the up-next one are kept. The faces, shaper and glyph cache are the worker's.
/// </summary>
internal sealed class TitleTextureFactory(FontLoader fonts, ILogSink log, TitleStyle? style = null, TaskScheduler? scheduler = null)
    : ITitleTextureFactory
{
    public const int MipCount = 11;

    private readonly TitleStyle style = style ?? TitleVfxTuning.Style;
    private readonly StbGlyphSource glyphs = new();
    private readonly TaskScheduler scheduler = scheduler ?? TaskScheduler.Default;
    private GlyphShaper? shaper;                    // the worker's, as glyphs is
    private Task worker = Task.CompletedTask;       // one drawing at a time, in order; never faults
    private Drawing? current, next;

    /// <summary>One title: written by the worker, read once <see cref="Done"/>.</summary>
    private sealed class Drawing(string text)
    {
        public readonly string Text = text;
        public volatile bool Dropped, Done;
        public byte[]? Atex;
        public Exception? Error;
        public long Milliseconds;
        public bool Logged;
    }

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

        if (current?.Text != text)
        {
            if (current != null) current.Dropped = true;
            if (next?.Text == text) (current, next) = (next, null);
            else
            {
                if (next is { Done: false }) { next.Dropped = true; next = null; }   // this one first
                current = Begin(text);
            }
        }
        var d = current!;
        if (!d.Done) return new(TitleTextureStatus.Drawing, null);
        if (d.Error is { } error)
        {
            current = null;   // the next song with this title tries again
            ExceptionDispatchInfo.Throw(error);
        }
        if (d.Atex == null) return new(TitleTextureStatus.Empty, null);
        if (!d.Logged) log.Debug($"[Pickles] Title scroller: texture built in {d.Milliseconds} ms.");
        d.Logged = true;
        return TitleTexture.Of(d.Atex);
    }

    public void Prepare(string text)
    {
        if (text.Length == 0 || text == current?.Text || text == next?.Text || fonts.State != FontState.Ready) return;
        if (next != null) next.Dropped = true;
        next = Begin(text);
    }

    private Drawing Begin(string text)
    {
        var d = new Drawing(text);
        var (fredoka, noto) = (fonts.Fredoka, fonts.Noto);
        worker = worker.ContinueWith(_ =>
        {
            if (d.Dropped) return;
            var watch = Stopwatch.StartNew();
            try
            {
                shaper ??= ShaperFor(fredoka, noto, style);
                d.Atex = Draw(text, shaper, glyphs, style);
            }
            catch (Exception e) { d.Error = e; }
            d.Milliseconds = watch.ElapsedMilliseconds;
            d.Done = true;
        }, scheduler);
        return d;
    }

    public Task? CancelAll()
    {
        if (current != null) current.Dropped = true;
        if (next != null) next.Dropped = true;
        current = next = null;
        return worker.IsCompleted ? null : worker;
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
        CancelAll();
        worker = worker.ContinueWith(_ =>
        {
            shaper = null;
            glyphs.Clear();
        }, scheduler);
        fonts.Release(after: worker);   // a drawing under way still reads the faces
    }

    public void Dispose() => Release();
}
