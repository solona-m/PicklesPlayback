using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>A hidden helper group (or, in a jar, any group the jar owns) and the options its Condition names.</summary>
public sealed record ManifestHelper(int Index, IReadOnlyList<string> PackagedRefs, JsonObject Value)
{
    public string Id => ((string?)Value["Id"])!.ToLowerInvariant();
}

/// <summary>A file the package brings, at its path inside the mod folder.</summary>
public sealed record PackageFile(string Path, string Sha256, long Size)
{
    public string Key => ModPaths.Norm(Path);
}

/// <summary>
/// A package manifest (<c>packages/&lt;version&gt;/&lt;optionId&gt;.json</c>, written by Pickles' splitter): how to merge one
/// option into meta.json, the helpers it needs and its files.
/// </summary>
public sealed record EffectManifest(string OptionId, string GroupId, string SourceIdentifier, int OptionIndex, JsonObject Option,
                                    IReadOnlyList<ManifestHelper> Helpers, IReadOnlyList<ManifestHelper> SharedHelpers,
                                    IReadOnlyList<PackageFile> Files, string? AssetRoot, string ContentHash)
{
    public IEnumerable<ManifestHelper> AllHelpers => Helpers.Concat(SharedHelpers);

    /// <summary>The manifest named no assetRoot: <see cref="AssetRoot"/> is the files' shared top folder.</summary>
    public bool AssetRootDerived { get; init; }
}

public static class EffectManifestFormat
{
    public const int MaxBytes = 32 * 1024 * 1024;
    public const int MaxFiles = 20_000;

    /// <summary>
    /// The manifest, checked against the catalogue entry it was fetched for: same option, group and contentHash (as the
    /// splitter computes it), Single/Multi groups only, valid Conditions, safe paths. Anything else throws BadManifest
    /// (UnsafePath for a path that leaves the mod folder).
    /// </summary>
    public static EffectManifest Parse(byte[] data, CatalogueEffect expected)
    {
        const UpdateProblem bad = UpdateProblem.BadManifest;
        if (data.Length > MaxBytes) throw new UpdateException(bad, "manifest too large");
        JsonObject root;
        try
        {
            var span = data.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
            root = JsonNode.Parse(span, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject
                   ?? throw new UpdateException(bad, "manifest is not an object");
        }
        catch (JsonException) { throw new UpdateException(bad, "manifest is not JSON"); }

        if (MetaNormalizer.Long(root["schema"]) != 1) throw new UpdateException(bad, "manifest schema");
        string optionId = Guid(root["optionId"], "optionId"), groupId = Guid(root["groupId"], "groupId");
        if (!Same(optionId, expected.OptionId) || !Same(groupId, expected.GroupId)) throw new UpdateException(bad, "manifest is for another option");
        string sourceIdentifier = root["source"] is JsonObject src && Text(src["identifier"]) is { } si ? si : throw new UpdateException(bad, "no source");

        if (root["option"] is not JsonObject option || option["value"] is not JsonObject value) throw new UpdateException(bad, "no option");
        int index = MetaNormalizer.Long(option["index"]) is long i and >= 0 and < 100_000 ? (int)i : throw new UpdateException(bad, "option index");
        if (!Same(Text(value["Id"]), optionId)) throw new UpdateException(bad, "option Id differs");
        CheckOption(value);

        var helpers = Helpers(root["helpers"], "helpers");
        var shared = Helpers(root["sharedHelpers"], "sharedHelpers");

        if (root["files"] is not JsonArray filesNode || filesNode.Count > MaxFiles) throw new UpdateException(bad, "files");
        var files = new List<PackageFile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in filesNode)
        {
            if (f is not JsonObject fo || Text(fo["path"]) is not { } path || Text(fo["sha256"]) is not { } sha
                || MetaNormalizer.Long(fo["size"]) is not long size || size < 0 || size > UpdateFormats.MaxFileSize || !UpdateFormats.IsSha(sha))
                throw new UpdateException(bad, "a file entry");
            if (!ModPaths.SafeRelative(path, upstream: true) || ModPaths.Norm(path) == "meta.json") throw new UpdateException(UpdateProblem.UnsafePath);
            var pf = new PackageFile(path, sha, size);
            if (!seen.Add(pf.Key)) throw new UpdateException(bad, "a file is listed twice");
            files.Add(pf);
        }

        string? assetRoot = null;
        if (root["assetRoot"] is { } ar)
        {
            assetRoot = Text(ar)?.Replace('\\', '/').TrimEnd('/');
            if (assetRoot != null && assetRoot.Length > 0 && !ModPaths.SafeRelative(assetRoot, upstream: true)) throw new UpdateException(UpdateProblem.UnsafePath);
        }

        bool derived = string.IsNullOrEmpty(assetRoot);
        if (derived) assetRoot = SharedTopFolder(files, value, helpers.Concat(shared));

        string contentHash = ContentHash(value, helpers, shared, files);
        // a game effect (only a FileSwap to the game's own .avfx) was packed by VFX Browser, which hashes the option alone
        if (contentHash != expected.ContentHash && files.Count == 0 && helpers.Count == 0 && shared.Count == 0
            && GameEffectHash(value) == expected.ContentHash)
            contentHash = expected.ContentHash;
        if (contentHash != expected.ContentHash) throw new UpdateException(bad, "contentHash differs from the catalogue's");
        return new EffectManifest(optionId.ToLowerInvariant(), groupId.ToLowerInvariant(), sourceIdentifier, index, value, helpers, shared, files,
                                  assetRoot, contentHash) { AssetRootDerived = derived };
    }

