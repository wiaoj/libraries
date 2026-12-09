using System.Diagnostics.CodeAnalysis;
using System.Net;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Routing;

[Trait("Category", "Routing")]
public sealed class HttpBaseAddressTests {
    private const string PathAndQuery = "/orders?limit=10";
    private static readonly Uri LogicalBase = new("https://logical.example.test/");
    private static readonly Uri LogicalRequest = new(LogicalBase, PathAndQuery);
    private static readonly Uri BackendMount = new("https://backend.example.test/v1");
    private static readonly Uri ExpectedTarget = new("https://backend.example.test/v1/orders?limit=10");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HttpClientWithBaseAddressNormalizesTheRelativeRequestBeforeTheAdapter() {
        var pipeline = new RecordingPipeline();
        using var client = new HttpClient(pipeline.Adapter) { BaseAddress = LogicalBase };
        Uri relative = new(PathAndQuery, UriKind.Relative);
        using var request = new HttpRequestMessage(HttpMethod.Get, relative);

        using var response = await client.SendAsync(request, Cancellation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(LogicalRequest, pipeline.LogicalUri);
        Assert.True(pipeline.LogicalUri!.IsAbsoluteUri);
        Assert.Same(pipeline.LogicalUri, request.RequestUri);
        AssertRoutedOnce(pipeline, request);
    }

    [Fact]
    public async Task HttpClientWithoutBaseAddressRejectsRelativeRequestBeforeInvokingTheAdapter() {
        var pipeline = new RecordingPipeline();
        using var client = new HttpClient(pipeline.Adapter);
        Uri relative = new(PathAndQuery, UriKind.Relative);
        using var request = new HttpRequestMessage(HttpMethod.Get, relative);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(request, Cancellation));

        Assert.Null(pipeline.LogicalUri);
        Assert.Equal(0, pipeline.ContextCalls);
        Assert.Equal(0, pipeline.SelectionCalls);
        Assert.Equal(0, pipeline.Inner.Calls);
        Assert.Equal(0, pipeline.InFlight);
        Assert.False(request.TryGetSelectedEndpointId(out _));
        Assert.Same(relative, request.RequestUri);
    }

    [Fact]
    public async Task HttpClientWithoutBaseAddressCanSendAnExplicitAbsoluteLogicalRequest() {
        var pipeline = new RecordingPipeline();
        using var client = new HttpClient(pipeline.Adapter);
        using var request = new HttpRequestMessage(HttpMethod.Get, LogicalRequest);

        using var response = await client.SendAsync(request, Cancellation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Same(LogicalRequest, pipeline.LogicalUri);
        Assert.Same(LogicalRequest, request.RequestUri);
        AssertRoutedOnce(pipeline, request);
    }

    [Fact]
    public async Task HttpMessageInvokerSendsTheRawRelativeRequestAndPreservesTheBackendMount() {
        var pipeline = new RecordingPipeline();
        using var invoker = new HttpMessageInvoker(pipeline.Adapter);
        Uri relative = new(PathAndQuery, UriKind.Relative);
        using var request = new HttpRequestMessage(HttpMethod.Get, relative);

        using var response = await invoker.SendAsync(request, Cancellation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Same(relative, pipeline.LogicalUri);
        Assert.Same(relative, request.RequestUri);
        AssertRoutedOnce(pipeline, request);
    }

    private static void AssertRoutedOnce(RecordingPipeline pipeline, HttpRequestMessage request) {
        Assert.Equal(1, pipeline.ContextCalls);
        Assert.Equal(1, pipeline.SelectionCalls);
        Assert.Equal(1, pipeline.Inner.Calls);
        Assert.Equal(ExpectedTarget, pipeline.Inner.RoutedUri);
        Assert.Equal("/v1/orders?limit=10", pipeline.Inner.RoutedUri!.PathAndQuery);
        Assert.Equal(0, pipeline.InFlight);
        Assert.True(request.TryGetSelectedEndpointId(out EndpointId selected));
        Assert.Equal(EndpointId.From("test"), selected);
    }

    private sealed class RecordingPipeline : ILoadBalancer<Uri> {
        private readonly LoadBalancer<Uri> _selector = HttpTestSupport.CreateBalancer(BackendMount);

        internal RecordingPipeline() {
            Adapter = new LoadBalancedHttpMessageHandler(this, new LoadBalancedHttpOptions {
                ContextFactory = request => {
                    ContextCalls++;
                    LogicalUri = request.RequestUri;
                    return default;
                }
            }) { InnerHandler = Inner };
        }

        internal LoadBalancedHttpMessageHandler Adapter { get; }
        internal RecordingHandler Inner { get; } = new();
        internal Uri? LogicalUri { get; private set; }
        internal int ContextCalls { get; private set; }
        internal int SelectionCalls { get; private set; }
        internal int InFlight => _selector.Endpoints.Single().InFlight;
        public string PolicyName => _selector.PolicyName;

        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            SelectionCalls++;
            return _selector.TryAcquire(in context, out lease);
        }

        public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            SelectionCalls++;
            return _selector.TryAcquireExcluding(in context, excluded, out lease);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler {
        internal Uri? RoutedUri { get; private set; }
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            RoutedUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
