#!/usr/bin/env bash
set -euo pipefail
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd -- "$here/../.." && pwd)
if [[ $# -gt 1 ]] || { [[ $# -eq 1 ]] && [[ "$1" != /* || ! -f "$1" ]]; }; then
  echo "Usage: bash verify.sh [absolute-path-to-NuGet.Config]" >&2
  exit 2
fi
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
cp -- "$repo/Directory.Build.props" "$repo/Directory.Packages.props" "$repo/global.json" "$here/CuckooFilter.cs" "$here/Verify.cs" "$scratch/"
cp -- "$here/CuckooFilter.csproj.in" "$scratch/CuckooFilter.csproj"
cd -- "$scratch"
if [[ $# -eq 1 ]]; then
  dotnet restore CuckooFilter.csproj --configfile "$1"
else
  dotnet restore CuckooFilter.csproj
fi
dotnet build CuckooFilter.csproj -c Release --no-restore --disable-build-servers -p:UseSharedCompilation=false
dotnet bin/Release/net11.0/CuckooFilter.dll
