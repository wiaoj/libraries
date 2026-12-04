namespace Wiaoj.WellKnown.Discovery;

/// <summary>
/// Caches fetched metadata documents by URL and document type, for as long as their response allowed and no longer.
/// </summary>
/// <remarks>
/// <para>
/// Shared by every <see cref="OAuthDiscoveryClient"/> resolved from one container, because typed clients are created per
/// use. Concurrent requests for a document that is not cached share one fetch; a failed fetch is not cached, so the next
/// request tries again.
/// </para>
/// <para>
/// The shared fetch does not observe any one caller's cancellation — one caller giving up must not fail the others —
/// but each caller stops waiting when its own token is cancelled. A shared refresh has an independent whole-document
/// deadline and holds one local admission slot until the producer actually stops, even if its waiters already timed out.
/// </para>
/// </remarks>
internal sealed class DiscoveryDocumentCache {
    private readonly Dictionary<CacheKey, Entry> _entries = new();
    private readonly int _maxConcurrentRefreshes;
    private readonly TimeSpan _refreshTimeout;
    private int _retainedCount;
    private int _activeRefreshes;

    public DiscoveryDocumentCache(OAuthDiscoveryOptions options, TimeProvider timeProvider) {
        options.Validate();
        this.Options = options;
        this.TimeProvider = timeProvider;
        this._maxConcurrentRefreshes = options.MaxConcurrentRefreshes;
        this._refreshTimeout = options.RefreshTimeout;
    }

    public OAuthDiscoveryOptions Options { get; }

    public TimeProvider TimeProvider { get; }

    internal int Count {
        get {
            lock(this._entries) {
                return this._entries.Count;
            }
        }
    }

    /// <summary>
    /// Returns the cached document for <paramref name="url"/> while it is fresh, or fetches it.
    /// </summary>
    /// <param name="url">The document's URL; different metadata types are cached separately.</param>
    /// <param name="fetch">Fetches the document and says how long it may be cached.</param>
    /// <param name="refreshIfOlderThan">When set, a cached document fetched longer ago than this is fetched again even while fresh.</param>
    /// <param name="cancellationToken">Stops this caller waiting.</param>
    public Task<T> GetAsync<T>(
        Uri url,
        Func<CancellationToken, Task<(T Document, TimeSpan Freshness)>> fetch,
        TimeSpan? refreshIfOlderThan,
        CancellationToken cancellationToken) where T : class =>
        this.GetAsync(url, expectedIdentifier: null, fetch, refreshIfOlderThan, cancellationToken);

