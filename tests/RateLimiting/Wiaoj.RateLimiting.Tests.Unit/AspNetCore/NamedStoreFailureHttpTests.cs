using System.Diagnostics.Metrics;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.AspNetCore;

[Trait("Category", "Unit")]
[Trait("Component", "AspNetCore")]
[Trait("Feature", "StoreFailure")]
public sealed class NamedStoreFailureHttpTests {
    private const string Strict = "fixture-strict";
    private const string Permissive = "fixture-permissive";
    private const string Propagate = "fixture-propagate";
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NamedStrictAndPermissivePoliciesDifferentiateFaultsDenialAndRecoveryOverHttp() {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        FaultingStore storage = new(clock);
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddWiaojRateLimiting(rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddPolicy(Strict, p => p.UseFixedWindow(1, Window)
                .OnStoreFailure(StoreFailureBehavior.FailClosed, error => error is TimeoutException));
            rate.AddPolicy(Permissive, p => p.UseFixedWindow(1, Window)
                .OnStoreFailure(StoreFailureBehavior.FailOpen, error => error is TimeoutException));
            rate.AddPolicy(Propagate, p => p.UseFixedWindow(1, Window)
                .OnStoreFailure(StoreFailureBehavior.Propagate, _ => throw new InvalidOperationException("Classifier must not run.")));
            rate.WithAspNetCore(_ => { });
        });

