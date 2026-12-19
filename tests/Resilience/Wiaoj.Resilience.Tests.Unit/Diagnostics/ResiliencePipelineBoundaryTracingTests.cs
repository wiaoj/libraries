using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Resilience.Diagnostics;

namespace Wiaoj.Resilience.Tests.Unit.Diagnostics;

public sealed class ResiliencePipelineBoundaryTracingTests {
    [Fact]
    public async Task Reserved_primary_deadline_and_started_fallback_are_distinct_bounded_decisions() {
        using var capture = new BoundaryCapture(ActivitySamplingResult.AllDataAndRecorded);
        FakeTimeProvider time = new();
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        int fallbackCalls = 0;
        var fallback = ResilienceFallback<int>.WhenException(
            static failure => failure is TimeoutException, (_, _) => {
                fallbackCalls++;
                return ValueTask.FromResult(42);
            });
        Task<int> pending = pipeline.ExecuteWithinAsync("not-a-trace-dimension", async token => {
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
            return 0;
        }, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1), fallback, time,
            TestContext.Current.CancellationToken).AsTask();

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(42, await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(1, fallbackCalls);
        Activity trace = Assert.Single(capture.Stopped);
        Assert.Equal(capture.Root.SpanId, trace.ParentSpanId);
        KeyValuePair<string, object?> deadline = Assert.Single(trace.TagObjects);
        Assert.Equal("resilience.deadline.primary_expired", deadline.Key);
        Assert.Equal(true, deadline.Value);
        ActivityEvent started = Assert.Single(trace.Events);
        Assert.Equal("resilience.fallback.started", started.Name);
        KeyValuePair<string, object?> trigger = Assert.Single(started.Tags);
        Assert.Equal("resilience.fallback.trigger", trigger.Key);
        Assert.Equal("exception", trigger.Value);
    }

    [Fact]
    public async Task Actual_total_deadline_is_not_confused_with_an_application_timeout_exception() {
        using var capture = new BoundaryCapture(ActivitySamplingResult.AllDataAndRecorded);
        var time = new FakeTimeProvider();
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.Build();
        CancellationToken ct = TestContext.Current.CancellationToken;
        var applicationFailure = new TimeoutException("private upstream error");
        Assert.Same(applicationFailure, await Assert.ThrowsAsync<TimeoutException>(() =>
            pipeline.ExecuteWithinAsync("private-key", _ => ValueTask.FromException<int>(applicationFailure),
                TimeSpan.FromSeconds(2), time, ct).AsTask()));

        Task<int> pending = pipeline.ExecuteWithinAsync("private-key", async token => {
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
            return 0;
        }, TimeSpan.FromSeconds(2), time, ct).AsTask();
        time.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Activity[] traces = capture.Stopped.ToArray();
        Assert.Equal(2, traces.Length);
        Assert.Empty(traces[0].TagObjects);
        Assert.Empty(traces[0].Events);
        KeyValuePair<string, object?> deadline = Assert.Single(traces[1].TagObjects);
        Assert.Equal("resilience.deadline.total_expired", deadline.Key);
        Assert.Equal(true, deadline.Value);
        Assert.Empty(traces[1].Events);
    }

