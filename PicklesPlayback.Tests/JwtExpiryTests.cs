using PicklesPlayback.PlayerSync;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class JwtExpiryTests
{
    private static string WithPayloadSegment(string segment) => FakeJwt.Segment("{}") + "." + segment + ".sig";

    public static TheoryData<string?> Malformed() => new()
    {
        null, "", "one", "one.two", "a.b.c.d", "h..s",
        WithPayloadSegment("ab+/"),   // standard base64's + and /: the decoder rejects them (pinned below)
        WithPayloadSegment("Y"),      // length mod 4 = 1
        WithPayloadSegment("eyJ*"),   // outside the alphabet
        WithPayloadSegment(FakeJwt.Segment("not json")),
        FakeJwt.Make("[1,2]"),
        FakeJwt.Make("{\"sub\":\"x\"}"),
        FakeJwt.Make("{\"exp\":\"1700000000\"}"),
        FakeJwt.Make("{\"exp\":null}"),
        FakeJwt.Make("{\"exp\":true}"),
        FakeJwt.Make("{\"exp\":{}}"),
        FakeJwt.Make("{\"exp\":1e20}"),
        FakeJwt.Make("{\"exp\":-1e20}"),
        FakeJwt.Make("{\"exp\":1e400}"),     // a Number no double holds
        FakeJwt.Make("{\"exp\":-1e400}"),
        FakeJwt.Make("{\"exp\":253402300800}"),    // one second past DateTimeOffset.MaxValue
        FakeJwt.Make("{\"exp\":-62135596801}"),    // one second before DateTimeOffset.MinValue
    };

    [Theory] // [AC-psync-token-age-4][EDGE-psync-token-age-8]
    [MemberData(nameof(Malformed))]
    public void TryRead_Malformed_ReturnsFalseNeverThrows(string? token)
    {
        bool ok = true;
        var e = Record.Exception(() => ok = JwtExpiry.TryRead(token, out _));
        Assert.Null(e);
        Assert.False(ok);
    }

    public static TheoryData<string, long> Valid() => new()
    {
        { FakeJwt.Make("{\"exp\":1700000000}"), 1700000000 },                 // 18 bytes: no padding needed
        { FakeJwt.Make("{\"exp\":1700000000,\"a\":1}"), 1700000000 },         // 24 bytes
        { FakeJwt.Make("{\"exp\":17000000001}"), 17000000001 },               // 19 bytes: mod 3 = 1
        { FakeJwt.Make("{\"exp\":170000000012}"), 170000000012 },             // 20 bytes: mod 3 = 2
        { FakeJwt.Make("{\"exp\":1700000000.9}"), 1700000000 },               // fractional, floored
        { FakeJwt.Make("{\"exp\":1.7e9}"), 1700000000 },
        { FakeJwt.Make("{\"exp\":0}"), 0 },
        { WithPayloadSegment(FakeJwt.Segment("{\"exp\":17000000001}") + "=="), 17000000001 },   // correctly padded
        { WithPayloadSegment(FakeJwt.Segment("{\"exp\":1,\"x\":\"??>>\"}")), 1 },               // encodes to - and _
    };

    [Theory] // [EDGE-psync-token-age-9]
    [MemberData(nameof(Valid))]
    public void TryRead_Base64UrlVariants_ReadsExp(string token, long seconds)
    {
        Assert.True(JwtExpiry.TryRead(token, out var expiry));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(seconds), expiry);
    }

    [Fact] // [EDGE-psync-token-age-8]
    public void Decoder_RejectsStandardBase64Alphabet()
    {
        // So "ab+/" fails in the decoder, not later as bad JSON.
        Assert.Throws<FormatException>(() => System.Buffers.Text.Base64Url.DecodeFromChars("ab+/"));
        Assert.Throws<FormatException>(() => System.Buffers.Text.Base64Url.DecodeFromChars("Y"));
    }

    [Fact] // [EDGE-psync-token-age-9]
    public void Fixtures_CoverPaddingAndUrlAlphabet()
    {
        Assert.Equal(2, FakeJwt.Segment("{\"exp\":17000000001}").Length % 4);   // 19 bytes → 26 chars: "==" is the right padding
        Assert.Equal(3, FakeJwt.Segment("{\"exp\":170000000012}").Length % 4);  // 20 bytes → 27 chars
        string urlChars = FakeJwt.Segment("{\"exp\":1,\"x\":\"??>>\"}");
        Assert.True(urlChars.Contains('-') || urlChars.Contains('_'));
    }
}
