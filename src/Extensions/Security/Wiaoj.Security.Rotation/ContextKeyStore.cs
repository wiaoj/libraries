using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Security;

/// <summary>Resolves the configured store only from the scope performing a key operation.</summary>
internal sealed class ContextKeyStore<TContext>(IEncryptionKeyStore store) where TContext : ISecretContext {
    private IEncryptionKeyStore Store { get; } = store;

    private sealed record Binding(string? Name);

    internal static void Register(IServiceCollection services, string? storeName) {
        var existing = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(Binding));
        if(existing is not null) {
            if(existing.ImplementationInstance is Binding binding &&
               string.Equals(binding.Name, storeName, StringComparison.Ordinal))
                return;

            throw new InvalidOperationException(
                $"Secret context '{typeof(TContext).FullName}' already has a different key store binding. " +
                "Register each managed context with one default or named key store.");
        }

        services.AddSingleton(new Binding(storeName));
        if(storeName is not null)
            services.AddScoped(sp => new ContextKeyStore<TContext>(ResolveExact(sp, storeName)));
    }

    internal static IEncryptionKeyStore Get(IServiceProvider provider) =>
        provider.GetService<Binding>()?.Name is not null
            ? provider.GetRequiredService<ContextKeyStore<TContext>>().Store
            : provider.GetRequiredService<IEncryptionKeyStore>();

    private static IEncryptionKeyStore ResolveExact(IServiceProvider provider, string storeName) {
        // An exact keyed enumerable excludes KeyedService.AnyKey registrations and
        // exposes duplicate exact registrations instead of silently taking the last.
        using IEnumerator<IEncryptionKeyStore> stores = provider.GetKeyedServices<IEncryptionKeyStore>(storeName).GetEnumerator();
        if(stores.MoveNext()) {
            IEncryptionKeyStore store = stores.Current;
            if(!stores.MoveNext())
                return store;
        }

        throw new InvalidOperationException(
            $"Secret context '{typeof(TContext).FullName}' requires exactly one IEncryptionKeyStore " +
            $"registered with DI key '{storeName}'. Register the named store before starting the host.");
    }
}
