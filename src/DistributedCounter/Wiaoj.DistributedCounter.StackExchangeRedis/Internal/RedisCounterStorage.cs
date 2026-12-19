using StackExchange.Redis;
using System.Buffers;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Internal;

/// <summary>
/// Redis-backed <see cref="ICounterStorage"/> implementation. Limit-checked operations
/// (<see cref="TryIncrementAsync"/>, <see cref="TryDecrementAsync"/>) execute as single-round-trip
/// Lua scripts to keep the read-check-write sequence atomic under concurrent access.
/// </summary>
/// <remarks>
/// StackExchange.Redis's async APIs do not accept a <see cref="CancellationToken"/>, so cancellation
/// cannot interrupt an in-flight Redis round-trip here. Each method still checks the token up front
/// via <see cref="CancellationToken.ThrowIfCancellationRequested"/> so an already-cancelled token
/// short-circuits before a network call is issued, keeping behavior consistent with the other
/// <see cref="ICounterStorage"/> implementations.
/// </remarks>
internal sealed partial class RedisCounterStorage : ICounterBatchOutcomeStorage {
    private readonly IConnectionMultiplexer _redis;
    private readonly RedisScalarKeyspace _keyspace;
    private readonly int? _dbIndex = null;

    public RedisCounterStorage(IConnectionMultiplexer redis) : this(redis, RedisScalarKeyspace.Legacy) { }

    internal RedisCounterStorage(IConnectionMultiplexer redis, RedisScalarKeyspace keyspace) {
        this._redis = redis;
        this._keyspace = keyspace;
    }

    // Explicit internal activation, on the same connection and database used by these guarded scalar routes.
    // Other scalar writers sharing this database must enforce the reservation as well.
    internal RedisGroupedCounterWriter OpenGroup(string groupId) {
        if(this._keyspace != RedisScalarKeyspace.ReserveGroupedPrefix)
            throw new InvalidOperationException("Grouped counters require scalar keyspace reservation.");
        return new(this.Db, groupId);
    }

    private RedisKey ToScalarKey(CounterKey key) {
        if(this._keyspace == RedisScalarKeyspace.ReserveGroupedPrefix)
            RedisCounterKeyspace.ValidateScalarKey(key);
        return key.ToRedisKey();
    }

    private readonly record struct ScalarBatchCommand(RedisKey Key, long Delta, long TtlMs);

    // Managed mode dispatches only these captured, validated commands, never caller memory again.
    // Legacy mode does not allocate a staging buffer or inspect the keys a second time.
    private ScalarBatchCommand[]? StageScalarBatch(ReadOnlyMemory<CounterUpdate> updates) {
        if(this._keyspace != RedisScalarKeyspace.ReserveGroupedPrefix) return null;
        ReadOnlySpan<CounterUpdate> span = updates.Span;
        var staged = new ScalarBatchCommand[span.Length];
        for(int i = 0; i < staged.Length; i++) {
            CounterUpdate update = span[i];
            staged[i] = new(this.ToScalarKey(update.Key), update.Amount, update.Expiry.GetTtlMilliseconds());
        }
        return staged;
    }

    private static void QueueStagedBatch(IBatch batch, ScalarBatchCommand[] commands, Task<RedisResult>[] tasks) {
        for(int i = 0; i < commands.Length; i++) {
            ScalarBatchCommand command = commands[i];
            tasks[i] = batch.ScriptEvaluateAsync(DistributedCounterRedisLuaScripts.IncrementWithExpire,
                [command.Key], [command.Delta, command.TtlMs]);
        }
    }

    /// <summary>
    /// The database to send a command to — or, while the multiplexer has no connection, a
    /// <see cref="RedisConnectionException"/> at once.
    /// </summary>
    /// <remarks>
    /// StackExchange.Redis queues a command issued while disconnected and fails it only when the backlog timeout expires
    /// (5 s by default). Counters guard claims, circuits, pacing and frequency caps, whose callers each have a fail-open or
    /// fail-closed rule for an unavailable store; waiting out the timeout on every call first turns a Redis outage into a
    /// stall on everything they protect. A command issued while connected is unaffected, and a connection that drops
    /// mid-command still ends in StackExchange.Redis' own timeout.
    /// </remarks>
    private IDatabase Db {
        get {
            if(!this._redis.IsConnected) {
                throw new RedisConnectionException(
                    ConnectionFailureType.UnableToConnect,
                    "Redis is not connected; the counter operation was not attempted rather than waiting for a connection.");
            }

            return this._redis.GetDatabase(this._dbIndex ?? -1);
        }
    }

