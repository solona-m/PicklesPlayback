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
    public string Directory { get; } = directory;

    public string PathOf(string sha) => System.IO.Path.Combine(Directory, sha);

    public bool Has(string sha, long size)
    {
        var p = PathOf(sha);
        if (!File.Exists(p) || new FileInfo(p).Length != size) return false;
        if (Fingerprinter.HashFile(p) == sha) return true;
        File.Delete(p);
        return false;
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

    /// <summary>Deletes every object and leftover .part file.</summary>
    public void Clear()
    {
        if (!System.IO.Directory.Exists(Directory)) return;
        foreach (var f in System.IO.Directory.EnumerateFiles(Directory))
        {
            try { File.Delete(f); }
            catch (IOException) { /* in use; next time */ }
        }
    }
}
