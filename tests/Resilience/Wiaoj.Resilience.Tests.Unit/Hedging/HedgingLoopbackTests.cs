using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit;

public sealed class HedgingLoopbackTests {
    [Fact]
    public async Task ReplaySafeGetUsesTwoOwnedOriginsAndReturnsTheMaterializedSecondary() {
        CancellationToken testToken = TestContext.Current.CancellationToken;
        TaskCompletionSource primaryEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource primaryCanFinish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int primaryCalls = 0;
        int secondaryCalls = 0;

        await using WebApplication primaryApp = CreateOrigin();
        primaryApp.MapGet("/", async (HttpContext context) => {
            Interlocked.Increment(ref primaryCalls);
            primaryEntered.TrySetResult();
            await primaryCanFinish.Task.WaitAsync(context.RequestAborted).ConfigureAwait(false);
            return "primary";
        });
        await primaryApp.StartAsync(testToken);

        await using WebApplication secondaryApp = CreateOrigin();
        secondaryApp.MapGet("/", () => {
            Interlocked.Increment(ref secondaryCalls);
            return "secondary";
        });
        await secondaryApp.StartAsync(testToken);

        Uri primary = GetOrigin(primaryApp);
        Uri secondary = GetOrigin(secondaryApp);
        Assert.NotEqual(primary.Port, secondary.Port);
        using HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        FakeTimeProvider time = new();
        TimeSpan delay = TimeSpan.FromMilliseconds(50);
        HedgeOptions options = new(delay, TimeSpan.FromSeconds(1), time,
            RetryBudget.Local(1, TimeSpan.FromSeconds(30), time));

        HedgeExecution<MaterializedReply> run = Hedging.Start<MaterializedReply>(
            HedgeReplaySafety.ReplaySafe, new(primary.AbsoluteUri, token => ReadAsync(client, primary, token)),
            new(secondary.AbsoluteUri, token => ReadAsync(client, secondary, token)), options,
            Classify, testToken);
        try {
            await primaryEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.Equal(0, Volatile.Read(ref secondaryCalls));
            time.Advance(delay);
            MaterializedReply reply = await run.Result.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.Equal(new MaterializedReply(HttpStatusCode.OK, "secondary", null), reply);
            Assert.Equal(1, Volatile.Read(ref primaryCalls));
            Assert.Equal(1, Volatile.Read(ref secondaryCalls));
        }
        finally {
            primaryCanFinish.TrySetResult();
            await run.Drained.WaitAsync(TimeSpan.FromSeconds(10), testToken);
        }
    }

    [Fact]
    public async Task QuotaHeadersReturnBeforeHeldBodyWithoutSpendingOrStartingAShadowRequest() {
        CancellationToken testToken = TestContext.Current.CancellationToken;
        TaskCompletionSource headersFlushed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseBody = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bodySettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        const string quotaBody = "The quota response body was held.";
        int secondaryDispatches = 0;
        int secondaryRequests = 0;

        await using WebApplication primaryApp = CreateOrigin();
        primaryApp.MapGet("/", async (HttpContext context) => {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = "120";
            context.Response.ContentLength = quotaBody.Length;

            // Flush the status and headers with a nonempty body still outstanding.
            await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
            headersFlushed.TrySetResult();

            try {
                await releaseBody.Task.WaitAsync(testToken).ConfigureAwait(false);
                if(!context.RequestAborted.IsCancellationRequested)
                    await context.Response.WriteAsync(quotaBody, context.RequestAborted).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested) {
                // The client may close a disposed response without reading its body.
            }
            finally {
                bodySettled.TrySetResult();
            }
        });
        await primaryApp.StartAsync(testToken);

        await using WebApplication secondaryApp = CreateOrigin();
        secondaryApp.MapGet("/", () => {
            Interlocked.Increment(ref secondaryRequests);
            return "secondary";
        });
        await secondaryApp.StartAsync(testToken);

        Uri primary = GetOrigin(primaryApp);
        Uri secondary = GetOrigin(secondaryApp);
        Assert.NotEqual(primary.Port, secondary.Port);
        using HttpClient client = new(new SocketsHttpHandler {
            AllowAutoRedirect = false,
            UseProxy = false,
            MaxResponseDrainSize = 0,
        }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        FakeTimeProvider time = new();
        TimeSpan delay = TimeSpan.FromMilliseconds(50);
        CountingBudget budget = new(RetryBudget.Local(1, TimeSpan.FromSeconds(30), time));
        HedgeOptions options = new(delay, TimeSpan.FromSeconds(1), time, budget);

        HedgeExecution<MaterializedReply> run = Hedging.Start<MaterializedReply>(
            HedgeReplaySafety.ReplaySafe, new(primary.AbsoluteUri, token => ReadAsync(client, primary, token)),
            new(secondary.AbsoluteUri, token => {
                Interlocked.Increment(ref secondaryDispatches);
                return ReadAsync(client, secondary, token);
            }), options, Classify, testToken);
        try {
            await headersFlushed.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            // The selected result itself is the synchronization point: a callback that
            // waits for body bytes cannot publish the 429 while this gate is still held.
            MaterializedReply reply = await run.Result.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.Equal(HttpStatusCode.TooManyRequests, reply.Status);
            Assert.Null(reply.Body);
            Assert.Equal(TimeSpan.FromSeconds(120), reply.RetryAfter?.Delta);
            Assert.False(bodySettled.Task.IsCompleted);

            time.Advance(delay);
            await run.Drained.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.False(bodySettled.Task.IsCompleted);
            Assert.Equal(0, budget.Calls);
            Assert.Equal(0, Volatile.Read(ref secondaryDispatches));
            Assert.Equal(0, Volatile.Read(ref secondaryRequests));
        }
        finally {
            releaseBody.TrySetResult();
            await run.Drained.WaitAsync(TimeSpan.FromSeconds(10), testToken);
        }
    }

    private static WebApplication CreateOrigin() {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder.Build();
    }

    private static Uri GetOrigin(WebApplication app) {
        IServerAddressesFeature? addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        Assert.NotNull(addresses);
        return new Uri(Assert.Single(addresses.Addresses));
    }

    private static async ValueTask<MaterializedReply> ReadAsync(HttpClient client, Uri origin, CancellationToken token) {
        using HttpRequestMessage request = new(HttpMethod.Get, origin);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;
        if(response.StatusCode == HttpStatusCode.TooManyRequests)
            return new(response.StatusCode, null, retryAfter);

        return new(response.StatusCode, await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), retryAfter);
    }

    private static HedgeOutcome Classify(MaterializedReply reply) => reply.Status switch {
        HttpStatusCode.TooManyRequests => HedgeOutcome.QuotaRejected,
        HttpStatusCode.OK => HedgeOutcome.Accept,
        _ => HedgeOutcome.Reject,
    };

    private sealed record MaterializedReply(HttpStatusCode Status, string? Body, RetryConditionHeaderValue? RetryAfter);

    private sealed class CountingBudget(IRetryBudget inner) : IRetryBudget {
        private int _calls;

        public int Calls => Volatile.Read(ref this._calls);

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            Interlocked.Increment(ref this._calls);
            return inner.TrySpendAsync(cancellationToken);
        }
    }
}
