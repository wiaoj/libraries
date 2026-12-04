# Count-Min Sketch experiment

This is a non-packable, single-threaded prototype for [#30](https://github.com/wiaoj/libraries/issues/30).
It is not in the main solution, has no production consumers, and is not a release or a completed heavy-hitters feature.
It takes the first, standard insertion-only slice of the [Count-Min Sketch paper](https://dimacs.rutgers.edu/~graham/pubs/papers/cmencyc.pdf).

## Run the deterministic verification

From the repository root with the SDK pinned in `global.json`:

```sh
dotnet run --project experiments/CountMinSketch -c Release
```

The executable fails on a contract mismatch. It compares estimates with an exact
frequency table on uniform and skewed synthetic byte keys, across three widths
and fixed depth. It verifies overlapping key spaces with disjoint event contributions ingested into
three distinct shards and merges the resulting state (rather than querying each
sketch and adding estimates). No live data, Redis, external target or shared
storage is used.

## Surface and state

Illustrative usage of the internal prototype (not a package API):

```csharp
var a = new CountMinSketch(width: 1024, depth: 5, seed: 42);
var b = new CountMinSketch(width: 1024, depth: 5, seed: 42);
a.Add("catalog:shoe"u8, 12);
b.Add("catalog:shoe"u8, 3);
a.Merge(b);
ulong approximate = a.Estimate("catalog:shoe"u8); // 15 in this one-key example
```

- Each `Add` increments every row by the nonnegative unsigned weight. A zero
  weight is a no-op. Empty byte strings are valid keys; text normalization,
  case, and encoding belong to the caller. The sketch does not copy or retain
  key bytes and cannot tell whether a key ever appeared.
- Dimensions must be positive, depth at most 64, and the matrix at most
  8,388,608 counters (64 MiB of cells, plus object/seed overhead). Validation
  precedes allocation; it does not promise that every supported shape can
  be allocated on a particular machine. Width 1 is legal but all keys collide.
- The seeded [platform XXH64 implementation](https://learn.microsoft.com/en-us/dotnet/api/system.io.hashing.xxhash64.hashtouint64)
  maps each row via a different seed. Construction derives distinct seeds with
  a domain-separated SHA-256 expansion of the explicit seed and row index.
  This is engineering domain separation for a reproducible hash family, not
  proof that XXH64 is a universal family or that adversarial keys are safe.
  SHA-256 is not on the Add/Estimate hot path.
- Results are the minimum across the rows. Before saturation, for an
  insertion-only stream they cannot undercount a key's recorded weight, and
  cannot exceed total weight. They can overcount, even for absent keys.
  Buckets and total saturate at `UInt64.MaxValue` rather than wrapping.
  `TotalSaturated` becomes sticky once total weight exceeds that bound;
  reaching the exact maximum without overflow does not set it. Any bucket
  at the maximum is capped, and this API cannot distinguish larger true
  values or a collision that drives an estimate to the cap.
- Merge requires identical dimensions and explicit seed; this prototype has
  one algorithm/seed schedule and no persisted interchange format. Validated
  merge saturating-adds corresponding buckets and combines the total overflow
  flag, does not mutate the source, rejects self-merge and is **not idempotent**.
  Supply disjoint event contributions, not overlapping/replayed snapshots.
  Merging compatible shards matches monolithic insertion, even with capped
  counters; future conservative update must prove its own merge semantics.
- Add/Estimate perform one key hash per row, so their CPU work grows with both
  depth and key length. Merge is linear in cell count. The matrix owns managed
  storage; nothing in this slice is pooled, pinned, thread-safe or persisted.

## Evidence, not guarantees

The verification prints nearest-rank p50/p95 and max **absolute over-count**
over 1,024 present and 128 absent synthetic keys. Uniform contributions have
unit weights; skewed rank uses integer weights proportional to `4096 / (rank+1)`.
Only one deterministic seed is reported. Increasing a width by an exact factor
here can only refine the old modulo buckets while keeping identical row seeds;
that monotonicity check is not a confidence level. Distribution and dimensional
theory relate epsilon and delta to appropriate independent universal families.
This prototype exposes no numerical confidence or formal epsilon bound for its
concrete seed scheme or for adversarial input. Do not use estimates for hard
quotas, blocking, abuse decisions, billing, or authoritative counters.

The executable also reports same-thread managed bytes for warmed Add/Estimate
calls on a fixed key. Construction, input setup and logging are excluded. This
is a diagnostic, not a microbenchmark, collection count, concurrency result or
general zero-allocation claim. Optional measured results can be reproduced by
running in Release and reporting SDK, OS, architecture and scope together.

### Recorded run

Debian GNU/Linux 13, x64, .NET 11.0.0 / SDK 11.0.100, Release,
System.IO.Hashing 11.0.0. Three consecutive offline executions each passed
18,467 checks and printed the following identical sample results (depth 5,
seed 20261204):

| Input | Width | p50 | p95 | Max |
|---|---:|---:|---:|---:|
| Uniform | 64 | 77 | 105 | 133 |
| Uniform | 256 | 14 | 28 | 42 |
| Uniform | 1024 | 0 | 7 | 14 |
| Skewed | 64 | 994 | 1876 | 3192 |
| Skewed | 256 | 98 | 301 | 1106 |
| Skewed | 1024 | 0 | 35 | 98 |

Measured same-thread managed bytes were 0 for Add and 0 for Estimate, over
262,144 calls per path after separate warmup. This is a fixed-key diagnostic
on this host, not a throughput or allocation acceptance guarantee.

## Deliberately deferred

1. **Top-K candidates:** a CMS query estimates the count of a key supplied by
   the caller; it cannot enumerate or discover keys. Add an independently
   bounded candidate tracker (for example, deterministic Space-Saving with a
   stable tie-break), then optionally score its candidates with CMS. Test
   capacity, replacement, ties, false positives/negatives and recall against
   exact counts. Candidate objects and their byte identity/ownership need
   explicit limits. Do not advertise mergeable Top-K until candidate-set
   merge and partitioned accuracy are tested independently.
2. Conservative updates and time decay/windows require their own aggregation
   and overflow/epoch semantics. Do not reuse this cellwise merge blindly.
3. Concurrency, pooling, persistence, DI, solution wiring, packaging and
   any full BenchmarkDotNet allocation/throughput claims are future choices,
   not part of this prototype.
