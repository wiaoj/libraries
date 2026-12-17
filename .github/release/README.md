# Release workflow preflight

[Wiaoj.Publish.slnf](../../Wiaoj.Publish.slnf) is the existing release filter. The
[exclusion inventory](exclusions.txt) records which tracked source projects it
does not include. It does not amend that filter or grant publication. In
particular, the Polling pilot remains outside the filter; its optional Tyto
adapter is not published by adding it to the build solution. Load Balancing is
also outside the release filter. Its dedicated smoke job packs local
candidates for isolated consumption; it does not upload them. The two listed
test utility packages are outside the release filter; this is not a blanket
rule against publishing test utilities. The remaining gaps are recorded without
assuming why they were excluded or whether they should be released later.

The preflight checks that the filter and exclusion list account for every
tracked source project with no overlap, and that each release project belongs
to the main solution. Test, sample, and benchmark projects are outside this
source-project inventory. Normal package build and validation still apply; this
check does not claim that a package is eligible for release or has been published.

A manual version takes the form `MAJOR.MINOR.PATCH`, with optional SemVer
prerelease and build identifiers (e.g. `1.2.3-rc.1+build.7`). A tag uses the
same form with a leading `v`. AssemblyVersion is the numeric core and FileVersion
appends the workflow run number. A version or run number that cannot be expressed
in the corresponding version fields is rejected before packing. PackageVersion
and InformationalVersion receive the validated full value; NuGet's normal
version metadata normalization still applies.

Run both preflight checks locally without building, uploading, creating tags,
or accessing NuGet credentials:

```sh
python3 .github/release/verify.py --version
python3 .github/release/verify.py --scope
```

## Publishing and reconciling a release

Run **Publish to NuGet** from main with an explicit version. Manual runs default
to a dry run. Check the inventory before clearing skip_push for a live run.
Pushing a v-prefixed version tag still requests a real publish. NuGet discards
build metadata, so use a distinct version without +metadata for live runs.

- Run `python3 .github/release/test_train.py` for offline regression tests.
  The inventory skips non-packable projects such as the embedded Identifiers
  generator. It uses literal project PackageId and IsPackable values or SDK
  defaults. Revisit this if a project introduces conditional package metadata.
- The build checks each packed manifest against the selected source SHA.
  Live runs also check version order against the recorded Version and the
  Wiaoj.Primitives feed. Some Serialization packages have older independent
  1.0.0 releases, so their individual maxima cannot order this train.
- After upload, each public NuGet manifest must match the ID, version and SHA.
  Missing entries are polled for about ten minutes. For partial uploads or
  indexing delays, rerun the same workflow at the same SHA. A different commit
  cannot take over an existing package version. Investigate any mismatch first.
- Only then does a separate write job create or reuse vVERSION on that SHA
  and a GitHub Release with generated notes and NuGet links. Prerelease
  versions are marked accordingly. The repository GITHUB_TOKEN avoids a
  recursive tag publish. No package binaries are uploaded to GitHub.
- Review and merge the codex/release-VERSION PR before the next publication.
  It snapshots Unreleased from the published commit and updates the local
  Version only. Preserve newer entries if resolving conflicts. API validation
  baselines are reviewed separately. The repo must allow Actions to create PRs.
  If recording fails, rerun failed jobs. Existing tags and release branches
  are checked for conflicts and never force-updated.
