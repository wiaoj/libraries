using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[CollectionDefinition("Load balancing telemetry", DisableParallelization = true)]
public sealed class TelemetryCollection;

[Collection("Load balancing telemetry")]
public sealed class TelemetryTests {
    private const string CoreName = "Wiaoj.LoadBalancing";
    private const string HttpName = "Wiaoj.LoadBalancing.Http";
    private const string PrivateText = "never-export-fixture-private";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void CallerExclusionCountsReachLogsTracesAndMetricsWithoutExportingIds() {
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        EndpointId id = EndpointId.From(PrivateText);
        services.AddLoadBalancing(builder => builder.AddPool<string>([new(id, PrivateText)],
            _ => new RendezvousHashPolicy<string>()));
        using var provider = services.BuildServiceProvider();
        var selector = provider.GetRequiredService<ILoadBalancerDiagnostics<string>>();
        LoadBalancingContext context = new() { SessionKey = PrivateText, Excluded = ImmutableHashSet.Create(id) };

        Assert.Equal(1, selector.Preview(context).Excluded);
        Assert.Empty(capture.Spans);
        Assert.Empty(capture.Logs);
        Assert.Empty(capture.Measurements);
        Assert.False(selector.TryAcquire(context, out _, out var excluded));
        Assert.Equal(1, excluded.Excluded);
        Activity span = Assert.Single(capture.Spans);
        Assert.Equal(1, span.GetTagItem("load_balancing.excluded"));
        var log = Assert.Single(capture.Logs);
        Assert.Equal(2100, log.Event.Id);
        Assert.Contains("NoEligibleBackends", log.Message);
        Assert.Contains("1 endpoints excluded by the caller", log.Message);
        Assert.Equal(1, capture.Sum("selection.exclusions", "caller"));

        provider.GetRequiredService<IEndpointPool<string>>().UpdateEndpoints([]);
        Assert.False(selector.TryAcquire(context, out _, out var empty));
        Assert.Equal(LoadBalancingDecisionReason.NoBackends, empty.Reason);
        Assert.Equal(0, empty.Excluded);
        var emptyLog = Assert.Single(capture.Logs, record => record.Event.Id == 2100 && record.Message.Contains("NoBackends"));
        Assert.Contains("0 endpoints excluded by the caller", emptyLog.Message);
        Assert.Equal(1, capture.Sum("selection.exclusions", "caller"));
        Assert.Equal(1, capture.Sum("selection.attempts", "NoEligibleBackends"));
        Assert.Equal(1, capture.Sum("selection.attempts", "NoBackends"));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(record => record.Message)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Spans.SelectMany(activity => activity.TagObjects).Select(tag => tag.Value)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Measurements.Select(sample => sample.Tag)));
    }

    [Fact]
    public async Task DiagnosticsReflectRealLeaseCountsOutcomesTransitionsAndTraceCorrelationWithoutSensitiveData() {
        var clock = new ManualTime();
        using var capture = new Capture();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        var id = EndpointId.From(PrivateText);
        services.AddLoadBalancing(builder => builder.AddKeyedPool<Uri>(PrivateText,
            [new(id, new Uri($"https://{PrivateText}.example.test/"))], _ => new RoundRobinPolicy<Uri>(),
            options => options.Pool = new() {
                TimeProvider = clock,
                PassiveHealth = new() { FailureThreshold = 1, Cooldown = TimeSpan.FromSeconds(2) }
            }));
        using var provider = services.BuildServiceProvider();
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>(PrivateText);
        var balancer = provider.GetRequiredKeyedService<ILoadBalancer<Uri>>(PrivateText);
        using var parent = new Activity("test-parent").SetIdFormat(ActivityIdFormat.W3C).Start();

        Assert.True(balancer.TryAcquire(new() { SessionKey = PrivateText }, out var lease));
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(1, capture.ActiveLeases());
        Activity selection = Assert.Single(capture.Spans);
        Assert.Equal(parent.SpanId, selection.ParentSpanId);
        var selectionLog = Assert.Single(capture.Logs, record => record.Event.Id == 2100);
        Assert.Equal(selection.TraceId, selectionLog.TraceId);
        Assert.Equal(selection.SpanId, selectionLog.SpanId);
        Assert.Equal(LogLevel.Debug, selectionLog.Level);

        lease.Dispose();
        lease.Dispose();
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(0, capture.ActiveLeases());

        using var inner = new Backend();
        using var handler = new LoadBalancedHttpMessageHandler(balancer, new(), capture) { InnerHandler = inner };
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        await ExpectResponse(HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<HttpRequestException>(() => Send(Cancellation).AsTask());
        clock.Advance(TimeSpan.FromSeconds(2));
        await ExpectResponse(HttpStatusCode.OK);
        await ExpectResponse(HttpStatusCode.TooManyRequests);

        using var preCanceled = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        preCanceled.Cancel();
        long acquiredBeforeCancellation = capture.Sum("leases.events", "reserved");
        int sendsBeforeCancellation = inner.Calls;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(preCanceled.Token).AsTask());
        Assert.Equal(acquiredBeforeCancellation, capture.Sum("leases.events", "reserved"));
        Assert.Equal(sendsBeforeCancellation, inner.Calls);

        using var canceledDuringTransport = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        inner.BeforeReply = canceledDuringTransport.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(canceledDuringTransport.Token).AsTask());
        Assert.Equal(sendsBeforeCancellation + 1, inner.Calls);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.True(await pool.DrainAsync(id, Cancellation));
        Assert.True(pool.SetEnabled(id, true));

        Assert.Equal(5, capture.Sum("leases.events", "reserved"));
        Assert.Equal(5, capture.Sum("leases.events", "released"));
        Assert.Equal(5, capture.Measurements.Count(sample => sample.Name.EndsWith("leases.duration")));
        Assert.Equal(1, capture.Sum("selection.attempts", "NoEligibleBackends"));
        Assert.Equal(1, capture.Sum("selection.exclusions", "cooling"));
        foreach(string outcome in new[] { "BackendFailure", "PolicyDenied", "Responded", "RateLimited" })
            Assert.Equal(1, capture.Sum("http.attempts", outcome));
        Assert.Equal(2, capture.Sum("http.attempts", "Canceled"));
        var warning = Assert.Single(capture.Logs, record => record.Level == LogLevel.Warning);
        Assert.Equal(2102, warning.Event.Id);
        Assert.Contains("CooldownEntered", warning.Message);
        Assert.Contains(capture.Logs, record => record.Level == LogLevel.Information && record.Message.Contains("Recovered"));
        Assert.Contains(capture.Logs, record => record.Level == LogLevel.Information && record.Message.Contains("DrainStarted"));
        Assert.All(capture.Spans, span => Assert.Equal("load_balancing.select", span.OperationName));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(record => record.Message)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Measurements.Select(record => record.Tag)));
        Assert.DoesNotContain(PrivateText, string.Join('|', capture.Spans.SelectMany(span => span.Tags).Select(tag => tag.Value)));

        async Task ExpectResponse(HttpStatusCode status) {
            inner.Status = status;
            using var response = await Send();
            Assert.Equal(status, response.StatusCode);
        }

        async ValueTask<HttpResponseMessage> Send(CancellationToken cancellationToken = default) {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://logical.example.test/{PrivateText}?fixture={PrivateText}");
            return await invoker.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task SharedWorkOwnsOneSpanAndSelectionWithoutLeakingWorkKeyOrCancelingOtherWaiters() {
        using var capture = new Capture();
        var workStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(capture);
        services.AddLoadBalancing(builder => {
            builder.AddPool<string>([new(EndpointId.From("worker"), "worker")], _ => new RoundRobinPolicy<string>());
            builder.AddCoalescingExecutor<string, string, int>(async (_, key, token) => {
                workStarted.TrySetResult();
                await release.Task.WaitAsync(token);
                Assert.Equal(PrivateText, key);
                return 42;
            }, 1, TimeSpan.FromMinutes(1));
        });
        await using var provider = services.BuildServiceProvider();
        using var caller = new CancellationTokenSource();
        var executor = provider.GetRequiredService<ICoalescingExecutor<string, int>>();
        try {
            Task<CoalescingResult<int>> owner = executor.ExecuteAsync(PrivateText, Cancellation);
            await workStarted.Task.WaitAsync(Cancellation);
            Task<CoalescingResult<int>> joined = executor.ExecuteAsync(PrivateText, caller.Token);
            Assert.Equal(1, capture.ActiveLeases());
            Assert.Equal(CoalescingStatus.CapacityReached, (await executor.ExecuteAsync("other", Cancellation)).Status);
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => joined);
            await capture.CallerCancellation.Task.WaitAsync(Cancellation);
            Assert.Equal(1, capture.ActiveLeases());
            release.TrySetResult();
            Assert.Equal(42, (await owner.WaitAsync(Cancellation)).Value);
            await capture.SharedSpanStopped.Task.WaitAsync(Cancellation);
            Assert.Equal(0, capture.ActiveLeases());
            var work = Assert.Single(capture.Spans, s => s.OperationName == "load_balancing.coalesced_work");
            var selection = Assert.Single(capture.Spans, s => s.OperationName == "load_balancing.select");
            Assert.Equal(work.SpanId, selection.ParentSpanId);
            foreach(string outcome in new[] { "OwnerStarted", "Joined", "CapacityReached", "CallerCanceled", "Succeeded" })
                Assert.Equal(1, capture.Sum("coalescing.events", outcome));
            Assert.DoesNotContain(PrivateText, string.Join('|', capture.Logs.Select(record => record.Message)));
        } finally {
            release.TrySetResult();
        }
    }

    private sealed class Capture : ILoggerFactory {
        private readonly ActivityListener _activities;
        private readonly MeterListener _meter;
        public ConcurrentQueue<Activity> Spans { get; } = new();
        public ConcurrentQueue<(string Name, double Value, string? Tag)> Measurements { get; } = new();
        public ConcurrentQueue<(EventId Event, LogLevel Level, string Message, ActivityTraceId TraceId, ActivitySpanId SpanId)> Logs { get; } = new();
        public TaskCompletionSource CallerCancellation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SharedSpanStopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Capture() {
            _activities = new() {
                ShouldListenTo = static source => source.Name == CoreName,
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = activity => {
                    Spans.Enqueue(activity);
                    if(activity.OperationName == "load_balancing.coalesced_work")
                        SharedSpanStopped.TrySetResult();
                }
            };
            ActivitySource.AddActivityListener(_activities);
            _meter = new() {
                InstrumentPublished = static (instrument, listener) => {
                    if(instrument.Meter.Name is CoreName or HttpName)
                        listener.EnableMeasurementEvents(instrument);
                }
            };
            _meter.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
                Measurements.Enqueue((instrument.Name, value, tags.IsEmpty ? null : tags[0].Value?.ToString())));
            _meter.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
                Measurements.Enqueue((instrument.Name, value, tags.IsEmpty ? null : tags[0].Value?.ToString())));
            _meter.Start();
        }

        public long ActiveLeases() {
            _meter.RecordObservableInstruments();
            return (long)Measurements.Last(sample => sample.Name.EndsWith("leases.active")).Value;
        }

        public long Sum(string name, string tag) => (long)Measurements
            .Where(sample => sample.Name.EndsWith(name) && sample.Tag == tag).Sum(sample => sample.Value);

        public ILogger CreateLogger(string categoryName) => new Sink(this);
        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
        public void Dispose() { _activities.Dispose(); _meter.Dispose(); }

        private sealed class Sink(Capture owner) : ILogger {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) {
                string message = formatter(state, error);
                var activity = Activity.Current;
                owner.Logs.Enqueue((id, level, message, activity?.TraceId ?? default, activity?.SpanId ?? default));
                if(message.Contains("CallerCanceled", StringComparison.Ordinal))
                    owner.CallerCancellation.TrySetResult();
            }
        }
    }

    private sealed class Backend : HttpMessageHandler {
        public HttpStatusCode Status { get; set; }
        public int Calls { get; private set; }
        public Action? BeforeReply { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Calls++;
            BeforeReply?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(Status));
        }
    }

    private sealed class ManualTime : TimeProvider {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan span) => _ticks += span.Ticks;
    }
}
