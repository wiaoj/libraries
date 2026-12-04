#!/usr/bin/env bash
set -euo pipefail

fixture="$(cd "$(dirname "$0")" && pwd -P)"
repo="$(cd "$fixture/../../.." && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
baseline=0.4.0-alpha.5
candidate=1.0.0-security-candidate
public_feed=https://api.nuget.org/v3/index.json

packages=(
    wiaoj.preconditions wiaoj.primitives wiaoj.extensions.dependencyinjection wiaoj.security.abstractions wiaoj.security
    wiaoj.serialization.abstractions wiaoj.serialization.dependencyinjection wiaoj.serialization.systemtextjson
    wiaoj.serialization.security
)
pack() {
    cd "$repo"
    for project in \
        src/Preconditions/Wiaoj.Preconditions \
        src/Extensions/Primitives/Wiaoj.Primitives \
        src/Extensions/DependencyInjection/Wiaoj.Extensions.DependencyInjection \
        src/Extensions/Security/Wiaoj.Security.Abstractions \
        src/Extensions/Security/Wiaoj.Security \
        src/Serialization/Core/Wiaoj.Serialization.Abstractions \
        src/Serialization/Core/Wiaoj.Serialization.DependencyInjection \
        src/Serialization/Implementations/Wiaoj.Serialization.SystemTextJson \
        src/Serialization/Features/Wiaoj.Serialization.Security; do
        dotnet pack "$project/${project##*/}.csproj" -c Release -o "$work/local-feed" \
            -p:PackageVersion="$candidate" -p:GeneratePackageOnBuild=false
    done
}

build() {
    local app="$1" version="$2" mode="$3"
    mkdir -p "$app"
    cp "$fixture/Consumer.csproj.in" "$app/Consumer.csproj"
    cp "$fixture/Program.cs" "$repo/global.json" "$app/"
    (
        cd "$app"
        export NUGET_PACKAGES="$app/packages"
        export NUGET_HTTP_CACHE_PATH="$app/http-cache"
        cat > NuGet.Config <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear /></packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="Wiaoj.*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
        dotnet nuget add source "$public_feed" --name nuget --configfile NuGet.Config
        if [[ "$mode" == candidate ]]; then
            dotnet nuget add source "$work/local-feed" --name candidate --configfile NuGet.Config
        else
            # The released fixture resolves every package from the official public feed only.
            cat > NuGet.Config <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear /><add key="nuget" value="https://api.nuget.org/v3/index.json" /></packageSources>
</configuration>
XML
        fi
        dotnet build Consumer.csproj -c Release -o "$app/out" -p:SmokeVersion="$version"
        for id in "${packages[@]}"; do
            archive="$NUGET_PACKAGES/$id/$version/$id.$version.nupkg"
            test -f "$archive"
            if [[ "$mode" == released ]]; then
                printf '%s/%s ' "$id" "$version"
                sha512sum "$archive" | cut -d' ' -f1
            fi
        done
    )
}

pack
build "$work/released" "$baseline" released
build "$work/candidate" "$candidate" candidate
echo "Published packages -> current packages"
dotnet "$work/released/out/Consumer.dll" write "$work/released-fixtures"
dotnet "$work/candidate/out/Consumer.dll" read "$work/released-fixtures"
echo "Current packages -> published packages"
dotnet "$work/candidate/out/Consumer.dll" write "$work/candidate-fixtures"
dotnet "$work/released/out/Consumer.dll" read "$work/candidate-fixtures"
