#!/usr/bin/env bash
set -euo pipefail

fixture="$(cd "$(dirname "$0")" && pwd -P)"
repo="$(cd "$fixture/../../.." && pwd -P)"
baseline=8bef0407d36ae22b2ef339b45340799ffedcf2c0
# Preserve the established baseline consumer's patched runtime, not the historical
# adapter commit's 3.1.8 floor (GHSA-qhrr-8q5h-9q3h). The candidate uses its own pin.
baseline_messagepack=3.1.9
candidate_messagepack="$(sed -n 's/^[[:space:]]*<PackageVersion Include="MessagePack" Version="\([^"]*\)"[[:space:]]*\/>.*$/\1/p' "$repo/Directory.Packages.props")"
if [[ ! "$candidate_messagepack" =~ ^[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$ ]]; then
    printf 'Expected one explicit MessagePack version in Directory.Packages.props.\n' >&2
    exit 1
fi
work="$(mktemp -d)"
trap 'git -C "$repo" worktree remove --force "$work/baseline" 2>/dev/null || true; rm -rf -- "$work"' EXIT
git -C "$repo" worktree add --detach "$work/baseline" "$baseline"

pack() {
    local root="$1" feed="$2" version="$3"
    (
        cd "$root"
        for project in \
            src/Preconditions/Wiaoj.Preconditions \
            src/Extensions/DependencyInjection/Wiaoj.Extensions.DependencyInjection \
            src/Serialization/Core/Wiaoj.Serialization.Abstractions \
            src/Serialization/Core/Wiaoj.Serialization.DependencyInjection \
            src/Serialization/Implementations/Wiaoj.Serialization.SystemTextJson \
            src/Serialization/Implementations/Wiaoj.Serialization.MessagePack \
            src/Serialization/Implementations/Wiaoj.Serialization.MemoryPack \
            src/Serialization/Implementations/Wiaoj.Serialization.Bson \
            src/Serialization/Implementations/Wiaoj.Serialization.YamlDotNet \
            src/Serialization/Features/Wiaoj.Serialization.Compression \
            src/Serialization/Features/Wiaoj.Serialization.Transcoding; do
            dotnet pack "$project/${project##*/}.csproj" -c Release -o "$feed" \
                -p:PackageVersion="$version" -p:GeneratePackageOnBuild=false
        done
    )
}

# Native dotnet/NuGet on Windows needs a drive-qualified path in settings and environment variables.
# They otherwise receive the Git Bash /c/... spelling, which NuGet rejects as a source.
native_path() {
    if command -v cygpath >/dev/null 2>&1; then
        cygpath -aw "$1"
    else
        printf '%s\n' "$1"
    fi
}

consumer() {
    local app="$1" feed="$2" version="$3" messagepack_version="$4"
    mkdir -p "$app"
    cp "$fixture/Consumer.csproj.in" "$app/Consumer.csproj"
    cp "$fixture/Program.cs" "$repo/global.json" "$app/"
    (
        cd "$app"
        export NUGET_PACKAGES="$(native_path "$app/packages")"
        export NUGET_HTTP_CACHE_PATH="$(native_path "$app/http-cache")"
        feed_xml="$(native_path "$feed" | sed -e 's/[&]/\&amp;/g' -e 's/"/\&quot;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g')"
        cat > NuGet.Config <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$feed_xml" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Wiaoj.*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
        dotnet restore Consumer.csproj --configfile NuGet.Config --packages "$NUGET_PACKAGES" -p:SmokeVersion="$version" -p:MessagePackSmokeVersion="$messagepack_version"
        dotnet build Consumer.csproj --no-restore -c Release -o "$app/out" \
            -p:SmokeVersion="$version" -p:MessagePackSmokeVersion="$messagepack_version"
        test -f "$app/packages/messagepack/$messagepack_version/messagepack.$messagepack_version.nupkg"
        grep -Fq "\"MessagePack/$messagepack_version\"" "$app/out/Consumer.deps.json"
        printf '%s resolves MessagePack %s\n' "$version" "$messagepack_version"
        for package in systemtextjson messagepack memorypack bson yamldotnet compression transcoding dependencyinjection abstractions; do
            id="wiaoj.serialization.$package"
            test -f "$app/packages/$id/$version/$id.$version.nupkg"
        done
    )
}

pack "$work/baseline" "$work/baseline-feed" 1.0.0-wire-baseline
pack "$repo" "$work/candidate-feed" 1.0.0-wire-candidate
consumer "$work/old-app" "$work/baseline-feed" 1.0.0-wire-baseline "$baseline_messagepack"
consumer "$work/new-app" "$work/candidate-feed" 1.0.0-wire-candidate "$candidate_messagepack"

echo "Baseline writer -> candidate reader"
dotnet "$work/old-app/out/Consumer.dll" write "$work/old-fixtures"
dotnet "$work/new-app/out/Consumer.dll" read "$work/old-fixtures"
echo "Candidate writer -> baseline reader"
dotnet "$work/new-app/out/Consumer.dll" write "$work/new-fixtures"
dotnet "$work/old-app/out/Consumer.dll" read "$work/new-fixtures"
