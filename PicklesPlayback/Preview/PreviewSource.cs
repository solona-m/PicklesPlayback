using System;
using System.IO;
using System.Threading;
using PicklesPlayback.Library;

namespace PicklesPlayback.Preview;

/// <summary>A song file read for a preview: its bytes, or why not.</summary>
internal readonly record struct PreviewRead(byte[]? Data, PreviewFailure Failure);

/// <summary>
/// Reads the song's own .scd for headphone mode, under the rules seeking and the waveform use: the waveform contract's
/// file pick (<see cref="SongSource.PickSource"/>), resolved strictly inside the mod folder with no link on the way
/// (<see cref="SongSource.TryResolve"/>), capped at <see cref="SongSource.MaxBytes"/>, shared so no writer is blocked,
/// in 1 MB chunks with a cancellation check per chunk. The handle is closed on return. Background only.
/// </summary>
internal static class PreviewSource
{
    private const int Chunk = 1024 * 1024;
    private const FileShare Sharing = FileShare.ReadWrite | FileShare.Delete;

    /// <summary>Throws <see cref="OperationCanceledException"/> when cancelled; every other failure is a result.</summary>
    public static PreviewRead Read(Song song, string modRoot, CancellationToken token, long cap = SongSource.MaxBytes)
    {
        string? source = SongSource.PickSource(song.SongFiles);
        if (source == null) return new PreviewRead(null, PreviewFailure.NoSongFile);
        try
        {
            if (!SongSource.TryResolve(modRoot, song.Key.ModDirectory, source, out string full))
                return new PreviewRead(null, PreviewFailure.UnsafeSource);
            using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, Sharing, 4096, FileOptions.SequentialScan);
            long length = fs.Length;
            if (length > cap) return new PreviewRead(null, PreviewFailure.TooBig);
            // Sized from the length, grown if the file grows while read; never past cap + 1.
            var buffer = new byte[Math.Min(length + 1, cap + 1)];
            int total = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (total == buffer.Length)
                {
                    if (buffer.Length > cap) break;
                    Array.Resize(ref buffer, (int)Math.Min((long)buffer.Length * 2, cap + 1));
                }
                int n = fs.Read(buffer, total, Math.Min(Chunk, buffer.Length - total));
                if (n <= 0) break;
                total += n;
            }
            if (total > cap) return new PreviewRead(null, PreviewFailure.TooBig);
            if (total != buffer.Length) Array.Resize(ref buffer, total);
            return new PreviewRead(buffer, PreviewFailure.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new PreviewRead(null, PreviewFailure.ReadFailed);
        }
    }
}
