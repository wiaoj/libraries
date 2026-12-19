using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Http;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Http;

public sealed class HttpRetryBudgetTests {
    [Fact]
    public async Task Named_clients_share_an_explicit_budget_and_never_charge_ineligible_requests() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var appBuilder = WebApplication.CreateSlimBuilder();
        appBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using WebApplication app = appBuilder.Build();
        int requests = 0;
        app.MapGet("/temporary", () => Results.StatusCode(Interlocked.Increment(ref requests) == 2 ? 200 : 503));
        app.MapPost("/unsafe", () => {
            Interlocked.Increment(ref requests);
            return Results.StatusCode(503);
        });
        app.MapGet("/long-retry-after", (HttpContext context) => {
            Interlocked.Increment(ref requests);
            context.Response.Headers.RetryAfter = "120";
            return Results.StatusCode(429);
        });
        await app.StartAsync(ct);

        var budget = new CountingBudget(RetryBudget.Local(1, TimeSpan.FromMinutes(5), new FakeTimeProvider()).TrySpendAsync);
        var inherited = new HttpRetryOptions { Delay = TimeSpan.Zero, Jitter = Percentage.Zero };
        inherited.UseRetryBudget(budget);
        var services = new ServiceCollection();
        foreach(string clientName in new[] { "first", "second" }) {
            services.AddHttpClient(clientName, client => client.BaseAddress = new Uri(app.Urls.Single()))
                .AddWiaojResilienceHandler(pipeline => pipeline.AddRetry(inherited.Merge(new HttpRetryOptions { MaxRetryAttempts = 1 })));
        }

        using ServiceProvider provider = services.BuildServiceProvider();
        IHttpClientFactory factory = provider.GetRequiredService<IHttpClientFactory>();
        using HttpClient first = factory.CreateClient("first");
        using HttpClient second = factory.CreateClient("second");
        using HttpResponseMessage throttled = await first.GetAsync("/long-retry-after", ct);
        using HttpResponseMessage unsafeMethod = await first.PostAsync("/unsafe", new StringContent("payload"), ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unsafeMethod.StatusCode);
        Assert.Equal(0, budget.Calls);
        Assert.Equal(2, requests);

