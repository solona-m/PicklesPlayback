using System;
using System.IO;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// Lets one game client at a time own the DJ mod's updates. Two clients usually share the mod folder, and two swaps at once (or
/// one client's clean-up in the middle of the other's swap) can lose files for good. It is a file held open: Windows lets go of
/// it when the game ends, crash or not. One file for every copy of the plugin, outside its config folder, because two clients
/// can have a config folder each.
/// </summary>
public sealed class UpdaterLock(string path) : IDisposable
{
    public const string OtherClient = "another game client";
    private const int SharingViolation = 32;
    private readonly object sync = new();
    private FileStream? held;
    private bool disposed;

    /// <summary>Why the last try failed, safe to log: <see cref="OtherClient"/>, or the exception's type.</summary>
    public string? Refusal { get; private set; }

    /// <summary>True when it is held, now or already. Never again after <see cref="Dispose"/>.</summary>
    public bool TryTake()
    {
        lock (sync)
        {
            if (disposed) return false;
            if (held != null) return true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                Refusal = null;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Refusal = (e.HResult & 0xFFFF) == SharingViolation ? OtherClient : e.GetType().Name;
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            held?.Dispose();
            held = null;
        }
    }
}
