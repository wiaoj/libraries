#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 2 ]]; then
    echo "Usage: bash $0 <local NuGet feed directory> <exact package version>" >&2
    exit 2
fi
feed="$(cd "$1" && pwd -P)"
version="$2"
[[ "$version" =~ ^[0-9][0-9A-Za-z.+-]*$ ]] || exit 2
# Both Roslyn assets must reach a NuGet consumer; Workspaces/MEF are supplied by the IDE.
package="$(find "$feed" -maxdepth 1 -iname "Wiaoj.Identifiers.Abstractions.${version}.nupkg" -print -quit)"
[[ -n "$package" ]]
entries="$(unzip -Z1 "$package")"
grep -Fxq 'analyzers/dotnet/cs/Wiaoj.Identifiers.Generators.dll' <<< "$entries"
grep -Fxq 'analyzers/dotnet/cs/Wiaoj.Identifiers.CodeFixes.dll' <<< "$entries"
if grep -Eq '/(Microsoft\.CodeAnalysis|System\.Composition)[^/]*\.dll$' <<< "$entries"; then
    echo "Do not redistribute the IDE's Roslyn or MEF assemblies." >&2
    exit 1
fi
fixture="$(cd "$(dirname "$0")" && pwd -P)"
repo="$(cd "$fixture/../../.." && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

cp -R "$fixture/Contracts" "$fixture/Host" "$work/"
cp "$repo/global.json" "$work/"
cd "$work"
export NUGET_PACKAGES="$work/packages"

# Build out of tree with an empty global package cache. Wiaoj packages must come from the supplied feed.
printf '%s\n' '<?xml version="1.0" encoding="utf-8"?>' '<configuration>' '<packageSources><clear /></packageSources>' '</configuration>' > NuGet.Config
dotnet nuget add source "$feed" --name local --configfile NuGet.Config
dotnet nuget add source https://api.nuget.org/v3/index.json --name nuget --configfile NuGet.Config
sed -i '/<\/configuration>/i\  <packageSourceMapping><packageSource key="local"><package pattern="Wiaoj.*" /></packageSource><packageSource key="nuget"><package pattern="*" /></packageSource></packageSourceMapping>' NuGet.Config

dotnet publish Host/Host.csproj -c Release -o "$work/publish" \
    -p:SmokePackageVersion="$version"
"$work/publish/Host"
