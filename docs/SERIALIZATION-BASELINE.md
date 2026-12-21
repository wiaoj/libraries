# Serialization contract and wire baseline

Tracking: [#326](https://github.com/wiaoj/libraries/issues/326). Source snapshot:
[`8bef040`](https://github.com/wiaoj/libraries/tree/8bef0407d36ae22b2ef339b45340799ffedcf2c0/src/Serialization).
This is a reproducible **agreed source baseline** packed separately from the candidate, not a claim
about every version published to NuGet. No shipping APIs or codecs change in this slice.
[Compression and package-only AOT](https://github.com/wiaoj/libraries/pull/412) are separate.

## Real consumers and migration boundaries

- **Webhooks:** the default `WebhookSerializerKey` uses STJ. Dispatcher and tracked job delivery
  serialize the runtime event type to text, and the receiver uses generic Try over the body sequence.
  The hub uses runtime-type text for registered event types. The persisted JSON is reused for outbound
  bytes and signatures. Do not change the contract to a new framing, another encoding, or another
  serialize-on-retry path. See [registration](../src/Webhooks/Wiaoj.Webhooks/DependencyInjection/WebhookServiceCollectionExtensions.cs),
  [dispatch](../src/Webhooks/Wiaoj.Webhooks/Internal/WebhookDispatcher.cs),
  [receive](../src/Webhooks/Wiaoj.Webhooks.AspNetCore/Filters/WebhookReceiverEndpointFilter.cs), and
  [persisted HTTP proof](https://github.com/wiaoj/libraries/pull/403).
- **DDD EF outbox:** default STJ is registered under a separate key and can be replaced explicitly.
  The interceptor persists runtime-type **text** in existing rows; the worker reads that text by
  runtime event type. Its concrete storage boundary is not a byte-only abstraction. See
  [EF registration](../src/Extensions/Ddd/Wiaoj.Ddd.EntityFrameworkCore/Internal/DddEfCoreOptionsBuilder.cs),
  [write](../src/Extensions/Ddd/Wiaoj.Ddd.EntityFrameworkCore/Internal/DomainEventDispatcherInterceptor.cs),
  and [read](../src/Extensions/Ddd/Wiaoj.Ddd.EntityFrameworkCore/Outbox/OutboxProcessor.cs).
- These are the two direct production anchors outside this family in this repository, based on
  the source project references. Other codecs are verified by family contract tests and isolated
  consumers, not assumed to have a production adopter. External ecosystem and NuGet downloads
  were not inventoried in this baseline.

## What each package actually offers

| Package | Bytes / text / stream and type capability | Decision for this slice |
| --- | --- | --- |
| Abstractions | `ISerializer<TKey>` exposes owned byte arrays and strings, caller buffer-writer output, sequence reads and stream methods. Read-side operations have generic and runtime-type variants; Try is generic. Experimental `IAsyncEnumerableSerializer<TKey>` is separate from the regular stream contract. | Publish the actual matrix; no new base class or signature changes. |
| DependencyInjection | Keyless preferred; a lone named serializer can be default; multiple named registrations without keyless are not automatically selected. Typed resolutions use DI; `Type` lookup caches reflected closed generic service resolution. Normal factory registrations are singletons. | Exercise default/named/options, runtime lookup and missing keys in packages. No new reflection-free API without relevant AOT evidence. |
| SystemTextJson | UTF-8 JSON bytes/text, `Utf8JsonReader` reads sequences without flattening, generic/runtime and streaming; source-generated context as an explicit option. Experimental enumerable is a JSON **array**, not JSONL. A valid nullable JSON null can be a successful read. | Cross-check defaults and named camel-case. AOT only for the exact context/paths proven in #412; do not promise arbitrary runtime types. |
| MessagePack | Binary and direct sequence decode; public string transport wraps the bytes in Base64. Runtime/generic depend on resolver options and model metadata. | Both verified consumers select patched 3.1.9; preserve resolver order, trust configuration and layout. |
| MemoryPack | Binary and direct sequence decode, Base64 string transport; generated model contract and separate runtime-type path. | Pin generator input; a simple representative model is not a version-tolerant migration guarantee. |
| Bson | BSON bytes and Base64 text. Sequences flatten. Stream read uses MongoDB's reader synchronously inside the async-shaped API. | Test generic/runtime/wire in packages. Follow up on caller I/O classification, non-seekable compatibility and positioning before considering a segmented adapter. |
| YamlDotNet | YAML text / UTF-8 bytes. Single-segment reader fast path; multi-segment flattens. Stream reads text before parsing. | Split at every byte in the fixture containing a Unicode value; aliases/BOM/error behavior must match before proposing a different adapter. |
| Compression | Gzip/Brotli decorate the inner format, Base64 text, sync contiguous conversion, staged writes and async wrapped reads. | Cross-check both output encodings and old/new valid data in this fixture. #412 owns fault identity, limits and Native AOT; completion/framing are the platform policy, not a stricter parser. |
| Security | Bytes/streams use 4-byte big-endian key version plus ciphertext; text uses the compact Secret envelope. Whole-input buffering plus authenticated decrypt before handing plaintext to the inner format. | Existing managed key-ring tests cover envelope and rotation. Add published package old↔new fixture in its own slice with exact package versions/feed/hash and a synthetic context/key; compare by reading and framing, never random ciphertext equality. |
| Transcoding | `From<TSourceKey>(byte[])` borrows the input until `To<TDestinationKey,TModel>()`. Conversion materializes a model and returns an owned destination array. | Test wrong/missing keys, wrong model and borrow/ownership; do not assume the boxed context matters without a measurement. |

## What the package fixture will prove

[Fixture and runner](../.github/package-smoke/serialization-baseline) build the same consumer twice,
outside the checkout with independent package directories. Each uses exact candidate versions and a
source mapping that forces Wiaoj packages to its own local feed. The build pins an agreed old source
revision and builds the current candidate separately. Both directions compare deterministic bytes and
text for JSON (defaults and named camel-case), MessagePack, MemoryPack, BSON, YAML, Gzip/JSON and
Brotli/JSON; readers include runtime/generic, byte-split sequence, text, stream ownership and Try.
It logs the SHA-256 of each sample per runner. The Unicode model value exercises the formats' own encodings, but a byte-split sequence does not prove raw multibyte UTF-8 for encodings that escape the characters (notably default STJ). Tests run on Windows and Linux with the two
versions paired on the **same** host. Both hosts explicitly pin MessagePack 3.1.9, the first patched version for [GHSA-qhrr-8q5h-9q3h](https://github.com/advisories/GHSA-qhrr-8q5h-9q3h), rather than downgrading audit for the baseline's declared 3.1.8 minimum. MessagePack evidence compares the two Wiaoj wrappers on that same patched runtime; it does not prove 3.1.8-to-3.1.9 byte compatibility. This does not assert byte equality across different OS/runtime
or dependency versions, or prove arbitrary registered options. Encryption is not in this fixture.

## What follows this baseline

1. Prove observed boundary failures in their owner packages. Security: Try currently catches every
   `WiaojSerializationException`, which can hide unsupported metadata from custom serializers;
   generic async convenience can serialize/protect before observing a pre-canceled token, and must
   check again after read staging before invoking the synchronous inner read. Inventory owned plaintext
   arrays/staging separately from borrowed buffers and immutable strings; only clear owned memory after
   last use. Preserve authentication before plaintext exposure, rotation, wire and crypto choices.
   BSON: separate source I/O failure from reader-reported malformed/truncated structures before
   touching allocation; test exact read mode and consumption.
2. Measure rather than treating one copy as a defect. Baseline payloads: roughly 256 B, 16 KiB and
   512 KiB; contiguous vs eight segments incl a multibyte split; report throughput/latency and
   bytes/op separately from owned-return size, plus peak memory for genuinely large streams.
   Keep cold/pool-miss and warm measurements separate. For Transcoding measure context boxing
   separately from decode and encode. No win is claimed before results.
3. Text capability split is a real API migration, not cleanup: existing `ISerializer` consumers can
   call text methods; removing them affects binary Base64 users too, not only JSON and YAML. Preserve
   the current surface while considering (a) optional new capability interfaces alongside it,
   (b) a later adapter-first compatibility release, or (c) an explicitly approved breaking version.
   Real Webhooks/outbox persisted text and runtime type behavior must have an adapter or migration
   story first. No new framing or codec belongs in the decision by default.
4. Keep unchanged functionality where no demonstrated improvement exists. Package/API validation and
   focused regressions on both platforms are mandatory; only claim Native AOT for consumers that are
   actually published and run as native binaries. Keep #326 open until its separate slices and
   release decisions are complete.