    /// <inheritdoc/>
    public async ValueTask<CounterValue> AtomicIncrementAsync(
        CounterKey key,
        long amount,
        CounterExpiry expiry,
        CancellationToken cancellationToken = default) {

        cancellationToken.ThrowIfCancellationRequested();

        if(!expiry.Value.HasValue) {
            long result = await this.Db.StringIncrementAsync(this.ToScalarKey(key), amount).ConfigureAwait(false);
            return new CounterValue(result);
        }

        TimeSpan ttl = expiry.Value.Value;

        RedisKey[] keys = [this.ToScalarKey(key)];
        RedisValue[] values = [amount, (long)ttl.TotalMilliseconds];

        RedisResult resultLua = await this.Db.ScriptEvaluateAsync(
            DistributedCounterRedisLuaScripts.IncrementWithExpire,
            keys,
            values
        ).ConfigureAwait(false);

        return new CounterValue((long)resultLua);
    }

    /// <inheritdoc/>
    public async ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        long ttlMs = expiry.GetTtlMilliseconds();

        RedisKey[] keys = [this.ToScalarKey(key)];
        RedisValue[] values = [amount, limit, ttlMs];

        RedisResult result = await this.Db.ScriptEvaluateAsync(
            DistributedCounterRedisLuaScripts.IncrementIfLessThan,
            keys,
            values
        ).ConfigureAwait(false);

