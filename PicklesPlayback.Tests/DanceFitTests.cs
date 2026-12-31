using PicklesPlayback.Library;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Where a dance stands at a venue's booth (docs/design/dances-and-vfx.md, "Standing at a venue's booth").</summary>
public class DanceFitTests
{
    private static MoveOutcome Move(byte[] havok, out float shift) => DanceFit.Move(havok, out shift);

    [Theory] // [AC-venue-dance-place-1]
    [InlineData(Fmt.Interleaved, 0.1f)]
    [InlineData(Fmt.Predictive, 0.1f)]
    [InlineData(Fmt.Quantized, 0.1f)]
    [InlineData(Fmt.Interleaved, 0.6f)]
    [InlineData(Fmt.Predictive, 0.6f)]
    [InlineData(Fmt.Quantized, 0.6f)]
    public void HipsReachTheFront(Fmt format, float front)
    {
        byte[] havok = HavokFixtures.Make(format, front);
        var (height, forward) = DanceFit.Hips(havok);
        Assert.Equal((front, front - 0.3f, 0.9f, 1.1f), (forward.Max, forward.Min, height.Min, height.Max), Near);
        Assert.Equal(MoveOutcome.Moved, Move(havok, out float shift));
        Assert.Equal(DanceFit.Front - front, shift, 0.001f);
        var (height2, forward2) = DanceFit.Hips(havok);
        Assert.Equal((0.32f, 0.02f, height.Min, height.Max), (forward2.Max, forward2.Min, height2.Min, height2.Max), Near);
    }

    private static bool Near((float, float, float, float) a, (float, float, float, float) b) =>
        Math.Abs(a.Item1 - b.Item1) < 0.001 && Math.Abs(a.Item2 - b.Item2) < 0.001 && Math.Abs(a.Item3 - b.Item3) < 0.001 && Math.Abs(a.Item4 - b.Item4) < 0.001;

    [Theory] // [AC-venue-dance-place-4]
    [InlineData(0.343f, false)]   // [milk] Bibbidiba
    [InlineData(0.292f, false)]
    [InlineData(0.348f, false)]
    [InlineData(0.288f, true)]
    [InlineData(0.352f, true)]
    public void WithinThreeCentimetres_StandsRight(float front, bool moved)
    {
        byte[] havok = HavokFixtures.Make(Fmt.Predictive, front), before = [.. havok];
        Assert.Equal(moved ? MoveOutcome.Moved : MoveOutcome.StandsRight, Move(havok, out _));
        Assert.Equal(!moved, havok.SequenceEqual(before));
    }

    [Theory] // [AC-venue-dance-place-7]
    [InlineData(Fmt.Interleaved, 5)]
    [InlineData(Fmt.Predictive, 1)]
    [InlineData(Fmt.Quantized, 1)]
    public void OnlyTheHipsForwardFloatsChange(Fmt format, int floats)
    {
        byte[] havok = HavokFixtures.Make(format), before = [.. havok];
        var forward = DanceFit.Hips(havok).Forward;
        Assert.Equal(floats, forward.Count);
        Assert.Equal(MoveOutcome.Moved, Move(havok, out float shift));
        for (int i = 0; i < floats; i++)
        {
            int at = forward.At + i * forward.Stride;
            Assert.Equal(BitConverter.ToSingle(before, at) + shift, BitConverter.ToSingle(havok, at));
            before.AsSpan(at, 4).CopyTo(havok.AsSpan(at));
        }
        Assert.Equal(before, havok);
    }

    [Theory] // [AC-venue-dance-place-9]
    [InlineData(Fmt.Interleaved)]
    [InlineData(Fmt.Predictive)]
    [InlineData(Fmt.Quantized)]
    public void LowDance_NotMoved(Fmt format)
    {
        byte[] low = HavokFixtures.Make(format, bottom: 0.58f, top: 0.9f), before = [.. low];
        Assert.Equal(MoveOutcome.Low, Move(low, out _));
        Assert.Equal(before, low);
        Assert.Equal(MoveOutcome.Moved, Move(HavokFixtures.Make(format, bottom: 0.62f, top: 0.9f), out _));
    }

    [Theory] // [EDGE-venue-dance-place-3]
    [InlineData(-0.5f, 0.4f)]
    [InlineData(1.2f, -0.4f)]
    public void FarDance_MovedByTheLimit(float front, float by)
    {
        Assert.Equal(MoveOutcome.Moved, Move(HavokFixtures.Make(Fmt.Predictive, front), out float shift));
        Assert.Equal(by, shift);
    }

    public static TheoryData<string> Unsupported => new("spline", "two animations", "none", "blend", "fixed range", "no hips", "hips twice", "no list",
        "outside p", "outside q", "nan", "far", "no tracks", "frames cut", "not a tagfile");

