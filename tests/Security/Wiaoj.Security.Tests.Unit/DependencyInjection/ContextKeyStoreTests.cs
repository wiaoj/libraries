using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wiaoj.Security.EntityFrameworkCore;
using Wiaoj.Security.Testing;

namespace Wiaoj.Security.Tests.Unit.DependencyInjection;

public sealed class ContextKeyStoreTests {
    private const string FirstStore = "reports";
    private const string SecondStore = "exports";
    private const string SharedContextName = "sample-shared-persistence-name";
    private const string FirstCheck = "reports-health";
    private const string SecondCheck = "exports-health";

    [Fact]
    public async Task Named_stores_separate_the_full_lifecycle_even_with_the_same_context_name_and_version() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using var firstConnection = new SqliteConnection("Data Source=:memory:");
        await using var secondConnection = new SqliteConnection("Data Source=:memory:");
        await firstConnection.OpenAsync(ct);
        await secondConnection.OpenAsync(ct);
        using var master = new RotatableTestMaster();
        var clock = new TestClock();

        var builder = CreateHostBuilder();
        builder.Services.AddDbContext<FirstDb>(options => options.UseSqlite(firstConnection));
        builder.Services.AddDbContext<SecondDb>(options => options.UseSqlite(secondConnection));
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton<IMasterKeyProvider>(master);
        builder.Services.AddSingleton<IPreviousMasterKeyProvider>(master);
        builder.Services.AddWiaojSecurity(security => security
            .AddManagedProtector<FirstContext>(FirstStore)
            .AddManagedProtector<SecondContext>(SecondStore)
            .AddEntityFrameworkKeyStore<FirstDb>(FirstStore)
            .AddEntityFrameworkKeyStore<SecondDb>(SecondStore)
            .AddSecurityHealthCheck<FirstContext>(FirstCheck)
            .AddSecurityHealthCheck<SecondContext>(SecondCheck));

        using IHost host = builder.Build();
        await WithScope(host.Services, async services => {
            await services.GetRequiredService<FirstDb>().Database.EnsureCreatedAsync(ct);
            await services.GetRequiredService<SecondDb>().Database.EnsureCreatedAsync(ct);
        });
        await host.StartAsync(ct);
        // Let the hosted initializer prove startup; stop scheduled rotation so the
        // lifecycle below is driven exclusively by this test and the explicit clock.
        await host.StopAsync(ct);

        var first = host.Services.GetRequiredService<ISecretProtector<FirstContext>>();
        var second = host.Services.GetRequiredService<ISecretProtector<SecondContext>>();
        var firstSecret = first.Protect("report example");
        var secondSecret = second.Protect("export example");
        Assert.Equal(firstSecret.KeyVersion, secondSecret.KeyVersion);
        Assert.Equal("report example", Reveal(first, firstSecret));
        Assert.Equal("export example", Reveal(second, secondSecret));

        var firstBefore = Assert.Single(await Read<FirstDb>(host.Services, ct));
        var secondBefore = Assert.Single(await Read<SecondDb>(host.Services, ct));
        Assert.Equal(SharedContextName, firstBefore.ContextName);
        Assert.Equal(SharedContextName, secondBefore.ContextName);
        Assert.Equal(firstBefore.Version, secondBefore.Version);
        Assert.NotEqual(firstBefore.WrappedKeyMaterial, secondBefore.WrappedKeyMaterial);

        clock.UtcNow += TimeSpan.FromDays(3);
        await WithScope(host.Services,
            services => services.GetRequiredService<KeyRotationService<FirstContext>>().ForceRotateAsync(ct));

        var rotated = await Read<FirstDb>(host.Services, ct);
        Assert.Equal(2, rotated.Length);
        Assert.True(rotated[0].IsRetired);
        Assert.False(rotated[1].IsRetired);
        Assert.Equal(firstBefore.Version + 1, rotated[1].Version);
        Assert.Equal(secondBefore.WrappedKeyMaterial,
            Assert.Single(await Read<SecondDb>(host.Services, ct)).WrappedKeyMaterial);
        Assert.Equal(firstBefore.Version + 1, first.CurrentKeyVersion.Value);
        Assert.Equal(secondBefore.Version, second.CurrentKeyVersion.Value);
        Assert.Equal("report example", Reveal(first, firstSecret));

