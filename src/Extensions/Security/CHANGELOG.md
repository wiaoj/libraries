# Changelog

## Unreleased

- `AddEntityFrameworkKeyStore<TDbContext>()` now throws `InvalidOperationException`
  when a conflicting default `IEncryptionKeyStore` registration already exists,
  instead of silently ignoring the requested store. Repeating the same scoped EF
  store registration remains idempotent. Keyed registrations are unaffected.
