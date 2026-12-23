using System;
using System.Collections.Generic;
using System.Text;
using Dalamud;
using FFXIVClientStructs.FFXIV.Client.Sound;

namespace PicklesPlayback.Interop;

/// <summary>A sound the game has on the player's own character.</summary>
/// <param name="Slot">Its place in the game's table.</param>
/// <param name="Resource">Which loaded file it plays, for telling a new sound in the same slot apart. Never followed.</param>
/// <param name="File">The file's name as the game holds it: a game path, or the mod's file when Penumbra replaced it. null: it couldn't be read.</param>
/// <param name="SoundId">0 while nothing plays: not started yet, or the file is missing.</param>
internal readonly record struct LocalSound(int Slot, nint Resource, string? File, bool Loading, int SoundId, int DriverIndex);

/// <summary>
/// The player's own sounds, without hooks (docs/design/song-start-log.md). The game keeps every sound in one table of 256; this copies
/// it with Dalamud's fault-safe read and looks only at the copy. The sound thread may free anything meanwhile: a read that comes too
/// late then fails, and the sound's name is null, or gives something that isn't a sound file's name, and it is left out. No game call, no lock, no write.
/// </summary>
internal static unsafe class SoundPool
{
    public const int Entries = 256, EntrySize = 0xD0;
    public const int ActiveAt = 0x24, ResourceAt = 0x28, SoundIdAt = 0x40, DriverAt = 0x9C, LoadingAt = 0xB8, LocalPlayerAt = 0xC3, FileNameAt = 0x48;
    private const int MaxName = 512, StringSize = 0x20, Inline = 16;

    /// <summary>The player's sounds now, or null when the table can't be read.</summary>
    public static IReadOnlyList<LocalSound>? Read()
    {
        var manager = SoundManager.Instance();
        if (manager == null || manager->SoundDataPool == null) return null;
        return Bytes((nint)manager->SoundDataPool, Entries * EntrySize) is { } table ? Parse(table, Bytes) : null;
    }

    /// <param name="read">Bytes at an address, or null when they can't be read.</param>
    public static List<LocalSound> Parse(byte[] table, Func<nint, int, byte[]?> read)
    {
        var found = new List<LocalSound>();
        for (int slot = 0; (slot + 1) * EntrySize <= table.Length; slot++)
        {
            int at = slot * EntrySize;
            if (table[at + ActiveAt] == 0 || table[at + LocalPlayerAt] == 0) continue;
            nint resource = (nint)BitConverter.ToInt64(table, at + ResourceAt);
            if (resource == 0 || !TryName(resource, read, out string? name)) continue;
            found.Add(new LocalSound(slot, resource, name, table[at + LoadingAt] != 0, BitConverter.ToInt32(table, at + SoundIdAt), BitConverter.ToInt32(table, at + DriverAt)));
        }
        return found;
    }

    // The handle's file name is a C++ string: up to 15 characters in place, longer ones behind a pointer.
    // True with null: the memory couldn't be read. False: it holds no sound file's name.
    private static bool TryName(nint resource, Func<nint, int, byte[]?> read, out string? name)
    {
        name = null;
        if (read(resource + FileNameAt, StringSize) is not { } s) return true;
        long length = BitConverter.ToInt64(s, 0x10), capacity = BitConverter.ToInt64(s, 0x18);
        if (length is < 1 or > MaxName || capacity < length) return false;
        byte[]? text = capacity < Inline ? s : read((nint)BitConverter.ToInt64(s, 0), (int)length);
        if (text == null) return true;
        name = Encoding.UTF8.GetString(text, 0, (int)length);
        return name.EndsWith(".scd", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[]? Bytes(nint address, int count) =>
        address != 0 && SafeMemory.ReadBytes(address, count, out var bytes) && bytes.Length == count ? bytes : null;
}
