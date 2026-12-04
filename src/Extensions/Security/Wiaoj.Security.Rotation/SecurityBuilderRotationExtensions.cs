using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics.CodeAnalysis;
using Wiaoj.Concurrency;
using Wiaoj.Preconditions;
using Wiaoj.Security;
using Wiaoj.Security.DependencyInjection;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Security;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// 
/// </summary>
public static class SecurityBuilderRotationExtensions {

    // ── Managed protector ─────────────────────────────────────────────────────

    /// <summary>
    /// Registers the full lifecycle for a single secret domain:
    /// <list type="bullet">
    ///   <item><see cref="KeyRingLoader{TContext}"/> (scoped)</item>
    ///   <item><see cref="ManagedSecretProtector{TContext}"/> (singleton, lazy via <see cref="AsyncLazy{T}"/> where T is <see cref="ISecretProtector{TContext}"/>)</item>
    ///   <item><see cref="SecurityInitializationService{TContext}"/> — pre-warms on startup</item>
    ///   <item><see cref="KeyRotationService{TContext}"/> (scoped)</item>
    ///   <item><see cref="RotationBackgroundService{TContext}"/> — periodic rotation check</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// Uses the default <see cref="IEncryptionKeyStore"/>. A master key provider must also be registered.
    /// </remarks>
    public static ISecurityBuilder AddManagedProtector<TContext>(
        this ISecurityBuilder builder)
        where TContext : ISecretContext {
        Preca.ThrowIfNull(builder);
        return AddManagedProtectorCore<TContext>(builder, storeName: null);
    }

    /// <summary>
    /// Registers a managed protector whose key lifecycle uses exactly the named, keyed
    /// <see cref="IEncryptionKeyStore"/>. The master key provider is still shared.
    /// </summary>
    /// <param name="builder">The security builder.</param>
    /// <param name="storeName">The exact, case-sensitive DI key for the scoped key store.</param>
    /// <remarks>
    /// A missing named store fails initialization; the default store is never tried.
    /// Registering the same context with a different name or with the default overload is an error.
    /// </remarks>
    public static ISecurityBuilder AddManagedProtector<TContext>(this ISecurityBuilder builder, string storeName)
        where TContext : ISecretContext {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(storeName, nameof(storeName));
        return AddManagedProtectorCore<TContext>(builder, storeName);
    }

    private static ISecurityBuilder AddManagedProtectorCore<TContext>(ISecurityBuilder builder, string? storeName)
        where TContext : ISecretContext {
        IServiceCollection services = builder.Services;
        ContextKeyStore<TContext>.Register(services, storeName);

        // Preserve the original activation path (including DI build-time checks) for default consumers.
        if(storeName is null) {
            services.TryAddScoped<KeyRingLoader<TContext>>();
            services.TryAddScoped<KeyRotationService<TContext>>();
            services.TryAddScoped<MasterKeyRewrapService<TContext>>();
        }
        else {
            services.TryAddScoped(sp => new KeyRingLoader<TContext>(ContextKeyStore<TContext>.Get(sp),
                sp.GetRequiredService<IMasterKeyProvider>(), sp.GetRequiredService<IOptions<KeyRotationOptions>>(),
                sp.GetRequiredService<TimeProvider>()));
            services.TryAddScoped(sp => new KeyRotationService<TContext>(ContextKeyStore<TContext>.Get(sp),
                sp.GetRequiredService<IMasterKeyProvider>(), sp.GetRequiredService<ManagedSecretProtector<TContext>>(),
                sp.GetRequiredService<IOptions<KeyRotationOptions>>(),
                sp.GetRequiredService<ILogger<KeyRotationService<TContext>>>(), sp.GetRequiredService<TimeProvider>(),
                sp.GetService<IDataRotator<TContext>>()));
            services.TryAddScoped(sp => new MasterKeyRewrapService<TContext>(ContextKeyStore<TContext>.Get(sp),
                sp.GetRequiredService<IMasterKeyProvider>(), sp.GetRequiredService<ManagedSecretProtector<TContext>>(),
                sp.GetRequiredService<ILogger<MasterKeyRewrapService<TContext>>>(),
                sp.GetService<IPreviousMasterKeyProvider>()));
        }

        // ManagedSecretProtector — singleton; lazy initialization via AsyncLazy.
        // No .GetAwaiter().GetResult() blocking: SecurityInitializationService pre-warms it.
        services.TryAddSingleton<ManagedSecretProtector<TContext>>(sp => {
            IServiceScopeFactory scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();

            AsyncLazy<SecretProtector<TContext>> lazy = new(async ct => {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                KeyRingLoader<TContext> loader =
                    scope.ServiceProvider.GetRequiredService<KeyRingLoader<TContext>>();
                KeyRing<TContext> ring = await loader.LoadAsync(ct);
                return new SecretProtector<TContext>(ring);
            });

            return new ManagedSecretProtector<TContext>(lazy, scopeFactory);
        });

        // Interface alias so consumers inject ISecretProtector<TContext>.
        services.TryAddSingleton<ISecretProtector<TContext>>(
            sp => sp.GetRequiredService<ManagedSecretProtector<TContext>>());

        // Subkeys follow the same reloads, so a feature keyed by this domain rotates with it.
        services.TryAddSingleton<ISubkeyDeriver<TContext>>(
            sp => sp.GetRequiredService<ManagedSecretProtector<TContext>>());

        // Pre-warm the lazy key ring during IHostedService.StartAsync (fully async).
        services.AddHostedService<SecurityInitializationService<TContext>>();

        // Periodic rotation check — singleton, creates its own scope per tick.
        services.AddHostedService<RotationBackgroundService<TContext>>();

        return builder;
    }

    // ── Data rotator ──────────────────────────────────────────────────────────

    /// <summary>
    /// Registers a <see cref="IDataRotator{TContext}"/> that re-encrypts application data
    /// after a key rotation. Call after <see cref="AddManagedProtector{TContext}(ISecurityBuilder)"/>.
    /// </summary>
    public static ISecurityBuilder AddDataRotator<TContext,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TRotator>(
        this ISecurityBuilder builder)
        where TContext : ISecretContext
        where TRotator : class, IDataRotator<TContext> {
        builder.Services.TryAddScoped<IDataRotator<TContext>, TRotator>();
        return builder;
    }
}
