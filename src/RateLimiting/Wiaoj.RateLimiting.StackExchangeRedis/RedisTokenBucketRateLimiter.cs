using StackExchange.Redis;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting.StackExchangeRedis;

internal sealed class RedisTokenBucketRateLimiter(IDatabase database, string scope, string policy, int capacity, long periodMs)
    : IRateLimitAlgorithm, IRateLimitHeadroom {
    private const CommandFlags DispatchFlags = CommandFlags.DemandMaster | CommandFlags.NoRedirect | CommandFlags.NoScriptCache;
    private static readonly RateLimitDecision Unconfirmed = RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable);

    public async ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();
        RedisKey stateKey = RedisTokenBucketKey.Create(scope, policy, key);
        if(cost > capacity)
            return RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity);

        cancellationToken.ThrowIfCancellationRequested();
        Task<RedisResult> dispatch;
        try {
            dispatch = database.ScriptEvaluateAsync(RedisTokenBucketScript.Provider, [stateKey], [capacity, periodMs, cost],
                flags: DispatchFlags);
        }
        catch(Exception error) when(error is RedisException or RedisTimeoutException) {
            return Unconfirmed;
        }

        try {
            RedisResult result = await dispatch.WaitAsync(cancellationToken).ConfigureAwait(false);
            RedisResult[]? reply = (RedisResult[]?)result;
            if(reply is null || reply.Length == 0) return Unconfirmed;
            string? outcome = (string?)reply[0];
            if(outcome == "allowed" && reply.Length == 4) {
                long credit = (long)reply[1];
                return credit >= 0 && credit <= (capacity - cost) * periodMs
                    ? RateLimitDecision.Allowed(credit / periodMs)
                    : Unconfirmed;
            }
            if(outcome == "denied" && reply.Length == 2) {
                long retryMs = (long)reply[1];
                if(retryMs > 0 && retryMs <= periodMs + RedisTokenBucketScript.MaxBackstepMilliseconds)
                    return RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromMilliseconds(retryMs));
            }
            return Unconfirmed; // Malformed policy/state, excessive rollback, or unknown outcome.
        }
        catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            // The physical command still belongs to Redis. Observe a late fault; never send it again.
            ObserveFault(dispatch);
            return Unconfirmed;
        }
        catch(Exception error) when(error is RedisException or RedisTimeoutException or InvalidCastException or FormatException or OverflowException) {
            return Unconfirmed;
        }
    }

    public async ValueTask<RateLimitHeadroom> PeekAsync(string key, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        RedisKey stateKey = RedisTokenBucketKey.Create(scope, policy, key);
        cancellationToken.ThrowIfCancellationRequested();
        // StackExchange.Redis 2.10.14's typed script writer emits EVAL/EVALSHA even for a read-only message.
        // Send EVAL_RO explicitly. Keeping the boxed RedisKey gives the client its real slot for routing.
        Task<RedisResult> read = database.ExecuteAsync("EVAL_RO",
            [RedisTokenBucketScript.Headroom, 1, (object)stateKey, capacity, periodMs],
            CommandFlags.DemandMaster | CommandFlags.NoRedirect);
        try {
            var reply = (RedisResult[]?)await read.WaitAsync(cancellationToken).ConfigureAwait(false);
            if(reply is { Length: 3 } && (string?)reply[0] == "headroom") {
                long credit = (long)reply[1];
                long resetMs = (long)reply[2];
                long full = capacity * periodMs;
                if(credit >= 0 && credit <= full && resetMs >= 0 &&
                   resetMs <= periodMs + RedisTokenBucketScript.MaxBackstepMilliseconds && (resetMs == 0) == (credit == full))
                    return RateLimitHeadroom.Of(capacity, credit / periodMs, TimeSpan.FromMilliseconds(resetMs));
            }
            throw UnknownHeadroom();
        }
        catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            // A canceled read does not need allowance reconciliation; observe any late transport fault.
            ObserveFault(read);
            throw;
        }
        catch(Exception error) when(error is InvalidCastException or FormatException or OverflowException) {
            throw UnknownHeadroom();
        }
    }

    private static InvalidOperationException UnknownHeadroom() =>
        new("Redis token bucket headroom could not be verified.");

    private static void ObserveFault(Task pending) {
        _ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

}
