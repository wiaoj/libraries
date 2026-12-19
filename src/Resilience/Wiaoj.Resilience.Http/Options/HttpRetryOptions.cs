using System.Net;
using Wiaoj.Abstractions;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience.Http;

/// <summary>
/// Configuration options for HTTP request retry handling inside an <see cref="HttpClient"/> resilience pipeline.
/// </summary>
public sealed class HttpRetryOptions : IDeepCloneable<HttpRetryOptions>, IMergeable<HttpRetryOptions> {
    /// <summary>The default maximum number of retry attempts (3).</summary>
    public const int DefaultMaxRetryAttempts = RetryOptions.DefaultMaxRetryAttempts;

    /// <summary>The default base delay before retrying (1 second).</summary>
    public static readonly TimeSpan DefaultDelay = RetryOptions.DefaultDelay;

    /// <summary>The default upper bound on computed retry delays (30 seconds).</summary>
    public static readonly TimeSpan DefaultMaxDelay = RetryOptions.DefaultMaxDelay;

    /// <summary>The default jitter ratio (<see cref="RetryOptions.DefaultJitter"/>).</summary>
    public static readonly Percentage DefaultJitter = RetryOptions.DefaultJitter;

    /// <summary>The default maximum buffered request body size in bytes (10 MiB).</summary>
    public const long DefaultMaxBufferSize = 10 * 1024 * 1024;

    private int _maxRetryAttempts = DefaultMaxRetryAttempts;
    private TimeSpan _delay = DefaultDelay;
    private TimeSpan _maxDelay = DefaultMaxDelay;
    private RetryBackoffType _backoffType = RetryOptions.DefaultBackoffType;
    private Percentage _jitter = DefaultJitter;
    private bool _retryOnCircuitOpen;
    private bool _respectRetryAfterHeader = true;
    private bool _bufferRequestContent;
    private long _maxBufferSize = DefaultMaxBufferSize;
    private Func<HttpRequestMessage, bool>? _shouldRetryRequest;
    private Func<Exception, bool>? _shouldRetryException;
    private Func<HttpResponseMessage, bool>? _shouldRetryResponse;
    private Func<HttpRetryAttemptContext, ValueTask>? _onRetry;

    private bool _hasMaxRetryAttempts;
    private bool _hasDelay;
    private bool _hasMaxDelay;
    private bool _hasBackoffType;
    private bool _hasJitter;
    private bool _hasRetryOnCircuitOpen;
    private bool _hasRespectRetryAfterHeader;
    private bool _hasBufferRequestContent;
    private bool _hasMaxBufferSize;
    private bool _hasShouldRetryRequest;
    private bool _hasShouldRetryException;
    private bool _hasShouldRetryResponse;
    private bool _hasOnRetry;
    private IRetryBudget? _budget;
    private bool _hasBudget;

    /// <summary>Gets or sets the maximum number of retry attempts after the initial request fails. Default is 3.</summary>
    public int MaxRetryAttempts {
        get => this._maxRetryAttempts;
        set { this._maxRetryAttempts = value; this._hasMaxRetryAttempts = true; }
    }

    /// <summary>Gets or sets the base delay used when computing the wait interval between retries. Default is 1 second.</summary>
    public TimeSpan Delay {
        get => this._delay;
        set { this._delay = value; this._hasDelay = true; }
    }

    /// <summary>Gets or sets the maximum delay cap between retry attempts. Default is 30 seconds.</summary>
    public TimeSpan MaxDelay {
        get => this._maxDelay;
        set { this._maxDelay = value; this._hasMaxDelay = true; }
    }

    /// <summary>Gets or sets the backoff curve applied across consecutive retry attempts. Default is <see cref="RetryBackoffType.Exponential"/>.</summary>
    public RetryBackoffType BackoffType {
        get => this._backoffType;
        set { this._backoffType = value; this._hasBackoffType = true; }
    }

    /// <summary>
    /// Gets or sets the jitter ratio applied to computed delays to avoid synchronized retry storms.
    /// Set to <see cref="Percentage.Zero"/> to disable jitter. Default is <see cref="DefaultJitter"/>.
    /// </summary>
    public Percentage Jitter {
        get => this._jitter;
        set { this._jitter = value; this._hasJitter = true; }
    }

    /// <summary>Gets or sets a value indicating whether <see cref="CircuitBreakerOpenException"/> should be retried. Default is <see langword="false"/>.</summary>
    public bool RetryOnCircuitOpen {
        get => this._retryOnCircuitOpen;
        set { this._retryOnCircuitOpen = value; this._hasRetryOnCircuitOpen = true; }
    }

