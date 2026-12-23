using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Effects;

/// <summary>
/// What Cue-cumber added to each copy of the DJ mod: <c>&lt;state&gt;/&lt;identifier&gt;/effects.json</c>, by mod folder,
/// then option Id. Uninstall works only from a record, so it never takes out anything Cue-cumber didn't put in. A record is
/// written as pending before the swap and confirmed after the reload check (or dropped on rollback); one still pending at
/// start is settled against meta.json.
/// </summary>
public sealed class EffectStore(string stateDirectory, Action<string>? warn = null, Action<string>? info = null)
{
    public const int MaxBytes = 16 * 1024 * 1024;

    private string PathFor(string identifier) => Path.Combine(stateDirectory, identifier.ToLowerInvariant(), "effects.json");

    private readonly HashSet<string> ignoredLogged = new(StringComparer.Ordinal);   // folder + the copy it is now

    /// <summary>
    /// The records for one folder (full path, case ignored) that are about the copy in it now (<see cref="CopyMarker"/>):
    /// one the mod was installed over is only kept in the file. Empty when there are none or the file is unreadable.
    /// </summary>
    public Dictionary<string, EffectRecord> For(string identifier, string folder)
    {
        if (!Load(identifier).TryGetValue(Key(folder), out var all)) return new Dictionary<string, EffectRecord>(StringComparer.OrdinalIgnoreCase);
        if (all.Values.All(r => r.CopyId == null)) return all;
        var (id, known) = CopyMarker.Read(folder);
        if (!known) return all;
        var ours = all.Where(kv => kv.Value.CopyId == null || kv.Value.CopyId == id)
                      .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        if (ours.Count < all.Count)
        {
            bool first;
            lock (ignoredLogged) first = ignoredLogged.Add(Key(folder) + "|" + id);
            if (first) info?.Invoke($"[Pickles] Effects: {all.Count - ours.Count} effect(s) were added to an earlier copy of the DJ mod in this folder; ignored for the one there now.");
        }
        return ours;
    }

    /// <summary>At start: records from before there were markers are tied to the copy that is in their folder now.</summary>
    public void Stamp(string identifier)
    {
        var all = Load(identifier);
        bool changed = false;
        foreach (var (folder, records) in all)
        {
            if (records.Values.All(r => r.CopyId != null) || !File.Exists(Path.Combine(folder, UpdateApplier.MetaFile))) continue;
            if (CopyMarker.Ensure(folder) is not { } id) continue;
            foreach (var (option, r) in records.Where(kv => kv.Value.CopyId == null).ToList()) records[option] = r with { CopyId = id };
            changed = true;
        }
        if (changed) Save(identifier, all);
    }

    public void Put(string identifier, string folder, string optionId, EffectRecord record) =>
        Change(identifier, folder, records => records[optionId.ToLowerInvariant()] = record);

    public void Remove(string identifier, string folder, string optionId) =>
        Change(identifier, folder, records => records.Remove(optionId));

    private void Change(string identifier, string folder, Action<Dictionary<string, EffectRecord>> change)
    {
        var all = Load(identifier);
        if (!all.TryGetValue(Key(folder), out var records)) all[Key(folder)] = records = new(StringComparer.OrdinalIgnoreCase);
        change(records);
        if (records.Count == 0) all.Remove(Key(folder));
        Save(identifier, all);
    }

    private static string Key(string folder) => Path.GetFullPath(folder).TrimEnd('\\', '/').ToLowerInvariant();

    public IEnumerable<(string Folder, string OptionId, EffectRecord Record)> All(string identifier) =>
        Load(identifier).SelectMany(f => f.Value.Select(r => (f.Key, r.Key, r.Value)));

