using System.Globalization;
using StackExchange.Redis;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Internal;

/// <summary>
/// Private single-slot grouped counter lane. An explicit route owns one packed Redis key;
/// it is not the per-key Redis provider and must never target that provider's keys.
/// </summary>
internal sealed class RedisGroupedCounterWriter(IDatabase database, string groupId) {
    public RedisKey PackedKey { get; } = BuildPackedKey(groupId);

    public const int MaxMembers = 64;
    private const int ArgumentStride = 5;
    private const int CeilingArgumentOffset = 3;
    private const int TransferMinimumArgumentOffset = 4;
    private const long MaxTtlMilliseconds = 2_592_000_000; // 30 days.
    private const int MaxMemberLength = 64;

    public enum Status { Committed, Rejected, NotDispatched, Unknown }
    public readonly record struct Entry(RedisGroupedCounterWriter Route, CounterKey Member, long Delta, CounterExpiry InitialExpiry) {
        public long? Ceiling { get; init; }
        // A transfer debit must be live and satisfy this inclusive resulting floor.
        internal long? TransferSourceMinimum { get; init; }
    }
    // InputIndex is zero-based and corresponds to the captured request, even on contention.
    public readonly record struct BoundRejection(int InputIndex, CounterGroupLimitRejectionReason Reason);
    public readonly record struct Outcome(Status Status, IReadOnlyList<long>? Values = null) {
        public BoundRejection? Rejection { get; init; }
    }

    // The caller already owns this route. This does not activate a public Redis transfer capability.
    // Both member IDs and the destination's initial TTL use the existing grouped lane limits.
    internal ValueTask<Outcome> TryTransferAsync(CounterTransfer transfer, CancellationToken cancellationToken = default) {
        if(cancellationToken.IsCancellationRequested) return ValueTask.FromResult(new Outcome(Status.NotDispatched));
        if(transfer.Amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(transfer), "The transfer amount must be positive.");
        if(transfer.Source.IsEmpty || transfer.Destination.IsEmpty || transfer.Source == transfer.Destination)
            throw new ArgumentException("A transfer requires distinct initialized group members.", nameof(transfer));

        Entry[] plan = [
            new(this, transfer.Source, -transfer.Amount, CounterExpiry.Infinite) {
                TransferSourceMinimum = transfer.SourceMinimum
            },
            new(this, transfer.Destination, transfer.Amount, transfer.DestinationInitialExpiry) {
                Ceiling = transfer.DestinationCeiling
            }
        ];
        return this.IncrementAsync(plan, cancellationToken);
    }

    public async ValueTask<Outcome> IncrementAsync(ReadOnlyMemory<Entry> entries, CancellationToken cancellationToken = default) {
        if(cancellationToken.IsCancellationRequested) return new(Status.NotDispatched);
        if(entries.IsEmpty) return new(Status.Committed, []);
        RedisValue[]? args = BuildArguments(entries.Span);
        if(args is null) return new(Status.Rejected);
        if(cancellationToken.IsCancellationRequested) return new(Status.NotDispatched);

        try {
            // One submission only. Cancelling the wait cannot cancel an enqueued Redis command.
            RedisResult result = await database.ScriptEvaluateAsync(Apply, [this.PackedKey], args)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            return ParseReply((string[]?)result, args);
        }
        // StackExchange.Redis timeout derives from TimeoutException, not RedisException.
        catch(Exception error) when(error is RedisTimeoutException or RedisException or OperationCanceledException or InvalidCastException) {
            // No retry or inference from current values; only a receipt/typed rejection settles this submission.
            return new(Status.Unknown);
        }
    }

    internal enum SnapshotStatus { Captured, Rejected, Cancelled, Unavailable }
    internal readonly record struct SnapshotKey(RedisGroupedCounterWriter Route, CounterKey Member);
    internal readonly record struct SnapshotOutcome(SnapshotStatus Status, IReadOnlyList<CounterValue?>? Values = null);

    // Read from the exact owned packed key on its primary. Never fall back to scalar keys
    // or to a mutating script (even when EVAL_RO is unavailable).
    internal async ValueTask<SnapshotOutcome> ReadSnapshotAsync(ReadOnlyMemory<SnapshotKey> keys,
        CancellationToken cancellationToken = default) {
        if(cancellationToken.IsCancellationRequested) return new(SnapshotStatus.Cancelled);
        if(keys.IsEmpty) return new(SnapshotStatus.Captured, []);
        object[]? command = BuildSnapshotCommand(keys.Span);
        if(command is null) return new(SnapshotStatus.Rejected);
        if(cancellationToken.IsCancellationRequested) return new(SnapshotStatus.Cancelled);
        Task<RedisResult>? dispatched = null;
        try {
            const CommandFlags flags = CommandFlags.DemandMaster | CommandFlags.NoRedirect;
            // StackExchange.Redis 2.10.14's script overload serializes EVAL/EVALSHA even for
            // its read-only variants. An explicit command preserves EVAL_RO on the wire.
            dispatched = database.ExecuteAsync(ReadOnlyScriptCommand, command, flags);
            RedisResult result = await dispatched.WaitAsync(cancellationToken).ConfigureAwait(false);
            return ParseSnapshotReply((string[]?)result, command.Length - SnapshotCommandPrefixLength);
        }
        catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            if(dispatched is not null) {
                // WaitAsync cancels the wait, not an enqueued command. Observe any later failure
                // without replaying the read or tying up the cancelled caller.
                _ = dispatched.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            return new(SnapshotStatus.Cancelled);
        }
        catch(Exception error) when(error is RedisTimeoutException or RedisException or InvalidCastException) {
            return new(SnapshotStatus.Unavailable);
        }
    }

