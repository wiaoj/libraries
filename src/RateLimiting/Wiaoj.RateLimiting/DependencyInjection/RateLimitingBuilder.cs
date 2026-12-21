using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal sealed class RateLimitingBuilder : IRateLimitingBuilder {
    public IServiceCollection Services { get; }

    public RateLimitingBuilder(IServiceCollection services) {
        Preca.ThrowIfNull(services);
        this.Services = services;
    }

    public IRateLimitingBuilder AddPolicy(string policyName, Action<IRateLimitPolicyBuilder> configure) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNull(configure);

        RateLimitPolicyBuilder policyBuilder = new(this.Services, policyName, topLevelNamed: true);
        configure(policyBuilder);

        this.Services.Configure<RateLimitingOptions>(options => {
            Func<IServiceProvider, IRateLimitAlgorithm> factory = policyBuilder.Build();
            options.Policies[policyName] = factory;
            if(policyBuilder.RequiresNonComposablePolicy) options.NonComposablePolicies.Add(policyName);
            else options.NonComposablePolicies.Remove(policyName);

            string tierPrefix = policyName + ":tier_";
            foreach(string stale in options.CounterPolicies
                .Where(name => name == policyName || name.StartsWith(tierPrefix, StringComparison.Ordinal)).ToArray()) {
                options.CounterPolicies.Remove(stale);
            }
            options.CounterPolicies.UnionWith(policyBuilder.CounterNames);
        });

        return this;
    }

    public IRateLimitingBuilder UseDefaultPolicy(Action<IRateLimitPolicyBuilder> configure) {
        Preca.ThrowIfNull(configure);

        RateLimitPolicyBuilder policyBuilder = new(this.Services, "__Default__");
        configure(policyBuilder);

        this.Services.Configure<RateLimitingOptions>(options => {
            options.DefaultPolicy = policyBuilder.Build();
            options.DefaultCounterPolicies.Clear();
            options.DefaultCounterPolicies.UnionWith(policyBuilder.CounterNames);
        });

        return this;
    }
}