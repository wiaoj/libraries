#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 2 ]]; then
    echo "Usage: bash $0 <local package feed> <exact version>" >&2
    exit 2
fi
feed="$(cd "$1" && pwd -P)"
version="$2"
[[ "$version" =~ ^[0-9][0-9A-Za-z.+-]*$ ]] || exit 2
fixture="$(cd "$(dirname "$0")" && pwd -P)"
repo="$(cd "$fixture/../../.." && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

cp "$fixture/Consumer.csproj.in" "$work/Consumer.csproj"
cp "$fixture/Program.cs" "$repo/global.json" "$work/"
cd "$work"
export NUGET_PACKAGES="$work/packages"
export NUGET_HTTP_CACHE_PATH="$work/http-cache"
cat > NuGet.Config <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear /></packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Wiaoj.*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
# NuGet writes escaped XML values itself, including local paths containing ampersands.
dotnet nuget add source "$feed" --name local --configfile NuGet.Config
dotnet nuget add source https://api.nuget.org/v3/index.json --name nuget --configfile NuGet.Config
dotnet publish Consumer.csproj -c Release -o "$work/publish" -p:SmokePackageVersion="$version"
for package in wiaoj.serialization.systemtextjson wiaoj.serialization.dependencyinjection wiaoj.serialization.abstractions wiaoj.serialization.compression; do
    test -f "$NUGET_PACKAGES/$package/$version/$package.$version.nupkg"
done
file "$work/publish/Consumer" | grep -F 'ELF 64-bit'
"$work/publish/Consumer"
