
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Identifiers.Security;
using Wiaoj.Primitives.Snowflake;
using Wiaoj.Security.Testing;

namespace Wiaoj.Security.Tests.Unit.Rotation;

[Trait("Category", "Unit")]
[Trait("Feature", "Rotation")]
public sealed class KeyRotationServiceTests {
    [Fact]
    public async Task Maintenance_imports_a_committed_rotation_without_restarting_the_second_replica() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var store = new InMemoryEncryptionKeyStore();
        var clock = new TestClock();
        var observerMaster = new CountingMaster();
        await using ServiceProvider writer = Replica(store, clock, new CountingMaster());
        await using ServiceProvider observer = Replica(store, clock, observerMaster);
        var first = writer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
        var second = observer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
        await first.EnsureInitializedAsync(ct);
        await second.EnsureInitializedAsync(ct);

        var priorSecret = second.Protect("before rotation");
        var priorId = new KeyRingIdCodec<RotationContext>(second).Encode("job", new SnowflakeId(101));
        var observerCodec = new KeyRingIdCodec<RotationContext>(second);
        clock.Advance(TimeSpan.FromDays(2));
        await InScope(writer, rotation => rotation.ForceRotateAsync(ct));
        var freshSecret = first.Protect("after rotation");
        var freshId = new KeyRingIdCodec<RotationContext>(first).Encode("job", new SnowflakeId(102));

        Assert.Equal(1, second.CurrentKeyVersion.Value);
        Assert.Equal(2, first.CurrentKeyVersion.Value);
        int reads = observerMaster.Calls;
        Assert.False(await InScope(observer, rotation => rotation.RotateIfNeededAsync(ct)));
        Assert.Equal(2, second.CurrentKeyVersion.Value);
        Assert.Equal(reads + 1, observerMaster.Calls);
        Assert.Equal("before rotation", Reveal(second, priorSecret));
        Assert.Equal("after rotation", Reveal(second, freshSecret));
        Assert.True(observerCodec.TryDecode("job", priorId, out SnowflakeId oldValue));
        Assert.Equal(new SnowflakeId(101), oldValue);
        Assert.True(observerCodec.TryDecode("job", freshId, out SnowflakeId newValue));
        Assert.Equal(new SnowflakeId(102), newValue);

