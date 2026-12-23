using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PicklesPlayback.ModUpdate.Booth;

/// <summary>
/// An AVFX file as chunks, expanded only where the Playlist Editor's booth pictures edit it (its Utils/Avfx/AvfxChunk.cs);
/// everything else stays raw bytes. The files are untrusted: <see cref="TryParse"/> answers null on any fault, on more
/// than the caps, and for a file it couldn't write back byte for byte.
/// </summary>
public sealed class AvfxTree
{
    public const int MaxBytes = 16 << 20, MaxChunks = 200_000;

    // At most three levels deep, so parsing can't recurse further.
    private static readonly HashSet<string> Expand = new(StringComparer.Ordinal)
    {
        "Ptcl", "Ptcl/Col", "Ptcl/Col/*", "Ptcl/TC1", "Ptcl/TC2", "Ptcl/TC3", "Ptcl/TC4", "Ptcl/TN", "Ptcl/TR", "Ptcl/TD",
        "Ptcl/TP", "Ptcl/Data", "Emit", "Emit/ItPr",
    };

    private readonly byte[] tag;
    private byte[] pad = [];
    private byte[] trailing = [];

    private AvfxTree(byte[] tag)
    {
        this.tag = tag;
        Name = NameOf(tag);
    }

    public string Name { get; }

    /// <summary>A leaf's bytes; null for a container.</summary>
    public byte[]? Data { get; set; }

    public List<AvfxTree>? Children { get; private set; }

    public static AvfxTree Leaf(string name, byte[] data) => new(TagOf(name)) { Data = data };

    public static AvfxTree? TryParse(byte[] file)
    {
        if (file.Length is < 8 or > MaxBytes) return null;
        int size = BitConverter.ToInt32(file, 4);
        if (size < 0 || size > file.Length - 8) return null;
        int left = MaxChunks;
        var children = ParseChildren(file, 8, 8 + size, "", ref left);
        if (children == null || left < 0) return null;
        var root = new AvfxTree(file[..4]) { Children = children, trailing = file[(8 + size)..] };
        return root.ToBytes().AsSpan().SequenceEqual(file) ? root : null;
    }

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        ms.Write(tag);
        ms.Write(BitConverter.GetBytes(ContentSize()));
        WriteContent(ms);
        ms.Write(trailing);
        return ms.ToArray();
    }

    public IEnumerable<AvfxTree> All(string name) => Children?.Where(c => c.Name == name) ?? [];

    public AvfxTree? Child(string name) => Children?.FirstOrDefault(c => c.Name == name);

    /// <summary>A child's number (a short leaf counts by its first byte), or -1.</summary>
    public int ReadInt(string name) => Child(name)?.Data is { Length: > 0 } d ? d.Length >= 4 ? BitConverter.ToInt32(d, 0) : d[0] : -1;

    /// <summary>False when there is no such child.</summary>
    public bool SetInt(string name, int value)
    {
        if (Child(name) is not { } c) return false;
        c.Data = BitConverter.GetBytes(value);
        return true;
    }

    /// <summary>A texture path, without its NUL.</summary>
    public string Text()
    {
        var d = Data ?? [];
        int end = Array.IndexOf(d, (byte)0);
        return Encoding.ASCII.GetString(d, 0, end < 0 ? d.Length : end);
    }

    internal static string NameOf(ReadOnlySpan<byte> tag)
    {
        Span<byte> reversed = stackalloc byte[4];
        tag[..4].CopyTo(reversed);
        reversed.Reverse();
        return Encoding.ASCII.GetString(reversed).Trim('\0');
    }

    private static byte[] TagOf(string name)
    {
        var tag = new byte[4];
        for (int i = 0; i < name.Length && i < 4; i++) tag[name.Length - 1 - i] = (byte)name[i];
        return tag;
    }

    private int ContentSize() => Children == null ? Data?.Length ?? 0 : Children.Sum(c => 8 + Round4(c.ContentSize()));

    private void WriteContent(Stream to)
    {
        if (Children == null)
        {
            var data = Data ?? [];
            to.Write(data);
            int n = Round4(data.Length) - data.Length;
            to.Write(pad.Length == n ? pad : new byte[n]);
            return;
        }
        foreach (var c in Children)
        {
            to.Write(c.tag);
            to.Write(BitConverter.GetBytes(c.ContentSize()));
            c.WriteContent(to);
        }
    }

    private static List<AvfxTree>? ParseChildren(byte[] file, int start, int end, string path, ref int left)
    {
        var list = new List<AvfxTree>();
        int o = start;
        while (end - o >= 8)
        {
            if (--left < 0) return null;
            var chunk = new AvfxTree(file[o..(o + 4)]);
            int size = BitConverter.ToInt32(file, o + 4), body = o + 8;
            if (size < 0 || size > end - body) return null;
            int padded = Round4(size);
            if (padded > end - body) return null;
            string childPath = path.Length == 0 ? chunk.Name : path + "/" + chunk.Name;
            var children = size >= 8 && padded == size && ShouldExpand(childPath)
                ? ParseChildren(file, body, body + size, childPath, ref left) : null;
            if (left < 0) return null;
            if (children != null) chunk.Children = children;
            else
            {
                chunk.Data = file[body..(body + size)];
                chunk.pad = file[(body + size)..(body + padded)];
            }
            list.Add(chunk);
            o = body + padded;
        }
        return o == end ? list : null;
    }

    private static bool ShouldExpand(string path)
    {
        if (Expand.Contains(path)) return true;
        int slash = path.LastIndexOf('/');
        return slash > 0 && Expand.Contains(path[..slash] + "/*");
    }

    private static int Round4(int value) => (value + 3) & ~3;
}
