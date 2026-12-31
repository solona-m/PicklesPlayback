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
    public bool HasSongs => Groups.Any(g => g.Type == GroupType.Single && g.Options.Any(o => o.IsSong));

    /// <summary>A group that could be a dance or VFX group: not a Layout route, no songs, two or more options, dance or VFX files.</summary>
    public static bool IsCueGroup(SongGroup g) =>
        !g.Route && g.Options.Count >= 2 && !g.Options.Any(o => (o.Kinds & FileKinds.Song) != 0)
        && g.Options.Any(o => (o.Kinds & (FileKinds.Dance | FileKinds.Vfx)) != 0);

    public int CueGroupCount => Groups.Count(IsCueGroup);

    /// <summary>How many dances and VFX the mod offers: options with dance or VFX files in its cue groups (one with both counts once).</summary>
    public int CueOptionCount => Groups.Where(IsCueGroup).Sum(g => g.Options.Count(o => (o.Kinds & (FileKinds.Dance | FileKinds.Vfx)) != 0));
    public bool HasCueGroups => CueGroupCount > 0;

    /// <summary>Each group's default options, by name in any case. A name used twice is left out: Penumbra only finds the first.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> GroupDefaults()
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var twice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in Groups)
            if (g.DefaultOptions == null || !map.TryAdd(g.Name, g.DefaultOptions)) twice.Add(g.Name);
        foreach (var name in twice) map.Remove(name);
        return map;
    }
}

