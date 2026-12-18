using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using System.Text.Json;
using Wiaoj.RateLimiting.AspNetCore;
using Wiaoj.RateLimiting.AspNetCore.Middleware;

namespace Wiaoj.RateLimiting.Tests.Unit.AspNetCore;

[Trait("Category", "Unit")]
[Trait("Component", "AspNetCore")]
[Trait("Feature", "Middleware")]
public sealed class RateLimitingMiddlewareTests {

    public sealed class TheAllowedPipelineExecution {

        [Fact]
        public async Task InvokeAsync_WhenRequestAllowed_SetsRemainingHeaderAndExecutesNextDelegate() {
            // Arrange
            bool nextInvoked = false;
            MockRateLimiter limiter = new(RateLimitDecision.Allowed(remaining: 9));

            RateLimiterAspNetCoreOptions options = new() { EnableIetfHeaders = true };
            RateLimitingMiddleware middleware = new(
                next: _ => {
                    nextInvoked = true;
                    return Task.CompletedTask;
                },
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();

            // Act
            await middleware.InvokeAsync(context);

            // Assert
            Assert.True(nextInvoked);
            Assert.Equal("9", context.Response.Headers[RateLimitConstants.Headers.RateLimitRemaining]);
            Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        }
    }

    public sealed class TheRejectionAndRfcHeaders {

        [Theory]
        [InlineData(RateLimitRejectionReason.Unspecified, "Rate limit exceeded.")]
        [InlineData(RateLimitRejectionReason.CostExceedsCapacity, "Request cost exceeds policy capacity.")]
        public async Task DeniedWithoutEstimate_OmitsRetryAdviceAndPreservesBalance(RateLimitRejectionReason reason, string detail) {
            MockRateLimiter limiter = new(RateLimitDecision.Denied(reason, remaining: 2));
            RateLimitingMiddleware middleware = new(static _ => Task.CompletedTask, limiter,
                new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(new() { EnableIetfHeaders = true }));
            DefaultHttpContext context = new();
            context.Response.Body = new MemoryStream();
            await middleware.InvokeAsync(context);
            Assert.Equal(429, context.Response.StatusCode);
            Assert.False(context.Response.Headers.ContainsKey(RateLimitConstants.Headers.RetryAfter));
            Assert.False(context.Response.Headers.ContainsKey(RateLimitConstants.Headers.RateLimitReset));
            Assert.Equal("2", context.Response.Headers[RateLimitConstants.Headers.RateLimitRemaining]);
            context.Response.Body.Position = 0;
            using var json = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(json.RootElement.TryGetProperty("retryAfter", out _));
            Assert.Equal(2, json.RootElement.GetProperty("remaining").GetInt64());
            Assert.Equal(detail, json.RootElement.GetProperty("detail").GetString());
            Assert.Equal(reason.ToString(), json.RootElement.GetProperty("rejectionReason").GetString());
        }

        [Theory]
        [InlineData(32_000_000, "4", 4)]
        [InlineData(0, "0", 0)]
        [InlineData(long.MaxValue, "2147483647", int.MaxValue)]
        public async Task InvokeAsync_WhenRequestDenied_Emits429WithRfcHeadersAndProblemDetailsJson(
            long ticks, string expectedHeader, int expectedBodySeconds) {
            MockRateLimiter limiter = new(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromTicks(ticks), remaining: 0));

            RateLimiterAspNetCoreOptions options = new() {
                EnableIetfHeaders = true
            };

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            context.Response.Body = new MemoryStream();

            // Act
            await middleware.InvokeAsync(context);

            // Assert: Status & RFC Headers
            Assert.Equal(StatusCodes.Status429TooManyRequests, context.Response.StatusCode);
            Assert.Equal(expectedHeader, context.Response.Headers[RateLimitConstants.Headers.RetryAfter]);
            Assert.Equal(expectedHeader, context.Response.Headers[RateLimitConstants.Headers.RateLimitReset]);
            Assert.Equal("0", context.Response.Headers[RateLimitConstants.Headers.RateLimitRemaining]);
            Assert.Equal(RateLimitConstants.ContentTypes.ProblemJson, context.Response.ContentType);
            Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());

            // Assert: RFC 7807/9457 ProblemDetails Payload
            context.Response.Body.Seek(0, SeekOrigin.Begin);
            ProblemDetails? problem = await JsonSerializer.DeserializeAsync<ProblemDetails>(
                context.Response.Body,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.Equal(429, problem.Status);
            Assert.Equal(RateLimitConstants.Uris.Rfc6585, problem.Type);
            Assert.True(problem.Extensions.TryGetValue("retryAfter", out object? rawRetryAfter));

            JsonElement retryAfterElement = Assert.IsType<JsonElement>(rawRetryAfter);
            Assert.Equal(expectedBodySeconds, retryAfterElement.GetInt32());
        }

        [Fact]
        public async Task InvokeAsync_WithCustomStatusCode_EmitsConfiguredStatusCode() {
            // Arrange
            MockRateLimiter limiter = new(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(10)));
            RateLimiterAspNetCoreOptions options = new() {
                StatusCode = StatusCodes.Status503ServiceUnavailable
            };

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            context.Response.Body = new MemoryStream();

