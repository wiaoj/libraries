using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Security.EntityFrameworkCore;
using Wiaoj.Security.Testing;

namespace Wiaoj.Security.Tests.Unit.DependencyInjection;

public sealed class EntityFrameworkKeyStoreRegistrationTests {
    [Fact]
    public void First_registration_adds_a_scoped_store_and_returns_the_builder() {
        ServiceCollection services = new();
        ISecurityBuilder builder = services.AddWiaojSecurity();

        Assert.Same(builder, builder.AddEntityFrameworkKeyStore<FirstDbContext>());

        ServiceDescriptor registration = Assert.Single(services, IsDefaultStore);
        Assert.Equal(typeof(EfEncryptionKeyStore<FirstDbContext>), registration.ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, registration.Lifetime);
    }

    [Fact]
    public void Repeated_registration_of_the_same_store_is_idempotent() {
        ServiceCollection services = new();
        ISecurityBuilder builder = services.AddWiaojSecurity();
        builder.AddEntityFrameworkKeyStore<FirstDbContext>();
        ServiceDescriptor[] before = services.ToArray();

        builder.AddEntityFrameworkKeyStore<FirstDbContext>();

        Assert.Equal(before, services.ToArray());
    }

    [Fact]
    public void Different_context_is_rejected_with_both_types_in_the_message() {
        ServiceCollection services = new();
        ISecurityBuilder builder = services.AddWiaojSecurity();
        builder.AddEntityFrameworkKeyStore<FirstDbContext>();
        ServiceDescriptor[] before = services.ToArray();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            builder.AddEntityFrameworkKeyStore<SecondDbContext>());

        Assert.Contains(typeof(EfEncryptionKeyStore<FirstDbContext>).FullName!, error.Message);
        Assert.Contains(typeof(EfEncryptionKeyStore<SecondDbContext>).FullName!, error.Message);
        Assert.Equal(before, services.ToArray());
    }

    [Theory]
    [InlineData("type")]
    [InlineData("factory")]
    [InlineData("instance")]
    [InlineData("lifetime")]
    [InlineData("multiple")]
    public void Conflicting_registrations_are_rejected_without_mutation(string kind) {
        ServiceCollection services = new();
        ISecurityBuilder builder = services.AddWiaojSecurity();
        switch(kind) {
            case "type":
                services.AddScoped<IEncryptionKeyStore, InMemoryEncryptionKeyStore>();
                break;
            case "factory":
                services.AddScoped<IEncryptionKeyStore>(_ =>
                    throw new Xunit.Sdk.XunitException("The factory must not be invoked."));
                break;
            case "instance":
                services.AddSingleton<IEncryptionKeyStore>(new InMemoryEncryptionKeyStore());
                break;
            case "lifetime":
                services.AddSingleton<IEncryptionKeyStore, EfEncryptionKeyStore<FirstDbContext>>();
                break;
            case "multiple":
                services.AddScoped<IEncryptionKeyStore, EfEncryptionKeyStore<FirstDbContext>>();
                services.AddScoped<IEncryptionKeyStore, EfEncryptionKeyStore<FirstDbContext>>();
                break;
        }
        ServiceDescriptor[] before = services.ToArray();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            builder.AddEntityFrameworkKeyStore<FirstDbContext>());

        Assert.Contains(nameof(IEncryptionKeyStore), error.Message);
        Assert.Equal(before, services.ToArray());
    }

    [Fact]
    public void Keyed_registrations_do_not_conflict_with_the_default_store() {
        ServiceCollection services = new();
        services.AddKeyedScoped<IEncryptionKeyStore, InMemoryEncryptionKeyStore>("other");
        ServiceDescriptor keyed = services[0];

        services.AddWiaojSecurity().AddEntityFrameworkKeyStore<FirstDbContext>();

        Assert.Single(services, IsDefaultStore);
        Assert.Contains(keyed, services);
    }

    [Fact]
    public void Fake_infrastructure_can_explicitly_replace_the_registered_store() {
        ServiceCollection services = new();
        services.AddWiaojSecurity().AddEntityFrameworkKeyStore<FirstDbContext>();

        services.AddFakeSecurityInfrastructure();

        ServiceDescriptor registration = Assert.Single(services, IsDefaultStore);
        Assert.Equal(typeof(InMemoryEncryptionKeyStore), registration.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton, registration.Lifetime);
    }

    [Fact]
    public void Null_builder_is_rejected() {
        ArgumentNullException error = Assert.ThrowsAny<ArgumentNullException>(() =>
            SecurityBuilderEfCoreExtensions.AddEntityFrameworkKeyStore<FirstDbContext>(null!));

        Assert.Equal("builder", error.ParamName);
    }

    private static bool IsDefaultStore(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IEncryptionKeyStore) && !descriptor.IsKeyedService;

    private sealed class FirstDbContext : DbContext, IEncryptionKeyDbContext {
        public DbSet<EncryptionKeyRecord> EncryptionKeys => Set<EncryptionKeyRecord>();
    }

    private sealed class SecondDbContext : DbContext, IEncryptionKeyDbContext {
        public DbSet<EncryptionKeyRecord> EncryptionKeys => Set<EncryptionKeyRecord>();
    }
}
