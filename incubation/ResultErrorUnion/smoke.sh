#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"

# Ordinary .NET 11 JIT ProjectReference smoke: do not fetch the package validation
# baseline or linker tools, or produce packages. Both Results projects normally enable
# the single-file analyzer, which also requests the linker pack. This is not an AOT or pack test.
props=(-p:GeneratePackageOnBuild=false -p:EnablePackageValidation=false
       -p:IsAotCompatible=false -p:IsTrimmable=false -p:EnableTrimAnalyzer=false
       -p:EnableAotAnalyzer=false -p:EnableSingleFileAnalyzer=false)
# Avoid MSBuild worker and Roslyn compiler-server IPC on restricted hosts.
serial=(-m:1 -nr:false -p:UseSharedCompilation=false)
dotnet restore ResultErrorUnion.csproj --configfile NuGet.Config --disable-build-servers \
    "${serial[@]}" "${props[@]}"
dotnet build ResultErrorUnion.csproj -c Release --no-restore --disable-build-servers \
    "${serial[@]}" "${props[@]}"
dotnet ./bin/Release/net11.0/ResultErrorUnion.dll

if output=$(dotnet build ResultErrorUnion.csproj -c Release --no-restore --disable-build-servers \
    "${serial[@]}" "${props[@]}" -p:IncludeNegativeCases=true 2>&1); then
    echo 'The incomplete switch and implicit legacy conversion unexpectedly compiled.' >&2
    exit 1
fi
negative='NegativeCases\.cs\([0-9]+,[0-9]+\): error '
if ! grep -Eq "${negative}CS8509:" <<< "$output" ||
   ! grep -Eq "${negative}CS0029:" <<< "$output" ||
   grep -E ': error ' <<< "$output" | grep -Ev "${negative}(CS8509|CS0029):" >/dev/null; then
    printf '%s\n' "$output" >&2
    echo 'Expected only CS8509 (missing LegacyError) and CS0029 (raw Error) in the negative fixture.' >&2
    exit 1
fi
echo 'PASS compiler: missing LegacyError rejected (CS8509); raw Error rejected (CS0029).'
