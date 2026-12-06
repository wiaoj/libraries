using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Concurrency;
using Wiaoj.Primitives;

namespace Wiaoj.Security;

/// <summary>A thread-safe, lazy, hot-reloadable singleton wrapper around <see cref="SecretProtector{TContext}"/>.</summary>
/// <remarks>
/// Reload publishes a freshly loaded generation atomically. Calls that have borrowed an earlier generation
/// finish before that generation is disposed; new calls use the replacement without waiting for those borrowers.
/// </remarks>
/// <typeparam name="TContext">The phantom type representing the secret domain context.</typeparam>
public sealed class ManagedSecretProtector<TContext> : ISecretProtector<TContext>, ISubkeyDeriver<TContext>, IDisposable, IAsyncDisposable
    where TContext : ISecretContext {

    private readonly object _generationGate = new();
    private Generation _generation;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    private readonly DisposeState _disposeState = new();

    /// <summary>Creates a managed protector with a lazily loaded key ring.</summary>
    /// <param name="lazy">The lazy evaluator that produces the inner protector.</param>
    /// <param name="scopeFactory">The service scope factory used to resolve scoped loaders during reload.</param>
    public ManagedSecretProtector(AsyncLazy<SecretProtector<TContext>> lazy, IServiceScopeFactory scopeFactory) {
        this._generation = new(lazy);
        this._scopeFactory = scopeFactory;
    }

    /// <summary>Gets whether the current generation has been initialized.</summary>
    public bool IsInitialized {
        get {
            lock(this._generationGate) {
                return this._generation.Lazy.IsValueCreated;
            }
        }
    }

    /// <summary>Ensures the inner protector is initialized.</summary>
    /// <param name="cancellationToken">The cancellation token for initialization.</param>
    /// <returns>A value task for initialization.</returns>
    public async ValueTask EnsureInitializedAsync(CancellationToken cancellationToken = default) {
        using ProtectorLease lease = this.BorrowProtector();
        await lease.GetValueAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public KeyVersion CurrentKeyVersion {
        get {
            using ProtectorLease lease = this.BorrowProtector();
            return lease.Value.CurrentKeyVersion;
        }
    }

    /// <inheritdoc/>
    public EncryptedSecret<TContext> Protect(ReadOnlySpan<byte> plainSecret) {
        using ProtectorLease lease = this.BorrowProtector();
        return lease.Value.Protect(plainSecret);
    }

    /// <inheritdoc/>
    public EncryptedSecret<TContext> Protect(string plainText) {
        using ProtectorLease lease = this.BorrowProtector();
        return lease.Value.Protect(plainText);
    }

    /// <inheritdoc/>
    public Secret<byte> Unprotect(in EncryptedSecret<TContext> encrypted) {
        using ProtectorLease lease = this.BorrowProtector();
        return lease.Value.Unprotect(encrypted);
    }

    /// <inheritdoc/>
    public bool NeedsRotation(in EncryptedSecret<TContext> encrypted) {
        using ProtectorLease lease = this.BorrowProtector();
        return lease.Value.NeedsRotation(encrypted);
    }

    /// <inheritdoc/>
    public EncryptedSecret<TContext> Rotate(in EncryptedSecret<TContext> encrypted) {
        using ProtectorLease lease = this.BorrowProtector();
        return lease.Value.Rotate(encrypted);
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<KeyVersion> KeyVersions {
        get {
            using ProtectorLease lease = this.BorrowProtector();
            return lease.Value.KeyVersions;
        }
    }

    /// <inheritdoc/>
    public void DeriveSubkey(KeyVersion version, ReadOnlySpan<byte> purpose, Span<byte> destination) {
        using ProtectorLease lease = this.BorrowProtector();
        lease.Value.DeriveSubkey(version, purpose, destination);
    }

    /// <summary>Loads and publishes a new ring, then waits for borrowers of the old ring before disposing it.</summary>
    /// <param name="cancellationToken">Cancellation is observed before publication; retirement completes once published.</param>
    /// <returns>A task for the reload operation.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when this protector has been disposed.</exception>
    public Task ReloadAsync(CancellationToken cancellationToken = default) =>
        ReloadCoreAsync(refresh: null, cancellationToken);

    internal Task RefreshIfNewerAsync(
        int observedVersion, IReadOnlyList<EncryptionKeyRecord> records, CancellationToken cancellationToken) =>
        ReloadCoreAsync((observedVersion, records), cancellationToken);

    private async Task ReloadCoreAsync(
        (int Version, IReadOnlyList<EncryptionKeyRecord> Records)? refresh, CancellationToken cancellationToken) {
        this._disposeState.ThrowIfDisposingOrDisposed(nameof(ManagedSecretProtector<TContext>));
        await this._reloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            this._disposeState.ThrowIfDisposingOrDisposed(nameof(ManagedSecretProtector<TContext>));
            Generation old = this._generation;
            if(refresh is { } observed &&
                (!old.Lazy.IsValueCreated ||
                 (await old.Lazy.GetValueAsync(cancellationToken).ConfigureAwait(false)).CurrentKeyVersion.Value >= observed.Version)) {
                return;
            }

            AsyncLazy<SecretProtector<TContext>> newLazy = new(async innerCt => {
                await using AsyncServiceScope scope = this._scopeFactory.CreateAsyncScope();
                KeyRingLoader<TContext> loader = scope.ServiceProvider.GetRequiredService<KeyRingLoader<TContext>>();
                KeyRing<TContext> ring = refresh is { } snapshot
                    ? await loader.LoadSnapshotAsync(snapshot.Records, innerCt).ConfigureAwait(false)
                    : await loader.LoadAsync(innerCt).ConfigureAwait(false);
                return new SecretProtector<TContext>(ring);
            });
            bool published = false;
            try {
                SecretProtector<TContext> replacement = await newLazy.GetValueAsync(cancellationToken).ConfigureAwait(false);
                if(refresh is { } minimum && replacement.CurrentKeyVersion.Value < minimum.Version) {
                    cancellationToken.ThrowIfCancellationRequested();
                    return;
                }

                Task drain;
                lock(this._generationGate) {
                    cancellationToken.ThrowIfCancellationRequested();
                    this._disposeState.ThrowIfDisposingOrDisposed(nameof(ManagedSecretProtector<TContext>));
                    this._generation = new(newLazy);
                    published = true;
                    drain = old.Drain();
                }

                await drain.ConfigureAwait(false);
                await old.Lazy.DisposeAsync().ConfigureAwait(false);
            }
            finally {
                if(!published) {
                    await newLazy.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally {
            this._reloadLock.Release();
        }
    }

    /// <summary>Prevents new borrows and asynchronously disposes the ring after existing borrowers finish.</summary>
    /// <returns>A value task for disposal.</returns>
    public async ValueTask DisposeAsync() {
        bool ownsDisposal;
        lock(this._generationGate) {
            ownsDisposal = this._disposeState.TryBeginDispose();
        }

        if(!ownsDisposal) {
            await this._disposeState.WaitForDisposedAsync().ConfigureAwait(false);
            return;
        }

        // Leave the managed semaphore available for waiters that passed the initial disposal
        // check; they reject the disposed state after acquisition and release it safely.
        await this._reloadLock.WaitAsync().ConfigureAwait(false);
        try {
            Generation generation = this._generation;
            Task drain;
            lock(this._generationGate) {
                drain = generation.Drain();
            }
            await drain.ConfigureAwait(false);
            await generation.Lazy.DisposeAsync().ConfigureAwait(false);
        }
        finally {
            this._disposeState.SetDisposed();
            this._reloadLock.Release();
        }
    }

    /// <summary>Synchronously disposes the protector after existing borrowers finish.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    internal ProtectorLease BorrowProtector() {
        lock(this._generationGate) {
            this._disposeState.ThrowIfDisposingOrDisposed(nameof(ManagedSecretProtector<TContext>));
            Generation active = this._generation;
            active.Borrowers++;
            return new(this, active);
        }
    }

    internal sealed class Generation(AsyncLazy<SecretProtector<TContext>> lazy) {
        internal AsyncLazy<SecretProtector<TContext>> Lazy { get; } = lazy;
        internal int Borrowers { get; set; }
        internal TaskCompletionSource? Drained { get; private set; }

        // Must be called once, under the parent's gate, only after new borrows are excluded.
        internal Task Drain() => this.Borrowers == 0
            ? Task.CompletedTask
            : (this.Drained = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    internal readonly struct ProtectorLease(ManagedSecretProtector<TContext> owner, Generation generation) : IDisposable {
        internal SecretProtector<TContext> Value => this.GetValueAsync(default).GetAwaiter().GetResult();
        internal ValueTask<SecretProtector<TContext>> GetValueAsync(CancellationToken cancellationToken) =>
            generation.Lazy.GetValueAsync(cancellationToken);

        public void Dispose() {
            lock(owner._generationGate) {
                if(--generation.Borrowers == 0) {
                    generation.Drained?.TrySetResult();
                }
            }
        }
    }
}
