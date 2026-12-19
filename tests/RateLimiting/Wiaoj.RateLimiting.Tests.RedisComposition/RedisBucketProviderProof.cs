using StackExchange.Redis;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.RedisComposition;

/// <summary>Disposable Redis experiment only. Not registered or shipped as a provider.</summary>
internal static class RedisBucketProviderProof {
    private const long LogicalStartMs = 1_700_000_000_000;
    private const long PeriodMs = 100_000;
    private const int Capacity = 3;

    // Only the test-only version accepts time as an argument. Both compile the same transition.
    private const string ProviderClock = """
        local function read_clock()
            local t = redis.call('TIME')
            return tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        end
        """;

    private const string LogicalClock = """
        local function read_clock()
            return tonumber(ARGV[4])
        end
        """;

    private const string Transition = """
        local max_credit = 1099511627776  -- 2^40, conservative exact integer envelope
        local max_clock = 4503599627370496  -- 2^52, reserves room for retry/expiry arithmetic
        local max_backstep = 5000

        local function integer(value, minimum, maximum)
            local n = tonumber(value)
            if not n or n < minimum or n > maximum or n ~= math.floor(n) then return nil end
            return n
        end

        local function ceil_ratio(n, d)
            return math.floor((n + d - 1) / d)
        end

        local capacity = integer(ARGV[1], 1, 1000000)
        local period = integer(ARGV[2], 1, 86400000)
        local cost = integer(ARGV[3], 1, 1000000)
        if not capacity or not period or not cost or capacity * period > max_credit then return {'invalid'} end
        if cost > capacity then return {'oversized'} end

        local now = integer(read_clock(), 0, max_clock)
        if not now then return {'invalid-time'} end
        local full = capacity * period
        local credit = full
        local last = now
        local key = KEYS[1]

        if redis.call('STRLEN', key) > 96 then return {'invalid-state'} end
        local state = redis.call('GET', key)
        if state then
            local c, p, balance, timestamp = string.match(state, '^v1:(%d+):(%d+):(%d+):(%d+)$')
            if not c then return {'invalid-state'} end
            if tonumber(c) ~= capacity or tonumber(p) ~= period then return {'policy-mismatch'} end
            credit = integer(balance, 0, full)
            last = integer(timestamp, 0, max_clock)
            if not credit or not last then return {'invalid-state'} end
        end

        local backstep = math.max(0, last - now)
        if backstep > max_backstep then return {'clock-regressed'} end
        local effective = math.max(now, last)
        local elapsed = effective - last
        local missing = full - credit
        if elapsed >= ceil_ratio(missing, capacity) then
            credit = full
        else
            credit = credit + elapsed * capacity
        end
        local price = cost * period
        if credit < price then
            return {'denied', backstep + ceil_ratio(price - credit, capacity)}
        end

        credit = credit - price
        local ttl = backstep + ceil_ratio(full - credit, capacity)
        local encoded = string.format('v1:%.0f:%.0f:%.0f:%.0f', capacity, period, credit, effective)
        redis.call('SET', key, encoded, 'PX', ttl)
        return {'allowed', credit, effective, ttl}
        """;

