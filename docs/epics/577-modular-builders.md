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
