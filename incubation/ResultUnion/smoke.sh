#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"

dotnet restore ResultUnion.csproj --configfile NuGet.Config --disable-build-servers
dotnet run --project ResultUnion.csproj -c Release --no-restore --disable-build-servers

if output=$(dotnet build ResultUnion.csproj -c Release --no-restore --disable-build-servers -p:IncludeNegativeCases=true 2>&1); then
    echo 'The incomplete switch and implicit raw Error unexpectedly compiled.' >&2
    exit 1
fi

negative='NegativeCases\.cs\([0-9]+,[0-9]+\): error '
if ! grep -Eq "${negative}CS8509:" <<< "$output" ||
   ! grep -Eq "${negative}CS0029:" <<< "$output" ||
   grep -E ': error ' <<< "$output" | grep -Ev "${negative}(CS8509|CS0029):" >/dev/null; then
    printf '%s\n' "$output" >&2
    echo 'Expected only CS8509 (missing Failure) and CS0029 (raw Error) in the negative fixture.' >&2
    exit 1
fi

echo 'PASS compiler: missing Failure rejected (CS8509); raw Error rejected (CS0029).'
