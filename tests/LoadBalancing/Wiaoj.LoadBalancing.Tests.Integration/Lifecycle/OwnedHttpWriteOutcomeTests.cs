using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Wiaoj.Primitives;
using Wiaoj.Resilience;
using Wiaoj.Resilience.Http;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Lifecycle;

public sealed class OwnedHttpWriteOutcomeTests {
    private const string WriteClientName = "owned-write-fixture";
    private const string OperationHeader = "X-Operation-Id";
    private const string Payload = "one-order";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Safety = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false, HttpStatusCode.Created)]
    [InlineData(true, HttpStatusCode.Created)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task Committed_write_is_reconciled_before_its_owned_http_lease_becomes_reusable(
        bool cancelCaller, HttpStatusCode lateStatus) {

        CancellationToken ct = TestContext.Current.CancellationToken;
        DirectoryInfo store = Directory.CreateTempSubdirectory("wiaoj-resilience-order-");
        string pendingFile = Path.Combine(store.FullName, "order.pending");
        string committedFile = Path.Combine(store.FullName, "order.committed");
        Attempt? active = null;
        int controlGets = 0;
        LoopbackBackend? backend = null;
        Exception? scenarioFailure = null;

        try {
            backend = await LoopbackBackend.StartAsync(async context => {
                HttpRequest request = context.Request;
                if(HttpMethods.IsGet(request.Method) && request.Path == "/retry-control") {
                    context.Response.StatusCode = Interlocked.Increment(ref controlGets) == 1
                        ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status204NoContent;
                    return;
                }

                Attempt? attempt = Volatile.Read(ref active);
                if(attempt is null || !request.Headers.TryGetValue(OperationHeader, out var ids) ||
                   ids.Count != 1 || !string.Equals(ids[0], attempt.Id, StringComparison.Ordinal)) {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                if(HttpMethods.IsPost(request.Method) && request.Path == "/orders") {
                    if(Interlocked.Increment(ref attempt.Writes) != 1) {
                        context.Response.StatusCode = StatusCodes.Status409Conflict;
                        return;
                    }

                    using var reader = new StreamReader(request.Body, Encoding.UTF8, leaveOpen: true);
                    string payload = await reader.ReadToEndAsync(context.RequestAborted);
                    await CommitAsync(pendingFile, committedFile, attempt.Id + ":" + payload, context.RequestAborted);
                    attempt.Committed.TrySetResult();

                    // Keep the producer alive independently of the logical waiter's deadline/cancellation.
                    await attempt.Finish.Task.WaitAsync(context.RequestAborted);
                    context.Response.StatusCode = (int)lateStatus;
                    await context.Response.WriteAsync("late", context.RequestAborted);
                    return;
                }

                if(HttpMethods.IsGet(request.Method) && request.Path == "/orders/status") {
                    Interlocked.Increment(ref attempt.Lookups);
                    // This read uses a separate handle to the committed fixture record, not an in-memory promise.
                    await context.Response.WriteAsync(await File.ReadAllTextAsync(committedFile, context.RequestAborted),
                        context.RequestAborted);
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status404NotFound;
            });

            LoadBalancer<Uri> balancer = new([new(EndpointId.From("owned-order-origin"), backend.Address) { MaxInFlight = 1 }],
                new RoundRobinPolicy<Uri>());
            using ServiceProvider provider = BuildProvider(balancer, backend.Address);
            using HttpClient writer = provider.GetRequiredService<IHttpClientFactory>().CreateClient(WriteClientName);
            using HttpClient status = new(CreateSocketsHandler()) { BaseAddress = backend.Address };

            // A safe method at the same origin really does retry its 503; the POST assertions cannot pass
            // merely because the real HTTP retry handler was never installed.
            using HttpResponseMessage control = await writer.GetAsync("/retry-control", ct).WaitAsync(Safety, ct);
            Assert.Equal(HttpStatusCode.NoContent, control.StatusCode);
            Assert.Equal(2, Volatile.Read(ref controlGets));

            for(int round = 0; round < 50; round++) {
                var attempt = new Attempt("order-" + round.ToString(CultureInfo.InvariantCulture));
                Volatile.Write(ref active, attempt);
                using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
                FakeTimeProvider clock = new();
                CancellationToken stageToken = default;
                Task<HttpStatusCode>? actual = null;
                Task<HttpStatusCode> waiter = ResiliencePipeline.Empty.ExecuteWithinAsync("owned-write", token => {
                    stageToken = token;
                    actual = SendWriteAsync(writer, attempt.Id);
                    return new ValueTask<HttpStatusCode>(actual);
                }, Deadline, clock, caller.Token).AsTask();
                Exception? primary = null;
                try {
                    Task first = await Task.WhenAny(attempt.Committed.Task, waiter).WaitAsync(Safety, ct);
                    Assert.Same(attempt.Committed.Task, first);
                    Assert.NotNull(actual);
                    Assert.Equal(1, Assert.Single(balancer.Endpoints).InFlight);

                    if(cancelCaller) {
                        await caller.CancelAsync();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter.WaitAsync(Safety, ct));
                    }
                    else {
                        await Assert.ThrowsAsync<TimeoutException>(async () => {
                            clock.Advance(Deadline);
                            await waiter.WaitAsync(Safety, ct);
                        });
                        Assert.True(waiter.IsFaulted, "The safety watchdog must not stand in for the logical deadline.");
                    }

                    Assert.True(stageToken.IsCancellationRequested);
                    Assert.False(actual.IsCompleted);
                    Assert.Equal(1, Volatile.Read(ref attempt.Writes));
                    Assert.Equal(1, Assert.Single(balancer.Endpoints).InFlight);
                    if(balancer.TryAcquire(default, out var unexpected)) {
                        unexpected.Dispose();
                        Assert.Fail("The unfinished HTTP attempt returned its write seat.");
                    }

                    // Read through the application's status route, outside the single write seat.
                    using var lookup = new HttpRequestMessage(HttpMethod.Get, "/orders/status");
                    lookup.Headers.Add(OperationHeader, attempt.Id);
                    using HttpResponseMessage observed = await status.SendAsync(lookup, ct).WaitAsync(Safety, ct);
                    Assert.Equal(HttpStatusCode.OK, observed.StatusCode);
                    Assert.Equal(attempt.Id + ":" + Payload, await observed.Content.ReadAsStringAsync(ct));
                    Assert.Equal(1, Volatile.Read(ref attempt.Lookups));
                    Assert.Equal(1, Volatile.Read(ref attempt.Writes));
                } catch(Exception error) {
                    primary = error;
                    throw;
                } finally {
                    attempt.Finish.TrySetResult();
                    if(actual is not null) {
                        try {
                            // The logical caller may have cancelled; cleanup has its own finite observer timeout.
                            HttpStatusCode observed = await actual.WaitAsync(Safety, CancellationToken.None);
                            Assert.Equal(lateStatus, observed);
                        } catch(Exception cleanup) when(primary is not null) {
                            primary.Data["OwnedWriteDrain"] = cleanup;
                        }
                    }
                }

                Assert.Equal(1, Volatile.Read(ref attempt.Writes));
                Assert.Equal(attempt.Id + ":" + Payload, await File.ReadAllTextAsync(committedFile, ct));
                Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
                Assert.True(balancer.TryAcquire(default, out var recovered));
                using(recovered)
                    Assert.Equal(1, Assert.Single(balancer.Endpoints).InFlight);
                Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
                File.Delete(committedFile);
            }
        } catch(Exception error) {
            scenarioFailure = error;
            throw;
        } finally {
            await CleanupAsync(backend, pendingFile, committedFile, store, scenarioFailure);
        }
    }

    private static async Task CleanupAsync(LoopbackBackend? backend, string pendingFile, string committedFile,
        DirectoryInfo store, Exception? primary) {
        List<Exception> failures = [];
        if(backend is not null) {
            try {
                await backend.DisposeAsync();
            } catch(Exception error) {
                failures.Add(error);
            }
        }

        TryClean(() => File.Delete(pendingFile));
        TryClean(() => File.Delete(committedFile));
        TryClean(store.Delete);
        if(failures.Count != 0) {
            var cleanup = new AggregateException("Owned write fixture cleanup failed.", failures);
            if(primary is null) {
                throw cleanup;
            }
            primary.Data["OwnedWriteFixtureCleanup"] = cleanup;
        }

        void TryClean(Action action) {
            try {
                action();
            } catch(Exception error) {
                failures.Add(error);
            }
        }
    }

    private static ServiceProvider BuildProvider(LoadBalancer<Uri> balancer, Uri address) {
        var services = new ServiceCollection();
        services.AddHttpClient(WriteClientName, client => client.BaseAddress = address)
            .ConfigurePrimaryHttpMessageHandler(CreateSocketsHandler)
            .AddWiaojRetryHandler(options => {
                options.MaxRetryAttempts = 1;
                options.Delay = TimeSpan.Zero;
                options.Jitter = Percentage.Zero;
            })
            .AddHttpMessageHandler(() => new LoadBalancedHttpMessageHandler(balancer,
                new LoadBalancedHttpOptions { HoldLeaseThroughResponseBody = true }));
        return services.BuildServiceProvider();
    }

    private static SocketsHttpHandler CreateSocketsHandler() => new() {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false
    };

    private static async Task<HttpStatusCode> SendWriteAsync(HttpClient client, string operationId) {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = new StringContent(Payload) };
        request.Headers.Add(OperationHeader, operationId);
        // Explicitly model a producer that doesn't agree to stop with the outer wait. Real sockets remain live.
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None);
        _ = await response.Content.ReadAsStringAsync(CancellationToken.None);
        return response.StatusCode;
    }

    private static async Task CommitAsync(string pending, string committed, string payload, CancellationToken ct) {
        await using(var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4_096,
            FileOptions.Asynchronous | FileOptions.WriteThrough)) {
            await file.WriteAsync(Encoding.UTF8.GetBytes(payload), ct);
            await file.FlushAsync(ct);
            file.Flush(flushToDisk: true);
        }
        File.Move(pending, committed);
    }

    private sealed class Attempt(string id) {
        public string Id { get; } = id;
        public TaskCompletionSource Committed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Writes;
        public int Lookups;
    }
}
