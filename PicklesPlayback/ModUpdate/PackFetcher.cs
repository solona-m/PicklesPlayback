using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.ModUpdate.Booth;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// Fills the object store from a release's update packs, before <see cref="ObjectStore.FetchAll"/> gets the rest one by
/// one: a release can have thousands of tiny files, and the site has a daily limit on requests. Packs are only a hint. A
/// missing or bad one is skipped; only a site that stays busy, or a store that can't be written, ends the check.
/// </summary>
/// <param name="freeBytes">Free space where the store is; null when unknown.</param>
public sealed class PackFetcher(IUpdateSource source, ObjectStore objects, Func<long?> freeBytes, Action<string> log)
{
    /// <summary>Fewer missing objects than this are one round of <see cref="ObjectStore.FetchAll"/>: the index isn't worth asking for.</summary>
    public const int MinMissing = ObjectStore.ParallelFetches;

    /// <summary>What one request is worth in bytes, when a pack is weighed against single files.</summary>
    public const long RequestCost = 64 * 1024;

    /// <summary>Failed packs after which no more are tried: a site that alters the files, or a dead connection.</summary>
    public const int MaxFailedPacks = 2;

    private const string PackFile = "update-pack.part";

    private readonly Dictionary<string, long> left = new(StringComparer.Ordinal);

    /// <summary>Objects stored so far, also after a failure.</summary>
    public int Stored { get; private set; }

    /// <summary>The caller holds the store's lock. <paramref name="missing"/> has each sha256 once.</summary>
    public async Task Fetch(Channel channel, Manifest target, IReadOnlyList<(string Sha256, long Size)> missing, CancellationToken ct)
    {
        if (missing.Count < MinMissing) return;
        foreach (var (sha, size) in missing) left[sha] = size;
        int used = 0;
        var notes = new List<string>();
        void Log(string end) => log($"[Pickles] DJ mod update: {used} pack(s) brought {Stored} of {missing.Count} file(s)"
                                    + (notes.Count > 0 ? $" ({string.Join("; ", notes.Distinct())})" : "") + end + ".");
        try
        {
            int failed = 0;
            foreach (var pack in await Index(channel, target, notes, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var wanted = pack.Files.Where(f => left.ContainsKey(f.Sha256)).ToList();
                if (wanted.Count < 2 || pack.Size >= wanted.Sum(f => f.Size) + wanted.Count * RequestCost) continue;
                if (freeBytes() is long free && free < left.Values.Sum() + pack.Size + BoothStep.SpareBytes)
                {
                    notes.Add("no room for a pack");
                    continue;
                }
                int before = Stored;
                try
                {
                    if (await Use(target.Seq, pack, ct).ConfigureAwait(false) is not { } e) continue;
                    notes.Add("pack: " + Reason(e));
                    if (UpdateProblems.From(e) != UpdateProblem.NotFound && ++failed == MaxFailedPacks) break;
                }
                finally { if (Stored > before) used++; }
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log($"; stopped ({Reason(e)})");
            throw;
        }
        Log(left.Count > 0 ? "; the rest one by one" : "");
    }

    /// <summary>The release's packs; none when the index is missing or bad.</summary>
    private async Task<IReadOnlyList<UpdatePack>> Index(Channel channel, Manifest target, List<string> notes, CancellationToken ct)
    {
        try
        {
            byte[] data = [];
            await Get(async t => data = await source.Get(UpdateFormats.PackIndexRef(target.Seq), UpdateFormats.MaxPackIndexBytes, t).ConfigureAwait(false),
                      ct).ConfigureAwait(false);
            return UpdateFormats.ParsePacks(data, channel, target);
        }
        catch (Exception e)
        {
            ct.ThrowIfCancellationRequested();
            if (ObjectStore.IsBusy(e)) throw;
            notes.Add("index: " + Reason(e));
            return [];
        }
    }

    /// <summary>
    /// Downloads one pack and stores what is missing from it. Returns why the pack failed, or null. Everything up to the
    /// open pack is the pack's problem; while it is unpacked, an error writing the store is not, and is thrown.
    /// </summary>
    private async Task<Exception?> Use(int seq, UpdatePack pack, CancellationToken ct)
    {
        string file = Path.Combine(objects.Directory, PackFile);
        try
        {
            GZipStream content;
            try
            {
                Directory.CreateDirectory(objects.Directory);
                await Get(t => source.Download(UpdateFormats.PackRef(seq, pack.Sha256), file, pack.Size, t), ct).ConfigureAwait(false);
                if (new FileInfo(file).Length != pack.Size || Fingerprinter.HashFile(file) != pack.Sha256) throw new UpdateException(UpdateProblem.ShaMismatch);
                content = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
            }
            catch (Exception e)
            {
                ct.ThrowIfCancellationRequested();
                if (ObjectStore.IsBusy(e)) throw;
                return e;
            }
            using (content)   // closed before the file is deleted
                try
                {
                    Unpack(content, pack, ct);
                    return null;
                }
                catch (Exception e)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!PackFailed(e)) throw;
                    return e;
                }
        }
        finally
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next pack overwrites it, or a clear */ }
        }
    }

    private void Unpack(Stream content, UpdatePack pack, CancellationToken ct)
    {
        var skipped = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            foreach (var f in pack.Files)
                if (left.ContainsKey(f.Sha256))
                {
                    objects.PutNext(f.Sha256, f.Size, into => Read(content, into, exactly: true), ct);
                    left.Remove(f.Sha256);
                    Stored++;
                }
                else
                    for (long rest = f.Size; rest > 0;)
                    {
                        ct.ThrowIfCancellationRequested();
                        rest -= Read(content, skipped.AsMemory(0, (int)Math.Min(rest, skipped.Length)), exactly: true);
                    }
            if (Read(content, skipped.AsMemory(0, 1), exactly: false) != 0) throw new UpdateException(UpdateProblem.ShaMismatch);
        }
        finally { ArrayPool<byte>.Shared.Return(skipped); }
    }

    /// <summary>Reads the open pack. Any error is bad content, so an IOException while unpacking can only be the store's.</summary>
    private static int Read(Stream content, Memory<byte> into, bool exactly)
    {
        try
        {
            if (!exactly) return content.Read(into.Span);
            content.ReadExactly(into.Span);
            return into.Length;
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { throw new UpdateException(UpdateProblem.ShaMismatch); }
    }

    /// <summary>
    /// Whether an error while unpacking is the pack's. A store that can't be written isn't: single files would meet the
    /// same error thousands of times. A full disk is, since the pack itself takes up space.
    /// </summary>
    internal static bool PackFailed(Exception e) => e is UpdateException || UpdateProblems.From(e) == UpdateProblem.DiskFull;

    /// <summary>
    /// Waits out a busy site, and tries a broken-off download once more: one small request can stand for thousands.
    /// </summary>
    private async Task Get(Func<CancellationToken, Task> get, CancellationToken ct)
    {
        try
        {
            await objects.Patiently(get, ct).ConfigureAwait(false);
            return;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && !Final(e)) { }
        await objects.Patiently(get, ct).ConfigureAwait(false);
    }

    /// <summary>Asking again would give the same answer.</summary>
    private static bool Final(Exception e) =>
        ObjectStore.IsBusy(e) || e is UpdateException { Problem: not UpdateProblem.Timeout } || e is HttpRequestException { StatusCode: < HttpStatusCode.InternalServerError }
        || UpdateProblems.From(e) == UpdateProblem.DiskFull;

    private static string Reason(Exception e) => UpdateProblems.From(e) + (UpdateProblems.Http(e) is { } http ? ", " + http : "");
}
