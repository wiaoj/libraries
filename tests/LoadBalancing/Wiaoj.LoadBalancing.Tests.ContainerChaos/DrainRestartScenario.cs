using System.Net;
using System.Text;
using System.Threading.Channels;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.ContainerChaos;

public sealed class DrainRestartScenario(ITestOutputHelper output) {
    private static readonly EndpointId A = EndpointId.From("A");
    private static readonly EndpointId B = EndpointId.From("B");
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task DrainStopRestartAndReadmissionKeepGenerationLeasesIndependent() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        CancellationToken token = deadline.Token;
        await using var a = new Backend(A, output);
        await using var b = new Backend(B, output);
        using var direct = new HttpClient(Transport()) { Timeout = Timeout.InfiniteTimeSpan };
        await a.StartAsync(direct, token);
        await b.StartAsync(direct, token);
        string aContainer = a.ContainerId;
        Assert.NotEqual(aContainer, b.ContainerId);
        var a1 = a.Identity;
        await a.MarkReadyAsync(direct, token);
        await b.MarkReadyAsync(direct, token);
        output.WriteLine($"01: two started backends: A {a1} at {a.Address}, B {b.Identity} at {b.Address}");

        var clock = new RoundClock();
        var pool = new EndpointPool<Uri>([Definition(a), Definition(b)],
            new EndpointPoolOptions { RequireActiveReadiness = true, TimeProvider = clock });
        var selector = new LoadBalancer<Uri>(pool, new RoundRobinPolicy<Uri>());
        using var client = new HttpClient(new LoadBalancedHttpMessageHandler(selector,
            new LoadBalancedHttpOptions { HoldLeaseThroughResponseBody = true }) {
            InnerHandler = Transport()
        }) { BaseAddress = a.Address, Timeout = Timeout.InfiniteTimeSpan };
        using var probe = new HttpEndpointReadinessProbe("/ready");
        using var monitorStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task monitor = new EndpointReadinessMonitor<Uri>(pool, CheckReadinessAsync, ProbeInterval, ProbeTimeout)
            .RunAsync(monitorStop.Token);
        IEndpointState<Uri> old = pool.Endpoints.Single(state => state.Id == A);

        try {
            RoundClock.Round next = await clock.CompletedRoundAsync(token);
            using HttpResponseMessage admitted = await SendAsync(client, "/hold", A, token);
            await using Stream admittedBody = await admitted.Content.ReadAsStreamAsync(token);
            await AssertPrefixAsync(admittedBody, a1, token);
            Assert.Equal(1, old.InFlight);
            Task<bool> drain = pool.DrainAsync(A, token).AsTask();
            output.WriteLine($"02: A1 serving; draining with {old.InFlight} lease; B is still available.");
            Assert.False(drain.IsCompleted);
            await AssertWorkAsync(client, b, token);
            await AssertWorkAsync(client, b, token);
            Assert.Equal(1, old.InFlight);

            await a.ReleaseBodyAsync(direct, token);
            await AssertTailAsync(admittedBody, token);
            Assert.True(await drain.WaitAsync(token));
            Assert.Equal(0, old.InFlight);
            output.WriteLine("03: A1 body finished, drain acknowledged, A1 lease count is zero.");

            await a.StopAsync(token);
            pool.UpdateEndpoints([Definition(b)]);
            next = await RunNextRoundAsync(next, clock, token);
            await AssertWorkAsync(client, b, token);
            output.WriteLine("04: A stopped and removed; B handled work as the only member.");

            await a.StartAsync(direct, token);
            Assert.Equal(aContainer, a.ContainerId);
            Assert.NotEqual(a1, a.Identity);
            await a.AssertReadinessStatusAsync(direct, HttpStatusCode.ServiceUnavailable, token);
            pool.UpdateEndpoints([Definition(a), Definition(b)]);
            IEndpointState<Uri> current = pool.Endpoints.Single(state => state.Id == A);
            Assert.NotSame(old, current);
            Assert.Equal(0, current.InFlight);
            output.WriteLine($"05: same logical A, fresh process {a.Identity} at {a.Address} (may reuse the port).");
            await AssertWorkAsync(client, b, token);
            next = await RunNextRoundAsync(next, clock, token); // The actual restarted HTTP probe returns 503.
            await AssertWorkAsync(client, b, token);
            Assert.Equal(0, current.InFlight);

            await a.MarkReadyAsync(direct, token);
            await AssertWorkAsync(client, b, token); // The backend is ready, but the pool has not sampled it yet.
            _ = await RunNextRoundAsync(next, clock, token);
            var (firstResponse, firstId) = await SendAndIdentifyAsync(client, "/hold", expected: null, token);
            using var first = firstResponse;
            var (secondResponse, secondId) = await SendAndIdentifyAsync(client, "/hold", firstId == A ? B : A, token);
            using var second = secondResponse;
            await using Stream firstBody = await first.Content.ReadAsStreamAsync(token);
            await using Stream secondBody = await second.Content.ReadAsStreamAsync(token);
            await AssertPrefixAsync(firstBody, firstId == A ? a.Identity : b.Identity, token);
            await AssertPrefixAsync(secondBody, firstId == A ? b.Identity : a.Identity, token);
            output.WriteLine($"06: readiness admitted {firstId.Value} then {secondId.Value}; both leases are held.");
            Assert.All(pool.Endpoints, state => Assert.Equal(1, state.InFlight));

            // First explicit disposal of the retired response/stream, after A2 owns a live lease.
            await admittedBody.DisposeAsync();
            admitted.Dispose();
            Assert.Equal(0, old.InFlight);
            Assert.Equal(1, current.InFlight);

            await a.ReleaseBodyAsync(direct, token);
            await b.ReleaseBodyAsync(direct, token);
            await AssertTailAsync(firstBody, token);
            await AssertTailAsync(secondBody, token);
            output.WriteLine($"07: retired A1={old.InFlight}; current {Counts(pool)}.");
            Assert.Equal(0, old.InFlight);
            Assert.All(pool.Endpoints, state => Assert.Equal(0, state.InFlight));
        } catch(Exception error) {
            output.WriteLine($"Scenario failed at trace above: {error.GetType().Name}: {error.Message}; A1={old.InFlight}; {Counts(pool)}");
            throw;
        } finally {
            monitorStop.Cancel();
            using var cleanup = new CancellationTokenSource(CleanupTimeout);
            try {
                await monitor.WaitAsync(cleanup.Token);
            } catch(OperationCanceledException) when(monitor.IsCanceled) { }
        }

