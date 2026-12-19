using Wiaoj.DistributedCounter.StackExchangeRedis;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.RedisComposition;

public sealed class QuotaHost {
    internal const string PipeVariable = "WIAOJ_QUOTA_FIXTURE_PIPE";
    private sealed record Work(string Tenant, int User);
    private sealed record OutageWork<TMode>(string Tenant, int User);
    private sealed class FailOpenMode;
    private sealed class FailClosedMode;
    private const string Local = "fixture-local";
    private const string Shared = "fixture-shared";
    private const string Tenant = "fixture-tenant";
    internal const string LocalDenial = "urn:wiaoj:example:quota:local-denial";
    internal const string SharedDenial = "urn:wiaoj:example:quota:shared-denial";
    internal const string Unavailable = "urn:wiaoj:example:quota:unavailable";
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    public static bool IsChild => Environment.GetEnvironmentVariable(PipeVariable) is not null;

    [Fact(Skip = "Only the parent scenario starts the child host.", SkipUnless = nameof(IsChild))]
    public async Task Serve_child_requests() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = timeout.Token;
        string name = Assert.IsType<string>(Environment.GetEnvironmentVariable(PipeVariable));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct);
        using var input = new StreamReader(pipe, leaveOpen: true);
        await using var output = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        int redisPort = int.Parse(Assert.IsType<string>(await input.ReadLineAsync(ct)), CultureInfo.InvariantCulture);
        string controlKey = Assert.IsType<string>(await input.ReadLineAsync(ct));
        string[] tenantNames = ["alpha", "beta", "gamma"];
        var trustedSessions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach(string tenant in tenantNames)
            trustedSessions.Add(Assert.IsType<string>(await input.ReadLineAsync(ct)), tenant);

        var redisOptions = new ConfigurationOptions {
            ConnectRetry = 0,
            AsyncTimeout = 2_000,
            BacklogPolicy = BacklogPolicy.FailFast
        };
        redisOptions.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, redisPort));
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(redisOptions).WaitAsync(ct);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<TimeProvider, CounterParityScenario.Clock>();
        builder.Services.AddSingleton<IConnectionMultiplexer>(connection);
        builder.Services.AddDistributedCounter(counter => counter.UseRedisConnection(connection));
        builder.Services.AddWiaojRateLimiting(limiter => {
            CounterParityScenario.Register(limiter);
            limiter.AddPolicy(CounterParityScenario.RedisBucket, policy =>
                policy.UseStackExchangeRedisTokenBucket(controlKey, CounterParityScenario.Limit, CounterParityScenario.RedisBucketPeriod));
            limiter.AddPolicy(CounterParityScenario.RedisGcraReference, policy =>
                policy.UseGcra(CounterParityScenario.Limit, CounterParityScenario.RedisBucketPeriod));
            CounterParityScenario.RegisterTyped(limiter);
            limiter.AddPolicy(Local, policy => policy.UseTokenBucket(capacity: 2, window: Window));
            limiter.AddPolicy(Shared, policy => policy.UseFixedWindow(limit: 2, window: Window));
            limiter.AddPolicy<Work>(root => {
                root.MaxConcurrency(1);
                root.PartitionBy(x => x.Tenant).PartitionBy(x => x.User).UseFixedWindow(1, Window);
            });
            AddOutagePolicy<FailClosedMode>(StoreFailureBehavior.FailClosed);
            AddOutagePolicy<FailOpenMode>(StoreFailureBehavior.FailOpen);
            void AddOutagePolicy<TMode>(StoreFailureBehavior behavior) {
                limiter.AddPolicy<OutageWork<TMode>>(root => {
                    root.MaxConcurrency(8);
                    var tenant = root.PartitionBy(x => x.Tenant).MaxConcurrency(2);
                    var user = tenant.PartitionBy(x => x.User).MaxConcurrency(1).UsePolicy(Shared)
                        .OnStoreFailure(behavior, ex => ex is RedisConnectionException or TimeoutException);
                    if(behavior == StoreFailureBehavior.FailOpen)
                        user.When(_ => true, local => local.UseTokenBucket(1, Window));
                });
            }
        });
        await using WebApplication app = builder.Build();
        var state = new FixtureSignals();
        app.Use(async (context, next) => {
            if(trustedSessions.TryGetValue(context.Request.Headers.Authorization.ToString(), out string? tenant))
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(Tenant, tenant)], "fixture-session"));
            await next(context);
        });
        app.MapGet("/work", (HttpContext context, IRateLimiter limiter) =>
            LimitAsync(context, limiter, state, context.RequestAborted));

        bool HasControl(HttpContext context) =>
            string.Equals(context.Request.Headers["X-Fixture-Control"].ToString(), controlKey, StringComparison.Ordinal);
        // Retain one real permit across HTTP requests so the parent can probe both processes.
        IConcurrencyPermit? held = null;
        using var cleanup = app.Lifetime.ApplicationStopping.Register(() => Interlocked.Exchange(ref held, null)?.Dispose());
        app.MapPost("/fixture/mixed/{policy}/{user:int}/{action}", async (HttpContext context, string policy, int user, string action) => {
            if(!HasControl(context) || context.User.FindFirstValue(Tenant) is not string tenant)
                return Results.NotFound();
            if(action == "release") {
                Interlocked.Exchange(ref held, null)?.Dispose();
                return Results.Text("released");
            }
            var result = policy switch {
                "race" => await context.RequestServices.GetRequiredService<IRequestLimiter<Work>>()
                    .TryAcquireAsync(new(tenant, user), cancellationToken: context.RequestAborted),
                nameof(StoreFailureBehavior.FailOpen) => await context.RequestServices.GetRequiredService<IRequestLimiter<OutageWork<FailOpenMode>>>()
                    .TryAcquireAsync(new(tenant, user), cancellationToken: context.RequestAborted),
                nameof(StoreFailureBehavior.FailClosed) => await context.RequestServices.GetRequiredService<IRequestLimiter<OutageWork<FailClosedMode>>>()
                    .TryAcquireAsync(new(tenant, user), cancellationToken: context.RequestAborted),
                _ => throw new ArgumentOutOfRangeException(nameof(policy))
            };
            if(result is RateLimitRejection denial)
                return Results.Text($"{denial.Reason}:{result.RejectedScope}");
            if(result is not IConcurrencyPermit permit) throw new InvalidOperationException();
            if(action == "hold" && Interlocked.CompareExchange(ref held, permit, null) is null)
                return Results.Text("held");
            permit.Dispose();
            return Results.Text("allowed");
        });
        using CounterParityScenario.PermitSlot parityPermit = new();
        app.MapPost("/fixture/provider-parity", async (HttpContext context, CounterParityScenario.Command command) => {
            if(!HasControl(context) || context.User.FindFirstValue(Tenant) is not string tenant)
                return Results.NotFound();
            var result = command.RuleShape == CounterParityScenario.Shape.Named
                ? await CounterParityScenario.ExecuteAsync(context.RequestServices, tenant, command, context.RequestAborted,
                    (key, token) => connection.GetDatabase().KeyExpireTimeAsync(key.Value).WaitAsync(token))
                : await CounterParityScenario.ExecuteTypedAsync(context.RequestServices, parityPermit, tenant, command, context.RequestAborted);
            return Results.Json(result);
        });
        app.MapGet("/fixture/provider-ready", async (HttpContext context) => {
            if(!HasControl(context) || context.User.FindFirstValue(Tenant) is null)
                return Results.NotFound();
            try {
                await connection.GetDatabase().PingAsync().WaitAsync(context.RequestAborted);
                return Results.NoContent();
            }
            catch(Exception error) when(error is RedisConnectionException or TimeoutException) {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
        app.MapPost("/fixture/next-fault/{mode}", (HttpContext context, string mode) => {
            if(!HasControl(context))
                return Results.NotFound();
            return state.TryArm(mode) ? Results.NoContent() : Results.BadRequest();
        });
        app.MapGet("/fixture/attempts", (HttpContext context) =>
            HasControl(context) ? Results.Json(state.Attempts) : Results.NotFound());
        app.MapGet("/fixture/count", async (HttpContext context, IDistributedCounterFactory counters) => {
            if(!HasControl(context) || context.User.FindFirstValue(Tenant) is not string tenant)
                return Results.NotFound();
            var snapshot = await counters.Create(Shared, tenant).GetValueAsync(context.RequestAborted);
            return Results.Json(snapshot.Value);
        });

        await app.StartAsync(ct);
        Uri address = new(Assert.Single(app.Urls));
        await output.WriteLineAsync($"{Environment.ProcessId}\t{address.Port}".AsMemory(), ct);
        Assert.Equal("stop", await input.ReadLineAsync(ct));
        await app.StopAsync(ct);
    }

    private static async Task<IResult> LimitAsync(HttpContext context, IRateLimiter limiter, FixtureSignals fixture, CancellationToken ct) {
        if(context.User.Identity?.IsAuthenticated != true || context.User.FindFirstValue(Tenant) is not string key)
            return Results.Unauthorized();

        RateLimitDecision local = await limiter.TryAcquireAsync(Local, key, cost: 1, ct);
        if(!local.IsAllowed)
            return Denied(context, LocalDenial, local);
        try {
            // Observable fixture seams, not retry/fallback policies.
            Fault fault = fixture.TakeFault();
            if(fault == Fault.BeforeDispatch)
                throw new TimeoutException("Controlled pre-dispatch timeout.");
            fixture.CountAttempt();
            RateLimitDecision shared = await limiter.TryAcquireAsync(Shared, key, cost: 1, ct);
            if(fault == Fault.AfterCommit && shared.IsAllowed)
                throw new TimeoutException("Controlled loss of a successful Redis acknowledgment.");
            return shared.IsAllowed ? Results.Ok() : Denied(context, SharedDenial, shared);
        } catch(Exception error) when(!ct.IsCancellationRequested &&
            error is TimeoutException or RedisConnectionException or RedisTimeoutException) {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                type: Unavailable, title: "Shared quota unavailable");
        }
    }

    private static IResult Denied(HttpContext context, string type, RateLimitDecision decision) {
        context.Response.Headers.CacheControl = "no-store";
        if(decision.RetryAfter is TimeSpan delay)
            context.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, type: type, title: "Quota exceeded");
    }


    private enum Fault { None, BeforeDispatch, AfterCommit }

    private sealed class FixtureSignals {
        private int _fault;
        private int _attempts;
        public int Attempts => Volatile.Read(ref _attempts);
        public bool TryArm(string mode) {
            Fault fault = mode switch {
                "before" => Fault.BeforeDispatch,
                "after" => Fault.AfterCommit,
                _ => Fault.None
            };
            return fault != Fault.None && Interlocked.CompareExchange(ref _fault, (int)fault, (int)Fault.None) == (int)Fault.None;
        }
        public Fault TakeFault() => (Fault)Interlocked.Exchange(ref _fault, (int)Fault.None);
        public void CountAttempt() => Interlocked.Increment(ref _attempts);
    }
}
