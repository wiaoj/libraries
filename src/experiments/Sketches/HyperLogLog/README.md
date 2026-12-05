# HyperLogLog experiment

Issue [#29](https://github.com/wiaoj/libraries/issues/29) asks for approximate
distinct counting. The dense, mergeable algorithm is a public type in the
[source-only Sketches project](../README.md); it has no persistence contract.
Run its verifier from the repository root:

```sh
dotnet run --project src/experiments/Sketches/HyperLogLog -c Release
```

## Example

Reference [the project](../README.md#use-from-another-project) to run this code:

```csharp
using Wiaoj.Sketches;

var east = new HyperLogLog(precision: 12, seed: 42);
var west = new HyperLogLog(precision: 12, seed: 42);
east.Add("catalog:shoe"u8);
west.Add("catalog:shoe"u8);
west.Add("catalog:hat"u8);
east.Merge(west);
double estimatedDistinct = east.Estimate(); // approximately 2
```

## Contract

- **Add** accepts a byte span (including a zero-length value); it stores only the largest rank seen in one register. The same bytes produce the same rank, so exact duplicate additions do not change the result. Callers own input normalization; text and object identities are not inferred.
- **Estimate** returns a floating-point estimate, not an exact count or ordering. It uses the [classic harmonic estimator](https://dmtcs.episciences.org/en/articles/3545) and the small-range linear-counting correction. Precision 4–18 allocates 16–262,144 one-byte registers, excluding object headers. The trial precision 12 uses 4,096 bytes. The theoretical asymptotic relative standard error is about `1.04 / sqrt(2^p)` (1.625% at precision 12) under uniform hashing; it is not a worst-case bound. No cardinality claims are made near 64-bit hash-space saturation.
- **Merge** computes union by register-wise maximum and does not modify the source. Both sketches must use the same precision and same signed seed with the fixed XXH64 hash. It handles overlapping inputs and rejects incompatible settings before changing the destination. The non-cryptographic hash is for benign distributions, not a security or adversarial-counting guarantee.
- **Clear** resets the register buffer for reuse. Operations, including read/merge, must not overlap on an instance; no locking, process coordination or persistence is provided.

The seeded tests use synthetic fixed-width integer keys. They cover accuracy regression bounds, duplicate and empty values, clear/reuse, exact register equivalence after overlapping split/merge, and rejected compatibility parameters. They are not a throughput benchmark or proof across data distributions. Sparse mode, SIMD, concurrency, and product integration remain outside this retained experiment.
