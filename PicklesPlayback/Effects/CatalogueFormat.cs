using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

public enum EffectSection { Pickles, Event, Untested }

/// <summary>A preview still: its path under the catalogue root, and its sha256 when the catalogue gives one.</summary>
public sealed record PreviewImage(string Path, string? Sha256, long? Size);

/// <summary>A preview clip: a JPEG sprite sheet of <see cref="Frames"/> frames in <see cref="Columns"/> columns.</summary>
public sealed record PreviewClip(string Path, string Sha256, long Size, int FrameWidth, int FrameHeight, int Frames, int Columns, int Fps);

/// <summary>One catalogue entry: a single menu option of the DJ mod, or an event jar, packaged on its own.</summary>
public sealed record CatalogueEffect(string OptionId, string OptionName, string GroupId, string GroupName, int OptionIndex, string ContentHash,
                                     long TotalSize, string Creator, string Package, string PackageSha256, long PackageSize,
                                     PreviewImage? Still, PreviewClip? Clip, string Description, string SearchText, string? GamePath,
                                     EffectSection Section)
{
    public bool IsJar => Section == EffectSection.Event;

    /// <summary>
    /// A game effect: one option in a menu, a swap to the game's own .avfx, no files and no helpers. It doesn't depend on the
    /// DJ mod's release, so an effect list for another release may still add it (the manifest is checked again once read).
    /// </summary>
    public bool AnyRelease => Section == EffectSection.Untested && TotalSize == 0;

    /// <summary>The sibling manifest's path: the package's, with .json for .zip.</summary>
    public string ManifestPath => Package[..^4] + ".json";
}

/// <summary>Pickles' effect catalogue: the release it was split from and its effects.</summary>
public sealed record Catalogue(string Version, string Identifier, IReadOnlyList<CatalogueEffect> Effects, int Skipped)
{
    private Dictionary<string, CatalogueEffect>? byId;

    public CatalogueEffect? Find(string optionId) =>
        (byId ??= Effects.GroupBy(e => e.OptionId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase))
        .GetValueOrDefault(optionId);
}

/// <summary>
/// Parses <c>catalogue.json</c> (schema 1, kind pickles-v6-catalogue; dj-pickles-vfx splitlib). The top level must be
/// right or nothing is used; a single bad entry is skipped and counted. Every path is checked against the shape Pickles
/// publishes, so the catalogue can't point a download anywhere else on the site.
/// </summary>
public static partial class CatalogueFormat
{
    public const string Kind = "pickles-v6-catalogue";
    /// <summary>Pickles' V6 site: the catalogue, packages and previews are all under it.</summary>
    public const string Site = "https://pickledj.download/v6/";
    public const int MaxBytes = 32 * 1024 * 1024;
    public const long MaxPackageBytes = 256L * 1024 * 1024;
    public const long MaxJarPackageBytes = 1024L * 1024 * 1024;
    public const long MaxClipBytes = 16L * 1024 * 1024;
    public const long MaxStillBytes = 4L * 1024 * 1024;
    public const string PicklesCreator = "Pickles";
    public const string DancesGroup = "V5 Dances";

    /// <summary>The event jar menu (<c>v6 Event Packages</c> in NYE V1.5, <c>v6 Event Jars</c> in the framework base). Found by Id only.</summary>
    public const string JarMenuGroupId = "aaec8402-e058-5a26-99e3-4704737cbd8e";

    /// <summary><c>v6 Event Size</c>: a framework modifier every jar's helpers read. Pickles keeps the Id across releases.</summary>
    public const string EventSizeGroupId = "f1fda95e-ce92-5da3-9e20-5a7bb804c003";

    /// <summary><c>v6 Event Booth</c>: a framework modifier every jar's helpers read. Pickles keeps the Id across releases.</summary>
    public const string EventBoothGroupId = "d4cd9dc2-35bd-5e19-a2c8-ec285e172029";

