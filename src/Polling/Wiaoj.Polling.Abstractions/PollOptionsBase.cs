using Wiaoj.Extensions;

namespace Wiaoj.Polling;

public abstract class PollOptionsBase {
    /// <summary>When set, the poller only runs on the instance holding leadership for this key.</summary>
    public string? LeaderKey { get; set; }

    public TimeSpan LeaderTtl { get; set; } = 15.Seconds();

    /// <summary>Retry interval used by non-leader instances when attempting to acquire leadership.</summary>
    public TimeSpan FollowerRetry { get; set; } = 5.Seconds();

    public TimeSpan InitialDelay { get; set; } = TimeSpan.Zero;

    public TimeSpan ErrorBackoff { get; set; } = 5.Seconds();

    /// <summary>Maximum backoff applied on consecutive errors.</summary>
    public TimeSpan MaxErrorBackoff { get; set; } = 30.Seconds();

    /// <summary>Maximum duration to wait for in-flight work to finish during shutdown.</summary>
    public TimeSpan ShutdownGracePeriod { get; set; } = 10.Seconds();

    /// <summary>Random jitter factor in the [0, 1] range applied to wait intervals.</summary>
    public double Jitter { get; set; } = Wiaoj.Extensions.Jitter.Medium;

    public void Leader(string key, TimeSpan? ttl = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        LeaderKey = key;
        if(ttl is { } t) LeaderTtl = t;
    }

    internal virtual void Validate(string name) {
        if(string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Poller name cannot be null or whitespace.", nameof(name));
        if(LeaderKey is not null) {
            if(string.IsNullOrWhiteSpace(LeaderKey))
                throw new InvalidOperationException($"'{name}': LeaderKey cannot be whitespace.");
            if(LeaderTtl < TimeSpan.FromMilliseconds(3))
                throw new InvalidOperationException($"'{name}': LeaderTtl must be at least 3 ms.");
        }
        if(FollowerRetry <= TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': FollowerRetry must be greater than zero.");
        if(InitialDelay < TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': InitialDelay cannot be negative.");
        if(ErrorBackoff <= TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': ErrorBackoff must be greater than zero.");
        if(MaxErrorBackoff < ErrorBackoff)
            throw new InvalidOperationException($"'{name}': MaxErrorBackoff cannot be less than ErrorBackoff.");
        if(ShutdownGracePeriod != Timeout.InfiniteTimeSpan && ShutdownGracePeriod < TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': ShutdownGracePeriod cannot be negative.");
        if(!double.IsFinite(Jitter) || Jitter < 0d || Jitter > 1d)
            throw new InvalidOperationException($"'{name}': Jitter must be a finite number between 0 and 1.");
    }
}
