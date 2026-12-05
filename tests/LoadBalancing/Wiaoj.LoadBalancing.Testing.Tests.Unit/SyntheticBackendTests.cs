using System.Net;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Testing.Tests.Unit;

[Trait("Category", "SyntheticBackend")]
public sealed class SyntheticBackendTests {
    [Fact]
    public async Task PassiveHealthFailsOverAndRecoversUsingTheRealBalancer() {
        var clock = new FakeTimeProvider();
        var cooldown = TimeSpan.FromSeconds(4);
        var pool = new EndpointPool<Uri>([
            new(EndpointId.From("primary"), new Uri("https://primary.example.test/")),
            new(EndpointId.From("backup"), new Uri("https://backup.example.test/"))],
            new EndpointPoolOptions {
                TimeProvider = clock,
                PassiveHealth = new() { FailureThreshold = 1, Cooldown = cooldown }
            });
        using SyntheticBackendHandler backend = CreateBackend(clock);
        using HttpMessageInvoker client = CreateClient(pool, backend);

        backend.SetStatus("primary", HttpStatusCode.ServiceUnavailable);
        Assert.Equal(("primary", HttpStatusCode.ServiceUnavailable), await SendAsync(client, TestContext.Current.CancellationToken));
        for (int i = 0; i < 3; i++)
            Assert.Equal(("backup", HttpStatusCode.OK), await SendAsync(client, TestContext.Current.CancellationToken));
        backend.SetStatus("primary", HttpStatusCode.OK);
        clock.Advance(cooldown + TimeSpan.FromTicks(1));
        var recovered = new[] { await SendAsync(client, TestContext.Current.CancellationToken), await SendAsync(client, TestContext.Current.CancellationToken) };
        Assert.Contains(("primary", HttpStatusCode.OK), recovered);
        Assert.Contains(("backup", HttpStatusCode.OK), recovered);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        Assert.Equal(new("primary", BackendOutcome.Response, HttpStatusCode.ServiceUnavailable),
            backend.GetObservations()[0]);
    }

    [Fact]
    public async Task ExplicitReleaseCompletesHeldRequestAndReleasesBalancerLease() {
        var pool = PrimaryOnly();
        using SyntheticBackendHandler backend = CreateBackend();
        using HttpMessageInvoker client = CreateClient(pool, backend);
        using BackendHold hold = backend.Hold("primary", TimeSpan.FromSeconds(5));
        Task<(string, HttpStatusCode)> request = SendAsync(client, TestContext.Current.CancellationToken);
        await hold.WaitForArrivalAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        Assert.False(request.IsCompleted);
        hold.Dispose();
        Assert.Equal(("primary", HttpStatusCode.OK), await request);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(("primary", HttpStatusCode.OK), await SendAsync(client, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailureOrCancellationDoesNotLeakBalancerLease(bool cancel) {
        var clock = new FakeTimeProvider();
        var pool = PrimaryOnly();
        using SyntheticBackendHandler backend = CreateBackend(clock);
        using HttpMessageInvoker client = CreateClient(pool, backend);
        using BackendHold hold = backend.Hold("primary", TimeSpan.FromSeconds(5));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<(string, HttpStatusCode)> request = SendAsync(client, cts.Token);
        await hold.WaitForArrivalAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        if (cancel) {
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await request; });
        } else {
            clock.Advance(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<TimeoutException>(async () => { await request; });
        }
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(new("primary", cancel ? BackendOutcome.Canceled : BackendOutcome.TimedOut, null),
            Assert.Single(backend.GetObservations()));
        hold.Dispose();
        Assert.Equal(("primary", HttpStatusCode.OK), await SendAsync(client, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DisposingBackendCancelsPendingHoldAndReleasesLease() {
        var pool = PrimaryOnly();
        using SyntheticBackendHandler backend = CreateBackend();
        using HttpMessageInvoker client = CreateClient(pool, backend);
        using BackendHold hold = backend.Hold("primary", TimeSpan.FromSeconds(5));
        Task<(string, HttpStatusCode)> request = SendAsync(client, TestContext.Current.CancellationToken);
        await hold.WaitForArrivalAsync(TestContext.Current.CancellationToken);
        backend.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await request; });
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public async Task ReleasingBeforeArrivalCancelsWaiterAndDoesNotBlockFutureRequest() {
        var pool = PrimaryOnly();
        using SyntheticBackendHandler backend = CreateBackend();
        using HttpMessageInvoker client = CreateClient(pool, backend);
        using BackendHold hold = backend.Hold("primary", TimeSpan.FromSeconds(5));
        Task waiting = hold.WaitForArrivalAsync(TestContext.Current.CancellationToken);
        hold.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(("primary", HttpStatusCode.OK), await SendAsync(client, TestContext.Current.CancellationToken));
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public async Task ObservationSnapshotRetainsOnlyTheLatestCompletions() {
        var pool = PrimaryOnly();
        using var backend = new SyntheticBackendHandler(
            new Dictionary<string, string> { ["primary"] = "primary.example.test" }, observationLimit: 2);
        using HttpMessageInvoker client = CreateClient(pool, backend);

        await SendAsync(client, TestContext.Current.CancellationToken);
        backend.SetStatus("primary", HttpStatusCode.ServiceUnavailable);
        await SendAsync(client, TestContext.Current.CancellationToken);
        var snapshot = backend.GetObservations();
        backend.SetStatus("primary", HttpStatusCode.OK);
        await SendAsync(client, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable },
            snapshot.Select(item => item.Status!.Value));
        Assert.Equal(new[] { HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK },
            backend.GetObservations().Select(item => item.Status!.Value));
    }

    private static EndpointPool<Uri> PrimaryOnly() =>
        new([new(EndpointId.From("primary"), new Uri("https://primary.example.test/"))]);

    private static SyntheticBackendHandler CreateBackend(TimeProvider? clock = null) =>
        new(new Dictionary<string, string> {
            ["primary"] = "primary.example.test",
            ["backup"] = "backup.example.test"
        }, timeProvider: clock);

    private static HttpMessageInvoker CreateClient(EndpointPool<Uri> pool, SyntheticBackendHandler backend) =>
        new(new LoadBalancedHttpMessageHandler(new LoadBalancer<Uri>(pool, new RoundRobinPolicy<Uri>())) {
            InnerHandler = backend
        });

    private static async Task<(string, HttpStatusCode)> SendAsync(
        HttpMessageInvoker client, CancellationToken token) {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://logical.example.test/health");
        using var response = await client.SendAsync(request, token);
        return (await response.Content.ReadAsStringAsync(token), response.StatusCode);
    }
}
