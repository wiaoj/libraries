#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 3 ]]; then
    echo "Usage: bash $0 <pre-unification baseline checkout> <new NuGet feed> <new package version>" >&2
    exit 2
fi
base="$(cd "$1" && pwd -P)"
new_feed="$(cd "$2" && pwd -P)"
new_version="$3"
[[ "$new_version" =~ ^[0-9][0-9A-Za-z.+-]*$ ]] || exit 2
fixture="$(cd "$(dirname "$0")" && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
old_version="1.0.1-abi-baseline"
mkdir "$work/baseline-feed"

(
    cd "$base"
    for project in \
        src/Preconditions/Wiaoj.Preconditions/Wiaoj.Preconditions.csproj \
        src/Extensions/Primitives/Wiaoj.Primitives/Wiaoj.Primitives.csproj \
        src/Identifiers/Wiaoj.Identifiers.Abstractions/Wiaoj.Identifiers.Abstractions.csproj; do
        dotnet pack "$project" -c Release -o "$work/baseline-feed" \
            -p:PackageVersion="$old_version" -p:GeneratePackageOnBuild=false
    done
)

cp -R "$fixture/LegacyConsumer" "$work/LegacyConsumer"
cp "$base/global.json" "$work/global.json"
cd "$work"
export NUGET_PACKAGES="$work/packages"
cat > NuGet.Config <<'CONFIG'
<configuration>
  <packageSources>
    <clear />
    <add key="baseline" value="./baseline-feed" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="baseline"><package pattern="Wiaoj.*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
CONFIG

dotnet build LegacyConsumer/LegacyConsumer.csproj -c Release -o "$work/consumer" \
    -p:IdentifierBaselinePackageVersion="$old_version"
echo "Running against the pre-unification baseline package."
dotnet "$work/consumer/LegacyConsumer.dll"
dotnet "$work/consumer/LegacyConsumer.dll" --old-dual

package="$(find "$new_feed" -maxdepth 1 -iname "Wiaoj.Identifiers.Abstractions.${new_version}.nupkg" -print -quit)"
[[ -n "$package" ]]
unzip -p "$package" 'lib/net11.0/Wiaoj.Identifiers.Abstractions.dll' > "$work/new.dll"
[[ -s "$work/new.dll" ]]
mv "$work/new.dll" "$work/consumer/Wiaoj.Identifiers.Abstractions.dll"
echo "Running the same, unrecompiled consumer with only the Identifier assembly swapped."
dotnet "$work/consumer/LegacyConsumer.dll"
dotnet "$work/consumer/LegacyConsumer.dll" --new-dual