    /// <summary>Gets or sets a value indicating whether the HTTP <c>Retry-After</c> response header is honored (requests are not retried if the server delay exceeds <see cref="MaxDelay"/>). Default is <see langword="true"/>.</summary>
    public bool RespectRetryAfterHeader {
        get => this._respectRetryAfterHeader;
        set { this._respectRetryAfterHeader = value; this._hasRespectRetryAfterHeader = true; }
    }

    /// <summary>
    /// Gets or sets a value indicating whether non-repeatable HTTP payloads (such as <see cref="StreamContent"/> or <see cref="MultipartContent"/>)
    /// should be buffered in memory before sending so they can be safely retried. Defaults to <see langword="false"/>.
    /// </summary>
    public bool BufferRequestContent {
        get => this._bufferRequestContent;
        set { this._bufferRequestContent = value; this._hasBufferRequestContent = true; }
    }

    /// <summary>
    /// Gets or sets the maximum allowed byte length when buffering non-repeatable request payloads via <see cref="BufferRequestContent"/>.
    /// Default is 10 MiB.
    /// </summary>
    public long MaxBufferSize {
        get => this._maxBufferSize;
        set { this._maxBufferSize = value; this._hasMaxBufferSize = true; }
    }

    /// <summary>
    /// Gets or sets an optional predicate determining whether a request is eligible for retries.
    /// When <see langword="null"/>, only GET, HEAD and OPTIONS are eligible. Set a predicate to explicitly opt other requests into retries.
    /// </summary>
    public Func<HttpRequestMessage, bool>? ShouldRetryRequest {
        get => this._shouldRetryRequest;
        set { this._shouldRetryRequest = value; this._hasShouldRetryRequest = true; }
    }

    /// <summary>
    /// Gets or sets an optional predicate determining whether a thrown exception is transient.
    /// When <see langword="null"/>, <see cref="HttpRequestException"/>, <see cref="TimeoutException"/>, and non-caller <see cref="OperationCanceledException"/> are retried.
    /// </summary>
    public Func<Exception, bool>? ShouldRetryException {
        get => this._shouldRetryException;
        set { this._shouldRetryException = value; this._hasShouldRetryException = true; }
    }

    /// <summary>
    /// Gets or sets an optional predicate determining whether an HTTP response is transient.
    /// When <see langword="null"/>, <c>408</c>, <c>429</c>, and <c>5xx</c> responses are retried.
    /// </summary>
    public Func<HttpResponseMessage, bool>? ShouldRetryResponse {
        get => this._shouldRetryResponse;
        set { this._shouldRetryResponse = value; this._hasShouldRetryResponse = true; }
    }

    /// <summary>Gets or sets an optional asynchronous hook invoked before awaiting the delay for each candidate retry. A configured budget may subsequently deny it.</summary>
    public Func<HttpRetryAttemptContext, ValueTask>? OnRetry {
        get => this._onRetry;
        set { this._onRetry = value; this._hasOnRetry = true; }
    }

    /// <summary>
    /// Configures <see cref="ShouldRetryRequest"/> to allow only <c>GET</c>, <c>HEAD</c>, and <c>OPTIONS</c>,
    /// composing with any previously configured predicate.
    /// </summary>
    public HttpRetryOptions DisableForUnsafeHttpMethods() {
        Func<HttpRequestMessage, bool>? existing = this._shouldRetryRequest;
        this.ShouldRetryRequest = existing is null
            ? IsDefaultRetryMethod
            : request => existing(request) && IsDefaultRetryMethod(request);
        return this;
    }

    internal IRetryBudget? EffectiveBudget => this._budget;

    /// <summary>
    /// Uses a reusable, caller-scoped budget for extra attempts, replacing any inherited budget.
    /// The HTTP client name and request URI do not implicitly select a budget.
    /// </summary>
    public void UseRetryBudget(IRetryBudget budget) {
        Preca.ThrowIfNull(budget);
        this._budget = budget;
        this._hasBudget = true;
    }

    /// <summary>Runs extra attempts without a budget, overriding an inherited budget.</summary>
    public void DisableRetryBudget() {
        this._budget = null;
        this._hasBudget = true;
    }

    internal static bool IsDefaultRetryMethod(HttpRequestMessage request) {
        return request.Method == HttpMethod.Get
            || request.Method == HttpMethod.Head
            || request.Method == HttpMethod.Options;
    }

    /// <summary>
    /// Determines whether an HTTP response represents a transient failure under the default rules (<c>408</c>, <c>429</c>, or <c>5xx</c>).
    /// </summary>
    public static bool IsDefaultTransientResponse(HttpResponseMessage response) {
        Preca.ThrowIfNull(response);

        return (int)response.StatusCode >= 500
            || response.StatusCode == HttpStatusCode.RequestTimeout
            || response.StatusCode == HttpStatusCode.TooManyRequests;
    }

