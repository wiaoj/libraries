using Wiaoj.Primitives.Snowflake;

namespace Wiaoj.Primitives.Tests.Unit.Snowflake;

public sealed class SnowflakeDriftPolicyTests {
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(2000, false)]
    [InlineData(2000, true)]
    public async Task Frozen_clock_exhausts_the_exact_budget_then_resumes_in_order(long maxDrift, bool noSleep) {
        var now = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        ProbeClock clock = new(now);
        SnowflakeOptions options = new() { NodeId = 7, SequenceBits = 1, MaxDriftMs = maxDrift, TimeProvider = clock };
        Assert.Equal(2000, new SnowflakeOptions().MaxDriftMs);
        SnowflakeGenerator production = new(options);
        ISnowflakeGenerator experimental = noSleep ? new SnowflakeDiagnosticNoSleep(options) : new SnowflakeDiagnosticDefault(options);

        long prior = -1;
        for(int offset = 0; offset <= maxDrift; offset++) {
            for(int sequence = 0; sequence < 2; sequence++) {
                SnowflakeId originalId = production.NextId();
                SnowflakeId comparison = experimental.NextId();
                Assert.Equal(originalId, comparison);
                Assert.True(originalId.Value > prior);
                prior = originalId.Value;
                Assert.Equal(new SnowflakeMetadata(now.AddMilliseconds(offset), 7, sequence), production.Decode(originalId));
            }
        }

        clock.Arm();
        Task<SnowflakeId> pending = Task.Factory.StartNew(experimental.NextId, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try {
            await clock.RepeatedRead.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted);
        }
        finally {
            // Always unblock the dedicated thread even when the assertion fails.
            clock.AdvanceOneMillisecond();
        }

        SnowflakeId resumed = await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(resumed.Value > prior);
        Assert.Equal(production.NextId(), resumed);
        Assert.Equal(new SnowflakeMetadata(now.AddMilliseconds(maxDrift + 1), 7, 0), production.Decode(resumed));
        Assert.Equal(1L, noSleep ? ((SnowflakeDiagnosticNoSleep)experimental).DriftWaits : ((SnowflakeDiagnosticDefault)experimental).DriftWaits);
    }

    private sealed class ProbeClock(DateTimeOffset now) : TimeProvider {
        private long _ticks = now.UtcTicks;
        private int _reads;
        private int _armed;
        internal TaskCompletionSource RepeatedRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Arm() => Volatile.Write(ref this._armed, 1);
        internal void AdvanceOneMillisecond() => Interlocked.Add(ref this._ticks, TimeSpan.TicksPerMillisecond);
        public override DateTimeOffset GetUtcNow() {
            long ticks = Volatile.Read(ref this._ticks);
            if(Volatile.Read(ref this._armed) == 1 && Interlocked.Increment(ref this._reads) == 2)
                this.RepeatedRead.TrySetResult();
            return new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }
}
