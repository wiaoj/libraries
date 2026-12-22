using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.DistributedCounter.Internal;

/// <summary>
/// Resolves the storage a counter registration is bound to. One rule for both the counter factory
/// (writes) and the counter service (batched reads), so a registration cannot write and read
/// through different providers.
/// </summary>
internal static class CounterStorageResolver {
    internal static ICounterStorage Resolve(
        ICounterStorage defaultStorage,
        CounterConfiguration? config,
        IServiceProvider? serviceProvider) {
        if(config is null || serviceProvider is null) {
            return defaultStorage;
        }

        if(config.StorageFactory is not null) {
            return config.StorageFactory(serviceProvider);
        }

        if(config.StorageKey is not null) {
            return serviceProvider.GetRequiredKeyedService<ICounterStorage>(config.StorageKey);
        }

        if(config.StorageType is not null) {
            return (ICounterStorage)ActivatorUtilities.GetServiceOrCreateInstance(serviceProvider, config.StorageType);
        }

        return defaultStorage;
    }
}
