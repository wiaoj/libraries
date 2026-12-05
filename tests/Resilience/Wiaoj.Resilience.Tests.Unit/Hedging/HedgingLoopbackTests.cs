using System.Net;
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
            static reply => reply.Status switch {
                HttpStatusCode.TooManyRequests => HedgeOutcome.QuotaRejected,
                HttpStatusCode.OK => HedgeOutcome.Accept,
                _ => HedgeOutcome.Reject,
            }, testToken);
        try {
            await primaryEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.Equal(0, Volatile.Read(ref secondaryCalls));
            time.Advance(delay);
            MaterializedReply reply = await run.Result.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.Equal(new MaterializedReply(HttpStatusCode.OK, "secondary"), reply);
            Assert.Equal(1, Volatile.Read(ref primaryCalls));
            Assert.Equal(1, Volatile.Read(ref secondaryCalls));
        }
        finally {
            primaryCanFinish.TrySetResult();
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
        return new(response.StatusCode, await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
    }

    private sealed record MaterializedReply(HttpStatusCode Status, string Body);
}
