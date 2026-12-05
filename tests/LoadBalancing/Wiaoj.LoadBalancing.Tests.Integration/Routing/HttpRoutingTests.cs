using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Integration.Fixtures.HttpTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Integration.Routing;

[Trait("Category", "Routing")]
public sealed class HttpRoutingTests {
    [Fact]
    public async Task Send_RoutesAcrossTwoBackendsPreservingPathAndQuery() {
        static RequestDelegate Echo(string name) => context =>
            context.Response.WriteAsync($"{name}:{context.Request.Path}{context.Request.QueryString}");

        await using LoopbackBackend first = await LoopbackBackend.StartAsync(Echo("first"));
        await using LoopbackBackend second = await LoopbackBackend.StartAsync(Echo("second"));

        LoadBalancer<Uri> balancer = new(
            [new(EndpointId.From("a"), new Uri(first.Address, "assets/")), new(EndpointId.From("b"), new Uri(second.Address, "assets/"))],
            new RoundRobinPolicy<Uri>());
        using HttpClient client = new(CreateHandler(balancer));
        Uri original = new("http://localhost/photos/picture.jpg?w=320&label=a%2Fb&label=c");

        foreach (string expected in new[] { "first", "second", "first", "second" }) {
            using HttpRequestMessage request = new(HttpMethod.Get, original);
            using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Equal($"{expected}:/assets/photos/picture.jpg?w=320&label=a%2Fb&label=c", body);
            Assert.True(request.TryGetSelectedEndpointId(out var selected));
            Assert.Equal(EndpointId.From(expected == "first" ? "a" : "b"), selected);
            Assert.Equal(original, request.RequestUri);
        }
        Assert.All(balancer.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task Send_RelativeRequestIsRoutedUnderBackendBasePath() {
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(static context =>
            context.Response.WriteAsync($"{context.Request.Path}{context.Request.QueryString}"));
        LoadBalancer<Uri> balancer = CreateBalancer(new Uri(backend.Address, "assets/"));
        using HttpMessageInvoker invoker = new(CreateHandler(balancer));
        Uri original = new("photos/picture.jpg?w=320", UriKind.Relative);
        using HttpRequestMessage request = new(HttpMethod.Get, original);

        using HttpResponseMessage response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/assets/photos/picture.jpg?w=320", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(request.TryGetSelectedEndpointId(out var selected));
        Assert.Equal(EndpointId.From("test"), selected);
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
        Assert.Equal(original, request.RequestUri);
    }

    [Theory]
    [InlineData("/v1/")]
    [InlineData("/v1")]
    public async Task Send_AbsoluteAndRelativeLogicalPathsKeepTheBackendMount(string mount) {
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(static context =>
            context.Response.WriteAsync(context.Features.Get<IHttpRequestFeature>()!.RawTarget));
        LoadBalancer<Uri> balancer = CreateBalancer(new Uri(backend.Address, mount));
        using HttpMessageInvoker invoker = new(CreateHandler(balancer));
        using HttpClient client = new(CreateHandler(balancer)) { BaseAddress = new Uri("http://localhost/") };
        const string pathAndQuery = "/users/account%2Fname/?label=a%2Fb&label=c";
        Uri normalised = new(client.BaseAddress, pathAndQuery);
        var cases = new (HttpMessageInvoker Sender, Uri Target, Uri Restored)[] {
            (invoker, normalised, normalised),
            (invoker, new Uri(pathAndQuery, UriKind.Relative), new Uri(pathAndQuery, UriKind.Relative)),
            (invoker, new Uri(pathAndQuery.TrimStart('/'), UriKind.Relative), new Uri(pathAndQuery.TrimStart('/'), UriKind.Relative)),
            (client, new Uri(pathAndQuery, UriKind.Relative), normalised),
            (client, new Uri(pathAndQuery.TrimStart('/'), UriKind.Relative), normalised)
        };

        foreach(var (sender, target, restored) in cases) {
            using HttpRequestMessage request = new(HttpMethod.Get, target);
            using HttpResponseMessage response = await sender.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            string rawTarget = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Equal($"/v1{pathAndQuery}", rawTarget);
            Assert.Equal(restored, request.RequestUri);
            Assert.True(request.TryGetSelectedEndpointId(out var endpoint));
            Assert.Equal(EndpointId.From("test"), endpoint);
        }
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
    }

    [Theory]
    [InlineData("/v1/")]
    [InlineData("/v1")]
    public async Task Send_QueryOnlyRelativeReferenceKeepsTheExactBackendPath(string mount) {
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(static context =>
            context.Response.WriteAsync(context.Features.Get<IHttpRequestFeature>()!.RawTarget));
        LoadBalancer<Uri> balancer = CreateBalancer(new Uri(backend.Address, mount));
        using HttpMessageInvoker invoker = new(CreateHandler(balancer));
        const string query = "?label=a%2Fb&label=c";
        Uri original = new(query, UriKind.Relative);
        using HttpRequestMessage request = new(HttpMethod.Get, original);

        using HttpResponseMessage response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mount + query, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(original, request.RequestUri);
    }

    [Fact]
    public async Task Send_RelativeRequestWithSameOriginKeepsConfiguredBackend() {
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(static context =>
            context.Response.WriteAsync($"{context.Request.Path}{context.Request.QueryString}"));
        LoadBalancer<Uri> balancer = CreateBalancer(new Uri(backend.Address, "assets/"));
        using HttpMessageInvoker invoker = new(CreateHandler(balancer));
        Uri original = new($"//{backend.Address.Authority}/photos/picture.jpg?w=320", UriKind.Relative);
        using HttpRequestMessage request = new(HttpMethod.Get, original);

        using HttpResponseMessage response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/assets/photos/picture.jpg?w=320", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(request.TryGetSelectedEndpointId(out _));
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
        Assert.Equal(original, request.RequestUri);
    }

    [Fact]
    public async Task Send_ConfiguredBackendWithCredentialsIsRejectedAndReleasesLease() {
        LoadBalancer<Uri> balancer = CreateBalancer(new Uri("http://fixture:unused@127.0.0.1:1/assets/"));
        using HttpMessageInvoker invoker = new(new LoadBalancedHttpMessageHandler(balancer) {
            InnerHandler = new NeverSendHandler()
        });
        Uri original = new("picture.jpg", UriKind.Relative);
        using HttpRequestMessage request = new(HttpMethod.Get, original);

        ArgumentException error = await Assert.ThrowsAnyAsync<ArgumentException>(async () => {
            using var response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);
        });

        Assert.Equal("baseEndpoint", error.ParamName);
        Assert.False(request.TryGetSelectedEndpointId(out _));
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
        Assert.Equal(original, request.RequestUri);
    }

    [Fact]
    public async Task Send_RelativeAuthorityChangeIsRejectedAndReleasesLease() {
        LoadBalancer<Uri> balancer = CreateBalancer(new Uri("http://127.0.0.1:1/assets/"));
        using HttpMessageInvoker invoker = new(new LoadBalancedHttpMessageHandler(balancer) {
            InnerHandler = new NeverSendHandler()
        });
        Uri original = new("//127.0.0.1:2/picture.jpg", UriKind.Relative);
        using HttpRequestMessage request = new(HttpMethod.Get, original);

        ArgumentException error = await Assert.ThrowsAnyAsync<ArgumentException>(async () => {
            using var response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);
        });

        Assert.Equal("requestUri", error.ParamName);
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
        Assert.Equal(original, request.RequestUri);
    }
}
