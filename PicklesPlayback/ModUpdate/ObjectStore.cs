using System;
using System.IO;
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
    /// One downloader at a time: the update's download loop, an Add's package fetch and an effect try's. Only those
    /// outermost callers take it (<see cref="Fetch"/> never does). A cancelled wait holds nothing.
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
