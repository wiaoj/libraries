using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public sealed class PassiveHealthOptions {
    public int FailureThreshold {
        get;
        init {
            Preca.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 3;

    /// <summary>Failure streaks expire after this gap without another failure.</summary>
    public TimeSpan FailureWindow {
        get;
        init {
            Preca.ThrowIfLessThanOrEqualTo(value.Ticks, 0L, nameof(FailureWindow));
            field = value;
        }
    } = TimeSpan.FromSeconds(30);

    public TimeSpan Cooldown {
        get;
        init {
            Preca.ThrowIfLessThanOrEqualTo(value.Ticks, 0L, nameof(Cooldown));
            field = value;
        }
    } = TimeSpan.FromSeconds(30);
}
