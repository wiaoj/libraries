using System.Net;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Wiaoj.Net;
using Wiaoj.RateLimiting;
using Wiaoj.Resilience;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.ResiliencePilot;

public sealed class OptInGetPilotTests {
    private static readonly EndpointId A = EndpointId.From("a"), B = EndpointId.From("b");
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(2), Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Budgeted_retry_reselects_and_keeps_lease_while_reading_the_body() {
        using var safety = SafetyDeadline();
        var ct = safety.Token;
        var streaming = Barrier();
        var finish = Barrier();
        await using var pilot = await Fixture.StartAsync(Unavailable, async context => {
            await context.Response.WriteAsync("from-", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            streaming.TrySetResult();
            await finish.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsync("b", context.RequestAborted);
        }, quotaCapacity: 2);

        try {
            var first = pilot.GetAsync(Deadline, ct);
            await WaitForPhaseAsync(pilot.Clock.WaitForDelayAsync(ct), first, ct);
            Assert.Equal((1, 0), pilot.Hits);
            Assert.Equal((0, 0), pilot.InFlight);
            Assert.Equal(0, pilot.BudgetChecks);
            pilot.Clock.Advance(Delay);

            await WaitForPhaseAsync(streaming.Task, first, ct);
            Assert.Equal((1, 1), pilot.Hits);
            Assert.Equal((0, 1), pilot.InFlight);
            Assert.Equal(1, pilot.BudgetChecks);
            finish.TrySetResult();
            var result = await first.WaitAsync(ct);
            Assert.Equal(HttpStatusCode.OK, result.Status);
            Assert.Equal(B, result.Endpoint);
            Assert.Equal("from-b", Encoding.UTF8.GetString(result.Body));
            Assert.Equal((0, 0), pilot.InFlight);

            // A second logical GET still gets its first attempt: retries do not pay the ingress quota again.
            var second = pilot.GetAsync(Deadline, ct);
            await WaitForPhaseAsync(pilot.Clock.WaitForDelayAsync(ct), second, ct);
            pilot.Clock.Advance(Delay);
            var denied = await second.WaitAsync(ct);
            Assert.Equal(GetOutcome.RetryableBackendUnavailable, denied.Outcome);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.Status);
            Assert.Equal(A, denied.Endpoint);
            Assert.Equal((2, 1), pilot.Hits);
            Assert.Equal((0, 0), pilot.InFlight);
            Assert.Equal(2, pilot.BudgetChecks);
        } finally {
            finish.TrySetResult();
        }
    }

    [Theory]
    [InlineData(429, true)]
    [InlineData(429, false)]
    [InlineData(503, true)]
    public async Task Backend_refusal_does_not_route_to_an_available_sibling(int status, bool includeAdvice) {
        using var safety = SafetyDeadline();
        await using var pilot = await Fixture.StartAsync(context => {
            context.Response.StatusCode = status;
            if(includeAdvice)
                context.Response.Headers.RetryAfter = "4";
            return Task.CompletedTask;
        }, Ok);

        var result = await pilot.GetAsync(Deadline, safety.Token);
        Assert.Equal(GetOutcome.BackendResponse, result.Outcome);
        Assert.Equal((HttpStatusCode)status, result.Status);
        Assert.Equal(includeAdvice ? TimeSpan.FromSeconds(4) : (TimeSpan?)null, result.RetryAfter);
        Assert.Equal(A, result.Endpoint);
        Assert.Equal((1, 0), pilot.Hits);
        Assert.Equal((0, 0), pilot.InFlight);
        Assert.Equal(0, pilot.BudgetChecks);
    }

