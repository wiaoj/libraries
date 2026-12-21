using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Http;
using Wiaoj.Resilience.Http.Internal;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Http;

public sealed class HttpRetryOwnershipTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opt_in_rejects_both_same_pipeline_and_separate_retry_owners_before_dispatch(bool separateHandlers) {
        var unguarded = UnavailableTransport();
        var guarded = UnavailableTransport();
        var services = new ServiceCollection();
        AddTwoOwners(AddClient(services, "unguarded", unguarded), separateHandlers);
        // Register the validator before the retry handlers to prove registration order does not hide them.
        AddTwoOwners(AddClient(services, "guarded", guarded).RequireSingleWiaojRetryOwner(), separateHandlers);
        using ServiceProvider provider = services.BuildServiceProvider();
        IHttpClientFactory factory = provider.GetRequiredService<IHttpClientFactory>();

        using HttpClient baseline = factory.CreateClient("unguarded");
        using HttpResponseMessage response = await baseline.GetAsync("/status", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(4, unguarded.CallCount);

        using HttpClient rejected = factory.CreateClient("guarded");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rejected.GetAsync("/status", TestContext.Current.CancellationToken));
        Assert.Contains("guarded", error.Message, StringComparison.Ordinal);
        Assert.Contains("more than one active Wiaoj retry layer", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, guarded.CallCount);
    }

    [Fact]
    public async Task One_active_retry_layer_plus_a_disabled_layer_is_valid_and_sends_at_most_two_requests() {
        var transport = UnavailableTransport();
        var services = new ServiceCollection();
        AddClient(services, "one-owner", transport)
            .AddWiaojResilienceHandler(pipeline => {
                pipeline.AddRetry(ConfigureOneRetry);
                pipeline.AddRetry(options => options.MaxRetryAttempts = 0);
            })
            .RequireSingleWiaojRetryOwner()
            .RequireSingleWiaojRetryOwner();
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("one-owner");
        using HttpResponseMessage response = await client.GetAsync("/status", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(2, transport.CallCount);
    }

    [Fact]
    public async Task Opt_in_allows_no_retry_handler_and_does_not_affect_any_other_client() {
        var transport = UnavailableTransport();
        var services = new ServiceCollection();
        AddClient(services, "no-owner", transport).RequireSingleWiaojRetryOwner();
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("no-owner");
        using HttpResponseMessage response = await client.GetAsync("/status", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, transport.CallCount);
    }

    [Fact]
    public async Task Owner_added_by_an_outer_filter_after_next_is_seen_before_transport() {
        var transport = UnavailableTransport();
        var services = new ServiceCollection();
        services.AddSingleton<IHttpMessageHandlerBuilderFilter, LateRetryFilter>();
        AddClient(services, "late-owner", transport)
            .AddWiaojRetryHandler(ConfigureOneRetry)
            .RequireSingleWiaojRetryOwner();
        using ServiceProvider provider = services.BuildServiceProvider();
        IHttpClientFactory factory = provider.GetRequiredService<IHttpClientFactory>();
        using HttpClient first = factory.CreateClient("late-owner");
        using HttpClient second = factory.CreateClient("late-owner");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            first.GetAsync("/first", TestContext.Current.CancellationToken));
        using var syncRequest = new HttpRequestMessage(HttpMethod.Get, "/second");
        Assert.Throws<InvalidOperationException>(() =>
            second.Send(syncRequest, TestContext.Current.CancellationToken));
        Assert.Equal(0, transport.CallCount);
    }

    [Fact]
    public async Task Rejection_keeps_inner_lifetime_owned_by_the_handler_chain() {
        using var first = new HttpResilienceDelegatingHandler([], retryOwnerCount: 1);
        using var second = new HttpResilienceDelegatingHandler([], retryOwnerCount: 1);
        var transport = new DisposalProbeTransport();
        var guard = new HttpRetryOwnershipGuard("lifetime", new List<DelegatingHandler> { first, second }) {
            InnerHandler = transport
        };
        using(var invoker = new HttpMessageInvoker(guard)) {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1/");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                invoker.SendAsync(request, TestContext.Current.CancellationToken));
            Assert.False(transport.WasDisposed);
            Assert.Equal(0, transport.Sends);
        }

        Assert.True(transport.WasDisposed);
    }

    [Fact]
    public async Task Same_full_name_owner_from_another_assembly_is_not_trusted() {
        var transport = UnavailableTransport();
        var services = new ServiceCollection();
        AddClient(services, "foreign-owner", transport)
            .AddHttpMessageHandler(() => new ForeignRetryOwnerHandler())
            .AddWiaojRetryHandler(ConfigureOneRetry)
            .RequireSingleWiaojRetryOwner();
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("foreign-owner");
        using HttpResponseMessage response = await client.GetAsync("/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        // The real HTTP retry owner is the only trusted owner; the same-named foreign interface is ignored.
        Assert.Equal(2, transport.CallCount);
    }

    private sealed class LateRetryFilter : IHttpMessageHandlerBuilderFilter {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder => {
            next(builder);
            if(builder.Name == "late-owner") {
                var retry = new HttpResiliencePipelineBuilder("late-owner", "late-owner", builder.Services);
                retry.AddRetry(ConfigureOneRetry);
                builder.AdditionalHandlers.Add(retry.BuildHandler());
            }
        };
    }

    private sealed class DisposalProbeTransport : HttpMessageHandler {
        public int Sends { get; private set; }
        public bool WasDisposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            this.Sends++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }

        protected override void Dispose(bool disposing) {
            if(disposing) {
                this.WasDisposed = true;
            }

            base.Dispose(disposing);
        }
    }

    private static void AddTwoOwners(IHttpClientBuilder client, bool separateHandlers) {
        if(separateHandlers) {
            client.AddWiaojRetryHandler(ConfigureOneRetry).AddWiaojRetryHandler(ConfigureOneRetry);
            return;
        }

        client.AddWiaojResilienceHandler(pipeline =>
            pipeline.AddRetry(ConfigureOneRetry).AddRetry(ConfigureOneRetry));
    }

    private static IHttpClientBuilder AddClient(IServiceCollection services, string name, HttpMessageHandler transport) =>
        services.AddHttpClient(name, client => client.BaseAddress = new Uri("http://127.0.0.1"))
            .ConfigurePrimaryHttpMessageHandler(() => transport);

    private static StubHttpMessageHandler UnavailableTransport() => new(static (_, _, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

    private static void ConfigureOneRetry(HttpRetryOptions options) {
        options.MaxRetryAttempts = 1;
        options.Delay = TimeSpan.Zero;
        options.Jitter = Percentage.Zero;
    }
}
