using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Testcontainers.Redis;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.StackExchangeRedis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.RedisComposition;

public sealed class QuotaCompositionTests(ITestOutputHelper output) {
    [Fact]
    public async Task IndependentHostsShareTenantQuotaWithoutRetryOrRefund() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = deadline.Token;
        string[] sessions = [NewFixtureKey(), NewFixtureKey(), NewFixtureKey()];
        string control = NewFixtureKey();

        var redis = CreateRedis();
        try {
            await redis.StartAsync(ct);
            int port = redis.GetMappedPublicPort(6379);
            await using Child a = Child.Start(output);
            await using Child b = Child.Start(output);
            using HttpClient left = await a.ConnectAsync(port, control, sessions, ct);
            using HttpClient right = await b.ConnectAsync(port, control, sessions, ct);
            Assert.NotEqual(a.ProcessId, b.ProcessId);
            Assert.NotEqual(Environment.ProcessId, a.ProcessId);
            Assert.NotEqual(Environment.ProcessId, b.ProcessId);
            output.WriteLine($"Independent .NET hosts {a.ProcessId} and {b.ProcessId}; one disposable Redis.");

            await ExpectWorkAsync(left, "unknown-session", HttpStatusCode.Unauthorized, null, ct);
            Assert.Equal(0, await AttemptsAsync(left, control, ct));

            await ExpectWorkAsync(left, sessions[0], HttpStatusCode.OK, null, ct);
            await ExpectWorkAsync(right, sessions[0], HttpStatusCode.OK, null, ct);
            Assert.Equal(2, await CountAsync(right, sessions[0], control, ct));
            Assert.Equal(0, await CountAsync(right, sessions[1], control, ct));
            await ExpectWorkAsync(left, sessions[0], HttpStatusCode.TooManyRequests, QuotaHost.SharedDenial, ct);
            await ExpectWorkAsync(left, sessions[0], HttpStatusCode.TooManyRequests, QuotaHost.LocalDenial, ct);
            Assert.Equal(2, await AttemptsAsync(left, control, ct));
            await ExpectWorkAsync(right, sessions[0], HttpStatusCode.TooManyRequests, QuotaHost.SharedDenial, ct);
            await ExpectWorkAsync(right, sessions[0], HttpStatusCode.TooManyRequests, QuotaHost.LocalDenial, ct);
            Assert.Equal(2, await AttemptsAsync(right, control, ct));
            Assert.Equal(2, await CountAsync(left, sessions[0], control, ct));
            output.WriteLine("Alpha: one allow per host; shared denials spent both local permits; ensuing local denials never dispatched to Redis.");

            await ArmAsync(left, control, "after", ct);
            await ExpectWorkAsync(left, sessions[1], HttpStatusCode.ServiceUnavailable, QuotaHost.Unavailable, ct);
            Assert.Equal(3, await AttemptsAsync(left, control, ct)); // One dispatch, never replayed.
            Assert.Equal(1, await CountAsync(right, sessions[1], control, ct)); // Redis really committed.
            await ExpectWorkAsync(right, sessions[1], HttpStatusCode.OK, null, ct);
            await ExpectWorkAsync(right, sessions[1], HttpStatusCode.TooManyRequests, QuotaHost.SharedDenial, ct);
            Assert.Equal(2, await CountAsync(left, sessions[1], control, ct));
            output.WriteLine("Beta: lost acknowledgment returned 503 without Retry-After; one actual spend survived, leaving only one shared permit.");

            await ArmAsync(left, control, "before", ct);
            await ExpectWorkAsync(left, sessions[2], HttpStatusCode.ServiceUnavailable, QuotaHost.Unavailable, ct);
            Assert.Equal(3, await AttemptsAsync(left, control, ct));
            Assert.Equal(0, await CountAsync(right, sessions[2], control, ct));
            await ExpectWorkAsync(left, sessions[2], HttpStatusCode.OK, null, ct);
            await ExpectWorkAsync(left, sessions[2], HttpStatusCode.TooManyRequests, QuotaHost.LocalDenial, ct);
            Assert.Equal(4, await AttemptsAsync(left, control, ct));
            Assert.Equal(1, await CountAsync(right, sessions[2], control, ct));
            Assert.Equal(2, await CountAsync(right, sessions[0], control, ct));
            output.WriteLine("Gamma: pre-dispatch timeout returned 503 without incrementing Redis; spent the local permit and left other tenants unchanged.");

            await a.StopAsync(ct);
            await b.StopAsync(ct);
        } finally {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await redis.DisposeAsync().AsTask().WaitAsync(cleanup.Token);
        }
    }

    private static RedisContainer CreateRedis() => new RedisBuilder("redis:7.4-alpine")
            .WithDockerEndpoint(new Uri("unix:///var/run/docker.sock"))
            .WithCreateParameterModifier(settings => {
                var binding = settings.HostConfig?.PortBindings?.Values.Single().Single() ??
                    throw new InvalidOperationException("Expected a single disposable Redis port.");
                binding.HostIP = IPAddress.Loopback.ToString();
            })
            .WithCleanUp(true)
            .Build();

    [Fact]
    public async Task MixedPoliciesShareRedisAcrossProcessesAndKeepConcurrencyLocal() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = deadline.Token;
        string[] sessions = [NewFixtureKey(), NewFixtureKey(), NewFixtureKey()];
        string control = NewFixtureKey();
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        int port = redis.GetMappedPublicPort(6379);
        await using Child a = Child.Start(output);
        await using Child b = Child.Start(output);
        using HttpClient left = await a.ConnectAsync(port, control, sessions, ct);
        using HttpClient right = await b.ConnectAsync(port, control, sessions, ct);
        Assert.NotEqual(a.ProcessId, b.ProcessId);

        async Task<string> Attempt(HttpClient client, int user, int tenant = 0, string policy = "FailClosed", string action = "try") {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/fixture/mixed/{policy}/{user}/{action}");
            request.Headers.Add("X-Fixture-Control", control);
            request.Headers.TryAddWithoutValidation("Authorization", sessions[tenant]);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }

        Assert.Equal("held", await Attempt(left, 1, action: "hold"));
        Assert.Equal("ConcurrencyLimitReached:2", await Attempt(left, 1));
        Assert.Equal("allowed", await Attempt(right, 1));
        Assert.Equal("released", await Attempt(left, 1, action: "release"));
        Assert.Equal("QuotaExceeded:2", await Attempt(left, 1));
        Assert.Equal("QuotaExceeded:2", await Attempt(right, 1));
        Assert.Equal("allowed", await Attempt(left, 1, tenant: 1));
        Assert.Equal("allowed", await Attempt(right, 2));
        output.WriteLine("Local user permit blocked only the owning host. Both hosts exhausted one shared tenant/user quota.");

        for(int round = 0; round < 50; round++) {
            string[] results = await Task.WhenAll(Attempt(left, round, policy: "race"), Attempt(right, round, policy: "race"));
            Assert.Single(results, result => result == "allowed");
            Assert.Single(results, result => result == "QuotaExceeded:2");
        }
        output.WriteLine("50 distinct one-use quotas, one winner per pair of competing host requests.");

        Assert.Equal("allowed", await Attempt(left, 10, policy: "FailOpen"));
        await redis.StopAsync(ct);
        Assert.Equal("StoreUnavailable:2", await Attempt(right, 11));
        Assert.Equal("StoreUnavailable:2", await Attempt(right, 11));
        Assert.Equal("allowed", await Attempt(left, 11, policy: "FailOpen"));
        Assert.Equal("QuotaExceeded:3", await Attempt(left, 11, policy: "FailOpen"));
        output.WriteLine("Redis stopped. FailClosed returned the permit and FailOpen still enforced its local child quota.");
        await a.StopAsync(ct);
        await b.StopAsync(ct);
    }

    [Fact]
    public async Task WeightedSlidingWindowHasOneWinnerAcrossTwoRedisConnectionsForFiftyRounds() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = deadline.Token;
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        var settings = new ConfigurationOptions { ConnectRetry = 0, BacklogPolicy = BacklogPolicy.FailFast };
        settings.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, redis.GetMappedPublicPort(6379)));
        await using var leftConnection = await ConnectionMultiplexer.ConnectAsync(settings).WaitAsync(ct);
        await using var rightConnection = await ConnectionMultiplexer.ConnectAsync(settings).WaitAsync(ct);
        const string policy = "weighted-redis";
        using var leftProvider = Provider(leftConnection, policy);
        using var rightProvider = Provider(rightConnection, policy);
        var leftFactory = leftProvider.GetRequiredService<IDistributedCounterFactory>();
        var rightFactory = rightProvider.GetRequiredService<IDistributedCounterFactory>();
        FixtureClock clock = new();
        TimeSpan window = TimeSpan.FromMinutes(1);
        SlidingWindowRateLimiter left = new(leftFactory, policy, 10, window, clock);
        SlidingWindowRateLimiter right = new(rightFactory, policy, 10, window, clock);
        string[] clients = Enumerable.Range(0, 50).Select(i => $"client-{i}").ToArray();
        foreach(string client in clients) Assert.True((await left.TryAcquireAsync(client, 10, ct)).IsAllowed);

        clock.UtcNow += TimeSpan.FromSeconds(66);
        foreach(string client in clients) {
            TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<RateLimitDecision> first = Compete(left);
            Task<RateLimitDecision> second = Compete(right);
            start.SetResult(true);
            RateLimitDecision[] decisions = await Task.WhenAll(first, second);
            Assert.Single(decisions, result => result.IsAllowed);
            Assert.Single(decisions, result => result.RejectionReason == RateLimitRejectionReason.QuotaExceeded);
            var current = leftFactory.Create(policy, $"{client}:{clock.UtcNow.UtcTicks / window.Ticks}");
            Assert.Equal(CounterStrategy.Immediate, current.Strategy);
            Assert.Equal(1, (await current.GetValueAsync(ct)).Value);
            var db = leftConnection.GetDatabase();
            RedisKey redisKey = current.Key.Value;
            DateTime? expires = await db.KeyExpireTimeAsync(redisKey).WaitAsync(ct);
            Assert.NotNull(expires);
            Assert.False((await right.TryAcquireAsync(client, 1, ct)).IsAllowed);
            Assert.Equal(expires, await db.KeyExpireTimeAsync(redisKey).WaitAsync(ct));
            Assert.Equal(1, (await current.GetValueAsync(ct)).Value);

            async Task<RateLimitDecision> Compete(SlidingWindowRateLimiter limiter) {
                await start.Task.WaitAsync(ct);
                return await limiter.TryAcquireAsync(client, 1, ct);
            }
        }
        output.WriteLine("50 weighted Redis quota races: one winner each; each repeated denial retained value and did not refresh TTL.");

        static ServiceProvider Provider(ConnectionMultiplexer connection, string policy) {
            ServiceCollection services = new();
            services.AddDistributedCounter(c => c.UseRedis(connection).AddImmediateCounter(policy));
            return services.BuildServiceProvider();
        }
    }

    private sealed class FixtureClock : TimeProvider {
        internal DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => this.UtcNow;
    }

    [Fact]
    public async Task CounterProviderMatrixUsesIndependentInMemoryFactoriesOverOneShippedBackend() {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider, CounterParityScenario.Clock>();
        services.AddDistributedCounter(c => c.UseInMemory());
        using var owner = services.BuildServiceProvider();
        ICounterStorage storage = owner.GetRequiredService<ICounterStorage>();
        using var first = Provider(storage);
        using var second = Provider(storage);
        Assert.NotSame(first.GetRequiredService<IDistributedCounterFactory>(), second.GetRequiredService<IDistributedCounterFactory>());
        CancellationToken ct = TestContext.Current.CancellationToken;
        await CounterParityScenario.VerifyAsync(
            command => CounterParityScenario.ExecuteAsync(first, "fixture", command, ct),
            command => CounterParityScenario.ExecuteAsync(second, "fixture", command, ct));
        output.WriteLine("In-memory parity: 50 fixed-window and 50 GCRA races, with exact stored values and unchanged frozen-clock TTL.");
        using CounterParityScenario.PermitSlot firstSlot = new(), secondSlot = new();
        await CounterParityScenario.VerifyTypedAsync(
            (tenant, command) => CounterParityScenario.ExecuteTypedAsync(first, firstSlot, $"tenant-{tenant}", command, ct),
            (tenant, command) => CounterParityScenario.ExecuteTypedAsync(second, secondSlot, $"tenant-{tenant}", command, ct));
        output.WriteLine("In-memory typed parity: root time budget, nested tenant/user, independent region sibling and host-local permits.");

        static ServiceProvider Provider(ICounterStorage storage) {
            ServiceCollection services = new();
            services.AddSingleton<TimeProvider, CounterParityScenario.Clock>();
            services.AddDistributedCounter(c => c.Services.AddSingleton(storage));
            services.AddWiaojRateLimiting(rate => {
                CounterParityScenario.Register(rate);
                CounterParityScenario.RegisterTyped(rate);
            });
            return services.BuildServiceProvider();
        }
    }

    [Fact]
    public async Task CounterProviderMatrixUsesIndependentProcessesOverRealRedis() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = deadline.Token;
        string[] sessions = [NewFixtureKey(), NewFixtureKey(), NewFixtureKey()];
        string control = NewFixtureKey();
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        var serverVersion = await redis.ExecAsync(["redis-server", "--version"], ct);
        Assert.Equal(0, serverVersion.ExitCode);
        output.WriteLine($"Parity backend: {serverVersion.Stdout.Trim()}");
        await using RedisTestRelay relay = new(new IPEndPoint(IPAddress.Loopback, redis.GetMappedPublicPort(6379)));
        int port = relay.Port;
        await using Child a = Child.Start(output);
        await using Child b = Child.Start(output);
        using HttpClient left = await a.ConnectAsync(port, control, sessions, ct);
        using HttpClient right = await b.ConnectAsync(port, control, sessions, ct);
        Assert.NotEqual(a.ProcessId, b.ProcessId);

        await CounterParityScenario.VerifyAsync(command => Send(left, command), command => Send(right, command), hasAbsoluteExpiry: true);
        output.WriteLine("Redis parity: 50 fixed-window and 50 GCRA races, with exact stored values and unchanged absolute expiry.");
        await CounterParityScenario.VerifyTypedAsync((tenant, command) => Send(left, command, tenant),
            (tenant, command) => Send(right, command, tenant));
        output.WriteLine("Redis two-process typed parity: root time budget, nested tenant/user, independent region sibling and host-local permits.");

        string containerId = redis.Id;
        relay.Partition();
        await redis.StopAsync(ct);
        (HttpClient Writer, HttpClient Observer, string Key)[] outagePaths = [
            (left, right, "outage-left"),
            (right, left, "outage-right")
        ];
        foreach(var algorithm in Enum.GetValues<CounterParityScenario.Algorithm>()) {
            foreach(var path in outagePaths) {
                var failure = await Send(path.Writer, new(algorithm, CounterParityScenario.Operation.Acquire, path.Key, 1));
                Assert.True(failure.Allowed == false);
                Assert.Equal(RateLimitRejectionReason.StoreUnavailable, failure.Reason);
            }
        }

        await redis.StartAsync(ct);
        Assert.Equal(containerId, redis.Id);
        // Docker can change its ephemeral port on restart. Clients still own their original
        // connections to the same leased loopback listener; only its upstream endpoint changes.
        relay.Restore(new IPEndPoint(IPAddress.Loopback, redis.GetMappedPublicPort(6379)));
        Assert.Equal(port, relay.Port);
        using(var readinessDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
            readinessDeadline.CancelAfter(TimeSpan.FromSeconds(20));
            await Task.WhenAll(WaitUntilConnected(left, readinessDeadline.Token), WaitUntilConnected(right, readinessDeadline.Token));
        }
        foreach(var algorithm in Enum.GetValues<CounterParityScenario.Algorithm>()) {
            foreach(var path in outagePaths) {
                CounterParityScenario.Command request = new(algorithm, CounterParityScenario.Operation.Acquire, path.Key, CounterParityScenario.Limit);
                var before = await Send(path.Observer, request with { Operation = CounterParityScenario.Operation.Read });
                Assert.Equal(0, before.Value);
                Assert.True((await Send(path.Writer, request)).Allowed == true);
                var after = await Send(path.Observer, request with { Operation = CounterParityScenario.Operation.Read });
                long expected = algorithm == CounterParityScenario.Algorithm.Gcra
                    ? CounterParityScenario.Now.UtcTicks + CounterParityScenario.Window.Ticks
                    : CounterParityScenario.Limit;
                Assert.Equal(expected, after.Value);
                Assert.True(after.Ttl > TimeSpan.Zero);
                Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await Send(path.Observer, request)).Reason);
            }
        }
        output.WriteLine("Redis recovery: the original two host processes rejected all three policies while the same Redis container was stopped, reconnected, and observed exact quota values after recovery.");

        async Task WaitUntilConnected(HttpClient client, CancellationToken token) {
            while(true) {
                using HttpRequestMessage probe = new(HttpMethod.Get, "/fixture/provider-ready");
                probe.Headers.Add("X-Fixture-Control", control);
                probe.Headers.TryAddWithoutValidation("Authorization", sessions[0]);
                using var response = await client.SendAsync(probe, token);
                if(response.StatusCode == HttpStatusCode.NoContent) return;
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                await Task.Delay(TimeSpan.FromMilliseconds(100), token);
            }
        }

        await a.StopAsync(ct);
        await b.StopAsync(ct);

        async Task<CounterParityScenario.Observation> Send(HttpClient client, CounterParityScenario.Command command, int tenant = 0) {
            using HttpRequestMessage request = new(HttpMethod.Post, "/fixture/provider-parity") { Content = JsonContent.Create(command) };
            request.Headers.Add("X-Fixture-Control", control);
            request.Headers.TryAddWithoutValidation("Authorization", sessions[tenant]);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return Assert.IsType<CounterParityScenario.Observation>(
                await response.Content.ReadFromJsonAsync<CounterParityScenario.Observation>(cancellationToken: ct));
        }
    }

    private static async Task ExpectWorkAsync(HttpClient client, string session, HttpStatusCode expected, string? type, CancellationToken ct) {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/work");
        request.Headers.TryAddWithoutValidation("Authorization", session);
        request.Headers.Add("X-Tenant-Key", "ignored-untrusted-tenant");
        using HttpResponseMessage response = await client.SendAsync(request, ct);
        Assert.Equal(expected, response.StatusCode);
        if(type is not null) {
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore);
            using JsonDocument json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.Equal(type, json.RootElement.GetProperty("type").GetString());
        }
        if(expected == HttpStatusCode.TooManyRequests)
            Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        else
            Assert.Null(response.Headers.RetryAfter);
    }

    private static Task<int> AttemptsAsync(HttpClient client, string control, CancellationToken ct) =>
        ReadNumberAsync<int>(client, "/fixture/attempts", control, null, ct);
    private static Task<long> CountAsync(HttpClient client, string session, string control, CancellationToken ct) =>
        ReadNumberAsync<long>(client, "/fixture/count", control, session, ct);

    private static async Task<T> ReadNumberAsync<T>(HttpClient client, string path, string control, string? session, CancellationToken ct)
        where T : struct {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Fixture-Control", control);
        if(session is not null)
            request.Headers.TryAddWithoutValidation("Authorization", session);
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct);
    }

    private static async Task ArmAsync(HttpClient client, string control, string phase, CancellationToken ct) {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/fixture/next-fault/{phase}");
        request.Headers.Add("X-Fixture-Control", control);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static string NewFixtureKey() => Guid.NewGuid().ToString("N");

    private sealed class Child : IAsyncDisposable {
        private readonly NamedPipeServerStream _pipe;
        private readonly Process _process;
        private readonly ITestOutputHelper _output;
        private readonly Task<string> _stdout;
        private readonly Task<string> _stderr;

        private Child(NamedPipeServerStream pipe, Process process, ITestOutputHelper output) {
            _pipe = pipe;
            _process = process;
            _output = output;
            _stdout = process.StandardOutput.ReadToEndAsync();
            _stderr = process.StandardError.ReadToEndAsync();
        }

        public int ProcessId => _process.Id;

        public static Child Start(ITestOutputHelper output) {
            string pipeName = "wiaoj-quota-" + NewFixtureKey();
            var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try {
                var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                start.ArgumentList.Add(typeof(QuotaHost).Assembly.Location);
                start.ArgumentList.Add("--filter-class");
                start.ArgumentList.Add(typeof(QuotaHost).FullName ?? throw new InvalidOperationException("Missing host class name."));
                start.ArgumentList.Add("--minimum-expected-tests");
                start.ArgumentList.Add("1");
                start.Environment[QuotaHost.PipeVariable] = pipeName;
                Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start quota fixture host.");
                return new Child(pipe, process, output);
            } catch {
                pipe.Dispose();
                throw;
            }
        }

        public async Task<HttpClient> ConnectAsync(int redisPort, string control, string[] sessions, CancellationToken ct) {
            Task connected = _pipe.WaitForConnectionAsync(ct);
            if(await Task.WhenAny(connected, _process.WaitForExitAsync(ct)) != connected && _process.HasExited)
                throw new InvalidOperationException($"Quota host {ProcessId} exited before startup.");
            await connected;
            using var reader = new StreamReader(_pipe, leaveOpen: true);
            await using var writer = new StreamWriter(_pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(redisPort.ToString(CultureInfo.InvariantCulture).AsMemory(), ct);
            await writer.WriteLineAsync(control.AsMemory(), ct);
            foreach(string session in sessions)
                await writer.WriteLineAsync(session.AsMemory(), ct);
            string ready = Assert.IsType<string>(await reader.ReadLineAsync(ct));
            string[] fields = ready.Split('\t');
            Assert.Equal(2, fields.Length);
            Assert.Equal(ProcessId, int.Parse(fields[0], CultureInfo.InvariantCulture));
            int httpPort = int.Parse(fields[1], CultureInfo.InvariantCulture);
            return new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false }) {
                BaseAddress = new UriBuilder("http", IPAddress.Loopback.ToString(), httpPort).Uri
            };
        }

        public async Task StopAsync(CancellationToken ct) {
            await using var writer = new StreamWriter(_pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync("stop".AsMemory(), ct);
            await _process.WaitForExitAsync(ct);
            Assert.Equal(0, _process.ExitCode);
        }

        public async ValueTask DisposeAsync() {
            try {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if(!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(cleanup.Token);
                _output.WriteLine($"Host {ProcessId} exited {_process.ExitCode}:\n{await _stdout.WaitAsync(cleanup.Token)}\n{await _stderr.WaitAsync(cleanup.Token)}");
            } finally {
                await _pipe.DisposeAsync();
                _process.Dispose();
            }
        }
    }
}
