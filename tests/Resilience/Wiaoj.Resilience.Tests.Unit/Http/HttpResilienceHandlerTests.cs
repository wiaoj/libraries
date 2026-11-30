using Wiaoj.Resilience.Http;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Http;

public sealed class HttpResilienceHandlerTests {
    [Fact]
    public async Task SendAsync_When503Recovers_ShouldRetryAndDisposeFailedResponses() {
        FakeTimeProvider fakeTime = new();
        List<TrackingHttpContent> createdContents = [];

        StubHttpMessageHandler stub = new((_, attempt, _) => {
            if(attempt <= 2) {
                TrackingHttpContent content = new("fail"u8.ToArray());
                createdContents.Add(content);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) {
                    Content = content
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("ok")
            });
        });

        using ServiceProvider sp = BuildClientProvider(fakeTime, stub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 3;
                o.Delay = TimeSpan.FromSeconds(1);
                o.Jitter = Percentage.Zero;
            });
        });

        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        HttpResponseMessage response = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            new ValueTask<HttpResponseMessage>(client.GetAsync("/items")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, stub.CallCount);
        Assert.All(createdContents, static c => Assert.True(c.IsDisposed));
    }

    [Fact]
    public async Task SendAsync_When401Or400Returned_ShouldNotRetryByDefault() {
        FakeTimeProvider fakeTime = new();
        StubHttpMessageHandler stub = new((_, attempt, _) =>
            Task.FromResult(new HttpResponseMessage(attempt == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.BadRequest)));

        using ServiceProvider sp = BuildClientProvider(fakeTime, stub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 3;
                o.Delay = TimeSpan.FromSeconds(1);
                o.Jitter = Percentage.Zero;
            });
        });

        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        HttpResponseMessage response = await client.GetAsync("/secure");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, stub.CallCount);
    }

    [Fact]
    public async Task SendAsync_WhenHttpRequestExceptionThrown_ShouldRetryAndRecover() {
        FakeTimeProvider fakeTime = new();
        StubHttpMessageHandler stub = new((_, attempt, _) => {
            if(attempt == 1) {
                throw new HttpRequestException("connection refused");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        using ServiceProvider sp = BuildClientProvider(fakeTime, stub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 2;
                o.Delay = TimeSpan.FromMilliseconds(200);
                o.Jitter = Percentage.Zero;
            });
        });

        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        HttpResponseMessage response = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            new ValueTask<HttpResponseMessage>(client.GetAsync("/ping")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.CallCount);
    }

    [Fact]
    public async Task SendAsync_WithDisableForUnsafeHttpMethods_ShouldSkipPostRetry() {
        FakeTimeProvider fakeTime = new();
        StubHttpMessageHandler stub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        using ServiceProvider sp = BuildClientProvider(fakeTime, stub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 3;
                o.Delay = TimeSpan.FromMilliseconds(100);
                o.Jitter = Percentage.Zero;
                o.DisableForUnsafeHttpMethods();
            });
        });

        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        HttpResponseMessage response = await client.PostAsync("/runs", JsonContent.Create(new { Name = "test" }));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, stub.CallCount);
    }

    [Fact]
    public async Task SendAsync_WithStreamContent_ShouldRespectBufferRequestContentSetting() {
        FakeTimeProvider fakeTime = new();

        StubHttpMessageHandler unbufferedStub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        using ServiceProvider unbufferedSp = BuildClientProvider(fakeTime, unbufferedStub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 3;
                o.Delay = TimeSpan.FromMilliseconds(50);
                o.Jitter = Percentage.Zero;
                o.BufferRequestContent = false;
                o.ShouldRetryRequest = static request => request.Method == HttpMethod.Post || request.Method == HttpMethod.Put;
            });
        });

        HttpClient unbufferedClient = unbufferedSp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        using MemoryStream ms1 = new(Encoding.UTF8.GetBytes("payload-1"));
        HttpResponseMessage res1 = await unbufferedClient.PutAsync("/upload", new StreamContent(ms1));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, res1.StatusCode);
        Assert.Equal(1, unbufferedStub.CallCount);

        StubHttpMessageHandler bufferedStub = new((_, attempt, _) =>
            Task.FromResult(new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));

        using ServiceProvider bufferedSp = BuildClientProvider(fakeTime, bufferedStub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 2;
                o.Delay = TimeSpan.FromMilliseconds(50);
                o.Jitter = Percentage.Zero;
                o.BufferRequestContent = true;
                o.ShouldRetryRequest = static request => request.Method == HttpMethod.Post || request.Method == HttpMethod.Put;
            });
        });

        HttpClient bufferedClient = bufferedSp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        using MemoryStream ms2 = new(Encoding.UTF8.GetBytes("payload-2"));
        HttpResponseMessage res2 = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            new ValueTask<HttpResponseMessage>(bufferedClient.PutAsync("/upload", new StreamContent(ms2))));

        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        Assert.Equal(2, bufferedStub.CallCount);
        Assert.Equal(["payload-2", "payload-2"], bufferedStub.CapturedBodies);
    }

    [Fact]
    public async Task SendAsync_WhenRetryAfterHeaderPresent_ShouldHonorServerDelayWithinMaxDelay() {
        FakeTimeProvider fakeTime = new();
        List<TimeSpan> observedDelays = [];

        StubHttpMessageHandler stub = new((_, attempt, _) => {
            if(attempt == 1) {
                HttpResponseMessage tooMany = new(HttpStatusCode.TooManyRequests);
                tooMany.Headers.RetryAfter = new(TimeSpan.FromSeconds(5));
                return Task.FromResult(tooMany);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        using ServiceProvider sp = BuildClientProvider(fakeTime, stub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 2;
                o.Delay = TimeSpan.FromSeconds(1);
                o.MaxDelay = TimeSpan.FromSeconds(10);
                o.Jitter = Percentage.Zero;
                o.RespectRetryAfterHeader = true;
                o.OnRetry = ctx => {
                    observedDelays.Add(ctx.Delay);
                    return ValueTask.CompletedTask;
                };
            });
        });

        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        HttpResponseMessage response = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            new ValueTask<HttpResponseMessage>(client.GetAsync("/rate-limited")), TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TimeSpan.FromSeconds(5)], observedDelays);
    }

    [Fact]
    public async Task SendAsync_OuterAndInnerTimeoutComposition_ShouldRetryInnerAndAbortOnOuter() {
        FakeTimeProvider fakeTime = new();

        // Case 1: Inner timeout (2s) fires on attempt 1, attempt 2 succeeds inside outer timeout (10s).
        StubHttpMessageHandler recoverStub = new(async (_, attempt, ct) => {
            if(attempt == 1) {
                await Task.Delay(TimeSpan.FromSeconds(5), fakeTime, ct);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using ServiceProvider recoverSp = BuildClientProvider(fakeTime, recoverStub, pipeline => {
            pipeline.AddTimeout(TimeSpan.FromSeconds(10));
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 2;
                o.Delay = TimeSpan.FromMilliseconds(200);
                o.Jitter = Percentage.Zero;
            });
            pipeline.AddTimeout(TimeSpan.FromSeconds(2));
        });

        HttpClient recoverClient = recoverSp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        HttpResponseMessage recovered = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            new ValueTask<HttpResponseMessage>(recoverClient.GetAsync("/slow-once")), TimeSpan.FromMilliseconds(200));

        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(2, recoverStub.CallCount);

        // Case 2: Repeated delays exceed outer timeout (3s) -> throws TimeoutException without running all retries.
        StubHttpMessageHandler exhaustStub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        using ServiceProvider exhaustSp = BuildClientProvider(fakeTime, exhaustStub, pipeline => {
            pipeline.AddTimeout(TimeSpan.FromSeconds(3));
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 5;
                o.Delay = TimeSpan.FromSeconds(2);
                o.Jitter = Percentage.Zero;
            });
        });

        HttpClient exhaustClient = exhaustSp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");

        await Assert.ThrowsAsync<TimeoutException>(() =>
            FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
                new ValueTask<HttpResponseMessage>(exhaustClient.GetAsync("/always-down")), TimeSpan.FromMilliseconds(200)));

        Assert.Equal(2, exhaustStub.CallCount);
    }

    [Fact]
    public async Task SendAsync_WithCircuitBreaker_ShouldTripOn503ResponsesAndFastFail() {
        FakeTimeProvider fakeTime = new();
        StubHttpMessageHandler stub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddDistributedCounter(dc => dc.UseInMemory());
        services.AddWiaojResilience(resilience => {
            resilience.AddConsecutiveBreaker("http-cb", o => {
                o.FailureThreshold = 2;
                o.BreakDuration = TimeSpan.FromMinutes(1);
            });
        });

        services.AddHttpClient("cb-client", c => {
            c.BaseAddress = new Uri("http://localhost");
            c.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => stub)
        .AddWiaojResilienceHandler("cb-pipeline", pipeline => {
            pipeline.AddCircuitBreaker("http-cb");
        });

        using ServiceProvider sp = services.BuildServiceProvider();
        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("cb-client");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/a")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/b")).StatusCode);

        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() => client.GetAsync("/c"));
        Assert.Equal(2, stub.CallCount);
    }

    private static ServiceProvider BuildClientProvider(
        FakeTimeProvider fakeTime,
        StubHttpMessageHandler stub,
        Action<IHttpResiliencePipelineBuilder> configure) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddHttpClient("test-client", c => {
            c.BaseAddress = new Uri("http://localhost");
            c.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => stub)
        .AddWiaojResilienceHandler("test-pipeline", configure);

        return services.BuildServiceProvider();
    }

    private sealed class RecordingCircuitBreaker : ICircuitBreaker {
        public int SuccessCalls { get; private set; }
        public int FailureCalls { get; private set; }
        public bool LastTokenWasCancelled { get; private set; }
        public bool LastTokenCanBeCanceled { get; private set; }
        public bool ThrowTimeoutOnBookkeeping { get; set; }

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(CircuitExecutionDecision.Allowed());

        public async ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
            this.SuccessCalls++;
            this.LastTokenWasCancelled = cancellationToken.IsCancellationRequested;
            this.LastTokenCanBeCanceled = cancellationToken.CanBeCanceled;
            if(this.ThrowTimeoutOnBookkeeping) {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            }
        }

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
            this.FailureCalls++;
            this.LastTokenWasCancelled = cancellationToken.IsCancellationRequested;
            this.LastTokenCanBeCanceled = cancellationToken.CanBeCanceled;
            return ValueTask.CompletedTask;
        }

        public ValueTask<TResult> ExecuteAsync<TResult>(string key, Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default)
            => operation(cancellationToken);

        public ValueTask ExecuteAsync(string key, Func<CancellationToken, ValueTask> operation, CancellationToken cancellationToken = default)
            => operation(cancellationToken);

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(CircuitState.Closed);

        public ValueTask ResetAsync(string key, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SendAsync_WithMultipartStreamContent_ShouldRespectBufferRequestContentAndMaxBufferSize() {
        FakeTimeProvider fakeTime = new();

        StubHttpMessageHandler unbufferedStub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        using ServiceProvider unbufferedSp = BuildClientProvider(fakeTime, unbufferedStub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 2;
                o.Delay = TimeSpan.FromMilliseconds(50);
                o.Jitter = Percentage.Zero;
                o.BufferRequestContent = false;
                o.ShouldRetryRequest = static request => request.Method == HttpMethod.Post || request.Method == HttpMethod.Put;
            });
        });

        HttpClient unbufferedClient = unbufferedSp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        using MultipartFormDataContent multipart1 = new();
        multipart1.Add(new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("part-1"))), "file", "a.txt");

        HttpResponseMessage res1 = await unbufferedClient.PostAsync("/upload", multipart1);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res1.StatusCode);
        Assert.Equal(1, unbufferedStub.CallCount);

        StubHttpMessageHandler bufferedStub = new((_, attempt, _) =>
            Task.FromResult(new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));

        using ServiceProvider bufferedSp = BuildClientProvider(fakeTime, bufferedStub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 2;
                o.Delay = TimeSpan.FromMilliseconds(50);
                o.Jitter = Percentage.Zero;
                o.BufferRequestContent = true;
                o.ShouldRetryRequest = static request => request.Method == HttpMethod.Post || request.Method == HttpMethod.Put;
                o.MaxBufferSize = 1024 * 1024;
            });
        });

        HttpClient bufferedClient = bufferedSp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        using MultipartFormDataContent multipart2 = new();
        multipart2.Add(new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("part-2"))), "file", "b.txt");

        HttpResponseMessage res2 = await FakeTimeHelper.RunToCompletionAsync(fakeTime, () =>
            new ValueTask<HttpResponseMessage>(bufferedClient.PostAsync("/upload", multipart2)));

        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        Assert.Equal(2, bufferedStub.CallCount);

        // MaxBufferSize exceeded -> throws HttpRequestException before sending
        StubHttpMessageHandler tinyLimitStub = new((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using ServiceProvider tinyLimitSp = BuildClientProvider(fakeTime, tinyLimitStub, pipeline => {
            pipeline.AddRetry(o => {
                o.MaxRetryAttempts = 2;
                o.BufferRequestContent = true;
                o.ShouldRetryRequest = static request => request.Method == HttpMethod.Post || request.Method == HttpMethod.Put;
                o.MaxBufferSize = 4;
            });
        });

        HttpClient tinyClient = tinyLimitSp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            tinyClient.PutAsync("/upload", new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("exceeds-four-bytes")))));
        Assert.Equal(0, tinyLimitStub.CallCount);
    }

    [Fact]
    public async Task SendAsync_CircuitBreakerBookkeeping_ShouldUseConfigurableTimeoutInsteadOfCallerToken() {
        FakeTimeProvider fakeTime = new();
        RecordingCircuitBreaker breaker = new();
        using CancellationTokenSource callerCts = new();

        StubHttpMessageHandler stub = new((_, _, _) => {
            // Simulate caller token cancelling right as response arrives
            callerCts.Cancel();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        using ServiceProvider sp = BuildClientProvider(fakeTime, stub, pipeline => {
            pipeline.AddCircuitBreaker(breaker, o => {
                o.BookkeepingTimeout = TimeSpan.FromSeconds(2);
            });
        });

        HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        HttpResponseMessage response = await client.GetAsync("/ok", HttpCompletionOption.ResponseHeadersRead, callerCts.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, breaker.SuccessCalls);
        Assert.False(breaker.LastTokenWasCancelled);
        Assert.True(breaker.LastTokenCanBeCanceled);
    }
    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("CUSTOM")]
    public async Task DefaultRetryDoesNotReplayWrites(string method) {
        StubHttpMessageHandler stub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using ServiceProvider sp = BuildClientProvider(new FakeTimeProvider(), stub,
            p => p.AddRetry(o => o.Delay = TimeSpan.Zero));
        using HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        using HttpRequestMessage request = new(new HttpMethod(method), "/resource") { Content = new StringContent("body") };
        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, stub.CallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryAfterBeyondBudgetReturnsOriginalResponse(bool useDate) {
        FakeTimeProvider clock = new();
        using TrackingHttpContent content = new("slow down"u8.ToArray());
        var first = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = content };
        first.Headers.RetryAfter = useDate
            ? new(clock.GetUtcNow() + TimeSpan.FromMinutes(2))
            : new(TimeSpan.FromMinutes(2));
        StubHttpMessageHandler stub = new((_, attempt, _) =>
            Task.FromResult(attempt == 1 ? first : new HttpResponseMessage(HttpStatusCode.OK)));
        int hooks = 0;
        using ServiceProvider sp = BuildClientProvider(clock, stub, p => p.AddRetry(o => {
            o.OnRetry = _ => { hooks++; return ValueTask.CompletedTask; };
        }));
        using HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        using HttpResponseMessage response = await FakeTimeHelper.RunToCompletionAsync(clock,
            () => new ValueTask<HttpResponseMessage>(client.GetAsync("/slow", TestContext.Current.CancellationToken)),
            TimeSpan.FromSeconds(30));
        Assert.Same(first, response);
        Assert.False(content.IsDisposed);
        Assert.Equal(1, stub.CallCount);
        Assert.Equal(0, hooks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThrowingResponseClassifierDisposesResponse(bool useBreaker) {
        var error = new InvalidOperationException("classification failed");
        using TrackingHttpContent content = new("body"u8.ToArray());
        StubHttpMessageHandler stub = new((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = content }));
        using ServiceProvider sp = BuildClientProvider(new FakeTimeProvider(), stub, p => {
            if(useBreaker) {
                p.AddCircuitBreaker(new RecordingCircuitBreaker(), o => o.IsFailureResponse = _ => throw error);
            } else {
                p.AddRetry(o => o.ShouldRetryResponse = _ => throw error);
            }
        });
        using HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetAsync("/resource", TestContext.Current.CancellationToken));
        Assert.Same(error, actual);
        Assert.True(content.IsDisposed);
        Assert.Equal(1, stub.CallCount);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingFromRetryHookPreventsAnotherAttemptEvenWithZeroDelay(bool throws) {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using TrackingHttpContent content = new("failure"u8.ToArray());
        StubHttpMessageHandler stub = new((_, _, _) => throws
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException())
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = content }));
        using ServiceProvider sp = BuildClientProvider(new FakeTimeProvider(), stub, p => p.AddRetry(o => {
            o.Delay = TimeSpan.Zero;
            o.OnRetry = _ => { caller.Cancel(); return ValueTask.CompletedTask; };
        }));
        using HttpClient client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("test-client");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("/resource", caller.Token));
        Assert.Equal(1, stub.CallCount);
        Assert.Equal(!throws, content.IsDisposed);
    }
}