    private Dictionary<string, Dictionary<string, EffectRecord>> Load(string identifier)
    {
        var result = new Dictionary<string, Dictionary<string, EffectRecord>>(StringComparer.OrdinalIgnoreCase);
        var path = PathFor(identifier);
        if (!File.Exists(path)) return result;
        JsonObject? root = null;
        if (new FileInfo(path).Length <= MaxBytes)
            try { root = JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject; }
            catch (JsonException) { }
        if (root == null || MetaNormalizer.Long(root["schema"]) != 1 || root["copies"] is not JsonObject copies)
        {   // unreadable: keep a copy before the next write replaces it, so what was added can still be found by hand
            KeepBad(path);
            return result;
        }
        foreach (var (folder, recs) in copies)
        {
            if (recs is not JsonObject ro) continue;
            var map = new Dictionary<string, EffectRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, r) in ro)
                if (UpdateFormats.IsGuid(id) && r is JsonObject o && Parse(o) is { } rec) map[id.ToLowerInvariant()] = rec;
            if (map.Count > 0) result[folder] = map;
        }
        return result;
    }

    private void KeepBad(string path)
    {
        try
        {
            if (File.Exists(path + ".bad")) return;
            File.Copy(path, path + ".bad");
            warn?.Invoke("[Pickles] Effects: the list of added effects couldn't be read; a copy was kept as effects.json.bad.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static EffectRecord? Parse(JsonObject o)
    {
        string? Str(string k) => o[k] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        if (Str("state") is not (EffectRecord.Pending or EffectRecord.Done) || Str("action") is not (EffectRecord.Add or EffectRecord.Remove)) return null;
        if (!UpdateFormats.IsGuid(Str("groupId"))) return null;
        var helpers = (o["helpers"] as JsonArray ?? []).Select(h => h is JsonValue v && v.TryGetValue(out string? s) && UpdateFormats.IsGuid(s) ? s : null)
                                                     .OfType<string>().ToList();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in o["files"] as JsonObject ?? [])
            if (v is JsonValue sv && sv.TryGetValue(out string? sha) && UpdateFormats.IsSha(sha) && ModPaths.SafeRelative(k, upstream: true)) files[ModPaths.Norm(k)] = sha;
        var hashes = new Dictionary<string, HelperHash>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in o["helperHashes"] as JsonObject ?? [])
            if (UpdateFormats.IsGuid(k) && v is JsonArray { Count: 2 } a && MetaIndex.Text(a[0]) is var whole && MetaIndex.Text(a[1]) is var bare
                && UpdateFormats.IsSha(whole) && UpdateFormats.IsSha(bare)) hashes[k.ToLowerInvariant()] = new HelperHash(whole, bare);
        bool release = o["release"] is JsonValue rv && rv.TryGetValue(out bool b) && b;
        return new EffectRecord(Str("state")!, Str("action")!, Str("kind") ?? EffectRecord.KindEffect, release, Str("groupId")!.ToLowerInvariant(),
                                Str("catalogueVersion") ?? "", helpers, files)
        {
            CopyId = Str("copyId") is { } copy && UpdateFormats.IsGuid(copy) ? copy.ToLowerInvariant() : null,
            Name = Str("name") is { Length: > 0 } name ? name : null,
            HelperHashes = hashes,
            KeptHelpers = (o["keptHelpers"] as JsonArray ?? []).Select(MetaIndex.Text).Where(UpdateFormats.IsGuid).Select(s => s.ToLowerInvariant()).ToList(),
        };
    }

    private void Save(string identifier, Dictionary<string, Dictionary<string, EffectRecord>> all)
    {
        var copies = new JsonObject();
        foreach (var (folder, recs) in all)
        {
            var ro = new JsonObject();
            foreach (var (id, r) in recs)
            {
                var o = new JsonObject
                {
                    ["state"] = r.State, ["action"] = r.Action, ["kind"] = r.Kind, ["release"] = r.Release, ["groupId"] = r.GroupId,
                    ["catalogueVersion"] = r.CatalogueVersion,
                    ["helpers"] = new JsonArray(r.Helpers.Select(h => (JsonNode)h).ToArray()),
                    ["files"] = new JsonObject(r.Files.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value))),
                };
                if (r.CopyId != null) o["copyId"] = r.CopyId;
                if (r.Name != null) o["name"] = r.Name;
                if (r.HelperHashes.Count > 0)
                    o["helperHashes"] = new JsonObject(r.HelperHashes.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, new JsonArray(kv.Value.Whole, kv.Value.Bare))));
                if (r.KeptHelpers.Count > 0) o["keptHelpers"] = new JsonArray(r.KeptHelpers.Select(h => (JsonNode)h).ToArray());
                ro[id] = o;
            }
            copies[folder] = ro;
        }
        var path = PathFor(identifier);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        UpdateStateStore.WriteAtomic(path, Encoding.UTF8.GetBytes(new JsonObject { ["schema"] = 1, ["copies"] = copies }.ToJsonString()));
    }
}

/// <summary>Which files adding or removing an effect writes, deletes or leaves (docs/design/effect-browser.md).</summary>
public static class EffectFilePlanner
{
    /// <summary>The Playlist Editor's pictures and its own folders: never deleted.</summary>
    public static bool Protected(string path)
    {
        var key = ModPaths.Norm(path);
        var file = key.Split('/')[^1];
        return file is "eq55.atex" or "eq3.atex" || key.Split('/').Any(s => s.StartsWith("ppe-", StringComparison.Ordinal));
    }

    /// <summary>
    /// A missing file is written and recorded; one with the same content is left; one with a content Pickles published for
    /// that path is replaced but not recorded (it was the mod's before); any other content is the player's and is kept.
    /// </summary>
    /// <param name="disk">The file's sha now, or null when it is missing.</param>
    /// <param name="known">The shas Pickles published for the path (any release, or a recorded effect file).</param>
    public static (UpdatePlan Plan, Dictionary<string, string> Recorded) Install(IEnumerable<PackageFile> files, Func<string, string?> disk,
                                                                               Func<string, string, bool> known)
    {
        var writes = new List<FileWrite>();
        var kept = new List<KeptFile>();
        var recorded = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var now = disk(f.Path);
            if (now == null)
            {
                writes.Add(new FileWrite(f.Path, f.Sha256, f.Size, null));
                recorded[f.Key] = f.Sha256;
            }
            else if (now == f.Sha256) { }
            else if (known(f.Key, now)) writes.Add(new FileWrite(f.Path, f.Sha256, f.Size, now));
            else kept.Add(new KeptFile(f.Path, false));
        }
        return (new UpdatePlan(writes, [], kept, []), recorded);
    }

    /// <summary>
    /// A recorded file is deleted only when it is still exactly what was written (or what the release has there), no
    /// option of the mod still uses it, and it isn't a Playlist Editor picture or folder. Everything else stays and is listed.
    /// </summary>
    /// <param name="referenced">The path keys the mod's meta.json uses after the change.</param>
    public static UpdatePlan Uninstall(IReadOnlyDictionary<string, string> recorded, Func<string, (string Path, string? Sha)> disk,
                                       IReadOnlySet<string> referenced, IReadOnlyDictionary<string, string> releaseFiles)
    {
        var deletes = new List<FileDelete>();
        var kept = new List<KeptFile>();
        foreach (var (key, sha) in recorded)
        {
            var (path, now) = disk(key);
            if (now == null) continue;
            bool same = now == sha || releaseFiles.TryGetValue(key, out var r) && r == now;
            if (same && !referenced.Contains(key) && !Protected(key)) deletes.Add(new FileDelete(path, now));
            else kept.Add(new KeptFile(path, false));
        }
        return new UpdatePlan([], deletes, kept, []);
    }
}
