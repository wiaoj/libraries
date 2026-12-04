namespace Wiaoj.Idempotency.Tests.Unit;

public sealed class InMemorySweepTests {
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sweep_leaves_a_renewed_claim_but_removes_the_unchanged_expired_claim(bool claim) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        TimeSpan ttl = TimeSpan.FromMinutes(1);
        IdempotencyKey renewed = new("renewed");
        IdempotencyKey expired = new("expired");
        IdempotencyKey live = new("live");

        for(int round = 0; round < 50; round++) {
            TestClock clock = new();
            InMemoryIdempotencyStore store = new(clock);
            DateTimeOffset originalExpiry = clock.GetUtcNow() + ttl;
            await store.MarkProcessedAsync(renewed, ttl, ct);
            await store.MarkProcessedAsync(expired, ttl, ct);
            await store.MarkProcessedAsync(live, ttl + ttl + ttl, ct);
            clock.Now = originalExpiry;

            TaskCompletionSource observed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ManualResetEventSlim resume = new(false);
            Task<int> sweep = Task.Run(() => store.SweepExpired(ObservedEntries()), ct);
            int removed;
            try {
                await observed.Task.WaitAsync(Timeout, ct);
                if(claim) {
                    Assert.True(await store.TryMarkProcessedAsync(renewed, ttl, ct));
                } else {
                    await store.MarkProcessedAsync(renewed, ttl, ct);
                }
            }
            finally {
                resume.Set();
                removed = await sweep.WaitAsync(Timeout, ct);
            }

            Assert.Equal(1, removed);
            Assert.True(await store.ContainsAsync(renewed, ct));
            Assert.False(await store.TryMarkProcessedAsync(renewed, ttl, ct));
            Assert.True(await store.ContainsAsync(live, ct));
            Assert.Equal(0, store.SweepExpired());

            // ConcurrentDictionary's enumerator can expose a value it saw before another caller
            // renewed the key. Feed precisely that interleaving to the same sweep logic.
            IEnumerable<KeyValuePair<IdempotencyKey, InMemoryIdempotencyStore.Entry>> ObservedEntries() {
                observed.SetResult();
                if(!resume.Wait(Timeout, ct)) throw new TimeoutException("Renewal did not reach the sweep.");
                yield return new(renewed, new(originalExpiry, Guid.Empty));
                yield return new(expired, new(originalExpiry, Guid.Empty));
                yield return new(live, new(originalExpiry + ttl + ttl, Guid.Empty));
            }
        }
    }

    private sealed class TestClock : TimeProvider {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => this.Now;
    }
}
