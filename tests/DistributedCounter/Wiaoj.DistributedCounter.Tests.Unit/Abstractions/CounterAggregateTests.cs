using Microsoft.Extensions.DependencyInjection;
using System.Collections;
using System.Numerics;

namespace Wiaoj.DistributedCounter.Tests.Unit.Abstractions;

public sealed class CounterAggregateTests {
    [Fact]
    public async Task DistinctOrdinalNamesAreReadOnceOverOneBatchAndMissingContributesZero() {
        var service = new BatchService(new() { ["a"] = -4, ["A"] = 3, ["b"] = 8 });
        var names = new SingleEnumeration(["a", "missing", "A", "a", "b", "missing"]);

        CounterAggregate result = await service.GetAggregateAsync(names, TestContext.Current.CancellationToken);

        Assert.Equal(new CounterAggregate(4, 7, -4, 8), result);
        Assert.Equal(1, service.Calls);
        Assert.Equal(new[] { "A", "a", "b", "missing" }, service.Names.Order(StringComparer.Ordinal));
        Assert.Equal(new CounterAggregate(2, -4, -4, 0),
            await service.GetAggregateAsync(["a", "missing"], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EmptyInputDoesNotReadAndRealZeroContributesAsZero() {
        var service = new BatchService(new() { ["zero"] = 0 });
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(default(CounterAggregate), await service.GetAggregateAsync([], ct));
        Assert.Equal(0, service.Calls);
        Assert.Equal(new CounterAggregate(2, 0, 0, 0), await service.GetAggregateAsync(["missing", "zero"], ct));
    }

    [Fact]
    public async Task ExactSumMatchesBigIntegerReferenceEvenWhenPartialInt64SumsWouldOverflow() {
        var ct = TestContext.Current.CancellationToken;
        long[] numbers = [long.MaxValue, long.MaxValue, -long.MaxValue, long.MinValue, 17, -2];
        Dictionary<string, CounterValue> data = numbers.Select((value, index) => (value, index))
            .ToDictionary(row => $"counter:{row.index}", row => new CounterValue(row.value), StringComparer.Ordinal);
        var service = new BatchService(data);
        long expected = (long)numbers.Aggregate(BigInteger.Zero, (sum, value) => sum + value);

        CounterAggregate first = await service.GetAggregateAsync(data.Keys, ct);
        CounterAggregate reverse = await service.GetAggregateAsync(data.Keys.Reverse(), ct);

        Assert.Equal(new CounterAggregate(numbers.Length, expected, long.MinValue, long.MaxValue), first);
        Assert.Equal(first, reverse);
    }

    [Theory]
    [InlineData(long.MaxValue, 1L)]
    [InlineData(long.MinValue, -1L)]
    public async Task FinalSumOutsideSigned64BitRangeThrows(long edge, long delta) {
        var service = new BatchService(new() { ["edge"] = edge, ["delta"] = delta });
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<OverflowException>(() => service.GetAggregateAsync(["edge", "delta"], ct).AsTask());
    }

    [Fact]
    public async Task InvalidNameAndCancellationDuringEnumerationNeverDispatch() {
        var service = new BatchService(new());
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.GetAggregateAsync(["valid", " "], caller.Token).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAggregateAsync(CancelDuringEnumeration(), caller.Token).AsTask());
        Assert.Equal(0, service.Calls);

        IEnumerable<string> CancelDuringEnumeration() {
            yield return "valid";
            caller.Cancel();
            yield return "second";
        }
    }

    [Fact]
    public async Task CancellationAfterTheBatchDoesNotReturnAnAggregate() {
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var service = new BatchService(new() { ["value"] = 7 }, caller.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetAggregateAsync(["value"], caller.Token).AsTask());
        Assert.Equal(1, service.Calls);
    }

    [Fact]
    public async Task InMemoryAggregateReadsCommittedValuesWithoutFlushingBufferedCounters() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ServiceCollection services = new();
        services.AddDistributedCounter(builder => {
            builder.UseInMemory();
            builder.AddImmediateCounter("immediate");
            builder.AddBufferedCounter("buffered");
        });
        await using ServiceProvider provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var service = provider.GetRequiredService<IDistributedCounterService>();
        await factory.Create("immediate").IncrementAsync(-3, CounterExpiry.Infinite, ct);
        await factory.Create("buffered").IncrementAsync(8, CounterExpiry.Infinite, ct);

        Assert.Equal(new CounterAggregate(2, -3, -3, 0), await service.GetAggregateAsync(["buffered", "immediate"], ct));
        await service.FlushAllAsync(ct);
        Assert.Equal(new CounterAggregate(2, 5, -3, 8), await service.GetAggregateAsync(["buffered", "immediate"], ct));
    }

    private sealed class SingleEnumeration(string[] names) : IEnumerable<string> {
        private bool _enumerated;
        public IEnumerator<string> GetEnumerator() {
            Assert.False(_enumerated);
            _enumerated = true;
            return ((IEnumerable<string>)names).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class BatchService(Dictionary<string, CounterValue> values, Action? afterBatch = null) : IDistributedCounterService {
        public int Calls { get; private set; }
        public string[] Names { get; private set; } = [];

        public ValueTask<CounterValueCollection> GetValuesAsync(IEnumerable<string> counterNames, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Names = [.. counterNames];
            afterBatch?.Invoke();
            return ValueTask.FromResult(new CounterValueCollection(values));
        }

        public ValueTask FlushAllAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask ResetAllAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
