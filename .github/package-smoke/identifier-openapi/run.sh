#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 2 ]]; then
    echo "Usage: bash $0 <local NuGet feed directory> <exact package version>" >&2
    exit 2
fi
feed="$(cd "$1" && pwd -P)"
version="$2"
[[ "$version" =~ ^[0-9][0-9A-Za-z.+-]*$ ]] || exit 2
fixture="$(cd "$(dirname "$0")" && pwd -P)"
repo="$(cd "$fixture/../../.." && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

cp "$fixture/Program.cs" "$fixture/Smoke.csproj" "$repo/global.json" "$work/"
cd "$work"
export NUGET_PACKAGES="$work/packages"
printf '%s\n' '<?xml version="1.0" encoding="utf-8"?>' '<configuration>' '<packageSources><clear /></packageSources>' '</configuration>' > NuGet.Config
dotnet nuget add source "$feed" --name local --configfile NuGet.Config
dotnet nuget add source https://api.nuget.org/v3/index.json --name nuget --configfile NuGet.Config
sed -i '/<\/configuration>/i\  <packageSourceMapping><packageSource key="local"><package pattern="Wiaoj.*" /></packageSource><packageSource key="nuget"><package pattern="*" /></packageSource></packageSourceMapping>' NuGet.Config

dotnet run --project Smoke.csproj -c Release -p:SmokePackageVersion="$version"
