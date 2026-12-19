using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Http;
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

        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient("guarded"));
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
