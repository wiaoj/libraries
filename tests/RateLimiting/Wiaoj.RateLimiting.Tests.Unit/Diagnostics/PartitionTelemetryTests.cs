using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;

namespace Wiaoj.RateLimiting.Tests.Unit.Diagnostics;

[Trait("Category", "Unit")]
[Trait("Component", "Diagnostics")]
[Trait("Feature", "PartitionTelemetry")]
public sealed class PartitionTelemetryTests {
    private const string SensitivePartition = "fixture:user@example.test/tenant-opaque";

    [Fact]
    public async Task AdmissionAndFallbackDoNotExportPartitionOrProviderException() {
        RecordingLogger<FixedWindowRateLimiter> decisions = new();
        ServiceCollection services = new();
        services.AddSingleton<ILogger<FixedWindowRateLimiter>>(decisions);
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojRateLimiting(rate => rate.AddPolicy("fixture", policy => policy.UseFixedWindow(1, TimeSpan.FromMinutes(1))));
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.True((await limiter.TryAcquireAsync("fixture", SensitivePartition, 1, ct)).IsAllowed);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded,
            (await limiter.TryAcquireAsync("fixture", SensitivePartition, 1, ct)).RejectionReason);
        Assert.Equal([1001, 1002], decisions.Events.Select(entry => entry.Id));
        Assert.Contains(decisions.Events[1].Fields, field =>
            field.Key == "Reason" && Equals(field.Value, RateLimitRejectionReason.QuotaExceeded));
        AssertPrivate(decisions.Events);

        RecordingLogger<ResilientRateLimiter> fallbackLogs = new();
        ResilientRateLimiter fallback = new(new FaultingAlgorithm(), fallbackLogs);
        Assert.True((await fallback.TryAcquireAsync(SensitivePartition, 1, ct)).IsAllowed);
        Assert.Equal(1007, Assert.Single(fallbackLogs.Events).Id);
        AssertPrivate(fallbackLogs.Events);
    }

    [Fact]
    public async Task QueuedCancellationKeepsTheEventButNotThePartition() {
        var clock = new FakeTimeProvider();
        RecordingLogger<LeakyBucketQueueRateLimiter> logs = new();
        LeakyBucketQueueRateLimiter queue = new(2, TimeSpan.FromSeconds(2), clock, logs);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Assert.True((await queue.TryAcquireAsync(SensitivePartition, 1, cancellation.Token)).IsAllowed);
        Task<RateLimitDecision> queued = queue.TryAcquireAsync(SensitivePartition, 1, cancellation.Token).AsTask();
        Assert.False(queued.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);

        Assert.Equal([1001, 1003, 1006], logs.Events.Select(entry => entry.Id));
        Assert.Contains(logs.Events[1].Fields, field => field.Key == "WaitDurationMs");
        AssertPrivate(logs.Events);
    }

    private static void AssertPrivate(IEnumerable<CapturedLog> events) {
        Assert.All(events, entry => {
            Assert.Null(entry.Error);
            Assert.DoesNotContain(SensitivePartition, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(entry.Fields, field => field.Key == "Key" ||
                (field.Value?.ToString()?.Contains(SensitivePartition, StringComparison.Ordinal) ?? false));
        });
    }

    private sealed record CapturedLog(int Id, string Message, Exception? Error, KeyValuePair<string, object?>[] Fields);

    private sealed class RecordingLogger<T> : ILogger<T> {
        internal List<CapturedLog> Events { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(state);
            this.Events.Add(new(eventId.Id, formatter(state, exception), exception, fields.ToArray()));
        }
    }

    private sealed class FaultingAlgorithm : IRateLimitAlgorithm {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            throw new TimeoutException($"Diagnostic canary: {key}");
    }
}
