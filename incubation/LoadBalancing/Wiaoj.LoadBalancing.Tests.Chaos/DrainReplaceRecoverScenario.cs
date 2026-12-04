using System.Net;
using System.Text;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Chaos;

public sealed class DrainReplaceRecoverScenario(ITestOutputHelper output) {
    private static readonly EndpointId A = EndpointId.From("A");
    private static readonly EndpointId B = EndpointId.From("B");
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    private const string Work = "/work";

    [Fact]
    public async Task StreamingDrainSurvivesReplacementWhileSiblingReadinessFailsAndRecovers() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        var oldFinish = Barrier();
        var aProbe = Barrier();
        var aReady = Barrier();
        var bProbe = Barrier();
        var bReady = Barrier();
        int oldHits = 0, replacementHits = 0, siblingHits = 0, siblingProbes = 0;

        await using var original = await LoopbackBackend.StartAsync(async context => {
            Interlocked.Increment(ref oldHits);
            await context.Response.WriteAsync("A1-start|", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await oldFinish.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsync("A1-end", context.RequestAborted);
        });
        await using var replacement = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref replacementHits);
            return context.Response.WriteAsync("A2", context.RequestAborted);
        });
        await using var sibling = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref siblingHits);
            return context.Response.WriteAsync("B", context.RequestAborted);
        });

        var clock = new RoundClock();
        EndpointPool<Uri> pool = new([new(A, original.Address), new(B, sibling.Address)],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        var selector = new LoadBalancer<Uri>(pool, new RoundRobinPolicy<Uri>());
        using var client = new HttpClient(new LoadBalancedHttpMessageHandler(selector,
            new LoadBalancedHttpOptions { HoldLeaseThroughResponseBody = true }) {
            InnerHandler = new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false }
        }) { BaseAddress = original.Address, Timeout = Timeout.InfiniteTimeSpan };

        async ValueTask<bool> ProbeAsync(Uri address, CancellationToken cancellationToken) {
            if(address == original.Address)
                return true;
            if(address == replacement.Address) {
                aProbe.TrySetResult();
                await aReady.Task.WaitAsync(cancellationToken);
                return true;
            }
            if(address != sibling.Address)
                throw new InvalidOperationException("Unexpected readiness endpoint.");
            if(Interlocked.Increment(ref siblingProbes) == 1)
                throw new IOException("Injected sibling readiness failure");
            bProbe.TrySetResult();
            await bReady.Task.WaitAsync(cancellationToken);
            return true;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task monitor = new EndpointReadinessMonitor<Uri>(pool, ProbeAsync, Interval, ProbeTimeout).RunAsync(stop.Token);
        try {
            var nextRound = await clock.NextRoundAsync(token);
            output.WriteLine("01 A1 ready; B probe failed; open the only eligible stream.");
            IEndpointState<Uri> oldState = pool.Endpoints.Single(state => state.Id == A);
            using var oldResponse = await OpenAsync(client, token);
            await using var oldBody = await oldResponse.Content.ReadAsStreamAsync(token);
            byte[] prefix = new byte["A1-start|"u8.Length];
            await oldBody.ReadExactlyAsync(prefix, token);
            Assert.Equal("A1-start|", Encoding.UTF8.GetString(prefix));
            Assert.Equal(1, oldState.InFlight);
            Assert.Equal(1, Volatile.Read(ref oldHits));

            Task<bool> drain = pool.DrainAsync(A, token).AsTask();
            output.WriteLine("02 A1 draining with open body; B unready; no backend should receive new work.");
            Assert.False(drain.IsCompleted);
            await AssertNoRouteAsync(client, token);

            pool.UpdateEndpoints([new(A, replacement.Address), new(B, sibling.Address)]);
            IEndpointState<Uri> newState = pool.Endpoints.Single(state => state.Id == A);
            Assert.NotSame(oldState, newState);
            Assert.Equal(0, newState.InFlight);
            clock.AdvanceRound(nextRound);
            await aProbe.Task.WaitAsync(token);
            output.WriteLine("03 A2 installed with readiness pending; neither generation nor B may receive new work.");
            Assert.Equal(1, oldState.InFlight);
            Assert.False(drain.IsCompleted);
            await AssertNoRouteAsync(client, token);
            Assert.Equal(0, Volatile.Read(ref replacementHits));
            Assert.Equal(0, Volatile.Read(ref siblingHits));

            aReady.TrySetResult();
            await bProbe.Task.WaitAsync(token);
            output.WriteLine("04 Only A2 is ready; hold an A2 body alongside A1's old lease.");
            using var newResponse = await OpenAsync(client, token);
            Assert.Equal(1, Volatile.Read(ref replacementHits));
            Assert.Equal(1, newState.InFlight);
            Assert.Equal(1, oldState.InFlight);
            Assert.False(drain.IsCompleted);

            oldFinish.TrySetResult();
            using var tail = new StreamReader(oldBody, leaveOpen: true);
            Assert.Equal("A1-end", await tail.ReadToEndAsync(token));
            Assert.True(await drain.WaitAsync(token));
            Assert.Equal(0, oldState.InFlight);
            Assert.Equal(1, newState.InFlight);
            Assert.Equal("A2", await newResponse.Content.ReadAsStringAsync(token));
            output.WriteLine("05 A1 body completed its own drain; A2 remained independent.");
            Assert.Equal(0, newState.InFlight);
            Assert.Equal(0, Volatile.Read(ref siblingHits));

            bReady.TrySetResult();
            _ = await clock.NextRoundAsync(token);
            output.WriteLine("06 B recovered; two real requests must reach A2 and B, never A1.");
            using var first = await OpenAsync(client, token);
            using var second = await OpenAsync(client, token);
            string[] bodies = [await first.Content.ReadAsStringAsync(token), await second.Content.ReadAsStringAsync(token)];
            Assert.Equal(new[] { "A2", "B" }, bodies.Order(StringComparer.Ordinal));
            Assert.Equal(1, Volatile.Read(ref oldHits));
            Assert.Equal(2, Volatile.Read(ref replacementHits));
            Assert.Equal(1, Volatile.Read(ref siblingHits));
            Assert.Equal(2, Volatile.Read(ref siblingProbes));
            Assert.Equal(0, oldState.InFlight);
            Assert.All(pool.Endpoints, state => Assert.Equal(0, state.InFlight));
        } finally {
            stop.Cancel();
            oldFinish.TrySetResult();
            aReady.TrySetResult();
            bReady.TrySetResult();
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try {
                await monitor.WaitAsync(cleanup.Token);
            } catch(OperationCanceledException) when(monitor.IsCanceled) { }
        }
    }

    private static TaskCompletionSource Barrier() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<HttpResponseMessage> OpenAsync(HttpClient client, CancellationToken token) {
        var response = await client.GetAsync(Work, HttpCompletionOption.ResponseHeadersRead, token);
        if(response.StatusCode == HttpStatusCode.OK)
            return response;
        HttpStatusCode status = response.StatusCode;
        response.Dispose();
        throw new InvalidOperationException($"Unexpected backend status: {status}.");
    }

    private static async Task AssertNoRouteAsync(HttpClient client, CancellationToken token) {
        using var request = new HttpRequestMessage(HttpMethod.Get, Work);
        var error = await Assert.ThrowsAsync<HttpRequestException>(async () => {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        });
        Assert.Contains("No eligible endpoints", error.Message, StringComparison.Ordinal);
        Assert.False(request.TryGetSelectedEndpointId(out _));
    }

    // Hold only the round delay. Probe and outer safety deadlines remain real, but no sleeps order the scenario.
    private sealed class RoundClock : TimeProvider {
        private readonly Channel<RoundTimer> _rounds = Channel.CreateUnbounded<RoundTimer>();
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            if(dueTime != Interval)
                return TimeProvider.System.CreateTimer(callback, state, dueTime, period);
            var timer = new RoundTimer(callback, state);
            if(!_rounds.Writer.TryWrite(timer))
                throw new InvalidOperationException("The readiness round could not be scheduled.");
            return timer;
        }

        public ValueTask<RoundTimer> NextRoundAsync(CancellationToken token) => _rounds.Reader.ReadAsync(token);
        public void AdvanceRound(RoundTimer timer) {
            Interlocked.Add(ref _ticks, Interval.Ticks);
            timer.Fire();
        }

        public sealed class RoundTimer(TimerCallback callback, object? state) : ITimer {
            private int _firedOrDisposed;
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Interlocked.Exchange(ref _firedOrDisposed, 1);
            public ValueTask DisposeAsync() {
                Dispose();
                return ValueTask.CompletedTask;
            }

            public void Fire() {
                if(Interlocked.Exchange(ref _firedOrDisposed, 1) == 0)
                    callback(state);
            }
        }
    }
}