        // Use a fresh count for the retry sequence; no calls remain active.
        Interlocked.Exchange(ref requests, 0);
        using HttpResponseMessage admitted = await first.GetAsync("/temporary", ct);
        using HttpResponseMessage denied = await second.GetAsync("/temporary", ct);
        Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
        Assert.Equal(3, requests);
        Assert.Equal(2, budget.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Denial_or_unknown_outcome_returns_the_original_live_response(bool throwsFromBudget) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var content = new TrackingHttpContent("original"u8.ToArray());
        var original = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = content };
        var budget = new CountingBudget(_ => throwsFromBudget
            ? ValueTask.FromException<bool>(new TimeoutException("No budget acknowledgement."))
            : ValueTask.FromResult(false));
        var transport = new StubHttpMessageHandler((_, _, _) => Task.FromResult(original));
        using ServiceProvider provider = BuildStubProvider(transport, MakeOptions(budget));
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("budget");
        using(HttpResponseMessage returned = await client.GetAsync("/read", HttpCompletionOption.ResponseHeadersRead, ct)) {
            Assert.Same(original, returned);
            Assert.False(content.IsDisposed);
            Assert.Equal("original", await returned.Content.ReadAsStringAsync(ct));
        }
        Assert.True(content.IsDisposed);
        Assert.Equal(1, transport.CallCount);
        Assert.Equal(1, budget.Calls);
    }

    [Fact]
    public async Task Admitted_retry_disposes_intermediate_response_before_the_extra_send() {
        var intermediate = new TrackingHttpContent("discard"u8.ToArray());
        var transport = new StubHttpMessageHandler((_, attempt, _) => {
            if(attempt == 1) {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = intermediate });
            }

            Assert.True(intermediate.IsDisposed);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var budget = new CountingBudget(_ => ValueTask.FromResult(true));
        using ServiceProvider provider = BuildStubProvider(transport, MakeOptions(budget));
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("budget");
        using HttpResponseMessage response = await client.GetAsync("/read", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, transport.CallCount);
        Assert.Equal(1, budget.Calls);
    }

    [Fact]
    public async Task Denied_retry_on_exception_keeps_the_original_failure() {
        var original = new HttpRequestException("origin failed");
        var transport = new StubHttpMessageHandler((_, _, _) => Task.FromException<HttpResponseMessage>(original));
        var budget = new CountingBudget(_ => ValueTask.FromResult(false));
        using ServiceProvider provider = BuildStubProvider(transport, MakeOptions(budget));
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("budget");
        Assert.Same(original, await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetAsync("/read", TestContext.Current.CancellationToken)));
        Assert.Equal(1, transport.CallCount);
        Assert.Equal(1, budget.Calls);
    }

    [Fact]
    public async Task Cancelling_during_retry_after_disposes_failed_response_without_charging() {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var scheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var content = new TrackingHttpContent("retry later"u8.ToArray());
        var budget = new CountingBudget(_ => ValueTask.FromResult(true));
        var transport = new StubHttpMessageHandler((_, _, _) => {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = content };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(20));
            return Task.FromResult(response);
        });
        HttpRetryOptions options = MakeOptions(budget);
        options.OnRetry = _ => {
            scheduled.TrySetResult();
            return ValueTask.CompletedTask;
        };
        using ServiceProvider provider = BuildStubProvider(transport, options);
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("budget");
        Task<HttpResponseMessage> pending = client.GetAsync("/read", cts.Token);
        await scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5), cts.Token);
        Assert.Equal(0, budget.Calls);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(0, budget.Calls);
        Assert.Equal(1, transport.CallCount);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task Merging_an_explicit_disable_clears_inherited_budget_without_mutating_the_original() {
        var budget = new CountingBudget(_ => ValueTask.FromResult(false));
        HttpRetryOptions inherited = MakeOptions(budget);
        var disabled = new HttpRetryOptions();
        disabled.DisableRetryBudget();
        var invalidBudget = Assert.Throws<Wiaoj.Preconditions.Exceptions.PrecaArgumentNullException>(
            () => disabled.UseRetryBudget(null!));
        Assert.Equal("budget", invalidBudget.ParamName);
        var transport = new StubHttpMessageHandler((_, attempt, _) =>
            Task.FromResult(new HttpResponseMessage(attempt % 2 == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));
        TrackingHttpContent intermediate = new("discarded"u8.ToArray());
        var stillBound = new StubHttpMessageHandler((_, attempt, _) => Task.FromResult(
            new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = intermediate }));

        using ServiceProvider unbudgeted = BuildStubProvider(transport, inherited.Merge(disabled));
        using HttpClient first = unbudgeted.GetRequiredService<IHttpClientFactory>().CreateClient("budget");
        using HttpResponseMessage success = await first.GetAsync("/read", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Equal(2, transport.CallCount);
        Assert.Equal(0, budget.Calls);

        using ServiceProvider bounded = BuildStubProvider(stillBound, inherited.DeepClone());
        using HttpClient second = bounded.GetRequiredService<IHttpClientFactory>().CreateClient("budget");
        using HttpResponseMessage denied = await second.GetAsync("/read", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
        Assert.Equal(1, stillBound.CallCount);
        Assert.Equal(1, budget.Calls);
        Assert.False(intermediate.IsDisposed);
    }

    private static HttpRetryOptions MakeOptions(IRetryBudget budget) {
        HttpRetryOptions options = new() { Delay = TimeSpan.Zero, Jitter = Percentage.Zero };
        options.UseRetryBudget(budget);
        return options;
    }

    private static ServiceProvider BuildStubProvider(HttpMessageHandler transport, HttpRetryOptions options) {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddHttpClient("budget", client => client.BaseAddress = new Uri("http://127.0.0.1"))
            .ConfigurePrimaryHttpMessageHandler(() => transport)
            .AddWiaojResilienceHandler(pipeline => pipeline.AddRetry(options));
        return services.BuildServiceProvider();
    }

    private sealed class CountingBudget(Func<CancellationToken, ValueTask<bool>> spend) : IRetryBudget {
        private int _calls;
        public int Calls => Volatile.Read(ref this._calls);

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            Interlocked.Increment(ref this._calls);
            return spend(cancellationToken);
        }
    }
}
