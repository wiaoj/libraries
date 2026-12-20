using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Diagnostics;

namespace Wiaoj.Resilience.Tests.Unit.Diagnostics;

[Collection(ResilienceTracingCollection.Name)]
public sealed class ResilienceOperationCorrelationTests {
    [Fact]
    public async Task Concurrent_logical_operations_correlate_with_their_own_physical_attempts() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string prefix = "correlation-" + Guid.NewGuid().ToString("N");
        using var capture = new TraceCapture();
        var attemptsByTrace = new ConcurrentDictionary<ActivityTraceId, int>();
        IResiliencePipeline pipeline = ResiliencePipeline.Builder
            .AddRetry(new RetryStrategy(new RetryOptions {
                MaxRetryAttempts = 2,
                Delay = TimeSpan.Zero,
                Jitter = Percentage.Zero
            }, new FakeTimeProvider()))
            .Build();

        Task[] executions = Enumerable.Range(0, 32).Select(n => Task.Run(async () => {
            int plannedFailures = n % 3;
            await pipeline.ExecuteWithinAsync(prefix + ":" + n, _ => {
                ActivityTraceId traceId = Activity.Current!.TraceId;
                int attempt = attemptsByTrace.AddOrUpdate(traceId, 1, static (_, current) => current + 1);
                return attempt <= plannedFailures
                    ? ValueTask.FromException<int>(new InvalidOperationException("transient"))
                    : ValueTask.FromResult(attempt);
            }, TimeSpan.FromSeconds(5), new FakeTimeProvider(), ct);
        }, ct)).ToArray();
        await Task.WhenAll(executions);

        Activity[] retries = capture.Stopped
            .Where(static activity => activity.OperationName == RetryTracing.ExecuteActivityName)
            .Where(activity => activity.GetTagItem(RetryTracing.Tags.Key) is string key
                && key.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(32, retries.Length);
        foreach(Activity retry in retries) {
            Activity boundary = Assert.Single(capture.Stopped, activity =>
                activity.OperationName == ResilienceTracing.PipelineBoundaryActivityName
                && activity.TraceId == retry.TraceId);
            Assert.Equal(boundary.SpanId, retry.ParentSpanId);

            int physicalAttempts = attemptsByTrace[retry.TraceId];
            Assert.InRange(physicalAttempts, 1, 3);
            Assert.Equal(physicalAttempts - 1, retry.Events.Count(e => e.Name == RetryTracing.AttemptEventName));
            Assert.Equal(physicalAttempts - 1, retry.GetTagItem(RetryTracing.Tags.Attempts));
        }
    }

    private sealed class TraceCapture : IDisposable {
        private readonly ActivityListener _listener;

        public TraceCapture() {
            this._listener = new ActivityListener {
                ShouldListenTo = static source =>
                    source.Name is ResilienceTracing.SourceName or RetryTracing.SourceName,
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => {
                    if(activity.Source.Name is ResilienceTracing.SourceName or RetryTracing.SourceName) {
                        this.Stopped.Enqueue(activity);
                    }
                }
            };
            ActivitySource.AddActivityListener(this._listener);
        }

        public ConcurrentQueue<Activity> Stopped { get; } = new();

        public void Dispose() => this._listener.Dispose();
    }
}