    [Fact]
    public async Task Caller_cancellation_after_selection_does_not_emit_fallback_started() {
        using var capture = new BoundaryCapture(ActivitySamplingResult.AllDataAndRecorded);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int fallbackCalls = 0;
        var fallback = ResilienceFallback<int>.WhenResult(_ => {
            caller.Cancel();
            return true;
        }, (_, _) => {
            fallbackCalls++;
            return ValueTask.FromResult(200);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ResiliencePipeline.Empty.ExecuteWithFallbackAsync("no-dimension", _ => ValueTask.FromResult(503),
                fallback, caller.Token).AsTask());

        Assert.Equal(0, fallbackCalls);
        Activity trace = Assert.Single(capture.Stopped);
        Assert.Empty(trace.Events);
        Assert.Empty(trace.TagObjects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Result_fallback_is_correlated_only_with_requested_trace_data(bool recordData) {
        using var capture = new BoundaryCapture(recordData
            ? ActivitySamplingResult.AllDataAndRecorded
            : ActivitySamplingResult.PropagationData);
        int fallbackCalls = 0;
        var fallback = ResilienceFallback<int>.WhenResult(static result => result == 503, (_, _) => {
            fallbackCalls++;
            return ValueTask.FromResult(200);
        });

        int result = await ResiliencePipeline.Empty.ExecuteWithFallbackAsync("private-key", _ => ValueTask.FromResult(503),
            fallback, TestContext.Current.CancellationToken);
        Assert.Equal(200, result);
        Assert.Equal(1, fallbackCalls);
        Activity trace = Assert.Single(capture.Stopped);
        Assert.Empty(trace.TagObjects);
        if(recordData) {
            ActivityEvent started = Assert.Single(trace.Events);
            Assert.Equal("resilience.fallback.started", started.Name);
            KeyValuePair<string, object?> trigger = Assert.Single(started.Tags);
            Assert.Equal("resilience.fallback.trigger", trigger.Key);
            Assert.Equal("result", trigger.Value);
        } else {
            Assert.Empty(trace.Events);
        }
    }

    [Theory]
    [InlineData("sample")]
    [InlineData("start")]
    [InlineData("stop")]
    public async Task Faulty_trace_listener_cannot_replace_success_or_leak_the_boundary_context(string faultAt) {
        using Activity root = new Activity("boundary-fault-root").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var throws = new FaultyObserver(root.TraceId, faultAt);
        Activity? seenByOperation = null;
        var unused = ResilienceFallback<int>.WhenResult(static _ => false, static (_, _) => ValueTask.FromResult(0));

        int actual = await ResiliencePipeline.Empty.ExecuteWithFallbackAsync("operation-key", _ => {
            seenByOperation = Activity.Current;
            return ValueTask.FromResult(42);
        }, unused, TestContext.Current.CancellationToken);

        Assert.Equal(42, actual);
        Assert.Equal(1, throws.Samples);
        if(faultAt == "sample") {
            Assert.Null(throws.StartedSpan);
            Assert.Equal(0, throws.Stops);
        } else {
            Assert.NotNull(throws.StartedSpan);
            Assert.Equal(1, throws.Stops);
        }
        Assert.Same(faultAt == "stop" ? throws.StartedSpan : root, seenByOperation);
        Assert.Same(root, Activity.Current);
    }

    [Fact]
    public async Task Faulty_stop_listener_keeps_original_error_cancellation_and_same_context_disposal() {
        using Activity root = new Activity("boundary-fault-root").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var throws = new FaultyObserver(root.TraceId, "stop");
        using(var scope = ResilienceTracing.StartPipelineBoundary()) {
            Assert.NotNull(scope.Span);
            Assert.Same(scope.Span, Activity.Current);
        }
        // This assertion is deliberately synchronous, independent of async
        // context restoration at the pipeline method boundary.
        Assert.Same(root, Activity.Current);

        var failure = new InvalidOperationException("Original operation failure.");
        var unused = ResilienceFallback<int>.WhenResult(static _ => false, static (_, _) => ValueTask.FromResult(0));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ResiliencePipeline.Empty.ExecuteWithFallbackAsync("operation-key", _ => ValueTask.FromException<int>(failure),
                unused, TestContext.Current.CancellationToken).AsTask()));

        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ResiliencePipeline.Empty.ExecuteWithFallbackAsync("operation-key", _ => {
                caller.Cancel();
                return ValueTask.FromCanceled<int>(caller.Token);
            }, unused, caller.Token).AsTask());

        Assert.Same(root, Activity.Current);
        Assert.Equal(3, throws.Stops);
    }

    private sealed class FaultyObserver : IDisposable {
        private readonly ActivityListener _listener;
        public Activity? StartedSpan { get; private set; }
        public int Samples { get; private set; }
        public int Stops { get; private set; }

        public FaultyObserver(ActivityTraceId traceId, string faultAt) {
            this._listener = new ActivityListener {
                ShouldListenTo = static source => source.Name == ResilienceTracing.SourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> options) => {
                    if(options.Name != ResilienceTracing.PipelineBoundaryActivityName || options.Parent.TraceId != traceId) {
                        return ActivitySamplingResult.None;
                    }

                    this.Samples++;
                    if(faultAt == "sample") {
                        throw new InvalidOperationException("Sampling callback failed.");
                    }
                    return ActivitySamplingResult.AllDataAndRecorded;
                },
                ActivityStarted = activity => {
                    if(activity.OperationName == ResilienceTracing.PipelineBoundaryActivityName && activity.TraceId == traceId) {
                        this.StartedSpan = activity;
                        if(faultAt == "start") {
                            throw new InvalidOperationException("Started callback failed.");
                        }
                    }
                },
                ActivityStopped = activity => {
                    if(activity.OperationName == ResilienceTracing.PipelineBoundaryActivityName && activity.TraceId == traceId) {
                        this.Stops++;
                        if(faultAt == "stop") {
                            throw new InvalidOperationException("Stopped callback failed.");
                        }
                    }
                }
            };
            ActivitySource.AddActivityListener(this._listener);
        }

        public void Dispose() => this._listener.Dispose();
    }

    private sealed class BoundaryCapture : IDisposable {
        private readonly ActivityListener _listener;
        public Activity Root { get; } = new Activity("boundary-test-root").SetIdFormat(ActivityIdFormat.W3C).Start();
        public ConcurrentQueue<Activity> Stopped { get; } = new();

        public BoundaryCapture(ActivitySamplingResult sampling) {
            ActivityTraceId traceId = this.Root.TraceId;
            this._listener = new ActivityListener {
                ShouldListenTo = static source => source.Name == ResilienceTracing.SourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                    options.Name == ResilienceTracing.PipelineBoundaryActivityName && options.Parent.TraceId == traceId
                        ? sampling
                        : ActivitySamplingResult.None,
                ActivityStopped = activity => {
                    if(activity.OperationName == ResilienceTracing.PipelineBoundaryActivityName && activity.TraceId == traceId) {
                        this.Stopped.Enqueue(activity);
                    }
                }
            };
            ActivitySource.AddActivityListener(this._listener);
        }

        public void Dispose() {
            this._listener.Dispose();
            this.Root.Dispose();
        }
    }
}
