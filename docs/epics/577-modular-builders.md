# Modular builder rollout

Tracks [#577](https://github.com/wiaoj/libraries/issues/577). The integration branch is
`feat/modular-builders`; implementation pull requests target it until the epic is ready for `main`.

| Step | Deliverable | Evidence required |
| --- | --- | --- |
| Audit | Inventory all source projects against the publish filter and explicit release exclusions, including nonconfigurable and embedded projects. | One row per project with entry points, options/callbacks, ownership, DI lifetime, identity, compatibility, disposition and rollout PR. |
| Pilot | [#601](https://github.com/wiaoj/libraries/issues/601): keyed and unkeyed LoadBalancing pool and endpoint callbacks on the existing registration path. | Runtime DI resolution, exact-key isolation, duplicate/partial registration, existing overloads and core independence. |
| Exercise adapters | Follow [#568](https://github.com/wiaoj/libraries/issues/568) in dependency order: #602, #603, #604, #607, then #608/#609 and #610. Each configurable adapter owns its child callback; the parent passes registration identity. | Two URI pools with distinct policies and no copied keys; configured HTTP clients cannot bypass admission. Cross-epic RateLimiting and Resilience semantics remain with their owners. |
| Migrate | Ship package-family changes from the inventory, retaining convenience overloads where practical and avoiding a shared mandatory runtime dependency. | Test old/new registration, missing optional packages, invalid configuration, scope validation and independent packed consumers; check applicable trimming/AOT. |
| Finish | Document conventions, ownership, precedence and migrations. Add a repeatable inventory check. | Every published and source-only project has evidence or a non-applicability rationale before #577 closes. |

The initial pilot does not implement capacity, shared quota, retries or transport wiring.

## Tracked project matrix

[Builder inventory](577-builder-inventory.tsv) has one row per tracked source
project, including both embedded Identifier tooling assemblies, release
exclusions, and experiments. Its release-filter column is scope, not a claim
of publication. Packing shape reads literal project metadata plus the two
known embedded assemblies; it is not an MSBuild evaluation. Direct dependencies
are declarations in that project, not an evaluated/transitive dependency graph.
Candidate files are filename-based leads, not a public API scan. A dash means
no candidate by that heuristic, not necessarily no configurable API.

The last five columns are reviewed facts and decisions, not generated guesses.
`Not yet reviewed` means the family still needs an explicit decision. Adding a
row does not complete an audit, migrate an API, or authorize package publication.

```sh
python3 .github/release/verify_builder_inventory.py
# After staging any added/removed source paths, refresh catalog facts:
python3 .github/release/verify_builder_inventory.py --refresh
```

A refresh preserves review notes only when their row facts are unchanged. For
a changed row, compare the old notes in Git and record what remains true; code
changes inside existing candidate files can require review even if the checker
finds no structural drift. Commit matrix and any catalog changes together.