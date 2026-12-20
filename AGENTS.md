# AGENTS.md

Guidance for AI agents working in this repository. For humans, `CONTRIBUTING.md` remains the source of truth.

## Read first

1. `CONTRIBUTING.md` — packaging, DI registration shape, namespace and API rules.
2. `.agents/rules/evidence-based-qa.md` — red-to-green evidence, concurrency repetition, claim/evidence matrix.
3. `.agents/rules/change-discipline.md` — how to keep a change reviewable and stable.

Do not duplicate those rules here. If a rule needs to change, change it in its own file.

## Repository shape

- .NET 11 / C# library suite with one solution, `Wiaoj.Libs.slnx`.
- `Wiaoj.Publish.slnf` is the explicit release allowlist; being packable does not put a project in the release.
- Source: `src/<Family>/<Project>`. Tests: `tests/<Family>/<Project>.Tests.<Kind>`. Benchmarks: `benchmarks/`.
- Packages follow the modular builder and namespace conventions in `CONTRIBUTING.md`.

## Verification

Use the narrowest check that proves the change:

1. Build the touched project.
2. Run the matching test project: `dotnet test <test.csproj>`.
3. State which provider the test used (InMemory, Redis, HTTP, ...) when the result depends on it.
