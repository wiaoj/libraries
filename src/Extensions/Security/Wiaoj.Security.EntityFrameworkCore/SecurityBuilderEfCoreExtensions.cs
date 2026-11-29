using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics.CodeAnalysis;
using Wiaoj.Preconditions;
using Wiaoj.Security;
using Wiaoj.Security.DependencyInjection;
using Wiaoj.Security.EntityFrameworkCore;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Security;
#pragma warning restore IDE0130 // Namespace does not match folder structure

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

        Type requestedType = typeof(EfEncryptionKeyStore<TDbContext>);
        ServiceDescriptor[] registrations = builder.Services
            .Where(descriptor => descriptor.ServiceType == typeof(IEncryptionKeyStore) && !descriptor.IsKeyedService)
            .ToArray();

        if(registrations.Length == 0) {
            builder.Services.AddScoped<IEncryptionKeyStore, EfEncryptionKeyStore<TDbContext>>();
            return builder;
        }

        if(registrations.Length == 1 &&
           registrations[0].ImplementationType == requestedType &&
           registrations[0].Lifetime == ServiceLifetime.Scoped) {
            return builder;
        }

        string existing = string.Join(", ", registrations.Select(DescribeRegistration));
        throw new InvalidOperationException(
            $"Cannot register '{requestedType.FullName}' as the default {nameof(IEncryptionKeyStore)}. " +
            $"Existing registration(s): {existing}. " +
            "Multiple or conflicting default key store registrations are not supported.");
    }

    private static string DescribeRegistration(ServiceDescriptor descriptor) {
        string implementation;
        if(descriptor.ImplementationType is Type type) {
            implementation = type.FullName ?? type.Name;
        }
        else if(descriptor.ImplementationInstance is object instance) {
            Type instanceType = instance.GetType();
            implementation = $"{instanceType.FullName ?? instanceType.Name} (instance)";
        }
        else {
            implementation = "factory";
        }

        return $"{implementation} [{descriptor.Lifetime}]";
    }
}
