using Wiaoj.Extensions;

namespace Wiaoj.Polling;

public sealed class PollOptions : PollOptionsBase {
    /// <summary>Delay after a <see cref="PollKind.Active"/> result.</summary>
    public TimeSpan ActiveInterval { get; set; } = 2.Seconds();

    /// <summary>Initial delay for <see cref="PollKind.Idle"/> exponential backoff.</summary>
    public TimeSpan IdleMin { get; set; } = 1.Seconds();

    /// <summary>Upper bound for all sleep intervals (caps idle backoff and <see cref="PollKind.At"/> hints).</summary>
    public TimeSpan MaxSleep { get; set; } = 30.Seconds();

    /// <summary>
    /// When <c>true</c> (default), an active <see cref="IPoller.PollAsync"/> tick is cancelled immediately on shutdown.
    /// When <c>false</c>, waits up to <see cref="PollOptionsBase.ShutdownGracePeriod"/> before cancelling.
    /// </summary>
    public bool CancelActiveTickOnShutdown { get; set; } = true;

    internal override void Validate(string name) {
        base.Validate(name);
        if(ActiveInterval <= TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': ActiveInterval must be greater than zero.");
        if(IdleMin <= TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': IdleMin must be greater than zero.");
        if(MaxSleep < IdleMin)
            throw new InvalidOperationException($"'{name}': MaxSleep cannot be less than IdleMin.");
    }
}
