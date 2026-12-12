using PicklesPlayback.Tests.Support;
using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Dev aid: with TITLE_PREVIEW_DIR set, writes decoded mip 0 of a few titles as raw RGBA for a look.</summary>
public class TitlePreviewTests
{
    [PreviewFact]
    public void WritePreviews_WhenAsked()
    {
        string dir = Environment.GetEnvironmentVariable("TITLE_PREVIEW_DIR")!;
        var shaper = TitleFonts.Shaper(withNoto: true);
        var glyphs = new StbGlyphSource();
        int n = 0;
        foreach (var t in new[] { "Dancing Queen - ABBA", "夜に駆ける - YOASOBI · Őrült Café · Și · 한국어 A👩‍💻B",
                                  "A Very Long Song Title That Goes On And On Remix Extended Version Featuring Many Artists And More - Some Band" })
        {
            var atex = TitleTextureFactory.Draw(t, shaper, glyphs, TitleFonts.Style)!;
            var rgba = Bc3Decoder.Decode(atex.AsSpan(80), 4096, 128);
            File.WriteAllBytes(Path.Combine(dir, $"preview{n++}.rgba"), rgba);
        }
    }
}

/// <summary>Runs only when TITLE_PREVIEW_DIR is set and Dalamud's Noto is installed.</summary>
public sealed class PreviewFactAttribute : FactAttribute
{
    public PreviewFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TITLE_PREVIEW_DIR") == null) Skip = "set TITLE_PREVIEW_DIR to write previews";
        else if (TitleFonts.NotoPath == null) Skip = "Dalamud's NotoSansCJK-Medium.ttc is not installed here";
    }
}