        async ValueTask<bool> CheckReadinessAsync(Uri address, CancellationToken cancellationToken) {
            bool ready = await probe.CheckAsync(address, cancellationToken);
            output.WriteLine($"HTTP readiness at {address}: {(ready ? "ready" : "not ready")}");
            return ready;
        }
    }

    private static string Counts(EndpointPool<Uri> pool) =>
        string.Join(", ", pool.Endpoints.Select(state => $"{state.Id.Value}={state.InFlight}"));

    private static EndpointDefinition<Uri> Definition(Backend backend) => new(backend.Id, backend.Address) { MaxInFlight = 1 };

    private static SocketsHttpHandler Transport() => new() {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false
    };

    private static async Task AssertWorkAsync(HttpClient client, Backend expected, CancellationToken token) {
        using var response = await SendAsync(client, "/work", expected.Id, token);
        Assert.Equal(expected.Identity, await response.Content.ReadAsStringAsync(token));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string route, EndpointId expected, CancellationToken token) =>
        (await SendAndIdentifyAsync(client, route, expected, token)).Response;

    private static async Task<(HttpResponseMessage Response, EndpointId Selected)> SendAndIdentifyAsync(
        HttpClient client, string route, EndpointId? expected, CancellationToken token) {
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        try {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(request.TryGetSelectedEndpointId(out EndpointId selected));
            if(expected is EndpointId id)
                Assert.Equal(id, selected);
            return (response, selected);
        } catch {
            response.Dispose();
            throw;
        }
    }

    private static async Task AssertPrefixAsync(Stream body, string identity, CancellationToken token) {
        byte[] expected = Encoding.UTF8.GetBytes(identity + "|");
        byte[] actual = new byte[expected.Length];
        await body.ReadExactlyAsync(actual, token);
        Assert.Equal(expected, actual);
    }

    private static async Task AssertTailAsync(Stream body, CancellationToken token) {
        using var reader = new StreamReader(body, leaveOpen: true);
        Assert.Equal("done", await reader.ReadToEndAsync(token));
    }

    private static async Task<RoundClock.Round> RunNextRoundAsync(RoundClock.Round next, RoundClock clock, CancellationToken token) {
        clock.Advance(next);
        return await clock.CompletedRoundAsync(token);
    }

    private sealed class Backend : IAsyncDisposable {
        private const ushort Port = 8080;
        private readonly IContainer _container;
        private readonly ITestOutputHelper _output;
        private readonly string _key = Guid.NewGuid().ToString("N");

        public Backend(EndpointId id, ITestOutputHelper output) {
            Id = id;
            _output = output;
            const string assembly = "Wiaoj.LoadBalancing.ContainerBackend";
            string files = Path.Combine(AppContext.BaseDirectory, "container-backend");
            _container = new ContainerBuilder("mcr.microsoft.com/dotnet/aspnet:11.0.0")
                .WithDockerEndpoint(new Uri("unix:///var/run/docker.sock"))
                .WithPortBinding(Port, true)
                .WithCreateParameterModifier(settings => {
                    var binding = settings.HostConfig?.PortBindings?.Values.Single().Single() ??
                        throw new InvalidOperationException("Expected one ephemeral fixture port.");
                    binding.HostIP = IPAddress.Loopback.ToString();
                })
                .WithEnvironment("ASPNETCORE_HTTP_PORTS", Port.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .WithEnvironment("FIXTURE_BACKEND_NAME", id.Value)
                .WithEnvironment("FIXTURE_CONTROL_KEY", _key)
                // The file-to-directory overload retains each source filename in /fixture/.
                .WithResourceMapping(FilePath.Of(Path.Combine(files, assembly + ".dll")), DirectoryPath.Of("/fixture/"))
                .WithResourceMapping(FilePath.Of(Path.Combine(files, assembly + ".deps.json")), DirectoryPath.Of("/fixture/"))
                .WithResourceMapping(FilePath.Of(Path.Combine(files, assembly + ".runtimeconfig.json")), DirectoryPath.Of("/fixture/"))
                .WithEntrypoint("dotnet")
                .WithCommand($"/fixture/{assembly}.dll")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(check =>
                    check.ForPort(Port).ForPath("/identity")))
                .WithCleanUp(true)
                .Build();
        }

        public EndpointId Id { get; }
        public string Identity { get; private set; } = "";
        public Uri Address { get; private set; } = new("http://127.0.0.1");
        public string ContainerId => _container.Id;
        public async Task StartAsync(HttpClient client, CancellationToken token) {
            await _container.StartAsync(token);
            Address = new UriBuilder(Uri.UriSchemeHttp, IPAddress.Loopback.ToString(), _container.GetMappedPublicPort(Port)).Uri;
            using var response = await client.GetAsync(new Uri(Address, "/identity"), token);
            response.EnsureSuccessStatusCode();
            Identity = await response.Content.ReadAsStringAsync(token);
            Assert.StartsWith(Id.Value + ":", Identity, StringComparison.Ordinal);
        }

        public async Task AssertReadinessStatusAsync(HttpClient client, HttpStatusCode expected, CancellationToken token) {
            using var response = await client.GetAsync(new Uri(Address, "/ready"), token);
            Assert.Equal(expected, response.StatusCode);
        }

        public Task StopAsync(CancellationToken token) => _container.StopAsync(token);
        public Task MarkReadyAsync(HttpClient client, CancellationToken token) => ControlAsync(client, "/control/ready", token);
        public Task ReleaseBodyAsync(HttpClient client, CancellationToken token) => ControlAsync(client, "/control/finish", token);

        private async Task ControlAsync(HttpClient client, string path, CancellationToken token) {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Address, path));
            request.Headers.Add("X-Fixture-Key", _key);
            using var response = await client.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        public async ValueTask DisposeAsync() {
            using var cleanup = new CancellationTokenSource(CleanupTimeout);
            try {
                await _container.DisposeAsync().AsTask().WaitAsync(cleanup.Token);
            } catch(Exception error) {
                _output.WriteLine($"Backend {Id.Value} cleanup failed: {error.GetType().Name}. Testcontainers resource reaper remains enabled.");
                throw;
            }
        }
    }

    // Advancing one timer starts a new serial readiness round. The next scheduled delay acknowledges
    // that all results have been published. Probe deadlines still use real time; no sleep orders assertions.
    private sealed class RoundClock : TimeProvider {
        private readonly Channel<Round> _rounds = Channel.CreateBounded<Round>(1);
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            if(dueTime != ProbeInterval)
                return TimeProvider.System.CreateTimer(callback, state, dueTime, period);
            var round = new Round(callback, state);
            if(!_rounds.Writer.TryWrite(round))
                throw new InvalidOperationException("A readiness round was scheduled before the previous one was acknowledged.");
            return round;
        }

        public ValueTask<Round> CompletedRoundAsync(CancellationToken token) => _rounds.Reader.ReadAsync(token);
        public void Advance(Round round) {
            Interlocked.Add(ref _timestamp, ProbeInterval.Ticks);
            round.Fire();
        }

        public sealed class Round(TimerCallback callback, object? state) : ITimer {
            private int _handled;
            public void Fire() {
                if(Interlocked.Exchange(ref _handled, 1) == 0)
                    callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Interlocked.Exchange(ref _handled, 1);
            public ValueTask DisposeAsync() {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
