using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Http;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Http;

// A Retry-After wait and an outer deadline compete for the same cancellation token.
public sealed class HttpDeadlineRetryAfterTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_deadline_shorter_than_retry_after_never_sends_a_second_request() {
        FakeTimeProvider clock = new();
        TrackingHttpContent content = new("slow down"u8.ToArray());
        StubHttpMessageHandler transport = new((_, attempt, _) => {
            if(attempt > 1) {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            HttpResponseMessage throttled = new(HttpStatusCode.TooManyRequests) { Content = content };
            throttled.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
            return Task.FromResult(throttled);
        });
        using ServiceProvider provider = BuildProvider(clock, transport, pipeline => pipeline
            .AddTimeout(TimeSpan.FromSeconds(5))
            .AddRetry(options => {
                options.MaxRetryAttempts = 1;
                options.Delay = TimeSpan.Zero;
                options.Jitter = Percentage.Zero;
            }));
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("deadline");

        await Assert.ThrowsAsync<TimeoutException>(() => FakeTimeHelper.RunToCompletionAsync(clock, () =>
            new ValueTask<HttpResponseMessage>(client.GetAsync("/slow", Ct))));

        Assert.Equal(1, transport.CallCount);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task A_deadline_longer_than_retry_after_allows_the_retry() {
        FakeTimeProvider clock = new();
        StubHttpMessageHandler transport = new((_, attempt, _) => {
            if(attempt > 1) {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            HttpResponseMessage throttled = new(HttpStatusCode.TooManyRequests);
            throttled.Headers.RetryAfter = new(TimeSpan.FromSeconds(5));
            return Task.FromResult(throttled);
        });
        using ServiceProvider provider = BuildProvider(clock, transport, pipeline => pipeline
            .AddTimeout(TimeSpan.FromSeconds(60))
            .AddRetry(options => {
                options.MaxRetryAttempts = 1;
                options.Delay = TimeSpan.Zero;
                options.Jitter = Percentage.Zero;
            }));
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("deadline");

        using HttpResponseMessage response = await FakeTimeHelper.RunToCompletionAsync(clock, () =>
            new ValueTask<HttpResponseMessage>(client.GetAsync("/slow", Ct)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, transport.CallCount);
    }

    private static ServiceProvider BuildProvider(
        FakeTimeProvider clock,
        HttpMessageHandler transport,
        Action<IHttpResiliencePipelineBuilder> configure) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddHttpClient("deadline", client => {
            client.BaseAddress = new Uri("http://127.0.0.1");
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => transport)
        .AddWiaojResilienceHandler("deadline-pipeline", configure);
        return services.BuildServiceProvider();
    }
}