    /// <summary>
    /// Determines whether an exception represents a transient failure under the default rules.
    /// </summary>
    public static bool IsDefaultTransientException(Exception exception) {
        Preca.ThrowIfNull(exception);

        return exception is HttpRequestException or TimeoutException or OperationCanceledException;
    }

    /// <summary>
    /// Validates the configuration values.
    /// </summary>
    public void Validate() {
        Preca.ThrowIfLessThan(this._maxRetryAttempts, 0);
        Preca.ThrowIfNegative(this._delay);
        Preca.ThrowIfNegative(this._maxDelay);
        Preca.ThrowIfNegativeOrZero(this._maxBufferSize);

        if(this._maxDelay < this._delay) {
            throw new ArgumentOutOfRangeException(nameof(this.MaxDelay), "Max delay must be greater than or equal to base delay.");
        }

        if(!Enum.IsDefined(this._backoffType)) {
            throw new ArgumentOutOfRangeException(nameof(this.BackoffType), "Backoff type is not a valid RetryBackoffType value.");
        }
    }

    /// <inheritdoc/>
    public HttpRetryOptions DeepClone() {
        return new HttpRetryOptions {
            _maxRetryAttempts = this._maxRetryAttempts,
            _delay = this._delay,
            _maxDelay = this._maxDelay,
            _backoffType = this._backoffType,
            _jitter = this._jitter,
            _retryOnCircuitOpen = this._retryOnCircuitOpen,
            _respectRetryAfterHeader = this._respectRetryAfterHeader,
            _bufferRequestContent = this._bufferRequestContent,
            _maxBufferSize = this._maxBufferSize,
            _shouldRetryRequest = this._shouldRetryRequest,
            _shouldRetryException = this._shouldRetryException,
            _shouldRetryResponse = this._shouldRetryResponse,
            _onRetry = this._onRetry,
            _hasMaxRetryAttempts = this._hasMaxRetryAttempts,
            _hasDelay = this._hasDelay,
            _hasMaxDelay = this._hasMaxDelay,
            _hasBackoffType = this._hasBackoffType,
            _hasJitter = this._hasJitter,
            _hasRetryOnCircuitOpen = this._hasRetryOnCircuitOpen,
            _hasRespectRetryAfterHeader = this._hasRespectRetryAfterHeader,
            _hasBufferRequestContent = this._hasBufferRequestContent,
            _hasMaxBufferSize = this._hasMaxBufferSize,
            _hasShouldRetryRequest = this._hasShouldRetryRequest,
            _hasShouldRetryException = this._hasShouldRetryException,
            _hasShouldRetryResponse = this._hasShouldRetryResponse,
            _hasOnRetry = this._hasOnRetry,
            _budget = this._budget,
            _hasBudget = this._hasBudget
        };
    }

    /// <inheritdoc/>
    public HttpRetryOptions Merge(HttpRetryOptions? other) {
        HttpRetryOptions clone = this.DeepClone();
        if(other is null) {
            return clone;
        }

        if(other._hasMaxRetryAttempts) clone.MaxRetryAttempts = other._maxRetryAttempts;
        if(other._hasDelay) clone.Delay = other._delay;
        if(other._hasMaxDelay) clone.MaxDelay = other._maxDelay;
        if(other._hasBackoffType) clone.BackoffType = other._backoffType;
        if(other._hasJitter) clone.Jitter = other._jitter;
        if(other._hasRetryOnCircuitOpen) clone.RetryOnCircuitOpen = other._retryOnCircuitOpen;
        if(other._hasRespectRetryAfterHeader) clone.RespectRetryAfterHeader = other._respectRetryAfterHeader;
        if(other._hasBufferRequestContent) clone.BufferRequestContent = other._bufferRequestContent;
        if(other._hasMaxBufferSize) clone.MaxBufferSize = other._maxBufferSize;
        if(other._hasShouldRetryRequest) clone.ShouldRetryRequest = other._shouldRetryRequest;
        if(other._hasShouldRetryException) clone.ShouldRetryException = other._shouldRetryException;
        if(other._hasShouldRetryResponse) clone.ShouldRetryResponse = other._shouldRetryResponse;
        if(other._hasOnRetry) clone.OnRetry = other._onRetry;
        if(other._hasBudget) {
            clone._budget = other._budget;
            clone._hasBudget = true;
        }

        clone.Validate();
        return clone;
    }
}