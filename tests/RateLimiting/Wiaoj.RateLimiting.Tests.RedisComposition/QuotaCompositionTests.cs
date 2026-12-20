using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.RateLimiting.StackExchangeRedis;
using Testcontainers.Redis;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.StackExchangeRedis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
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

        RedisKey malformedKey = NewFixtureKey();
        Assert.True(await left.StringSetAsync(malformedKey, "false", TimeSpan.FromSeconds(30)).WaitAsync(ct));
        long malformedExpiry = (long)await left.ExecuteAsync("PEXPIRETIME", malformedKey.ToString()).WaitAsync(ct);
        Assert.True(malformedExpiry > 0);
        Assert.Equal(["invalid"], await RunAsync(right, malformedKey, ["valid", "1", "60000"], ct));
        Assert.Equal((RedisValue)"false", await left.StringGetAsync(malformedKey).WaitAsync(ct));
        Assert.Equal(malformedExpiry, (long)await left.ExecuteAsync("PEXPIRETIME", malformedKey.ToString()).WaitAsync(ct));

        RedisKey underflowKey = NewFixtureKey();
        Assert.Equal(["ok", "-9007199254740993", "-9223372036854775808"],
            await RunAsync(left, underflowKey, ["first", "-9007199254740993", "30000", "last", "-9223372036854775808", "30000"], ct));
        RedisValue underflowBefore = await left.StringGetAsync(underflowKey).WaitAsync(ct);
        long underflowExpiry = (long)await left.ExecuteAsync("PEXPIRETIME", underflowKey.ToString()).WaitAsync(ct);
        Assert.True(underflowExpiry > 0);
        Assert.Equal(["overflow"], await RunAsync(right, underflowKey, ["first", "1", "60000", "last", "-1", "60000"], ct));
        Assert.Equal(underflowBefore, await left.StringGetAsync(underflowKey).WaitAsync(ct));
        Assert.Equal(underflowExpiry, (long)await left.ExecuteAsync("PEXPIRETIME", underflowKey.ToString()).WaitAsync(ct));
        Assert.Equal(["ok", "-9007199254740992", "-9223372036854775807"],
            await RunAsync(right, underflowKey, ["first", "1", "-1", "last", "1", "-1"], ct));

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
                (s == '0' or s:match('^%-?[1-9]%d*$')) and
                compare(s, int64_min) >= 0 and compare(s, int64_max) <= 0
        end

        local max_fields, max_bytes, max_batch = 32, 4096, 8
        local server_time = redis.call('TIME')
        local now = tonumber(server_time[1]) * 1000 + math.floor(tonumber(server_time[2]) / 1000)
        if redis.call('STRLEN', KEYS[1]) > max_bytes then return {'bounds'} end
        local raw = redis.call('GET', KEYS[1])
        local state = {}
        if raw then
            if raw:match('^%s*{') == nil then return {'invalid'} end
            local decoded, value = pcall(cjson.decode, raw)
            if not decoded or type(value) ~= 'table' then return {'invalid'} end
            state = value
        end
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

    [Fact]
    public async Task AtomicFixedWindowRejectsRedisAndMixedRoutesWithoutChangingLiveValuesOrDeadlines() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken ct = deadline.Token;
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        ConfigurationOptions settings = new() { ConnectRetry = 0, BacklogPolicy = BacklogPolicy.FailFast };
        settings.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, redis.GetMappedPublicPort(6379)));
        await using var connection = await ConnectionMultiplexer.ConnectAsync(settings).WaitAsync(ct);

        ServiceCollection redisServices = new();
        redisServices.AddDistributedCounter(counters => counters.UseRedisConnection(connection));
        using var redisProvider = redisServices.BuildServiceProvider();
        var redisStore = redisProvider.GetRequiredService<ICounterStorage>();

        const string local = "atomic-local";
        const string remote = "atomic-redis";
        TimeSpan ttl = TimeSpan.FromMinutes(2);
        ServiceCollection services = new();
        services.AddDistributedCounter(counters => counters.UseInMemory());
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy(local, p => p.UseFixedWindow(5, ttl));
            rate.AddPolicy(remote, p => p.UseFixedWindow(5, ttl));
        });
        services.Configure<DistributedCounterOptions>(options => options.Registrations[remote].StorageFactory = _ => redisStore);
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var localCounter = factory.Create(local, "a");
        var remoteCounter = factory.Create(remote, "b");
        var untouched = factory.Create(remote, "c");
        var db = connection.GetDatabase();
        await remoteCounter.SetAsync(2, CounterExpiry.From(ttl), ct);
        DateTime? originalDeadline = await db.KeyExpireTimeAsync(remoteCounter.Key.Value).WaitAsync(ct);
        Assert.NotNull(originalDeadline);

        await Assert.ThrowsAsync<NotSupportedException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [new(local, "a"), new(remote, "b")], 1, ct).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [new(remote, "b"), new(remote, "c")], 1, ct).AsTask());

        Assert.Equal(0, (await localCounter.GetValueAsync(ct)).Value);
        Assert.Null(await provider.GetRequiredService<ICounterStorage>().GetTtlAsync(localCounter.Key, ct));
        Assert.Equal(2, (await remoteCounter.GetValueAsync(ct)).Value);
        Assert.Equal(originalDeadline, await db.KeyExpireTimeAsync(remoteCounter.Key.Value).WaitAsync(ct));
        Assert.False(await db.KeyExistsAsync(untouched.Key.Value).WaitAsync(ct));
        Assert.True((await limiter.TryAcquireAsync(remote, "b", 1, ct)).IsAllowed);
        Assert.Equal(3, (await remoteCounter.GetValueAsync(ct)).Value);
    }

    [Fact]
    public async Task AtomicFixedWindowRejectsSameSlotAndCrossSlotRedisRequestsBeforeMutation() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        CancellationToken ct = deadline.Token;
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        ConfigurationOptions settings = new() { ConnectRetry = 0, BacklogPolicy = BacklogPolicy.FailFast };
        settings.EndPoints.Add(new IPEndPoint(IPAddress.Loopback, redis.GetMappedPublicPort(6379)));
        await using var connection = await ConnectionMultiplexer.ConnectAsync(settings).WaitAsync(ct);

        const string left = "atomic-slot-left";
        const string right = "atomic-slot-right";
        TimeSpan ttl = TimeSpan.FromMinutes(2);
        ServiceCollection services = new();
        services.AddDistributedCounter(counters => counters.UseRedisConnection(connection));
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy(left, p => p.UseFixedWindow(5, ttl));
            rate.AddPolicy(right, p => p.UseFixedWindow(5, ttl));
        });
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();

        RateLimitTier first = new(left, "{a}:first");
        RateLimitTier sameSlot = new(right, "{a}:second");
        RateLimitTier crossSlot = new(right, "{b}:third");
        CounterKey firstKey = factory.Create(first.PolicyName, first.Key).Key;
        CounterKey sameSlotKey = factory.Create(sameSlot.PolicyName, sameSlot.Key).Key;
        CounterKey crossSlotKey = factory.Create(crossSlot.PolicyName, crossSlot.Key).Key;
        Assert.Equal(HashSlot(firstKey.Value), HashSlot(sameSlotKey.Value));
        Assert.NotEqual(HashSlot(firstKey.Value), HashSlot(crossSlotKey.Value));

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync([first, sameSlot], 1, ct).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync([first, crossSlot], 1, ct).AsTask());

        IDatabase db = connection.GetDatabase();
        Assert.False(await db.KeyExistsAsync(firstKey.Value).WaitAsync(ct));
        Assert.False(await db.KeyExistsAsync(sameSlotKey.Value).WaitAsync(ct));
        Assert.False(await db.KeyExistsAsync(crossSlotKey.Value).WaitAsync(ct));
    }

    // Redis Cluster key hash slot: CRC16-XMODEM over the first {...} tag, or the whole key.
    private static int HashSlot(string key) {
        ReadOnlySpan<char> tag = key.AsSpan();
        int open = key.IndexOf('{');
        if(open >= 0) {
            int close = key.IndexOf('}', open + 1);
            if(close > open + 1) tag = key.AsSpan(open + 1, close - open - 1);
        }

        ushort crc = 0;
        foreach(char c in tag) {
            crc ^= (ushort)((byte)c << 8);
            for(int bit = 0; bit < 8; bit++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc % 16384;
    }

    [Fact]
    public async Task RedisBucketProviderProofVerifiesAtomicRefillAndSpend() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        CancellationToken ct = deadline.Token;
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        await using var first = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);
        await using var second = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);
        await RedisBucketProviderProof.VerifyAsync(first.GetDatabase(), second.GetDatabase(), NewFixtureKey(), ct);
    }
    [Theory]
    [InlineData("disconnect")]
    [InlineData("cancel")]
    [InlineData("timeout")]
    public async Task RedisBucketConfirmedDebitWithoutAcknowledgementIsNotRetried(string observationEnds) {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        CancellationToken ct = deadline.Token;
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        await using var observer = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);
        IDatabase state = observer.GetDatabase();
        await using RedisTestRelay relay = new(new IPEndPoint(IPAddress.Loopback, redis.GetMappedPublicPort(6379)));
        ConfigurationOptions settings = new() {
            AsyncTimeout = observationEnds == "timeout" ? 12_000 : 20_000,
            BacklogPolicy = BacklogPolicy.FailFast,
            ReconnectRetryPolicy = new LinearRetry(100),
            ConnectRetry = 0
        };
        settings.EndPoints.Add(IPAddress.Loopback, relay.Port);
        await using var sender = await ConnectionMultiplexer.ConnectAsync(settings).WaitAsync(ct);
        await sender.GetDatabase().PingAsync().WaitAsync(ct);

        const string policyName = "loss-confirmation";
        const string partition = "fixture-resource";
        string scope = NewFixtureKey();
        RedisKey key = RedisTokenBucketKey.Create(scope, policyName, partition);
        using ServiceProvider host = RedisBucketHost(sender, scope, policyName);
        var limiter = host.GetRequiredService<IRateLimiter>();
        using CancellationTokenSource alreadyCanceled = new();
        alreadyCanceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            limiter.TryAcquireAsync(policyName, partition, 1, alreadyCanceled.Token).AsTask());
        Assert.True((await state.StringGetAsync(key).WaitAsync(ct)).IsNull);

        relay.SuppressReplies();
        using var sendToken = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<RateLimitDecision> ambiguous = limiter.TryAcquireAsync(policyName, partition, 1, sendToken.Token).AsTask();
        RedisValue committed;
        DateTime? expires;
        try {
            using var witnessDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            witnessDeadline.CancelAfter(TimeSpan.FromSeconds(10));
            while((committed = await state.StringGetAsync(key).WaitAsync(witnessDeadline.Token)).IsNull)
                await Task.Delay(TimeSpan.FromMilliseconds(20), witnessDeadline.Token);
            expires = await state.KeyExpireTimeAsync(key).WaitAsync(witnessDeadline.Token);
            Assert.StartsWith("v1:4:86400000:259200000:", committed.ToString());
            Assert.NotNull(expires);
            Assert.False(ambiguous.IsCompleted, "The independent observer must confirm the commit before the sender returns.");
            if(observationEnds == "cancel") {
                sendToken.Cancel();
                AssertUnconfirmed(await ambiguous.WaitAsync(ct));
            }
            if(observationEnds == "timeout") {
                // A read-only witness on the same suppressed connection proves the driver reports
                // RedisTimeoutException here without closing the socket or canceling the waiter.
                await Assert.ThrowsAsync<RedisTimeoutException>(() => sender.GetDatabase().PingAsync().WaitAsync(ct));
                AssertUnconfirmed(await ambiguous.WaitAsync(ct));
                Assert.False(sendToken.IsCancellationRequested);
            }
        }
        finally { relay.Partition(); }

        AssertUnconfirmed(await ambiguous.WaitAsync(ct));
        relay.Restore();
        using(var reconnect = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
            reconnect.CancelAfter(TimeSpan.FromSeconds(10));
            while(true) {
                try { await sender.GetDatabase().PingAsync().WaitAsync(reconnect.Token); break; }
                catch(Exception error) when(error is RedisException or RedisTimeoutException) { await Task.Delay(TimeSpan.FromMilliseconds(20), reconnect.Token); }
            }
        }

        // This looks like a generated alias, but is registered as a genuinely distinct top-level policy.
        const string separatePolicy = "fixture:tier_1";
        Assert.True((await limiter.TryAcquireAsync(separatePolicy, partition, 1, ct)).IsAllowed);
        RedisKey separate = RedisTokenBucketKey.Create(scope, separatePolicy, partition);
        Assert.NotEqual(key, separate);
        Assert.StartsWith("v1:4:86400000:259200000:", (await state.StringGetAsync(separate).WaitAsync(ct)).ToString());
        Assert.Equal(committed, await state.StringGetAsync(key).WaitAsync(ct));
        Assert.Equal(expires, await state.KeyExpireTimeAsync(key).WaitAsync(ct));

        static void AssertUnconfirmed(RateLimitDecision decision) {
            Assert.False(decision.IsAllowed);
            Assert.Equal(RateLimitRejectionReason.StoreUnavailable, decision.RejectionReason);
            Assert.Null(decision.RetryAfter);
            Assert.Null(decision.Remaining);
        }
    }

    [Fact]
    public void RedisBucketRejectsDecoratorsAndCompositionBeforeUsingRedis() {
        foreach(bool configureFirst in new[] { false, true }) {
            ServiceCollection services = new();
            // No multiplexer exists, so a factory invocation would fail for a different reason.
            services.AddWiaojRateLimiting(rate => rate.AddPolicy("fixture", policy => {
                if(configureFirst) policy.WithFailOpen();
                policy.UseStackExchangeRedisTokenBucket("fixture", 4, CounterParityScenario.RedisBucketPeriod);
                if(!configureFirst) policy.WithFailOpen();
            }));
            using var provider = services.BuildServiceProvider();
            var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IRateLimiter>());
            Assert.Contains("does not support decorators", error.Message, StringComparison.Ordinal);

            ServiceCollection composed = new();
            composed.AddWiaojRateLimiting(rate => rate.AddPolicy("fixture", outer => {
                if(configureFirst) outer.WithFailOpen();
                outer.UseComposite(child => child.UseStackExchangeRedisTokenBucket("fixture", 4, CounterParityScenario.RedisBucketPeriod));
                if(!configureFirst) outer.WithFailOpen();
            }));
            using var composedProvider = composed.BuildServiceProvider();
            var composedLimiter = composedProvider.GetRequiredService<IRateLimiter>();
            var compositeError = Assert.Throws<InvalidOperationException>(() => composedLimiter.GetPolicy("fixture"));
            Assert.Contains("requires a top-level named policy", compositeError.Message, StringComparison.Ordinal);
        }

        ServiceCollection defaulted = new();
        var defaultBuilder = defaulted.AddWiaojRateLimiting();
        var defaultError = Assert.Throws<InvalidOperationException>(() => defaultBuilder.UseDefaultPolicy(
            policy => policy.UseStackExchangeRedisTokenBucket("fixture", 4, CounterParityScenario.RedisBucketPeriod)));
        Assert.Contains("requires a top-level named policy", defaultError.Message, StringComparison.Ordinal);

        ServiceCollection typed = new();
        typed.AddWiaojRateLimiting(rate => {
            rate.AddPolicy("fixture", policy =>
                policy.UseStackExchangeRedisTokenBucket("fixture", 4, CounterParityScenario.RedisBucketPeriod));
            rate.AddPolicy<RedisBucketRequest>(policy => policy.UsePolicy("fixture"));
        });
        using var typedProvider = typed.BuildServiceProvider();
        var typedError = Assert.Throws<InvalidOperationException>(() => typedProvider.GetRequiredService<IRequestLimiter<RedisBucketRequest>>());
        Assert.Contains("not by typed admission", typedError.Message, StringComparison.Ordinal);
    }

    private sealed record RedisBucketRequest;

    private static ServiceProvider RedisBucketHost(IConnectionMultiplexer connection, string scope, string policy) {
        ServiceCollection services = new();
        services.AddSingleton(connection);
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy(policy, builder => builder.UseStackExchangeRedisTokenBucket(scope, 4, CounterParityScenario.RedisBucketPeriod));
            rate.AddPolicy("fixture:tier_1", builder => builder.UseStackExchangeRedisTokenBucket(scope, 4, CounterParityScenario.RedisBucketPeriod));
        });
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task RedisBucketHeadroomDoesNotCreateSpendOrRenewServerState() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        CancellationToken ct = deadline.Token;
        await using var redis = CreateRedis();
        await redis.StartAsync(ct);
        await using var writerConnection = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);
        await using var readerConnection = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);

        const string policy = "headroom-observation";
        const string partition = "fixture-resource";
        string scope = NewFixtureKey();
        using ServiceProvider writerHost = RedisBucketHost(writerConnection, scope, policy);
        using ServiceProvider readerHost = RedisBucketHost(readerConnection, scope, policy);
        IRateLimiter writer = writerHost.GetRequiredService<IRateLimiter>();
        var headroom = Assert.IsAssignableFrom<IRateLimitHeadroom>(readerHost.GetRequiredService<IRateLimiter>().GetPolicy(policy));
        RedisKey key = RedisTokenBucketKey.Create(scope, policy, partition);
        IDatabase state = writerConnection.GetDatabase();
        RateLimitHeadroom full = RateLimitHeadroom.Of(4, 4, TimeSpan.Zero);

        var beforeColdRead = await ScriptCallsAsync();
        Assert.Equal(full, await headroom.PeekAsync(partition, ct));
        var afterColdRead = await ScriptCallsAsync();
        Assert.Equal(beforeColdRead.EvalRo + 1, afterColdRead.EvalRo);
        Assert.Equal(beforeColdRead.Eval, afterColdRead.Eval);
        Assert.Equal(beforeColdRead.EvalSha, afterColdRead.EvalSha);
        Assert.True((await state.StringGetAsync(key).WaitAsync(ct)).IsNull);
        Assert.True((await writer.TryAcquireAsync(policy, partition, 3, ct)).IsAllowed);
        RedisValue spent = await state.StringGetAsync(key).WaitAsync(ct);
        DateTime? expiry = await state.KeyExpireTimeAsync(key).WaitAsync(ct);
        Assert.StartsWith("v1:4:86400000:86400000:", spent.ToString());
        Assert.NotNull(expiry);

        const int samples = 16;
        double[] sampleMillis = new double[samples];
        for(int i = 0; i < samples; i++) {
            long start = Stopwatch.GetTimestamp();
            var observed = await headroom.PeekAsync(partition, ct);
            sampleMillis[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Assert.Equal(4, observed.Limit);
            Assert.Equal(1, observed.Remaining);
            Assert.True(observed.ResetAfter > TimeSpan.Zero);
            Assert.True(observed.ResetAfter <= CounterParityScenario.RedisBucketPeriod * 3 / 4);
        }
        Array.Sort(sampleMillis);
        output.WriteLine($"Redis read-only headroom: {samples} client round trips, median={(sampleMillis[7] + sampleMillis[8]) / 2:F3} ms. Diagnostic only.");
        Assert.Equal(spent, await state.StringGetAsync(key).WaitAsync(ct));
        Assert.Equal(expiry, await state.KeyExpireTimeAsync(key).WaitAsync(ct));

        // Remaining is a shared observation, not an extra debit or reservation.
        Assert.True((await writer.TryAcquireAsync(policy, partition, 1, ct)).IsAllowed);
        Assert.Equal(0, (await headroom.PeekAsync(partition, ct)).Remaining);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded,
            (await writer.TryAcquireAsync(policy, partition, 1, ct)).RejectionReason);

        // Deterministic server expiry: force the fixture deadline into the past; don't sleep for the TTL.
        Assert.True(await state.KeyExpireAsync(key, DateTime.UnixEpoch).WaitAsync(ct));
        Assert.Equal(full, await headroom.PeekAsync(partition, ct));
        Assert.True((await state.StringGetAsync(key).WaitAsync(ct)).IsNull);
        Assert.Null(await state.KeyExpireTimeAsync(key).WaitAsync(ct));

        string incompatible = "v1:3:86400000:0:0";
        Assert.True(await state.StringSetAsync(key, incompatible, CounterParityScenario.RedisBucketPeriod).WaitAsync(ct));
        DateTime? incompatibleExpiry = await state.KeyExpireTimeAsync(key).WaitAsync(ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => headroom.PeekAsync(partition, ct).AsTask());
        Assert.Equal((RedisValue)incompatible, await state.StringGetAsync(key).WaitAsync(ct));
        Assert.Equal(incompatibleExpiry, await state.KeyExpireTimeAsync(key).WaitAsync(ct));

        async Task<(long EvalRo, long Eval, long EvalSha)> ScriptCallsAsync() {
            string stats = (string?)await state.ExecuteAsync("INFO", "commandstats").WaitAsync(ct)
                ?? throw new InvalidOperationException("Redis did not return command statistics.");
            return (Calls("eval_ro"), Calls("eval"), Calls("evalsha"));

            long Calls(string command) {
                string prefix = $"cmdstat_{command}:calls=";
                foreach(string line in stats.Split('\n')) {
                    if(line.StartsWith(prefix, StringComparison.Ordinal)) {
                        int end = line.IndexOf(',', prefix.Length);
                        return long.Parse(line.AsSpan(prefix.Length, end - prefix.Length), CultureInfo.InvariantCulture);
                    }
                }
                return 0; // Redis omits commands that have not run in this disposable instance.
            }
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
            services.AddDistributedCounter(c => c.UseRedisConnection(connection).AddImmediateCounter(policy));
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
        await CounterParityScenario.VerifyGcraTimedRecoveryAsync(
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
        await CounterParityScenario.VerifyGcraTimedRecoveryAsync(command => Send(left, command), command => Send(right, command),
            hasAbsoluteExpiry: true);
        output.WriteLine("Redis parity: 50 fixed-window and 50 GCRA races, with exact stored values and unchanged absolute expiry.");
        await VerifyBurstRefillBaselineAsync(command => Send(left, command), command => Send(right, command));
        await VerifyRedisAdapterBurstAsync();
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

        async Task VerifyRedisAdapterBurstAsync() {
            await using ConnectionMultiplexer observer = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString()).WaitAsync(ct);
            IDatabase db = observer.GetDatabase();
            const int pairedRounds = 32;
            long periodMs = (long)CounterParityScenario.RedisBucketPeriod.TotalMilliseconds;
            int capacity = CounterParityScenario.Limit;
            List<double> adapterTimes = [], gcraTimes = [];
            CounterParityScenario.Command burst = new(CounterParityScenario.Algorithm.Gcra,
                CounterParityScenario.Operation.Acquire, "adapter-oversized", capacity, RedisBucket: true);
            Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity,
                (await Send(left, burst with { Cost = capacity + 1 })).Reason);
            Assert.True((await db.StringGetAsync(AdapterKey(burst.Key)).WaitAsync(ct)).IsNull);

            for(int round = 0; round <= pairedRounds; round++) {
                bool adapterFirst = round % 2 == 0;
                await CompareBurstAsync(adapterFirst, round);
                await CompareBurstAsync(!adapterFirst, round);
            }

            // Arrange only fixture-owned depleted state. Actual Redis TIME in the adapter, not a
            // test clock or a synthetic endpoint, decides the refill and the debit in each process.
            RedisResult serverClock = await db.ExecuteAsync("TIME").WaitAsync(ct);
            var tokens = (RedisResult[]?)serverClock ?? throw new InvalidOperationException("Redis did not return TIME.");
            long nowMs = checked((long)tokens[0] * 1000 + (long)tokens[1] / 1000);
            long refillStart = nowMs - periodMs / capacity;
            long idleStart = nowMs - periodMs * 2;

            await VerifySeededRecoveryAsync("adapter-simultaneous-refill", refillStart, 1);
            await VerifySeededRecoveryAsync("adapter-idle-recovery", idleStart, capacity);

            Report("Redis token bucket", adapterTimes);
            Report("Redis GCRA", gcraTimes);

            RedisKey AdapterKey(string name) => RedisTokenBucketKey.Create(control, CounterParityScenario.RedisBucket, $"alpha:{name}");

            async Task CompareBurstAsync(bool adapter, int round) {
                string name = $"adapter-baseline-{round}-{(adapter ? "bucket" : "gcra")}";
                var command = burst with { Key = name, RedisBucket = adapter, RedisGcraReference = !adapter };
                var pair = await RaceAsync(command);
                if(round != 0) (adapter ? adapterTimes : gcraTimes).AddRange(pair.Select(item => item.Milliseconds));

                if(adapter) {
                    RedisKey key = AdapterKey(name);
                    RedisValue spent = await db.StringGetAsync(key).WaitAsync(ct);
                    DateTime? expiry = await db.KeyExpireTimeAsync(key).WaitAsync(ct);
                    Assert.StartsWith($"v1:{capacity}:{periodMs}:0:", spent.ToString());
                    Assert.NotNull(expiry);
                    if(round == 0) {
                        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await Send(right, command)).Reason);
                        Assert.Equal(spent, await db.StringGetAsync(key).WaitAsync(ct));
                        Assert.Equal(expiry, await db.KeyExpireTimeAsync(key).WaitAsync(ct));
                    }
                }
                else {
                    var balance = await Send(right, command with { Operation = CounterParityScenario.Operation.Read });
                    Assert.Equal(CounterParityScenario.Now.UtcTicks + CounterParityScenario.RedisBucketPeriod.Ticks, balance.Value);
                    Assert.True(balance.Ttl > TimeSpan.Zero);
                }
            }

            async Task VerifySeededRecoveryAsync(string name, long last, int cost) {
                RedisKey key = AdapterKey(name);
                string depleted = FormattableString.Invariant($"v1:{capacity}:{periodMs}:0:{last}");
                Assert.True(await db.StringSetAsync(key, depleted, CounterParityScenario.RedisBucketPeriod).WaitAsync(ct));

                await RaceAsync(burst with { Key = name, Cost = cost });
                RedisValue state = await db.StringGetAsync(key).WaitAsync(ct);
                string[] fields = state.ToString().Split(':');
                Assert.Equal(5, fields.Length);
                long sampled = long.Parse(fields[4], CultureInfo.InvariantCulture);
                long remaining = long.Parse(fields[3], CultureInfo.InvariantCulture);
                Assert.Equal(Math.Min((sampled - last) * capacity, periodMs * capacity) - periodMs * cost, remaining);
                Assert.InRange(remaining, 0L, periodMs - 1);
                Assert.NotNull(await db.KeyExpireTimeAsync(key).WaitAsync(ct));
            }

            async Task<(CounterParityScenario.Observation Decision, double Milliseconds)[]> RaceAsync(CounterParityScenario.Command command) {
                TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var a = AcquireAsync(left);
                var b = AcquireAsync(right);
                start.SetResult();

                var results = await Task.WhenAll(a, b);
                Assert.Single(results, result => result.Decision.Allowed == true);
                var denied = Assert.Single(results, result => result.Decision.Reason == RateLimitRejectionReason.QuotaExceeded);
                Assert.True(denied.Decision.RetryAfter > TimeSpan.Zero);
                return results;

                async Task<(CounterParityScenario.Observation Decision, double Milliseconds)> AcquireAsync(HttpClient client) {
                    await start.Task;
                    long began = Stopwatch.GetTimestamp();
                    var decision = await Send(client, command);
                    return (decision, Stopwatch.GetElapsedTime(began).TotalMilliseconds);
                }
            }

            void Report(string provider, List<double> samples) {
                Assert.Equal(pairedRounds * 2, samples.Count);
                samples.Sort();
                double Percentile(double p) => samples[(int)Math.Ceiling(p * samples.Count) - 1];
                output.WriteLine($"Two-host matched burst {provider}: {samples.Count} loopback HTTP observations, p50={Percentile(.50):F3} ms, p95={Percentile(.95):F3} ms. Diagnostic only.");
            }
        }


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

    private async Task VerifyBurstRefillBaselineAsync(
        Func<CounterParityScenario.Command, Task<CounterParityScenario.Observation>> first,
        Func<CounterParityScenario.Command, Task<CounterParityScenario.Observation>> second) {
        const int measuredKeys = 16;
        long intervalTicks = CounterParityScenario.Window.Ticks / CounterParityScenario.Limit;
        long idleTicks = CounterParityScenario.Window.Ticks * 3;
        List<double> sharedTimes = [], localTimes = [];

        for(int trial = 0; trial <= measuredKeys; trial++) {
            // Alternate ordering so one path does not always measure first. Trial zero warms both paths.
            bool localFirst = trial % 2 != 0;
            await ExerciseAsync(localFirst, trial);
            await ExerciseAsync(!localFirst, trial);
        }

        Report("Redis-backed GCRA", sharedTimes);
        Report("independent local token buckets", localTimes);

        async Task ExerciseAsync(bool local, int trial) {
            CounterParityScenario.Command burst = new(CounterParityScenario.Algorithm.Gcra,
                CounterParityScenario.Operation.Acquire, $"burst-baseline-{trial}", CounterParityScenario.Limit,
                LocalBurstBaseline: local);
            var invalid = await first(burst with { Cost = burst.Cost + 1 });
            Assert.True(invalid.Allowed == false);
            Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, invalid.Reason);

            await PairAsync(burst);
            await PairAsync(burst with { Cost = 1, ClockOffsetTicks = intervalTicks });
            await PairAsync(burst with { ClockOffsetTicks = idleTicks });

            if(!local) {
                var usage = await second(burst with { Operation = CounterParityScenario.Operation.Read });
                Assert.Equal(CounterParityScenario.Now.UtcTicks + idleTicks + CounterParityScenario.Window.Ticks, usage.Value);
                Assert.True(usage.Ttl > TimeSpan.Zero);
            }

            async Task PairAsync(CounterParityScenario.Command request) {
                TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var left = MeasureAsync(first);
                var right = MeasureAsync(second);
                start.SetResult();
                var pair = await Task.WhenAll(left, right);
                Assert.Equal(local ? 2 : 1, pair.Count(result => result.Decision.Allowed == true));
                if(!local) {
                    var denied = Assert.Single(pair, result => result.Decision.Allowed == false);
                    Assert.Equal(RateLimitRejectionReason.QuotaExceeded, denied.Decision.Reason);
                    Assert.Equal(TimeSpan.FromTicks(intervalTicks * request.Cost), denied.Decision.RetryAfter);
                }
                if(trial != 0)
                    (local ? localTimes : sharedTimes).AddRange(pair.Select(result => result.ElapsedMs));

                async Task<(CounterParityScenario.Observation Decision, double ElapsedMs)> MeasureAsync(
                    Func<CounterParityScenario.Command, Task<CounterParityScenario.Observation>> send) {
                    await start.Task;
                    long began = Stopwatch.GetTimestamp();
                    var decision = await send(request);
                    return (decision, Stopwatch.GetElapsedTime(began).TotalMilliseconds);
                }
            }
        }

        void Report(string policy, List<double> samples) {
            Assert.Equal(measuredKeys * 3 * 2, samples.Count);
            samples.Sort();
            double Percentile(double p) => samples[(int)Math.Ceiling(p * samples.Count) - 1];
            output.WriteLine($"Burst/refill baseline {policy}: {samples.Count} HTTP samples; p50={Percentile(0.50):F3} ms, p95={Percentile(0.95):F3} ms. Diagnostic only.");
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
