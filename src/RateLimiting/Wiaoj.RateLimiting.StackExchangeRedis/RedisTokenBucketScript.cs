namespace Wiaoj.RateLimiting.StackExchangeRedis;

internal static class RedisTokenBucketScript {
    internal const int MaxBackstepMilliseconds = 5000;
    private const string ProviderClock = """
        local function read_clock()
            local t = redis.call('TIME')
            return tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        end
        """;

    internal static readonly string Transition = FormattableString.Invariant($$"""
        local max_credit = 1099511627776  -- 2^40, conservative exact integer envelope
        local max_clock = 4503599627370496  -- 2^52, reserves room for retry/expiry arithmetic
        local max_backstep = {{MaxBackstepMilliseconds}}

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
        """);

    internal static readonly string Provider = ProviderClock + "\n" + Transition;
}
