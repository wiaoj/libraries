using Wiaoj.DistributedCounter.Internal.Memory;
using Wiaoj.DistributedCounter.Testing;
using Wiaoj.DistributedCounter.Tests.Contracts;

namespace Wiaoj.DistributedCounter.Tests.Unit.Memory;

public sealed class CounterIntegerContractTests {
    private static ICounterStorage Create(bool fake) => fake ? new FakeCounterStorage() : new InMemoryCounterStorage();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Atomic_and_batch_replies_are_exact(bool fake) =>
        CounterIntegerContract.Atomic_and_batch_replies_are_exact(Create(fake), Ct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Unconditional_increment_keeps_an_existing_ttl(bool fake) =>
        CounterIntegerContract.Unconditional_increment_keeps_an_existing_ttl(Create(fake), Ct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Cas_checks_adjacent_utc_ticks(bool fake) =>
        CounterIntegerContract.Cas_checks_adjacent_utc_ticks_and_preserves_failed_ttl(Create(fake), Ct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Limits_comparison_and_headroom_are_exact(bool fake) =>
        CounterIntegerContract.Limits_comparison_and_headroom_are_exact(Create(fake), Ct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Overflow_cannot_change_a_key_or_ttl(bool fake) =>
        CounterIntegerContract.Overflow_cannot_change_a_key_or_refresh_ttl(Create(fake), typeof(OverflowException), Ct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Batch_failure_is_not_a_transaction(bool fake) =>
        CounterIntegerContract.Batch_failure_is_not_a_transaction(Create(fake), typeof(OverflowException), false, Ct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Signed_limits_support_full_width_operands(bool fake) =>
        CounterIntegerContract.Signed_limits_support_full_width_operands(Create(fake), Ct);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Guarded_arithmetic_agrees_with_checked_wide_model(bool fake) =>
        CounterIntegerContract.Guarded_arithmetic_agrees_with_checked_wide_model(Create(fake), Ct);
}