    /// <summary>
    /// The contentHash of a game effect's package (6.58-game-loops, made by VFX Browser): sha256 of the option alone, keys
    /// sorted, as Python's <c>json.dumps(option, separators=(",", ":"), sort_keys=True, ensure_ascii=False)</c> writes it.
    /// </summary>
    public static string GameEffectHash(JsonObject option) => PyJson.Sha256(option, sortKeys: true);

    /// <summary>The splitter's contentHash: sha256 of the option, the helpers and shared helpers sorted by Id, and [path, sha] per file.</summary>
    public static string ContentHash(JsonObject option, IEnumerable<ManifestHelper> helpers, IEnumerable<ManifestHelper> shared, IEnumerable<PackageFile> files)
    {
        static JsonArray Sorted(IEnumerable<ManifestHelper> hs) =>
            new(hs.OrderBy(h => (string?)h.Value["Id"] ?? "", StringComparer.Ordinal).Select(h => (JsonNode)h.Value.DeepClone()).ToArray());
        var obj = new JsonObject
        {
            ["option"] = option.DeepClone(),
            ["helpers"] = Sorted(helpers),
            ["shared"] = Sorted(shared),
            ["files"] = new JsonArray(files.Select(f => (JsonNode)new JsonArray(f.Path, f.Sha256)).ToArray()),
        };
        return PyJson.Sha256(obj);
    }

    /// <summary>
    /// The folder every file and every Files value of the package sits in, when the manifest names none (Jar 1 as
    /// published with 6.586 has no assetRoot; its files all sit under nye10/). Null when they don't share one.
    /// </summary>
    public static string? SharedTopFolder(IEnumerable<PackageFile> files, JsonObject option, IEnumerable<ManifestHelper> groups)
    {
        var paths = files.Select(f => f.Path)
                         .Concat(MetaIndex.FilesValues(option))
                         .Concat(groups.SelectMany(g => MetaIndex.Options(g.Value)).SelectMany(MetaIndex.FilesValues))
                         .Select(p => p.Replace('\\', '/')).ToList();
        if (paths.Count == 0) return null;
        string? top = null;
        foreach (var p in paths)
        {
            int slash = p.IndexOf('/');
            if (slash <= 0) return null;
            string first = p[..slash];
            if (top == null) top = first;
            else if (!string.Equals(top, first, StringComparison.OrdinalIgnoreCase)) return null;
        }
        return top;
    }

    private static List<ManifestHelper> Helpers(JsonNode? node, string what)
    {
        if (node is not JsonArray a) throw new UpdateException(UpdateProblem.BadManifest, what);
        var list = new List<ManifestHelper>();
        foreach (var h in a)
        {
            if (h is not JsonObject ho || ho["value"] is not JsonObject value || ho["packagedRefs"] is not JsonArray refs
                || MetaNormalizer.Long(ho["index"]) is not long index || index < 0 || index > 1_000_000)
                throw new UpdateException(UpdateProblem.BadManifest, what);
            CheckGroup(value);
            var refList = refs.Select(r => Guid(r, "packagedRefs").ToLowerInvariant()).ToList();
            list.Add(new ManifestHelper((int)index, refList, value));
        }
        return list;
    }

    /// <summary>A group the package brings: Single or Multi, Guid Ids, valid Condition, safe paths in its options.</summary>
    private static void CheckGroup(JsonObject g)
    {
        string type = Text(g["Type"]) ?? "";
        if (type is not ("Single" or "Multi")) throw new UpdateException(UpdateProblem.BadManifest, $"group type {type}");
        Guid(g["Id"], "group Id");
        if (g["Condition"] is { } c && !Conditions.Valid(c)) throw new UpdateException(UpdateProblem.BadManifest, "a Condition");
        if (g["ParentSetting"] is { } ps && ps.GetValueKind() != JsonValueKind.Null) Guid(ps, "ParentSetting");
        if (g["Options"] is not JsonArray opts) throw new UpdateException(UpdateProblem.BadManifest, "group without options");
        foreach (var o in opts)
            if (o is JsonObject oo) CheckOption(oo);
            else throw new UpdateException(UpdateProblem.BadManifest, "an option");
    }

    private static void CheckOption(JsonObject o)
    {
        if (o["Id"] is { } id) Guid(id, "option Id");
        if (o["Files"] is JsonObject files)
            foreach (var (_, v) in files)
                if (Text(v) is not { } s || !ModPaths.SafeRelative(s, upstream: true)) throw new UpdateException(UpdateProblem.UnsafePath);
        if (o["FileSwaps"] is JsonObject swaps)
            foreach (var (k, v) in swaps)
                if (!ModPaths.SafeRelative(k) || Text(v) is not { } s || !ModPaths.SafeRelative(s)) throw new UpdateException(UpdateProblem.UnsafePath);
    }

    private static string Guid(JsonNode? n, string what) =>
        Text(n) is { } s && UpdateFormats.IsGuid(s) ? s : throw new UpdateException(UpdateProblem.BadManifest, what);

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
