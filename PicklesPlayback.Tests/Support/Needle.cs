using Xunit;

namespace PicklesPlayback.Tests.Support;

/// <summary>Position lookups for source scans that fail loudly, naming the needle, instead of comparing -1.</summary>
internal static class Needle
{
    public static int At(string src, string needle, int start = 0)
    {
        int i = src.IndexOf(needle, start, StringComparison.Ordinal);
        Assert.True(i >= 0, $"not found: {needle}");
        return i;
    }

    public static int Last(string src, string needle)
    {
        int i = src.LastIndexOf(needle, StringComparison.Ordinal);
        Assert.True(i >= 0, $"not found: {needle}");
        return i;
    }
}
