# Serialization Security boundaries

`WithEncryption<TKey,TContext>()` uses the configured `ISecretProtector<TContext>` to authenticate
and decrypt before the inner serializer sees any plaintext. It does not change the inner format.
The binary envelope remains a four-byte big-endian key version followed by ciphertext, while
the text overloads use the protector's compact text version. Keep retired keys as long as retained
payloads must remain readable.

A failed decrypt or a format error from the inner serializer returns `false` from `TryDeserialize*`.
Envelope parsing and protector failures are handled separately. The protector signals a missing key or failed authentication
with the built-ins' `KeyNotFoundException` / `CryptographicException`; argument or format faults from a custom protector
are not reclassified. An unsupported model, configuration error, caller cancellation or I/O error is not a format failure. Async calls check cancellation before staging/work and before handing a copied input
to synchronous decoding. The caller's stream remains open.

The decorator clears the final private staging buffer used by the runtime-type async write and
the private decoded buffer passed through a non-exposing stream for the runtime-type async read.
This is not process-wide plaintext erasure: old allocations from buffer growth, copies made by a
custom inner serializer, immutable strings, and arrays that the public generic API allows a
custom serializer to retain or return are not cleared by the decorator. Caller-owned arrays are
not modified. The released wire fixture deliberately uses public synthetic keys and validates
both directions by reading; randomized ciphertext is not compared for equality.
