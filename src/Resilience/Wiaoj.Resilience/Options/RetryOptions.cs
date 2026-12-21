using Wiaoj.Abstractions;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience;

/// <summary>
/// Configuration options for the retry resilience strategy.
/// </summary>
public sealed class RetryOptions : IDeepCloneable<RetryOptions>, IMergeable<RetryOptions> {
    /// <summary>The default maximum number of retry attempts (3).</summary>
    public const int DefaultMaxRetryAttempts = 3;

    /// <summary>The default base delay before retrying (1 second).</summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(1);

    /// <summary>The default upper bound on computed retry delays (30 seconds).</summary>
    public static readonly TimeSpan DefaultMaxDelay = TimeSpan.FromSeconds(30);

    /// <summary>The default delay progression strategy (<see cref="RetryBackoffType.Exponential"/>).</summary>
    public const RetryBackoffType DefaultBackoffType = RetryBackoffType.Exponential;

    /// <summary>The default jitter ratio (<see cref="Wiaoj.Extensions.Jitter.Medium"/>).</summary>
    public static readonly Percentage DefaultJitter = global::Wiaoj.Extensions.Jitter.Medium;

    private int _maxRetryAttempts = DefaultMaxRetryAttempts;
    private TimeSpan _delay = DefaultDelay;
    private TimeSpan _maxDelay = DefaultMaxDelay;
    private RetryBackoffType _backoffType = DefaultBackoffType;
    private Percentage _jitter = DefaultJitter;
    private bool _retryOnCircuitOpen;
    private Func<Exception, bool>? _shouldRetry;
    private Func<RetryAttemptContext, ValueTask>? _onRetry;

    private bool _hasMaxRetryAttempts;
    private bool _hasDelay;
    private bool _hasMaxDelay;
    private bool _hasBackoffType;
    private bool _hasJitter;
    private bool _hasRetryOnCircuitOpen;
    private bool _hasShouldRetry;
    private bool _hasOnRetry;
    private IRetryBudget? _budget;
    private bool _hasBudget;

    /// <summary>Gets or sets the maximum number of retry attempts after the initial execution fails. Default is 3.</summary>
    public int MaxRetryAttempts {
        get => this._maxRetryAttempts;
        set {
            this._maxRetryAttempts = value;
            this._hasMaxRetryAttempts = true;
        }
    }

    /// <summary>Gets or sets the base delay used when computing the wait interval between retries. Default is 1 second.</summary>
    public TimeSpan Delay {
        get => this._delay;
        set {
            this._delay = value;
            this._hasDelay = true;
        }
    }

    /// <summary>Gets or sets the maximum delay cap between retry attempts. Default is 30 seconds.</summary>
    public TimeSpan MaxDelay {
        get => this._maxDelay;
        set {
            this._maxDelay = value;
            this._hasMaxDelay = true;
        }
    }

    /// <summary>Gets or sets the backoff curve applied across consecutive retry attempts. Default is <see cref="RetryBackoffType.Exponential"/>.</summary>
    public RetryBackoffType BackoffType {
        get => this._backoffType;
        set {
            this._backoffType = value;
            this._hasBackoffType = true;
        }
    }

