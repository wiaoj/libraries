# MSBuild conventions

Project builds, solution builds and IDE evaluation use the same settings. No framework or package flags are stored in the solution.

| Scope | Settings |
| --- | --- |
| `global.json` | SDK and native test runner selection |
| Root `Directory.Build.props` | Default target framework for normal projects |
| `src/Directory.Build.props` | Package metadata, local release version, shared validation baseline value, nullable/implicit-usings defaults |
| `tests/Directory.Build.props` | Test executables, MTP and test-only settings |
| `samples/Directory.Build.props` | Sample-only compiler defaults |
| `benchmarks/Directory.Build.props` | Executable output |
| `Directory.Packages.props` | Central dependency versions and existing scope conditions |

## Overrides

Use a property in the project file for an exception. For example, the Identifiers generator sets `TargetFramework` to `netstandard2.0` so that it continues to load in Roslyn hosts. For a project using the plural property, explicitly clear the inherited singular one so the SDK selects cross-targeting:

```xml
<PropertyGroup>
  <TargetFramework />
  <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
</PropertyGroup>
```

The example shows override syntax, not a compatibility promise for dependencies that now require .NET 11.

For a package family with a real shared convention, add `Directory.Build.props` under that family and import its parent first, as `src/Http/Directory.Build.props` does. MSBuild stops its upward search at the nearest file; without the import, the parent convention would be lost. A per-project setting still wins over a property from these early imports.

Keep AOT/trimming flags, warnings-as-errors, documentation generation, optimization, unusual packing behavior and individual API-validation opt-ins where their contracts are defined. Moving the default baseline version does not disable package validation or change which projects opt into it.

## .NET 11 package transition

The packages listed in `src/Directory.Build.targets` intentionally retire the `net10.0` asset. The exception uses the SDK's framework-specific input; it does not disable package validation or suppress general API diagnostics. The migration CI checks the public API against the pre-migration commit for every release-filter assembly, and compares the diagnosed packages against their published baseline before and after the transition. The separate Pagination consumer proves actual .NET 11 installation and expected .NET 10 rejection.

The Primitives, Results, Pagination, and Ddd suppression files contained only baseline entries for `lib/net10.0` on both sides (5, 9, 7, and 1 entries respectively). They are retired with that asset; [the historical files](https://github.com/wiaoj/libraries/tree/a6d0d79815abd1b953cd809c0e6485832906e3a4/src) and the [unsuppressed comparison against the published baselines](https://github.com/wiaoj/libraries/actions/runs/47251462140) record the exact differences. No suppression against a supported target was removed.

The two Pagination adapter packages (ASP.NET Core and EF Core) each had one retired net10-to-net10 baseline entry. Their [unsuppressed before/after checks](https://github.com/wiaoj/libraries/actions/runs/47257276922) retain the original diagnostic evidence.

The [batch comparison](https://github.com/wiaoj/libraries/actions/runs/47262575653) passed for all 59 source projects and all 57 configured published baselines at `0.3.0-alpha.1`. The framework exception is therefore constrained to these exact projects and that baseline version. Ddd.EntityFrameworkCore's two retired baseline entries also referred only to `lib/net10.0` on both sides; the diagnostic history remains visible in that run.
