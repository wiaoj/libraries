using System.Diagnostics.CodeAnalysis;
using System.Net;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Lifecycle;

[Trait("Category", "Lifecycle")]
public sealed class ResponseOwnershipTests {
    [Fact]
    public async Task Send_DisposesUnreturnedResponseWhenCustomLeaseDisposalThrows() {
        var inner = new LoadBalancer<Uri>(
            [new(EndpointId.From("test"), new Uri("http://127.0.0.1/"))],
            new RoundRobinPolicy<Uri>());
        var error = new InvalidOperationException("Custom release failed.");
        using var body = new TrackingStream();
        using var invoker = new HttpMessageInvoker(new LoadBalancedHttpMessageHandler(new ThrowingBalancer(inner, error)) {
            InnerHandler = new ResponseHandler(body)
        });
        Uri original = new("http://localhost/first");
        using var request = new HttpRequestMessage(HttpMethod.Get, original);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => invoker.SendAsync(request, TestContext.Current.CancellationToken));

        Assert.Same(error, thrown);
        Assert.Equal(1, body.DisposeCount);
        Assert.Equal(original, request.RequestUri);
        Assert.Equal(0, Assert.Single(inner.Endpoints).InFlight);
    }

    [Fact]
    public async Task Send_PreservesReadFailureAndReportsCustomLeaseFailureOnExplicitDispose() {
        var inner = new LoadBalancer<Uri>(
            [new(EndpointId.From("test"), new Uri("http://127.0.0.1/"))],
            new RoundRobinPolicy<Uri>());
        var readError = new IOException("Synthetic response read failed.");
        var releaseError = new InvalidOperationException("Custom release failed.");
        using var invoker = new HttpMessageInvoker(
            new LoadBalancedHttpMessageHandler(new ThrowingBalancer(inner, releaseError),
                new() { HoldLeaseThroughResponseBody = true }) {
                InnerHandler = new ResponseHandler(new ThrowingReadStream(readError))
            });
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/first");
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using var response = await invoker.SendAsync(request, cancellation);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);

        var error = await Assert.ThrowsAsync<IOException>(() => stream.ReadAsync(new byte[1], cancellation).AsTask());

        Assert.Same(readError, error);
        Assert.Equal(1, Assert.Single(inner.Endpoints).InFlight);
        var disposeError = await Assert.ThrowsAsync<InvalidOperationException>(async () => await stream.DisposeAsync());
        Assert.Same(releaseError, disposeError);
        Assert.Equal(0, Assert.Single(inner.Endpoints).InFlight);
    }

    private sealed class ThrowingReadStream(IOException error) : MemoryStream {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(error);
    }

    private sealed class ResponseHandler(Stream body) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
    }

    private sealed class TrackingStream : MemoryStream {
        public int DisposeCount { get; private set; }
        protected override void Dispose(bool disposing) {
            if(disposing)
                DisposeCount++;

            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingBalancer(ILoadBalancer<Uri> inner, InvalidOperationException error) : ILoadBalancer<Uri> {
        public string PolicyName => inner.PolicyName;

        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            if(!inner.TryAcquire(in context, out var acquired)) {
                lease = null;
                return false;
            }

            lease = new ThrowingLease(acquired, error);
            return true;
        }

        public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            if(!inner.TryAcquireExcluding(in context, excluded, out var acquired)) {
                lease = null;
                return false;
            }

            lease = new ThrowingLease(acquired, error);
            return true;
        }
    }

    private sealed class ThrowingLease(ILoadBalancerLease<Uri> inner, InvalidOperationException error) : ILoadBalancerLease<Uri> {
        public EndpointId EndpointId => inner.EndpointId;
        public Uri Endpoint => inner.Endpoint;
        public IEndpointState<Uri> State => inner.State;
        public TimeSpan Complete() => inner.Complete();

        public void Dispose() {
            inner.Dispose();
            throw error;
        }
    }
}
