using System.Net;
using System.Diagnostics.Metrics;
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Encodings.Web;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.Testing;
using Wiaoj.RateLimiting.AspNetCore;

namespace Wiaoj.RateLimiting.Tests.Unit.AspNetCore;

[Trait("Category", "Unit")]
[Trait("Component", "AspNetCore")]
[Trait("Feature", "TypedPolicy")]
public sealed class TypedPolicyHttpTests {
    private sealed record Work(string Tenant);
    private sealed record Outage(string Tenant);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    [Fact]
    public async Task StreamHoldsTenantPermitUntilCompletionUnderRepeatedRaces() {
        WebApplicationBuilder builder = Builder();
        builder.Services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy<Work>(root => root.PartitionBy(x => x.Tenant).MaxConcurrency(1).UseTokenBucket(500, Window));
            rate.WithAspNetCore(_ => { });
        });
        ConcurrentBag<(string? Kind, string? Outcome, object? Depth)> measurements = [];
        ConcurrentBag<(string Key, object? Value)> dimensions = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting.AspNetCore")
                source.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) => {
            string? kind = null, outcome = null;
            object? depth = null;
            foreach(var tag in tags) {
                dimensions.Add((tag.Key, tag.Value));
                if(tag.Key == "rule.kind") kind = tag.Value as string;
                if(tag.Key == "outcome") outcome = tag.Value as string;
                if(tag.Key == "rule.depth") depth = tag.Value;
            }
            measurements.Add((kind, outcome, depth));
        });
        listener.Start();
        var entered = 0;
        TaskCompletionSource<bool> release = Signal();
        await using WebApplication app = builder.Build();
        UseFixtureContext(app);
        app.MapGet("/stream/{mode}", async (HttpContext context, string mode) => {
            Interlocked.Increment(ref entered);
            await context.Response.WriteAsync("begin", Ct);
            await context.Response.Body.FlushAsync(Ct);
            if(mode == "hold") await release.Task.WaitAsync(Ct);
            await context.Response.WriteAsync("end", Ct);
        }).RequireRequestPolicy(TrustedWork);
        await app.StartAsync(Ct);
        using HttpClient tenantA = Client(app, "fixture-a");
        using HttpClient tenantB = Client(app, "fixture-b");

        for(int round = 0; round < 50; round++) {
            release = Signal();
            using HttpResponseMessage stream = await tenantA.GetAsync("/stream/hold", HttpCompletionOption.ResponseHeadersRead, Ct);
            try {
                Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
                int before = Volatile.Read(ref entered);
                var requests = Enumerable.Range(0, 2).Select(_ => tenantA.GetAsync("/stream/quick", Ct)).ToArray();
                foreach(var pending in requests) {
                    using var rejected = await pending;
                    Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
                    Assert.Null(rejected.Headers.RetryAfter);
                    Assert.Equal("ConcurrencyLimitReached", await RejectionAsync(rejected));
                }
                Assert.Equal(before, Volatile.Read(ref entered));
                using var independent = await tenantB.GetAsync("/stream/quick", Ct);
                Assert.Equal(HttpStatusCode.OK, independent.StatusCode);
            }
            finally {
                release.TrySetResult(true);
            }
            Assert.Equal("beginend", await stream.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal(100, measurements.Count(m => m is ("request", "rejected", 1)));
        Assert.Equal(new[] { "outcome", "rule.depth", "rule.kind" },
            dimensions.Select(d => d.Key).Distinct().Order(StringComparer.Ordinal));
        Assert.DoesNotContain(dimensions, d => d.Key == "rule.depth" && d.Value is null);
        Assert.DoesNotContain(dimensions, d => d.Value is "private-a" or "private-b");
    }

    [Fact]
    public async Task CancellationDoesNotReleaseWhileHandlerIsStillRunning_AndExceptionDoesRelease() {
        WebApplicationBuilder builder = Builder();
        builder.Services.AddWiaojRateLimiting(rate => {
            rate.AddConcurrencyPolicy<Work>(root => root.MaxConcurrency(1));
            rate.WithAspNetCore(_ => { });
        });
        TaskCompletionSource<bool> running = Signal(), aborted = Signal(), release = Signal(), disposed = Signal();
        await using WebApplication app = builder.Build();
        app.Use(async (context, next) => {
            try {
                await next(context);
            }
            finally {
                if(context.Request.Path == "/ignore") disposed.TrySetResult(true);
            }
        });
        UseFixtureContext(app);
        Func<HttpContext, Task> ignoreCancellation = async context => {
            using var subscription = context.RequestAborted.Register(() => aborted.TrySetResult(true));
            running.TrySetResult(true);
            await release.Task.WaitAsync(Ct);
        };
        app.MapGet("/ignore", ignoreCancellation).RequireConcurrencyPolicy(TrustedWork);
        app.MapGet("/throw", static () => Throw()).RequireConcurrencyPolicy(TrustedWork);
        app.MapGet("/ok", static () => "ok").RequireConcurrencyPolicy(TrustedWork);
        await app.StartAsync(Ct);
        using HttpClient client = Client(app, "fixture-a");

        using var disconnect = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var held = client.GetAsync("/ignore", disconnect.Token);
        try {
            await running.Task.WaitAsync(Ct);
            await disconnect.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => held);
            await aborted.Task.WaitAsync(Ct);
            using var blocked = await client.GetAsync("/ok", Ct);
            Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        }
        finally {
            release.TrySetResult(true);
        }
        await disposed.Task.WaitAsync(Ct);
        using var failed = await client.GetAsync("/throw", Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        using var succeeded = await client.GetAsync("/ok", Ct);
        Assert.Equal(HttpStatusCode.OK, succeeded.StatusCode);

        static string Throw() => throw new InvalidOperationException("Fixture failure.");
    }

    [Fact]
    public async Task FailClosedUses503_QuotaUses429_AndNamedAndExemptEndpointsKeepTheirSemantics() {
        WebApplicationBuilder builder = Builder();
        FakeCounterStorage storage = new(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        storage.SimulateTryIncrementFailure(new TimeoutException());
        builder.Services.AddWiaojRateLimiting(rate => {
            rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
            rate.AddPolicy("quota", p => p.UseTokenBucket(1, Window));
            rate.AddPolicy("named-outage", p => p.UseAlgorithm(_ => new UnavailableRateRule()));
            rate.AddPolicy<Outage>(p => p.UseSlidingWindow(1, Window)
                .OnStoreFailure(StoreFailureBehavior.FailClosed, ex => ex is TimeoutException));
            rate.WithAspNetCore(_ => { });
        });
        await using WebApplication app = builder.Build();
        UseFixtureContext(app);
        app.MapGet("/quota", static () => "ok").RequireNamedRateLimit("quota");
        app.MapGet("/named-outage", static () => "never").RequireNamedRateLimit("named-outage");
        app.MapGet("/legacy-outage", static () => "never").WithMetadata(new RateLimitMetadata { PolicyName = "named-outage" });
        app.MapGet("/outage", static () => "never").RequireRequestPolicy(c => new Outage(TrustedWork(c).Tenant));
        RateLimitEndpointConventionBuilderExtensions.DisableRateLimiting(app.MapGet("/exempt", static () => "ok"))
            .WithRateLimitCost(2).RequireNamedRateLimit("quota");
        await app.StartAsync(Ct);
        using var client = Client(app, "fixture-a");

        using var allowed = await client.GetAsync("/quota", Ct);
        using var denied = await client.GetAsync("/quota", Ct);
        using var unavailable = await client.GetAsync("/outage", Ct);
        using var namedUnavailable = await client.GetAsync("/named-outage", Ct);
        using var legacyUnavailable = await client.GetAsync("/legacy-outage", Ct);
        using var exempt = await client.GetAsync("/exempt", Ct);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Equal("QuotaExceeded", await RejectionAsync(denied));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Null(unavailable.Headers.RetryAfter);
        Assert.Equal("StoreUnavailable", await RejectionAsync(unavailable));
        Assert.Equal(1, storage.TryIncrementCallCount);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, namedUnavailable.StatusCode);
        Assert.Null(namedUnavailable.Headers.RetryAfter);
        Assert.Equal("StoreUnavailable", await RejectionAsync(namedUnavailable));
        Assert.Equal(HttpStatusCode.TooManyRequests, legacyUnavailable.StatusCode);
        Assert.Equal("StoreUnavailable", await RejectionAsync(legacyUnavailable));
        Assert.Equal(HttpStatusCode.OK, exempt.StatusCode);
    }

    [Fact]
    public async Task LegacyMetadataUsesLastValue_WhileExplicitExemptionSurvivesLaterCostMetadata() {
        WebApplicationBuilder builder = Builder();
        builder.Services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("legacy", p => p.UseTokenBucket(1, Window));
            rate.AddPolicy("legacy-helper", p => p.UseTokenBucket(1, Window));
            rate.WithAspNetCore(_ => { });
        });
        await using WebApplication app = builder.Build();
        UseFixtureContext(app);
        RouteGroupBuilder group = app.MapGroup("/group").WithMetadata(new RateLimitMetadata { IsDisabled = true });
        group.MapGet("/protected", static () => "ok")
            .WithMetadata(new RateLimitMetadata { PolicyName = "legacy" });
        group.MapGet("/legacy-exempt", static () => "ok");
        RouteGroupBuilder helperGroup = RateLimitEndpointConventionBuilderExtensions.DisableRateLimiting(app.MapGroup("/helper"));
        helperGroup.MapGet("/protected", static () => "ok")
            .WithMetadata(new RateLimitMetadata { PolicyName = "legacy-helper" });
        helperGroup.MapGet("/legacy-exempt", static () => "ok");
        helperGroup.MapGet("/explicit-exempt", static () => "ok")
            .RequireNamedRateLimit("legacy-helper")
            .WithRateLimitCost(2);
        await app.StartAsync(Ct);
        using var client = Client(app, "fixture-a");

        using var allowed = await client.GetAsync("/group/protected", Ct);
        using var denied = await client.GetAsync("/group/protected", Ct);
        using var legacyExempt = await client.GetAsync("/group/legacy-exempt", Ct);
        using var helperAllowed = await client.GetAsync("/helper/protected", Ct);
        using var helperDenied = await client.GetAsync("/helper/protected", Ct);
        using var helperExempt = await client.GetAsync("/helper/legacy-exempt", Ct);
        using var explicitExempt = await client.GetAsync("/helper/explicit-exempt", Ct);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, legacyExempt.StatusCode);
        Assert.Equal(HttpStatusCode.OK, helperAllowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, helperDenied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, helperExempt.StatusCode);
        Assert.Equal(HttpStatusCode.OK, explicitExempt.StatusCode);
    }

    [Fact]
    public async Task AuthenticationOwnsTenantPartition_AndLegacyTiersRetainTheirPrecedence() {
        WebApplicationBuilder builder = Builder();
        builder.Services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy<Work>(policy => policy.PartitionBy(x => x.Tenant).UseTokenBucket(1, Window));
            rate.AddPolicy("legacy", policy => policy.UseTokenBucket(2, Window));
            rate.AddPolicy("tier", policy => policy.UseTokenBucket(1, Window));
            rate.UseDefaultPolicy(policy => policy.UseTokenBucket(1, Window));
            rate.WithAspNetCore(options => options.ResolveTiers = context =>
                context.Request.Path == "/tier" ? [new("tier", "fixture")] : null);
        });
        await using WebApplication app = builder.Build();
        UseFixtureContext(app);
        app.MapGet("/typed", static () => "ok").RequireRequestPolicy(TrustedWork);
        app.MapGet("/tier", static () => "ok").WithMetadata(new RateLimitMetadata { PolicyName = "legacy" });
        app.MapGet("/legacy", static () => "ok").WithMetadata(new RateLimitMetadata { PolicyName = "legacy" });
        app.MapGet("/default", static () => "ok");
        await app.StartAsync(Ct);
        using HttpClient tenantA = Client(app, "fixture-a");
        using HttpClient tenantB = Client(app, "fixture-b");
        using HttpClient anonymous = Client(app, "invalid");

        using var forged = new HttpRequestMessage(HttpMethod.Get, "/typed");
        forged.Headers.Add("X-Tenant", "private-b");
        using var first = await tenantA.GetAsync("/typed", Ct);
        using var tenantDenied = await tenantA.SendAsync(forged, Ct);
        using var otherTenant = await tenantB.GetAsync("/typed", Ct);
        using var unauthorized = await anonymous.GetAsync("/typed", Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, tenantDenied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        using var tierAllowed = await tenantA.GetAsync("/tier", Ct);
        using var tierDenied = await tenantA.GetAsync("/tier", Ct);
        using var namedFirst = await tenantA.GetAsync("/legacy", Ct);
        using var namedSecond = await tenantA.GetAsync("/legacy", Ct);
        using var defaultAllowed = await tenantA.GetAsync("/default", Ct);
        using var defaultDenied = await tenantA.GetAsync("/default", Ct);
        Assert.Equal(HttpStatusCode.OK, tierAllowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, tierDenied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, namedFirst.StatusCode);
        Assert.Equal(HttpStatusCode.OK, namedSecond.StatusCode);
        Assert.Equal(HttpStatusCode.OK, defaultAllowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, defaultDenied.StatusCode);
    }

    private static WebApplicationBuilder Builder() {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("fixture", _ => { });
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(
            new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return builder;
    }

    private static void UseFixtureContext(WebApplication app) {
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseWiaojRateLimiting();
    }

    private static Work TrustedWork(HttpContext context) =>
        new(context.User.FindFirst("tenant")?.Value ?? throw new InvalidOperationException("Tenant claim required."));

    private static HttpClient Client(WebApplication app, string credential) {
        HttpClient client = new(new SocketsHttpHandler { UseProxy = false }) {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        client.DefaultRequestHeaders.Add("Authorization", credential);
        return client;
    }

    private static async Task<string?> RejectionAsync(HttpResponseMessage response) {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("rejectionReason").GetString();
    }

    private static TaskCompletionSource<bool> Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder) {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() {
            string? tenant = Request.Headers.Authorization.ToString() switch {
                "fixture-a" => "private-a",
                "fixture-b" => "private-b",
                _ => null
            };
            if(tenant is null) return Task.FromResult(AuthenticateResult.NoResult());
            ClaimsPrincipal principal = new(new ClaimsIdentity([new Claim("tenant", tenant)], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private sealed class UnavailableRateRule : IRateLimitAlgorithm {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new RateLimitDecision(new RateLimitRejection(RateLimitRejectionReason.StoreUnavailable)));
    }
}
