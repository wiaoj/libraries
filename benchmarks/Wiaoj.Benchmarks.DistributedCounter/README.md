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
  The service rents scratch key/value arrays, not the caller-owned result
  dictionary. Setup validates the result cardinality and every seeded value
  before measurement.

To collect measured public batch results in isolation:

```shell
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- --filter '*CounterBatchRead*' --job Short
```

The targeted workflow also measures these three batch sizes with `Short`.
Compare the `Allocated` managed bytes per public batch separately from the
Gen0/Gen1/Gen2 collection columns; a zero or absent collection count does not
mean zero managed allocation. This is a warmed in-memory baseline, not a
Redis allocation measurement or a pass/fail allocation target.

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
Redis fault suite verifies cross-process correctness, not an SLA.

## CounterKey formatting (not lookup)

```shell
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- --filter '*CounterKeyFormatting*'
```

Four paths format preconstructed ASCII and multibyte Unicode keys into
exact-size, reused UTF-16 or UTF-8 destinations. Compare only within the same
encoding and input: typed CounterKey vs BCL copy/encoding. Global setup checks
the exact written characters or bytes and the length before measurement.
Parsing, validation, key construction, buffer allocation and strings returned
by other APIs are outside the measurement. Inspect MemoryDiagnoser's allocation
columns from a measured job; `Dry` verifies behavior only. The targeted workflow also runs these eight
formatting scenarios as `Short`, keeping measured allocation evidence
separate from the setup-oriented Dry job. A 0 B report for
these cases would not guarantee zero allocations for key construction,
undersized destinations, lookup of new keys or the entire batch API.

## Sustained acknowledged work over loopback Redis

Use a **disposable standalone Redis you own**. Never pass a shared, production,
replicated or remote endpoint. The runner accepts only literal loopback
addresses. It resets and deletes a randomly named key for each scenario.

```shell
# Example with Docker; use the published loopback port from docker port.
docker run --rm -d --name wiaoj-counter-bench -p 127.0.0.1::6379 redis:7.4.2-alpine
port=$(docker port wiaoj-counter-bench 6379/tcp | sed -n 's/^127\.0\.0\.1://p')
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- \
  --redis-workload "127.0.0.1:$port" 5 1,4,8 16,64
docker stop wiaoj-counter-bench
```

Arguments are the loopback endpoint, the timed window per strategy, a
comma-separated worker count, and a comma-separated number of increments
per worker batch. Each matrix cell measures Immediate and Buffered against the
same one-hot-key workload, logical batch size and worker count. Each Buffered
batch awaits a flush, and a final drain is included in elapsed time before any
result is printed. An independent backing-store read must match the exact
acknowledged increments, or the run fails. The final counter read and deletion
are outside the timed window. Startup, per-scenario warm-up, histogram allocation
and reset are also outside measurement. Some already-started batches will extend
past the launch cutoff; their full completion time and work are counted.

The output includes runtime/OS/architecture/CPU count, server GC mode, and Redis
version, then one JSON result per strategy and matrix cell:

- **Throughput:** acknowledged increments divided by observed seconds, including
  the final drain. Pending/unacknowledged work is not a throughput result.
- **Latency:** worker-batch acknowledgement time from first increment to final
  Redis acknowledgement or buffered flush. This is not single-increment p99.
  Percentiles are 0.1 ms bucket upper bounds; a percentile in the overflow
  bucket is reported as null, with overflow count and exact max.
- **Allocation:** process-wide managed bytes during the timed interval, including
  the Redis client, scheduled workers and instrumentation. This is distinct
  from BenchmarkDotNet's method-level MemoryDiagnoser results.

The targeted Ubuntu benchmark-smoke workflow runs native BenchmarkDotNet
`Dry` and a two-second Redis matrix. A `Dry` job checks that the methods run;
its timing/allocations are not representative. The short hosted Redis matrix
is reproducible correctness and environment-specific measurement evidence,
not a deployment SLA. For comparative experiments, extend each window, repeat,
and keep runner shape and Redis setup constant. Fault injection, failover and
multi-host behavior are deliberately outside this workload.

## Paced offered load over loopback Redis (opt-in)

Use the same **owned, disposable, standalone loopback Redis** as above. The
existing saturated mode remains the comparison for maximum completed work;
the paced experiment instead holds the offered arrival sequence fixed.

```shell
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- \\
  --verify-redis-paced-accounting
dotnet run --project benchmarks/Wiaoj.Benchmarks.DistributedCounter -c Release -- \\
  --redis-paced "127.0.0.1:$port"
```

The two-second profiles schedule 20 and 600 batches/sec (1,280 and 38,400 logical
increments/sec; 64 increments per batch). Each strategy has one worker and a
four-batch waiting queue. The larger profile is intentionally designed to exert
bounded pressure, not to require a specific strategy to shed work on every
machine. The raw requested rate is **not** a claim about offered Redis traffic.
The pair runs in opposite order in the second profile; treat results as one
machine's workload, not a statistical estimate across runs.

One monotonic producer offers at most the latest due slot rather than catching
up in a burst. It counts overdue slots as generator misses and failed queue
admissions separately. There is no retry of either. For each valid strategy
row:

- Planned batches = generator misses + queue rejections + admitted batches.
- At the observed cutoff, admitted = acknowledged + pending. Pending includes
  queued and in-flight work. The offer window uses monotonic deadlines; the
  measured cutoff can be later due to scheduling, and is reported explicitly.
- After draining previously admitted work and verifying the final Buffered
  flush, admitted batches equal acknowledged batches; an independent backing
  Redis read must match the exact acknowledged increment count.

Results report scheduled-slot-to-batch-ack latency (including wait), a separate
bounded drain duration and achieved acknowledgements per second including drain.
Histograms use the existing 0.1 ms buckets; percentiles in the overflow bucket
are null. Buffered acknowledges each batch only after flushing; this comparison
keeps that explicit acknowledgement policy, not natural periodic-flush behavior.

A worker/storage failure or timeout invalidates the comparison. A per-scenario
failure reports observed admissions, acknowledgements and unresolved admitted
work; partial writes or ambiguous commits are not replayed or called rollback.
Use only a zero process exit with all four verified rows; earlier completed rows
alone are not a full comparison. The synthetic check validates separate missed /
rejected accounting and a faulted send without issuing Redis traffic or retrying
it. Neither test claims a 100k SLA, multi-host failover, or production reliability.
