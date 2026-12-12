using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PicklesPlayback.Tests.Support;

/// <summary>
/// An AVFX chunk: a 4-byte tag stored reversed and left-padded with zeros ("Ver" is "reV\0"), a uint32 payload size, the
/// payload, and zero padding to 4 bytes (as tools/title-vfx/avfx_chunks.py and VFXEditor read them). <see cref="Raw"/> is
/// the whole chunk with its header and padding. Only a node the caller knows is a container is read as children.
/// </summary>
internal sealed record AvfxChunk(string Tag, byte[] Payload, byte[] Raw)
{
    public static List<AvfxChunk> Read(byte[] blob)
    {
        var list = new List<AvfxChunk>();
        int i = 0;
        while (i < blob.Length)
        {
            if (blob.Length - i < 8) throw new InvalidDataException($"truncated chunk header at {i}");
            var tagBytes = blob.AsSpan(i, 4).ToArray();
            Array.Reverse(tagBytes);
            string tag = Encoding.ASCII.GetString(tagBytes).TrimStart('\0');
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(i + 4)));
            if (i + 8 + size > blob.Length) throw new InvalidDataException($"chunk {tag} at {i} overruns");
            int end = Math.Min(blob.Length, i + 8 + size + (-size & 3));
            list.Add(new AvfxChunk(tag, blob.AsSpan(i + 8, size).ToArray(), blob.AsSpan(i, end - i).ToArray()));
            i = i + 8 + size + (-size & 3);
        }
        return list;
    }

    /// <summary>This chunk's payload read as chunks.</summary>
    public List<AvfxChunk> Children => Read(Payload);

    public AvfxChunk One(string tag) => Children.Single(c => c.Tag == tag);

    public List<AvfxChunk> All(string tag) => Children.Where(c => c.Tag == tag).ToList();

    /// <summary>An integer leaf of 1, 2 or 4 bytes.</summary>
    public int Int => Payload.Length switch
    {
        1 => Payload[0],
        2 => BinaryPrimitives.ReadInt16LittleEndian(Payload),
        4 => BinaryPrimitives.ReadInt32LittleEndian(Payload),
        _ => throw new InvalidDataException($"{Tag}: {Payload.Length}-byte integer"),
    };

    public float Float => BinaryPrimitives.ReadSingleLittleEndian(Payload);

    /// <summary>A curve's keys: (frame, type, value), the value being the third float of each 16-byte key.</summary>
    public List<(short Frame, short Type, float Value)> Keys()
    {
        var data = One("Keys").Payload;
        var keys = new List<(short, short, float)>();
        for (int k = 0; k + 16 <= data.Length; k += 16)
            keys.Add((BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(k)), BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(k + 2)),
                      BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(k + 12))));
        return keys;
    }

    /// <summary>SHA-256 of these chunks' raw bytes, in order.</summary>
    public static string Hash(IEnumerable<AvfxChunk> chunks) =>
        Convert.ToHexString(SHA256.HashData(chunks.SelectMany(c => c.Raw).ToArray())).ToLowerInvariant();
}
