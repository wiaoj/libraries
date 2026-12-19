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
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(401, "unauthenticated")]
    [InlineData(403, "forbidden")]
    [InlineData(410, "cursor_expired")]
    [InlineData(429, "throttled")]
    [InlineData(504, "timeout")]
    [InlineData(418, "api_rejected")]
    public async Task HttpFailureWithdrawsAndEmitsOnlyBoundedReason(int status, string reason) {
        using var witness = new MeterWitness();
        var source = Source((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) {
            ReasonPhrase = "operator-private-data"
        }));
        await using var watch = source.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await watch.MoveNextAsync());
        Assert.True(watch.Current.IsWithdrawn);
        witness.AssertWithdrawal(reason);
    }

    [Fact]
    public async Task TimeoutAndNoLongerAuthorizedWatchCanBeDistinguished() {
        using var witness = new MeterWitness();
        var timedOut = Source((_, _) => Task.FromException<HttpResponseMessage>(new TimeoutException("ignored")));
        await using var failed = timedOut.WatchAsync(Stop).GetAsyncEnumerator();
        Assert.True(await failed.MoveNextAsync());
        Assert.True(failed.Current.IsWithdrawn);
        witness.AssertWithdrawal("timeout");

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
        witness.AssertWithdrawal("forbidden");
        witness.AssertCounter("service_discovery.kubernetes.lists");
        witness.AssertCounter("service_discovery.kubernetes.watch_attempts");
    }

    [Fact]
    public async Task CallerCancellationDoesNotReportLoss() {
        using var witness = new MeterWitness();
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var source = Source((_, token) => {
            cancelled.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });
        await using var watch = source.WatchAsync(cancelled.Token).GetAsyncEnumerator();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { _ = await watch.MoveNextAsync(); });
        Assert.Empty(witness.Records);
    }

    private static KubernetesEndpointSliceSource Source(Func<string, CancellationToken, Task<HttpResponseMessage>> transport) =>
        new(new() { Namespace = "test", ServiceName = "service", PortName = "http" }, null, transport);

    private sealed class MeterWitness : IDisposable {
        private readonly MeterListener _listener = new();
        internal ConcurrentQueue<(string Name, long Value, KeyValuePair<string, object?>[] Tags)> Records { get; } = new();

        internal MeterWitness() {
            _listener.InstrumentPublished = (instrument, listener) => {
                if(instrument.Meter.Name == "Wiaoj.ServiceDiscovery.Kubernetes" && instrument is Counter<long>)
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
                Records.Enqueue((instrument.Name, value, tags.ToArray())));
            _listener.Start();
        }

        internal void AssertWithdrawal(string reason) {
            var record = Records.Last(tuple => tuple.Name == Withdrawal);
            Assert.Equal(1, record.Value);
            var tag = Assert.Single(record.Tags);
            Assert.Equal("reason", tag.Key);
            Assert.Equal(reason, tag.Value);
        }

        internal void AssertCounter(string name) {
            var record = Assert.Single(Records.Where(tuple => tuple.Name == name));
            Assert.Equal(1, record.Value);
            Assert.Empty(record.Tags);
        }

        public void Dispose() => _listener.Dispose();
    }
}
