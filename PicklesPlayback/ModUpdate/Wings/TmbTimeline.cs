using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PicklesPlayback.ModUpdate.Wings;

internal enum TmbFieldKind { String, Ids, Floats }

/// <summary>A pointer in an entry's body into the pool; lists have their length at <paramref name="CountAt"/>. Both count from the body.</summary>
internal readonly record struct TmbField(int At, TmbFieldKind Kind, int CountAt = -1);

/// <summary>One entry: a 4-letter type, its size and a body. Without <paramref name="Fields"/> it is one this app doesn't know, and is only ever copied.</summary>
internal sealed record TmbEntry(string Magic, int Offset, int Size, short Id, IReadOnlyList<TmbField> Fields)
{
    public int Body => Offset + TmbTimeline.EntryHeader;
}

/// <summary>
/// A TMB timeline: ["TMLB"][size][entry count][entries][pool]. Pool pointers count from their entry's body. Only the few
/// entry types of a dance are known. Ported from the Playlist Editor's TmbBinary (docs/adr/0005).
/// </summary>
internal sealed class TmbTimeline
{
    public const int Header = 12, EntryHeader = 8;
    public const string Actor = "TMAC", Track = "TMTR", Effect = "C012", AsyncEffect = "C173";

    /// <summary>Unclaimed pool bytes a healthy file may have: the few real ones with any have 2 to 12.</summary>
    public const int PoolSlack = 16;

    /// <summary>By type and exact size: another size is another layout, and is treated as unknown.</summary>
    private static readonly Dictionary<string, (int Size, TmbField[] Fields)> Known = new()
    {
        ["TMDH"] = (16, []),
        ["TMPP"] = (12, [new(0, TmbFieldKind.String)]),
        ["TMAL"] = (16, [new(0, TmbFieldKind.Ids, 4)]),
        [Actor] = (28, [new(12, TmbFieldKind.Ids, 16)]),
        [Track] = (24, [new(4, TmbFieldKind.Ids, 8)]),
        ["C002"] = (28, [new(16, TmbFieldKind.String)]),
        ["C009"] = (24, [new(12, TmbFieldKind.String)]),
        ["C010"] = (40, [new(24, TmbFieldKind.String)]),
        [Effect] = (72, [new(12, TmbFieldKind.String), new(24, TmbFieldKind.Floats, 28), new(32, TmbFieldKind.Floats, 36),
                         new(40, TmbFieldKind.Floats, 44), new(48, TmbFieldKind.Floats, 52)]),
        ["C063"] = (32, [new(12, TmbFieldKind.String)]),
        [AsyncEffect] = (68, [new(12, TmbFieldKind.String)]),
    };

    public byte[] Bytes { get; }
    public IReadOnlyList<TmbEntry> Entries { get; }
    public int EntriesEnd { get; }

    /// <summary>Every entry but these two starts its body with its id; ids run 1, 2, 3… in file order.</summary>
    public static bool HasId(string magic) => magic is not ("TMPP" or "TMAL");

    public static bool IsSkeleton(string magic) => magic is "TMDH" or "TMPP" or "TMAL" or Actor;

    public static bool IsEffect(string magic) => magic is Effect or AsyncEffect;

    /// <summary>Its string is a file the game loads; an empty one crashes the game. (TMPP's is only a name.)</summary>
    private static bool HasPath(string magic) => magic is "C002" or "C009" or "C010" or "C063" || IsEffect(magic);

