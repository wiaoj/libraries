# Wiaoj.Tokens reference-handle incubator

This standalone experiment explores the server-side reference alternative in
the Tokens design plan. It is not the planned stateless MAC profile. Each
reference contains 128 random bits from .NET's OS-backed random generator,
wrapped as unpadded canonical Base64URL with an exact version and purpose prefix.
The purpose prefix is routing information, not a signature or permission.

Use one distinct stable purpose per application context. Parse using the
expected type; then require an exact authoritative lookup and normal caller
authorization. The runnable example checks that a known reference only works
for the already-authenticated record owner. A server owns storage, expiry,
revocation/consumption semantics and uniqueness enforcement; the prototype does
not add a store or issue access based on references alone. Do not log exports.

```sh
dotnet run --project incubation/Tokens/Example
dotnet run --project incubation/Tokens/Example -- --verify
```

Checks cover exact wire form, wrong version/purpose, missing/invalid characters,
noncanonical encoding, unknown/removed references, owner checks and redacted
diagnostics. This is not JWT, authentication middleware, a signed claim, a
bearer authorization system or encryption. No package is shipped, no solution
or consumer is changed, and signing/AEAD, PQ algorithms and provider negotiation
are deferred.
