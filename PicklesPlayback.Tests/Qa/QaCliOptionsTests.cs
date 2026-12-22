using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

public class QaCliOptionsTests
{
    private static CliOptions O(string command, params string[] args) => new(command, args);

    [Theory] // [AC-qa-harness-5]
    [InlineData("silence", "--switchs", "1")]
    [InlineData("state", "--bogus", "1")]
    [InlineData("songs", "--limit")]
    [InlineData("songs", "loose")]
    [InlineData("dance")]
    public void TyposAreErrors(string command, params string[] args) => Assert.Throws<FormatException>(() => O(command, args));

    [Theory] // [AC-qa-harness-5]
    [InlineData("99999999999")]
    [InlineData("1e300")]
    [InlineData("NaN")]
    [InlineData("-1")]
    [InlineData("two")]
    public void SenselessNumbersAreErrors(string text)
    {
        Assert.Throws<FormatException>(() => O("silence", "--switches", text).Whole("switches", 10, 1, 199));
        Assert.Throws<FormatException>(() => O("hear", "--seconds", text).Number("seconds", 3, 0.5, 60));
    }

    [Fact] // [AC-qa-harness-5]
    public void GoodOnesAreRead()
    {
        var o = O("silence", "--switches", "3", "--natural", "--ids", "a, b,,c", "--owner", "me", "--pid", "7");
        Assert.Equal((3, true, "me", 7), (o.Whole("switches", 10, 1, 199), o.Has("natural"), o.Text("owner"), o.Whole("pid", 0, 1, int.MaxValue)));
        Assert.Equal(new[] { "a", "b", "c" }, o.Ids().Select(i => (string)i!));
        Assert.Equal(0.5, O("wait", "--timeout", "0.5").Number("timeout", 60, 0, 100));
        Assert.Throws<FormatException>(() => O("wait", "--timeout", "0.5").Whole("timeout", 60, 0, 100));
        Assert.Throws<FormatException>(() => O("camera").Need("to"));
        Assert.Throws<FormatException>(() => O("window", "--open", "yes").Bool("open"));
    }
}
