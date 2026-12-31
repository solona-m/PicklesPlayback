using System.Text;
using PicklesPlayback.ModUpdate.Wings;

namespace PicklesPlayback.Tests.Support;

/// <summary>One item of a synthetic track; a plain string is an effect (C012).</summary>
internal sealed record WingItem(string Magic, string Path = "", float Seed = 1, int Loop = 0, short Time = 0)
{
    public static implicit operator WingItem(string effect) => new("C012", effect);
}

/// <summary>Made-up dances in the real layout: an actor, tracks, items and the three pools, in a .pap.</summary>
internal static class WingFixtures
{
    public const string Wing = "vfx/pickles18.avfx";
    public static readonly string[] Dj = ["vfx/a1.avfx", "vfx/a2.avfx", "vfx/a3.avfx", "vfx/pickles17.avfx", "vfx/pickles19.avfx", "vfx/pickles20.avfx"];
    public static HashSet<string> DjSet() => new(Dj, StringComparer.OrdinalIgnoreCase);

    public static string Loop(string race) => $"chara/human/{race}/animation/a0001/bt_common/emote/dance_male_loop.pap";
    public static string Start(string race) => $"chara/human/{race}/animation/a0001/bt_common/emote/dance_male_start.pap";

    public static WingItem[] Anim => [new("C009", "cbem_custom")];
    public static WingItem[][] Block => [[Dj[0], Dj[1], Dj[2]], [Dj[3], Dj[4], Dj[5]]];

    /// <summary>The block with the wings inside its last track, as before V6.588.</summary>
    public static WingItem[][] OldBlock(string wing = Wing) => [Block[0], [Dj[3], new("C012", wing, 9), Dj[4], Dj[5]]];

    public static byte[] Dance(params WingItem[][] tracks) => Pap(Tmb([Anim, .. tracks]));

    /// <summary>A dance of the player's with its own effect <paramref name="own"/> and the old block.</summary>
    public static byte[] Old(string own = "vfx/mine.avfx") => Dance([[own], .. OldBlock()]);
    public static byte[] Clean(string own = "vfx/mine.avfx") => Dance([[own], .. Block]);

    private static readonly Dictionary<string, (int Size, int Path)> Shapes = new()
    {
        ["C009"] = (24, 12), ["C010"] = (40, 24), ["C012"] = (72, 12), ["C063"] = (32, 12), ["C173"] = (68, 12), ["C042"] = (20, -1),
    };

    public static byte[] Tmb(params WingItem[][] tracks)
    {
        var entries = new List<byte[]>();
        var pointers = new List<(int Entry, int Field, int Section, byte[] Data)>();
        short next = 1;
        int Entry(string magic, int size, bool hasId = true)
        {
            var e = new byte[size];
            Encoding.ASCII.GetBytes(magic).CopyTo(e, 0);
            BitConverter.GetBytes(size).CopyTo(e, 4);
            if (hasId) BitConverter.GetBytes(next++).CopyTo(e, 8);
            entries.Add(e);
            return entries.Count - 1;
        }
        void Ids(int entry, int field, int count, IReadOnlyCollection<short> ids)
        {
            BitConverter.GetBytes(ids.Count).CopyTo(entries[entry], 8 + count);
            pointers.Add((entry, field, 1, ids.SelectMany(BitConverter.GetBytes).ToArray()));
        }

        Entry("TMDH", 16);
        pointers.Add((Entry("TMPP", 12, hasId: false), 0, 2, "face\0"u8.ToArray()));
        int list = Entry("TMAL", 16, hasId: false);
        Ids(list, 0, 4, [next]);
        int actor = Entry("TMAC", 28);
        short first = next;
        Ids(actor, 12, 16, tracks.Select((_, i) => (short)(first + i)).ToArray());
        short item = (short)(first + tracks.Length);
        foreach (var track in tracks)
        {
            Ids(Entry("TMTR", 24), 4, 8, track.Select((_, i) => (short)(item + i)).ToArray());
            item += (short)track.Length;
        }
        foreach (var it in tracks.SelectMany(t => t))
        {
            var (size, path) = Shapes[it.Magic];
            int e = Entry(it.Magic, size);
            if (path < 0) { BitConverter.GetBytes(0x01020304).CopyTo(entries[e], 16); continue; }
            if (it.Magic == "C012")
                for (int f = 0; f < 4; f++)
                {
                    BitConverter.GetBytes(3).CopyTo(entries[e], 8 + 28 + f * 8);
                    pointers.Add((e, 24 + f * 8, 0, Enumerable.Range(0, 3).SelectMany(n => BitConverter.GetBytes(it.Seed + f + n / 10f)).ToArray()));
                }
            BitConverter.GetBytes(it.Time).CopyTo(entries[e], 8 + 2);
            if (it.Magic == "C063") BitConverter.GetBytes(it.Loop).CopyTo(entries[e], 8 + 4);
            pointers.Add((e, path, 2, Encoding.Latin1.GetBytes(it.Path + "\0")));
        }

        var starts = new List<int>();
        int poolAt = 12;
        foreach (var e in entries) { starts.Add(poolAt); poolAt += e.Length; }
        var pool = new List<byte>();
        var strings = new Dictionary<string, int>();
        foreach (var (entry, field, section, data) in pointers.OrderBy(f => f.Section))
        {
            int target = poolAt + pool.Count;
            if (section == 2 && !strings.TryAdd(Convert.ToHexString(data), target)) target = strings[Convert.ToHexString(data)];
            else pool.AddRange(data);
            BitConverter.GetBytes(target - starts[entry] - 8).CopyTo(entries[entry], 8 + field);
        }
        return [.. "TMLB"u8, .. BitConverter.GetBytes(poolAt + pool.Count), .. BitConverter.GetBytes(entries.Count), .. entries.SelectMany(e => e), .. pool];
    }

    /// <summary>A .pap with one animation and some made-up havok bytes, unless given (<see cref="HavokFixtures"/>).</summary>
    public static byte[] Pap(byte[] timeline, byte[]? animation = null, short count = 1)
    {
        const int info = 0x1A, length = 64;
        int havok = info + count * 40;
        animation ??= Enumerable.Range(0, length).Select(i => (byte)(i * 7)).ToArray();
        int footer = havok + animation.Length;
        var pap = new byte[footer];
        "pap "u8.CopyTo(pap);
        BitConverter.GetBytes(0x00020001).CopyTo(pap, 0x04);
        BitConverter.GetBytes(count).CopyTo(pap, 0x08);
        BitConverter.GetBytes((short)101).CopyTo(pap, 0x0A);
        BitConverter.GetBytes(info).CopyTo(pap, 0x0E);
        BitConverter.GetBytes(havok).CopyTo(pap, 0x12);
        BitConverter.GetBytes(footer).CopyTo(pap, 0x16);
        animation.CopyTo(pap, havok);
        return [.. pap, .. timeline];
    }

    public static int Count(byte[] pap, string path)
    {
        var t = new TmbTimeline(PapFile.Parse(pap).Timeline);
        return t.Entries.Count(e => TmbTimeline.IsEffect(e.Magic) && t.EffectPath(e).Equals(path, StringComparison.OrdinalIgnoreCase));
    }
}
