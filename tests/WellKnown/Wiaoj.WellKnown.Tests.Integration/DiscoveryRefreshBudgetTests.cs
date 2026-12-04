using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.WellKnown.Discovery;

namespace Wiaoj.WellKnown.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Feature", "WellKnown")]
public sealed class DiscoveryRefreshBudgetTests {
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task One_deadline_spans_a_redirect_and_delayed_body_without_cancelling_coalesced_waiters() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        TimeSpan budget = TimeSpan.FromSeconds(5);
        TaskCompletionSource redirected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource permitRedirect = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bodyStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bodyAborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> requests = new();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using WebApplication server = builder.Build();
        string origin = "";
        server.MapGet("/.well-known/oauth-protected-resource/delayed", async (HttpContext context) => {
            requests.Enqueue("redirect");
            redirected.TrySetResult();
            await permitRedirect.Task.WaitAsync(context.RequestAborted);
            return Results.Redirect("/delayed-body");
        });
        server.MapGet("/delayed-body", async (HttpContext context) => {
            requests.Enqueue("body");
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"resource\":", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            bodyStarted.TrySetResult();
            try {
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            } catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested) {
                bodyAborted.TrySetResult();
            }
        });
        server.MapGet("/.well-known/oauth-protected-resource/healthy", () => {
            requests.Enqueue("healthy");
            return Results.Json(new { resource = $"{origin}/healthy" });
        });
        await server.StartAsync(ct);
        IServerAddressesFeature addresses = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
            ?? throw new InvalidOperationException("Kestrel did not report its loopback address.");
        origin = addresses.Addresses.Single();

        using HttpClient http = new(new SocketsHttpHandler {
            UseProxy = false, AllowAutoRedirect = false, MaxResponseDrainSize = 0
        });
        OAuthDiscoveryClient discovery = new(http, new() {
            AllowHttpOnLoopback = true, MaxConcurrentRefreshes = 1, RefreshTimeout = budget
        }, clock);
        using CancellationTokenSource firstCaller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<ProtectedResourceMetadataDocument> first = discovery.GetProtectedResourceMetadataAsync($"{origin}/delayed", firstCaller.Token);
        try {
            await redirected.Task.WaitAsync(TestGuard, ct);
            clock.Advance(TimeSpan.FromSeconds(4));
            permitRedirect.TrySetResult();
            await bodyStarted.Task.WaitAsync(TestGuard, ct);

            Task<ProtectedResourceMetadataDocument> second = discovery.GetProtectedResourceMetadataAsync($"{origin}/delayed", ct);
            OAuthDiscoveryException saturated = await Assert.ThrowsAsync<OAuthDiscoveryException>(
                () => discovery.GetProtectedResourceMetadataAsync($"{origin}/healthy", ct));
            Assert.Equal(OAuthDiscoveryFailure.RefreshSaturated, saturated.Failure);
            Assert.Equal(["redirect", "body"], requests.ToArray());

            await firstCaller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.False(second.IsCompleted);
            Assert.False(bodyAborted.Task.IsCompleted);

            // Only the remaining second is available after the redirect, not a new five-second body budget.
            clock.Advance(TimeSpan.FromSeconds(1));
            OAuthDiscoveryException timeout = await Assert.ThrowsAsync<OAuthDiscoveryException>(
                () => second.WaitAsync(TestGuard, ct));
            Assert.Equal(OAuthDiscoveryFailure.RefreshTimedOut, timeout.Failure);
            await bodyAborted.Task.WaitAsync(TestGuard, ct);

            using CancellationTokenSource recovery = CancellationTokenSource.CreateLinkedTokenSource(ct);
            recovery.CancelAfter(TestGuard);
            while(true) {
                try {
                    ProtectedResourceMetadataDocument healthy = await discovery.GetProtectedResourceMetadataAsync($"{origin}/healthy", recovery.Token);
                    Assert.Equal($"{origin}/healthy", healthy.Resource);
                    break;
                } catch(OAuthDiscoveryException error) when(error.Failure == OAuthDiscoveryFailure.RefreshSaturated) {
                    // The socket can close just before the producer releases its slot.
                    await Task.Delay(5, recovery.Token);
                }
            }
            Assert.Equal(["redirect", "body", "healthy"], requests.ToArray());
        }
        finally {
            permitRedirect.TrySetResult();
            http.Dispose();
            await server.StopAsync(ct);
        }
    }
}
