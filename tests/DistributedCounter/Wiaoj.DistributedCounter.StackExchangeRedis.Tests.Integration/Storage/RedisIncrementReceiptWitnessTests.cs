using System.Net;
using System.Text.Json;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
public sealed class RedisIncrementReceiptWitnessTests(RedisTestFixture fixture) {
    [Fact]
    public async Task ConcurrentDuplicatesReplayHistoricalResultAndConflictPreservesState() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        IDatabase a = fixture.Connection.GetDatabase();
        await using var second = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString).WaitAsync(ct);
        IDatabase b = second.GetDatabase();
        RedisKey key = FreshKey();
        try {
            string[][] duplicates = await Task.WhenAll(
                ApplyAsync(a, key, "request", "9007199254740993", 0, 30_000, ct),
                ApplyAsync(b, key, "request", "9007199254740993", 0, 30_000, ct));
            Assert.Equal(new[] { "applied", "replay" }, duplicates.Select(x => x[0]).Order(StringComparer.Ordinal));
            Assert.All(duplicates, reply => Assert.Equal("9007199254740993", reply[1]));
            Assert.Equal(["applied", "9007199254740995"], await ApplyAsync(b, key, "other", "2", 0, 30_000, ct));
            RedisValue before = await a.StringGetAsync(key).WaitAsync(ct);
            Assert.Equal(["replay", "9007199254740993"], await ApplyAsync(a, key, "request", "9007199254740993", 0, 30_000, ct));
            Assert.Equal(["mismatch"], await ApplyAsync(b, key, "request", "1", 0, 30_000, ct));
            Assert.Equal(["mismatch"], await ApplyAsync(b, key, "request", "9007199254740993", 500, 30_000, ct));
            Assert.Equal(before, await a.StringGetAsync(key).WaitAsync(ct));
        }
        finally {
            await a.KeyDeleteAsync(key);
        }
    }

    [Fact]
    public async Task DroppedReplyCanRecoverTheExactReceiptWithoutAnotherIncrement() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken ct = timeout.Token;
        IDatabase observer = fixture.Connection.GetDatabase();
        ConfigurationOptions options = ConfigurationOptions.Parse(fixture.ConnectionString);
        IPEndPoint endpoint = RedisCounterProcessWorker.LoopbackEndpoint(options);
        await using RedisTestRelay relay = new(endpoint);
        options.EndPoints.Clear();
        options.EndPoints.Add(IPAddress.Loopback, relay.Port);
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.AsyncTimeout = 7000;
        await using ConnectionMultiplexer sender = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
        IDatabase faulted = sender.GetDatabase();
        RedisKey key = FreshKey();
        try {
            await faulted.PingAsync().WaitAsync(ct);
            relay.SuppressReplies();
            Task<string[]> scheduled = ApplyAsync(faulted, key, "uncertain", "3", 0, 30_000, ct);
            try {
                while(!await observer.KeyExistsAsync(key).WaitAsync(ct)) {
                    Assert.False(scheduled.IsCompleted);
                    await Task.Delay(20, ct);
                }
                Assert.False(scheduled.IsCompleted, "The independent Redis connection observed the commit before acknowledgement.");
                await Assert.ThrowsAsync<RedisTimeoutException>(() => scheduled);
            }
            finally {
                relay.Partition();
            }

            Assert.Equal(["applied", "7"], await ApplyAsync(observer, key, "intervening", "4", 0, 30_000, ct));
            RedisValue before = await observer.StringGetAsync(key).WaitAsync(ct);
            Assert.Equal(["replay", "3"], await ApplyAsync(observer, key, "uncertain", "3", 0, 30_000, ct));
            Assert.Equal(before, await observer.StringGetAsync(key).WaitAsync(ct));
        }
        finally {
            await observer.KeyDeleteAsync(key);
        }
    }

    [Fact]
    public async Task CapacityDoesNotEvictLiveReceiptsAndOnlyExpiredIdCanBeReused() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        CancellationToken ct = timeout.Token;
        IDatabase db = fixture.Connection.GetDatabase();
        RedisKey key = FreshKey();
        try {
            Assert.Equal(["applied", "1"], await ApplyAsync(db, key, "short", "1", 0, 5000, ct));
            for(int i = 1; i <= 3; i++)
                Assert.Equal("applied", (await ApplyAsync(db, key, $"long{i}", "1", 0, 30_000, ct))[0]);

            RedisValue before = await db.StringGetAsync(key).WaitAsync(ct);
            Assert.Equal(["capacity"], await ApplyAsync(db, key, "fresh", "1", 0, 30_000, ct));
            Assert.Equal(["replay", "2"], await ApplyAsync(db, key, "long1", "1", 0, 30_000, ct));
            Assert.Equal(before, await db.StringGetAsync(key).WaitAsync(ct));
            while(true) {
                string[] receipt = await ApplyAsync(db, key, "short", "1", 0, 5000, ct);
                if(receipt[0] == "applied") {
                    Assert.Equal("5", receipt[1]);
                    break;
                }
                Assert.Equal(["replay", "1"], receipt);
                await Task.Delay(25, ct);
            }
            Assert.Equal(["replay", "2"], await ApplyAsync(db, key, "long1", "1", 0, 30_000, ct));
            Assert.Equal(["capacity"], await ApplyAsync(db, key, "fresh", "1", 0, 30_000, ct));
        }
        finally {
            await db.KeyDeleteAsync(key);
        }
    }

    [Fact]
    public async Task ExpiredBalanceDoesNotEraseOrReapplyALiveReceipt() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        CancellationToken ct = timeout.Token;
        IDatabase db = fixture.Connection.GetDatabase();
        RedisKey key = FreshKey();
        try {
            Assert.Equal(["applied", "11"], await ApplyAsync(db, key, "expired-balance", "11", 750, 30_000, ct));
            RedisValue seeded = await db.StringGetAsync(key).WaitAsync(ct);
            using JsonDocument envelope = JsonDocument.Parse(seeded.ToString());
            long deadline = envelope.RootElement.GetProperty("balance")[1].GetInt64();
            Assert.True(deadline > 0);
            const string timeMs = "local t = redis.call('TIME'); return tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)";
            while((long)await db.ScriptEvaluateAsync(timeMs).WaitAsync(ct) < deadline)
                await Task.Delay(20, ct);

            Assert.Equal(["replay", "11"], await ApplyAsync(db, key, "expired-balance", "11", 750, 30_000, ct));
            Assert.Equal(seeded, await db.StringGetAsync(key).WaitAsync(ct)); // Replay cannot resurrect or refresh the value.
            Assert.Equal(["applied", "2"], await ApplyAsync(db, key, "fresh-balance", "2", 750, 30_000, ct));
            Assert.Equal(["replay", "11"], await ApplyAsync(db, key, "expired-balance", "11", 750, 30_000, ct));
        }
        finally {
            await db.KeyDeleteAsync(key);
        }
    }

    private static RedisKey FreshKey() => $"test-only:dc-receipt-witness:{Guid.NewGuid():N}";

    private static async Task<string[]> ApplyAsync(IDatabase db, RedisKey key, string operation, string delta, int expiryMs,
        int retentionMs, CancellationToken cancellationToken) {
        RedisResult result = await db.ScriptEvaluateAsync(Proof, [key], [operation, delta, expiryMs, retentionMs])
            .WaitAsync(cancellationToken);
        string?[] values = (string?[]?)result ?? throw new InvalidOperationException("Redis proof returned no result.");
        return Array.ConvertAll(values, value => value ?? throw new InvalidOperationException("Redis proof returned a null field."));
    }

    // Exact decimal math copied from RedisGroupedCounterWriter.Apply on epic base 438fb5e.
    // This isolated proof is not a storage format or provider registration. The retention argument
    // lets tests distinguish deadlines quickly; production retention would belong to the route.
    private const string Proof = """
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
        local op, delta, expiry, retention = ARGV[1], ARGV[2], tonumber(ARGV[3]), tonumber(ARGV[4])
        local max_receipts, max_bytes = 4, 16384
        if not int64(delta) or #op > 64 or not op:match('^[%w_-]+$') or
           not expiry or expiry < 0 or expiry > 30000 or expiry % 1 ~= 0 or
           not retention or retention < 1 or retention > 30000 or retention % 1 ~= 0 then return {'invalid'} end

        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local kind = redis.call('TYPE', KEYS[1]).ok
        if kind ~= 'none' and kind ~= 'string' then return {'invalid'} end
        if redis.call('STRLEN', KEYS[1]) > max_bytes then return {'capacity'} end
        local raw = redis.call('GET', KEYS[1])
        local state = { receipts = {} }
        if raw then
            if raw:sub(1, 1) ~= '{' then return {'invalid'} end
            local valid, value = pcall(cjson.decode, raw)
            if not valid or type(value) ~= 'table' or type(value.receipts) ~= 'table' then return {'invalid'} end
            state = value
        end

        local count = 0
        for id, receipt in pairs(state.receipts) do
            if type(id) ~= 'string' or type(receipt) ~= 'table' or
               not int64(receipt[1]) or type(receipt[2]) ~= 'number' or
               not int64(receipt[3]) or type(receipt[4]) ~= 'number' then return {'invalid'} end
            if receipt[4] <= now then state.receipts[id] = nil
            else count = count + 1 end
        end
        local existing = state.receipts[op]
        if existing then
            if existing[1] ~= delta or existing[2] ~= expiry then return {'mismatch'} end
            return {'replay', existing[3]}
        end
        if count >= max_receipts then return {'capacity'} end

        local previous = state.balance
        if previous and (type(previous) ~= 'table' or not int64(previous[1]) or
                         type(previous[2]) ~= 'number') then return {'invalid'} end
        if previous and previous[2] ~= 0 and previous[2] <= now then previous = nil end
        local result = add(previous and previous[1] or '0', delta)
        if not int64(result) then return {'overflow'} end
        local expiryAt = previous and previous[2] or (expiry > 0 and now + expiry or 0)
        state.balance = {result, expiryAt}
        state.receipts[op] = {delta, expiry, result, now + retention}
        local packed = cjson.encode(state)
        if #packed > max_bytes then return {'capacity'} end
        local reply = {'applied', result}
        local command = {KEYS[1], packed}
        if expiryAt > 0 then
            local latest = expiryAt
            for _, receipt in pairs(state.receipts) do latest = math.max(latest, receipt[4]) end
            command[3], command[4] = 'PXAT', string.format('%.0f', latest)
        end
        redis.call('SET', unpack(command))
        return reply
        """;
}
