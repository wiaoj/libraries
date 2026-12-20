# Change Discipline

Rules for keeping a change small, reviewable and stable. They come from real churn in this repository, so each rule names the failure it prevents. Pair them with `evidence-based-qa.md`, which governs verification.

## 1. One pull request, one intent

A rename, a namespace or visibility change, a formatting sweep and a behavior change are different PRs.

Why: a 2,000-line mixed diff cannot be reviewed line by line. In the Bloom Filter reworks, a duplicated `using` (CS0105), a duplicated `InternalsVisibleTo` and a `(paramName)` leak into prose all survived review.

## 2. Do not mass-reformat

Formatting comes from one source (`.editorconfig` or the formatter), not from hand normalization inside a feature PR. Expression-bodied members, `var` and existing spacing stay unless the change touches that code anyway.

Why: reformatting inflates the diff, hides the real change, creates conflicts and is applied inconsistently.

## 3. A reversed decision needs a written reason

If a PR reverses behavior that an earlier PR documented and tested, it must say why (ADR, changelog or PR description) and update the documentation deliberately. Do not silently rewrite the old test to match the new behavior.

Why: within one day "withdrawal is final for its incarnation" became "a withdrawal can recover in the same incarnation", each time with confident docs and tests.

## 4. Public API breaks are decisions

When a break is accepted, record it: `[Obsolete]` forwarding shim where possible, a baseline/API record, a changelog line. Never delete a `CompatibilitySuppressions` file just to make the validation pass. If the project is pre-1.0 and breaks are accepted, say so in the PR.

## 5. Do not repeat a helper

The same non-trivial code in a third place becomes one shared helper. Keep the helper in the lowest package that owns the concept.

Examples: the fatal-exception catch filter and the assembly-version lookup were copied dozens of times instead of living in one place.

## 6. Verify docs after rename or move

After renaming or moving a type or method, grep the whole repository for the old name, including READMEs, samples and XML doc comments. A mechanical rename also leaks into prose: check that parameter names were not substituted into sentences.

## 7. Never weaken a check to get green

Fix the consumer or the code. Do not remove a baseline entry, drop a receiver from a framework map, or turn a failing rule into a warning.

## 8. Close on evidence, not on a link

An issue closes when its acceptance criteria are verified: tests, documentation and (where applicable) an API decision. "A PR is linked" is not completion. An epic closes when every child has evidence or a written disposition.

## 9. Respect priority before adding surface

Do not add new configuration surface while the same package has unresolved P0 issues. Prefer fixing the existing path. If the feature has no consumer outside its own tests, say why it is needed.

## 10. Prefer deletion and consolidation to another layer

Before adding a new wrapper, value object or builder, check whether the existing type can carry the invariant. Extra layers are acceptable when they remove an ambiguity, not when they only rename it.

## What not to put in a rules file

- Live status (open PRs, issue progress): keep it in GitHub.
- A retrospective list of specific PRs: keep it in the epic or PR description.
- Blaming language ("AI slop"): write a testable instruction instead.