            // Act
            await middleware.InvokeAsync(context);

            // Assert
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        }

        [Fact]
        public async Task InvokeAsync_WithProblemDetailsCustomizer_EnrichesJsonPayload() {
            // Arrange
            MockRateLimiter limiter = new(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(10)));
            RateLimiterAspNetCoreOptions options = new() {
                ProblemDetailsCustomizer = (problem, _, _) => {
                    problem.Extensions["securityViolation"] = true;
                    problem.Extensions["traceId"] = "trace_abc_999";
                }
            };

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            context.Response.Body = new MemoryStream();

            // Act
            await middleware.InvokeAsync(context);

            // Assert
            context.Response.Body.Seek(0, SeekOrigin.Begin);
            ProblemDetails? problem = await JsonSerializer.DeserializeAsync<ProblemDetails>(
                context.Response.Body,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Extensions.TryGetValue("securityViolation", out object? violation));
            Assert.True(Assert.IsType<JsonElement>(violation).GetBoolean());

            Assert.True(problem.Extensions.TryGetValue("traceId", out object? traceId));
            Assert.Equal("trace_abc_999", Assert.IsType<JsonElement>(traceId).GetString());
        }

        [Fact]
        public async Task InvokeAsync_WithCustomOnRejectedAsync_ExecutesCallbackAndBypassesProblemDetails() {
            // Arrange
            bool customCallbackExecuted = false;
            MockRateLimiter limiter = new(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(10)));
            RateLimiterAspNetCoreOptions options = new() {
                OnRejectedAsync = (ctx, _) => {
                    customCallbackExecuted = true;
                    ctx.Response.StatusCode = StatusCodes.Status418ImATeapot;
                    return ctx.Response.WriteAsync("Custom Teapot Body");
                }
            };

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            context.Response.Body = new MemoryStream();

            // Act
            await middleware.InvokeAsync(context);

            // Assert
            Assert.True(customCallbackExecuted);
            Assert.Equal(StatusCodes.Status418ImATeapot, context.Response.StatusCode);

            context.Response.Body.Seek(0, SeekOrigin.Begin);
            using StreamReader reader = new(context.Response.Body);
            string body = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            Assert.Equal("Custom Teapot Body", body);
        }
    }

    public sealed class TheEndpointMetadataRouting {

        [Fact]
        public async Task InvokeAsync_WhenEndpointHasDisableRateLimiting_BypassesLimiterEntirely() {
            // Arrange
            MockRateLimiter limiter = new(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromMinutes(1)));
            RateLimiterAspNetCoreOptions options = new();

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            EndpointMetadataCollection metadata = new(new DisableRateLimitingAttribute());
            context.Features.Set<IEndpointFeature>(new EndpointFeature {
                Endpoint = new Endpoint(static _ => Task.CompletedTask, metadata, "DisabledEndpoint")
            });

            // Act
            await middleware.InvokeAsync(context);

            // Assert: Rate limiter was bypassed, next executed
            Assert.Equal(0, limiter.CallCount);
            Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        }

        [Fact]
        public async Task InvokeAsync_WhenEndpointHasStaticCost_PassesCostToLimiter() {
            // Arrange
            MockRateLimiter limiter = new(RateLimitDecision.Allowed(10));
            RateLimiterAspNetCoreOptions options = new();

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            EndpointMetadataCollection metadata = new(new RateLimitCostAttribute(5));
            context.Features.Set<IEndpointFeature>(new EndpointFeature {
                Endpoint = new Endpoint(static _ => Task.CompletedTask, metadata, "Cost5Endpoint")
            });

            // Act
            await middleware.InvokeAsync(context);

            // Assert
            Assert.Equal(5, limiter.LastCostAcquired);
        }

        [Fact]
        public async Task InvokeAsync_WhenEndpointHasDynamicCostResolver_ComputesCostFromQueryBatch() {
            // Arrange
            MockRateLimiter limiter = new(RateLimitDecision.Allowed(10));
            RateLimiterAspNetCoreOptions options = new();

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            context.Request.QueryString = new QueryString("?batchSize=17");

            EndpointMetadataCollection metadata = new(new RateLimitMetadata {
                DynamicCostResolver = ctx => ctx.Request.Query.TryGetValue("batchSize", out StringValues val) && int.TryParse(val, out int count) ? count : 1
            });
            context.Features.Set<IEndpointFeature>(new EndpointFeature {
                Endpoint = new Endpoint(static _ => Task.CompletedTask, metadata, "DynamicBatchEndpoint")
            });

            // Act
            await middleware.InvokeAsync(context);

            // Assert: Exactly 17 units deducted
            Assert.Equal(17, limiter.LastCostAcquired);
        }

        [Fact]
        public async Task InvokeAsync_WhenEndpointHasNamedPolicy_InvokesMatchingPolicy() {
            // Arrange
            MockRateLimiter limiter = new(RateLimitDecision.Allowed(10));
            RateLimiterAspNetCoreOptions options = new();

            RateLimitingMiddleware middleware = new(
                next: static _ => Task.CompletedTask,
                rateLimiter: limiter,
                optionsMonitor: new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

            DefaultHttpContext context = new();
            EndpointMetadataCollection metadata = new(new RateLimitMetadata { PolicyName = "strict_auth" });
            context.Features.Set<IEndpointFeature>(new EndpointFeature {
                Endpoint = new Endpoint(static _ => Task.CompletedTask, metadata, "StrictAuthEndpoint")
            });

            // Act
            await middleware.InvokeAsync(context);

            // Assert: Targeted named policy was evaluated
            Assert.Equal("strict_auth", limiter.LastPolicyAcquired);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestTiers_UseDistinctKeys_AndShortCircuitInOrder(bool denyFirst) {
        TierRecordingLimiter limiter = new(denyFirst);
        RateLimiterAspNetCoreOptions options = new() {
            ResolveTiers = static _ => [
                new("client", "client-a"),
                new("organization", "org-b")
            ],
            DefaultCostResolver = static _ => 2,
        };
        int next = 0;
        RateLimitingMiddleware middleware = new(_ => {
            next++;
            return Task.CompletedTask;
        }, limiter, new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));
        DefaultHttpContext context = new();
        using MemoryStream response = new();
        context.Response.Body = response;

        await middleware.InvokeAsync(context);

        Assert.Equal(("client", "client-a", 2), limiter.Calls[0]);
        if(denyFirst) {
            Assert.Single(limiter.Calls);
            Assert.Equal(429, context.Response.StatusCode);
            Assert.Equal("3", context.Response.Headers.RetryAfter.ToString());
            Assert.Equal(0, next);
        }
        else {
            Assert.Equal(2, limiter.Calls.Count);
            Assert.Equal(("organization", "org-b", 2), limiter.Calls[1]);
            Assert.Equal(1, next);
        }
    }

    [Fact]
    public async Task RequestTiers_ValidatesAllTiersBeforeChargingAndNullKeepsDefaultPolicy() {
        TierRecordingLimiter limiter = new(denyFirst: false);
        RateLimiterAspNetCoreOptions options = new() {
            ResolveTiers = static _ => [new("client", "client-a"), default]
        };
        RateLimitingMiddleware middleware = new(static _ => Task.CompletedTask, limiter,
            new TestOptionsMonitor<RateLimiterAspNetCoreOptions>(options));

        await Assert.ThrowsAnyAsync<ArgumentException>(() => middleware.InvokeAsync(new DefaultHttpContext()));
        Assert.Empty(limiter.Calls);

        options.ResolveTiers = static _ => null;
        await middleware.InvokeAsync(new DefaultHttpContext());
        Assert.Equal(("default", "ip:unknown_ip", 1), Assert.Single(limiter.Calls));
    }

    private sealed class TierRecordingLimiter(bool denyFirst) : IRateLimiter {
        public List<(string Policy, string Key, int Cost)> Calls { get; } = [];

        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost = 1, CancellationToken cancellationToken = default) {
            return this.TryAcquireAsync("default", key, cost, cancellationToken);
        }

        public ValueTask<RateLimitDecision> TryAcquireAsync(
            string policyName, string key, int cost = 1, CancellationToken cancellationToken = default) {
            this.Calls.Add((policyName, key, cost));
            return ValueTask.FromResult(denyFirst ? RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(3)) : RateLimitDecision.Allowed());
        }

        public IRateLimitAlgorithm GetPolicy(string policyName) => throw new NotSupportedException();
    }

    private sealed class MockRateLimiter(RateLimitDecision outcome) : IRateLimiter {
        public int CallCount { get; private set; }
        public int LastCostAcquired { get; private set; }
        public string? LastKeyAcquired { get; private set; }
        public string? LastPolicyAcquired { get; private set; }

        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost = 1, CancellationToken cancellationToken = default) {
            this.CallCount++;
            this.LastKeyAcquired = key;
            this.LastCostAcquired = cost;
            this.LastPolicyAcquired = null;
            return ValueTask.FromResult(outcome);
        }

        public ValueTask<RateLimitDecision> TryAcquireAsync(string policyName, string key, int cost = 1, CancellationToken cancellationToken = default) {
            this.CallCount++;
            this.LastKeyAcquired = key;
            this.LastCostAcquired = cost;
            this.LastPolicyAcquired = policyName;
            return ValueTask.FromResult(outcome);
        }

        public IRateLimitAlgorithm GetPolicy(string policyName) {
            throw new NotImplementedException();
        }
    }

    private sealed class TestOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T> where T : class {
        public T CurrentValue => currentValue;
        public T Get(string? name) {
            return currentValue;
        }

        public IDisposable? OnChange(Action<T, string?> listener) {
            return null;
        }
    }

    private sealed class EndpointFeature : IEndpointFeature {
        public Endpoint? Endpoint { get; set; }
    }
}