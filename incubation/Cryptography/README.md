# Wiaoj.Cryptography integrity incubator

Local-only first slice for the cryptography design plan. This library composes
.NET's SHA-256 and fixed-time comparison. The expected digest must come from a
trusted separate source (for example, an authenticated manifest). An attacker
who can replace both the file and its checksum can still pass verification.
This is **not** signing, password hashing, encryption, or proof of origin.

```sh
dotnet run --project incubation/Cryptography/Example -- --verify
dotnet run --project incubation/Cryptography/Example -- <file> <trusted-sha256-hex>
```

File verification hashes from the starting stream position to EOF and leaves the
stream open. Wrong digest width returns false without reading. I/O and provider
errors are not converted to a digest mismatch. The sample exits 0 for match, 1
for mismatch, and 2 for bad arguments. Tests exercise fixed vectors, bad input,
different bytes, and stream position/ownership.

No existing package APIs moved. The prototype is not in a package release filter
or the main solution; no HMAC, AEAD, signatures, PQ crypto, provider negotiation,
migration or compatibility promises are added.
