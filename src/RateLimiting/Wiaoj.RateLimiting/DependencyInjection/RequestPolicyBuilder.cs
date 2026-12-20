using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal sealed class RequestPolicyBuilder<TRequest>(int depth = 0) : IRequestPolicyBuilder<TRequest> where TRequest : notnull {
    private readonly List<(IPartitionSelector<TRequest>? Select, Func<TRequest, bool>? Condition, RequestPolicyBuilder<TRequest> Child)> _children = [];
    private ConcurrencySettings? _limit;
    private WindowSettings? _window;
    private BucketSettings? _bucket;
    private string? _policy;
    private FailureSettings? _failure;
    private bool _sealed;

    public IRequestPolicyBuilder<TRequest> MaxConcurrency(int permits, int maxActiveKeys = 4096) {
        EnsureMutable();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(permits);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxActiveKeys);
        if(this._limit is not null) throw new InvalidOperationException("Only one concurrency limit is allowed per scope.");
        this._limit = new(permits, depth == 0 ? 1 : maxActiveKeys);
        return this;
    }

    public IRequestPolicyBuilder<TRequest> UsePolicy(string policyName) {
        EnsureQuotaAvailable();
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        this._policy = policyName;
        return this;
    }

    public IRequestPolicyBuilder<TRequest> UseFixedWindow(int limit, TimeSpan window) =>
        SetWindow(limit, window, sliding: false);

    public IRequestPolicyBuilder<TRequest> UseSlidingWindow(int limit, TimeSpan window) =>
        SetWindow(limit, window, sliding: true);

    private IRequestPolicyBuilder<TRequest> SetWindow(int limit, TimeSpan window, bool sliding) {
        EnsureQuotaAvailable();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        this._window = new(limit, window, sliding);
        return this;
    }

    public IRequestPolicyBuilder<TRequest> UseTokenBucket(int capacity, TimeSpan window, int maxKeys = 4096) {
        EnsureQuotaAvailable();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxKeys);
        this._bucket = new(capacity, window, depth == 0 ? 1 : maxKeys);
        return this;
    }

    public IRequestPolicyBuilder<TRequest> OnStoreFailure(StoreFailureBehavior behavior, Predicate<Exception> isStoreFailure) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(isStoreFailure);
        if(!Enum.IsDefined(behavior)) throw new ArgumentOutOfRangeException(nameof(behavior));
        if(this._failure is not null) throw new InvalidOperationException("Only one failure behavior is allowed per scope.");
        this._failure = new(behavior, isStoreFailure);
        return this;
    }

    public IRequestPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector) {
        ArgumentNullException.ThrowIfNull(selector);
        PartitionKey.ValidateType(typeof(TKey));
        return AddChild(PartitionKey.Selector(selector), null);
    }

    public IRequestPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector, Action<IRequestPolicyBuilder<TRequest>> configure) {
        ArgumentNullException.ThrowIfNull(configure);
        configure(PartitionBy(selector));
        return this;
    }

    public IRequestPolicyBuilder<TRequest> When(Func<TRequest, bool> predicate, Action<IRequestPolicyBuilder<TRequest>> configure) {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(configure);
        configure(AddChild(null, predicate));
        return this;
    }

    private RequestPolicyBuilder<TRequest> AddChild(IPartitionSelector<TRequest>? select, Func<TRequest, bool>? condition) {
        EnsureMutable();
        if(depth >= 8) throw new InvalidOperationException("At most eight partition or condition levels are supported.");
        RequestPolicyBuilder<TRequest> child = new(depth + 1);
        this._children.Add((select, condition, child));
        return child;
    }

    private void EnsureMutable() {
        if(this._sealed) throw new InvalidOperationException("The policy is already configured.");
    }

    private void EnsureQuotaAvailable() {
        EnsureMutable();
        if(this._policy is not null || this._window is not null || this._bucket is not null) throw new InvalidOperationException("Only one time quota is allowed per scope.");
    }

    internal PartitionRule<TRequest, AdmissionSettings>[] Compile() {
        List<PartitionRule<TRequest, AdmissionSettings>> rules = [];
        Flatten(rules, -1, null, null);
        return [.. rules];
    }

    private void Flatten(List<PartitionRule<TRequest, AdmissionSettings>> rules, int parent,
        IPartitionSelector<TRequest>? select, Func<TRequest, bool>? condition) {
        if(rules.Count >= 64) throw new InvalidOperationException("At most 64 scopes including the root are supported.");
        if(this._failure is not null && this._policy is null && this._window is null) throw new InvalidOperationException("OnStoreFailure requires a named policy or a counter window in the same scope.");
        if(this._children.Count == 0 && this._limit is null && this._bucket is null && this._policy is null && this._window is null) {
            throw new InvalidOperationException("Every leaf requires a limit or quota.");
        }
        this._sealed = true;
        int index = rules.Count;
        rules.Add(new(parent, select, new(this._limit, this._policy, this._bucket, this._window, this._failure), condition));
        foreach(var child in this._children) child.Child.Flatten(rules, index, child.Select, child.Condition);
        if(condition is not null) rules[index] = rules[index] with { SubtreeEnd = rules.Count };
    }
}
