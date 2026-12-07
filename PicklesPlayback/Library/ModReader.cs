using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Library;

internal sealed record ModReadResult(string ModDirectory, string ModName, bool Found, IReadOnlyList<SongGroup> Groups,
                                     IReadOnlyList<string> Problems)
{
    public bool HasSongs => Groups.Any(g => g.Options.Any(o => o.IsSong));
}

/// <summary>
/// Reads a Penumbra mod's groups from disk: v4 keeps them in meta.json's Groups, v3 in group_*.json files. Files are
/// untrusted: size-capped, depth-limited, and any bad file is skipped and counted. Only Single groups are kept.
/// Nothing but cancellation escapes <see cref="Read"/>.
/// </summary>
internal static class ModReader
{
    public const long DefaultMaxFileBytes = 32L * 1024 * 1024;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        MaxDepth = 64,
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static ModReadResult Read(string modRoot, string modDirName, CancellationToken ct, long maxFileBytes = DefaultMaxFileBytes)
    {
        var problems = new List<string>();
        var groups = new List<SongGroup>();
        string modName = modDirName;

        if (!TryResolve(modRoot, modDirName, out string modPath))
        {
            problems.Add($"Mod folder '{LogText.StripPaths(modDirName)}' is outside the Penumbra mod folder.");
            return new ModReadResult(modDirName, modName, false, groups, problems);
        }
        if (!Directory.Exists(modPath))
            return new ModReadResult(modDirName, modName, false, groups, problems);

        ct.ThrowIfCancellationRequested();
        JsonDocument? meta = TryParse(Path.Combine(modPath, "meta.json"), maxFileBytes, problems, "meta.json");
        if (meta == null)
            return new ModReadResult(modDirName, modName, true, groups, problems);

        using (meta)
        {
            var root = meta.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(n.GetString()))
                modName = n.GetString()!;

            if (IsV4(root, modPath))
            {
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Groups", out var g) && g.ValueKind == JsonValueKind.Array)
                {
                    int index = 0;
                    foreach (var group in g.EnumerateArray())
                    {
                        ReadGroup(group, modDirName, groups, problems, $"group {index}");
                        index++;
                    }
                }
            }
            else
            {
                string[] files;
                try { files = Directory.GetFiles(modPath, "group_*.json").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToArray(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    problems.Add("Couldn't list group files: " + LogText.Describe(e));
                    files = Array.Empty<string>();
                }
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    string label = Path.GetFileName(file);
                    using var doc = TryParse(file, maxFileBytes, problems, label);
                    if (doc != null) ReadGroup(doc.RootElement, modDirName, groups, problems, label);
                }
            }
        }
        return new ModReadResult(modDirName, modName, true, groups, problems);
    }

    /// <summary>The mod folder, only when it sits strictly inside the mod root (a sibling like "Penumbradt2" doesn't count).</summary>
    internal static bool TryResolve(string modRoot, string modDirName, out string modPath)
    {
        modPath = "";
        if (string.IsNullOrWhiteSpace(modRoot) || string.IsNullOrWhiteSpace(modDirName)) return false;
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot)) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, modDirName));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length <= root.Length) return false;
            modPath = full;
            return true;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    // FileVersion decides the layout; without a usable one, a Groups/DefaultData key means v4.
    private static bool IsV4(JsonElement root, string modPath)
    {
        if (root.ValueKind != JsonValueKind.Object) return false;
        if (root.TryGetProperty("FileVersion", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int version)
            && version >= 1)
            return version >= 4;
        return root.TryGetProperty("Groups", out _) || root.TryGetProperty("DefaultData", out _);
    }

    private static JsonDocument? TryParse(string path, long maxBytes, List<string> problems, string label)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                problems.Add($"{label} is missing.");
                return null;
            }
            if (info.Length > maxBytes)
            {
                problems.Add($"{label} is too large ({info.Length / 1024} KB).");
                return null;
            }
            byte[] bytes = File.ReadAllBytes(path);
            ReadOnlyMemory<byte> data = bytes;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) data = data[3..];
            return JsonDocument.Parse(data, JsonOptions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            problems.Add($"{label}: {LogText.Describe(e)}");
            return null;
        }
    }

    private static void ReadGroup(JsonElement group, string modDir, List<SongGroup> groups, List<string> problems, string label)
    {
        if (group.ValueKind != JsonValueKind.Object) { problems.Add($"{label} isn't an object."); return; }
        if (!group.TryGetProperty("Name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(nameEl.GetString()))
        {
            problems.Add($"{label} has no name.");
            return;
        }
        string type = group.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        if (!string.Equals(type, "Single", StringComparison.OrdinalIgnoreCase)) return;

        var options = new List<OptionInfo>();
        if (group.TryGetProperty("Options", out var opts))
        {
            if (opts.ValueKind != JsonValueKind.Array) { problems.Add($"{label}: Options isn't a list."); return; }
            foreach (var o in opts.EnumerateArray())
            {
                if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("Name", out var on) || on.ValueKind != JsonValueKind.String)
                    continue;
                var paths = new List<string>();
                if (o.TryGetProperty("Files", out var files) && files.ValueKind == JsonValueKind.Object)
                    foreach (var f in files.EnumerateObject())
                        if (f.Name.EndsWith(".scd", StringComparison.OrdinalIgnoreCase)) paths.Add(f.Name.ToLowerInvariant());
                options.Add(new OptionInfo(on.GetString() ?? "", paths));
            }
        }
        string groupName = nameEl.GetString()!;
        groups.Add(new SongGroup(modDir, groupName, options, SongGroup.FindOff(options)));
    }
}
