using StackExchange.Redis;

namespace Wiaoj.RateLimiting.StackExchangeRedis;

internal sealed class RedisTokenBucketRateLimiter(IDatabase database, string scope, string policy, int capacity, long periodMs)
    : IRateLimitAlgorithm {
    private static readonly RateLimitDecision Unconfirmed = RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable);

    public async ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();
        RedisKey stateKey = RedisTokenBucketKey.Create(scope, policy, key);
        if(cost > capacity)
            return RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity);

        cancellationToken.ThrowIfCancellationRequested();
        Task<RedisResult> dispatch;
        try {
            dispatch = database.ScriptEvaluateAsync(RedisTokenBucketScript.Provider, [stateKey], [capacity, periodMs, cost],
                flags: CommandFlags.DemandMaster | CommandFlags.NoRedirect | CommandFlags.NoScriptCache);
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
            _ = dispatch.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return Unconfirmed;
        }
        catch(Exception error) when(error is RedisException or RedisTimeoutException or InvalidCastException or FormatException or OverflowException) {
            return Unconfirmed;
        }
    }
}
