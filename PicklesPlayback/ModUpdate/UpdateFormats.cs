using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PicklesPlayback.ModUpdate;

/// <summary><c>pickles-update.json</c> at a mod's root: where its updates are published.</summary>
public sealed record UpdatePointer(string Identifier, string Channel);

public sealed record ChannelEntry(int Seq, string Version, string Manifest, string Sha256, int FileCount, long TotalSize);

public sealed record Channel(string Identifier, string Name, int Latest, IReadOnlyList<ChannelEntry> Releases)
{
    public ChannelEntry? Entry(int seq) => Releases.FirstOrDefault(r => r.Seq == seq);
}

public sealed record ManifestFile(string Path, string Sha256, long Size)
{
    public string Key => ModPaths.Norm(Path);
}

public sealed record Manifest(int Seq, string Version, string Identifier, string Name, string Notes, string MetaSha256, long MetaSize,
                              IReadOnlyList<ManifestFile> Files)
{
    private Dictionary<string, ManifestFile>? byKey;

    public IReadOnlyDictionary<string, ManifestFile> ByKey => byKey ??= Files.ToDictionary(f => f.Key, StringComparer.Ordinal);
}

/// <summary>
/// The update formats Pickles' release tool writes (schema 1, dj-pickles-vfx tools/v6-split/splitlib/release.py). Every
/// parse is capped and strict: anything unexpected throws an <see cref="UpdateException"/> and nothing is used.
/// </summary>
public static partial class UpdateFormats
{
    public const int Schema = 1;
    public const string PointerFile = "pickles-update.json";

