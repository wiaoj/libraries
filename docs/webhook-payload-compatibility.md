# Webhook payload compatibility boundary

Tracking: [#374](https://github.com/wiaoj/libraries/issues/374).
This is verification of existing behavior, not an approved storage migration.

| Surface | Existing contract and evidence | Decision |
| --- | --- | --- |
| Tracked HTTP delivery | The job store contains JSON text. The worker uses that text and shares its UTF-8 bytes within an attempt, rather than serializing the typed event again. The outbound snapshot tests verify exact bytes, JSON MIME type, independent digest and signature, and stable IDs on initial delivery, retry and manual replay. | Keep the string column and current delivery shape. |
| Stale job | A synthetic already-persisted string record with a pre-existing canonical GUID v7 ID is recovered under its original partition. Typed middleware sees the rehydrated event, while signed HTTP preserves whitespace, non-ASCII text and unknown fields of the stored string. A second non-replay delivery of that job is suppressed. | This is an in-memory compatibility fixture, not proof of cross-process persistence or a deployed upgrade. |
| Stale publish batch | The old-style string in the batch record is rehydrated for the remaining endpoints in order. Recovery does not redispatch the already-counted target; a second sweep of a completed batch is a no-op. The child dispatcher receives a typed event, so this is not a guarantee that a recovered fan-out child HTTP body is byte-identical to the parent batch string. | Do not conflate successful fan-out recovery with exact HTTP body bytes across serializers. |
| SQLite restart and loopback HTTP | A synthetic golden legacy-format JSON row is loaded from SQLite by fresh service providers for manual replay and a subsequent retry. A real loopback receiver checks the exact body, MIME, digest and signature; an already completed retry is suppressed. Only the transport queue handoff is a test double. | Stronger shipping storage/HTTP evidence, not a claim about a previous binary, distributed Tyto, or wire migration. |
| Tyto benchmark transport | The repository's [example](../benchmarks/Wiaoj.Benchmarks.Webhooks/Transports/TytoWebhookTransport.cs) uses a version-1 MemoryPack envelope. Its `SerializedPayload` is emitted by the transport's serializer and is separate from the persisted HTTP JSON. Its delayed overload drops the delay; its batch overload is unimplemented; the v1 envelope does not carry replay/causality fields. It is not a shipping durable Webhooks transport in Libraries. | Do not use this benchmark adapter as evidence of rolling-upgrade, retry, replay, or batch compatibility. Do not copy its bytes to an HTTP JSON body. |

## Measurement

[#322](https://github.com/wiaoj/libraries/pull/322) has the original scoped comparison for **HTTP body preparation**. On
.NET 11 Linux x64, with one digest and 4,000 warmed calls per path, the legacy versus shared-buffer managed allocations
were 824.4 → 648 B/op (280-byte body), 8,504 → 4,488 B/op (4,120-byte body), and 131,384 → 65,928 B/op
(65,560-byte body). Those are historical measurements of the isolated HTTP operation, not Tyto, storage or distributed
worker throughput. This regression slice changes no storage or transport code, so there is no new Tyto before/after
measurement to report.

## Before proposing a migration

1. Pin a supported durable Tyto Webhooks adapter and persisted schema from a specific release/commit. Obtain synthetic
   old-writer fixtures for queued jobs, tracked jobs and batch progress. Record what old writers could actually produce;
   the old string identifier API accepted noncanonical text that the current GUID v7 API need not accept.
2. Exercise old writer → new worker and new writer → old worker/rollback against the same store and queue. Cover delayed
   retry, replay, stale-job and partial batch recovery, ownership, duplicate suppression and per-partition order. Require
   explicit agreement on what a pre-upgrade worker may consume before allowing a new writer.
3. Capture actual received HTTP body, content type, digest and signature, while measuring envelope encode/decode,
   storage and HTTP body preparation separately on the same fixtures. Preserve existing JSON settings and byte contract.
4. Keep a format change out until the matrix passes. If it does not, choose an explicit migration or drain strategy
   rather than claiming application-level equivalence is enough for a rolling deploy.
