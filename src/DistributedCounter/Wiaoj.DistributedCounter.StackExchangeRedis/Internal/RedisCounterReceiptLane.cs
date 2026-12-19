using System.Globalization;
using StackExchange.Redis;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Internal;

internal sealed partial class RedisCounterStorage {
    internal ReceiptLane OpenReceiptLane(string routeId, TimeSpan retention, int capacity) =>
        ReceiptLane.Open(this, routeId, retention, capacity);

    /// <summary>One explicitly owned private counter with receipts stored in the same packed Redis value.</summary>
    internal sealed class ReceiptLane {
        private const int MaxIdentifierLength = 64;
        private const int MaxReceipts = 64;
        private const long MaxRetentionMs = 86_400_000;
        private const long MaxBalanceTtlMs = 2_592_000_000;
        private const string ExecuteScript = "EVAL";

        private readonly IDatabase _database;
        private readonly long _retentionMs;
        private readonly int _capacity;

        private ReceiptLane(IDatabase database, RedisKey key, long retentionMs, int capacity) {
            this._database = database;
            this.PackedKey = key;
            this._retentionMs = retentionMs;
            this._capacity = capacity;
        }

        internal RedisKey PackedKey { get; }

        internal static ReceiptLane Open(RedisCounterStorage storage, string routeId, TimeSpan retention, int capacity) {
            if(storage._keyspace != RedisScalarKeyspace.ReserveGroupedPrefix)
                throw new InvalidOperationException("Receipt counters require the owned Redis keyspace.");
            if(!IsIdentifier(routeId))
                throw new ArgumentException("Expected a bounded ASCII receipt route ID.", nameof(routeId));
            long retentionMs = ToMilliseconds(retention, MaxRetentionMs, nameof(retention));
            if(retentionMs == 0) throw new ArgumentOutOfRangeException(nameof(retention));
            if(capacity is < 1 or > MaxReceipts) throw new ArgumentOutOfRangeException(nameof(capacity));
            return new ReceiptLane(storage.Db, RedisCounterKeyspace.ReceiptKey(routeId), retentionMs, capacity);
        }

        internal ValueTask<ReceiptOutcome> IncrementAsync(string operationId, long amount, CounterExpiry initialExpiry,
            CancellationToken cancellationToken = default) {
            if(cancellationToken.IsCancellationRequested) return ValueTask.FromResult(new ReceiptOutcome(ReceiptStatus.NotDispatched));
            if(!IsIdentifier(operationId))
                throw new ArgumentException("Expected a bounded ASCII operation ID.", nameof(operationId));
            long ttlMs = ToMilliseconds(initialExpiry.Value.GetValueOrDefault(), MaxBalanceTtlMs, nameof(initialExpiry));
            object[] command = [Apply, 1, this.PackedKey, "increment", this._retentionMs, this._capacity, operationId, amount, ttlMs];
            return this.DispatchAsync(ReceiptOperation.Increment, command, cancellationToken);
        }

        // Logical delete does not erase live receipts and must never be implemented as DEL of this key by callers.
        internal ValueTask<ReceiptOutcome> ResetAsync(CancellationToken cancellationToken = default) {
            object[] command = [Apply, 1, this.PackedKey, "reset", this._retentionMs, this._capacity];
            return this.DispatchAsync(ReceiptOperation.Reset, command, cancellationToken);
        }

        private async ValueTask<ReceiptOutcome> DispatchAsync(ReceiptOperation operation, object[] command, CancellationToken cancellationToken) {
            if(cancellationToken.IsCancellationRequested) return new(ReceiptStatus.NotDispatched);

            Task<RedisResult>? dispatched = null;
            try {
                // Direct mapped verb avoids the script preload/reissue path. The actual RedisKey
                // argument selects its slot. Never redirect or resubmit an indeterminate mutation.
                const CommandFlags flags = CommandFlags.DemandMaster | CommandFlags.NoRedirect;
                dispatched = this._database.ExecuteAsync(ExecuteScript, command, flags);
                RedisResult result = await dispatched.WaitAsync(cancellationToken).ConfigureAwait(false);
                return Parse(operation, (string[]?)result);
            }
            catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                if(dispatched is not null) {
                    _ = dispatched.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                return new(ReceiptStatus.Unknown);
            }
            catch(Exception error) when(error is RedisTimeoutException or RedisException or InvalidCastException) {
                return new(ReceiptStatus.Unknown);
            }
        }

        internal static ReceiptOutcome Parse(ReceiptOperation operation, string[]? reply) {
            if(reply is [string tag]) {
                return (operation, tag) switch {
                    (ReceiptOperation.Increment, "mismatch") => new(ReceiptStatus.PayloadMismatch),
                    (ReceiptOperation.Increment, "capacity") => new(ReceiptStatus.CapacityReached),
                    (ReceiptOperation.Increment, "overflow") => new(ReceiptStatus.Overflow),
                    (ReceiptOperation.Reset, "reset") => new(ReceiptStatus.Reset),
                    (ReceiptOperation.Increment or ReceiptOperation.Reset, "invalid") => new(ReceiptStatus.InvalidState),
                    (ReceiptOperation.Increment or ReceiptOperation.Reset, "policy") => new(ReceiptStatus.PolicyMismatch),
                    _ => new(ReceiptStatus.Unknown)
                };
            }
            if(operation is ReceiptOperation.Increment
                && reply is [string disposition, string encoded] && disposition is "committed" or "replayed"
                && long.TryParse(encoded, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value)
                && string.Equals(encoded, value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)) {
                return new(disposition == "committed" ? ReceiptStatus.Committed : ReceiptStatus.Replayed,
                    new CounterValue(value));
            }
            return new(ReceiptStatus.Unknown);
        }

