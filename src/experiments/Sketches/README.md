# Sketches experiments

A sketch is a compact summary of a stream. Instead of retaining every identity
or keeping an exact count for every key, it trades some accuracy for bounded
state. These three prototypes answer different questions; they are not a
package named `Wiaoj.Sketches`, parts of BloomFilter or DistributedCounter,
or dependencies of any shipping project.

| Question | Prototype | Output and trade-off |
| --- | --- | --- |
| How many different URLs did these crawl workers see? | [HyperLogLog](HyperLogLog/README.md) | Approximate distinct count; compatible sketches can merge overlapping observations. It cannot list URLs or check membership. |
| How frequently did this particular item appear? | [Count-Min Sketch](CountMinSketch/README.md) | A point estimate for a supplied key. Collisions can inflate it, and merges require disjoint event contributions. It cannot enumerate keys. |
| Which items might be most frequent if I do not know their keys yet? | [Space-Saving Top-K](SpaceSavingTopK/README.md) | At most K candidate keys with count intervals. Under heavy churn, the candidate set need not contain the exact top K. This prototype does not merge across shards. |

For exact counts use exact storage; for probable membership use a membership
filter. Treat these sketches as exploratory telemetry or candidate selection.
Do not use their approximate output for billing, quota enforcement, security
decisions, or irreversible actions. None of the prototypes promise a stable
storage format, thread safety, or interoperability between releases.

## Use from another project

Add a project reference from a .NET 11 non-packable app or experiment. Resolve
the path relative to the consuming project (the example consumer is one
directory below the repository root):

```xml
<PropertyGroup>
  <IsPackable>false</IsPackable>
</PropertyGroup>
<ItemGroup>
  <ProjectReference Include="../src/experiments/Sketches/Wiaoj.Sketches.csproj" />
</ItemGroup>
```

Import `Wiaoj.Sketches` in code. A separate repository needs an accessible
Libraries checkout, ideally pinned for reproducibility; point its reference at
that checkout and use the dependency sources needed for its centrally pinned
`System.IO.Hashing`. Do not add the reference to projects that pack or publish
NuGet packages: a consumer of such a package could not restore an unpublished
Sketches dependency. There is no commitment to maintain this experimental API.

## Verify

Run from the repository root with the SDK in [global.json](../../../global.json):

```sh
dotnet run --project src/experiments/Sketches/HyperLogLog -c Release
dotnet run --project src/experiments/Sketches/CountMinSketch -c Release
```

Both verifier projects reference the library as consumers. The second executable runs both the Count-Min and Space-Saving verifiers; the
implementations are separate and neither algorithm depends on the other. Their
READMEs describe the examples, exact assumptions and measured evidence. Both
verifiers are outside the production solution, standard test filter, and NuGet
release list, and use synthetic input without needing a live service.

Original proposal and experiments: [#29](https://github.com/wiaoj/libraries/issues/29)
and [#436](https://github.com/wiaoj/libraries/pull/436) for HyperLogLog;
[#30](https://github.com/wiaoj/libraries/issues/30),
[#438](https://github.com/wiaoj/libraries/pull/438) and
[#440](https://github.com/wiaoj/libraries/pull/440) for Count-Min and Space-Saving.
