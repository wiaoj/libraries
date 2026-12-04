# DistributedCounter benchmarks

Use the .NET SDK pinned by the repository. The project is not packaged.
This project pins the published BenchmarkDotNet 0.16.0-preview.1, which
[adds .NET 11 support](https://github.com/dotnet/BenchmarkDotNet/releases/tag/v0.16.0-preview.1).
Local package versions also follow the preview's Roslyn analyzer dependency.
They apply only to this non-packable project and its generated benchmark
project. Other benchmark versions and the target framework are unchanged.

```shell
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- --list flat
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- --filter '*CounterKeyLookup*' '*CounterBatchRead*' --job Dry
```

`--job Dry` checks startup and scenario correctness, not performance. Omit it
for a measured run. Keep BenchmarkDotNet's environment, runtime and job columns
with any reported results; do not compare allocations or throughput across
unmatched machines or workloads.

- **CounterKey lookup:** All cases retrieve the same ordinal-keyed dictionary
  value. Span-input cases compare materializing a string, the built-in
  `Dictionary<string, long>` alternate lookup, and typed CounterKey alternate
  lookup using the same unallocated span and cardinality. The existing string
  case is a separate reference for callers who already own a key.
- **Batch read:** Pre-seeded, warmed `GetValuesAsync` against the built-in
  in-memory storage, at 1, 16 and 128 keys. This measures the whole public call,
  including result and grouping allocations, not just the rented buffers.
  There is no promise that the whole result-producing path allocates 0 bytes.

## Completed work under one hot key

```shell
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- --filter '*CompletedCounterWorkload*'
```

The two strategies each perform 4,096 increments per invocation on one hot
key, using 1, 4 or 16 workers on the same process and in-memory storage. The
immediate path waits for every write; the buffered path includes its final
flush. Both read the backing counter and verify the exact committed total
before returning. This compares completed work, not just buffered enqueue.
BenchmarkDotNet normalizes by 4,096 logical increments, including the cost of
worker scheduling, storage read, and buffering/flush where applicable.

This is not Redis/network performance, a multi-host sustained throughput
measurement, or a hard 100,000-operations/second target. The separate real
Redis fault suite verifies cross-process correctness, not an SLA. CounterKey
formatting itself is not measured by the lookup benchmark.
