using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PicklesPlayback.Library;

/// <summary>One dance: an option of a dance group of a mod (docs/design/installed-dances.md).</summary>
internal readonly record struct DanceKey(string Mod, string Group, string Option);

/// <summary>
/// What a mod's read depends on: the folder's last write, meta.json's length and last write, and the v3 group files
/// (count, total length, newest write, and a hash of their sorted names). Equal stamps mean an unchanged read.
/// </summary>
internal readonly record struct ModStamp(long DirTicks, long MetaTicks, long MetaLength, int GroupFiles, long GroupTicks, long GroupLength,
                                         ulong GroupNamesHash)
{
    /// <summary>The stamp of a mod folder; null when it is missing, outside the root, or can't be read.</summary>
    public static ModStamp? Of(string modRoot, string dir)
    {
        if (!ModReader.TryResolve(modRoot, dir, out string path)) return null;
        try
        {
            var d = new DirectoryInfo(path);
            if (!d.Exists) return null;
            var meta = new FileInfo(Path.Combine(path, "meta.json"));
            long metaTicks = meta.Exists ? meta.LastWriteTimeUtc.Ticks : -1, metaLength = meta.Exists ? meta.Length : -1;
            var groups = d.GetFiles("group_*.json").Where(f => !ModUpdate.ModPaths.IsStaged(f.Name)).ToList();
            long ticks = 0, length = 0;
            foreach (var f in groups)
            {
                ticks = Math.Max(ticks, f.LastWriteTimeUtc.Ticks);
                length += f.Length;
            }
            return new ModStamp(d.LastWriteTimeUtc.Ticks, metaTicks, metaLength, groups.Count, ticks, length,
                                NamesHash(groups.Select(f => f.Name)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>FNV-1a 64 over the sorted, lower-cased names.</summary>
    public static ulong NamesHash(IEnumerable<string> names)
    {
        ulong h = 14695981039346656037UL;
        foreach (var n in names.Select(x => x.ToLowerInvariant()).OrderBy(x => x, StringComparer.Ordinal))
        {
            foreach (char c in n)
            {
                h ^= c;
                h *= 1099511628211UL;
            }
            h ^= 0x1F;
            h *= 1099511628211UL;
        }
        return h;
    }
}

/// <summary>A dance group of an installed mod: its options that have files, and whether it has an Off.</summary>
internal sealed record IndexedDanceGroup(string Name, GroupType Type, bool HasOff, IReadOnlyList<string> Options);

/// <summary>One installed mod in the index (mods with no dance group are kept too, so they are never read again).</summary>
internal sealed record IndexedMod(string Directory, string Name, ModStamp Stamp, IReadOnlyList<IndexedDanceGroup> Groups);

/// <summary>Every installed mod's dance groups, for the Dances &amp; VFX panel. Immutable.</summary>
internal sealed class DanceIndex
{
    /// <summary>Caps on one mod's entry, on build, save and load.</summary>
    public static class Limits
    {
        public const int MaxGroups = 512;
        public const int MaxOptions = 1024;
        public const int MaxName = 1024;
    }

    public static readonly DanceIndex Empty = new(null, Array.Empty<IndexedMod>());

    private readonly Dictionary<string, IndexedMod> byDir;

    public string? Root { get; }
    public IReadOnlyList<IndexedMod> Mods { get; }

    /// <summary>The mods with at least one dance group.</summary>
    public IReadOnlyList<IndexedMod> DanceMods { get; }

    public DanceIndex(string? root, IReadOnlyList<IndexedMod> mods)
    {
        Root = root;
        Mods = mods;
        DanceMods = mods.Where(m => m.Groups.Count > 0).ToList();
        byDir = new Dictionary<string, IndexedMod>(StringComparer.Ordinal);
        foreach (var m in mods) byDir.TryAdd(m.Directory, m);
    }

    public IndexedMod? Find(string dir) => byDir.GetValueOrDefault(dir);

    public IndexedDanceGroup? FindGroup(string mod, string group)
    {
        if (Find(mod) is not { } m) return null;
        foreach (var g in m.Groups)
            if (string.Equals(g.Name, group, StringComparison.Ordinal)) return g;
        return null;
    }

    /// <summary>True when the index lists this group as a dance group.</summary>
    public bool IsDanceGroup(string mod, string group) => FindGroup(mod, group) != null;

    public bool IsSingleDanceGroup(string mod, string group) => FindGroup(mod, group)?.Type == GroupType.Single;

    /// <summary>The same mods, entry for entry (a pass that changed nothing isn't published or saved).</summary>
    public bool SameAs(DanceIndex other)
    {
        if (!string.Equals(Root, other.Root, StringComparison.Ordinal) || Mods.Count != other.Mods.Count) return false;
        for (int i = 0; i < Mods.Count; i++)
            if (!Same(Mods[i], other.Mods[i])) return false;
        return true;
    }

    private static bool Same(IndexedMod a, IndexedMod b) =>
        a.Directory == b.Directory && a.Name == b.Name && a.Stamp == b.Stamp && a.Groups.Count == b.Groups.Count
        && a.Groups.Zip(b.Groups).All(p => p.First.Name == p.Second.Name && p.First.Type == p.Second.Type && p.First.HasOff == p.Second.HasOff
                                            && p.First.Options.SequenceEqual(p.Second.Options, StringComparer.Ordinal));

    /// <summary>
    /// A mod's entry from its read: the Dance groups the catalog would give it with no overrides (routes, repeated
    /// names, song groups and one-option groups follow the catalog's rules), options that have files, capped.
    /// </summary>
    public static IndexedMod FromRead(ModReadResult read, ModStamp stamp)
    {
        var groups = new List<IndexedDanceGroup>();
        if (read.Found)
        {
            var cat = CueModCatalog.Build(new Dictionary<string, ModReadResult> { [read.ModDirectory] = read },
                                          new[] { new CueModData { ModDirectory = read.ModDirectory } }, _ => false);
            foreach (var g in cat.DanceGroups)
            {
                if (groups.Count >= Limits.MaxGroups) break;
                if (g.Name.Length > Limits.MaxName) continue;
                var options = g.Options.Where(o => o.HasFiles && o.Name.Length <= Limits.MaxName).Select(o => o.Name).Take(Limits.MaxOptions).ToList();
                if (options.Count == 0) continue;
                groups.Add(new IndexedDanceGroup(g.Name, g.Type, g.HasOff, options));
            }
        }
        string name = read.ModName.Length > Limits.MaxName ? read.ModName[..Limits.MaxName] : read.ModName;
        return new IndexedMod(read.ModDirectory, name, stamp, groups);
    }

    /// <summary>True when an entry is within the caps (a loaded entry over them is dropped and read again).</summary>
    public static bool WithinLimits(IndexedMod m) =>
        m.Directory.Length <= Limits.MaxName && m.Name.Length <= Limits.MaxName && m.Groups.Count <= Limits.MaxGroups
        && m.Groups.All(g => g.Name.Length <= Limits.MaxName && g.Options.Count <= Limits.MaxOptions && g.Options.All(o => o.Length <= Limits.MaxName));
}
