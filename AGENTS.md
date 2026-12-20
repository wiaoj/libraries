# AGENTS.md

Guidance for AI agents working in this repository. For humans, `CONTRIBUTING.md` remains the source of truth.

## Read first

1. `CONTRIBUTING.md` — packaging, DI registration shape, namespace and API rules.
2. `.agents/rules/evidence-based-qa.md` — red-to-green evidence, concurrency repetition, claim/evidence matrix.
3. `.agents/rules/change-discipline.md` — how to keep a change reviewable and how not to churn the codebase.

Do not duplicate those rules here. If a rule needs to change, change it in its own file.

## Repository shape

- .NET 11 / C# library suite. One solution: `Wiaoj.Libs.slnx`. `Wiaoj.Publish.slnf` is the explicit release allowlist; being packable does not put a project in the release.
- Source under `src/<Family>/<Project>`, tests under `tests/<Family>/<Project>.Tests.<Kind>`, benchmarks under `benchmarks/`.
- Prefer the narrowest verification that proves the change: build the touched project, then run the matching test project with `dotnet test <test.csproj>`.

## Non-negotiables

- One pull request carries one intent.
- Do not mass-reformat code you are not otherwise changing.
- Do not reverse a documented decision without recording why.
- Treat a public API break as a decision, not an accident.
- Extract a shared helper when the same code appears a third time.
- Never weaken a check or delete a baseline entry to get green.
- After a rename or move, grep the docs, samples and READMEs for the old name.
- Close an issue on evidence, not on "a PR is linked".
- Do not add new surface while the package's open P0 work is unresolved.