    [Theory] // [EDGE-venue-dance-place-4]
    [MemberData(nameof(Unsupported))]
    public void UnsupportedAnimation_Refused(string what)
    {
        byte[] F(Fmt f, Action<HavokFixtures> c) => HavokFixtures.Make(f, change: c);
        byte[] havok = what switch
        {
            "spline" => F(Fmt.Interleaved, f => f.Class = "hkaSplineCompressedAnimation"),
            "two animations" => F(Fmt.Interleaved, f => f.Animations = 2),
            "none" => F(Fmt.Interleaved, f => f.Animations = 0),
            "blend" => F(Fmt.Interleaved, f => f.BlendHint = 1),
            "fixed range" => F(Fmt.Predictive, f => f.HipsFixedRange = true),
            "no hips" => F(Fmt.Interleaved, f => f.Bones = [3, 4, 2]),
            "hips twice" => F(Fmt.Interleaved, f => f.Bones = [3, 1, 1]),
            "no list" => F(Fmt.Interleaved, f => f.Bones = null),
            "outside p" => F(Fmt.Predictive, f => f.IndexOutside = true),
            "outside q" => F(Fmt.Quantized, f => f.IndexOutside = true),
            "nan" => F(Fmt.Interleaved, f => f.Front = float.NaN),
            "far" => F(Fmt.Quantized, f => f.Front = 11),
            "no tracks" => F(Fmt.Interleaved, f => f.Tracks = 0),
            "frames cut" => F(Fmt.Interleaved, f => f.Tracks = 4),
            _ => new byte[64],
        };
        Assert.Equal(MoveOutcome.Unreadable, Move(havok, out _));
    }

    [Fact] // [EDGE-venue-dance-place-5]
    public void ResultMustReadBack()
    {
        byte[] havok = HavokFixtures.Make(Fmt.Quantized, change: f => f.StepIsMinimum = true);
        Assert.InRange(DanceFit.Hips(havok).Forward.Max, 0.6f, 0.7f);   // it reads; the edit changes its range
        Assert.Equal(MoveOutcome.Unreadable, Move(havok, out _));
    }

    [Fact] // [AC-venue-dance-place-1]
    public void QuantizedStepIsNegative_FurthestEndStillFound()
    {
        byte[] havok = HavokFixtures.Make(Fmt.Quantized, change: f => (f.Front, f.Back) = (f.Back, f.Front));
        Assert.Equal(0.1f, DanceFit.Hips(havok).Forward.Max, 0.001f);
        Assert.Equal(MoveOutcome.Moved, Move(havok, out _));
        Assert.Equal(0.32f, DanceFit.Hips(havok).Forward.Max, 0.001f);
    }

    [Theory] // [EDGE-venue-dance-place-15]
    [InlineData(1, 2, 3)]
    [InlineData(2, 3, 1)]
    public void TracksInAnotherOrder_RightTrackFound(params int[] bones)
    {
        foreach (var format in Enum.GetValues<Fmt>())
        {
            byte[] havok = HavokFixtures.Make(format, change: f => f.Bones = bones.Select(b => (long)b).ToArray());
            Assert.Equal(0.1f, DanceFit.Hips(havok).Forward.Max, 0.001f);
            Assert.Equal(MoveOutcome.Moved, Move(havok, out _));
        }
    }

    [Theory] // [EDGE-venue-dance-place-20]
    [InlineData(true)]
    [InlineData(false)]
    public void RootBoneOrOwnMotion_Refused(bool root)
    {
        foreach (var format in Enum.GetValues<Fmt>())
            Assert.Equal(MoveOutcome.Unreadable, Move(HavokFixtures.Make(format, change: f => { if (root) f.Bones = [0, 1, 2]; else f.Motion = 1; }), out _));
    }

    [Theory] // [EDGE-venue-dance-place-21]
    [InlineData(Fmt.Interleaved, 0.4f, "Low")]
    [InlineData(Fmt.Interleaved, 0.9f, "Moved")]
    [InlineData(Fmt.Quantized, 0.4f, "Low")]
    [InlineData(Fmt.Quantized, 0.9f, "Moved")]
    [InlineData(Fmt.Predictive, 0.9f, "Unreadable")]
    public void ConstantHeight(Fmt format, float height, string expected) =>
        Assert.Equal(expected, Move(HavokFixtures.Make(format, bottom: height, change: f => f.ConstantHeight = true), out _).ToString());

    [Fact] // [AC-venue-dance-place-7]
    public void PapFile_TellsWhereTheAnimationIs()
    {
        byte[] havok = HavokFixtures.Make(Fmt.Quantized), pap = HavokFixtures.Dance(havok);
        var file = PapFile.Parse(pap);
        Assert.Equal((havok.Length, 1), (pap.AsSpan(file.Havok).Length, file.Animations));
        Assert.Equal(havok, pap.AsSpan(file.Havok).ToArray());
    }
}
