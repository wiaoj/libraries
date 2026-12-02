# HTTP pagination diagnostic benchmark

Run `dotnet run --project benchmarks/Wiaoj.Benchmarks.Http -c Release`.
The optional `--profile` flag separates query preparation, path parsing and one URI write.

Legacy files freeze the pre-adoption production implementations from libraries commit 02a47e1;
only the namespace and offset helper visibility were changed. They are benchmark fixtures, not
production implementations. The candidate uses the same public HTTP composition path as Pagination.
The frozen Int32 callback now explicitly adapts the modern Int64 metadata; benchmark pages remain small
and representable, preserving the original arithmetic/workload rather than benchmarking the migration.
Safe ASCII output is checked for equality before measurement. Inputs have 3 or 40 decoded, single-value
pairs and no existing page key; repeated/reserved inputs have different corrected semantics and are
covered by tests rather than presented as equivalent workloads.

This is an in-process diagnostic, not BenchmarkDotNet: one second of independent warmup per action,
seven medians of 10,000 operations, current-thread allocation, no HTTP transport. Query collection setup
is excluded; candidate query/reference preparation and all four final URIs/Link output are included.
Timing includes delegates and is sensitive to JIT/tiering and host activity; no statistical speedup claim.

Observed .NET 11 Windows x64 run:

| Pairs | Legacy ns/op | HTTP ns/op | Legacy B/op | HTTP B/op |
| --- | ---: | ---: | ---: | ---: |
| 3 | 799.2 | 903.8 | 3664 | 1808 |
| 40 | 7502.5 | 7609.3 | 24912 | 12776 |

Allocation fell about 49–51%; this run shows a small-input CPU cost and near-parity for the larger case,
not a universal throughput improvement. The first immutable edit chain was substantially slower; direct
replacement formatting removed its intermediate query/reference allocations. Retain correctness and
allocation tests when changing this path and use BenchmarkDotNet for stronger throughput conclusions.