        Assert.False(await InScope(observer, rotation => rotation.RotateIfNeededAsync(ct)));
        Assert.Equal(reads + 1, observerMaster.Calls);
        Assert.Equal(2, (await store.LoadKeysAsync(SecretContextName<RotationContext>.Value, ct)).Count);
    }

    [Fact]
    public async Task Failed_or_cancelled_refresh_keeps_previous_ring_and_next_check_retries() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var store = new InMemoryEncryptionKeyStore();
        var clock = new TestClock();
        var observerMaster = new CountingMaster();
        await using ServiceProvider writer = Replica(store, clock, new CountingMaster());
        await using ServiceProvider observer = Replica(store, clock, observerMaster);
        var first = writer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
        var second = observer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
        await first.EnsureInitializedAsync(ct);
        await second.EnsureInitializedAsync(ct);
        var priorSecret = second.Protect("still readable");
        await InScope(writer, rotation => rotation.ForceRotateAsync(ct));

        observerMaster.BeforeRead = _ => throw new InvalidOperationException("Fixture master provider unavailable.");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InScope(observer, rotation => rotation.RotateIfNeededAsync(ct)));
        Assert.Equal(1, second.CurrentKeyVersion.Value);
        Assert.Equal("still readable", Reveal(second, priorSecret));

        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        observerMaster.BeforeRead = token => {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InScope(observer, rotation => rotation.RotateIfNeededAsync(cancel.Token)));
        Assert.Equal(1, second.CurrentKeyVersion.Value);
        Assert.Equal("still readable", Reveal(second, priorSecret));

        observerMaster.BeforeRead = null;
        Assert.False(await InScope(observer, rotation => rotation.RotateIfNeededAsync(ct)));
        Assert.Equal(2, second.CurrentKeyVersion.Value);
        Assert.Equal("still readable", Reveal(second, priorSecret));
    }

    [Fact]
    public async Task Concurrent_checks_import_each_version_once_over_fifty_iterations() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int i = 0; i < 50; i++) {
            var store = new InMemoryEncryptionKeyStore();
            var clock = new TestClock();
            var observerMaster = new CountingMaster();
            await using ServiceProvider writer = Replica(store, clock, new CountingMaster());
            await using ServiceProvider observer = Replica(store, clock, observerMaster);
            var first = writer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
            var second = observer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
            await first.EnsureInitializedAsync(ct);
            await second.EnsureInitializedAsync(ct);
            await InScope(writer, rotation => rotation.ForceRotateAsync(ct));

            var loadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            observerMaster.BeforeRead = token => {
                loadStarted.TrySetResult();
                return release.Task.WaitAsync(token);
            };
            Task<bool> firstCheck = InScope(observer, rotation => rotation.RotateIfNeededAsync(ct));
            try {
                Task finished = await Task.WhenAny(loadStarted.Task, firstCheck).WaitAsync(ct);
                Assert.Same(loadStarted.Task, finished);
                Task<bool> secondCheck = InScope(observer, rotation => rotation.RotateIfNeededAsync(ct));
                Assert.False(secondCheck.IsCompleted);
                release.TrySetResult();
                Assert.False(await secondCheck.WaitAsync(ct));
                Assert.False(await firstCheck.WaitAsync(ct));
                Assert.Equal(2, second.CurrentKeyVersion.Value);
                Assert.Equal(2, observerMaster.Calls);
            }
            finally {
                release.TrySetResult();
                await firstCheck.WaitAsync(ct);
            }
        }
    }

    [Fact]
    public async Task Maintenance_does_not_replace_the_ring_between_save_and_retirement() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int i = 0; i < 50; i++) {
            var store = new RetirementGateStore();
            var clock = new TestClock();
            var observerMaster = new CountingMaster();
            await using ServiceProvider writer = Replica(store, clock, new CountingMaster());
            await using ServiceProvider observer = Replica(store, clock, observerMaster);
            var first = writer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
            var second = observer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
            await first.EnsureInitializedAsync(ct);
            await second.EnsureInitializedAsync(ct);
            var prior = second.Protect("before retirement");
            Task rotate = InScope(writer, rotation => rotation.ForceRotateAsync(ct));
            try {
                Task ready = await Task.WhenAny(store.RetirementStarted.Task, rotate).WaitAsync(ct);
                Assert.Same(store.RetirementStarted.Task, ready);
                Assert.False(await InScope(observer, rotation => rotation.RotateIfNeededAsync(ct)));
                Assert.Equal(1, second.CurrentKeyVersion.Value);
                Assert.Equal(1, observerMaster.Calls);
                Assert.Equal("before retirement", Reveal(second, prior));
            }
            finally {
                store.AllowRetirement.TrySetResult();
                await rotate.WaitAsync(ct);
            }

            Assert.False(await InScope(observer, rotation => rotation.RotateIfNeededAsync(ct)));
            Assert.Equal(2, second.CurrentKeyVersion.Value);
            Assert.Equal("before retirement", Reveal(second, prior));
            Assert.Equal("after retirement", Reveal(second, first.Protect("after retirement")));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reload_publishes_a_new_generation_without_disposing_an_inflight_borrower(bool passive) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int i = 0; i < 50; i++) {
            var store = new InMemoryEncryptionKeyStore();
            var clock = new TestClock();
            await using ServiceProvider writer = Replica(store, clock, new CountingMaster());
            await using ServiceProvider observer = Replica(store, clock, new CountingMaster());
            var first = writer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
            var second = observer.GetRequiredService<ManagedSecretProtector<RotationContext>>();
            await first.EnsureInitializedAsync(ct);
            await second.EnsureInitializedAsync(ct);
            await InScope(writer, rotation => rotation.ForceRotateAsync(ct));

            // Hold the same borrow normal reads acquire, deliberately pausing between acquisition and use.
            ManagedSecretProtector<RotationContext>.ProtectorLease lease = second.BorrowProtector();
            SecretProtector<RotationContext> borrowed = lease.Value;
            using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task reload = passive
                ? InScope(observer, rotation => rotation.RotateIfNeededAsync(cancellation.Token))
                : second.ReloadAsync(cancellation.Token);
            try {
                Assert.Equal(2, second.CurrentKeyVersion.Value);
                cancellation.Cancel();
                Assert.Equal(1, borrowed.CurrentKeyVersion.Value);
                var fromOld = borrowed.Protect("borrowed");
                Assert.Equal("borrowed", Reveal(second, fromOld));
                Assert.False(reload.IsCompleted);
            }
            finally {
                lease.Dispose();
                await reload.WaitAsync(ct);
            }

            Assert.Throws<ObjectDisposedException>(() => borrowed.Protect("after release"));
        }
    }

    [Fact]
    public async Task Shutdown_excludes_new_borrowers_but_waits_for_existing_uses() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var store = new InMemoryEncryptionKeyStore();
        await using ServiceProvider host = Replica(store, new TestClock(), new CountingMaster());
        var protector = host.GetRequiredService<ManagedSecretProtector<RotationContext>>();
        await protector.EnsureInitializedAsync(ct);
        ManagedSecretProtector<RotationContext>.ProtectorLease lease = protector.BorrowProtector();
        SecretProtector<RotationContext> borrowed = lease.Value;
        Task shutdown = protector.DisposeAsync().AsTask();
        try {
            Assert.False(shutdown.IsCompleted);
            Assert.Throws<ObjectDisposedException>(() => protector.Protect("after shutdown starts"));
            borrowed.Protect("in flight");
        }
        finally {
            lease.Dispose();
            await shutdown.WaitAsync(ct);
        }

        Assert.Throws<ObjectDisposedException>(() => borrowed.Protect("after release"));
    }

    private static ServiceProvider Replica(IEncryptionKeyStore store, TimeProvider clock, CountingMaster master) {
        IServiceCollection services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IEncryptionKeyStore>(store);
        services.AddSingleton<IMasterKeyProvider>(master);
        services.AddWiaojSecurity().AddManagedProtector<RotationContext>();
        return services.BuildServiceProvider();
    }

    private static async Task<TResult> InScope<TResult>(ServiceProvider replica, Func<KeyRotationService<RotationContext>, Task<TResult>> action) {
        await using AsyncServiceScope scope = replica.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<KeyRotationService<RotationContext>>());
    }

    private static async Task InScope(ServiceProvider replica, Func<KeyRotationService<RotationContext>, Task> action) {
        await using AsyncServiceScope scope = replica.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<KeyRotationService<RotationContext>>());
    }

    private static string Reveal(ManagedSecretProtector<RotationContext> protector, EncryptedSecret<RotationContext> encrypted) {
        using var value = protector.Unprotect(encrypted);
        return value.Expose(static bytes => Encoding.UTF8.GetString(bytes));
    }

    private sealed class RotationContext : ISecretContext;
    private sealed class TestClock : TimeProvider {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => this._now;
        public void Advance(TimeSpan delta) => this._now += delta;
    }

    private sealed class RetirementGateStore : IEncryptionKeyStore {
        private readonly InMemoryEncryptionKeyStore _inner = new();
        public TaskCompletionSource RetirementStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowRetirement { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<EncryptionKeyRecord>> LoadKeysAsync(string contextName, CancellationToken ct = default) =>
            this._inner.LoadKeysAsync(contextName, ct);

        public Task<EncryptionKeyRecord?> GetKeyAsync(string contextName, int version, CancellationToken ct = default) =>
            this._inner.GetKeyAsync(contextName, version, ct);

        public Task<EncryptionKeyRecord> SaveKeyAsync(EncryptionKeyRecord record, CancellationToken ct = default) =>
            this._inner.SaveKeyAsync(record, ct);

        public Task UpdateWrappedKeyAsync(string contextName, int version, string newWrappedKeyMaterial, CancellationToken ct = default) =>
            this._inner.UpdateWrappedKeyAsync(contextName, version, newWrappedKeyMaterial, ct);

        public async Task RetireKeyAsync(string contextName, int version, CancellationToken ct = default) {
            this.RetirementStarted.TrySetResult();
            await this.AllowRetirement.Task.WaitAsync(ct);
            await this._inner.RetireKeyAsync(contextName, version, ct);
        }
    }

    private sealed class CountingMaster : IMasterKeyProvider {
        private readonly FakeMasterKeyProvider _inner = new();
        private int _calls;
        public int Calls => Volatile.Read(ref this._calls);
        public Func<CancellationToken, Task>? BeforeRead { get; set; }

        public async ValueTask<MasterKey> GetMasterKeyAsync(CancellationToken ct = default) {
            Interlocked.Increment(ref this._calls);
            if(this.BeforeRead is { } hook) {
                await hook(ct);
            }

            ct.ThrowIfCancellationRequested();
            return await this._inner.GetMasterKeyAsync(ct);
        }
    }
}
