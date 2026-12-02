# HTTP package tests

.NET 11 / C# 15, xUnit v3, Microsoft.Testing.Platform. SDK 11.0.100 is selected in global.json.

| Project | Passed |
| --- | ---: |
| Wiaoj.Http.Tests.Unit | 312 |
| Wiaoj.Http.AspNetCore.Tests.Unit | 26 |
| Wiaoj.Http.AspNetCore.Tests.Integration | 52 |
| Almanac.Api.Tests | 237 (two pre-existing skipped QUERY payload validation cases) |

```powershell
dotnet test --solution Almanac.slnx -c Release
```

Core tests have no ASP.NET Core framework/TestHost reference. Adapter unit tests use framework objects;
integration tests use real in-memory requests and OnStarting callbacks. Shared-policy tests execute
50 batches of 8 parallel requests for both 200 and 304 paths. Kestrel tests additionally bind ephemeral loopback sockets; no database or external service is required. Generated reports/tools are under the Git-ignored TestResults directory.

RefactorRegressionTests first produced nine failures against the original implementation, and unsafe-method
integration regressions first produced three failures. Their passing results now verify the respective fixes.
The original code is preserved only as a benchmark baseline; its known defects are not production guarantees.

Coverage is measured only for Wiaoj.Http and Wiaoj.Http.AspNetCore (excluding dependencies and test code).
See [.NET 11 verification](../../docs/http-net11-verification.md) for current coverage, mutation
checks, Kestrel diagnostics and issue links. Coverage does not establish exhaustive input coverage or
full RFC compliance. KnownLimitation tests retain the language-tag subset and tolerant quality parameters.
The legacy ConditionalGet helper leaves existence to the caller; the new ConditionalRequest adapter
models it explicitly. Verification uses the discoverable unit and integration projects.

The .NET 11 host migration also aligns OpenAPI/MVC TestHost packages. The generated OpenAPI 3.1.2 snapshot
now includes the seven existing QUERY routes as x-oai-additionalOperations; no new application route was added.

## Coverage

```powershell
dotnet tool install coverlet.console --version 6.0.4 --tool-path TestResults/tools
```

Run coverlet for each Release net11.0 test DLL with --include '[Wiaoj.Http*]*', --format json and
--format cobertura. Merge later project runs with --merge-with to include core and adapter branches.
Performance checks assert zero thread allocations only for warmed raw ETag scanning, prepared language
lookup and prepared 304 helper execution, excluding setup and transport.

## Optional parameter guard

ApiOverloadContractTests inspect all methods/constructors, including non-public members, in both HTTP
assemblies. IsOptional/HasDefaultValue are rejected except for CancellationToken. Explicit overload
results, configuration null rejection, reusable options, metadata presence and zero warmed allocations
are tested. The guard first failed against f136486 before the overload migration.
Current full Release result: 627 passed, two pre-existing QUERY validation skips.
Historical benchmark snapshots retain old signatures solely for before/after measurements; they are not packaged.