        var report = await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(ct);
        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Equal(0, Assert.IsType<int>(report.Entries[FirstCheck].Data["key_age_days"]));
        Assert.Equal(3, Assert.IsType<int>(report.Entries[SecondCheck].Data["key_age_days"]));

        master.UseReplacement = true;
        await WithScope(host.Services, async services => {
            var result = await services.GetRequiredService<MasterKeyRewrapService<FirstContext>>().RewrapAllAsync(ct);
            Assert.True(result.IsComplete);
            Assert.Equal(2, result.Rewrapped);
        });
        Assert.All((await Read<FirstDb>(host.Services, ct)).Zip(rotated),
            pair => Assert.NotEqual(pair.Second.WrappedKeyMaterial, pair.First.WrappedKeyMaterial));
        Assert.Equal(secondBefore.WrappedKeyMaterial,
            Assert.Single(await Read<SecondDb>(host.Services, ct)).WrappedKeyMaterial);

        await WithScope(host.Services, async services => {
            var result = await services.GetRequiredService<MasterKeyRewrapService<SecondContext>>().RewrapAllAsync(ct);
            Assert.True(result.IsComplete);
            Assert.Equal(1, result.Rewrapped);
        });
        Assert.NotEqual(secondBefore.WrappedKeyMaterial,
            Assert.Single(await Read<SecondDb>(host.Services, ct)).WrappedKeyMaterial);
        Assert.Equal("report example", Reveal(first, firstSecret));
        Assert.Equal("export example", Reveal(second, secondSecret));

