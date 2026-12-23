using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>
/// A small file in the DJ mod's folder that says which copy this is, so what Cue-cumber recorded adding to an earlier copy
/// isn't taken for part of one installed again into the same folder. It goes when the mod is deleted. Nothing else reads
/// it: release matching, updates and the cleanup of staged files don't know it.
/// </summary>
public static class CopyMarker
{
    public const string FileName = "cue-cumber-copy.json";
    private const int MaxBytes = 4096;

    /// <summary>
    /// The copy's id. <c>Known</c> is false when there is a marker that can't be read: nothing can be said about the copy
    /// then, and its records are trusted. No marker is <c>(null, true)</c>.
    /// </summary>
    public static (string? Id, bool Known) Read(string folder)
    {
        var path = Path.Combine(folder, FileName);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return (null, true);
            if (file.Length > MaxBytes) return (null, false);
            return JsonNode.Parse(File.ReadAllBytes(path)) is JsonObject o && MetaIndex.Text(o["id"]) is var id && UpdateFormats.IsGuid(id)
                ? (id.ToLowerInvariant(), true) : (null, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return (null, false); }
    }

    /// <summary>The copy's id, writing a marker when there is none. Null when it can't be read or written.</summary>
    public static string? Ensure(string folder)
    {
        var (id, known) = Read(folder);
        if (id != null || !known) return id;
        id = Guid.NewGuid().ToString("D");
        var path = Path.Combine(folder, FileName);
        try
        {
            UpdateStateStore.WriteAtomic(path, Encoding.UTF8.GetBytes(new JsonObject { ["schema"] = 1, ["id"] = id }.ToJsonString()));
            return id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(path + ".tmp"); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }
}
