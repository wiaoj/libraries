using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics.CodeAnalysis;
using Wiaoj.Preconditions;
using Wiaoj.Security;
using Wiaoj.Security.DependencyInjection;
using Wiaoj.Security.EntityFrameworkCore;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Security;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Registers default or named encryption key stores backed by an EF Core context.</summary>
public static class SecurityBuilderEfCoreExtensions { 
    /// <summary>
    /// Registers <see cref="EfEncryptionKeyStore{TDbContext}"/> as the
    /// <see cref="IEncryptionKeyStore"/> implementation.
    /// </summary>
    /// <typeparam name="TDbContext">
    /// Your application's <c>DbContext</c>. Must implement <see cref="IEncryptionKeyDbContext"/>.
    /// </typeparam>
    /// <remarks>
    /// Register as Scoped — <see cref="EfEncryptionKeyStore{TDbContext}"/> depends on
    /// a scoped <typeparamref name="TDbContext"/>.
    /// Repeated registration of the same scoped EF key store is ignored.
    /// Conflicting default key store registrations are rejected during registration.
    /// <para>
    /// Your <c>DbContext</c> must implement <see cref="IEncryptionKeyDbContext"/> and apply
    /// <see cref="EncryptionKeyRecordConfiguration"/> in <c>OnModelCreating</c>:
    /// <code>
    /// public class AppDbContext : DbContext, IEncryptionKeyDbContext {
    ///     public DbSet&lt;EncryptionKeyRecord&gt; EncryptionKeys { get; set; } = null!;
    ///
    ///     protected override void OnModelCreating(ModelBuilder modelBuilder) {
    ///         modelBuilder.ApplyConfiguration(new EncryptionKeyRecordConfiguration());
    ///     }
    /// }
    /// </code>
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">The builder is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// A conflicting default key store registration already exists.
    /// </exception>
    public static ISecurityBuilder AddEntityFrameworkKeyStore<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TDbContext>(
        this ISecurityBuilder builder)
        where TDbContext : Microsoft.EntityFrameworkCore.DbContext, IEncryptionKeyDbContext {
        Preca.ThrowIfNull(builder);
        return AddStore<TDbContext>(builder, storeName: null);
    }

    /// <summary>
    /// Registers a scoped EF key store under an exact, case-sensitive DI key.
    /// Managed contexts opt in using their named protector registration.
    /// </summary>
    /// <param name="builder">The security builder.</param>
    /// <param name="storeName">A nonblank DI key unique to this store registration.</param>
    /// <remarks>Identical registrations are idempotent; conflicting services under the same key are rejected.</remarks>
    public static ISecurityBuilder AddEntityFrameworkKeyStore<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TDbContext>(
        this ISecurityBuilder builder, string storeName)
        where TDbContext : Microsoft.EntityFrameworkCore.DbContext, IEncryptionKeyDbContext {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(storeName, nameof(storeName));
        return AddStore<TDbContext>(builder, storeName);
    }

    private static ISecurityBuilder AddStore<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TDbContext>(
        ISecurityBuilder builder, string? storeName)
        where TDbContext : Microsoft.EntityFrameworkCore.DbContext, IEncryptionKeyDbContext {
        Type requestedType = typeof(EfEncryptionKeyStore<TDbContext>);
        ServiceDescriptor[] registrations = builder.Services
            .Where(descriptor => descriptor.ServiceType == typeof(IEncryptionKeyStore) &&
                (storeName is null ? !descriptor.IsKeyedService :
                    descriptor.IsKeyedService && Equals(descriptor.ServiceKey, storeName)))
            .ToArray();

        if(registrations.Length == 0) {
            if(storeName is null)
                builder.Services.AddScoped<IEncryptionKeyStore, EfEncryptionKeyStore<TDbContext>>();
            else
                builder.Services.AddKeyedScoped<IEncryptionKeyStore, EfEncryptionKeyStore<TDbContext>>(storeName);
            return builder;
        }

        if(registrations.Length == 1 &&
           GetImplementationType(registrations[0]) == requestedType &&
           registrations[0].Lifetime == ServiceLifetime.Scoped) {
            return builder;
        }

        string existing = string.Join(", ", registrations.Select(DescribeRegistration));
        if(storeName is not null)
            throw new InvalidOperationException(
                $"Cannot register '{requestedType.FullName}' as {nameof(IEncryptionKeyStore)} under DI key '{storeName}'. " +
                $"Existing registration(s): {existing}. Each named store requires exactly one registration.");

        throw new InvalidOperationException(
            $"Cannot register '{requestedType.FullName}' as the default {nameof(IEncryptionKeyStore)}. " +
            $"Existing registration(s): {existing}. " +
            "Multiple or conflicting default key store registrations are not supported.");
    }

    private static Type? GetImplementationType(ServiceDescriptor descriptor) =>
        descriptor.IsKeyedService ? descriptor.KeyedImplementationType : descriptor.ImplementationType;

    private static string DescribeRegistration(ServiceDescriptor descriptor) {
        string implementation;
        if(GetImplementationType(descriptor) is Type type) {
            implementation = type.FullName ?? type.Name;
        }
        else if((descriptor.IsKeyedService ? descriptor.KeyedImplementationInstance : descriptor.ImplementationInstance) is object instance) {
            Type instanceType = instance.GetType();
            implementation = $"{instanceType.FullName ?? instanceType.Name} (instance)";
        }
        else {
            implementation = "factory";
        }

        return $"{implementation} [{descriptor.Lifetime}]";
    }
}