    private const string ReadOnlyScriptCommand = "EVAL_RO";
    private const int SnapshotCommandPrefixLength = 3;

    private object[]? BuildSnapshotCommand(ReadOnlySpan<SnapshotKey> keys) {
        if(keys.Length > MaxMembers) return null;
        HashSet<CounterKey> seen = new(keys.Length, CounterKey.OrdinalComparer);
        var command = new object[keys.Length + SnapshotCommandPrefixLength];
        command[0] = Read;
        command[1] = 1;
        // ExecuteAsync chooses the cluster slot from arguments typed as RedisKey.
        command[2] = this.PackedKey;
        for(int i = 0; i < keys.Length; i++) {
            SnapshotKey key = keys[i];
            if(!ReferenceEquals(key.Route, this) || !IsSupportedMember(key.Member.Value) || !seen.Add(key.Member))
                return null;
            command[i + SnapshotCommandPrefixLength] = key.Member.Value;
        }
        return command;
    }

    internal static SnapshotOutcome ParseSnapshotReply(string[]? reply, int expectedCount) {
        if(reply is null || reply.Length == 0) return new(SnapshotStatus.Unavailable);
        if(reply.Length == 1 && reply[0] is "invalid" or "bounds") return new(SnapshotStatus.Rejected);
        if(reply[0] != "ok" || reply.Length != expectedCount + 1) return new(SnapshotStatus.Unavailable);
        CounterValue?[] values = new CounterValue?[expectedCount];
        for(int i = 0; i < values.Length; i++) {
            string? value = reply[i + 1];
            if(value is "") continue; // Absence is deliberately distinct from canonical "0".
            if(value is null || !TryParseCanonicalReplyValue(value, out long parsed))
                return new(SnapshotStatus.Unavailable);
            values[i] = new CounterValue(parsed);
        }
        return new(SnapshotStatus.Captured, values);
    }

