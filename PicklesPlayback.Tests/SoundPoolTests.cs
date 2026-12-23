using System.Runtime.InteropServices;
using System.Text;
using FFXIVClientStructs.FFXIV.Client.Sound;
using PicklesPlayback.Interop;
using Xunit;

namespace PicklesPlayback.Tests;

public class SoundPoolTests
{
    private const nint Handle = 0x1000, Far = 0x9000;

    private static byte[] Entry(byte active = 1, byte local = 1, nint resource = Handle, int soundId = -7, byte loading = 0)
    {
        var e = new byte[SoundPool.EntrySize];
        e[SoundPool.ActiveAt] = active;
        e[SoundPool.LocalPlayerAt] = local;
        e[SoundPool.LoadingAt] = loading;
        BitConverter.GetBytes((long)resource).CopyTo(e, SoundPool.ResourceAt);
        BitConverter.GetBytes(soundId).CopyTo(e, SoundPool.SoundIdAt);
        return e;
    }

    private static List<LocalSound> Named(string name, long? length = null, bool textReadable = true, params byte[][] entries)
    {
        byte[] text = Encoding.UTF8.GetBytes(name), s = new byte[0x20];
        bool inline = text.Length < 16;
        if (inline) text.CopyTo(s, 0); else BitConverter.GetBytes((long)Far).CopyTo(s, 0);
        BitConverter.GetBytes(length ?? text.Length).CopyTo(s, 0x10);
        BitConverter.GetBytes(inline ? 15L : Math.Max(text.Length, length ?? 0)).CopyTo(s, 0x18);
        return SoundPool.Parse((entries.Length == 0 ? [Entry()] : entries).SelectMany(e => e).ToArray(),
                               (at, _) => at == Handle + SoundPool.FileNameAt ? s : at == Far && textReadable ? text : null);
    }

    [Fact] // [EDGE-song-start-log-9]
    public void Names_ShortAndLong_Read()
    {
        Assert.Equal("a.scd", Assert.Single(Named("a.scd")).File);
        var one = Assert.Single(Named("sound/bpmloop_long.scd", null, true, Entry(active: 0), Entry(local: 0), Entry(resource: 0), Entry(loading: 1)));
        Assert.Equal((3, "sound/bpmloop_long.scd", true, -7), (one.Slot, one.File, one.Loading, one.SoundId));
    }

    [Fact] // [EDGE-song-start-log-9]
    public void BadNames_Dropped()
    {
        Assert.Empty(Named(""));
        Assert.Empty(Named("not a sound name at all"));
        Assert.Empty(Named("sound/bpmloop_long.scd", length: 100_000));
        Assert.Empty(Named("a.scd", length: -1));
    }

    [Fact] // [EDGE-song-start-log-24]
    public void UnreadableName_IsNull_NotDropped()
    {
        Assert.Null(Assert.Single(Named("sound/bpmloop_long.scd", textReadable: false)).File);
        Assert.Null(Assert.Single(SoundPool.Parse(Entry(), (_, _) => null)).File);
    }

    [Fact] // [AC-song-start-log-8]
    public void OffsetsMatchClientStructs()
    {
        var data = Struct("Client.Sound.SoundData");
        Assert.Equal(SoundPool.ActiveAt, Offset("Client.Sound.ISoundData", "IsActive"));
        Assert.Equal(SoundPool.ResourceAt, Offset("Client.Sound.SoundData", "SoundResourceHandle"));
        Assert.Equal(SoundPool.SoundIdAt, Offset("Client.Sound.SoundData", "SoundController") + Offset("Client.Sound.SoundDataSoundController", "SoundId"));
        Assert.Equal(SoundPool.FileNameAt, Offset("Client.System.Resource.Handle.ResourceHandle", "FileName"));
        static Type Struct(string name) => typeof(SoundManager).Assembly.GetType("FFXIVClientStructs.FFXIV." + name, throwOnError: true)!;
        static int Offset(string type, string field) =>
            Struct(type).GetField(field)!.GetCustomAttributes(typeof(FieldOffsetAttribute), false).Cast<FieldOffsetAttribute>().Single().Value;
        Assert.Equal(SoundPool.EntrySize, data.StructLayoutAttribute!.Size);
        // The fields ClientStructs names, at the offsets this reads them from.
        var at = data.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Select(f => f.GetCustomAttributes(typeof(FieldOffsetAttribute), false).Cast<FieldOffsetAttribute>().FirstOrDefault()?.Value is { } o ? $"{f.Name}@{o:X}" : f.Name).ToHashSet();
        foreach (var field in new[] { $"DriverResourceIndex@{SoundPool.DriverAt:X}", $"IsLoadingSoundResource@{SoundPool.LoadingAt:X}", $"IsLocalPlayer@{SoundPool.LocalPlayerAt:X}" })
            Assert.Contains(field, at);
    }
}