        ConcurrentBag<(string Instrument, string Policy)> failures = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting" && instrument.Name.StartsWith("rate_limit.store.", StringComparison.Ordinal))
                source.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => {
            foreach(var tag in tags) {
                if(tag.Key == "rate_limit.policy" && tag.Value is Strict or Permissive)
                    failures.Add((instrument.Name, (string)tag.Value));
            }
        });
        listener.Start();

        await using var app = builder.Build();
        app.UseRouting();
        app.UseWiaojRateLimiting();
        app.MapGet("/strict", static () => "handled").RequireNamedRateLimit(Strict);
        app.MapGet("/permissive", static () => "handled").RequireNamedRateLimit(Permissive);
        app.MapGet("/propagate", static () => "handled").RequireNamedRateLimit(Propagate);
        await app.StartAsync(Ct);
        using HttpClient client = new(new SocketsHttpHandler { UseProxy = false }) {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };

        storage.Arm(Fault.BeforeDebit);
        using var unavailable = await client.GetAsync("/strict", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Null(unavailable.Headers.RetryAfter);
        Assert.Equal("StoreUnavailable", await RejectionAsync(unavailable));
        Assert.Equal(1, storage.Attempts);
        Assert.Equal(0, storage.Applied);

        storage.Arm(Fault.AfterDebit);
        using var unknown = await client.GetAsync("/strict", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unknown.StatusCode);
        Assert.Null(unknown.Headers.RetryAfter);
        Assert.Equal("StoreUnavailable", await RejectionAsync(unknown));
        Assert.Equal(2, storage.Attempts);
        Assert.Equal(1, storage.Applied);

        using var confirmed = await client.GetAsync("/strict", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, confirmed.StatusCode);
        Assert.NotNull(confirmed.Headers.RetryAfter?.Delta);
        Assert.Equal("QuotaExceeded", await RejectionAsync(confirmed));
        Assert.Equal(3, storage.Attempts);
        Assert.Equal(1, storage.Applied);

        storage.Arm(Fault.BeforeDebit);
        using var open = await client.GetAsync("/permissive", Ct);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal(4, storage.Attempts);
        Assert.Equal(1, storage.Applied);

        storage.Arm(Fault.BeforeDebit);
        using var propagated = await client.GetAsync("/propagate", Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, propagated.StatusCode);
        Assert.Equal(5, storage.Attempts);
        Assert.Equal(1, storage.Applied);

        clock.Advance(Window);
        using var recovered = await client.GetAsync("/strict", Ct);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(6, storage.Attempts);
        Assert.Equal(2, storage.Applied);
        Assert.Equal(2, failures.Count(e => e == ("rate_limit.store.fail_closed", Strict)));
        Assert.Single(failures, e => e == ("rate_limit.store.fail_open", Permissive));
    }

    [Fact]
    public async Task NamedClassifierDoesNotConsumeCancellationOrUnclassifiedFailures() {
        FaultingStore storage = new(TimeProvider.System);
        int classifierCalls = 0;
        ServiceCollection services = new();
        services.AddWiaojRateLimiting(rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddPolicy(Strict, p => p.UseFixedWindow(1, Window)
                .OnStoreFailure(StoreFailureBehavior.FailClosed, error => {
                    classifierCalls++;
                    return error is TimeoutException;
                }));
        });
        using var provider = services.BuildServiceProvider();
        var policy = provider.GetRequiredService<IRateLimiter>().GetPolicy(Strict);
        using CancellationTokenSource caller = new();
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => policy.TryAcquireAsync("client", 1, caller.Token).AsTask());
        Assert.Equal(0, storage.Attempts);
        Assert.Equal(0, classifierCalls);
        storage.Arm(Fault.Unclassified);
        await Assert.ThrowsAsync<InvalidOperationException>(() => policy.TryAcquireAsync("client", 1, Ct).AsTask());
        Assert.Equal(1, storage.Attempts);
        Assert.Equal(1, classifierCalls);
    }

    [Fact]
    public async Task ConfirmedDebitAfterClientCancellationDoesNotRunTheHandlerOrClassifier() {
        FaultingStore storage = new(TimeProvider.System);
        int classifierCalls = 0, handlerCalls = 0;
        TaskCompletionSource<bool> returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddWiaojRateLimiting(rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddPolicy(Strict, p => p.UseFixedWindow(1, Window)
                .OnStoreFailure(StoreFailureBehavior.FailClosed, _ => {
                    Interlocked.Increment(ref classifierCalls);
                    return true;
                }));
            rate.WithAspNetCore(_ => { });
        });
        await using var app = builder.Build();
        app.UseRouting();
        app.Use(async (context, next) => {
            try { await next(context); }
            finally { returned.TrySetResult(true); }
        });
        app.UseWiaojRateLimiting();
        app.MapGet("/strict", () => {
            Interlocked.Increment(ref handlerCalls);
            return "handled";
        }).RequireNamedRateLimit(Strict);
        await app.StartAsync(Ct);
        using HttpClient client = new(new SocketsHttpHandler { UseProxy = false }) {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        var gate = new DebitGate();
        storage.Gate = gate;
        storage.Arm(Fault.GatedSuccess);
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<HttpResponseMessage> request = client.GetAsync("/strict", caller.Token);
        try {
            await gate.Entered.Task.WaitAsync(Ct);
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
            await gate.ServerCanceled.Task.WaitAsync(Ct);
        }
        finally {
            gate.Release.TrySetResult(true);
        }
        await returned.Task.WaitAsync(Ct);
        Assert.Equal(1, storage.Attempts);
        Assert.Equal(1, storage.Applied);
        Assert.Equal(0, classifierCalls);
        Assert.Equal(0, handlerCalls);
    }

    [Fact]
    public void NamedStoreFallbackRejectsAnAlgorithmWithoutAnExposedStoreBoundary() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(Strict, p =>
            p.UseTokenBucket(1, Window).OnStoreFailure(StoreFailureBehavior.FailClosed, _ => true)));
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IRateLimiter>().GetPolicy(Strict));
        Assert.Contains("OnStoreFailure", error.Message);
    }

    private static async Task<string?> RejectionAsync(HttpResponseMessage response) {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("rejectionReason").GetString();
    }

    private enum Fault { None, BeforeDebit, AfterDebit, Unclassified, GatedSuccess }

    private sealed class DebitGate {
        internal TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> ServerCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class FaultingStore(TimeProvider clock) : ICounterStorage {
        private readonly FakeCounterStorage _store = new(clock);
        private int _fault, _attempts, _applied;
        internal DebitGate? Gate { get; set; }
        internal int Attempts => Volatile.Read(ref this._attempts);
        internal int Applied => Volatile.Read(ref this._applied);

        internal void Arm(Fault fault) => Volatile.Write(ref this._fault, (int)fault);

        public async ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit,
            CounterExpiry expiry, CancellationToken cancellationToken) {
            Interlocked.Increment(ref this._attempts);
            Fault fault = (Fault)Interlocked.Exchange(ref this._fault, (int)Fault.None);
            if(fault == Fault.BeforeDebit) throw new TimeoutException("No write dispatched.");
            if(fault == Fault.Unclassified) throw new InvalidOperationException("Fixture configuration failure.");
            if(fault == Fault.GatedSuccess) {
                DebitGate gate = this.Gate ?? throw new InvalidOperationException("Expected an armed fixture gate.");
                using var registration = cancellationToken.Register(() => gate.ServerCanceled.TrySetResult(true));
                gate.Entered.TrySetResult(true);
                await gate.Release.Task;
                cancellationToken = CancellationToken.None;
            }
            CounterLimitResult result = await this._store.TryIncrementAsync(key, amount, limit, expiry, cancellationToken);
            if(result.IsAllowed) Interlocked.Increment(ref this._applied);
            if(fault == Fault.AfterDebit) throw new TimeoutException("Write applied; response lost.");
            return result;
        }

        public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> TryCompareExchangeAsync(CounterKey key, CounterValue expectedValue, CounterValue newValue,
            CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DeleteAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minLimit,
            CounterExpiry expiry, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> destination,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> resultDestination,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
