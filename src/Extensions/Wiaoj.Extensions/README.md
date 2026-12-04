# Wiaoj.Extensions

General-purpose extensions for collections, strings, numeric values, time, and
randomness. TimeSpan helpers include composition-friendly units and jitter for
backoff; timing helpers also support TimeProvider when a testable clock matters.

The package builds on Wiaoj.Primitives and Wiaoj.Preconditions and does not
require a service collection.

## TimeSpan jitter

`TimeSpan.FromSeconds(5).WithJitter(Jitter.Medium)` applies a factor within
10% of the input. The random factor comes from `Random.Shared.NextDouble(-1.0, 1.0)`
and is sampled in `[-1.0, 1.0)`: the lower endpoint is possible and the upper
endpoint is not sampled. The calculation still handles both exact endpoints
when supplied deterministically in tests. The result is represented in ticks,
so the sample interval is not a statement about exact result rounding.

Negative inputs clamp to `TimeSpan.Zero` even when jitter is disabled. Zero jitter
preserves nonnegative inputs exactly. Values above `TimeSpan.MaxValue` saturate
instead of wrapping. No retry policy or scheduler is implied by the helper.
