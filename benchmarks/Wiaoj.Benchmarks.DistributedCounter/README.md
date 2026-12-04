# DistributedCounter benchmarks

Use the .NET SDK pinned by the repository. The project is not packaged.

```shell
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- --list flat
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- --filter '*CounterKeyLookup*' '*CounterBatchRead*' --job Dry
```

`--job Dry` checks startup and scenario correctness, not performance. Omit it
for a measured run. Keep BenchmarkDotNet's environment, runtime and job columns
with any reported results; do not compare allocations or throughput across
unmatched machines or workloads.

- **CounterKey lookup:** All cases retrieve the same ordinal-keyed dictionary
  value. The two span-input cases compare materializing a string from the same
  span with querying the typed dictionary via alternate lookup. The existing
  string case is a separate reference for callers who already own a key.
- **Batch read:** Pre-seeded, warmed `GetValuesAsync` against the built-in
  in-memory storage, at 1, 16 and 128 keys. This measures the whole public call,
  including result and grouping allocations, not just the rented buffers.
  There is no promise that the whole result-producing path allocates 0 bytes.
