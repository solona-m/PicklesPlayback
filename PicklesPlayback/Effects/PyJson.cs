using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicklesPlayback.Effects;

/// <summary>
/// The text Python's <c>json.dumps(obj, separators=(",", ":"), ensure_ascii=False)</c> writes, which Pickles' splitter
/// hashes for a package's contentHash (dj-pickles-vfx splitlib/split.py, <c>_h</c>). Object keys keep their order,
/// or with <paramref name="sortKeys"/> are sorted as <c>sort_keys=True</c> sorts them (by code point).
/// </summary>
public static class PyJson
{
    public static string Dumps(JsonNode? node, bool sortKeys = false)
    {
        var sb = new StringBuilder();
        Write(sb, node, sortKeys);
        return sb.ToString();
    }

    public static string Sha256(JsonNode? node, bool sortKeys = false) =>
        ModUpdate.UpdateFormats.Sha256(Encoding.UTF8.GetBytes(Dumps(node, sortKeys)));

    private static void Write(StringBuilder sb, JsonNode? node, bool sortKeys)
    {
        switch (node)
        {
            case null:
                sb.Append("null");
                break;
            case JsonObject o:
                sb.Append('{');
                bool first = true;
                foreach (var (k, v) in sortKeys ? o.OrderBy(kv => kv.Key, StringComparer.Ordinal) : o.AsEnumerable())
                {
                    if (!first) sb.Append(',');
                    first = false;
                    String(sb, k);
                    sb.Append(':');
                    Write(sb, v, sortKeys);
                }
                sb.Append('}');
                break;
            case JsonArray a:
                sb.Append('[');
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(sb, a[i], sortKeys);
                }
                sb.Append(']');
                break;
            case JsonValue v:
                var el = v.TryGetValue(out JsonElement backing) ? backing : JsonSerializer.SerializeToElement(v);
                switch (el.ValueKind)
                {
                    case JsonValueKind.String: String(sb, el.GetString()!); break;
                    case JsonValueKind.True: sb.Append("true"); break;
                    case JsonValueKind.False: sb.Append("false"); break;
                    case JsonValueKind.Null: sb.Append("null"); break;
                    case JsonValueKind.Number: sb.Append(Number(el.GetRawText())); break;
                    default: throw new FormatException("unsupported JSON value");
                }
                break;
        }
    }

    /// <summary>A JSON number as Python re-writes it: an int stays an int, anything with a fraction or exponent is a float (repr).</summary>
    public static string Number(string raw)
    {
        if (raw.IndexOfAny(['.', 'e', 'E']) < 0)
        {
            var n = System.Numerics.BigInteger.Parse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            return n.ToString(CultureInfo.InvariantCulture);
        }
        double d = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        return Repr(d);
    }

    /// <summary>Python's repr(float): the shortest round-trip digits, exponent form below 1e-4 or from 1e16.</summary>
    public static string Repr(double d)
    {
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        if (double.IsNaN(d)) return "NaN";
        if (d == 0) return 1 / d < 0 ? "-0.0" : "0.0";
        // .NET's "R" gives the same shortest round-trip digits as Python; only the layout differs
        string shortest = d.ToString("R", CultureInfo.InvariantCulture);
        bool neg = shortest.StartsWith('-');
        if (neg) shortest = shortest[1..];
        string digits;
        int exp;   // value = 0.digits × 10^exp, as decimal point position
        int ePos = shortest.IndexOfAny(['E', 'e']);
        string mant = ePos >= 0 ? shortest[..ePos] : shortest;
        int e10 = ePos >= 0 ? int.Parse(shortest[(ePos + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
        int dot = mant.IndexOf('.');
        string intPart = dot >= 0 ? mant[..dot] : mant;
        string frac = dot >= 0 ? mant[(dot + 1)..] : "";
        digits = (intPart + frac).TrimStart('0');
        int lead = (intPart + frac).Length - (intPart + frac).TrimStart('0').Length;
        exp = intPart.Length + e10 - lead;   // decimal exponent of the first digit position + 1
        digits = digits.TrimEnd('0');
        if (digits.Length == 0) digits = "0";
        int sciExp = exp - 1;
        var sb = new StringBuilder();
        if (neg) sb.Append('-');
        if (sciExp < -4 || sciExp >= 16)
        {
            sb.Append(digits[0]);
            if (digits.Length > 1) sb.Append('.').Append(digits, 1, digits.Length - 1);
            sb.Append('e').Append(sciExp < 0 ? '-' : '+').Append(Math.Abs(sciExp).ToString("00", CultureInfo.InvariantCulture));
        }
        else if (exp <= 0)
        {
            sb.Append("0.").Append('0', -exp).Append(digits);
        }
        else if (exp >= digits.Length)
        {
            sb.Append(digits).Append('0', exp - digits.Length).Append(".0");
        }
        else
        {
            sb.Append(digits, 0, exp).Append('.').Append(digits, exp, digits.Length - exp);
        }
        return sb.ToString();
    }

    private static void String(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}
