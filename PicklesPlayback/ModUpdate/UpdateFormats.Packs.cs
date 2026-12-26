using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace PicklesPlayback.ModUpdate;

/// <summary>One update pack: the gzipped contents of <paramref name="Files"/>, one after another in this order.</summary>
public sealed record UpdatePack(string Sha256, long Size, long RawSize, IReadOnlyList<ManifestFile> Files);

/// <summary>
/// Update packs (docs/design/mod-update.md): an optional index beside a release says which entries of its manifest each
/// pack holds. The verified manifest stays the authority: the index only points into it.
/// </summary>
public static partial class UpdateFormats
{
    public const string PackKind = "pickles-update-packs", PackCodec = "gzip-concat-v1";
    public const int MaxPackIndexBytes = 1024 * 1024;
    public const long MaxPackBytes = 65L << 20, MaxPackRawBytes = 64L << 20;

    public static string PackIndexRef(int seq) => $"packs/{seq}/index.json";

    public static string PackRef(int seq, string sha) => $"packs/{seq}/{sha}.pack.gz";

    /// <summary>
    /// The packs of <paramref name="target"/>, or <see cref="UpdateProblem.BadManifest"/> when anything at all is off: a
    /// header that doesn't match the channel, a range outside the manifest, or content listed twice in the whole index.
    /// </summary>
    public static IReadOnlyList<UpdatePack> ParsePacks(byte[] data, Channel channel, Manifest target)
    {
        const UpdateProblem bad = UpdateProblem.BadManifest;
        var root = Parse(data, MaxPackIndexBytes, bad);
        RequireSchema(root, bad);
        int from = Int(root, "fromSeq", bad);
        if (Str(root, "kind", bad) != PackKind || Str(root, "codec", bad) != PackCodec
            || !string.Equals(Str(root, "identifier", bad), channel.Identifier, StringComparison.OrdinalIgnoreCase)
            || Int(root, "seq", bad) != target.Seq || Str(root, "version", bad, true) != target.Version
            || Str(root, "manifestSha256", bad) != channel.Entry(target.Seq)?.Sha256
            || from >= target.Seq || Str(root, "fromManifestSha256", bad) != channel.Entry(from)?.Sha256)
            throw new UpdateException(bad);
        var packs = new List<UpdatePack>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in Items(root, "packs"))
        {
            if (p.ValueKind != JsonValueKind.Object) throw new UpdateException(bad);
            string sha = Str(p, "sha256", bad);
            long size = Long(p, "size", bad), rawSize = Long(p, "rawSize", bad), sum = 0;
            if (!IsSha(sha) || size is < 1 or > MaxPackBytes || rawSize is < 1 or > MaxPackRawBytes) throw new UpdateException(bad);
            var files = new List<ManifestFile>();
            foreach (var (start, count) in Items(p, "ranges").Select(r => Range(r, target.Files.Count)))
                for (int i = start; i < start + count; i++)
                {
                    var f = target.Files[i];
                    sum = checked(sum + f.Size);
                    if (sum > rawSize || !listed.Add(f.Sha256)) throw new UpdateException(bad);
                    files.Add(f);
                }
            if (files.Count == 0 || files.Count != Int(p, "count", bad) || sum != rawSize) throw new UpdateException(bad);
            packs.Add(new UpdatePack(sha, size, rawSize, files));
        }
        return packs;
    }

    private static JsonElement.ArrayEnumerator Items(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : throw new UpdateException(UpdateProblem.BadManifest);

    /// <summary>[start, count] inside a list of <paramref name="length"/>, checked without adding the two.</summary>
    private static (int Start, int Count) Range(JsonElement r, int length)
    {
        if (r.ValueKind == JsonValueKind.Array && r.GetArrayLength() == 2
            && r[0].ValueKind == JsonValueKind.Number && r[0].TryGetInt32(out int start)
            && r[1].ValueKind == JsonValueKind.Number && r[1].TryGetInt32(out int count)
            && start >= 0 && start < length && count >= 1 && count <= length - start)
            return (start, count);
        throw new UpdateException(UpdateProblem.BadManifest);
    }
}
