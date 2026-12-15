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

# Resolve the upgraded package as a NuGet consumer would. Do not mix a new
# library assembly with the old dependency manifest or dependency binaries.
mkdir "$work/upgrade"
cat > "$work/upgrade/NuGet.Config" <<'CONFIG'
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="./unused-candidate-path" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="Wiaoj.*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
CONFIG
# Let NuGet serialize the path, including any XML-special characters.
dotnet nuget update source candidate --source "$new_feed" --configfile "$work/upgrade/NuGet.Config"
cp "$base/global.json" "$work/upgrade/global.json"
cp -R "$fixture/LegacyConsumer" "$work/upgrade/LegacyConsumer"
# Build the host for its dependency graph only. The baseline dual-backing
# declaration deliberately needs an explicit codec if recompiled today.
printf 'return;\n' > "$work/upgrade/LegacyConsumer/Program.cs"
(
    cd "$work/upgrade"
    export NUGET_PACKAGES="$work/upgrade/packages"
    dotnet restore LegacyConsumer/LegacyConsumer.csproj --configfile "$work/upgrade/NuGet.Config" \
        -p:IdentifierBaselinePackageVersion="$new_version"
    dotnet publish LegacyConsumer/LegacyConsumer.csproj -c Release -o "$work/upgraded" --no-restore \
        -p:IdentifierBaselinePackageVersion="$new_version"
)

echo "Running the original compiled consumer with the upgraded NuGet dependency graph."
# Keep the freshly resolved runtimeconfig and deps manifest. Replacing only
# the *consumer* assembly preserves the ABI check for its original IL.
cp "$work/consumer/LegacyConsumer.dll" "$work/upgraded/LegacyConsumer.dll"
dotnet "$work/upgraded/LegacyConsumer.dll"
dotnet "$work/upgraded/LegacyConsumer.dll" --new-dual
