#!/usr/bin/env bash
set -euo pipefail

here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd -- "$here/../../../.." && pwd)
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
cp -- "$repo/Directory.Build.props" "$repo/Directory.Packages.props" "$repo/global.json" "$scratch/"
cp -- "$here/HyperLogLog.cs" "$here/Verify.cs" "$scratch/"
cp -- "$here/HyperLogLog.csproj.in" "$scratch/HyperLogLog.csproj"

cd -- "$scratch"
if [[ $# -gt 1 ]]; then
  echo "Usage: bash verify.sh [NuGet.Config]" >&2
  exit 2
elif [[ $# -eq 1 ]]; then
  if [[ "$1" != /* || ! -f "$1" ]]; then
    echo "NuGet.Config must be an existing absolute path." >&2
    exit 2
  fi
  dotnet restore HyperLogLog.csproj --configfile "$1"
else
  dotnet restore HyperLogLog.csproj
fi
dotnet build HyperLogLog.csproj -c Release --no-restore
dotnet bin/Release/net11.0/HyperLogLog.dll