    [Fact]
    public async Task Logical_quota_refuses_before_selection_even_with_an_available_sibling() {
        using var safety = SafetyDeadline();
        await using var pilot = await Fixture.StartAsync(Ok, Ok, quotaCapacity: 1);
        Assert.Equal(HttpStatusCode.OK, (await pilot.GetAsync(Deadline, safety.Token)).Status);
        var limited = await pilot.GetAsync(Deadline, safety.Token);
        Assert.Equal(GetOutcome.LogicalQuotaDenied, limited.Outcome);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.Status);
        Assert.True(limited.RetryAfter > TimeSpan.Zero);
        Assert.Null(limited.Endpoint);
        Assert.Equal((1, 0), pilot.Hits);
        Assert.Equal((0, 0), pilot.InFlight);
        Assert.Equal(0, pilot.BudgetChecks);
    }

    [Fact]
    public async Task No_eligible_endpoint_is_not_an_upstream_503() {
        using var safety = SafetyDeadline();
        await using var pilot = await Fixture.StartAsync(Ok, Ok);
        Assert.True(pilot.Pool.SetEnabled(A, false));
        Assert.True(pilot.Pool.SetEnabled(B, false));
        var result = await pilot.GetAsync(Deadline, safety.Token);
        Assert.Equal(GetOutcome.NoEligibleEndpoint, result.Outcome);
        Assert.Null(result.Status);
        Assert.Null(result.RetryAfter);
        Assert.Equal((0, 0), pilot.Hits);
        Assert.Equal((0, 0), pilot.InFlight);
        Assert.Equal(0, pilot.BudgetChecks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_or_total_deadline_during_backoff_dispatches_nothing_else(bool callerCancels) {
        using var safety = SafetyDeadline();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(safety.Token);
        await using var pilot = await Fixture.StartAsync(Unavailable, Ok);
        TimeSpan deadline = callerCancels ? Deadline : TimeSpan.FromSeconds(1);
        var pending = pilot.GetAsync(deadline, caller.Token);
        await WaitForPhaseAsync(pilot.Clock.WaitForDelayAsync(safety.Token), pending, safety.Token);

        if(callerCancels) {
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(safety.Token));
        } else {
            pilot.Clock.Advance(deadline);
            await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(safety.Token));
        }

        pilot.Clock.Advance(Delay);
        Assert.Equal((1, 0), pilot.Hits);
        Assert.Equal((0, 0), pilot.InFlight);
        Assert.Equal(0, pilot.BudgetChecks);
    }

    [Fact]
    public async Task Deadline_stops_waiting_but_transport_keeps_its_lease_until_it_settles() {
        using var safety = SafetyDeadline();
        var hold = new HoldTransportAtHeaders();
        await using var pilot = await Fixture.StartAsync(Ok, Ok, hold: hold);
        var ct = safety.Token;
        var pending = pilot.GetAsync(Deadline, ct);
        try {
            await WaitForPhaseAsync(hold.Entered.Task, pending, ct);
            Assert.Equal((1, 0), pilot.Hits);
            Assert.Equal((1, 0), pilot.InFlight);

            pilot.Clock.Advance(Deadline);
            await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(ct));
            Assert.Equal((1, 0), pilot.InFlight);
            var draining = pilot.Pool.DrainAsync(A, ct).AsTask();
            Assert.False(draining.IsCompleted);
            hold.Release.TrySetResult();
            Assert.True(await draining.WaitAsync(ct));
            Assert.Equal((0, 0), pilot.InFlight);
            Assert.Equal((1, 0), pilot.Hits);
            Assert.Equal(0, pilot.BudgetChecks);
        } finally {
            hold.Release.TrySetResult();
        }
    }

    [Fact]
    public async Task Transient_backend_retry_can_be_disabled() {
        using var safety = SafetyDeadline();
        await using var pilot = await Fixture.StartAsync(Unavailable, Ok, retryEnabled: false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await pilot.GetAsync(Deadline, safety.Token)).Status);
        Assert.Equal((1, 0), pilot.Hits);
        Assert.Equal((0, 0), pilot.InFlight);
        Assert.Equal(0, pilot.BudgetChecks);
    }

    [Fact]
    public async Task Oversized_success_body_is_not_retried() {
        using var safety = SafetyDeadline();
        await using var pilot = await Fixture.StartAsync(
            context => context.Response.Body.WriteAsync(new byte[OptInGetPilot.MaxBodyBytes + 1], context.RequestAborted).AsTask(),
            Ok);
        await Assert.ThrowsAsync<HttpRequestException>(() => pilot.GetAsync(Deadline, safety.Token));
        Assert.Equal((1, 0), pilot.Hits);
        Assert.Equal((0, 0), pilot.InFlight);
        Assert.Equal(0, pilot.BudgetChecks);
    }

    [Fact]
    public async Task Quota_refusal_on_one_pool_does_not_block_another_pool_with_overlapping_endpoint_ids() {
        using var safety = SafetyDeadline();
        // Both pools use the same EndpointId values (A/B) but own different backends, clients and quotas.
        await using var left = await Fixture.StartAsync(Ok, Ok, quotaCapacity: 1, clientName: "left-pool");
        await using var right = await Fixture.StartAsync(Ok, Ok, quotaCapacity: 1, clientName: "right-pool");

        Assert.Equal(HttpStatusCode.OK, (await left.GetAsync(Deadline, safety.Token)).Status);
        var denied = await left.GetAsync(Deadline, safety.Token);
        Assert.Equal(GetOutcome.LogicalQuotaDenied, denied.Outcome);
        Assert.Null(denied.Endpoint);
        Assert.Equal((1, 0), left.Hits); // A refusal selects nothing.

        Assert.Equal(HttpStatusCode.OK, (await right.GetAsync(Deadline, safety.Token)).Status);
        Assert.Equal((1, 0), right.Hits);
    }

    private static async Task WaitForPhaseAsync(Task phase, Task<GetResult> operation, CancellationToken token) {
        await Task.WhenAny(phase, operation).WaitAsync(token);
        if(operation.IsCompleted) {
            var result = await operation; // Surface early failures instead of masking them with a wall-clock timeout.
            Assert.Fail($"GET ended before the expected phase: {result.Outcome} ({result.Status}).");
        }
        await phase;
    }

    private static CancellationTokenSource SafetyDeadline() {
        var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(30));
        return source;
    }

    private static TaskCompletionSource Barrier() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task Ok(HttpContext context) => context.Response.WriteAsync("ok", context.RequestAborted);
    private static Task Unavailable(HttpContext context) {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return Task.CompletedTask;
    }

    // Test-only deliberately noncooperative hand-off behind a real HTTP response.
    private sealed class HoldTransportAtHeaders : DelegatingHandler {
        internal TaskCompletionSource Entered { get; } = Barrier();
        internal TaskCompletionSource Release { get; } = Barrier();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            var response = await base.SendAsync(request, token);
            Entered.TrySetResult();
            await Release.Task;
            return response;
        }
    }

    private sealed class Fixture(LoopbackBackend first, LoopbackBackend second, ServiceProvider provider,
        HttpClient client, Fixture.Counters counters, PilotClock clock, EndpointPool<Uri> pool,
        BudgetProbe budget, OptInGetPilot pilot) : IAsyncDisposable {
        internal PilotClock Clock => clock;
        internal EndpointPool<Uri> Pool => pool;
        internal int BudgetChecks => budget.Checks;
        internal (int, int) Hits => (Volatile.Read(ref counters.A), Volatile.Read(ref counters.B));
        internal (int, int) InFlight => (pool.Endpoints[0].InFlight, pool.Endpoints[1].InFlight);
        internal Task<GetResult> GetAsync(TimeSpan completeWithin, CancellationToken token) =>
            pilot.GetAsync(completeWithin, token).AsTask();

        internal static async Task<Fixture> StartAsync(RequestDelegate firstWork, RequestDelegate secondWork,
            int quotaCapacity = 10, bool retryEnabled = true, HoldTransportAtHeaders? hold = null,
            string clientName = "owned-get-pilot") {
            var counters = new Counters();
            var first = await LoopbackBackend.StartAsync(context => {
                Interlocked.Increment(ref counters.A);
                return firstWork(context);
            });
            LoopbackBackend? second = null;
            ServiceProvider? provider = null;
            HttpClient? transport = null;
            try {
                second = await LoopbackBackend.StartAsync(context => {
                    Interlocked.Increment(ref counters.B);
                    return secondWork(context);
                });
                var clock = new PilotClock();
                var pool = new EndpointPool<Uri>([new(A, first.Address), new(B, second.Address)]);
                var services = new ServiceCollection();
                var registration = services.AddHttpClient(clientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
                    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                        UseProxy = false, UseCookies = false, AllowAutoRedirect = false, MaxResponseDrainSize = 0
                    });
                if(hold is not null)
                    registration.AddHttpMessageHandler(() => hold);
                registration.AddOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly with {
                    AllowedScopes = new HashSet<IPAddressScope>(),
                    AllowedNetworks = [IPNetwork.Parse("127.0.0.1/32")],
                    AllowedPorts = new HashSet<int> { first.Address.Port, second.Address.Port }
                });
                provider = services.BuildServiceProvider();
                transport = provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
                var limiter = new TokenBucketRateLimiter(quotaCapacity, TimeSpan.FromHours(1), clock);
                var budget = new BudgetProbe(RetryBudget.Local(1, TimeSpan.FromHours(1), clock));
                var pilot = new OptInGetPilot(new LoadBalancer<Uri>(pool, new RoundRobinPolicy<Uri>()),
                    transport, limiter, clock, budget, Delay, retryEnabled);
                return new(first, second, provider, transport, counters, clock, pool, budget, pilot);
            } catch {
                transport?.Dispose();
                provider?.Dispose();
                if(second is not null)
                    await second.DisposeAsync();
                await first.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync() {
            client.Dispose();
            provider.Dispose();
            try { await second.DisposeAsync(); }
            finally { await first.DisposeAsync(); }
        }

        internal sealed class Counters {
            internal int A;
            internal int B;
        }
    }

    private sealed class BudgetProbe(IRetryBudget inner) : IRetryBudget {
        private int _checks;
        internal int Checks => Volatile.Read(ref _checks);
        public ValueTask<bool> TrySpendAsync(CancellationToken token) {
            Interlocked.Increment(ref _checks);
            return inner.TrySpendAsync(token);
        }
    }

    private sealed class PilotClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private readonly Channel<TimeSpan> _scheduled = Channel.CreateUnbounded<TimeSpan>();
        public override long TimestampFrequency => _clock.TimestampFrequency;
        public override long GetTimestamp() => _clock.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            var timer = _clock.CreateTimer(callback, state, dueTime, period);
            if(!_scheduled.Writer.TryWrite(dueTime))
                throw new InvalidOperationException("Could not observe the scheduled pilot timer.");
            return timer;
        }

        internal void Advance(TimeSpan elapsed) => _clock.Advance(elapsed);
        internal async Task WaitForDelayAsync(CancellationToken token) {
            while(await _scheduled.Reader.ReadAsync(token) != Delay) { }
        }
    }
}