    internal static Outcome ParseReply(string[]? reply, ReadOnlySpan<RedisValue> submittedArguments) {
        int count = submittedArguments.Length / ArgumentStride;
        if(reply is null || reply.Length == 0 || submittedArguments.Length % ArgumentStride != 0)
            return new(Status.Unknown);
        if(reply.Length == 1 && reply[0] is "bounds" or "invalid") return new(Status.Rejected);
        if(reply.Length == 2 && reply[0] is "ceiling" or "overflow" or "source" or "floor") {
            if(!int.TryParse(reply[1], NumberStyles.None, CultureInfo.InvariantCulture, out int ordinal)
                || ordinal < 1 || ordinal > count
                || !string.Equals(reply[1], ordinal.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return new(Status.Unknown);
            int index = ordinal - 1;
            int offset = index * ArgumentStride;
            CounterGroupLimitRejectionReason? reason = reply[0] switch {
                "ceiling" when !submittedArguments[offset + CeilingArgumentOffset].IsNullOrEmpty
                    => CounterGroupLimitRejectionReason.CeilingExceeded,
                "overflow" => CounterGroupLimitRejectionReason.Int64Overflow,
                "source" when !submittedArguments[offset + TransferMinimumArgumentOffset].IsNullOrEmpty
                    => CounterGroupLimitRejectionReason.SourceMissing,
                "floor" when !submittedArguments[offset + TransferMinimumArgumentOffset].IsNullOrEmpty
                    => CounterGroupLimitRejectionReason.FloorNotMet,
                _ => null
            };
            if(reason is not { } known) return new(Status.Unknown);
            return new(Status.Rejected) { Rejection = new(index, known) };
        }
        if(reply[0] != "ok" || reply.Length != count + 1) return new(Status.Unknown);
        long[] values = new long[count];
        for(int i = 0; i < values.Length; i++) {
            if(!TryParseCanonicalReplyValue(reply[i + 1], out values[i]))
                return new(Status.Unknown);
        }
        return new(Status.Committed, values);
    }

    internal static bool TryParseCanonicalReplyValue(string value, out long parsed) =>
        long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed)
        && string.Equals(value, parsed.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static RedisKey BuildPackedKey(string groupId) {
        if(string.IsNullOrEmpty(groupId) || !IsSupportedMember(groupId))
            throw new ArgumentException("Expected a bounded ASCII group ID.", nameof(groupId));
        return RedisCounterKeyspace.GroupKey(groupId);
    }

    private RedisValue[]? BuildArguments(ReadOnlySpan<Entry> entries) {
        if(entries.Length > MaxMembers) return null;
        HashSet<CounterKey> seen = new(CounterKey.OrdinalComparer);
        RedisValue[] args = new RedisValue[entries.Length * ArgumentStride];
        for(int i = 0; i < entries.Length; i++) {
            Entry entry = entries[i];
            if(!ReferenceEquals(entry.Route, this) || !IsSupportedMember(entry.Member.Value)
                || !seen.Add(entry.Member)) return null;
            long ticks = entry.InitialExpiry.Value?.Ticks ?? 0;
            long ttl = ticks / TimeSpan.TicksPerMillisecond;
            if(ticks % TimeSpan.TicksPerMillisecond != 0 || ttl < 0 || ttl > MaxTtlMilliseconds) return null;
            args[ArgumentStride * i] = entry.Member.Value;
            args[ArgumentStride * i + 1] = entry.Delta;
            args[ArgumentStride * i + 2] = ttl;
            args[ArgumentStride * i + CeilingArgumentOffset] = entry.Ceiling is long ceiling ? (RedisValue)ceiling : (RedisValue)"";
            args[ArgumentStride * i + TransferMinimumArgumentOffset] = entry.TransferSourceMinimum is long minimum
                ? (RedisValue)minimum : (RedisValue)"";
        }
        return args;
    }

    // The private lane accepts only bounded ASCII member IDs, not existing general CounterKey strings.
    private static bool IsSupportedMember(string member) {
        if(member.Length is 0 or > MaxMemberLength) return false;
        foreach(char ch in member) {
            if(!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.')) return false;
        }
        return true;
    }

    // Both commands validate exactly the same packed format and read the same server clock.
    private const string PackedStatePrelude = """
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

        local max_fields, max_bytes, max_batch = 64, 16384, 64
        local server_time = redis.call('TIME')
        local now = tonumber(server_time[1]) * 1000 + math.floor(tonumber(server_time[2]) / 1000)
        local kind = redis.call('TYPE', KEYS[1]).ok
        if kind ~= 'none' and kind ~= 'string' then return {'invalid'} end
        if redis.call('STRLEN', KEYS[1]) > max_bytes then return {'bounds'} end
        local raw = redis.call('GET', KEYS[1])
        local state = {}
        if raw then
            if raw:sub(1, 4) ~= 'g1:{' then return {'invalid'} end
            local decoded, value = pcall(cjson.decode, raw:sub(4))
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
        """;

    private const string Apply = PackedStatePrelude + "\n" + """
        for id, field in pairs(state) do
            if field[2] ~= 0 and field[2] <= now then state[id], count = nil, count - 1 end
        end

        if #ARGV == 0 or #ARGV % 5 ~= 0 or #ARGV / 5 > max_batch then return {'bounds'} end
        local seen, reply = {}, {'ok'}
        for i = 1, #ARGV, 5 do
            local id, delta, ttl, ceiling, minimum = ARGV[i], ARGV[i + 1], ARGV[i + 2], ARGV[i + 3], ARGV[i + 4]
            if #id == 0 or #id > 64 or seen[id] or not int64(delta) or not int64(ttl) or #ttl > 10 or
               (ceiling ~= '' and not int64(ceiling)) or (minimum ~= '' and not int64(minimum)) then
                return {'invalid'}
            end
            seen[id], ttl = true, tonumber(ttl)
            if ttl < 0 or ttl > 2592000000 then return {'invalid'} end
            local current = state[id]
            if minimum ~= '' and not current then return {'source', tostring((i - 1) / 5 + 1)} end
            if not current then count = count + 1 end
            if count > max_fields then return {'bounds'} end
            local value = add(current and current[1] or '0', delta)
            if not int64(value) then return {'overflow', tostring((i - 1) / 5 + 1)} end
            if minimum ~= '' and compare(value, minimum) < 0 then
                return {'floor', tostring((i - 1) / 5 + 1)}
            end
            if ceiling ~= '' and compare(value, ceiling) > 0 then
                return {'ceiling', tostring((i - 1) / 5 + 1)}
            end
            local expires = current and current[2] or (ttl > 0 and now + ttl or 0)
            state[id] = {value, expires}
            reply[#reply + 1] = value
        end

        local latest, persistent = 0, false
        for _, field in pairs(state) do
            if field[2] == 0 then persistent = true else latest = math.max(latest, field[2]) end
        end
        local packed = 'g1:' .. cjson.encode(state)
        if #packed > max_bytes then return {'bounds'} end
        local args = {KEYS[1], packed}
        if not persistent then
            args[3], args[4] = 'PXAT', string.format('%.0f', latest)
        end
        redis.call('SET', unpack(args))
        return reply
        """;

    private const string Read = PackedStatePrelude + "\n" + """
        if #ARGV == 0 or #ARGV > max_batch then return {'bounds'} end
        local seen, reply = {}, {'ok'}
        for i = 1, #ARGV do
            local id = ARGV[i]
            if #id == 0 or #id > 64 or seen[id] then return {'invalid'} end
            seen[id] = true
            local field = state[id]
            if field and (field[2] == 0 or field[2] > now) then
                reply[#reply + 1] = field[1]
            else
                reply[#reply + 1] = ''
            end
        end
        return reply
        """;
}
