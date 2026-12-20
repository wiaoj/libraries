using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Http;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Http;

public sealed class HttpUnknownWriteOutcomeTests {
    private const string OperationHeader = "X-Operation-Id";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TestWait = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_committed_write_is_reconciled_by_identity_without_replay(bool cancelCaller) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int round = 0; round < 50; round++) {
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var time = new FakeTimeProvider();
            var operationId = Guid.NewGuid().ToString("N");
            var committed = new ConcurrentDictionary<string, HttpStatusCode>(StringComparer.Ordinal);
            var responsePause = new TestPauseGate(TestWait);
            var operationFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var body = new TrackingHttpContent("committed"u8.ToArray());
            int attempts = 0, writes = 0, lookups = 0, durableEffects = 0;
            var transport = new StubHttpMessageHandler(async (request, _, _) => {
                Interlocked.Increment(ref attempts);
                string key = Assert.Single(request.Headers.GetValues(OperationHeader));
                if(request.Method == HttpMethod.Post) {
                    Interlocked.Increment(ref writes);
                    Assert.True(committed.TryAdd(key, HttpStatusCode.Created), "Unexpected automatic replay of a committed write.");
                    Interlocked.Increment(ref durableEffects);
                    // Model a server/transport still completing after caller cancellation.
                    await responsePause.PauseAsync(ct);
                    return new HttpResponseMessage(HttpStatusCode.Created) { Content = body };
                }

                Assert.Equal(HttpMethod.Get, request.Method);
                Interlocked.Increment(ref lookups);
                return new HttpResponseMessage(committed.TryGetValue(key, out HttpStatusCode status)
                    ? status : HttpStatusCode.NotFound);
            });
            using ServiceProvider provider = BuildClientProvider(transport);
            using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("orders");
            IResiliencePipeline deadline = ResiliencePipeline.Builder.Build();
            CancellationToken producerToken = default;

            Task<HttpStatusCode> pending = deadline.ExecuteWithinAsync("write-order", async token => {
                producerToken = token;
                try {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = new StringContent("order") };
                    request.Headers.Add(OperationHeader, operationId);
                    // The producer deliberately does not pass the stage token in this fixture.
                    // It owns the response even if the caller has stopped waiting for it.
                    using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);
                    return response.StatusCode;
                } finally {
                    operationFinished.TrySetResult();
                }
            }, Deadline, time, caller.Token).AsTask();
            Exception? testFailure = null;

            try {
                await responsePause.WaitUntilPausedAsync(ct);
                if(cancelCaller) {
                    await caller.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TestWait, ct));
                } else {
                    time.Advance(Deadline);
                    await Assert.ThrowsAsync<TimeoutException>(() => pending.WaitAsync(TestWait, ct));
                }

                Assert.True(producerToken.IsCancellationRequested);
                Assert.False(operationFinished.Task.IsCompleted);
                Assert.False(body.IsDisposed);
                Assert.Equal(1, Volatile.Read(ref attempts));
                Assert.Equal(1, Volatile.Read(ref writes));
                Assert.Equal(1, Volatile.Read(ref durableEffects));
                Assert.Single(committed);

                // Reconciliation is a separate read of the same application identity.
                using var lookup = new HttpRequestMessage(HttpMethod.Get, "/orders/status");
                lookup.Headers.Add(OperationHeader, operationId);
                using HttpResponseMessage reconciled = await client.SendAsync(lookup, ct);
                Assert.Equal(HttpStatusCode.Created, reconciled.StatusCode);
                Assert.Equal(2, Volatile.Read(ref attempts));
                Assert.Equal(1, Volatile.Read(ref lookups));
                Assert.Equal(1, Volatile.Read(ref writes));
                Assert.Equal(1, Volatile.Read(ref durableEffects));
            } catch(Exception error) {
                testFailure = error;
                throw;
            } finally {
                await responsePause.ResumeAndDrainAsync(operationFinished.Task, testFailure);
            }

            Assert.True(body.IsDisposed);
            Assert.Equal(2, Volatile.Read(ref attempts));
            Assert.Equal(1, Volatile.Read(ref writes));
            Assert.Equal(1, Volatile.Read(ref durableEffects));
            Assert.Single(committed);
        }
    }

    [Fact]
    public async Task Provider_failure_before_deadline_preserves_the_original_failure_without_replay() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var failure = new HttpRequestException("provider rejected the connection");
        var transport = new StubHttpMessageHandler((_, _, _) => Task.FromException<HttpResponseMessage>(failure));
        using ServiceProvider provider = BuildClientProvider(transport);
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("orders");
        IResiliencePipeline deadline = ResiliencePipeline.Builder.Build();
        Assert.Same(failure, await Assert.ThrowsAsync<HttpRequestException>(() =>
            deadline.ExecuteWithinAsync("write-order", async token => {
                using HttpResponseMessage response = await client.PostAsync("/orders", new StringContent("order"), token);
                return response.StatusCode;
            }, Deadline, new FakeTimeProvider(), ct).AsTask()));
        Assert.Equal(1, transport.CallCount);
    }

    private static ServiceProvider BuildClientProvider(HttpMessageHandler transport) {
        var services = new ServiceCollection();
        services.AddHttpClient("orders", client => client.BaseAddress = new Uri("http://127.0.0.1"))
            .ConfigurePrimaryHttpMessageHandler(() => transport)
            .AddWiaojRetryHandler(options => {
                options.Delay = TimeSpan.Zero;
                options.Jitter = Percentage.Zero;
            });
        return services.BuildServiceProvider();
    }
}
