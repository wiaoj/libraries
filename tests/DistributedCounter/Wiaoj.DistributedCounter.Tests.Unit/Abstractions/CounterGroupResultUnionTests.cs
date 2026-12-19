using Xunit;

namespace Wiaoj.DistributedCounter.Tests.Unit.Abstractions;

public sealed class CounterGroupResultUnionTests {
    private static readonly CounterKey Key = new("union-key");

    [Fact]
    public void LimitDefaultIsAnUnspecifiedRejectionWithoutAKey() {
        CounterGroupLimitResult result = default;

        Assert.False(result.IsAllowed);
        Assert.True(result.HasValue);
        CounterGroupLimitRejection rejection = Assert.IsType<CounterGroupLimitRejection>(result.Value);
        Assert.Equal(CounterGroupLimitRejectionReason.Unspecified, rejection.Reason);
        Assert.Equal(default, rejection.Key);
        Assert.Equal(rejection, result.Rejection);
        Assert.False(result.TryGetValue(out CounterGroupLimitApplied _));
        Assert.True(result.TryGetValue(out CounterGroupLimitRejection extracted));
        Assert.Equal(rejection, extracted);
    }

    [Fact]
    public void LimitAppliedCaseRoundTrips() {
        CounterGroupLimitResult result = new CounterGroupLimitApplied();

        Assert.True(result.IsAllowed);
        Assert.True(result.HasValue);
        Assert.IsType<CounterGroupLimitApplied>(result.Value);
        Assert.Null(result.Rejection);
        Assert.True(result.TryGetValue(out CounterGroupLimitApplied _));
        Assert.False(result.TryGetValue(out CounterGroupLimitRejection _));
    }

    [Fact]
    public void LimitRejectionCaseRoundTripsAndRejectsAnUnspecifiedReason() {
        CounterGroupLimitRejection rejection = new(Key, CounterGroupLimitRejectionReason.CeilingExceeded);
        CounterGroupLimitResult result = rejection;

        Assert.False(result.IsAllowed);
        Assert.Equal(rejection, result.Rejection);
        Assert.Equal(rejection, Assert.IsType<CounterGroupLimitRejection>(result.Value));
        Assert.False(result.TryGetValue(out CounterGroupLimitApplied _));
        Assert.True(result.TryGetValue(out CounterGroupLimitRejection extracted));
        Assert.Equal(rejection, extracted);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CounterGroupLimitResult(new CounterGroupLimitRejection(Key, CounterGroupLimitRejectionReason.Unspecified)));
    }

    [Fact]
    public void LimitCasesAreMatchableWithTypePatterns() {
        static string Describe(CounterGroupLimitResult result) => result switch {
            CounterGroupLimitApplied => "applied",
            CounterGroupLimitRejection rejection => rejection.Reason.ToString(),
            _ => "unknown"
        };

        Assert.Equal("applied", Describe(new CounterGroupLimitApplied()));
        Assert.Equal("Unspecified", Describe(default));
        Assert.Equal("Int64Overflow",
            Describe(new CounterGroupLimitRejection(Key, CounterGroupLimitRejectionReason.Int64Overflow)));
    }

    [Fact]
    public void TransferDefaultIsAnUnspecifiedRejectionWithoutAKey() {
        CounterTransferResult result = default;

        Assert.False(result.IsCommitted);
        Assert.True(result.HasValue);
        CounterTransferRejection rejection = Assert.IsType<CounterTransferRejection>(result.Value);
        Assert.Equal(CounterTransferRejectionReason.Unspecified, rejection.Reason);
        Assert.Equal(default, rejection.Key);
        Assert.Equal(rejection, result.Rejection);
        Assert.False(result.TryGetValue(out CounterTransferApplied _));
        Assert.True(result.TryGetValue(out CounterTransferRejection extracted));
        Assert.Equal(rejection, extracted);
    }

    [Fact]
    public void TransferAppliedCaseRoundTrips() {
        CounterTransferResult result = new CounterTransferApplied();

        Assert.True(result.IsCommitted);
        Assert.True(result.HasValue);
        Assert.IsType<CounterTransferApplied>(result.Value);
        Assert.Null(result.Rejection);
        Assert.True(result.TryGetValue(out CounterTransferApplied _));
        Assert.False(result.TryGetValue(out CounterTransferRejection _));
    }

    [Theory]
    [InlineData(CounterTransferRejectionReason.Int64Overflow)]
    [InlineData(CounterTransferRejectionReason.SourceMissing)]
    [InlineData(CounterTransferRejectionReason.FloorNotMet)]
    [InlineData(CounterTransferRejectionReason.CeilingExceeded)]
    public void TransferRejectionCaseRoundTrips(CounterTransferRejectionReason reason) {
        CounterTransferRejection rejection = new(Key, reason);
        CounterTransferResult result = rejection;

        Assert.False(result.IsCommitted);
        Assert.Equal(rejection, result.Rejection);
        Assert.Equal(rejection, Assert.IsType<CounterTransferRejection>(result.Value));
        Assert.False(result.TryGetValue(out CounterTransferApplied _));
        Assert.True(result.TryGetValue(out CounterTransferRejection extracted));
        Assert.Equal(rejection, extracted);
    }

    [Fact]
    public void TransferRejectsAnUnspecifiedReason() {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CounterTransferResult(new CounterTransferRejection(Key, CounterTransferRejectionReason.Unspecified)));
    }

    [Fact]
    public void TransferCasesAreMatchableWithTypePatterns() {
        static string Describe(CounterTransferResult result) => result switch {
            CounterTransferApplied => "applied",
            CounterTransferRejection rejection => rejection.Reason.ToString(),
            _ => "unknown"
        };

        Assert.Equal("applied", Describe(new CounterTransferApplied()));
        Assert.Equal("Unspecified", Describe(default));
        Assert.Equal("SourceMissing",
            Describe(new CounterTransferRejection(Key, CounterTransferRejectionReason.SourceMissing)));
    }
}
