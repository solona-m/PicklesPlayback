using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicklesPlayback.ModUpdate.Booth;

/// <summary>One row of the editor's state.json. Hashes are lower case here; the editor writes them in capitals.</summary>
public sealed record EditorRecord(string OriginalSha, string AppliedSha, string? PriorSha)
{
    /// <summary>The editor takes a file with either hash as its own (DjBoothEffects.StartOf).</summary>
    public bool Owns(string diskSha) => AppliedSha == diskSha || PriorSha == diskSha;
}

/// <summary>What one repaired file's row becomes.</summary>
public sealed record EditorEdit(string Key, string TargetSha, string GeneratedSha, string DiskSha, string LaptopMode, int? LaptopGen, int? ScreenGen);

/// <summary>
/// The Playlist Editor's records of its booth pictures for one mod: <c>state.json</c> and the clean copies in
/// <c>pristine</c>, under its backup folder (docs/adr/0004). Cue-cumber changes only the rows of files it repairs, and
/// nothing at all when the folder or the file isn't what it knows.
/// </summary>
public sealed class EditorBoothState
{
    public const string StateFile = "state.json";
    private const int MaxState = 16 << 20;

    private readonly string? texturesRoot;
    private readonly string relative;

    /// <param name="texturesRoot">The editor's <c>backups\textures</c> folder, or null when there is none to look at.</param>
    public EditorBoothState(string? texturesRoot, string modFolderName)
    {
        this.texturesRoot = texturesRoot;
        relative = FolderName(modFolderName) + "/laptop-feed";
    }

    /// <summary>The folder's name as the editor makes it (PenumbraMeta.SnapshotFolderNameForMod).</summary>
    public static string FolderName(string modFolderName)
    {
        string name = Path.GetInvalidFileNameChars().Aggregate(modFolderName, (n, c) => n.Replace(c, '_')).Trim(' ', '.');
        return name.Length == 0 ? "unknown" : name;
    }

    /// <summary>Records of one read. Blocked: there is something here that must not be touched, so nothing is repaired.</summary>
    public sealed record Snapshot(bool Blocked, byte[]? Bytes, IReadOnlyDictionary<string, EditorRecord> Records)
    {
        public static readonly Snapshot None = new(false, null, new Dictionary<string, EditorRecord>());
        public static readonly Snapshot Unusable = None with { Blocked = true };

        public EditorRecord? Of(string key, string diskSha) => Records.GetValueOrDefault(key) is { } r && r.Owns(diskSha) ? r : null;
    }

    /// <summary>The laptop-feed folder; throws UnsafePath for a junction or a name that can't be a plain folder.</summary>
    public string Folder => ModPaths.ResolveInside(texturesRoot!, relative);

