using PicklesPlayback.Gui;
using Xunit;
using static PicklesPlayback.Tests.Support.WaveformFixtures;

namespace PicklesPlayback.Tests.Gui;

public class WaveformShapeTests
{
    [Fact] // [AC-waveform-1]
    public void Columns_MapByTime_MaxPerColumn()
    {
        // 16 buckets over 16 s, peak = bucket index · 10; 4 columns over a 16 s bar → 4 buckets each, max is the last
        var env = Of(16, 16, i => i * 10, i => i * 5);
        var c = WaveformShape.Columns(env, TimeSpan.FromSeconds(16), 4);
        Assert.Equal(4, c.Count);
        float scale = 150;   // max peak (15·10), above the floor
        Assert.Equal(new[] { 30 / scale, 70 / scale, 110 / scale, 150 / scale }, c.Peak);
        Assert.Equal(new[] { 15 / scale, 35 / scale, 55 / scale, 75 / scale }, c.Rms);
    }

    [Fact] // [AC-waveform-1][EDGE-waveform-14]
    public void Columns_EnvelopeShorterThanBar_NothingPastEnd()
    {
        var env = Of(60, 64, _ => 200);
        var c = WaveformShape.Columns(env, TimeSpan.FromSeconds(120), 100);
        Assert.Equal(50, c.Count);
        Assert.All(c.Peak, v => Assert.Equal(1f, v));
    }

    [Fact] // [EDGE-waveform-15]
    public void Columns_EnvelopeLongerThanBar_OnlyBarRange()
    {
        // first half loud, second half quiet; a bar half as long shows only the loud half
        var env = Of(100, 100, i => i < 50 ? 200 : 10);
        var c = WaveformShape.Columns(env, TimeSpan.FromSeconds(50), 25);
        Assert.Equal(25, c.Count);
        Assert.All(c.Peak, v => Assert.Equal(1f, v));
    }

    [Fact] // [EDGE-waveform-16]
    public void Columns_MoreColumnsThanBuckets_NoOutOfRange()
    {
        var env = Of(10, 16, i => i * 16);
        var c = WaveformShape.Columns(env, TimeSpan.FromSeconds(10), 1000);
        Assert.Equal(1000, c.Count);
        Assert.Equal(0f, c.Peak[0]);
        Assert.Equal(1f, c.Peak[^1]);
        Assert.All(c.Peak, v => Assert.InRange(v, 0f, 1f));
    }

    [Fact] // [EDGE-waveform-16]
    public void FewerColumns_MaxAggregation()
    {
        // one spike in a quiet song is never skipped, whatever the width
        var env = Of(100, 1024, i => i == 517 ? 250 : 5);
        foreach (int cols in new[] { 3, 7, 100, 333 })
        {
            var c = WaveformShape.Columns(env, TimeSpan.FromSeconds(100), cols);
            Assert.Contains(1f, c.Peak);
        }
    }

    [Fact] // [EDGE-waveform-17]
    public void Scale_QuietFloor64_SilentZero()
    {
        var quiet = WaveformShape.Columns(Of(10, 16, _ => 32), TimeSpan.FromSeconds(10), 4);
        Assert.All(quiet.Peak, v => Assert.Equal(0.5f, v));   // 32 / 64, not blown up to 1
        var silent = WaveformShape.Columns(Of(10, 16, _ => 0), TimeSpan.FromSeconds(10), 4);
        Assert.All(silent.Peak, v => Assert.Equal(0f, v));
        Assert.All(silent.Rms, v => Assert.False(float.IsNaN(v)));
    }

    [Fact] // [EDGE-waveform-18]
    public void Columns_DegenerateInputs_Empty()
    {
        var env = Of(10, 16, _ => 100);
        Assert.Equal(0, WaveformShape.Columns(env, TimeSpan.Zero, 10).Count);
        Assert.Equal(0, WaveformShape.Columns(env, TimeSpan.FromSeconds(-5), 10).Count);
        Assert.Equal(0, WaveformShape.Columns(env, TimeSpan.FromSeconds(10), 0).Count);
        Assert.Equal(0, WaveformShape.Columns(env, TimeSpan.FromSeconds(10), -3).Count);
        var huge = WaveformShape.Columns(env, TimeSpan.MaxValue, 10);
        Assert.Equal(1, huge.Count);   // only column 0 starts before the envelope's end
        Assert.True(float.IsFinite(huge.Peak[0]) && float.IsFinite(huge.Rms[0]));
    }

    [Theory] // [AC-waveform-3]
    [InlineData(200f, 0f, 0, false)]     // nothing played: even column 0 is unplayed
    [InlineData(200f, 1f, 99, true)]     // all played: the last column too
    [InlineData(200f, 0.5f, 49, true)]   // 200 px at half: centre of column 49 is x = 99 ≤ 100
    [InlineData(200f, 0.5f, 50, false)]  // centre of column 50 is x = 101 > 100
    [InlineData(4f, 0.25f, 0, true)]    // the playhead exactly on column 0's centre (x = 1) counts as played
    [InlineData(200f, -1f, 0, false)]    // clamped
    [InlineData(200f, 2f, 99, true)]     // clamped
    public void Played_ColumnCentreAtOrLeftOfPlayhead(float width, float progress, int column, bool played)
    {
        Assert.Equal(played, WaveformShape.Played(column, width, progress));
    }

    [Fact] // [AC-waveform-2][AC-waveform-4][EDGE-waveform-27]
    public void HitHeight_NoStrip_EqualsToday_WithStrip_CoversStripAndGap()
    {
        Assert.Equal(10 + 2 * 4f, WaveformShape.HitHeight(10, 4, 0));
        Assert.Equal(10 + 3 * 4f + 20, WaveformShape.HitHeight(10, 4, 20));
    }
}