    // An OIDC lookup validates an exact issuer. Distinct requested issuer strings can derive the same URL.
    public async Task<T> GetAsync<T>(
        Uri url,
        string? expectedIdentifier,
        Func<CancellationToken, Task<(T Document, TimeSpan Freshness)>> fetch,
        TimeSpan? refreshIfOlderThan,
        CancellationToken cancellationToken) where T : class {

        cancellationToken.ThrowIfCancellationRequested();
        CacheKey key = new(url.AbsoluteUri, typeof(T), expectedIdentifier);
        DateTimeOffset now = this.TimeProvider.GetUtcNow();
        Entry entry;
        bool ownsFetch;

        lock(this._entries) {
            if(this._entries.TryGetValue(key, out Entry? existing) && existing.Cached is null) {
                entry = existing;
                ownsFetch = false;
            } else if(existing?.Cached is { } cached && now < cached.ExpiresAt &&
                      (refreshIfOlderThan is not { } age || now - cached.FetchedAt < age)) {
                return (T)cached.Document;
            } else {
                if(this._activeRefreshes >= this._maxConcurrentRefreshes) {
                    throw new OAuthDiscoveryException(OAuthDiscoveryFailure.RefreshSaturated,
                        "The local metadata refresh limit is reached. No additional request was started.");
                }

                entry = new();
                this._entries[key] = entry;
                if(existing is not null) this._retainedCount--;
                this._activeRefreshes++;
                ownsFetch = true;
            }
        }

        // Publish ownership first. Never call user or HTTP code while holding the cache lock.
        if(ownsFetch) {
            _ = this.FetchAndCompleteAsync(key, entry, fetch);
        }

        return (T)(await entry.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false)).Document;
    }

    /// <summary>Forgets every cached document.</summary>
    public void Clear() {
        lock(this._entries) {
            this._entries.Clear();
            this._retainedCount = 0;
            // Producers still own their slots until they finish, even across a cache clear.
        }
    }

    private async Task FetchAndCompleteAsync<T>(CacheKey key, Entry entry,
        Func<CancellationToken, Task<(T Document, TimeSpan Freshness)>> fetch) where T : class {

        Fetched fetched;
        try {
            long started = this.TimeProvider.GetTimestamp();
            using CancellationTokenSource workCancellation = new();
            using CancellationTokenSource deadlineCancellation = new();
            Task deadline = Task.Delay(this._refreshTimeout, this.TimeProvider, deadlineCancellation.Token);
            Task<Fetched> work = Task.Run(async () => {
                // Do not run user/HTTP code inline on the first waiter's thread.
                CancellationToken token = workCancellation.Token;
                token.ThrowIfCancellationRequested();
                T document;
                TimeSpan freshness;
                try {
                    (document, freshness) = await fetch(token).ConfigureAwait(false);
                } catch(Exception error) when(this.TimeProvider.GetElapsedTime(started) >= this._refreshTimeout) {
                    // A delayed timer callback must not let any late producer outcome win the deadline.
                    throw TimeoutError(error);
                }
                if(this.TimeProvider.GetElapsedTime(started) >= this._refreshTimeout) throw TimeoutError();

                DateTimeOffset fetchedAt = this.TimeProvider.GetUtcNow();
                TimeSpan lifetime = freshness > this.Options.MaxCacheDuration ? this.Options.MaxCacheDuration : freshness;
                return new Fetched(document, fetchedAt, fetchedAt + lifetime);
            });

            if(await Task.WhenAny(work, deadline).ConfigureAwait(false) == deadline) {
                // Wake waiters before dispatching cancellation, which custom handlers can ignore or delay.
                PublishError(entry, TimeoutError());
                Task cancel = workCancellation.CancelAsync();
                try {
                    await Task.WhenAll(cancel, work).ConfigureAwait(false);
                } catch(Exception) {
                    // The shared deadline was already published. Observe both producer and cancellation failures.
                }
                this.ForgetInFlight(key, entry);
                return;
            }

            deadlineCancellation.Cancel();
            fetched = await work.ConfigureAwait(false);
        } catch(OperationCanceledException error) {
            this.ForgetInFlight(key, entry);
            entry.Completion.TrySetCanceled(error.CancellationToken);
            return;
        } catch(Exception error) {
            this.ForgetInFlight(key, entry);
            PublishError(entry, error);
            return;
        }

        lock(this._entries) {
            this._activeRefreshes--;
            if(this.IsCurrent(key, entry)) {
                if(fetched.ExpiresAt <= fetched.FetchedAt) {
                    this._entries.Remove(key);
                } else {
                    entry.Cached = fetched;
                    this._retainedCount++;
                    this.Evict(fetched.FetchedAt);
                }
            }
        }

        entry.Completion.TrySetResult(fetched);
    }

    private static OAuthDiscoveryException TimeoutError() =>
        TimeoutError(innerException: null);

    private static OAuthDiscoveryException TimeoutError(Exception? innerException) =>
        new(OAuthDiscoveryFailure.RefreshTimedOut, "The metadata refresh exceeded its whole-document deadline.", innerException);

    private static void PublishError(Entry entry, Exception error) {
        if(entry.Completion.TrySetException(error)) {
            // Every caller may have abandoned its wait. Always observe the shared failure.
            _ = entry.Completion.Task.Exception;
        }
    }

    private void ForgetInFlight(CacheKey key, Entry entry) {
        lock(this._entries) {
            this._activeRefreshes--;
            if(this.IsCurrent(key, entry)) {
                this._entries.Remove(key);
            }
        }
    }

    private bool IsCurrent(CacheKey key, Entry entry) =>
        this._entries.TryGetValue(key, out Entry? current) && ReferenceEquals(current, entry);

    // Called under the cache lock. A pending entry never participates in eviction.
    private void Evict(DateTimeOffset now) {
        while(this._retainedCount > this.Options.MaxCachedDocuments) {
            CacheKey? oldestKey = null;
            DateTimeOffset oldestTime = DateTimeOffset.MaxValue;
            foreach((CacheKey key, Entry entry) in this._entries) {
                if(entry.Cached is not { } cached) {
                    continue;
                }

                if(cached.ExpiresAt <= now) {
                    oldestKey = key;
                    break;
                }

                if(oldestKey is null || cached.FetchedAt < oldestTime) {
                    oldestKey = key;
                    oldestTime = cached.FetchedAt;
                }
            }

            if(oldestKey is not { } keyToEvict || !this._entries.Remove(keyToEvict)) {
                // If accounting and the entries ever disagree, stop without decrementing or spinning.
                return;
            }

            this._retainedCount--;
        }
    }

    private readonly record struct CacheKey(string Url, Type DocumentType, string? ExpectedIdentifier);

    private sealed record Fetched(object Document, DateTimeOffset FetchedAt, DateTimeOffset ExpiresAt);

    private sealed class Entry {
        public TaskCompletionSource<Fetched> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Fetched? Cached { get; set; }
    }
}
