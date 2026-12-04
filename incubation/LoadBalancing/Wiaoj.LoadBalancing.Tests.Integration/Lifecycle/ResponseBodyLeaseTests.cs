using System.Net;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Lifecycle;

[Trait("Category", "Lifecycle")]
public sealed class ResponseBodyLeaseTests {
    [Fact]
    public async Task BodyScope_KeepsLeaseUntilNonemptyReadReachesEofAndPreservesHttpMetadata() {
        var balancer = CreateBalancer();
        using var source = new MemoryStream([1, 2, 3, 4]);
        using var invoker = CreateInvoker(balancer, new StreamContent(source));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/items");
        var original = request.RequestUri;
        CancellationToken token = TestContext.Current.CancellationToken;

        using var response = await invoker.SendAsync(request, token);
        Assert.Equal(original, request.RequestUri);
        Assert.True(request.TryGetSelectedEndpointId(out var selected));
        Assert.Equal(EndpointId.From("backend"), selected);
        Assert.Equal("lease-case", Assert.Single(response.Content.Headers.GetValues("X-Test-Content")));
        Assert.Equal(4L, response.Content.Headers.ContentLength);
        Assert.Equal(1, Active(balancer));

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        Assert.Equal(0, await stream.ReadAsync(Memory<byte>.Empty, token));
        Assert.Equal(1, Active(balancer));
        var buffer = new byte[4];
        Assert.Equal(4, await stream.ReadAsync(buffer, token));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, buffer);
        Assert.Equal(0, await stream.ReadAsync(buffer, token));
        Assert.Equal(0, Active(balancer));

        response.Dispose();
        Assert.Equal(0, Active(balancer));
    }

    [Fact]
    public async Task BodyScope_DefaultHttpClientBufferingReleasesBeforeReturn() {
        var balancer = CreateBalancer();
        using var client = new HttpClient(CreateHandler(balancer, new StringContent("content")));
        CancellationToken token = TestContext.Current.CancellationToken;

        using var response = await client.GetAsync("http://localhost/items", token);

        Assert.Equal(0, Active(balancer));
        Assert.Equal("content", await response.Content.ReadAsStringAsync(token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BodyScope_ReleasesWhenResponseOrStreamIsDisposedWithoutReading(bool streamOnly) {
        var balancer = CreateBalancer();
        using var invoker = CreateInvoker(balancer, new StringContent("content"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/items");
        CancellationToken token = TestContext.Current.CancellationToken;

        using var response = await invoker.SendAsync(request, token);
        Assert.Equal(1, Active(balancer));
        if(streamOnly) {
            var stream = await response.Content.ReadAsStreamAsync(token);
            await stream.DisposeAsync();
        } else {
            response.Dispose();
        }

        Assert.Equal(0, Active(balancer));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BodyScope_ReleasesOnReadFaultOrCancellation(bool cancel) {
        var balancer = CreateBalancer();
        using var source = new FailingReadStream();
        using var invoker = CreateInvoker(balancer, new StreamContent(source));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/items");
        CancellationToken token = TestContext.Current.CancellationToken;

        using var response = await invoker.SendAsync(request, token);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        Assert.Equal(1, Active(balancer));
        using var read = CancellationTokenSource.CreateLinkedTokenSource(token);
        if(cancel) {
            read.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
                _ = await stream.ReadAsync(new byte[1], read.Token);
            });
        } else {
            await Assert.ThrowsAsync<IOException>(async () => {
                _ = await stream.ReadAsync(new byte[1], read.Token);
            });
        }

        Assert.Equal(0, Active(balancer));
    }

    [Fact]
    public async Task BodyScope_DisposingStreamAndResponseClosesUnderlyingStreamOnce() {
        var balancer = CreateBalancer();
        var source = new SingleDisposeStream();
        using var invoker = CreateInvoker(balancer, new DirectStreamContent(source));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/items");
        CancellationToken token = TestContext.Current.CancellationToken;
        using var response = await invoker.SendAsync(request, token);
        var stream = await response.Content.ReadAsStreamAsync(token);

        await stream.DisposeAsync();
        Assert.Equal(0, Active(balancer));
        response.Dispose();

        Assert.Equal(1, source.DisposeCount);
    }

    private sealed class DirectStreamContent(Stream stream) : HttpContent {
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult(stream);

        protected override Task SerializeToStreamAsync(Stream destination, TransportContext? context) =>
            stream.CopyToAsync(destination);

        protected override bool TryComputeLength(out long length) {
            length = 0;
            return false;
        }
    }

    private sealed class SingleDisposeStream : MemoryStream {
        public int DisposeCount { get; private set; }

        protected override void Dispose(bool disposing) {
            if(disposing && ++DisposeCount > 1)
                throw new InvalidOperationException("The stream was disposed twice.");
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task BodyScope_DoesNotHoldADeclaredEmptyResponse() {
        var balancer = CreateBalancer();
        using var invoker = CreateInvoker(balancer, new StringContent(string.Empty));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/items");

        using var response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(0, Active(balancer));
    }

    private static LoadBalancer<Uri> CreateBalancer() =>
        new([new(EndpointId.From("backend"), new Uri("http://127.0.0.1/"))], new RoundRobinPolicy<Uri>());

    private static int Active(LoadBalancer<Uri> balancer) => Assert.Single(balancer.Endpoints).InFlight;

    private static HttpMessageInvoker CreateInvoker(LoadBalancer<Uri> balancer, HttpContent content) =>
        new(CreateHandler(balancer, content));

    private static LoadBalancedHttpMessageHandler CreateHandler(LoadBalancer<Uri> balancer, HttpContent content) {
        content.Headers.Add("X-Test-Content", "lease-case");
        return new LoadBalancedHttpMessageHandler(balancer, new LoadBalancedHttpOptions {
            HoldLeaseThroughResponseBody = true
        }) {
            InnerHandler = new ResponseHandler(content)
        };
    }

    private sealed class ResponseHandler(HttpContent content) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private sealed class FailingReadStream : MemoryStream {
        public override bool CanSeek => false;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            cancellationToken.IsCancellationRequested
                ? ValueTask.FromCanceled<int>(cancellationToken)
                : ValueTask.FromException<int>(new IOException("Synthetic response read failed."));
    }
}
