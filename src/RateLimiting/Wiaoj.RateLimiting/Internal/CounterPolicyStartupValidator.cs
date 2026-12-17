using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wiaoj.DistributedCounter;

namespace Wiaoj.RateLimiting.Internal;

internal sealed class CounterPolicyStartupOptions;
internal sealed class ExplicitCounterConfiguration;

internal sealed class CounterPolicyStartupValidator(IServiceProvider provider)
    : IValidateOptions<CounterPolicyStartupOptions> {
    public ValidateOptionsResult Validate(string? name, CounterPolicyStartupOptions options) {
        var rules = provider.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
        List<(string Name, string Label)> counterPolicies = [];
        foreach(var (policy, factory) in rules.CounterPolicies) {
            if(rules.Policies.TryGetValue(policy, out var effective) && ReferenceEquals(effective, factory))
                counterPolicies.Add((policy, $"'{policy}'"));
        }

        if(rules.DefaultCounterPolicy is not null && ReferenceEquals(rules.DefaultPolicy, rules.DefaultCounterPolicy))
            counterPolicies.Add(("__Default__", "the default policy"));

        if(counterPolicies.Count == 0) return ValidateOptionsResult.Success;

        var services = provider.GetService<IServiceProviderIsService>();
        if(services is null) return ValidateOptionsResult.Success;

        string labels = string.Join(", ", counterPolicies.Select(static policy => policy.Label));
        if(!services.IsService(typeof(IDistributedCounterFactory)))
            return ValidateOptionsResult.Fail($"Rate limiting requires IDistributedCounterFactory for {labels}. " +
                "Use ConfigureCounters(...) or register your own counter services.");

        // A factory registered outside ConfigureCounters can own its own storage.
        // The DI provider's metadata does not identify the selected factory implementation.
        if(!services.IsService(typeof(ExplicitCounterConfiguration)))
            return ValidateOptionsResult.Success;

        if(!services.IsService(typeof(ICounterStorage)))
            return ValidateOptionsResult.Fail($"Rate limiting requires default ICounterStorage for {labels}. " +
                "Choose a counter storage in ConfigureCounters(...) or AddDistributedCounter(...).");

        var registrations = provider.GetRequiredService<IOptions<DistributedCounterOptions>>().Value.Registrations;
        var serviceKeys = provider.GetService<IServiceProviderIsKeyedService>();
        if(serviceKeys is not null) {
            foreach(var policy in counterPolicies) {
                if(registrations.TryGetValue(policy.Name, out var counter) &&
                    counter.StorageKey is { } key && !serviceKeys.IsKeyedService(typeof(ICounterStorage), key)) {
                    return ValidateOptionsResult.Fail($"Rate limiting policy {policy.Label} requires a keyed ICounterStorage " +
                        "whose service key is not registered.");
                }
            }
        }

        return ValidateOptionsResult.Success;
    }
}
