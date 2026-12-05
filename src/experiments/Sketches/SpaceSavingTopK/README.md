# Bounded heavy-hitters experiment: Space-Saving

This is a separate non-shipping slice of [#30](https://github.com/wiaoj/libraries/issues/30),
retained as a standalone experiment. See
[Metwally, Agrawal and El Abbadi](https://www.cs.ucsb.edu/research/tech-reports/2005-23)
for Space-Saving. This prototype maintains *candidate intervals* and sorts
their estimates; it does not implement or claim every top-k certification
test from the paper.

## Contract

`SpaceSavingTopK` owns an indexed min-heap and an ordinal dictionary. It keeps
at most K distinct candidate keys; K is 1 through 65,536, and each retained key is
limited to 1 through 256 UTF-16 code units. Keys are immutable strings;
caller controls normalization, case, and semantic identity. No all-input
frequency dictionary is retained (the verification's exact oracle is separate).

- A positive update to a tracked key increases its estimate without changing its
  error. With a free slot, a new key gets `estimate = weight, error = 0`.
- If full, a new positive-weight key replaces the lowest estimate; it starts at
  `estimate = evictedEstimate + weight, error = evictedEstimate`.
  If multiple candidates share the minimum, the ordinally largest key is
  evicted. This tie rule specifies a deterministic victim, not an exact or
  order-independent top K. A zero-weight update is a no-op after key validation.
- Each `SpaceSavingTopK.Candidate` in the snapshot reports `LowerBound = Estimate - Error`. Under the
  accepted insertion-only stream, `LowerBound ≤ exact frequency ≤ Estimate`.
  In a full tracker, an untracked key's true count is at most the current
  minimum estimate. Before the tracker fills, untracked frequency is zero.
  Absence is generally not evidence of zero and an estimate is not a quota,
  billing total, or abuse/security decision.
- `TotalWeight` fits in `UInt64`. Updates that would overflow it throw before
  modifying any state. This deliberately differs from the CMS prototype's
  saturation contract; clamping a candidate estimate without an overflow
  signal could make a finite upper bound false. The accepted prefix keeps its
  bounds; rejection does not count the new event.
- Update takes an expected dictionary lookup plus O(log K) heap repair for
  fixed bounded key lengths. The rank snapshot allocates one independent
  array and costs O(K log K); it is not called during ingestion. O(K) storage
  plus bounded per-key strings. There is no throughput, allocation or
  worst-case hashing claim. Concurrent calls, removals, decay, persistence,
  and merging trackers across shards are outside this contract.

## Example

Illustrative usage after [adding a project reference](../README.md#use-from-another-project):

```csharp
using Wiaoj.Sketches;

var tracker = new SpaceSavingTopK(capacity: 2);
tracker.Add("catalog:shoe", weight: 10);
tracker.Add("catalog:hat", weight: 3);
tracker.Add("catalog:belt", weight: 1);

foreach (var candidate in tracker.Snapshot()) {
    Console.WriteLine($"{candidate.Key}: [{candidate.LowerBound}, {candidate.Estimate}]");
}
// catalog:shoe: [10, 10]
// catalog:belt: [1, 4]
```

Example of why the result is approximate: a K=1 tracker sees weight 100 for A,
then weight 1 for B. Its candidate is B with interval [1,101], while A is still
the true most frequent key and satisfies the untracked upper bound 101. This
is a deliberate, contract-valid error, not an eligibility/decision rule.

## Run the local verifier

```sh
dotnet run --project src/experiments/Sketches/CountMinSketch -c Release
```

In addition to the original CMS verification, the executable checks Space-Saving
against independent exact frequencies and a deliberately linear test oracle.
It checks uniform tie-heavy data, Zipf-like and strongly skewed input, capacity,
weighted updates, explicit eviction, ties, re-admission, snapshot isolation,
and atomic rejection at overflow. It prints empirical exact-ordinal top-K
overlap on fixed input; ties make overlap ordering-dependent, and a low overlap
does not disprove bounds. No measurement is a general recall guarantee.

### Recorded run

Debian GNU/Linux 13 x64, .NET 11.0.0 / SDK 11.0.100, Release, offline.
Three identical runs passed 172,362 Space-Saving checks and the unchanged
18,467 CMS checks per run. Exact-ordinal overlap here compares candidate
membership with exact frequency ordered by descending count and ordinal key.

| Corpus | K | Candidates in exact-ordinal top K | Untracked upper bound |
|---|---:|---:|---:|
| Uniform, 512 keys | 4 | 0 / 4 | 640 |
| Uniform, 512 keys | 16 | 1 / 16 | 160 |
| Zipf-like, 512 keys | 16 | 8 / 16 | 2688 |
| Zipf-like, 512 keys | 64 | 36 / 64 | 488 |
| Four spikes, 512 keys | 16 | 5 / 16 | 206 |

Uniform keys tie on frequency, so exact-ordinal overlap is only one possible
ranking comparison. The spiked corpus retains all four true spikes: each
exceeds the untracked upper bound, while other exact-tied leaders can be
missed. No Top-K allocation, throughput or wall-clock benchmark was run.
The program's allocation diagnostic applies to the unchanged CMS only.

## Relation to the Count-Min Sketch

The tracker receives keys directly from the input stream. CMS only estimates a
supplied key's frequency and cannot enumerate unseen keys or recover an evicted
candidate. Both structures should not be enabled implicitly: Space-Saving alone
is sufficient to report bounded candidate intervals for this use case. If a
real consumer already requires CMS point estimates, a separate follow-up may
rescore **only the candidates it has** and evaluate whether the extra cost
reduces error or changes rank; it cannot raise candidate recall by inventing
missing keys. This experiment does not integrate, roll out or expose that as a
product API.
