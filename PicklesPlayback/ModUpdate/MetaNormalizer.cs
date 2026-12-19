using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// The comparison view of meta.json values. Two values are "the same" when their canonical text matches: object keys
/// sorted, formatting ignored, Files/FileSwaps keys and values compared case- and slash-insensitively, and an empty
/// Description equal to none (the Playlist Editor drops empty ones). Only used for equality, never written.
/// </summary>
public static class MetaNormalizer
{
    public static string Canon(JsonNode? node)
    {
        var sb = new StringBuilder();
        Write(sb, node, folded: false);
        return sb.ToString();
    }

    public static bool Same(JsonNode? a, JsonNode? b) => Canon(a) == Canon(b);

    /// <summary>A path value or key as compared: forward slashes, lower case.</summary>
    public static string FoldPath(string s) => ModPaths.Norm(s);

    private static void Write(StringBuilder sb, JsonNode? node, bool folded)
    {
        switch (node)
        {
            case null:
                sb.Append("null");
                break;
            case JsonObject o:
                sb.Append('{');
                var props = o.Where(p => !(p.Key == "Description" && p.Value is JsonValue v && v.TryGetValue(out string? d) && d.Length == 0))
                             .Select(p => (Key: folded ? FoldPath(p.Key) : p.Key, p.Value))
                             .OrderBy(p => p.Key, StringComparer.Ordinal);
                bool first = true;
                foreach (var (key, value) in props)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(JsonSerializer.Serialize(key)).Append(':');
                    Write(sb, value, folded || key is "Files" or "FileSwaps");
                }
                sb.Append('}');
                break;
            case JsonArray a:
                sb.Append('[');
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(sb, a[i], folded);
                }
                sb.Append(']');
                break;
            case JsonValue v:
                var el = v.TryGetValue(out JsonElement backing) ? backing : JsonSerializer.SerializeToElement(v);
                switch (el.ValueKind)
                {
                    case JsonValueKind.String:
                        var s = el.GetString()!;
                        sb.Append(JsonSerializer.Serialize(folded ? FoldPath(s) : s));
                        break;
                    case JsonValueKind.Number:
                        sb.Append(el.TryGetDecimal(out var dec) ? dec.ToString("G29", CultureInfo.InvariantCulture) : el.GetRawText());
                        break;
                    default:
                        sb.Append(el.GetRawText());
                        break;
                }
                break;
        }
    }

    /// <summary>A whole JSON number, whether parsed or built in memory; null for anything else.</summary>
    public static long? Long(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
        && long.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long n) ? n : null;
}
