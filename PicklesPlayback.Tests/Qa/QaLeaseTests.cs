using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

public class QaLeaseTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("cue-qa-").FullName;
    private DateTimeOffset now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(dir, true);

    private LeaseStore Store() => new(dir, () => now);

    [Fact] // [AC-qa-harness-2]
    public void GrantRenewHeldTakeover()
    {
        var s = Store();
        Assert.Equal(LeaseOutcome.Granted, s.Acquire("a").Outcome);
        Assert.NotNull(s.SetSession("a", "m", "i"));
        Assert.Equal((LeaseOutcome.Held, "a"), (s.Acquire("b").Outcome, s.Acquire("b").Lease.Owner));
        var renewed = s.Acquire("a");
        Assert.Equal((LeaseOutcome.Renewed, "i"), (renewed.Outcome, renewed.Lease.Instance));
        Assert.Null(s.Renew("b"));
        Assert.False(s.Drop("b"));

        now = s.Read()!.Expires;   // the expiry instant itself: over
        Assert.Null(s.Live());
        Assert.Null(s.Renew("a"));
        var (outcome, lease) = s.Acquire("b", 600);
        Assert.Equal(LeaseOutcome.TakenOver, outcome);
        Assert.Null(lease.Instance);   // the last agent's session doesn't pass on
        Assert.Equal(now.AddMinutes(60), lease.Expires);
        Assert.True(s.Drop("b"));
        Assert.Null(s.Read());
    }

    [Fact] // [AC-qa-harness-2]
    public void OwnExpiredLease_StartsAfresh()
    {
        var s = Store();
        s.Acquire("a");
        s.SetSession("a", "m", "i");
        now = now.AddHours(1);
        Assert.Null(s.Acquire("a").Lease.Instance);   // the harness has cleaned up by then: deploy again
    }

    [Fact] // [EDGE-qa-harness-3]
    public void AcquiredAtOnce_OneWinner()
    {
        var outcomes = new LeaseOutcome[8];
        Parallel.For(0, outcomes.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => outcomes[i] = Store().Acquire("agent" + i).Outcome);
        Assert.Single(outcomes, o => o == LeaseOutcome.Granted);
        Assert.Equal(7, outcomes.Count(o => o == LeaseOutcome.Held));
    }

    [Theory] // [EDGE-qa-harness-3]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("{\"Owner\":\"\"}")]
    public void Unreadable_HeldForAnHourFromItsWrite(string text)
    {
        string path = Path.Combine(dir, "lease.json");
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, now.UtcDateTime);
        Assert.Equal(LeaseOutcome.Held, Store().Acquire("a").Outcome);
        now = now.AddMinutes(61);
        Assert.Equal(LeaseOutcome.TakenOver, Store().Acquire("a").Outcome);
    }

    [Fact] // [EDGE-qa-harness-3]
    public void FarFutureExpiry_IsCapped()
    {
        File.WriteAllText(Path.Combine(dir, "lease.json"), "{\"Owner\":\"a\",\"Expires\":\"2999-01-01T00:00:00+00:00\",\"Minutes\":15}");
        Assert.Equal(now.AddMinutes(60), Store().Read()!.Expires);
    }
}
