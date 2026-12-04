# Fixed-capacity Cuckoo filter experiment

Non-shipping exploration for [#31](https://github.com/wiaoj/libraries/issues/31), not a replacement for BloomFilter. Only single-writer use is supported, with four slots per bucket, 16-bit fingerprints and a fixed seeded XXH64 over benign bytes.

- `TryAdd` accepts one occurrence when it returns true. A bounded relocation may fail even before capacity. Its undo log restores overwritten slots in reverse, including repeated visits. Fingerprint multiplicity overflow also rejects without mutation.
- **A positive membership result never authorizes deletion.** Only the exact owner can call the internal `RemoveKnownPresent`, after proving that the same exact identity was successfully inserted and still has an outstanding occurrence. The exact owner must serialize proof, mutation and accounting. The test ledger demonstrates the protocol; the approximate filter does not store exact identities. Violating this precondition can delete another identity's fingerprint and cause false negatives.
- Duplicate inserts and distinct keys with the same fingerprint/bucket pair share a count. Removing one proven occurrence preserves the others; the last removal frees the slot. A removed identity can still test positive when it shares a fingerprint with a live one.
- The slot array and rollback buffer are bounded. The exact owner may have separate memory costs; no guaranteed load factor, false-positive rate, BloomFilter advantage, persistence, concurrency, scaling, DI or adversarial-input guarantee is claimed.

Run the local harness: `bash experiments/CuckooFilter/verify.sh`, optionally passing an absolute NuGet.Config path to use an offline feed. The project template is copied to a temporary folder for verification. No source package, solution, release filter or workflow includes it.

Deterministic synthetic checks include actually discovering false-positive aliases and rejecting their removal through the ledger, valid alias/duplicate removal, exact rollback after a forced full relocation walk, successful relocation, configuration rejection, and survival of other members after removals. These are not performance measurements. #31 remains open.
