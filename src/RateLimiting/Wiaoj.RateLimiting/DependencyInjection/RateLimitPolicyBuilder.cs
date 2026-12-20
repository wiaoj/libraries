using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal sealed class RateLimitPolicyBuilder : IRateLimitPolicyBuilder, INonComposableRateLimitPolicyBuilder {
    private Func<IServiceProvider, IRateLimitAlgorithm>? _algorithmFactory;
    private readonly bool _topLevelNamed;
    internal bool RequiresNonComposablePolicy { get; private set; }
    private readonly List<Func<IServiceProvider, IRateLimitAlgorithm, IRateLimitAlgorithm>> _decorators = [];

    public IServiceCollection Services { get; }
    public string PolicyName { get; }
    internal bool RequiresCounterFactory { get; private set; }

    public RateLimitPolicyBuilder(IServiceCollection services, string policyName, bool topLevelNamed = false) {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        this.Services = services;
        this.PolicyName = policyName;
        this._topLevelNamed = topLevelNamed;
    }

    public IRateLimitPolicyBuilder UseAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory) {
        Preca.ThrowIfNull(factory);
        this.RequiresCounterFactory = false;
        this.RequiresNonComposablePolicy = false;
        this._algorithmFactory = factory;
        return this;
    }

    public IRateLimitPolicyBuilder UseNonComposableAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory) {
        if(!this._topLevelNamed)
            throw new InvalidOperationException("A non-composable algorithm requires a top-level named policy.");
        this.UseAlgorithm(factory);
        this.RequiresNonComposablePolicy = true;
        return this;
    }

    internal IRateLimitPolicyBuilder UseCounterAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory) {
        this.UseAlgorithm(factory);
        this.RequiresCounterFactory = true;
        return this;
    }

    public IRateLimitPolicyBuilder AddDecorator(Func<IServiceProvider, IRateLimitAlgorithm, IRateLimitAlgorithm> decorator) {
        Preca.ThrowIfNull(decorator);
        this._decorators.Add(decorator);
        return this;
    }

    internal Func<IServiceProvider, IRateLimitAlgorithm> Build() {
        if(this._algorithmFactory is null) {
            throw new InvalidOperationException($"No rate limiting algorithm was configured for policy '{this.PolicyName}'.");
        }

        if(this.RequiresNonComposablePolicy && this._decorators.Count != 0) {
            throw new InvalidOperationException($"Policy '{this.PolicyName}' does not support decorators.");
        }

        return sp => {
            IRateLimitAlgorithm algorithm = this._algorithmFactory(sp);
            for(int i = 0; i < this._decorators.Count; i++) {
                algorithm = this._decorators[i](sp, algorithm);
            }
            return algorithm;
        };
    }
}