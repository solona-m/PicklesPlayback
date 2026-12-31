using PicklesPlayback.Library;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The DJ mods' effect calls, added to a dance that lacks them (docs/design/dances-and-vfx.md, "The DJ mod's effects on other dances").</summary>
public class DjEffectsTests
{
    /// <summary>Entries that all point at one list (floats) or one path: small on disk, gigabytes to copy or read.</summary>
    internal static byte[] Overlapping(int effects, bool path)
    {
        byte[] tmb = WingFixtures.Tmb([Enumerable.Repeat((WingItem)"vfx/x.avfx", effects).ToArray()]);
        const int shared = 1 << 20;
        byte[] big = [.. tmb, .. Enumerable.Repeat((byte)'a', shared), 0];
        BitConverter.TryWriteBytes(big.AsSpan(4), big.Length);
        var t = new TmbTimeline(big);
        int at = path ? tmb.Length : t.EntriesEnd;   // the lists claim the whole pool, or its unread bytes alone would refuse the file
        foreach (var e in t.Entries.Where(e => e.Magic == "C012"))
            foreach (var f in e.Fields.Where(f => f.Kind == (path ? TmbFieldKind.String : TmbFieldKind.Floats)))
            {
                BitConverter.TryWriteBytes(big.AsSpan(e.Body + f.At), at - e.Body);
                if (!path) BitConverter.TryWriteBytes(big.AsSpan(e.Body + f.CountAt), (big.Length - at) / 4);
            }
        return big;
    }

