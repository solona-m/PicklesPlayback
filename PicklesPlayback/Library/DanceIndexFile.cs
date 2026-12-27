using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PicklesPlayback.Library;

/// <summary>Where the dance index is kept between sessions.</summary>
internal interface IDanceIndexFile
{
    /// <summary>The saved index, or null when there is none or it can't be used. Never throws.</summary>
    DanceIndex? Load();

    /// <summary>Writes the index. May throw an IO error.</summary>
    void Save(DanceIndex index);
}

/// <summary>Keeps nothing: every session starts empty (tests, and the controller's default).</summary>
internal sealed class NullDanceIndexFile : IDanceIndexFile
{
    public DanceIndex? Load() => null;
    public void Save(DanceIndex index) { }
}

/// <summary>
/// The index as JSON in the plugin's config folder (dance-index.json). The file is untrusted on load: size and depth
/// capped, a wrong version or a parse error means none, an entry over the caps is dropped (and read again). Saved as
/// a temp file, then moved over the old one, so it is never half-written.
/// </summary>
internal sealed class DanceIndexFile(string path) : IDanceIndexFile
{
    public const int Version = 2;   // 2: selectors that only share dance routes are VFX, so a version 1 index is rebuilt
    public const long MaxBytes = 16L * 1024 * 1024;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        MaxDepth = 64,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string Path => path;

    public DanceIndex? Load()
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes) return null;
            ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
            if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
            var data = JsonSerializer.Deserialize<FileData>(bytes, ReadOptions);
            if (data == null || data.Version != Version || data.Mods == null) return null;
            var mods = new List<IndexedMod>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in data.Mods)
                if (ToMod(m) is { } mod && DanceIndex.WithinLimits(mod) && seen.Add(mod.Directory)) mods.Add(mod);
            return new DanceIndex(data.Root, mods);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException
                                      or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Save(DanceIndex index)
    {
        var data = new FileData
        {
            Version = Version,
            Root = index.Root,
            Mods = index.Mods.Where(DanceIndex.WithinLimits).Select(m => (ModData?)new ModData
            {
                Dir = m.Directory,
                Name = m.Name,
                Stamp = new StampData
                {
                    DirTicks = m.Stamp.DirTicks, MetaTicks = m.Stamp.MetaTicks, MetaLength = m.Stamp.MetaLength, GroupFiles = m.Stamp.GroupFiles,
                    GroupTicks = m.Stamp.GroupTicks, GroupLength = m.Stamp.GroupLength, GroupNamesHash = m.Stamp.GroupNamesHash,
                },
                Groups = m.Groups.Select(g => (GroupData?)new GroupData { Name = g.Name, Multi = g.Type == GroupType.Multi, HasOff = g.HasOff, Options = g.Options.ToList() }).ToList(),
            }).ToList(),
        };
        string? dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(data));
        File.Move(temp, path, overwrite: true);
    }

    private static IndexedMod? ToMod(ModData? m)
    {
        if (m == null || string.IsNullOrEmpty(m.Dir) || m.Name == null || m.Stamp == null || m.Groups == null) return null;
        var groups = new List<IndexedDanceGroup>();
        foreach (var g in m.Groups)
        {
            if (g == null || string.IsNullOrEmpty(g.Name) || g.Options == null || g.Options.Any(o => o == null)) return null;
            groups.Add(new IndexedDanceGroup(g.Name, g.Multi ? GroupType.Multi : GroupType.Single, g.HasOff, g.Options));
        }
        var s = m.Stamp;
        return new IndexedMod(m.Dir, m.Name, new ModStamp(s.DirTicks, s.MetaTicks, s.MetaLength, s.GroupFiles, s.GroupTicks, s.GroupLength, s.GroupNamesHash), groups);
    }

    private sealed class FileData
    {
        public int Version { get; set; }
        public string? Root { get; set; }
        public List<ModData?>? Mods { get; set; }
    }

    private sealed class ModData
    {
        public string? Dir { get; set; }
        public string? Name { get; set; }
        public StampData? Stamp { get; set; }
        public List<GroupData?>? Groups { get; set; }
    }

    private sealed class StampData
    {
        public long DirTicks { get; set; }
        public long MetaTicks { get; set; }
        public long MetaLength { get; set; }
        public int GroupFiles { get; set; }
        public long GroupTicks { get; set; }
        public long GroupLength { get; set; }
        public ulong GroupNamesHash { get; set; }
    }

    private sealed class GroupData
    {
        public string? Name { get; set; }
        public bool Multi { get; set; }
        public bool HasOff { get; set; }
        public List<string>? Options { get; set; }
    }
}
