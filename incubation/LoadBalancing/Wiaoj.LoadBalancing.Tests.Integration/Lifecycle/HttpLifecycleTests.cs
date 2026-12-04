using System.Net;
using Microsoft.AspNetCore.Http;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Integration.Fixtures.HttpTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Integration.Lifecycle;

[Trait("Category", "Lifecycle")]
public sealed class HttpLifecycleTests {
    [Fact]
    public async Task Send_BackendCancellationReleasesLeaseAndRestoresOriginalUri() {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(async context => {
            entered.TrySetResult();
            try {
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            } catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) {
            }
        });

        LoadBalancer<Uri> balancer = CreateBalancer(backend.Address);
        using HttpClient client = new(CreateHandler(balancer));
        Uri original = new("http://localhost/wait");
        using HttpRequestMessage request = new(HttpMethod.Get, original);
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));

        Task<HttpResponseMessage> operation = client.SendAsync(request, cts.Token);
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(1, Assert.Single(balancer.Endpoints).InFlight);
        } finally {
            await cts.CancelAsync();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { using var response = await operation; });
        Assert.True(request.TryGetSelectedEndpointId(out var selected));
        Assert.Equal(EndpointId.From("test"), selected);
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
        Assert.Equal(original, request.RequestUri);
    }

    [Fact]
    public async Task Send_BackendTransportFailureReleasesLeaseAndRestoresOriginalUri() {
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(static context => {
            context.Abort();
            return Task.CompletedTask;
        });
        LoadBalancer<Uri> balancer = CreateBalancer(backend.Address);
        using HttpClient client = new(CreateHandler(balancer)) { Timeout = TimeSpan.FromSeconds(15) };
        Uri original = new("http://localhost/abort");
        using HttpRequestMessage request = new(HttpMethod.Get, original);

        await Assert.ThrowsAsync<HttpRequestException>(async () => {
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        });
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
        Assert.Equal(original, request.RequestUri);
    }

    [Theory]
    [InlineData("relative-backend", UriKind.Relative)]
    [InlineData("file:///ignored/", UriKind.Absolute)]
    public async Task Send_InvalidBackendReleasesLeaseWithoutSending(string target, UriKind kind) {
        LoadBalancer<Uri> balancer = CreateBalancer(new Uri(target, kind));
        using HttpMessageInvoker invoker = new(new LoadBalancedHttpMessageHandler(balancer) {
            InnerHandler = new NeverSendHandler()
        });
        Uri original = new("picture.jpg?width=320", UriKind.Relative);
        using HttpRequestMessage request = new(HttpMethod.Get, original);

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => {
            using var response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);
        });
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
        Assert.Equal(original, request.RequestUri);
    }

    [Fact]
    public async Task Send_OriginalRequestDoesNotRetainSelectionAcrossRejectedAttempts() {
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(
            static context => context.Response.WriteAsync("ok"));
        EndpointId id = EndpointId.From("test");
        var pool = new EndpointPool<Uri>([new(id, backend.Address)]);
        var balancer = new LoadBalancer<Uri>(pool, new RoundRobinPolicy<Uri>());
        using HttpMessageInvoker invoker = new(CreateHandler(balancer));
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/first");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using (var response = await invoker.SendAsync(request, cancellationToken)) {
            Assert.Equal("ok", await response.Content.ReadAsStringAsync(cancellationToken));
            Assert.True(request.TryGetSelectedEndpointId(out EndpointId prior));
            Assert.Equal(id, prior);
        }

        Assert.True(pool.SetEnabled(id, false));
        await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(request, cancellationToken));
        Assert.False(request.TryGetSelectedEndpointId(out _));

        Assert.True(pool.SetEnabled(id, true));
        using (var response = await invoker.SendAsync(request, cancellationToken)) {
            Assert.Equal("ok", await response.Content.ReadAsStringAsync(cancellationToken));
            Assert.True(request.TryGetSelectedEndpointId(out _));
        }

        pool.UpdateEndpoints([new(id, new Uri("invalid", UriKind.Relative))]);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => invoker.SendAsync(request, cancellationToken));
        Assert.False(request.TryGetSelectedEndpointId(out _));
        Assert.Equal(new Uri("http://localhost/first"), request.RequestUri);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public async Task Send_ReleasesLeaseWhenHeadersArriveWhileBodyIsStillPending() {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource sendHeaders = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource sendBody = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(async context => {
            entered.TrySetResult();
            await sendHeaders.Task.WaitAsync(context.RequestAborted);
            context.Response.ContentLength = 4;
            await context.Response.StartAsync(context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await sendBody.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsync("body", context.RequestAborted);
        });

        LoadBalancer<Uri> balancer = CreateBalancer(backend.Address);
        using HttpClient client = new(CreateHandler(balancer)) { Timeout = TimeSpan.FromSeconds(15) };
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/stream");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task<HttpResponseMessage> sending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);

        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            Assert.Equal(1, Assert.Single(balancer.Endpoints).InFlight);

            sendHeaders.TrySetResult();
            using HttpResponseMessage response = await sending;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);

            sendBody.TrySetResult();
            Assert.Equal("body", await response.Content.ReadAsStringAsync(cancellation).WaitAsync(TimeSpan.FromSeconds(10), cancellation));
        } finally {
            sendHeaders.TrySetResult();
            sendBody.TrySetResult();
        }
    }
}
