# Local in-flight concurrency

Keep one `LocalConcurrencyLimiter` per process and policy. It admits immediately or refuses, caps live keys and concurrent work per key, and removes a key when its last lease ends. An idle key has no state. Refusal is not evidence of a failed operation and carries no time-based Retry-After promise.

```csharp
// Register/share the limiter; do not create one per request.
LocalConcurrencyLimiter concurrency = new(permitsPerKey: 4, maxActiveKeys: 1024);

if (!concurrency.TryAcquire(partitionKey, cancellationToken, out var lease)) {
    return Busy();
}

using (lease) {
    // A subsequent quota or circuit refusal before the operation can return here:
    // disposal will return this slot without claiming a remote failure or refunding a quota.
    return await RunAdmittedOperationAsync(cancellationToken);
}
```

Only dispose after work actually ends. A caller timeout need not stop underlying work. Caller cancellation does not release a live reservation automatically. Disposing the same lease twice is safe. This is not Redis-backed, an RPM limit, or a distributed provider quota. For queued workloads, use a separately bounded queue or a platform concurrency limiter instead.
