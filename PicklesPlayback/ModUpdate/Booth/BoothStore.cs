using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PicklesPlayback.ModUpdate.Booth;

public enum BoothVerdict { Current, Refused, Unknown, StockUnavailable, NotTried, NotOurs }

/// <summary>What a check found out about one changed file. It holds only while all four hashes are the same.</summary>
public sealed record BoothFinding(BoothVerdict Verdict, string Disk, string Target, string Published, string Record, DateTimeOffset? RetryAt = null)
{
    /// <summary>The player should know: an editor picture that stays where it was.</summary>
    public bool Review => Verdict is not (BoothVerdict.Current or BoothVerdict.NotOurs);
}

/// <summary>
/// <c>booth.json</c> per mod: the findings, so later checks read and download nothing again, and the clean copies this
/// plugin put in the editor's folder or replaced there. Losing it only costs one more look.
/// </summary>
public sealed class BoothStore(string stateDirectory, string identifier)
{
    /// <summary>Raised when recognition changes, so every file is looked at again.</summary>
    public const int Rules = 1;

    private sealed record Saved(int Rules, Dictionary<string, BoothFinding> Findings, HashSet<string> Copies);

    private readonly string path = Path.Combine(stateDirectory, identifier.ToLowerInvariant(), "booth.json");
    private Dictionary<string, BoothFinding> findings = new(StringComparer.Ordinal);
    private bool changed;

    public HashSet<string> Copies { get; private set; } = new(StringComparer.Ordinal);

    public static BoothStore Load(string stateDirectory, string identifier)
    {
        var store = new BoothStore(stateDirectory, identifier);
        try
        {
            if (!File.Exists(store.path) || JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(store.path)) is not { Copies: not null } s) return store;
            store.Copies = new HashSet<string>(s.Copies, StringComparer.Ordinal);
            store.Copies.RemoveWhere(c => !UpdateFormats.IsSha(c));
            if (s is { Rules: Rules, Findings: not null }) store.findings = new Dictionary<string, BoothFinding>(s.Findings, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return store;
    }

    public BoothFinding? Find(string key, string disk, string target, string published, string record, DateTimeOffset now) =>
        findings.TryGetValue(key, out var f) && f != null && f.Disk == disk && f.Target == target && f.Published == published && f.Record == record
        && (f.RetryAt == null || now < f.RetryAt) ? f : null;

    public void Put(string key, BoothFinding finding)
    {
        findings[key] = finding;
        changed = true;
    }

    public void AddCopy(string sha) => changed |= Copies.Add(sha);

    public void SetCopies(IReadOnlyCollection<string> left)
    {
        if (left.Count == Copies.Count) return;
        Copies = new HashSet<string>(left, StringComparer.Ordinal);
        changed = true;
    }

    public void Save()
    {
        if (!changed) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        UpdateStateStore.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(new Saved(Rules, findings, Copies)));
        changed = false;
    }
}
