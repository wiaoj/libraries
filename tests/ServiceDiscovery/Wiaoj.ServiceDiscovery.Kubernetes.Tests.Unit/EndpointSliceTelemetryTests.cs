using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http;

namespace Wiaoj.ServiceDiscovery.Kubernetes.Tests;

[CollectionDefinition("EndpointSlice telemetry", DisableParallelization = true)]
public sealed class EndpointSliceTelemetryCollection { }

[Collection("EndpointSlice telemetry")]
public sealed class EndpointSliceTelemetryTests {
    private const string Withdrawal = "service_discovery.kubernetes.withdrawals";
    private const string List = "service_discovery.kubernetes.lists";
    private const string Watch = "service_discovery.kubernetes.watch_attempts";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(401, "unauthenticated")]
    [InlineData(403, "forbidden")]
    [InlineData(410, "cursor_expired")]
    [InlineData(429, "throttled")]
    [InlineData(504, "timeout")]
    [InlineData(418, "api_rejected")]
    public async Task HttpFailureWithdrawsAndEmitsOnlyBoundedReason(int status, string reason) {
        using var witness = await MeterWitness.CreateAsync();
        long before = witness.Sample(Withdrawal, reason);
        var source = Source((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) {
            ReasonPhrase = "operator-private-data"
        }));
        await using var watch = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await watch.MoveNextAsync());
        Assert.True(watch.Current.IsWithdrawn);
        Assert.Equal(before + 1, witness.Sample(Withdrawal, reason));
    }

    [Fact]
    public async Task TimeoutAndNoLongerAuthorizedWatchCanBeDistinguished() {
        using var witness = await MeterWitness.CreateAsync();
        long timeouts = witness.Sample(Withdrawal, "timeout");
        long forbidden = witness.Sample(Withdrawal, "forbidden");
        long lists = witness.Sample(List);
        long watchAttempts = witness.Sample(Watch);

        var timedOut = Source((_, _) => Task.FromException<HttpResponseMessage>(new TimeoutException("ignored")));
        await using var failed = timedOut.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await failed.MoveNextAsync());
        Assert.True(failed.Current.IsWithdrawn);
        Assert.Equal(timeouts + 1, witness.Sample(Withdrawal, "timeout"));

        var source = Source((uri, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent(uri.Contains("watch=true", StringComparison.Ordinal)
                ? "{\"type\":\"ERROR\",\"object\":{\"code\":403,\"message\":\"ignored\"}}\n"
                : "{\"metadata\":{\"resourceVersion\":\"opaque\"},\"items\":[]}")
        }));
        await using var watch = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await watch.MoveNextAsync());
        Assert.Empty(watch.Current.Endpoints);
        Assert.True(await watch.MoveNextAsync());
        Assert.True(watch.Current.IsWithdrawn);
        Assert.Equal(forbidden + 1, witness.Sample(Withdrawal, "forbidden"));
        Assert.Equal(lists + 1, witness.Sample(List));
        Assert.Equal(watchAttempts + 1, witness.Sample(Watch));
    }

    [Fact]
    public async Task CallerCancellationDoesNotReportLoss() {
        using var witness = await MeterWitness.CreateAsync();
        long before = witness.TotalWithdrawals();
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var source = Source((_, token) => {
            cancelled.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });
        await using var watch = source.WatchAsync(cancelled.Token).GetAsyncEnumerator();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { _ = await watch.MoveNextAsync(); });
        Assert.Equal(before, witness.TotalWithdrawals());
    }

    [Fact]
    public async Task BlockedAndThrowingExporterDoesNotInterfereWithListWithdrawalOrRetry() {
        using var witness = await MeterWitness.CreateAsync(); // ensure instruments exist before the hostile observer
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) => {
            if(instrument.Meter.Name == "Wiaoj.ServiceDiscovery.Kubernetes" && instrument.Name == List)
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => {
            entered.TrySetResult();
            release.Task.GetAwaiter().GetResult();
            throw new InvalidOperationException("exporter failed");
        });
        listener.Start();
        Task collect = Task.Run(listener.RecordObservableInstruments, Stop);
        try {
            await entered.Task.WaitAsync(Timeout, Stop);

            int calls = 0;
            var source = Source((_, _) => Task.FromResult(++calls switch {
                1 => GoodList("list-1"),
                2 => new HttpResponseMessage(HttpStatusCode.Forbidden),
                3 => GoodList("list-retry"),
                _ => throw new Xunit.Sdk.XunitException("Unexpected request.")
            }));

            await using var watch = source.WatchAsync(Stop).GetAsyncEnumerator();
            Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(Timeout, Stop));
            Assert.Equal("list-1", watch.Current.Revision);
            Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(Timeout, Stop));
            Assert.True(watch.Current.IsWithdrawn);
            Assert.True(await watch.MoveNextAsync().AsTask().WaitAsync(Timeout, Stop));
            Assert.Equal("list-retry", watch.Current.Revision);
            Assert.False(collect.IsCompleted);
        }
        finally {
            release.TrySetResult();
            var collected = await Assert.ThrowsAsync<AggregateException>(() => collect.WaitAsync(Timeout, Stop));
            Assert.IsType<InvalidOperationException>(Assert.Single(collected.InnerExceptions));
        }
    }

    private static HttpResponseMessage GoodList(string revision) => new(HttpStatusCode.OK) {
        Content = new StringContent($"{{\"metadata\":{{\"resourceVersion\":\"{revision}\"}},\"items\":[]}}")
    };

    private static KubernetesEndpointSliceSource Source(Func<string, CancellationToken, Task<HttpResponseMessage>> transport) =>
        new(new() { Namespace = "test", ServiceName = "service", PortName = "http" }, null, transport);

    private sealed class MeterWitness : IDisposable {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<(string Name, long Value, KeyValuePair<string, object?>[] Tags)> _records = new();

        private MeterWitness() {
            _listener.InstrumentPublished = (instrument, listener) => {
                if(instrument.Meter.Name == "Wiaoj.ServiceDiscovery.Kubernetes" && instrument is ObservableCounter<long>)
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
                _records.Enqueue((instrument.Name, value, tags.ToArray())));
            _listener.Start();
        }

        internal static async Task<MeterWitness> CreateAsync() {
            await EndpointSliceTelemetry.WaitForRegistrationAsync().WaitAsync(Timeout, Stop);
            return new MeterWitness();
        }

        internal long Sample(string name, string? reason = null) {
            Collect();
            if(reason is null) {
                var measurement = Assert.Single(_records.Where(tuple => tuple.Name == name));
                Assert.Empty(measurement.Tags);
                return measurement.Value;
            }

            long observed = 0;
            foreach(var measurement in _records.Where(tuple => tuple.Name == name)) {
                var tag = Assert.Single(measurement.Tags);
                Assert.Equal("reason", tag.Key);
                if(Equals(tag.Value, reason))
                    observed += measurement.Value;
            }
            return observed;
        }

        internal long TotalWithdrawals() {
            Collect();
            return _records.Where(tuple => tuple.Name == Withdrawal).Sum(tuple => tuple.Value);
        }

        private void Collect() {
            _records.Clear();
            _listener.RecordObservableInstruments();
        }

        public void Dispose() => _listener.Dispose();
    }
}
