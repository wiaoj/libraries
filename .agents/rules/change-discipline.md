# Change Discipline

Rules for keeping a change small, reviewable and stable. Pair them with `evidence-based-qa.md`, which governs verification. Each rule states the failure it prevents; keep the rationale to one sentence.

## 1. One pull request, one intent

A rename, a namespace or visibility change, a formatting sweep and a behavior change are separate PRs.

A mixed diff cannot be reviewed line by line, so mechanical mistakes hide inside it.

## 2. Do not mass-reformat

Formatting comes from one source (`.editorconfig` or the formatter), not from hand normalization inside a feature PR.

It inflates the diff, hides the real change, creates conflicts and is applied inconsistently.

## 3. Record decisions that reverse or break a contract

If a change reverses documented behavior or breaks the public API, say why (ADR, changelog, PR description) and update the docs and tests deliberately. Prefer an `[Obsolete]` shim, and keep a baseline or API record instead of deleting a `CompatibilitySuppressions` file.

A silent change leaves the next reader trusting documentation that is no longer true.

## 4. Do not repeat a helper

The same non-trivial code in a third place becomes one shared helper, in the lowest package that owns the concept.

Copies drift, and a fix applied to one copy misses the others.

## 5. Verify docs after a rename or move

Grep the whole repository for the old name, including READMEs, samples and XML doc comments, and check that a mechanical rename did not leak into prose.

A rename is not complete while an example still calls the removed method.

## 6. Never weaken a check to get green

Fix the consumer or the code. Do not remove a baseline entry, drop a receiver from a framework map, or turn a failing rule into a warning.

A weakened gate silently accepts the next regression.

## 7. Close on evidence, not on a link

An issue closes when its acceptance criteria are verified: tests, documentation and, where applicable, an API decision. An epic closes when every child has evidence or a written disposition.

"A PR is linked" does not prove the behavior, and an epic closed this way hides unfinished work.

## 8. Check priority and need before adding surface

Do not add configuration surface while the same package has unresolved P0 work, and do not add a wrapper, value object or builder when the existing type can carry the invariant.

More surface means more to maintain, document and keep consistent.

Keep live status and retrospectives in GitHub; write testable instructions here.