        private static bool IsIdentifier(string? id) {
            if(id is null || id.Length is 0 or > MaxIdentifierLength) return false;
            foreach(char ch in id) {
                if(!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.')) return false;
            }
            return true;
        }

        private static long ToMilliseconds(TimeSpan duration, long max, string parameter) {
            long ticks = duration.Ticks;
            if(ticks < 0 || ticks % TimeSpan.TicksPerMillisecond != 0 || ticks / TimeSpan.TicksPerMillisecond > max)
                throw new ArgumentOutOfRangeException(parameter, "Expected bounded whole milliseconds.");
            return ticks / TimeSpan.TicksPerMillisecond;
        }

        private const string Apply = RedisCounterDecimalLua.Prelude + "\n" + """
            local max_bytes, max_receipts, max_retention, max_ttl = 16384, 64, 86400000, 2592000000
            local max_exact = 9999999999999 -- keep persisted timestamps within exact cjson decimal precision

            local function integer(value, min, max)
                return type(value) == 'number' and value >= min and value <= max and value % 1 == 0
            end

            local function dense(array, count)
                if type(array) ~= 'table' or #array ~= count then return false end
                local actual = 0
                for index, _ in pairs(array) do
                    if not integer(index, 1, count) then return false end
                    actual = actual + 1
                end
                return actual == count
            end

            local function identifier(id)
                return type(id) == 'string' and #id > 0 and #id <= 64 and id:match('^[a-zA-Z0-9_.%-]+$') ~= nil
            end

            local mode, retention, capacity = ARGV[1], tonumber(ARGV[2]), tonumber(ARGV[3])
            if not integer(retention, 1, max_retention) or not integer(capacity, 1, max_receipts) then
                return {'invalid'}
            end
            local id, delta, ttl
            if mode == 'increment' and #ARGV == 6 then
                id, delta, ttl = ARGV[4], ARGV[5], tonumber(ARGV[6])
                if not identifier(id) or not int64(delta) or not integer(ttl, 0, max_ttl) then return {'invalid'} end
            elseif mode ~= 'reset' or #ARGV ~= 3 then
                return {'invalid'}
            end

            local clock = redis.call('TIME')
            local now = tonumber(clock[1]) * 1000 + math.floor(tonumber(clock[2]) / 1000)
            if not integer(now, 0, max_exact - max_ttl) then return {'invalid'} end

            local kind = redis.call('TYPE', KEYS[1]).ok
            if kind ~= 'none' and kind ~= 'string' then return {'invalid'} end
            if redis.call('STRLEN', KEYS[1]) > max_bytes then return {'invalid'} end
            local raw = redis.call('GET', KEYS[1])
            local balance, active, existing = false, {'r'}, nil
            if raw then
                if raw:sub(1, 4) ~= 'r1:[' then return {'invalid'} end
                local ok, state = pcall(cjson.decode, raw:sub(4))
                if not ok or not dense(state, 5) or state[1] ~= 1
                    or not integer(state[2], 1, max_retention) or not integer(state[3], 1, max_receipts) then
                    return {'invalid'}
                end
                balance = state[4]
                if balance ~= false then
                    if not dense(balance, 2) or not int64(balance[1]) or not integer(balance[2], 0, max_exact) then
                        return {'invalid'}
                    end
                    if balance[2] ~= 0 and balance[2] <= now then balance = false end
                end

                local receipts = state[5]
                if type(receipts) ~= 'table' or #receipts == 0 or #receipts > state[3] + 1
                    or not dense(receipts, #receipts) or receipts[1] ~= 'r' then return {'invalid'} end
                local seen = {}
                for i = 2, #receipts do
                    local item = receipts[i]
                    if not dense(item, 5) or not identifier(item[1]) or seen[item[1]]
                        or not int64(item[2]) or not integer(item[3], 0, max_ttl)
                        or not int64(item[4]) or not integer(item[5], 1, max_exact) then return {'invalid'} end
                    seen[item[1]] = true
                    if item[5] > now then
                        active[#active + 1] = item
                        if item[1] == id then existing = item end
                    end
                end
                if state[2] ~= retention or state[3] ~= capacity then return {'policy'} end
            end

            local reply
            if mode == 'increment' then
                if existing then
                    if existing[2] ~= delta or existing[3] ~= ttl then return {'mismatch'} end
                    return {'replayed', existing[4]}
                end
                local changed = add(balance and balance[1] or '0', delta)
                if not int64(changed) then return {'overflow'} end
                if #active - 1 >= capacity then return {'capacity'} end
                local balance_deadline = balance and balance[2] or (ttl == 0 and 0 or now + ttl)
                balance = {changed, balance_deadline}
                active[#active + 1] = {id, delta, ttl, changed, now + retention}
                reply = {'committed', changed}
            else
                reply, balance = {'reset'}, false
                if #active == 1 then
                    if raw then redis.call('DEL', KEYS[1]) end
                    return reply
                end
            end

            local packed = 'r1:' .. cjson.encode({1, retention, capacity, balance, active})
            if #packed > max_bytes then return {'capacity'} end
            local write = {KEYS[1], packed}
            if not balance or balance[2] ~= 0 then
                local latest = balance and balance[2] or 0
                for i = 2, #active do
                    latest = math.max(latest, active[i][5])
                end
                write[3], write[4] = 'PXAT', string.format('%.0f', latest)
            end
            redis.call('SET', unpack(write))
            return reply
            """;
    }

    internal enum ReceiptOperation { Increment, Reset }
    internal enum ReceiptStatus {
        Committed, Replayed, PayloadMismatch, CapacityReached, Overflow, InvalidState, PolicyMismatch, Reset, NotDispatched, Unknown
    }
    internal readonly record struct ReceiptOutcome(ReceiptStatus Status, CounterValue? Value = null);
}
