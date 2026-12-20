using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate;

public class MetaNormalizerTests
{
    [Fact] // [EDGE-dj-mod-autoupdate-61]
    public void CaseSlashDescriptionFormatInsensitive()
    {
        var a = JsonNode.Parse("{\"Name\":\"A\",\"Description\":\"\",\"Files\":{\"vfx/A.avfx\":\"venue\\\\A.avfx\"},\"Priority\":1}");
        var b = JsonNode.Parse("{ \"Priority\" : 1.0,\n\t\"Files\": { \"VFX/a.avfx\": \"Venue/a.AVFX\" }, \"Name\": \"A\" }");
        Assert.True(MetaNormalizer.Same(a, b));
        var c = JsonNode.Parse("{\"Name\":\"a\",\"Files\":{\"vfx/A.avfx\":\"venue\\\\A.avfx\"},\"Priority\":1}");
        Assert.False(MetaNormalizer.Same(a, c));   // names stay case-sensitive
    }
}