        using var one = host.Services.CreateScope();
        using var two = host.Services.CreateScope();
        Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredKeyedService<IEncryptionKeyStore>(FirstStore));
        var scopedStore = one.ServiceProvider.GetRequiredKeyedService<IEncryptionKeyStore>(FirstStore);
        Assert.Same(scopedStore, one.ServiceProvider.GetRequiredKeyedService<IEncryptionKeyStore>(FirstStore));
        Assert.NotSame(scopedStore, two.ServiceProvider.GetRequiredKeyedService<IEncryptionKeyStore>(FirstStore));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wildcard")]
    [InlineData("duplicate")]
    [InlineData("wrong-case")]
    public async Task Invalid_exact_binding_fails_host_start_without_using_default_or_wildcard(string configuration) {
        var builder = CreateHostBuilder();
        builder.Services.AddFakeSecurityInfrastructure();
        if(configuration == "wildcard")
            builder.Services.AddKeyedSingleton<IEncryptionKeyStore, InMemoryEncryptionKeyStore>(KeyedService.AnyKey);
        if(configuration == "wrong-case")
            builder.Services.AddKeyedSingleton<IEncryptionKeyStore, InMemoryEncryptionKeyStore>(FirstStore.ToUpperInvariant());
        if(configuration == "duplicate") {
            builder.Services.AddKeyedSingleton<IEncryptionKeyStore>(FirstStore, new InMemoryEncryptionKeyStore());
            builder.Services.AddKeyedSingleton<IEncryptionKeyStore>(FirstStore, new InMemoryEncryptionKeyStore());
        }
        builder.Services.AddWiaojSecurity().AddManagedProtector<FirstContext>(FirstStore);

        using IHost host = builder.Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains(nameof(FirstContext), error.Message);
        Assert.Contains(FirstStore, error.Message);
        Assert.Empty(await host.Services.GetRequiredService<IEncryptionKeyStore>()
            .LoadKeysAsync(SharedContextName, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fake_default_and_explicit_named_override_can_coexist_with_shared_named_store() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var builder = CreateHostBuilder();
        builder.Services.AddWiaojSecurity().AddEntityFrameworkKeyStore<FirstDb>(FirstStore)
            .AddManagedProtector<FirstContext>(FirstStore)
            .AddManagedProtector<SharedStoreContext>(FirstStore)
            .AddManagedProtector<DefaultContext>();
        builder.Services.AddFakeSecurityInfrastructure();
        builder.Services.Replace(ServiceDescriptor.KeyedSingleton<IEncryptionKeyStore, InMemoryEncryptionKeyStore>(FirstStore));

        using IHost host = builder.Build();
        await host.StartAsync(ct);
        await host.StopAsync(ct);

        var defaultStore = host.Services.GetRequiredService<IEncryptionKeyStore>();
        var namedStore = host.Services.GetRequiredKeyedService<IEncryptionKeyStore>(FirstStore);
        Assert.NotSame(defaultStore, namedStore);
        Assert.Single(await defaultStore.LoadKeysAsync(nameof(DefaultContext), ct));
        Assert.Empty(await defaultStore.LoadKeysAsync(SharedContextName, ct));
        Assert.Single(await namedStore.LoadKeysAsync(SharedContextName, ct));
        Assert.Single(await namedStore.LoadKeysAsync(nameof(SharedStoreContext), ct));
        Assert.Empty(await namedStore.LoadKeysAsync(nameof(DefaultContext), ct));
    }

    [Fact]
    public void Binding_and_EF_registration_conflicts_are_rejected_but_exact_repetition_is_idempotent() {
        var services = new ServiceCollection();
        var security = services.AddWiaojSecurity();
        security.AddEntityFrameworkKeyStore<FirstDb>(FirstStore).AddManagedProtector<FirstContext>(FirstStore);
        var snapshot = services.ToArray();
        security.AddEntityFrameworkKeyStore<FirstDb>(FirstStore).AddManagedProtector<FirstContext>(FirstStore);
        Assert.Equal(snapshot, services.ToArray());

        Assert.Contains(FirstStore, Assert.Throws<InvalidOperationException>(() =>
            security.AddEntityFrameworkKeyStore<SecondDb>(FirstStore)).Message);
        Assert.Throws<InvalidOperationException>(() => security.AddManagedProtector<FirstContext>());
        Assert.Throws<InvalidOperationException>(() => security.AddManagedProtector<FirstContext>(SecondStore));
        Assert.Equal(snapshot, services.ToArray());

        security.AddManagedProtector<DefaultContext>();
        Assert.Throws<InvalidOperationException>(() => security.AddManagedProtector<DefaultContext>(FirstStore));
    }

    private static HostApplicationBuilder CreateHostBuilder() {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {
            EnvironmentName = Environments.Development
        });
        builder.Logging.ClearProviders();
        return builder;
    }

    private static async Task WithScope(IServiceProvider provider, Func<IServiceProvider, Task> action) {
        await using var scope = provider.CreateAsyncScope();
        await action(scope.ServiceProvider);
    }

    private static async Task<EncryptionKeyRecord[]> Read<TDb>(IServiceProvider provider, CancellationToken ct)
        where TDb : KeyDb {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TDb>().EncryptionKeys.AsNoTracking()
            .OrderBy(record => record.Version).ToArrayAsync(ct);
    }

    private static string Reveal<T>(ISecretProtector<T> protector, EncryptedSecret<T> encrypted) where T : ISecretContext {
        using var secret = protector.Unprotect(in encrypted);
        return secret.Expose(static data => Encoding.UTF8.GetString(data));
    }

    [SecretContext(SharedContextName)]
    private sealed class FirstContext : ISecretContext;
    [SecretContext(SharedContextName)]
    private sealed class SecondContext : ISecretContext;
    private sealed class SharedStoreContext : ISecretContext;
    private sealed class DefaultContext : ISecretContext;

    private abstract class KeyDb(DbContextOptions options) : DbContext(options), IEncryptionKeyDbContext {
        public DbSet<EncryptionKeyRecord> EncryptionKeys => Set<EncryptionKeyRecord>();
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.ApplyConfiguration(new EncryptionKeyRecordConfiguration());
    }
    private sealed class FirstDb(DbContextOptions<FirstDb> options) : KeyDb(options);
    private sealed class SecondDb(DbContextOptions<SecondDb> options) : KeyDb(options);

    private sealed class TestClock : TimeProvider {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class RotatableTestMaster : IMasterKeyProvider, IPreviousMasterKeyProvider, IDisposable {
        private readonly byte[] _original = RandomNumberGenerator.GetBytes(32);
        private readonly byte[] _replacement = RandomNumberGenerator.GetBytes(32);
        public bool UseReplacement { get; set; }

        public ValueTask<MasterKey> GetMasterKeyAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MasterKey(Secret.From(UseReplacement ? _replacement : _original)));
        public ValueTask<MasterKey?> GetPreviousMasterKeyAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<MasterKey?>(new MasterKey(Secret.From(_original)));

        public void Dispose() {
            CryptographicOperations.ZeroMemory(_original);
            CryptographicOperations.ZeroMemory(_replacement);
        }
    }
}
