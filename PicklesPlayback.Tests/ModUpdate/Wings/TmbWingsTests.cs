using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;
using W = PicklesPlayback.Tests.Support.WingFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Wings;

/// <summary>Taking the old wing event out of one dance (docs/adr/0005).</summary>
public class TmbWingsTests
{
    [Theory] // [EDGE-old-dance-wings-1]
    [InlineData("vfx/pickles18.avfx", true)]
    [InlineData("VFX\\Pickles18.AVFX", true)]
    [InlineData("/vfx/pickles18.avfx", true)]
    [InlineData("vfx/custom/pickles18.avfx", false)]
    [InlineData("vfx/pickles180.avfx", false)]
    [InlineData("", false)]
    public void IsWingPath_ExactPathOnly(string path, bool expected) => Assert.Equal(expected, TmbWings.IsWingPath(path));

    [Theory] // [AC-old-dance-wings-2] [EDGE-old-dance-wings-1]
    [InlineData("vfx/pickles18.avfx")]
    [InlineData("VFX\\pickles18.avfx")]
    public void SurvivingEntriesUnchanged(string spelling)
    {
        WingItem[] own = [new("C042"), new("C012", "vfx/guitar.avfx", 7), new("C010", "face_smile"), new("C063", "sound/x.scd")];
        byte[] clean = W.Tmb([W.Anim, own, .. W.Block]);
        Assert.Equal(clean, TmbWings.Strip(W.Tmb([W.Anim, own, .. W.OldBlock(spelling)]), W.DjSet()));
        Assert.False(TmbWings.FiresWings(new TmbTimeline(clean)));
    }

    [Fact] // [EDGE-old-dance-wings-15]
    public void DoubledBlock_OnlyTheWingGoes() =>
        Assert.Equal(W.Tmb([W.Anim, .. W.Block, .. W.Block]), TmbWings.Strip(W.Tmb([W.Anim, .. W.OldBlock(), .. W.Block]), W.DjSet()));

    [Theory] // [EDGE-old-dance-wings-2]
    [InlineData("own track")]
    [InlineData("async")]
    [InlineData("two events")]
    [InlineData("outside the block")]
    [InlineData("no DJ effects known")]
    public void Ambiguous_Refused(string kind)
    {
        WingItem[][] tracks = kind switch
        {
            "own track" => [[W.Wing], .. W.Block],
            "async" => [W.Block[0], [W.Dj[3], new("C173", W.Wing), W.Dj[4]]],
            "two events" => [W.Block[0], [W.Dj[3], W.Wing, W.Wing]],
            "outside the block" => [[W.Wing, "vfx/guitar.avfx"], .. W.Block],
            _ => W.OldBlock(),
        };
        byte[] tmb = W.Tmb([W.Anim, .. tracks]);
        Assert.True(TmbWings.FiresWings(new TmbTimeline(tmb)));
        Assert.Throws<WingFormatException>(() => TmbWings.Strip(tmb, kind == "no DJ effects known" ? [] : W.DjSet()));
    }

    [Theory] // [EDGE-old-dance-wings-3]
    [InlineData("unclaimed bytes")]
    [InlineData("broken path")]
    [InlineData("empty path")]
    [InlineData("not ASCII")]
    public void UnsafeRebuild_Refused(string kind)
    {
        string own = kind switch { "empty path" => "", "not ASCII" => "vfx/caf\u00e9.avfx", _ => "vfx/guitar.avfx" };
        byte[] tmb = W.Tmb([W.Anim, [own], .. W.OldBlock()]);
        if (kind == "unclaimed bytes")
        {
            tmb = [.. tmb, .. new byte[29]];
            BitConverter.GetBytes(tmb.Length).CopyTo(tmb, 4);
        }
        if (kind == "broken path")
        {
            var t = new TmbTimeline(tmb);
            BitConverter.GetBytes(4).CopyTo(tmb, t.Entries.First(e => e.Magic == "C012").Body + 12);   // into the entries
        }
        Assert.Throws<WingFormatException>(() => TmbWings.Strip(tmb, W.DjSet()));
    }

    [Fact] // [EDGE-old-dance-wings-13]
    public void DjEffects_IgnoreWingsAndADancesOwn()
    {
        var old = Enumerable.Range(0, 3).Select(i => new TmbTimeline(W.Tmb([W.Anim, [$"vfx/own{i}.avfx"], .. W.OldBlock()]))).ToList();
        Assert.Equal(W.Dj.Order(), TmbWings.DjEffects(old).Order());
        Assert.Empty(TmbWings.DjEffects([]));
    }
}
