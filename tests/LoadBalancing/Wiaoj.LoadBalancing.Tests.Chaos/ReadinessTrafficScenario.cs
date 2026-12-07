using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Http;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Chaos.Helpers;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Chaos;

public sealed class ReadinessTrafficScenario(ITestOutputHelper output) {
    private const int RequestsPerPhase = 4;
    private static readonly EndpointId A = EndpointId.From("A");
    private static readonly EndpointId B = EndpointId.From("B");

    [Fact]
    public async Task FailedReadinessExcludesAUntilRecoveryIsPublished() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);

        var recoveryProbeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRecoveryProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int phase = 0;
        int aWork = 0, bWork = 0;

        await using var backendA = await LoopbackBackend.StartAsync(async context => {
            if(context.Request.Path == "/ready") {
                int state = Volatile.Read(ref phase);
                if(state == 2) {
                    recoveryProbeStarted.TrySetResult();
                    await finishRecoveryProbe.Task.WaitAsync(context.RequestAborted);
                }
                context.Response.StatusCode = state == 1 ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status204NoContent;
                return;
            }
            Interlocked.Increment(ref aWork);
            await context.Response.WriteAsync("A", context.RequestAborted);
        });

        await using var backendB = await LoopbackBackend.StartAsync(async context => {
            if(context.Request.Path == "/ready") {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            Interlocked.Increment(ref bWork);
            string? path = context.Request.Path.Value;
            context.Response.StatusCode = path switch {
                "/bad-gateway" => StatusCodes.Status502BadGateway,
                "/gateway-timeout" => StatusCodes.Status504GatewayTimeout,
                _ => StatusCodes.Status200OK
            };
            await context.Response.WriteAsync("B", context.RequestAborted);
        });

        TimeSpan interval = TimeSpan.FromMinutes(1);
        var clock = new ReadinessRoundClock(interval);
        EndpointPool<Uri> pool = new([new(A, backendA.Address), new(B, backendB.Address)],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        LoadBalancer<Uri> balancer = new(pool, new RoundRobinPolicy<Uri>());
        using var probe = new HttpEndpointReadinessProbe("/ready");
        using var client = new HttpClient(new LoadBalancedHttpMessageHandler(balancer) {
            InnerHandler = new SocketsHttpHandler {
                UseProxy = false, UseCookies = false, AllowAutoRedirect = false
            }
        }) { BaseAddress = backendA.Address, Timeout = Timeout.InfiniteTimeSpan };

        Task monitor = new EndpointReadinessMonitor<Uri>(pool, probe.CheckAsync, interval, TimeSpan.FromSeconds(15))
            .RunAsync(stop.Token);
        try {
            var round = await clock.WaitForRoundAsync(token);
            await ObservePhaseAsync("healthy", expectedA: 2);

            Volatile.Write(ref phase, 1);
            round.Advance();
            round = await clock.WaitForRoundAsync(token);
            await ObservePhaseAsync("A unready", expectedA: 0);
            await ObserveAsync("/bad-gateway", HttpStatusCode.BadGateway, expected: B);
            await ObserveAsync("/gateway-timeout", HttpStatusCode.GatewayTimeout, expected: B);

            Volatile.Write(ref phase, 2);
            round.Advance();
            await recoveryProbeStarted.Task.WaitAsync(token);
            await ObservePhaseAsync("A recovery probe incomplete", expectedA: 0);
            finishRecoveryProbe.TrySetResult();
            _ = await clock.WaitForRoundAsync(token);
            await ObservePhaseAsync("A recovered", expectedA: 2);

            Assert.Equal(4, Volatile.Read(ref aWork));
            Assert.Equal(14, Volatile.Read(ref bWork));
            Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        } finally {
            stop.Cancel();
            finishRecoveryProbe.TrySetResult();
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try {
                await monitor.WaitAsync(cleanup.Token);
            } catch(OperationCanceledException) when(monitor.IsCanceled) { }
        }

        async Task ObservePhaseAsync(string label, int expectedA) {
            int actualA = 0;
            for(int i = 0; i < RequestsPerPhase; i++)
                if(await ObserveAsync("/work", HttpStatusCode.OK, expected: null) == A)
                    actualA++;
            Assert.Equal(expectedA, actualA);
            output.WriteLine($"{label}: A={actualA}, B={RequestsPerPhase - actualA}");
        }

        async Task<EndpointId> ObserveAsync(string path, HttpStatusCode status, EndpointId? expected) {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            long start = Stopwatch.GetTimestamp();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            string body = await response.Content.ReadAsStringAsync(token);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            Assert.Equal(status, response.StatusCode);
            Assert.True(request.TryGetSelectedEndpointId(out EndpointId selected));
            Assert.True(selected == A || selected == B);
            if(expected is EndpointId expectedEndpoint)
                Assert.Equal(expectedEndpoint, selected);
            Assert.Equal(selected == A ? "A" : "B", body);
            output.WriteLine($"GET {path}: {(int)status}, backend={body}, response={elapsed.TotalMilliseconds:F2} ms");
            return selected;
        }
    }
}
