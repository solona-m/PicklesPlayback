using System;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace PicklesPlayback.Qa;

/// <param name="Instance">The plugin load this lease deployed (null until <c>deploy</c> has confirmed one): changes need it to match.</param>
internal sealed record QaLease(string Owner, DateTimeOffset Expires, int Minutes, string? Module = null, string? Instance = null);

internal enum LeaseOutcome { Granted, Renewed, TakenOver, Held }

/// <summary>
/// Whose turn it is with the one game client: a file the CLI writes and the harness reads. A name, not a secret: it keeps
/// cooperating agents apart, nothing more. Every change happens under an exclusively opened lock file.
/// </summary>
internal sealed class LeaseStore(string directory, Func<DateTimeOffset> now)
{
    public const int DefaultMinutes = 15;
    public const int MaxMinutes = 60;
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(5);

    private string LeasePath => Path.Combine(directory, "lease.json");

    /// <summary>The lease in force, or null (none, or expired). An unreadable file counts as held for an hour from its last write.</summary>
    public QaLease? Live() => Read() is { } l && l.Expires > now() ? l : null;

    /// <summary>The last lease, live or not.</summary>
    public QaLease? Read()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(LeasePath)) return null;
                using var s = new FileStream(LeasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var lease = JsonSerializer.Deserialize<QaLease>(s);
                if (lease is not { Owner.Length: > 0 }) return Unreadable();
                var cap = now().AddMinutes(MaxMinutes);
                return lease.Expires > cap ? lease with { Expires = cap } : lease;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (JsonException) { return Unreadable(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 5) return Unreadable();
                Thread.Sleep(20);   // being replaced right now
            }
        }
    }

    private QaLease Unreadable() => new("(unreadable lease file)", new DateTimeOffset(File.GetLastWriteTimeUtc(LeasePath)).AddMinutes(MaxMinutes), MaxMinutes);

    public (LeaseOutcome Outcome, QaLease Lease) Acquire(string owner, int minutes = DefaultMinutes) => Locked(() =>
    {
        minutes = Math.Clamp(minutes, 1, MaxMinutes);
        var last = Read();
        bool live = last != null && last.Expires > now();
        if (live && last!.Owner != owner) return (LeaseOutcome.Held, last);
        var lease = live ? last! with { Expires = now().AddMinutes(minutes), Minutes = minutes }
                         : new QaLease(owner, now().AddMinutes(minutes), minutes);   // an expired lease's session is over, its own too
        Write(lease);
        return (live ? LeaseOutcome.Renewed : last != null ? LeaseOutcome.TakenOver : LeaseOutcome.Granted, lease);
    });

    /// <summary>Extends the owner's live lease; null when it has lapsed or is someone else's.</summary>
    public QaLease? Renew(string owner) => Change(owner, l => l with { Expires = now().AddMinutes(l.Minutes) });

    /// <summary>Ties the lease to the plugin load <c>deploy</c> confirmed.</summary>
    public QaLease? SetSession(string owner, string? module, string? instance) =>
        Change(owner, l => l with { Expires = now().AddMinutes(l.Minutes), Module = module, Instance = instance });

    /// <summary>Drops the owner's lease (live or expired). False when it is someone else's.</summary>
    public bool Drop(string owner) => Locked(() =>
    {
        if (Read() is not { } l) return true;
        if (l.Owner != owner) return false;
        File.Delete(LeasePath);
        return true;
    });

    private QaLease? Change(string owner, Func<QaLease, QaLease> change) => Locked(() =>
    {
        if (Live() is not { } l || l.Owner != owner) return null;
        var next = change(l);
        Write(next);
        return next;
    });

    private void Write(QaLease lease)
    {
        string temp = LeasePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(lease));
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(temp, LeasePath, overwrite: true); return; }
            catch (Exception e) when (attempt < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(20); }   // a reader has it open
        }
    }

    private T Locked<T>(Func<T> body)
    {
        Directory.CreateDirectory(directory);
        var deadline = DateTime.UtcNow + LockWait;
        while (true)
        {
            FileStream gate;
            try { gate = new FileStream(Path.Combine(directory, "lease.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(25);
                continue;
            }
            using (gate) return body();
        }
    }
}