    /// <summary>
    /// Gets or sets the jitter ratio applied to computed delays to avoid synchronized retry storms.
    /// Set to <see cref="Percentage.Zero"/> to disable jitter. Default is <see cref="DefaultJitter"/>.
    /// </summary>
    public Percentage Jitter {
        get => this._jitter;
        set {
            this._jitter = value;
            this._hasJitter = true;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="CircuitBreakerOpenException"/> should be retried.
    /// Defaults to <see langword="false"/> so open circuits fail fast.
    /// </summary>
    public bool RetryOnCircuitOpen {
        get => this._retryOnCircuitOpen;
        set {
            this._retryOnCircuitOpen = value;
            this._hasRetryOnCircuitOpen = true;
        }
    }

    /// <summary>
    /// Gets or sets an optional predicate determining whether a thrown exception is transient and eligible for retry.
    /// When <see langword="null"/>, all non-argument, non-caller-cancelled exceptions are retried.
    /// </summary>
    public Func<Exception, bool>? ShouldRetry {
        get => this._shouldRetry;
        set {
            this._shouldRetry = value;
            this._hasShouldRetry = true;
        }
    }

    /// <summary>
    /// Gets or sets an optional asynchronous hook invoked for each retry candidate before its delay.
    /// </summary>
    /// <remarks>
    /// The hook describes a candidate, not an admitted attempt: it runs before retry-budget
    /// admission and may still run for a candidate the budget later denies. Attempt telemetry
    /// (the <c>retry.attempt</c> event and <c>retry.attempts</c> metric) is recorded only after
    /// admission.
    /// </remarks>
    public Func<RetryAttemptContext, ValueTask>? OnRetry {
        get => this._onRetry;
        set {
            this._onRetry = value;
            this._hasOnRetry = true;
        }
    }

    internal IRetryBudget? EffectiveBudget => this._budget;

    /// <summary>
    /// Uses the specified budget for extra attempts, replacing any inherited budget.
    /// The operation key is not automatically used as a budget key.
    /// </summary>
    /// <param name="budget">The reusable budget for the application-defined scope.</param>
    public void UseRetryBudget(IRetryBudget budget) {
        Preca.ThrowIfNull(budget);
        this._budget = budget;
        this._hasBudget = true;
    }

    /// <summary>Runs extra attempts without a budget, overriding any inherited budget.</summary>
    public void DisableRetryBudget() {
        this._budget = null;
        this._hasBudget = true;
    }

    /// <summary>
    /// Validates the configuration values.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any numeric, enum, or duration value is out of valid bounds.</exception>
    public void Validate() {
        Preca.ThrowIfLessThan(this._maxRetryAttempts, 0);
        Preca.ThrowIfNegative(this._delay);
        Preca.ThrowIfNegative(this._maxDelay);

        if(this._maxDelay < this._delay) {
            throw new ArgumentOutOfRangeException(nameof(this.MaxDelay), "Max delay must be greater than or equal to base delay.");
        }

        if(!Enum.IsDefined(this._backoffType)) {
            throw new ArgumentOutOfRangeException(nameof(this.BackoffType), "Backoff type is not a valid RetryBackoffType value.");
        }
    }

    /// <inheritdoc/>
    public RetryOptions DeepClone() {
        return new RetryOptions {
            _maxRetryAttempts = this._maxRetryAttempts,
            _delay = this._delay,
            _maxDelay = this._maxDelay,
            _backoffType = this._backoffType,
            _jitter = this._jitter,
            _retryOnCircuitOpen = this._retryOnCircuitOpen,
            _shouldRetry = this._shouldRetry,
            _onRetry = this._onRetry,
            _budget = this._budget,
            _hasMaxRetryAttempts = this._hasMaxRetryAttempts,
            _hasDelay = this._hasDelay,
            _hasMaxDelay = this._hasMaxDelay,
            _hasBackoffType = this._hasBackoffType,
            _hasJitter = this._hasJitter,
            _hasRetryOnCircuitOpen = this._hasRetryOnCircuitOpen,
            _hasShouldRetry = this._hasShouldRetry,
            _hasOnRetry = this._hasOnRetry,
            _hasBudget = this._hasBudget
        };
    }

    /// <inheritdoc/>
    public RetryOptions Merge(RetryOptions? other) {
        RetryOptions clone = this.DeepClone();
        if(other is null) {
            return clone;
        }

        if(other._hasMaxRetryAttempts) clone.MaxRetryAttempts = other._maxRetryAttempts;
        if(other._hasDelay) clone.Delay = other._delay;
        if(other._hasMaxDelay) clone.MaxDelay = other._maxDelay;
        if(other._hasBackoffType) clone.BackoffType = other._backoffType;
        if(other._hasJitter) clone.Jitter = other._jitter;
        if(other._hasRetryOnCircuitOpen) clone.RetryOnCircuitOpen = other._retryOnCircuitOpen;
        if(other._hasShouldRetry) clone.ShouldRetry = other._shouldRetry;
        if(other._hasOnRetry) clone.OnRetry = other._onRetry;
        if(other._hasBudget) {
            clone._budget = other._budget;
            clone._hasBudget = true;
        }

        clone.Validate();
        return clone;
    }
}