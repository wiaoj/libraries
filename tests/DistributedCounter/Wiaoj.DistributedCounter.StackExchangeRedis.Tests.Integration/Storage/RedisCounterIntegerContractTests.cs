using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Wiaoj.DistributedCounter.Tests.Contracts;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisCounterIntegerContractTests(RedisTestFixture fixture) {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly RedisCounterStorage _storage = new(fixture.Connection);

    [Fact] public Task Atomic_and_batch_replies_are_exact() =>
        CounterIntegerContract.Atomic_and_batch_replies_are_exact(this._storage, Ct);

    [Fact] public Task Unconditional_increment_keeps_an_existing_ttl() =>
        CounterIntegerContract.Unconditional_increment_keeps_an_existing_ttl(this._storage, Ct);

    [Fact] public Task Cas_checks_adjacent_utc_ticks() =>
        CounterIntegerContract.Cas_checks_adjacent_utc_ticks_and_preserves_failed_ttl(this._storage, Ct);

    [Fact] public Task Limits_comparison_and_headroom_are_exact() =>
        CounterIntegerContract.Limits_comparison_and_headroom_are_exact(this._storage, Ct);

    [Fact] public Task Overflow_cannot_change_a_key_or_ttl() =>
        CounterIntegerContract.Overflow_cannot_change_a_key_or_refresh_ttl(this._storage, typeof(RedisServerException), Ct);

    [Fact] public Task Batch_failure_is_not_a_transaction() =>
        CounterIntegerContract.Batch_failure_is_not_a_transaction(this._storage, typeof(RedisServerException), true, Ct);

    [Fact] public Task Signed_limits_support_full_width_operands() =>
        CounterIntegerContract.Signed_limits_support_full_width_operands(this._storage, Ct);

    [Fact]
    public Task Guarded_arithmetic_agrees_with_checked_wide_model() =>
        CounterIntegerContract.Guarded_arithmetic_agrees_with_checked_wide_model(this._storage, Ct);
}
