namespace Wiaoj.RateLimiting.Internal;

/// <summary>One concurrency-limited rule inside <see cref="ConcurrencyReservations"/>.</summary>
/// <param name="index">Rule index in the policy tree.</param>
/// <param name="limit">Permit and active-key limits for the rule.</param>
internal sealed class Scope(int index, ConcurrencySettings limit) {
    internal int Index { get; } = index;
    internal ConcurrencySettings Limit { get; } = limit;
    internal Dictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);
}
