namespace Wiaoj.DistributedCounter.StackExchangeRedis.Internal;

internal static class DistributedCounterRedisLuaScripts {
    // An existing key keeps its expiration policy; only a new key receives the requested one.
    public const string IncrementWithExpire = """
        local ttl = tonumber(ARGV[2] or '0')
        local is_new = redis.call('EXISTS', KEYS[1]) == 0
        redis.call('INCRBY', KEYS[1], ARGV[1])
        if ttl > 0 and is_new then
            redis.call('PEXPIRE', KEYS[1], ttl)
        end
        return redis.call('GET', KEYS[1])
        """;

    // Redis stores a decimal Int64. Lua numbers can only exactly represent integers up
    // to 2^53, so only individual decimal digits are converted to numbers here.
    private const string IntegerMath = """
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

        local function bounded_update(key, amount, limit, ttl, is_decrement)
            local stored = redis.call('GET', key)
            local current = stored or '0'
            if current ~= '0' and (not current:match('^%-?[1-9]%d*$') or
               compare(current, int64_min) < 0 or compare(current, int64_max) > 0) then
                return redis.error_reply('ERR counter value is not a signed 64-bit decimal integer')
            end

            local next_value = add(current, is_decrement and negate(amount) or amount)
            local against_limit = compare(next_value, limit)
            if compare(next_value, int64_min) < 0 or compare(next_value, int64_max) > 0 or
                (is_decrement and against_limit < 0) or (not is_decrement and against_limit > 0) then
                return {0, current, redis.call('PTTL', key)}
            end

            if stored then
                redis.call('SET', key, next_value, 'KEEPTTL')
            elseif tonumber(ttl) > 0 then
                redis.call('SET', key, next_value, 'PX', ttl)
            else
                redis.call('SET', key, next_value)
            end
            return {1, next_value, redis.call('PTTL', key)}
        end

        """;

    public const string IncrementIfLessThan = IntegerMath + """
        return bounded_update(KEYS[1], ARGV[1], ARGV[2], ARGV[3], false)
        """;

    public const string DecrementIfGreaterThan = IntegerMath + """
        return bounded_update(KEYS[1], ARGV[1], ARGV[2], ARGV[3], true)
        """;

    public const string CompareExchangeWithExpire = """
        local current = redis.call('GET', KEYS[1]) or '0'
        if current ~= ARGV[1] then return {0, current} end
        if tonumber(ARGV[3]) > 0 then
            redis.call('SET', KEYS[1], ARGV[2], 'PX', ARGV[3])
        else
            redis.call('SET', KEYS[1], ARGV[2])
        end
        return {1, ARGV[2]}
        """;
}