/// <summary>
/// Reads a Penumbra mod's groups from disk: v4 keeps them in meta.json's Groups, v3 in group_*.json files. Files are
/// untrusted: size-capped, depth-limited, and any bad file is skipped and counted. Single and Multi groups are kept
/// (songs come from Single groups only; Multi ones can hold dances and VFX). Ids, Layout and Condition are read too, so
/// <see cref="ModConditions.Attribute"/> can credit a Layout mod's hidden route groups to the options that select them.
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
        var links = new List<GroupLinks>();
        bool skippedGroups = false;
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
                        if (!ReadGroup(group, modDirName, groups, links, problems, $"group {index}")) skippedGroups = true;
                        index++;
                    }
                }
            }
            else
            {
                string[] files;
                try { files = Directory.GetFiles(modPath, "group_*.json").Where(f => !ModUpdate.ModPaths.IsStaged(f)).OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToArray(); }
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
                    // A file or group that couldn't be read may have been a route or gate (ModConditions.Attribute).
                    if (doc == null || !ReadGroup(doc.RootElement, modDirName, groups, links, problems, label)) skippedGroups = true;
                }
            }
        }
        groups = ModConditions.Attribute(groups, links, problems, skippedGroups);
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

    /// <summary>False when the group couldn't be read at all (a problem is added); a type this plugin skips is true.</summary>
    private static bool ReadGroup(JsonElement group, string modDir, List<SongGroup> groups, List<GroupLinks> links, List<string> problems,
                                  string label)
    {
        if (group.ValueKind != JsonValueKind.Object) { problems.Add($"{label} isn't an object."); return false; }
        if (!group.TryGetProperty("Name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(nameEl.GetString()))
        {
            problems.Add($"{label} has no name.");
            return false;
        }
        string type = group.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        GroupType kind;
        if (string.Equals(type, "Single", StringComparison.OrdinalIgnoreCase)) kind = GroupType.Single;
        else if (string.Equals(type, "Multi", StringComparison.OrdinalIgnoreCase)) kind = GroupType.Multi;
        else
        {
            // Combining, Imc and anything newer: not songs, dances or VFX this plugin can set, but their conditions still gate.
            if ((group.TryGetProperty("Options", out var other) && other.ValueKind == JsonValueKind.Array) || group.TryGetProperty("Condition", out _))
            {
                var otherLinks = new List<OptionLinks>();
                if (other.ValueKind == JsonValueKind.Array)
                    foreach (var o in other.EnumerateArray())
                        if (o.ValueKind == JsonValueKind.Object) otherLinks.Add(new OptionLinks(ModConditions.IdOf(o), ModConditions.Read(o)));
                links.Add(new GroupLinks(null, false, ModConditions.Read(group), otherLinks,
                                         Manipulates: !string.Equals(type, "Combining", StringComparison.OrdinalIgnoreCase),
                                         Id: ModConditions.IdOf(group)));
            }
            return true;
        }

        var options = new List<OptionInfo>();
        var optionLinks = new List<OptionLinks>();
        if (group.TryGetProperty("Options", out var opts))
        {
            if (opts.ValueKind != JsonValueKind.Array) { problems.Add($"{label}: Options isn't a list."); return false; }
            foreach (var o in opts.EnumerateArray())
            {
                if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("Name", out var on) || on.ValueKind != JsonValueKind.String)
                    continue;
                options.Add(ReadOption(o, on.GetString() ?? ""));
                optionLinks.Add(new OptionLinks(ModConditions.IdOf(o), ModConditions.Read(o)));
            }
        }
        string groupName = nameEl.GetString()!;
        var defaults = DefaultsOf(group, kind, options);
        var condition = ModConditions.Read(group);
        // A route: hidden while its condition is false, one option that is always selected, so only the condition decides.
        bool route = kind == GroupType.Single && options.Count <= 1 && condition != null
                     && group.TryGetProperty("Condition", out var ce) && ce.ValueKind == JsonValueKind.Object && ModConditions.IsHidden(group);
        links.Add(new GroupLinks(groups.Count, route, condition, optionLinks, Id: ModConditions.IdOf(group)));
        groups.Add(new SongGroup(modDir, groupName, options, SongGroup.FindOff(options), kind, defaults, route));
        return true;
    }

    /// <summary>The most dance paths kept per option (conflict checks only need a few).</summary>
    public const int MaxDancePaths = 256;

    // Files and FileSwaps keys are game paths: .scd are songs (GamePaths), .pap/.tmb dances, .avfx/.atex/.atch VFX.
    private static OptionInfo ReadOption(JsonElement o, string name)
    {
        var songs = new List<string>();
        Dictionary<string, string>? songFiles = null;
        Dictionary<string, string>? songKeys = null;   // lower-cased game path → the original key kept
        var dances = new List<string>();
        Dictionary<string, string>? danceFiles = null, danceKeys = null;
        var kinds = FileKinds.None;
        bool hasFiles = false;
        foreach (var key in new[] { "Files", "FileSwaps" })
        {
            if (!o.TryGetProperty(key, out var map) || map.ValueKind != JsonValueKind.Object) continue;
            foreach (var f in map.EnumerateObject())
            {
                hasFiles = true;
                string path = f.Name;
                if (path.EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
                {
                    kinds |= FileKinds.Song;
                    if (key == "Files")   // songs come from Files only, as before
                    {
                        songs.Add(path.ToLowerInvariant());
                        KeepSource(ref songFiles, ref songKeys, path, f.Value);
                    }
                }
                else if (path.EndsWith(".pap", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tmb", StringComparison.OrdinalIgnoreCase))
                {
                    kinds |= FileKinds.Dance;
                    if (dances.Count < MaxDancePaths)
                    {
                        dances.Add(path.ToLowerInvariant());
                        if (key == "Files") KeepSource(ref danceFiles, ref danceKeys, path, f.Value);
                    }
                }
                else if (path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".atex", StringComparison.OrdinalIgnoreCase))
                    kinds |= FileKinds.Vfx;
                else if (path.EndsWith(".atch", StringComparison.OrdinalIgnoreCase))
                    kinds |= FileKinds.Vfx | FileKinds.Attach;
                else kinds |= FileKinds.Other;
            }
        }
        bool manipulations = o.TryGetProperty("Manipulations", out var manips) && manips.ValueKind == JsonValueKind.Array && manips.GetArrayLength() > 0;
        if (manipulations) hasFiles = true;
        return new OptionInfo(name, songs, kinds, dances, hasFiles, songFiles, manipulations) { DanceFiles = danceFiles };
    }

    // Keys that differ only in case lower-case to one game path: the ordinally first original key wins, whatever the
    // JSON order (docs/design/waveform.md, "Which file").
    private static void KeepSource(ref Dictionary<string, string>? files, ref Dictionary<string, string>? keys, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } source) return;
        string lower = path.ToLowerInvariant();
        files ??= new Dictionary<string, string>(StringComparer.Ordinal);
        keys ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (keys.TryGetValue(lower, out string? kept) && string.CompareOrdinal(path, kept) >= 0) return;
        files[lower] = source;
        keys[lower] = path;
    }

    // DefaultSettings: a Single group's option index (anything else is the first option), a Multi group's bit mask
    // (bits past the options are ignored; anything unreadable is none). What Penumbra selects when no setting names it.
    private static IReadOnlyList<string> DefaultsOf(JsonElement group, GroupType kind, List<OptionInfo> options)
    {
        group.TryGetProperty("DefaultSettings", out var d);
        if (kind == GroupType.Single)
        {
            if (options.Count == 0) return Array.Empty<string>();
            int index = d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out int i) && i >= 0 && i < options.Count ? i : 0;
            return new[] { options[index].Name };
        }
        if (d.ValueKind != JsonValueKind.Number || !d.TryGetUInt64(out ulong mask)) return Array.Empty<string>();
        var picked = new List<string>();
        for (int b = 0; b < options.Count && b < 64; b++)
            if ((mask & (1UL << b)) != 0) picked.Add(options[b].Name);
        return picked;
    }
}
