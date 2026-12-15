using System;
using System.Buffers.Text;
using System.Text.Json;

namespace PicklesPlayback.PlayerSync;

/// <summary>
/// The expiry (<c>exp</c>) of a JWT, from its payload: no signature check, no other claim, no dependency
/// (docs/design/player-sync-token-refresh.md). Never throws: a JsonException's message can quote the payload, and
/// nothing from the token may reach a log.
/// </summary>
internal static class JwtExpiry
{
    private static readonly long MinSeconds = DateTimeOffset.MinValue.ToUnixTimeSeconds();
    private static readonly long MaxSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    public static bool TryRead(string? token, out DateTimeOffset expiry)
    {
        expiry = default;
        try
        {
            if (string.IsNullOrEmpty(token)) return false;
            var parts = token.Split('.');
            if (parts.Length != 3 || parts[1].Length == 0) return false;
            byte[] payload = Base64Url.DecodeFromChars(parts[1]);
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!doc.RootElement.TryGetProperty("exp", out var exp) || exp.ValueKind != JsonValueKind.Number) return false;

            long seconds;
            if (exp.TryGetInt64(out long whole)) seconds = whole;
            else if (exp.TryGetDouble(out double d) && !double.IsNaN(d))
            {
                d = Math.Floor(d);   // RFC 7519 allows a non-integer NumericDate
                if (d < MinSeconds || d > MaxSeconds) return false;   // before the cast: a cast out of range saturates
                seconds = (long)d;
            }
            else return false;
            if (seconds < MinSeconds || seconds > MaxSeconds) return false;

            expiry = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        }
        catch (Exception)
        {
            return false;   // FormatException, JsonException, ArgumentException: all just "no expiry"
        }
    }
}
