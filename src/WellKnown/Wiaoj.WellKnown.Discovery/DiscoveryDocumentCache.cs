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
/// but each caller stops waiting when its own token is cancelled. The fetch is bounded by the HttpClient's timeout.
/// The retention limit applies to completed documents, not to distinct URLs currently being fetched.
/// </para>
/// </remarks>
internal sealed class DiscoveryDocumentCache(OAuthDiscoveryOptions options, TimeProvider timeProvider) {
    private readonly Dictionary<CacheKey, Entry> _entries = new();
    private int _retainedCount;

    public OAuthDiscoveryOptions Options { get; } = options;

    public TimeProvider TimeProvider { get; } = timeProvider;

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

        CacheKey key = new(url.AbsoluteUri, typeof(T), expectedIdentifier);
        DateTimeOffset now = this.TimeProvider.GetUtcNow();
        Entry entry;
        bool ownsFetch = false;

        lock(this._entries) {
            if(this._entries.TryGetValue(key, out Entry? existing)) {
                if(existing.Cached is not { } cached) {
                    entry = existing;
                } else if(now < cached.ExpiresAt && (refreshIfOlderThan is not { } age || now - cached.FetchedAt < age)) {
                    return (T)cached.Document;
                } else {
                    entry = new();
                    this._entries[key] = entry;
                    this._retainedCount--;
                    ownsFetch = true;
                }
            } else {
                entry = new();
                this._entries.Add(key, entry);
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
        }
    }

    private async Task FetchAndCompleteAsync<T>(CacheKey key, Entry entry,
        Func<CancellationToken, Task<(T Document, TimeSpan Freshness)>> fetch) where T : class {

        Fetched fetched;
        try {
            (T document, TimeSpan freshness) = await fetch(CancellationToken.None).ConfigureAwait(false);
            DateTimeOffset fetchedAt = this.TimeProvider.GetUtcNow();
            TimeSpan lifetime = freshness > this.Options.MaxCacheDuration ? this.Options.MaxCacheDuration : freshness;
            fetched = new Fetched(document, fetchedAt, fetchedAt + lifetime);
        } catch(OperationCanceledException error) {
            this.ForgetInFlight(key, entry);
            entry.Completion.SetCanceled(error.CancellationToken);
            return;
        } catch(Exception error) {
            this.ForgetInFlight(key, entry);
            entry.Completion.SetException(error);
            // All waiters may have independently abandoned the shared task.
            // Observe the error without changing what a surviving waiter receives.
            _ = entry.Completion.Task.Exception;
            return;
        }

        lock(this._entries) {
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

        entry.Completion.SetResult(fetched);
    }

    private void ForgetInFlight(CacheKey key, Entry entry) {
        lock(this._entries) {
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
