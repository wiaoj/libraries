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
using Xunit;

namespace Wiaoj.RateLimiting.Tests.RedisComposition;

public sealed class QuotaCompositionTests(ITestOutputHelper output) {

    [Fact]
    public async Task GroupedCounterProofHasOneCommitAndIndependentExpiry() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        CancellationToken ct = deadline.Token;
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        await using var a = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);
        await using var b = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);
        IDatabase left = a.GetDatabase(), right = b.GetDatabase();
        RedisKey key = NewFixtureKey();
        RedisKey overflowKey = NewFixtureKey();

        static async Task<string[]> RunAsync(IDatabase db, RedisKey group, RedisValue[] values, CancellationToken token) =>
            ((string[]?)await db.ScriptEvaluateAsync(GroupedCounterProof, [group], values).WaitAsync(token)) ??
            throw new InvalidOperationException("The grouped Redis script returned no reply.");

        Assert.Equal(["ok", "9007199254740993", "9223372036854775807"],
            await RunAsync(left, overflowKey, ["first", "9007199254740993", "30000", "last", "9223372036854775807", "30000"], ct));
        RedisValue before = await left.StringGetAsync(overflowKey).WaitAsync(ct);
        long expiryBefore = (long)await left.ExecuteAsync("PEXPIRETIME", overflowKey.ToString()).WaitAsync(ct);
        Assert.True(expiryBefore > 0);
        Assert.Equal(["overflow"], await RunAsync(right, overflowKey, ["first", "1", "60000", "last", "1", "60000"], ct));
        Assert.Equal(before, await left.StringGetAsync(overflowKey).WaitAsync(ct));
        Assert.Equal(expiryBefore, (long)await left.ExecuteAsync("PEXPIRETIME", overflowKey.ToString()).WaitAsync(ct));

        Assert.Equal(["ok", "1", "1"], await RunAsync(left, key, ["left", "1", "0", "right", "1", "0"], ct));
        async Task WriteAsync(IDatabase db) {
            for(int i = 0; i < 24; i++) {
                string[] reply = await RunAsync(db, key, ["left", "1", "-1", "right", "1", "-1"], ct);
                Assert.Equal("ok", reply[0]);
                Assert.Equal(reply[1], reply[2]);
            }
        }
        async Task ReadAsync() {
            for(int i = 0; i < 24; i++) {
                string[] snapshot = await RunAsync(right, key, ["@read", "left", "right"], ct);
                Assert.Equal(snapshot[0], snapshot[1]);
            }
        }
        await Task.WhenAll(WriteAsync(left), WriteAsync(right), ReadAsync());
        Assert.Equal(["49", "49"], await RunAsync(right, key, ["@read", "left", "right"], ct));

        Assert.Equal(["ok", "1", "1"],
            await RunAsync(left, key, ["short", "1", "1000", "long", "1", "30000"], ct));
        Assert.Equal(["ok", "2"], await RunAsync(right, key, ["long", "1", "-1"], ct));
        string[] mixed;
        do {
            mixed = await RunAsync(right, key, ["@read", "short", "long", "left"], ct);
            Assert.Equal("2", mixed[1]);
            Assert.Equal("49", mixed[2]);
            if(mixed[0] == "missing") break;
            Assert.Equal("1", mixed[0]);
            await Task.Delay(20, ct);
        } while(true);
        Assert.Equal(-1L, (long)await right.ExecuteAsync("PEXPIRETIME", key.ToString()).WaitAsync(ct));
    }

    // Proof only. Exact decimal add/compare are copied from DistributedCounterRedisLuaScripts.IntegerMath;
    // that helper is private to the shipped provider, which this experiment deliberately does not change.
    private const string GroupedCounterProof = """
        local int64_min = '-9223372036854775808'
        local int64_max = '9223372036854775807'

        local function sign(s)
            return s:sub(1, 1) == '-' and -1 or 1
        end

        local function compare_magnitude(a, b)
            if #a ~= #b then return #a < #b and -1 or 1 end
            if a == b then return 0 end
            return a < b and -1 or 1
        end

        local function magnitude(s, polarity)
            return polarity < 0 and s:sub(2) or s
        end

        local function compare(a, b)
            local sa, sb = sign(a), sign(b)
            if sa ~= sb then return sa end
            return sa * compare_magnitude(magnitude(a, sa), magnitude(b, sb))
        end

        local function negate(s)
            if s == '0' then return s end
            return sign(s) < 0 and s:sub(2) or '-' .. s
        end

        local function digit(s, i)
            return i > 0 and (s:byte(i) - 48) or 0
        end

        -- With opposite signs, subtract the smaller magnitude from the larger one.
        local function add(a, b)
            local sa, sb = sign(a), sign(b)
            a, b = magnitude(a, sa), magnitude(b, sb)
            local direction = sa == sb and 1 or -1
            if compare_magnitude(a, b) < 0 then
                a, b, sa = b, a, sb
            end

            local i, j = #a, #b
            local carry, out = 0, {}
            while i > 0 do
                local n = digit(a, i) + direction * digit(b, j) + carry
                carry = math.floor(n / 10)
                out[#out + 1] = string.char(48 + (n - 10 * carry))
                i, j = i - 1, j - 1
            end
            if carry > 0 then out[#out + 1] = '1' end
            local value = table.concat(out):reverse():gsub('^0+', '')
            if value == '' then return '0' end
            return sa < 0 and '-' .. value or value
        end
        local function int64(s)
            return type(s) == 'string' and #s <= 20 and
                (s == '0' or s:match('^%-?[1-9]%d*    public async Task IndependentHostsShareTenantQuotaWithoutRetryOrRefund() {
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
)) and
                compare(s, int64_min) >= 0 and compare(s, int64_max) <= 0
        end

        local max_fields, max_bytes, max_batch = 32, 4096, 8
        local server_time = redis.call('TIME')
        local now = tonumber(server_time[1]) * 1000 + math.floor(tonumber(server_time[2]) / 1000)
        if redis.call('STRLEN', KEYS[1]) > max_bytes then return {'bounds'} end
        local raw = redis.call('GET', KEYS[1])
        local state = raw and cjson.decode(raw) or {}
        if type(state) ~= 'table' then return {'invalid'} end
        local count = 0
        for id, field in pairs(state) do
            count = count + 1
            if count > max_fields or type(id) ~= 'string' or #id > 64 or type(field) ~= 'table' or
               not int64(field[1]) or type(field[2]) ~= 'number' or field[2] < 0 or
               field[2] > 9007199254740991 or field[2] % 1 ~= 0 then return {'invalid'} end
        end
        for id, field in pairs(state) do
            if field[2] ~= 0 and field[2] <= now then state[id], count = nil, count - 1 end
        end

        -- Every observation is one EVAL, not multiple independent reads.
        if ARGV[1] == '@read' then
            if #ARGV < 2 or #ARGV - 1 > max_batch then return {'bounds'} end
            local snapshot = {}
            for i = 2, #ARGV do snapshot[i - 1] = state[ARGV[i]] and state[ARGV[i]][1] or 'missing' end
            return snapshot
        end

        if #ARGV == 0 or #ARGV % 3 ~= 0 or #ARGV / 3 > max_batch then return {'bounds'} end
        local seen, reply = {}, {'ok'}
        for i = 1, #ARGV, 3 do
            local id, delta, ttl = ARGV[i], ARGV[i + 1], ARGV[i + 2]
            if id == '@read' or #id == 0 or #id > 64 or seen[id] or not int64(delta) or not int64(ttl) or #ttl > 8 then
                return {'invalid'}
            end
            seen[id], ttl = true, tonumber(ttl)
            if ttl < -1 or ttl > 60000 then return {'invalid'} end
            local current = state[id]
            if not current then count = count + 1 end
            if count > max_fields then return {'bounds'} end
            local value = add(current and current[1] or '0', delta)
            if not int64(value) then return {'overflow'} end
            local expires = ttl > 0 and now + ttl or (ttl == -1 and current and current[2] or 0)
            state[id] = {value, expires}
            reply[#reply + 1] = value
        end

        local latest, persistent = 0, false
        for _, field in pairs(state) do
            if field[2] == 0 then persistent = true else latest = math.max(latest, field[2]) end
        end
        local packed = cjson.encode(state)
        if #packed > max_bytes then return {'bounds'} end
        local args = {KEYS[1], packed}
        if not persistent then
            args[3], args[4] = 'PXAT', string.format('%.0f', latest)
        end
        redis.call('SET', unpack(args))
        return reply
        """;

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