    [Theory] // [EDGE-cued-dance-vfx-2]
    [InlineData(600, false)]
    [InlineData(600, true)]
    [InlineData(5000, false)]
    public void OverlappingData_RefusedWithoutCopyingIt(int effects, bool path)
    {
        byte[] tmb = Overlapping(effects, path);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<WingFormatException>(() => DjEffects.AddTo(tmb, wings: true));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32 << 20);
    }

    private const string Stone = "sound/stonefly.scd";

    private static WingItem Snd(int loop, short time) => new("C063", Stone, Loop: loop, Time: time);
    private static byte[] Tmb(params WingItem[] items) => WingFixtures.Tmb(WingFixtures.Anim, items, []);
    private static TmbTimeline Added(byte[] timeline, bool wings = true) => new(DjEffects.AddTo(timeline, wings)!);
    private static List<TmbEntry> Effects(TmbTimeline t) => t.Entries.Where(e => TmbTimeline.IsEffect(e.Magic)).ToList();
    private static List<string> Paths(TmbTimeline t) => Effects(t).Select(t.EffectPath).ToList();
    private static short Time(TmbTimeline t, string path) => BitConverter.ToInt16(t.Bytes, Effects(t).Single(e => t.EffectPath(e) == path).Body + 2);

    [Fact] // [AC-cued-dance-vfx-1]
    public void Add_KeepsEveryOriginalEntry_AndLayoutRules()
    {
        var before = new TmbTimeline(Tmb("vfx/mine.avfx", Snd(-1, 0), new("C042")));
        var t = Added(before.Bytes);
        Assert.Equal(DjEffects.Slots.Prepend("vfx/mine.avfx"), Paths(t));
        // Ids are 1, 2, 3… and no track follows an item.
        Assert.Equal(Enumerable.Range(1, t.Entries.Count - 2), t.Entries.Where(e => TmbTimeline.HasId(e.Magic)).Select(e => (int)e.Id));
        Assert.True(t.Entries.ToList().FindLastIndex(e => e.Magic == TmbTimeline.Track) < t.Entries.ToList().FindIndex(e => e.Magic == "C009"));
        Assert.Equal(0, t.UnclaimedBytes());
        // Every track is the actor's, and every item is on one track.
        var actor = t.Entries.Single(e => e.Magic == TmbTimeline.Actor);
        var tracks = t.Entries.Where(e => e.Magic == TmbTimeline.Track).ToList();
        Assert.Equal(tracks.Select(e => e.Id), t.Ids(actor));
        Assert.Equal([1, 3, 0, 5, 2, 12, 14], tracks.Select(e => t.Ids(e).Length));
        Assert.Equal(t.Entries.SkipWhile(e => e.Magic != "C009").Select(e => e.Id), tracks.SelectMany(e => t.Ids(e)));
        // The old items' own data.
        foreach (var (old, now) in before.Entries.SkipWhile(e => e.Magic != "C009").Zip(t.Entries.SkipWhile(e => e.Magic != "C009")))
        {
            Assert.Equal(old.Magic, now.Magic);
            foreach (var f in old.Fields) Assert.Equal(before.Data(old, f).ToArray(), t.Data(now, f).ToArray());
        }
    }

    [Fact] // [AC-cued-dance-vfx-1]
    public void Add_ThenRemove_GivesTheOriginalBytes()
    {
        var before = Tmb("vfx/mine.avfx", Snd(-1, 0));
        var t = Added(before);
        var calls = Effects(t).Where(e => DjEffects.Slots.Contains(t.EffectPath(e))).ToList();
        var ids = calls.Select(e => e.Id).ToHashSet();
        var drop = calls.Concat(t.Entries.Where(e => e.Magic == TmbTimeline.Track && t.Ids(e) is { Length: > 0 } i && i.All(ids.Contains))).Select(e => e.Offset).ToHashSet();
        Assert.Equal(before, TmbRemoval.Remove(t, drop));
        Assert.Equal(TmbRemoval.Remove(new TmbTimeline(before), []), TmbAppend.Add(new TmbTimeline(before), [[], []]));
    }

    [Fact] // [AC-cued-dance-vfx-1]
    public void Block_HasThePublishedValues()
    {
        // The bodies every Pickles V5.0.7 and V6.588 dance has, without their id and pointers.
        const string common = "00000100" + "1E000000" + "0000000000000000" + "0100FFFF0200FFFF" + "0000000003000000" + "0000000003000000" + "0000000003000000" + "0000000004000000" + "0300000000000000";
        string third = common.Replace("0100FFFF0200FFFF", "0100FFFFFFFFFF00");
        var t = Added(Tmb("vfx/mine.avfx"));
        foreach (var e in Effects(t).Where(e => t.EffectPath(e) != "vfx/mine.avfx"))
        {
            var body = t.Bytes[e.Body..(e.Offset + e.Size)];
            foreach (int at in new[] { 0, 1, 12, 13, 14, 15, 24, 25, 26, 27, 32, 33, 34, 35, 40, 41, 42, 43, 48, 49, 50, 51 }) body[at] = 0;
            Assert.Equal(t.EffectPath(e) == "vfx/pickles3.avfx" ? third : common, Convert.ToHexString(body));
            float[][] data = e.Fields.Skip(1).Select(f => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(t.Data(e, f)).ToArray()).ToArray();
            Assert.Equal([[1, 1, 1], [0, 0, 0], [0, 0, 0], [1, 1, 1, 1]], data);
        }
        Assert.Equal(33, DjEffects.Slots.Count);
        Assert.Equal(["vfx/alinapickle1.avfx", "vfx/alinapickle2.avfx", "vfx/alinasexy.avfx", "vfx/alinasexy2.avfx", .. Enumerable.Range(2, 29).Select(n => $"vfx/pickles{n}.avfx")],
                     DjEffects.Slots);
        Assert.DoesNotContain(DjEffects.Slots, s => s.Contains("bpm"));   // would play the song twice
    }

    [Theory] // [AC-cued-dance-vfx-3]
    [InlineData("vfx/pickles2.avfx", true)]
    [InlineData("VFX\\Pickles31.AVFX", true)]
    [InlineData("vfx/pickles.avfx", false)]
    [InlineData("vfx/pickles-2.avfx", false)]
    [InlineData("vfx/picklesjar.avfx", false)]
    [InlineData("vfx/alinasexy.avfx", false)]
    public void HasSlots_AnyPicklesNumber_AnyCase_NothingAdded(string path, bool has)
    {
        Assert.Equal(has, DjEffects.HasSlots(new TmbTimeline(Tmb(path))));
        Assert.Equal(has, DjEffects.AddTo(Tmb(path), wings: true) == null);
    }

    [Fact] // [EDGE-cued-dance-vfx-1]
    public void PartialBlock_OnlyMissingCallsAdded()
    {
        var paths = Paths(Added(Tmb("vfx/AlinaSexy.avfx", "vfx/alinapickle1.avfx")));
        Assert.Equal(DjEffects.Slots.Count, paths.Count);
        Assert.Single(paths, p => p.Equals("vfx/alinasexy.avfx", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [AC-cued-dance-vfx-8]
    public void WithoutWings_OnlyThatCallIsLeftOut() =>
        Assert.Equal(DjEffects.Slots.Where(s => s != DjEffects.Wings), Paths(Added(Tmb(Snd(-1, 0)), wings: false)));

    [Theory] // [EDGE-cued-dance-vfx-24]
    [InlineData(-1, 0, 0)]
    [InlineData(-1, 1, 1)]
    [InlineData(-1, 7, 7)]
    [InlineData(466, 0, 1)]   // of a set length: an effect, or music that isn't replaced
    public void Spotlight_StartsWithOwnLoopingSound_ElseFrameOne(int loop, short time, short expected)
    {
        var t = Added(Tmb(Snd(loop, time)));
        Assert.Equal(expected, Time(t, "vfx/alinapickle2.avfx"));
        Assert.Equal(1, Time(t, "vfx/pickles16.avfx"));
        Assert.Equal(1, Time(Added(Tmb("vfx/mine.avfx")), "vfx/alinapickle2.avfx"));
    }

    [Theory] // [EDGE-cued-dance-vfx-2]
    [InlineData("actor")]
    [InlineData("pool")]
    [InlineData("path")]
    [InlineData("items")]
    [InlineData("size")]
    public void UnsafeTimeline_Refused(string why)
    {
        byte[] bytes = Tmb(why == "path" ? "" : "vfx/mine.avfx");
        if (why == "actor") bytes = [.. Replace(bytes, "TMAC", "XXAC")];
        if (why == "pool") { bytes = [.. bytes, .. new byte[TmbTimeline.PoolSlack + 1]]; BitConverter.GetBytes(bytes.Length).CopyTo(bytes, 4); }
        if (why == "items") bytes = Tmb(Enumerable.Repeat<WingItem>("vfx/mine.avfx", 1000).ToArray());
        if (why == "size") bytes = bytes[..^1];
        Assert.Throws<WingFormatException>(() => DjEffects.AddTo(bytes, wings: true));
    }

    private static byte[] Replace(byte[] bytes, string from, string to)
    {
        int at = bytes.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(from));
        System.Text.Encoding.ASCII.GetBytes(to).CopyTo(bytes, at);
        return bytes;
    }
}