    internal static async Task VerifyAsync(IDatabase first, IDatabase second, string scope, CancellationToken ct) {
        RedisKey key = $"{scope}:logical";
        RedisResult[] initial = await RunAsync(first, key, Capacity, Capacity, PeriodMs, LogicalStartMs);
        Assert.Equal("allowed", (string?)initial[0]);
        Assert.Equal(0L, (long)initial[1]);
        Assert.Equal(LogicalStartMs, (long)initial[2]);
        Assert.Equal(PeriodMs, (long)initial[3]);
        (RedisValue Bytes, DateTime Deadline) depleted = await ReadAsync(second, key);

        RedisResult[] early = await RunAsync(second, key, Capacity, 1, PeriodMs, LogicalStartMs + 33_333);
        Assert.Equal("denied", (string?)early[0]);
        Assert.Equal(1L, (long)early[1]); // 99,999 credits against a 100,000-credit price.
        Assert.Equal(depleted, await ReadAsync(first, key));
        Assert.Equal("oversized", (string?)(await RunAsync(second, key, Capacity, 4, PeriodMs, LogicalStartMs))[0]);
        Assert.Equal("policy-mismatch", (string?)(await RunAsync(second, key, Capacity, 1, PeriodMs + 1, LogicalStartMs))[0]);
        Assert.Equal("invalid", (string?)(await RunAsync(second, key, 1_000_000, 1, 86_400_000, LogicalStartMs))[0]);

        Assert.Equal(depleted, await ReadAsync(first, key));

        RedisResult[][] refill = await RaceAsync(key, Capacity, 1, PeriodMs, LogicalStartMs + 33_334);
        RedisResult[] winner = Assert.Single(refill, reply => (string?)reply[0] == "allowed");
        RedisResult[] loser = Assert.Single(refill, reply => (string?)reply[0] == "denied");
        Assert.Equal(2L, (long)winner[1]); // Remainder stays exact; not rounded to another unit.
        Assert.Equal(33_333L, (long)loser[1]);
        (RedisValue Bytes, DateTime Deadline) refilled = await ReadAsync(first, key);

        RedisResult[] slightBackstep = await RunAsync(second, key, Capacity, 1, PeriodMs, LogicalStartMs + 33_000);
        Assert.Equal("denied", (string?)slightBackstep[0]);
        Assert.Equal(33_667L, (long)slightBackstep[1]); // 334 ms backstep + 33,333 ms refill.
        Assert.Equal("clock-regressed", (string?)(await RunAsync(second, key, Capacity, 1, PeriodMs, LogicalStartMs + 28_000))[0]);
        Assert.Equal(refilled, await ReadAsync(second, key));

        RedisResult[][] idle = await RaceAsync(key, Capacity, Capacity, PeriodMs, LogicalStartMs + 300_000);
        Assert.Single(idle, reply => (string?)reply[0] == "allowed");
        Assert.Single(idle, reply => (string?)reply[0] == "denied");
        Assert.Equal((RedisValue)$"v1:3:100000:0:{LogicalStartMs + 300_000}", (await ReadAsync(first, key)).Bytes);

        RedisKey backwardsWriteKey = $"{scope}:backwards-write";
        Assert.Equal("allowed", (string?)(await RunAsync(first, backwardsWriteKey, Capacity, 1, PeriodMs, LogicalStartMs))[0]);
        RedisResult[] backstepSpend = await RunAsync(second, backwardsWriteKey, Capacity, 1, PeriodMs, LogicalStartMs - 10);
        Assert.Equal("allowed", (string?)backstepSpend[0]);
        Assert.Equal(PeriodMs, (long)backstepSpend[1]); // One whole unit remains; backstep did not mint credit.
        Assert.Equal(LogicalStartMs, (long)backstepSpend[2]);
        Assert.Equal(10L + 66_667L, (long)backstepSpend[3]);

        RedisKey malformed = $"{scope}:malformed";
        Assert.True(await first.StringSetAsync(malformed, "v1:3:100000:not-a-balance:0", TimeSpan.FromMinutes(1)).WaitAsync(ct));
        var malformedBefore = await ReadAsync(second, malformed);
        Assert.Equal("invalid-state", (string?)(await RunAsync(second, malformed, Capacity, 1, PeriodMs, LogicalStartMs))[0]);
        Assert.Equal(malformedBefore, await ReadAsync(first, malformed));

        RedisKey providerClockKey = $"{scope}:provider-clock";
        RedisResult[][] actual = await RaceAsync(providerClockKey, 1, 1, 86_400_000, null);
        var providerWinner = Assert.Single(actual, reply => (string?)reply[0] == "allowed");
        Assert.True((long)providerWinner[2] > LogicalStartMs);
        Assert.Single(actual, reply => (string?)reply[0] == "denied");
        Assert.StartsWith("v1:1:86400000:0:", (await ReadAsync(second, providerClockKey)).Bytes.ToString());

        async Task<(RedisValue Bytes, DateTime Deadline)> ReadAsync(IDatabase db, RedisKey readKey) {
            RedisValue bytes = await db.StringGetAsync(readKey).WaitAsync(ct);
            Assert.False(bytes.IsNull);
            DateTime? expiry = await db.KeyExpireTimeAsync(readKey).WaitAsync(ct);
            Assert.NotNull(expiry);
            return (bytes, expiry.Value);
        }

        async Task<RedisResult[]> RunAsync(IDatabase db, RedisKey chargeKey, int capacity, int cost, long period, long? logicalNow) {
            string script = (logicalNow.HasValue ? LogicalClock : ProviderClock) + "\n" + Transition;
            RedisValue[] args = logicalNow is long at ? [capacity, period, cost, at] : [capacity, period, cost];
            var reply = await db.ScriptEvaluateAsync(script, [chargeKey], args).WaitAsync(ct);
            return (RedisResult[]?)reply ?? throw new InvalidOperationException("The proof returned no outcome.");
        }

        async Task<RedisResult[][]> RaceAsync(RedisKey raceKey, int capacity, int cost, long period, long? now) {
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<RedisResult[]> left = CompeteAsync(first), right = CompeteAsync(second);
            start.SetResult();
            return await Task.WhenAll(left, right);

            async Task<RedisResult[]> CompeteAsync(IDatabase contender) {
                await start.Task;
                return await RunAsync(contender, raceKey, capacity, cost, period, now);
            }
        }
    }
}
