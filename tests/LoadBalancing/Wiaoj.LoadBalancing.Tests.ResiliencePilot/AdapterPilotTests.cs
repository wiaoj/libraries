using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Resilience;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Wiaoj.Net;
using Wiaoj.Resilience;
using Xunit;
using RetryAfter = Wiaoj.Http.RetryAfter;

namespace Wiaoj.LoadBalancing.Tests.ResiliencePilot;

// Exercises the opt-in adapter against two owned loopback origins, not the manual pilot composition.
public sealed class AdapterPilotTests {
    private static readonly EndpointId A = EndpointId.From("a"), B = EndpointId.From("b");
    // Virtual time advances 20 ms per loop step, so leave room for slow CI where real HTTP
    // outlasts several steps.
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Two_owned_endpoints_are_reached_and_no_endpoint_lease_leaks() {
        int firstHits = 0, secondHits = 0;
        await using var first = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref firstHits);
            return context.Response.WriteAsync("first", context.RequestAborted);
        });
        await using var second = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref secondHits);
            return context.Response.WriteAsync("second", context.RequestAborted);
        });
        var circuit = new CountingCircuit();
        using ServiceProvider provider = BuildProvider(first, second, circuit, ResiliencePipeline.Empty);
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<Uri>>("owned");
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-get");
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>("owned");

        var one = await executor.ExecuteOnceAsync(default, Attempt(), Deadline, (endpoint, token) => SendAsync(endpoint, client, token));
        var two = await executor.ExecuteOnceAsync(default, Attempt(), Deadline, (endpoint, token) => SendAsync(endpoint, client, token));

        Assert.Equal(HttpStatusCode.OK, one.Execution.Value.Status);
        Assert.Equal(HttpStatusCode.OK, two.Execution.Value.Status);
        Assert.Equal(1, Volatile.Read(ref firstHits));
        Assert.Equal(1, Volatile.Read(ref secondHits));
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    // The adapter forwards the caller's observation; it does not classify HTTP. The shipping
    // LoadBalancedHttpMessageHandler maps every 503 to BackendFailure and 429 to Responded, so these
    // counters describe the caller-supplied mapping in SendAsync, not HTTP classification.
    [Theory]
    [InlineData(429, true, 0, 2)]
    [InlineData(503, true, 0, 2)]
    [InlineData(503, false, 2, 0)]
    public async Task Caller_status_and_advice_are_forwarded_and_the_circuit_sees_one_observation(
        int status, bool includeAdvice, int expectedFailures, int expectedSuccesses) {
        await using var first = await LoopbackBackend.StartAsync(context => Respond(context, status, includeAdvice));
        await using var second = await LoopbackBackend.StartAsync(context => Respond(context, status, includeAdvice));
        var circuit = new CountingCircuit();
        using ServiceProvider provider = BuildProvider(first, second, circuit, ResiliencePipeline.Empty);
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<Uri>>("owned");
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-get");
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>("owned");

        var one = await executor.ExecuteOnceAsync(default, Attempt(), Deadline, (endpoint, token) => SendAsync(endpoint, client, token));
        var two = await executor.ExecuteOnceAsync(default, Attempt(), Deadline, (endpoint, token) => SendAsync(endpoint, client, token));

        Assert.Equal((HttpStatusCode)status, one.Execution.Value.Status);
        Assert.Equal((HttpStatusCode)status, two.Execution.Value.Status);
        Assert.Equal(includeAdvice ? TimeSpan.FromSeconds(4) : (TimeSpan?)null, one.Execution.Value.RetryAfter);
        Assert.Equal(expectedFailures, circuit.Failures);
        Assert.Equal(expectedSuccesses, circuit.Successes);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task No_route_is_an_admission_denial_without_a_circuit_call_or_lease() {
        int hits = 0;
        await using var first = await LoopbackBackend.StartAsync(context => { Interlocked.Increment(ref hits); return Task.CompletedTask; });
        await using var second = await LoopbackBackend.StartAsync(context => { Interlocked.Increment(ref hits); return Task.CompletedTask; });
        var circuit = new CountingCircuit();
        using ServiceProvider provider = BuildProvider(first, second, circuit, ResiliencePipeline.Empty);
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<Uri>>("owned");
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-get");
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>("owned");
        Assert.True(pool.SetEnabled(A, false));
        Assert.True(pool.SetEnabled(B, false));

        var result = await executor.ExecuteOnceAsync(default, Attempt(), Deadline, (endpoint, token) => SendAsync(endpoint, client, token));

        Assert.True(result.IsExecution);
        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, result.Execution.Status);
        Assert.Equal(0, Volatile.Read(ref hits));
        Assert.Equal(0, circuit.Acquires);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task One_shared_budget_bounds_physical_sends_and_adds_no_second_retry_loop() {
        await using var first = await LoopbackBackend.StartAsync(context => Respond(context, 503, includeAdvice: false));
        await using var second = await LoopbackBackend.StartAsync(context => Respond(context, 503, includeAdvice: false));

        // The unguarded 6-vs-3 comparison lives in the adapter unit test, where the pool has enough
        // endpoints not to run out of routes first.
        (int guarded, int leases) = await SendWithRetryAsync(
            first, second, RetryBudget.Local(1, TimeSpan.FromMinutes(1), TimeProvider.System), maxRetryAttempts: 5);

        Assert.Equal(2, guarded); // one shared allowance: the initial send plus one extra.
        Assert.Equal(0, leases);
    }

    private static async Task<(int Sends, int InFlight)> SendWithRetryAsync(
        LoopbackBackend first, LoopbackBackend second, IRetryBudget? budget, int maxRetryAttempts) {
        RetryOptions options = new() {
            MaxRetryAttempts = maxRetryAttempts,
            Delay = TimeSpan.Zero,
            Jitter = Wiaoj.Primitives.Percentage.Zero
        };
        if(budget is not null) {
            options.UseRetryBudget(budget);
        }

        IResiliencePipeline pipeline = ResiliencePipeline.Builder.AddRetry(new RetryStrategy(options)).Build();
        using ServiceProvider provider = BuildProvider(first, second, new CountingCircuit(), pipeline);
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<Uri>>("owned");
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-get");
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>("owned");
        int sends = 0;

        await Assert.ThrowsAsync<HttpRequestException>(() => executor.ExecuteOnceAsync(default, Attempt(), Deadline,
            (endpoint, token) => ThrowingSendAsync(endpoint, client, () => Interlocked.Increment(ref sends), token)).AsTask());

        return (sends, pool.Endpoints.Sum(endpoint => endpoint.InFlight));
    }

    private static async ValueTask<LoadBalancingWorkResult<Reply>> ThrowingSendAsync(
        Uri endpoint, HttpClient client, Action onSend, CancellationToken cancellationToken) {
        onSend();
        using HttpResponseMessage response = await client.GetAsync(new Uri(endpoint, "work"), cancellationToken);
        throw new HttpRequestException("retryable", null, response.StatusCode);
    }

    [Fact]
    public async Task Retrying_pipeline_reacquires_before_backoff_and_leaves_no_lease() {
        int firstHits = 0, secondHits = 0;
        await using var first = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref firstHits);
            return Respond(context, 503, includeAdvice: false);
        });
        await using var second = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref secondHits);
            return Respond(context, 200, includeAdvice: false);
        });
        FakeTimeProvider clock = new();
        var circuit = new CountingCircuit();
        int inFlightAtBackoff = -1;
        IEndpointPool<Uri>? pool = null;
        RetryOptions options = new() {
            MaxRetryAttempts = 1,
            Delay = TimeSpan.FromMilliseconds(100),
            Jitter = Wiaoj.Primitives.Percentage.Zero
        };
        options.OnRetry = _ => {
            inFlightAtBackoff = pool!.Endpoints.Sum(endpoint => endpoint.InFlight);
            return ValueTask.CompletedTask;
        };
        IResiliencePipeline pipeline = ResiliencePipeline.Builder.AddRetry(new RetryStrategy(options, clock)).Build();
        using ServiceProvider provider = BuildProvider(first, second, circuit, pipeline, clock);
        var executor = provider.GetRequiredKeyedService<ILoadBalancingResilientExecutor<Uri>>("owned");
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-get");
        pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>("owned");

        await RunToCompletionAsync(clock, () => executor.ExecuteOnceAsync(default, Attempt(), Deadline,
            async (endpoint, token) => {
                using HttpResponseMessage response = await client.GetAsync(new Uri(endpoint, "work"), token);
                if(response.StatusCode == HttpStatusCode.ServiceUnavailable) {
                    throw new HttpRequestException("retryable", null, response.StatusCode);
                }

                return new LoadBalancingWorkResult<Reply>(
                    new Reply(response.StatusCode, RetryAfter.GetDelay(response.Headers, clock)),
                    EndpointObservation.Responded);
            }).AsTask());

        Assert.Equal(1, firstHits);
        Assert.Equal(1, secondHits);
        Assert.Equal(0, inFlightAtBackoff);
        Assert.Equal(2, circuit.Acquires);
        Assert.Equal(0, circuit.Failures);
        Assert.Equal(1, circuit.Successes);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    private static async Task RunToCompletionAsync(FakeTimeProvider clock, Func<Task> action) {
        Task pending = action();
        for(int step = 0; !pending.IsCompleted; step++) {
            Assert.True(step < 2_000,
                $"The operation did not complete after {step * 20}ms of virtual time; its deadline or a wait is stuck.");
            clock.Advance(TimeSpan.FromMilliseconds(20));
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        await pending;
    }

    private static ServiceProvider BuildProvider(
        LoopbackBackend first, LoopbackBackend second, CountingCircuit circuit, IResiliencePipeline pipeline,
        TimeProvider? clock = null) {
        var services = new ServiceCollection();
        if(clock is not null) {
            services.AddSingleton<TimeProvider>(clock);
        }
        services.AddWiaojResilience(resilience => {
            resilience.AddPolicy("shared", _ => circuit);
            resilience.AddPipelinePolicy("work", _ => pipeline);
        });
        services.AddLoadBalancing(lb => lb.AddKeyedPool<Uri>("owned", pool => {
            pool.AddEndpoint(A, first.Address);
            pool.AddEndpoint(B, second.Address);
            pool.UseResilience(resilience => resilience.UsePipeline("work").UseCircuitBreaker("shared"));
        }));
        services.AddHttpClient("owned-get", client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                UseProxy = false,
                UseCookies = false,
                AllowAutoRedirect = false
            })
            .AddOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly with {
                AllowedScopes = new HashSet<IPAddressScope>(),
                AllowedNetworks = [IPNetwork.Parse("127.0.0.1/32")],
                AllowedPorts = new HashSet<int> { first.Address.Port, second.Address.Port }
            });
        return services.BuildServiceProvider();
    }

    private static async ValueTask<LoadBalancingWorkResult<Reply>> SendAsync(
        Uri endpoint, HttpClient client, CancellationToken cancellationToken) {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(endpoint, "work"));
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        TimeSpan? retryAfter = RetryAfter.GetDelay(response.Headers, TimeProvider.System);
        EndpointObservation observation = response.StatusCode == HttpStatusCode.ServiceUnavailable && retryAfter is null
            ? EndpointObservation.BackendFailure
            : EndpointObservation.Responded;
        return new(new Reply(response.StatusCode, retryAfter), observation);
    }

    private static Task Respond(HttpContext context, int status, bool includeAdvice) {
        context.Response.StatusCode = status;
        if(includeAdvice) {
            context.Response.Headers.RetryAfter = "4";
        }

        return Task.CompletedTask;
    }

    private static LoadBalancingAttemptId Attempt() => new("attempt");

    private sealed record Reply(HttpStatusCode Status, TimeSpan? RetryAfter);

    private sealed class CountingCircuit : ICircuitBreaker {
        private int _acquires, _failures, _successes;
        public int Acquires => Volatile.Read(ref this._acquires);
        public int Failures => Volatile.Read(ref this._failures);
        public int Successes => Volatile.Read(ref this._successes);

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._acquires);
            return ValueTask.FromResult(CircuitExecutionDecision.Allowed());
        }

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CircuitState.Closed);

        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._successes);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._failures);
            return ValueTask.CompletedTask;
        }
    }

}