    public Snapshot Read()
    {
        if (texturesRoot == null) return Snapshot.None;
        try
        {
            string file = ModPaths.ResolveInside(Folder, StateFile);
            _ = ModPaths.ResolveInside(Folder, "pristine");
            if (!File.Exists(file)) return Snapshot.None;
            byte[] bytes;
            using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (s.Length > MaxState) return Snapshot.Unusable;
                bytes = new byte[s.Length];
                s.ReadExactly(bytes);
            }
            JsonNode? root;
            try { root = Parse(bytes); }
            catch (JsonException) { return Snapshot.None; }   // the editor starts over from a garbled one too
            return Rows(root) is { } rows ? new Snapshot(false, bytes, rows) : Snapshot.Unusable;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Snapshot.None; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException or ArgumentException or InvalidOperationException)
        {
            return Snapshot.Unusable;
        }
    }

    private static JsonNode? Parse(byte[] bytes) =>
        JsonNode.Parse(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(3) : bytes);

    /// <summary>The rows by path key (the first of a path counts, as in the editor), or null when the shape isn't known.</summary>
    private static Dictionary<string, EditorRecord>? Rows(JsonNode? root)
    {
        if (root is not JsonObject o || o["Files"] is not JsonArray files) return null;
        var rows = new Dictionary<string, EditorRecord>(StringComparer.Ordinal);
        foreach (var node in files)
        {
            if (node is not JsonObject row || Text(row["Relative"]) is not { Length: > 0 } path || Sha(row["OriginalSha"]) is not { } original
                || Sha(row["AppliedSha"]) is not { } applied || row["PriorSha"] is { } p && Sha(p) == null) return null;
            rows.TryAdd(ModPaths.Norm(path), new EditorRecord(original, applied, Sha(row["PriorSha"])));
        }
        return rows;
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static string? Sha(JsonNode? n) => Text(n)?.ToLowerInvariant() is { } s && UpdateFormats.IsSha(s) ? s : null;

    /// <summary>state.json with the repaired files' rows changed and all else, order included, kept.</summary>
    public static byte[] Edit(byte[] state, IEnumerable<EditorEdit> edits)
    {
        var root = Parse(state)!;
        var rows = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var r in root["Files"]!.AsArray().OfType<JsonObject>()) rows.TryAdd(ModPaths.Norm(Text(r["Relative"])!), r);
        foreach (var e in edits)
        {
            var row = rows[e.Key];
            row["OriginalSha"] = e.TargetSha.ToUpperInvariant();
            row["AppliedSha"] = e.GeneratedSha.ToUpperInvariant();
            row["PriorSha"] = e.DiskSha.ToUpperInvariant();
            row["Laptop"] = e.LaptopMode;
            row["LaptopGen"] = e.LaptopGen;
            row["ScreenGen"] = e.ScreenGen;
        }
        return Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    private string CopyPath(string sha) => ModPaths.ResolveInside(Folder, "pristine/" + sha.ToUpperInvariant() + ".avfx");

    /// <summary>The editor's clean copy of a published file, or null when there is none that is whole.</summary>
    public byte[]? CleanCopy(string sha)
    {
        if (texturesRoot == null) return null;
        try
        {
            string path = CopyPath(sha);
            if (!File.Exists(path) || new FileInfo(path).Length > AvfxTree.MaxBytes) return null;
            var bytes = File.ReadAllBytes(path);
            return UpdateFormats.Sha256(bytes) == sha ? bytes : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { return null; }
    }

    /// <summary>Whether clean copies can be written, tried with a file of our own that is gone again afterwards.</summary>
    public bool CanKeepCopies()
    {
        try
        {
            string probe = ModPaths.ResolveInside(Folder, "pristine/cue-cumber.tmp"), folder = Path.GetDirectoryName(probe)!;
            bool existed = Directory.Exists(folder);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            if (!existed) Directory.Delete(folder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { return false; }
    }

    /// <summary>Puts a clean copy where the editor looks for it, and reads it back. Throws when it can't.</summary>
    public void KeepCleanCopy(string sha, byte[] bytes)
    {
        if (CleanCopy(sha) != null) return;
        string path = CopyPath(sha);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        UpdateStateStore.WriteAtomic(path, bytes);
        if (CleanCopy(sha) == null) throw new IOException("a clean copy did not read back");
    }

    /// <summary>
    /// Deletes this plugin's strays: a state.json.cu-new or .cu-old, and those of <paramref name="copies"/> no row names any
    /// more. Only without a journal and with the editor closed. Returns the copies still there.
    /// </summary>
    public IReadOnlyCollection<string> Tidy(IReadOnlyCollection<string> copies)
    {
        if (texturesRoot == null) return copies;
        try
        {
            string folder = Folder;
            if (!Directory.Exists(folder)) return copies;
            foreach (var suffix in new[] { ModPaths.NewSuffix, ModPaths.OldSuffix }) File.Delete(Path.Combine(folder, StateFile + suffix));
            var state = Read();
            // an unreadable or set-aside state.json may still name any of them
            if (state.Blocked || state.Bytes == null || Directory.EnumerateFiles(folder, "state.json.bad*").Any()) return copies;
            var named = state.Records.Values.Select(r => r.OriginalSha).ToHashSet(StringComparer.Ordinal);
            var left = new List<string>();
            foreach (var sha in copies)
            {
                if (named.Contains(sha)) left.Add(sha);
                else File.Delete(CopyPath(sha));
            }
            return left;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException) { return copies; }
    }
}
