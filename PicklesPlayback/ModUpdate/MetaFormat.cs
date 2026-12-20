using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicklesPlayback.ModUpdate;

/// <summary>Writes meta.json in the style the local file has: compact as installed from a .pmp, or Penumbra's tab-indented LF.</summary>
public static class MetaFormat
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    public static JsonObject Parse(byte[] data)
    {
        var span = data.AsSpan();
        if (span.StartsWith(Bom)) span = span[3..];
        try
        {
            return JsonNode.Parse(span, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject
                   ?? throw new UpdateException(UpdateProblem.Unsupported, "meta.json is not an object");
        }
        catch (JsonException) { throw new UpdateException(UpdateProblem.Unsupported, "meta.json is not valid JSON"); }
    }

    public static byte[] Write(JsonObject meta, byte[] localStyle)
    {
        bool bom = localStyle.AsSpan().StartsWith(Bom);
        bool indented = Array.IndexOf(localStyle, (byte)'\n') >= 0;
        bool tabs = indented && Array.IndexOf(localStyle, (byte)'\t') >= 0;
        var options = new JsonWriterOptions
        {
            Indented = indented,
            IndentCharacter = tabs ? '\t' : ' ',
            IndentSize = tabs ? 1 : 2,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        using var ms = new MemoryStream();
        if (bom) ms.Write(Bom);
        using (var w = new Utf8JsonWriter(ms, options)) meta.WriteTo(w);
        return ms.ToArray();
    }
}