    /// <summary>Finds every entry. Throws when the file disagrees with itself.</summary>
    public TmbTimeline(byte[] tmb)
    {
        if (tmb.Length < Header || Encoding.ASCII.GetString(tmb, 0, 4) != "TMLB") throw new WingFormatException("not a timeline");
        int count = BitConverter.ToInt32(tmb, 8);
        if (BitConverter.ToInt32(tmb, 4) != tmb.Length || count < 0 || count > (tmb.Length - Header) / EntryHeader)
            throw new WingFormatException("wrong timeline size");
        var entries = new List<TmbEntry>(count);
        int at = Header;
        for (int i = 0; i < count; i++)
        {
            if (at + EntryHeader > tmb.Length) throw new WingFormatException("an entry is outside the timeline");
            string magic = Encoding.ASCII.GetString(tmb, at, 4);
            int size = BitConverter.ToInt32(tmb, at + 4);
            if (size < EntryHeader || size > tmb.Length - at) throw new WingFormatException("an entry has a wrong size");
            short id = size >= EntryHeader + 4 ? BitConverter.ToInt16(tmb, at + EntryHeader) : (short)0;
            entries.Add(new TmbEntry(magic, at, size, id, Known.TryGetValue(magic, out var k) && k.Size == size ? k.Fields : []));
            at += size;
        }
        Bytes = tmb;
        Entries = entries;
        EntriesEnd = at;
    }

    public int Int(TmbEntry e, int at) => BitConverter.ToInt32(Bytes, e.Body + at);

    /// <summary>What a field points at, raw (a string without its NUL). Throws unless all of it is in the pool.</summary>
    public ReadOnlySpan<byte> Data(TmbEntry e, TmbField f)
    {
        long at = (long)e.Body + Int(e, f.At);
        if (at < EntriesEnd || at > Bytes.Length) throw new WingFormatException("a pointer is outside the pool");
        if (f.Kind == TmbFieldKind.String)
        {
            int end = Array.IndexOf(Bytes, (byte)0, (int)at);
            return end < 0 ? throw new WingFormatException("an unterminated string") : Bytes.AsSpan((int)at, end - (int)at);
        }
        long size = (long)Int(e, f.CountAt) * (f.Kind == TmbFieldKind.Floats ? 4 : 2);
        if (size < 0 || at + size > Bytes.Length) throw new WingFormatException("a list is outside the pool");
        return Bytes.AsSpan((int)at, (int)size);
    }

    public string Text(TmbEntry e, TmbField f) => Encoding.ASCII.GetString(Data(e, f));

    public short[] Ids(TmbEntry e, TmbField f) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(Data(e, f)).ToArray();

    /// <summary>The items of a track, or the tracks of an actor.</summary>
    public short[] Ids(TmbEntry e) => e.Fields.Count > 0 && e.Fields[0].Kind == TmbFieldKind.Ids ? Ids(e, e.Fields[0]) : [];

    /// <summary>The path an effect entry plays; empty for one of an unknown layout.</summary>
    public string EffectPath(TmbEntry e) => e.Fields.Count > 0 ? Text(e, e.Fields[0]) : "";

    /// <summary>Entries whose file the game couldn't load: no path, an empty one, or a broken pointer.</summary>
    public IEnumerable<TmbEntry> BrokenPaths() => Entries.Where(e => HasPath(e.Magic) && e.Fields.Any(f =>
    {
        try { return f.Kind == TmbFieldKind.String && Data(e, f).IsEmpty; }
        catch (WingFormatException) { return true; }
    }));

    /// <summary>A stranger's file can have thousands of entries that all point at the same megabytes. Throws for one whose data
    /// would take far more than its size to read or copy; no real timeline comes near.</summary>
    public void RequireReasonable()
    {
        const int maxEntries = 4096;
        if (Entries.Count > maxEntries) throw new WingFormatException("too many entries");
        long left = PapFile.MaxTimeline;
        foreach (var e in Entries)
            foreach (var f in e.Fields)
            {
                try { left -= Data(e, f).Length; }
                catch (WingFormatException) { continue; }   // whoever needs it finds out
                if (left < 0) throw new WingFormatException("its entries share too much data");
            }
    }

    /// <summary>Pool bytes no known field points at: something here has a pointer this app doesn't know.</summary>
    public int UnclaimedBytes()
    {
        var claimed = new bool[Bytes.Length + 1];
        foreach (var e in Entries)
            foreach (var f in e.Fields)
                try { claimed.AsSpan(e.Body + Int(e, f.At), Data(e, f).Length + (f.Kind == TmbFieldKind.String ? 1 : 0)).Fill(true); }
                catch (WingFormatException) { /* claims nothing */ }
        return claimed.AsSpan(EntriesEnd, Bytes.Length - EntriesEnd).Count(false);
    }
}
