using System.Text;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate;

public class MetaFormatTests
{
    private static readonly System.Text.Json.Nodes.JsonObject Meta = UpdateFixtures.V1().Meta;

    [Fact] // [AC-dj-mod-autoupdate-6] [EDGE-dj-mod-autoupdate-62]
    public void KeepsCompactStyle()
    {
        var out_ = MetaFormat.Write(Meta, UpdateFixtures.Compact(Meta));
        Assert.DoesNotContain((byte)'\n', out_);
        Assert.True(MetaNormalizer.Same(Meta, MetaFormat.Parse(out_)));
    }

    [Fact] // [AC-dj-mod-autoupdate-6] [EDGE-dj-mod-autoupdate-62]
    public void KeepsTabLfStyle()
    {
        var text = Encoding.UTF8.GetString(MetaFormat.Write(Meta, Encoding.UTF8.GetBytes("{\n\t\"FileVersion\": 4\n}")));
        Assert.Contains("\n\t\"FileVersion\"", text);
        Assert.DoesNotContain("\r", text);
    }

    [Fact] // [AC-dj-mod-autoupdate-6] [EDGE-dj-mod-autoupdate-62]
    public void BomOnlyIfPresent()
    {
        Assert.Equal(0xEF, MetaFormat.Write(Meta, [0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}'])[0]);
        Assert.Equal((byte)'{', MetaFormat.Write(Meta, "{}"u8.ToArray())[0]);
    }

    [Fact] // [AC-dj-mod-autoupdate-6] [EDGE-dj-mod-autoupdate-62]
    public void UnescapedNonAscii()
    {
        var m = (System.Text.Json.Nodes.JsonObject)Meta.DeepClone();
        m["Name"] = "ピクルス DJ ♪";
        Assert.Contains("ピクルス DJ ♪", Encoding.UTF8.GetString(MetaFormat.Write(m, "{}"u8.ToArray())));
    }
}