        return ParseLimitResult(result, limit);
    }

    /// <inheritdoc/>
    public async ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minLimit, CounterExpiry expiry, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        long ttlMs = expiry.GetTtlMilliseconds();

        RedisKey[] keys = [this.ToScalarKey(key)];
        RedisValue[] values = [amount, minLimit, ttlMs];

        RedisResult result = await this.Db.ScriptEvaluateAsync(
            DistributedCounterRedisLuaScripts.DecrementIfGreaterThan,
            keys,
            values
        ).ConfigureAwait(false);

        return ParseLimitResult(result, minLimit, isDecrement: true);
    }

    /// <inheritdoc/>
    public async ValueTask<bool> TryCompareExchangeAsync(
        CounterKey key,
        CounterValue expectedValue,
        CounterValue newValue,
        CounterExpiry expiry,
        CancellationToken cancellationToken) {

        cancellationToken.ThrowIfCancellationRequested();

        long ttlMs = expiry.GetTtlMilliseconds();
        RedisKey[] keys = [this.ToScalarKey(key)];
        RedisValue[] values = [expectedValue.Value, newValue.Value, ttlMs];

        RedisResult result = await this.Db.ScriptEvaluateAsync(
            DistributedCounterRedisLuaScripts.CompareExchangeWithExpire,
            keys,
            values
        ).ConfigureAwait(false);

        if(result.IsNull) return false;

        RedisResult[] parts = (RedisResult[])result!;
        return (long)parts[0] == 1;
    }

    /// <summary>
    /// Translates the raw Lua script result ({isAllowed, currentValue, pttl}) into a <see cref="CounterLimitResult"/>.
    /// </summary>
    private static CounterLimitResult ParseLimitResult(RedisResult result, long limitOrMin, bool isDecrement = false) {
        if(result.IsNull) {
            return new CounterLimitResult(IsAllowed: false, CurrentValue: 0, Remaining: 0, Ttl: null);
        }

        RedisResult[] parts = (RedisResult[])result!;
        bool isAllowed = (long)parts[0] == 1;
        long val = (long)parts[1];
        TimeSpan? ttl = ParsePttl((long)parts[2]);

        if(!isAllowed) {
            return new CounterLimitResult(IsAllowed: false, CurrentValue: val, Remaining: 0, Ttl: ttl);
        }

        long remaining = long.CreateSaturating(isDecrement ? (Int128)val - limitOrMin : (Int128)limitOrMin - val);
        return new CounterLimitResult(IsAllowed: true, CurrentValue: val, Remaining: remaining, Ttl: ttl);
    }

    private static TimeSpan? ParsePttl(long pttlMs) {
        return pttlMs >= 0 ? TimeSpan.FromMilliseconds(pttlMs) : null;
    }

    /// <inheritdoc/>
    public async ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();

        RedisValue val = await this.Db.StringGetAsync(this.ToScalarKey(key)).ConfigureAwait(false);
        return val.ToCounter();
    }

    /// <inheritdoc/>
    public async ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();

        RedisKey[] keyArray = [.. keys.Select(this.ToScalarKey)];
        if(keyArray.Length == 0) return new Dictionary<CounterKey, CounterValue>();

        RedisValue[] values = await this.Db.StringGetAsync(keyArray).ConfigureAwait(false);
        Dictionary<CounterKey, CounterValue> result = new(keyArray.Length);

        int index = 0;
        foreach(CounterKey k in keys) {
            RedisValue val = values[index];
            result[k] = val.ToCounter();
            index++;
        }
        return result;
    }

    /// <inheritdoc/>
    public async ValueTask GetManyAsync(
        ReadOnlyMemory<CounterKey> keys,
        Memory<CounterValue> destination,
        CancellationToken cancellationToken = default) {

        cancellationToken.ThrowIfCancellationRequested();

        if(keys.IsEmpty) return;
        int count = keys.Length;
        RedisKey[] redisKeys = ArrayPool<RedisKey>.Shared.Rent(count);

        try {
            ReadOnlySpan<CounterKey> keysSpan = keys.Span;
            for(int i = 0; i < count; i++) {
                redisKeys[i] = this.ToScalarKey(keysSpan[i]);
            }

            RedisKey[] actualKeys = [.. redisKeys.Take(count)];
            RedisValue[] redisValues = await this.Db.StringGetAsync(actualKeys).ConfigureAwait(false);

            Span<CounterValue> destSpan = destination.Span;
            for(int i = 0; i < count; i++) {
                RedisValue val = redisValues[i];
                destSpan[i] = val.ToCounter();
            }
        }
        finally {
            ArrayPool<RedisKey>.Shared.Return(redisKeys);
        }
    }

    /// <inheritdoc/>
    public async ValueTask DeleteAsync(CounterKey key, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();

        await this.Db.KeyDeleteAsync(this.ToScalarKey(key)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask SetAsync(
        CounterKey key,
        CounterValue value,
        CounterExpiry expiry,
        CancellationToken cancellationToken = default) {

        cancellationToken.ThrowIfCancellationRequested();

        await this.Db.StringSetAsync(
            this.ToScalarKey(key),
            value.Value,
            expiry.Value,
            keepTtl: false).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> resultDestination, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();

        if(updates.IsEmpty) return;
        ScalarBatchCommand[]? staged = this.StageScalarBatch(updates);

        IBatch batch = this.Db.CreateBatch();
        Task<RedisResult>[] tasks = new Task<RedisResult>[updates.Length];
        if(staged is not null) {
            QueueStagedBatch(batch, staged, tasks);
        }
        else {
            ReadOnlySpan<CounterUpdate> span = updates.Span;
            for(int i = 0; i < span.Length; i++) {
                ref readonly CounterUpdate update = ref span[i];
                long ttlMs = update.Expiry.GetTtlMilliseconds();

                tasks[i] = batch.ScriptEvaluateAsync(
                    DistributedCounterRedisLuaScripts.IncrementWithExpire,
                    [update.Key.Value],
                    [update.Amount, ttlMs]
                );
            }
        }

        batch.Execute();
        await Task.WhenAll(tasks).ConfigureAwait(false);

        Span<long> destSpan = resultDestination.Span;
        for(int i = 0; i < tasks.Length; i++) {
            destSpan[i] = (long)tasks[i].Result;
        }
    }

    /// <inheritdoc/>
    public async ValueTask BatchIncrementWithOutcomesAsync(
        ReadOnlyMemory<CounterUpdate> updates, Memory<CounterBatchOutcome> outcomes, CancellationToken cancellationToken) {
        if(outcomes.Length < updates.Length) {
            throw new ArgumentException("One outcome slot is required for each update.", nameof(outcomes));
        }

        outcomes.Span[..updates.Length].Fill(new(CounterBatchOutcomeStatus.NotApplied, 0));
        cancellationToken.ThrowIfCancellationRequested();
        if(updates.IsEmpty) return;
        ScalarBatchCommand[]? staged = this.StageScalarBatch(updates);

        IBatch batch = this.Db.CreateBatch();
        Task<RedisResult>[] tasks = new Task<RedisResult>[updates.Length];
        if(staged is not null) {
            QueueStagedBatch(batch, staged, tasks);
        }
        else {
            for(int i = 0; i < tasks.Length; i++) {
                CounterUpdate update = updates.Span[i];
                tasks[i] = batch.ScriptEvaluateAsync(DistributedCounterRedisLuaScripts.IncrementWithExpire,
                    [update.Key.Value], [update.Amount, update.Expiry.GetTtlMilliseconds()]);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        // After dispatch begins a failed command or transport reply is not proof of non-application.
        outcomes.Span[..updates.Length].Clear();
        batch.Execute();
        try {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally {
            for(int i = 0; i < tasks.Length; i++) {
                if(tasks[i].IsCompletedSuccessfully) {
                    outcomes.Span[i] = new(CounterBatchOutcomeStatus.Applied, (long)tasks[i].Result);
                }
            }
        }
    }

    /// <inheritdoc/>
    public async ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();

        return await this.Db.KeyTimeToLiveAsync(this.ToScalarKey(key)).ConfigureAwait(false);
    }
}