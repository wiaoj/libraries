using System.Diagnostics.CodeAnalysis;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Lifecycle;

public sealed class HttpCancellationTests {
    private static readonly EndpointDefinition<Uri> Backend =
        new(EndpointId.From("test"), new Uri("http://127.0.0.1/"));
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCanceledRequestSkipsCallbackSelectorAndTransport(bool hasBackend) {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var pool = NewPool(hasBackend);
        var selector = new Selector(pool);
        var transport = new Transport();
        int callbacks = 0;
        using var invoker = Create(selector, transport, _ => { callbacks++; return default; });
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://logical.test/work");
        cancel.Cancel();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => invoker.SendAsync(request, cancel.Token));

        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Equal(0, callbacks);
        Assert.Equal(0, selector.Calls);
        Assert.Equal(0, transport.Calls);
        Assert.All(pool.Endpoints, state => Assert.Equal(0, state.InFlight));
    }

    [Fact]
    public async Task PreCanceledReuseClearsPriorSelectionWithoutCallingUserCodeOrTransport() {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var selector = new Selector(NewPool(true));
        var transport = new Transport();
        int callbacks = 0;
        using var invoker = Create(selector, transport, _ => { callbacks++; return default; });
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://logical.test/work");

        using var first = await invoker.SendAsync(request, TestCancellation);
        Assert.True(request.TryGetSelectedEndpointId(out var selected));
        Assert.Equal(Backend.Id, selected);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invoker.SendAsync(request, cancel.Token));

        Assert.False(request.TryGetSelectedEndpointId(out _));
        Assert.Equal(1, callbacks);
        Assert.Equal(1, selector.Calls);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task CancellationFromContextCallbackSkipsSelectionAndSend() {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var selector = new Selector(NewPool(true));
        var transport = new Transport();
        using var invoker = Create(selector, transport, _ => { cancel.Cancel(); return default; });
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://logical.test/work");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invoker.SendAsync(request, cancel.Token));

        Assert.Equal(0, selector.Calls);
        Assert.Equal(0, transport.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationWhileSelectingWinsAndReleasesAnyAcquiredLease(bool hasBackend) {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestCancellation);
        var pool = NewPool(hasBackend);
        var selector = new Selector(pool) { AfterAcquire = cancel.Cancel };
        var transport = new Transport();
        using var invoker = Create(selector, transport, _ => default);
        var original = new Uri("http://logical.test/work");
        using var request = new HttpRequestMessage(HttpMethod.Get, original);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invoker.SendAsync(request, cancel.Token));

        Assert.Equal(1, selector.Calls);
        Assert.Equal(0, transport.Calls);
        Assert.Equal(original, request.RequestUri);
        Assert.All(pool.Endpoints, state => Assert.Equal(0, state.InFlight));
    }

    private static EndpointPool<Uri> NewPool(bool hasBackend) => new(hasBackend ? [Backend] : []);
    private static HttpMessageInvoker Create(Selector selector, Transport transport,
        Func<HttpRequestMessage, LoadBalancingContext> context) =>
        new(new LoadBalancedHttpMessageHandler(selector, new() { ContextFactory = context }) {
            InnerHandler = transport
        });

    private sealed class Selector(EndpointPool<Uri> pool) : ILoadBalancer<Uri> {
        private readonly LoadBalancer<Uri> _inner = new(pool, new RoundRobinPolicy<Uri>());
        public int Calls { get; private set; }
        public Action? AfterAcquire { get; init; }
        public string PolicyName => _inner.PolicyName;
        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            Calls++;
            bool acquired = _inner.TryAcquire(in context, out lease);
            AfterAcquire?.Invoke();
            return acquired;
        }

        public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            Calls++;
            bool acquired = _inner.TryAcquireExcluding(in context, excluded, out lease);
            AfterAcquire?.Invoke();
            return acquired;
        }
    }

    private sealed class Transport : HttpMessageHandler {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }
}
