using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using PicklesPlayback.ModUpdate.Wings;

namespace PicklesPlayback.Library;

/// <summary>
/// The animation part of a .pap: a Havok binary tagfile, a self-describing stream of class layouts and objects
/// (docs/design/dances-and-vfx.md, "Standing at a venue's booth"). The files are other people's, so nothing in one is trusted:
/// the limits are fixed, whatever the file's size, and are charged before anything is allocated. Pure.
/// </summary>
internal sealed class HavokTagfile
{
    public const int MaxItems = 262_144, MaxMembers = 256, MaxTypes = 1_024, MaxDepth = 32, MaxString = 4_096;

    /// <summary>Raw bytes, floats or vectors, left where they are: <paramref name="Count"/> elements of <paramref name="Size"/> bytes.</summary>
    public readonly record struct Block(int At, int Count, int Size);

    /// <param name="Values">Block, long, string, List&lt;long&gt; (also references), List&lt;string&gt;, Obj or List&lt;Obj&gt;. A default isn't in it.</param>
    public sealed record Obj(string Class, IReadOnlyDictionary<string, object> Values);

    public IReadOnlyList<Obj> Objects { get; }

    private HavokTagfile(List<Obj> objects) => Objects = objects;

    /// <summary>Throws <see cref="WingFormatException"/>, and nothing else.</summary>
    public static HavokTagfile Read(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith(Magic)) throw new WingFormatException("not a tagfile");
        var r = new Reader(data);
        r.Run();
        return new HavokTagfile(r.Objects);
    }

    private static ReadOnlySpan<byte> Magic => [0x1E, 0x0D, 0xB0, 0xCA, 0xCE, 0xFA, 0x11, 0xD0];

    private const int TagInfo = 1, TagType = 2, TagObject = 3, TagRemember = 4, TagEnd = 7;
    private const int Byte = 1, Int = 2, Real = 3, Vec4 = 4, Vec16 = 7, Reference = 8, Struct = 9, Text = 10, Kind = 0x0F, Array = 0x10, Tuple = 0x20;

    private sealed record Member(string Name, int Type, int Count, string? Class);
    private sealed record Layout(string Name, Member[] Members);   // the inherited ones first

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private readonly List<string> strings = ["", ""];
        private readonly List<Layout> types = [];                  // numbered from 1
        private readonly Dictionary<string, Layout> byName = new(StringComparer.Ordinal);
        private int at = Magic.Length, items, depth;
        public readonly List<Obj> Objects = [];

        public void Run()
        {
            while (true)
                switch (ReadInt())
                {
                    case TagInfo:
                        long version = ReadInt();
                        if (version is < 1 or > 5) throw Bad();
                        if (version < 4) break;
                        ReadString();   // the SDK; then a few bytes of unknown layout, up to the first class layout
                        for (int guard = 0; Peek() != TagType << 1; at++) if (++guard > 32) throw Bad();
                        break;
                    case TagType: ReadType(); break;
                    case TagObject:
                    case TagRemember:
                        Objects.Add(ReadObject(types[Index(ReadInt() - 1, types.Count)]));
                        break;
                    case TagEnd:
                    case -1:
                        return;
                    default: throw Bad();
                }
        }

        private void ReadType()
        {
            string name = ReadString();
            ReadInt();   // its version
            long parent = ReadInt(), own = ReadInt();
            if (types.Count >= MaxTypes || own is < 0 or > MaxMembers) throw Bad();
            Member[] inherited = parent == 0 ? [] : types[Index(parent - 1, types.Count)].Members;   // so it is an earlier one
            if (inherited.Length + own > MaxMembers) throw Bad();
            Charge(1 + inherited.Length + own);
            var members = new Member[inherited.Length + own];
            inherited.CopyTo(members, 0);
            for (int i = inherited.Length; i < members.Length; i++)
            {
                string member = ReadString();
                long type = ReadInt();
                if (type is < 0 or > (Kind | Array | Tuple)) throw Bad();
                long count = (type & Tuple) != 0 ? ReadInt() : 0;
                if (count is < 0 or > MaxItems) throw Bad();
                members[i] = new Member(member, (int)type, (int)count, (type & Kind) is Reference or Struct ? ReadString() : null);
            }
            var layout = new Layout(name, members);
            types.Add(layout);
            byName.TryAdd(name, layout);
        }

        private Obj ReadObject(Layout type)
        {
            if (++depth > MaxDepth) throw Bad();
            Charge(1 + type.Members.Length);
            var there = Bits(type.Members.Length);
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < type.Members.Length; i++)
                if (IsSet(there, i)) values[type.Members[i].Name] = ReadMember(type.Members[i]);
            depth--;
            return new Obj(type.Name, values);
        }

        private object ReadMember(Member m)
        {
            int kind = m.Type & Kind;
            if ((m.Type & Array) != 0) return ReadArray(kind, m.Class, ReadInt());
            if ((m.Type & Tuple) != 0) return ReadArray(kind, m.Class, m.Count);
            return kind switch
            {
                Byte => (long)data[Take(1)],
                Int or Reference => ReadInt(),
                Real or (>= Vec4 and <= Vec16) => Raw(1, SizeOf(kind)),
                Struct => ReadObject(Named(m.Class)),
                Text => ReadString(),
                _ => throw Bad(),
            };
        }

        private object ReadArray(int kind, string? cls, long count)
        {
            if (count < 0) throw Bad();
            switch (kind)
            {
                case Byte or Real or (>= Vec4 and <= Vec16): return Raw(count, SizeOf(kind));
                case Int or Reference:
                    Charge(count);
                    if (kind == Int) ReadInt();   // the elements' size
                    if (count > data.Length - at) throw Bad();   // each takes a byte at least
                    var numbers = new List<long>((int)count);
                    for (long i = 0; i < count; i++) numbers.Add(ReadInt());
                    return numbers;
                case Text:
                    Charge(count);
                    var texts = new List<string>();
                    for (long i = 0; i < count; i++) texts.Add(ReadString());
                    return texts;
                case Struct: return ReadStructs(Named(cls), count);
                default: throw Bad();
            }
        }

        // Stored member by member, each for all elements. An element may take no bytes at all, so the charge is the only limit.
        private List<Obj> ReadStructs(Layout type, long count)
        {
            if (++depth > MaxDepth) throw Bad();
            if (count > MaxItems) throw Bad();
            Charge(count * (1 + type.Members.Length));
            var there = Bits(type.Members.Length);
            var values = new Dictionary<string, object>[(int)count];
            for (int i = 0; i < values.Length; i++) values[i] = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int m = 0; m < type.Members.Length; m++)
            {
                if (!IsSet(there, m)) continue;
                var member = type.Members[m];
                if ((member.Type & (Array | Tuple)) != 0)
                {
                    foreach (var v in values) v[member.Name] = ReadMember(member);
                    continue;
                }
                object column = ReadArray(member.Type & Kind, member.Class, count);
                for (int i = 0; i < values.Length; i++)
                    values[i][member.Name] = column switch
                    {
                        Block b => new Block(b.At + i * b.Size, 1, b.Size),
                        List<long> l => l[i],
                        List<string> l => l[i],
                        _ => ((List<Obj>)column)[i],
                    };
            }
            depth--;
            var all = new List<Obj>(values.Length);
            foreach (var v in values) all.Add(new Obj(type.Name, v));
            return all;
        }

        private static int SizeOf(int kind) => kind switch { Byte => 1, Real => 4, _ => 16 * (kind - Vec4 + 1) };

        private readonly Layout Named(string? cls) => cls != null && byName.TryGetValue(cls, out var t) ? t : throw Bad();

        private Block Raw(long count, int size)
        {
            if (count > (data.Length - at) / size) throw Bad();
            return new Block(Take((int)count * size), (int)count, size);
        }

        private ReadOnlySpan<byte> Bits(int count) => data.Slice(Take((count + 7) / 8), (count + 7) / 8);
        private static bool IsSet(ReadOnlySpan<byte> bits, int i) => (bits[i / 8] >> (i % 8) & 1) != 0;

        private string ReadString()
        {
            long n = ReadInt();
            if (n <= 0) return strings[Index(-n, strings.Count)];
            if (n > MaxString) throw Bad();
            Charge(1 + n / 16);
            string s = Encoding.Latin1.GetString(data.Slice(Take((int)n), (int)n));
            strings.Add(s);
            return s;
        }

        // The first byte: the sign, six bits, and whether more follow; then seven bits each.
        private long ReadInt()
        {
            int b = data[Take(1)];
            bool negative = (b & 1) != 0;
            long v = b >> 1 & 0x3F;
            for (int shift = 6; (b & 0x80) != 0; shift += 7)
            {
                if (shift > 55) throw Bad();   // nine bytes
                b = data[Take(1)];
                v |= (long)(b & 0x7F) << shift;
            }
            return negative ? -v : v;
        }

        private readonly int Peek() => at < data.Length ? data[at] : throw Bad();

        private int Take(int n)
        {
            if (n > data.Length - at) throw Bad();
            at += n;
            return at - n;
        }

        private void Charge(long n)
        {
            if (n > MaxItems - items) throw Bad();
            items += (int)n;
        }

        private static int Index(long i, int count) => i >= 0 && i < count ? (int)i : throw Bad();
        private static WingFormatException Bad() => new("an animation this app can't read");
    }
}