    /// <summary>Menus whose effects change textures only (no .avfx anywhere in their option or helpers, checked on 6.586):
    /// nothing in them can be played on its own, so they can't be tried. By group Id.</summary>
    public static readonly IReadOnlySet<string> TextureOnlyMenuIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "d3e8ac18-8f93-542a-ada9-fc37e85a8533",   // V5 Fog Machine Color
        "7f508d5d-001e-5c43-8058-fb14c0c0646d",   // v6 DJ Textures
        "2f7d5e56-4195-5a98-a962-dfe6fd70084e",   // v6 Table & Speaker Color
        "1f508dec-8be9-5abf-b971-39320f73a6f8",   // v6 Custom Screen
        "dcf9dbc6-8845-575b-b54a-8c24f2bf0081",   // v6 Stand Lighting
    };

    /// <summary>The event framework's own menus (tools/v6-split/EVENT_FRAMEWORK.md): never given a jar gate, so picking a
    /// size or booth on a cue never turns a jar on.</summary>
    public static readonly IReadOnlySet<Guid> FrameworkGroupIds = new HashSet<Guid>
    {
        Guid.Parse(JarMenuGroupId), Guid.Parse(EventSizeGroupId), Guid.Parse(EventBoothGroupId),
    };

    [GeneratedRegex(@"^packages/[A-Za-z0-9._-]{1,40}/([0-9a-fA-F-]{36})\.zip$")]
    private static partial Regex PackagePattern();

    [GeneratedRegex(@"^previews/files/([0-9a-fA-F-]{36})/[0-9a-f]{16}\.(still|clip)\.jpg$")]
    private static partial Regex PreviewPattern();

    public static Catalogue Parse(byte[] data)
    {
        if (data.Length > MaxBytes) throw new UpdateException(UpdateProblem.BadManifest, "catalogue too large");
        JsonDocument doc;
        try
        {
            var span = data.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
            doc = JsonDocument.Parse(span.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException) { throw new UpdateException(UpdateProblem.BadManifest, "catalogue is not JSON"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number || schema.GetInt32() != 1
                || Str(root, "kind") != Kind)
                throw new UpdateException(UpdateProblem.BadManifest, "not a schema 1 catalogue");
            string version = Str(root, "version") ?? throw new UpdateException(UpdateProblem.BadManifest, "catalogue has no version");
            string identifier = root.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Object ? Str(src, "identifier") ?? "" : "";
            if (!root.TryGetProperty("effects", out var effects) || effects.ValueKind != JsonValueKind.Array)
                throw new UpdateException(UpdateProblem.BadManifest, "catalogue has no effects");
            var list = new List<CatalogueEffect>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int skipped = 0;
            foreach (var e in effects.EnumerateArray())
            {
                var parsed = Entry(e);
                if (parsed == null) { skipped++; continue; }
                if (parsed.GroupName == DancesGroup) continue;   // the dances stay out
                if (!seen.Add(parsed.OptionId)) { skipped++; continue; }
                list.Add(parsed);
            }
            return new Catalogue(version, identifier, list, skipped);
        }
    }

    private static CatalogueEffect? Entry(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        string? optionId = Str(e, "optionId"), groupId = Str(e, "groupId"), optionName = Str(e, "optionName"), groupName = Str(e, "groupName");
        string? contentHash = Str(e, "contentHash"), package = Str(e, "package"), packageSha = Str(e, "packageSha256");
        if (!UpdateFormats.IsGuid(optionId) || !UpdateFormats.IsGuid(groupId) || optionName == null || groupName == null) return null;
        if (!UpdateFormats.IsSha(contentHash) || !UpdateFormats.IsSha(packageSha) || package == null) return null;
        var pm = PackagePattern().Match(package);
        if (!pm.Success) return null;   // the file needn't be named after the option: Jar 1's isn't
        if (Long(e, "optionIndex") is not long index || index < 0 || index > 100_000) return null;
        if (Long(e, "packageSize") is not long packageSize || packageSize < 1) return null;
        long totalSize = Long(e, "totalSize") ?? 0;
        string creator = Str(e, "creator") ?? "";

        EffectSection section;
        if (e.TryGetProperty("kind", out var kind) && kind.ValueKind != JsonValueKind.Null)
        {
            if (kind.ValueKind != JsonValueKind.String || kind.GetString() != "event") return null;   // an unknown kind: skipped
            if (!string.Equals(groupId, JarMenuGroupId, StringComparison.OrdinalIgnoreCase)) return null;
            section = EffectSection.Event;
        }
        else section = creator == PicklesCreator ? EffectSection.Pickles : EffectSection.Untested;
        if (packageSize > (section == EffectSection.Event ? MaxJarPackageBytes : MaxPackageBytes)) return null;

        PreviewImage? still = null;
        if (e.TryGetProperty("still", out var s))
        {
            if (s.ValueKind == JsonValueKind.String) still = Preview(s.GetString(), optionId!, "still") ? new PreviewImage(s.GetString()!, null, null) : null;
            else if (s.ValueKind == JsonValueKind.Object)
            {
                string? p = Str(s, "path"), sha = Str(s, "sha256");
                long? size = Long(s, "size");
                if (Preview(p, optionId!, "still") && (sha == null || UpdateFormats.IsSha(sha)) && size is null or (> 0 and <= MaxStillBytes))
                    still = new PreviewImage(p!, sha, size);
            }
        }
        PreviewClip? clip = null;
        if (e.TryGetProperty("clip", out var c) && c.ValueKind == JsonValueKind.Object)
        {
            string? p = Str(c, "path"), sha = Str(c, "sha256");
            long? size = Long(c, "size"), fw = Long(c, "frameWidth"), fh = Long(c, "frameHeight"), frames = Long(c, "frames"),
                  columns = Long(c, "columns"), fps = Long(c, "fps");
            if (Preview(p, optionId!, "clip") && UpdateFormats.IsSha(sha) && Str(c, "format") == "jpeg-sprite-sheet"
                && size is > 0 and <= MaxClipBytes && fw is > 0 and <= 4096 && fh is > 0 and <= 4096 && frames is >= 1 and <= 1024
                && columns is >= 1 and <= 1024 && fps is >= 1 and <= 30)
                clip = new PreviewClip(p!, sha!, size.Value, (int)fw.Value, (int)fh.Value, (int)frames.Value, (int)columns.Value, (int)fps.Value);
        }
        string description = Str(e, "description") ?? "";
        string search = Str(e, "searchText") ?? "";
        if (search.Length == 0) search = $"{optionName} {groupName} {description}";
        return new CatalogueEffect(optionId!.ToLowerInvariant(), Clip(optionName, 200), groupId!.ToLowerInvariant(), Clip(groupName, 200), (int)index,
                                   contentHash!, totalSize, Clip(creator, 100), package, packageSha!, packageSize, still, clip,
                                   Clip(description, 1000), Clip(search, 2000).ToLowerInvariant(), Str(e, "gamePath"), section);
    }

    private static bool Preview(string? path, string optionId, string what)
    {
        if (path == null) return false;
        var m = PreviewPattern().Match(path);
        return m.Success && m.Groups[2].Value == what && string.Equals(m.Groups[1].Value, optionId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Plain text for ImGui: control characters out, capped.</summary>
    private static string Clip(string s, int max)
    {
        var chars = s.Where(ch => !char.IsControl(ch)).Take(max).ToArray();
        return new string(chars);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : null;
}
