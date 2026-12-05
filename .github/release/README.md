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
