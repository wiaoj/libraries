# DistributedCounter Redis package migration

The released package remains `Wiaoj.DistributedCounter.Redis` during ordinary
publishes. The migration rehearsal locally packs `Wiaoj.DistributedCounter.StackExchangeRedis`
with the same assembly identity and public namespaces, plus an optional
dependency-only legacy bridge. Neither the bridge nor this preview switch is
part of the ordinary release workflow. The bridge must not carry a DLL.

With separate publication approval, publish the new ID first, validate a
clean out-of-repo restore and implementation assembly identity, then publish
the bridge under the established ID for the same release version. If existing
consumers do not restore or load cleanly, stop. Deprecation with an alternate
ID is a separate explicit operation after the transition. Never delete or
unlist historical versions as part of this change.

Use a disposable version and feed, keeping both IDs on the same rehearsal version.
Use `-p:WiaojPreviewStackExchangeRedisMigration=true -p:PackageVersion=0.5.9-migration.1`
for the adapter, bridge and locally packed Wiaoj project dependencies. The bridge
project is not packable without the explicit preview switch. Do not give the
bridge a version already published to NuGet.org.

Check that the bridge nuspec depends on `Wiaoj.DistributedCounter.StackExchangeRedis` as its only dependency, pins the exact aligned version, and
contains no DLL. Restore separate fresh external consumers referencing the new
ID alone, the bridge alone, and both aligned IDs. In all cases the canonical
package must supply exactly one `Wiaoj.DistributedCounter.Redis.dll`. Also rebuild against the
prior published ID, then exercise the precompiled probe without recompiling it
against the migration package. Do not combine a historical implementation-bearing
old ID with the new ID in the same application: update the old dependency to
the bridge or remove it first.

To roll back, remove direct references to the canonical ID, pin all old-ID
references back to the last implementation-bearing version (currently
`0.5.8-alpha`, recheck before rollout), and ensure no transitive dependency
still requests the canonical ID. Restore into a clean graph, verify exactly
one implementation assembly from the old package, then rebuild and redeploy.
Do not mix the rollback package with a canonical implementation.

The existing runtime integration fixture was exercised locally using Redis
7.4.12 from the `redis:7-alpine` image. This does not claim Valkey or any
other server compatibility.