    /// <summary>Mods Cue-cumber knows the update channel of, by their meta.json Identifier: they update with no setup.
    /// A pointer file in the mod, or a link pasted in Settings, still wins.</summary>
    public static readonly IReadOnlyDictionary<string, string> BuiltInChannels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["0ef099cb-c38e-5fca-afa5-7d4e0f584fcf"] = "https://pickledj.download/v6/update/channel.json",   // DJ Pickles Base DJ Mod for All (V6)
    };
    public const int MaxPointerBytes = 64 * 1024;
    public const int MaxChannelBytes = 1024 * 1024;
    public const int MaxManifestBytes = 16 * 1024 * 1024;
    public const int MaxNotes = 4000;
    public const int MaxFiles = 200_000;
    public const long MaxFileSize = 4L * 1024 * 1024 * 1024;

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]   // $ would let a trailing newline through
    private static partial Regex ShaPattern();

    [GeneratedRegex(@"^releases/[0-9]{1,9}\.json$")]
    private static partial Regex ManifestRef();

    [GeneratedRegex(@"^[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$")]
    private static partial Regex Guid();

    public static bool IsSha(string? s) => s != null && ShaPattern().IsMatch(s);

    public static bool IsGuid(string? s) => s != null && Guid().IsMatch(s);

    public static string Sha256(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>The object's path under the update root.</summary>
    public static string ObjectRef(string sha) => $"objects/{sha[..2]}/{sha}";

    public static UpdatePointer ParsePointer(byte[] data)
    {
        var root = Parse(data, MaxPointerBytes, UpdateProblem.NotAChannel);
        RequireSchema(root, UpdateProblem.NotAChannel);
        string identifier = Str(root, "identifier", UpdateProblem.NotAChannel);
        string channel = Str(root, "channel", UpdateProblem.NotAChannel);
        if (!Guid().IsMatch(identifier) || !IsChannelUrl(channel)) throw new UpdateException(UpdateProblem.NotAChannel);
        return new UpdatePointer(identifier, channel);
    }

    /// <summary>An https URL ending in /channel.json.</summary>
    public static bool IsChannelUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo)
        && u.AbsolutePath.EndsWith("/channel.json", StringComparison.Ordinal) && string.IsNullOrEmpty(u.Query) && string.IsNullOrEmpty(u.Fragment);

    public static Channel ParseChannel(byte[] data)
    {
        var root = Parse(data, MaxChannelBytes, UpdateProblem.NotAChannel);
        RequireSchema(root, UpdateProblem.NotAChannel);
        string identifier = Str(root, "identifier", UpdateProblem.NotAChannel);
        if (!Guid().IsMatch(identifier)) throw new UpdateException(UpdateProblem.NotAChannel);
        int latest = Int(root, "latest", UpdateProblem.NotAChannel);
        if (!root.TryGetProperty("releases", out var rel) || rel.ValueKind != JsonValueKind.Array) throw new UpdateException(UpdateProblem.NotAChannel);
        var releases = new List<ChannelEntry>();
        foreach (var r in rel.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) throw new UpdateException(UpdateProblem.NotAChannel);
            var e = new ChannelEntry(Int(r, "seq", UpdateProblem.NotAChannel), Str(r, "version", UpdateProblem.NotAChannel, true),
                                     Str(r, "manifest", UpdateProblem.NotAChannel), Str(r, "sha256", UpdateProblem.NotAChannel),
                                     Int(r, "fileCount", UpdateProblem.NotAChannel), Long(r, "totalSize", UpdateProblem.NotAChannel));
            if (e.Seq < 1 || !ManifestRef().IsMatch(e.Manifest) || !IsSha(e.Sha256) || releases.Any(x => x.Seq == e.Seq))
                throw new UpdateException(UpdateProblem.NotAChannel);
            releases.Add(e);
        }
        if (latest < 1 || releases.All(r => r.Seq != latest)) throw new UpdateException(UpdateProblem.NotAChannel);
        string name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "";
        return new Channel(identifier, name, latest, releases.OrderBy(r => r.Seq).ToList());
    }

    /// <summary>A manifest whose bytes hash to the channel entry's sha256.</summary>
    public static Manifest ParseManifest(byte[] data, ChannelEntry entry, string identifier)
    {
        if (data.Length > MaxManifestBytes) throw new UpdateException(UpdateProblem.BadManifest);
        if (Sha256(data) != entry.Sha256) throw new UpdateException(UpdateProblem.BadManifest, "manifest sha256 differs from the channel's");
        var root = Parse(data, MaxManifestBytes, UpdateProblem.BadManifest);
        RequireSchema(root, UpdateProblem.BadManifest);
        const UpdateProblem bad = UpdateProblem.BadManifest;
        int seq = Int(root, "seq", bad);
        string ident = Str(root, "identifier", bad);
        if (seq != entry.Seq) throw new UpdateException(bad);
        if (!string.Equals(ident, identifier, StringComparison.OrdinalIgnoreCase)) throw new UpdateException(UpdateProblem.WrongMod);
        if (!root.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object) throw new UpdateException(bad);
        string metaSha = Str(meta, "sha256", bad);
        long metaSize = Long(meta, "size", bad);
        if (!IsSha(metaSha) || metaSize is < 1 or > MaxManifestBytes) throw new UpdateException(bad);
        if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() > MaxFiles)
            throw new UpdateException(bad);
        var list = new List<ManifestFile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in files.EnumerateArray())
        {
            if (f.ValueKind != JsonValueKind.Object) throw new UpdateException(bad);
            var mf = new ManifestFile(Str(f, "path", bad), Str(f, "sha256", bad), Long(f, "size", bad));
            if (!ModPaths.SafeRelative(mf.Path, upstream: true)) throw new UpdateException(UpdateProblem.UnsafePath);
            if (string.Equals(mf.Key, "meta.json", StringComparison.Ordinal))
                throw new UpdateException(bad);
            if (!IsSha(mf.Sha256) || mf.Size is < 0 or > MaxFileSize || !seen.Add(mf.Key)) throw new UpdateException(bad);
            list.Add(mf);
        }
        string notes = root.TryGetProperty("notes", out var nt) && nt.ValueKind == JsonValueKind.String ? nt.GetString()! : "";
        if (notes.Length > MaxNotes) notes = notes[..MaxNotes];
        return new Manifest(seq, Str(root, "version", bad, true), ident, Str(root, "name", bad, true), notes, metaSha, metaSize, list);
    }

    /// <summary>The Identifier near the top of a meta.json (Penumbra writes it before Groups), or null.</summary>
    public static string? IdentifierFromHead(ReadOnlySpan<byte> head)
    {
        var text = Encoding.UTF8.GetString(head);
        var m = Regex.Match(text, "\"Identifier\"\\s*:\\s*\"([0-9a-fA-F-]{36})\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static JsonElement Parse(byte[] data, int max, UpdateProblem problem)
    {
        if (data.Length > max) throw new UpdateException(problem);
        try
        {
            var span = data.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
            using var doc = JsonDocument.Parse(span.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new UpdateException(problem);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { throw new UpdateException(problem); }
    }

    private static void RequireSchema(JsonElement root, UpdateProblem problem)
    {
        if (Int(root, "schema", problem) != Schema) throw new UpdateException(problem);
    }

    private static string Str(JsonElement e, string name, UpdateProblem problem, bool allowEmpty = false)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) throw new UpdateException(problem);
        var s = v.GetString()!;
        if (!allowEmpty && s.Length == 0) throw new UpdateException(problem);
        return s;
    }

    private static int Int(JsonElement e, string name, UpdateProblem problem) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : throw new UpdateException(problem);

    private static long Long(JsonElement e, string name, UpdateProblem problem) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long i) ? i : throw new UpdateException(problem);
}
