using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// Downloaded objects in the plugin's config folder, by sha256. A download goes to a .part file, is checked against its
/// sha256 and size, then renamed; an object already there and verified is reused after an interruption.
/// </summary>
public sealed class ObjectStore(string directory)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private int clearPending;

    public string Directory { get; } = directory;

    /// <summary>
    /// Runs before every clear and must say yes: an effect try may still serve these files (docs/design/effect-browser.md,
    /// "Trying an effect"). The plugin ends the try (despawn, then remove its temporary mod) here.
    /// </summary>
    public Func<bool> BeforeClear { get; set; } = () => true;

    /// <summary>A clear was asked for while a download held the store, or the try couldn't be removed: done by <see cref="ClearIfPending"/>.</summary>
    public bool ClearPending => Volatile.Read(ref clearPending) == 1;

    /// <summary>
    /// One holder at a time: the update (its packs, then several downloads through <see cref="FetchAll"/>), an Add's
    /// package fetch and an effect try's. Only those outermost callers take it (<see cref="Fetch"/> never does). A
    /// cancelled wait holds nothing.
    /// </summary>
    public async Task<IDisposable> Lock(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0) gate.Release();
        }
    }

    public string PathOf(string sha) => System.IO.Path.Combine(Directory, sha);

    /// <summary>
    /// Objects fetched only for a look (a booth's older files) and soon dropped. To everyone else they aren't there, so an
    /// effect try fetches its own once the lock is free instead of losing one it counted on.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> hidden = new(StringComparer.Ordinal);

    public void Hide(string sha) => hidden[sha] = 0;

    public void Show(string sha) => hidden.TryRemove(sha, out _);

    public bool Has(string sha, long size)
    {
        if (hidden.ContainsKey(sha)) return false;
        var p = PathOf(sha);
        if (!File.Exists(p) || new FileInfo(p).Length != size) return false;
        if (Fingerprinter.HashFile(p) == sha) return true;
        File.Delete(p);
        return false;
    }

    /// <summary>Stores content made here (a moved booth picture) and returns its sha256. The caller holds <see cref="Lock"/>.</summary>
    public string Put(byte[] content)
    {
        string sha = UpdateFormats.Sha256(content);
        if (Has(sha, content.Length)) return sha;
        System.IO.Directory.CreateDirectory(Directory);
        string part = PathOf(sha) + ".part";
        File.WriteAllBytes(part, content);
        File.Move(part, PathOf(sha), overwrite: true);
        return sha;
    }

    /// <summary>
    /// Stores the next object of a stream that holds many (an update pack): <paramref name="readNext"/> fills each buffer
    /// it is given. Hashed while written; nothing is stored unless it matches <paramref name="sha"/>. The caller holds
    /// <see cref="Lock"/>.
    /// </summary>
    public void PutNext(string sha, long size, Action<Memory<byte>> readNext, CancellationToken ct)
    {
        string part = PathOf(sha) + ".part";
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1))
                for (long left = size; left > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    var piece = buffer.AsMemory(0, (int)Math.Min(left, buffer.Length));
                    readNext(piece);
                    hash.AppendData(piece.Span);
                    to.Write(piece.Span);
                    left -= piece.Length;
                }
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != sha) throw new UpdateException(UpdateProblem.ShaMismatch);
            File.Move(part, PathOf(sha), overwrite: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (File.Exists(part)) File.Delete(part);
        }
    }

    /// <summary>
    /// Deletes one object the caller fetched itself, under the same <see cref="Lock"/>: nothing else can be using it, so an
    /// effect try isn't ended for it as <see cref="Clear"/> would.
    /// </summary>
    public void Drop(string sha)
    {
        try { File.Delete(PathOf(sha)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next clear */ }
        Show(sha);
    }

    public async Task Fetch(IUpdateSource source, string sha, long size, CancellationToken ct)
    {
        if (!UpdateFormats.IsSha(sha)) throw new UpdateException(UpdateProblem.BadManifest);
        if (Has(sha, size)) return;
        System.IO.Directory.CreateDirectory(Directory);
        string part = PathOf(sha) + ".part";
        try
        {
            await source.Download(UpdateFormats.ObjectRef(sha), part, size, ct).ConfigureAwait(false);
            if (new FileInfo(part).Length != size || Fingerprinter.HashFile(part) != sha)
                throw new UpdateException(UpdateProblem.ShaMismatch);
            File.Move(part, PathOf(sha), overwrite: true);
        }
        finally
        {
            if (File.Exists(part)) File.Delete(part);
        }
    }

    /// <summary>
    /// How many objects <see cref="FetchAll"/> downloads at once. An update can be thousands of tiny files, each costing a
    /// round trip: one at a time is about 10 a second, 16 about 150.
    /// </summary>
    public const int ParallelFetches = 16;

    /// <summary>How long an object waits before each new try when the site is busy: together longer than a one-minute rate limit.</summary>
    public static readonly IReadOnlyList<TimeSpan> BusyWaits =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>Waits before a new try (tests replace it).</summary>
    public Func<TimeSpan, CancellationToken, Task> BusyWait { get; set; } = Task.Delay;

    /// <summary>
    /// Fetches every object of an update, <see cref="ParallelFetches"/> at a time. Each sha256 may be listed only once, and
    /// the caller holds <see cref="Lock"/>. The first failure stops the others and is the one thrown; it returns only once
    /// every download has stopped. A busy site is waited out (<see cref="Patiently"/>) for an update's objects and packs
    /// only: a player may be waiting for an effect, and a check that fails early is simply tried again later.
    /// </summary>
    public Task FetchAll(IUpdateSource source, IEnumerable<(string Sha256, long Size)> wanted, CancellationToken ct) =>
        Parallel.ForEachAsync(wanted, new ParallelOptions { MaxDegreeOfParallelism = ParallelFetches, CancellationToken = ct },
                              async (o, stop) => await Patiently(t => Fetch(source, o.Sha256, o.Size, t), stop).ConfigureAwait(false));

    /// <summary>The site refused because it has too much to do (429, 503).</summary>
    public static bool IsBusy(Exception e) =>
        e is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };

    /// <summary>Runs <paramref name="work"/>, again after each of <see cref="BusyWaits"/> while the site is busy.</summary>
    public async Task Patiently(Func<CancellationToken, Task> work, CancellationToken ct)
    {
        for (int tries = 0; ; tries++)
        {
            try
            {
                await work(ct).ConfigureAwait(false);
                return;
            }
            catch (Exception e) when (tries < BusyWaits.Count && IsBusy(e)) { }
            await BusyWait(BusyWaits[tries], ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes every object and leftover .part file, once <see cref="BeforeClear"/> says yes and no download holds the store;
    /// otherwise it stays pending for <see cref="ClearIfPending"/>. Framework thread (BeforeClear talks to Penumbra).
    /// </summary>
    public void Clear()
    {
        Volatile.Write(ref clearPending, 1);
        ClearIfPending();
    }

    /// <summary>Runs a pending clear when it can (the updater's Tick asks every frame).</summary>
    public void ClearIfPending()
    {
        if (!ClearPending || !gate.Wait(0)) return;
        try
        {
            if (!BeforeClear()) return;
            DeleteAll();
            Volatile.Write(ref clearPending, 0);
        }
        finally { gate.Release(); }
    }

    private void DeleteAll()
    {
        if (!System.IO.Directory.Exists(Directory)) return;
        foreach (var f in System.IO.Directory.EnumerateFiles(Directory))
        {
            try { File.Delete(f); }
            catch (IOException) { /* in use; next time */ }
        }
    }
}
