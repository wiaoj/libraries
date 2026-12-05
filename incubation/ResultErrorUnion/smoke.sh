#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"

# Ordinary .NET 11 JIT ProjectReference smoke: do not fetch the package validation
# baseline or linker tools, or produce packages. This proves neither packaging nor AOT.
props=(-p:GeneratePackageOnBuild=false -p:EnablePackageValidation=false
       -p:IsAotCompatible=false -p:IsTrimmable=false -p:EnableTrimAnalyzer=false
       -p:EnableAotAnalyzer=false)
dotnet restore ResultErrorUnion.csproj --configfile NuGet.Config --disable-build-servers "${props[@]}"
dotnet run --project ResultErrorUnion.csproj -c Release --no-restore --disable-build-servers "${props[@]}"

if output=$(dotnet build ResultErrorUnion.csproj -c Release --no-restore --disable-build-servers \
    "${props[@]}" -p:IncludeNegativeCases=true 2>&1); then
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
