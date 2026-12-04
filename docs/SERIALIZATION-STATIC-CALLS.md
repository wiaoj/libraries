# Choosing where to use the shared serializer

Use an explicitly registered `ISerializer<TKey>` when a host-owned service serializes data under its own named policy. A library must not read a serializer from global state or use a caller's unrelated JSON options for durable data.

The EF Core webhook publish-batch store uses a private, generated JSON profile for its target endpoint column. Its format is still an ordered JSON string array, including duplicate endpoint IDs, and old rows remain readable. App-level webhook JSON settings only affect event payloads, not this column. This change does not rewrite any existing rows or alter the store schema.

| Other production call site | Why JSON remains local |
| --- | --- |
| Wiaoj.Primitives JWK/JWKS | Protocol types with their own generated metadata; Primitives must not depend on Serialization. |
| Wiaoj.Results and Wiaoj.Pagination JSON converters | These are called inside an existing writer/context and must honor the supplied JSON options. |
| Wiaoj.Pagination ASP.NET response filter | Uses host JSON options to model representation bytes for the ETag. Replacing the encoder independently can change validators. |
| Wiaoj.RateLimiting ASP.NET Problem Details | Fixed HTTP response representation, not configurable application data. |
| Wiaoj.WellKnown metadata | Protocol projection and generated metadata, not a host payload serializer. |
| Wiaoj.Serialization.SystemTextJson | The adapter implements the shared API; the native calls are its underlying implementation. |
