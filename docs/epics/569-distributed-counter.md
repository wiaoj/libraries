# DistributedCounter epic (#569)

This branch integrates multi-key counter work without changing existing scalar callers by default.

| Stage | Acceptance evidence |
| --- | --- |
| #570 and #571 | Shared-provider atomic writes and limit checks; a rejected operation changes no key or expiry. Cover concurrent clients, mixed expiry, cancellation and ambiguous completion with real Redis Testcontainers and the in-memory provider. |
| #572 | Transfer only after atomic preconditions are available; check conservation and rejection under contention. |
| #573 | Define bounded operation-ID retention and retry behavior, including replay after ambiguous completion. |
| #574 and #575 | Establish consistent explicit-key snapshots before adding aggregate reads; document bounds and unsupported routes. |
| #576 | No new API: [compare shipped bounds and bounded CAS on both providers](576-conditional-increment.md). |

#629 tracks process-local handle lifetime separately from backend expiry. Validate reuse, reset ownership and bounded retention without evicting pending buffered work.

Each child PR targets this feature branch. The final review must distinguish shipped behavior from internal adapters and prototypes, and report provider-specific verification. No NuGet release is part of this epic.
