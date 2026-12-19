using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retrying_handlers_and_hedge_share_one_extra_send_across_owned_origins(bool retryWinsBudget) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var primaryHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePrimary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int primaryRequests = 0, secondaryRequests = 0;

        await using WebApplication primaryApp = CreateOrigin();
        primaryApp.MapGet("/", async (HttpContext context) => {
            int request = Interlocked.Increment(ref primaryRequests);
            if(retryWinsBudget && request == 1) {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            primaryHeld.TrySetResult();
            await releasePrimary.Task.WaitAsync(context.RequestAborted);
            return Results.StatusCode(retryWinsBudget ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });
        await primaryApp.StartAsync(ct);

        await using WebApplication secondaryApp = CreateOrigin();
        secondaryApp.MapGet("/", () => {
            Interlocked.Increment(ref secondaryRequests);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });
        await secondaryApp.StartAsync(ct);

        var clock = new FakeTimeProvider();
        var budget = new ObservedAllowance(RetryBudget.Local(1, TimeSpan.FromSeconds(30), clock));
        using ServiceProvider provider = CreateBudgetedProvider(budget, clock);
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-origins");
        Uri primary = GetOrigin(primaryApp), secondary = GetOrigin(secondaryApp);
        Assert.NotEqual(primary.Port, secondary.Port);
        var options = new HedgeOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(2), clock, budget);
        HedgeExecution<MaterializedReply> run = Hedging.Start<MaterializedReply>(
            HedgeReplaySafety.ReplaySafe, new("primary", token => ReadAsync(client, primary, token)),
            new("secondary", token => ReadAsync(client, secondary, token)), options, Classify, ct);
        Exception? testFailure = null;
        try {
            await primaryHeld.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal(retryWinsBudget ? 2 : 1, Volatile.Read(ref primaryRequests));
            Assert.Equal(0, Volatile.Read(ref secondaryRequests));
            Assert.Equal(retryWinsBudget ? 1 : 0, budget.Admissions);

            clock.Advance(options.HedgeDelay);
            await budget.TwoChecks.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal(retryWinsBudget ? 0 : 1, Volatile.Read(ref secondaryRequests));
            releasePrimary.TrySetResult();
            MaterializedReply reply = await run.Result.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.Equal(retryWinsBudget ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, reply.Status);
        } catch(Exception error) {
            testFailure = error;
            throw;
        } finally {
            releasePrimary.TrySetResult();
            await DrainPreservingFailureAsync(run.Drained, testFailure);
        }

        Assert.Equal(2, primaryRequests + secondaryRequests);
        Assert.Equal(1, budget.Admissions);
        Assert.Equal(retryWinsBudget ? 2 : 3, budget.Checks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Admission_failure_or_grant_after_the_outer_deadline_never_sends_to_second_origin(bool failAdmission) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var primaryHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePrimary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int primaryRequests = 0, secondaryRequests = 0;

        await using WebApplication primaryApp = CreateOrigin();
        primaryApp.MapGet("/", async (HttpContext context) => {
            Interlocked.Increment(ref primaryRequests);
            primaryHeld.TrySetResult();
            await releasePrimary.Task.WaitAsync(context.RequestAborted);
            return Results.StatusCode(StatusCodes.Status200OK);
        });
        await primaryApp.StartAsync(ct);

        await using WebApplication secondaryApp = CreateOrigin();
        secondaryApp.MapGet("/", () => {
            Interlocked.Increment(ref secondaryRequests);
            return Results.StatusCode(StatusCodes.Status200OK);
        });
        await secondaryApp.StartAsync(ct);

        var clock = new FakeTimeProvider();
        var budget = new PausedAllowance();
        using ServiceProvider provider = CreateBudgetedProvider(budget, clock);
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-origins");
        Uri primary = GetOrigin(primaryApp), secondary = GetOrigin(secondaryApp);
        var options = new HedgeOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(2), clock, budget);
        HedgeExecution<MaterializedReply> run = Hedging.Start<MaterializedReply>(
            HedgeReplaySafety.ReplaySafe, new("primary", token => ReadAsync(client, primary, token)),
            new("secondary", token => ReadAsync(client, secondary, token)), options, Classify, ct);
        Exception? testFailure = null;
        try {
            await primaryHeld.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            clock.Advance(options.HedgeDelay);
            await budget.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if(failAdmission) {
                var original = new IOException("Custom budget failed to confirm admission.");
                budget.Result.TrySetException(original);
                Assert.Same(original, await Assert.ThrowsAsync<IOException>(() => run.Result.WaitAsync(TimeSpan.FromSeconds(10), ct)));
            } else {
                clock.Advance(options.TotalTimeout - options.HedgeDelay);
                await Assert.ThrowsAsync<TimeoutException>(() => run.Result.WaitAsync(TimeSpan.FromSeconds(10), ct));
                Assert.False(run.Drained.IsCompleted);
            }
            Assert.Equal(0, Volatile.Read(ref secondaryRequests));
        } catch(Exception error) {
            testFailure = error;
            throw;
        } finally {
            budget.Result.TrySetResult(true);
            releasePrimary.TrySetResult();
            await DrainPreservingFailureAsync(run.Drained, testFailure);
        }

        Assert.Equal(1, primaryRequests);
        Assert.Equal(0, secondaryRequests);
        Assert.Equal(1, budget.Checks);
    }

    private static ServiceProvider CreateBudgetedProvider(IRetryBudget budget, TimeProvider clock) {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddHttpClient("owned-origins", client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            .AddWiaojRetryHandler(options => {
                options.MaxRetryAttempts = 1;
                options.Delay = TimeSpan.Zero;
                options.Jitter = Percentage.Zero;
                options.UseRetryBudget(budget);
            })
            .RequireSingleWiaojRetryOwner();
        return services.BuildServiceProvider();
    }

    private static async Task DrainPreservingFailureAsync(Task drained, Exception? primaryFailure) {
        try {
            await drained.WaitAsync(TimeSpan.FromSeconds(10));
        } catch(Exception cleanupFailure) when(primaryFailure is not null) {
            primaryFailure.Data["CombinedAttemptCleanupFailure"] = cleanupFailure;
        }
    }

    private sealed class ObservedAllowance(IRetryBudget inner) : IRetryBudget {
        private readonly TaskCompletionSource _twoChecks = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _checks, _admissions;
        public int Checks => Volatile.Read(ref this._checks);
        public int Admissions => Volatile.Read(ref this._admissions);
        public Task TwoChecks => this._twoChecks.Task;

        public async ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            bool admitted = await inner.TrySpendAsync(cancellationToken);
            if(admitted) {
                Interlocked.Increment(ref this._admissions);
            }
            if(Interlocked.Increment(ref this._checks) == 2) {
                this._twoChecks.TrySetResult();
            }
            return admitted;
        }
    }

    private sealed class PausedAllowance : IRetryBudget {
        private int _checks;
        public int Checks => Volatile.Read(ref this._checks);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref this._checks);
            this.Entered.TrySetResult();
            return new ValueTask<bool>(this.Result.Task); // Deliberately completes even after cancellation.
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
