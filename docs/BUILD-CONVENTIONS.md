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
