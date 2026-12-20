using System.Threading;
using System.Threading.Tasks;

namespace PicklesPlayback.ModUpdate;

/// <summary>Where releases come from: paths are relative to the folder holding channel.json.</summary>
public interface IUpdateSource
{
    /// <summary>The bytes at <paramref name="relative"/> (channel.json, releases/n.json, objects/aa/sha), at most <paramref name="maxBytes"/>.</summary>
    Task<byte[]> Get(string relative, long maxBytes, CancellationToken ct);

    /// <summary>Streams the bytes at <paramref name="relative"/> into <paramref name="file"/>, at most <paramref name="maxBytes"/>.</summary>
    Task Download(string relative, string file, long maxBytes, CancellationToken ct);
}
