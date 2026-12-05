#!/usr/bin/env bash
set -euo pipefail

fixture="$(cd "$(dirname "$0")" && pwd -P)"
repo="$(cd "$fixture/../../.." && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
version=1.0.0-di-registration-candidate
official=https://api.nuget.org/v3/index.json
rid=linux-x64

if [[ "$(uname -s)" != Linux || "$(uname -m)" != x86_64 ]]; then
    echo "This Native AOT smoke currently requires Linux x64." >&2
    exit 2
fi
if [[ $# -gt 1 ]] || { [[ $# -eq 1 ]] && [[ "$1" != /* || ! -d "$1" ]]; }; then
    echo "Usage: bash run.sh [absolute-path-to-offline-toolchain-feed]" >&2
    exit 2
fi
upstream="${1:-$official}"

make_config() {
    local config="$1"
    cat > "$config" <<'XML'
<configuration>
  <packageSources><clear /></packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="Wiaoj.Extensions.DependencyInjection" /><package pattern="Wiaoj.Preconditions" /></packageSource>
    <packageSource key="upstream"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
    dotnet nuget add source "$work/candidate" --name candidate --configfile "$config"
    dotnet nuget add source "$upstream" --name upstream --configfile "$config"
}

mkdir -p "$work/candidate" "$work/pack"
cat > "$work/pack/NuGet.Config" <<'XML'
<configuration><packageSources><clear /></packageSources></configuration>
XML
dotnet nuget add source "$upstream" --name upstream --configfile "$work/pack/NuGet.Config"
(
    cd "$repo"
    export NUGET_PACKAGES="$work/pack/packages" NUGET_HTTP_CACHE_PATH="$work/pack/http-cache"
    for project in \
        src/Preconditions/Wiaoj.Preconditions/Wiaoj.Preconditions.csproj \
        src/Extensions/DependencyInjection/Wiaoj.Extensions.DependencyInjection/Wiaoj.Extensions.DependencyInjection.csproj; do
        dotnet restore "$project" --configfile "$work/pack/NuGet.Config"
        dotnet pack "$project" -c Release --no-restore -o "$work/candidate" \
            -p:PackageVersion="$version" -p:GeneratePackageOnBuild=false
    done
)

for mode in Jit Aot TrimUnsafeScan; do
    app="$work/$mode"
    mkdir "$app"
    cp "$fixture/Consumer.csproj.in" "$app/Consumer.csproj"
    cp "$fixture/$mode.cs" "$app/Program.cs"
    cp "$fixture/ProbeServices.cs" "$repo/global.json" "$app/"
    (
        cd "$app"
        export NUGET_PACKAGES="$app/packages" NUGET_HTTP_CACHE_PATH="$app/http-cache"
        make_config "$app/NuGet.Config"
        if [[ "$mode" == Jit ]]; then
            dotnet restore Consumer.csproj --configfile NuGet.Config -p:SmokeVersion="$version"
            dotnet build Consumer.csproj --no-restore -c Release -o "$app/out" -p:SmokeVersion="$version"
        elif [[ "$mode" == Aot ]]; then
            dotnet restore Consumer.csproj --configfile NuGet.Config -r "$rid" -p:SmokeVersion="$version" -p:PublishAot=true
            dotnet publish Consumer.csproj --no-restore -c Release -r "$rid" -o "$app/out" \
                -p:SmokeVersion="$version" -p:PublishAot=true \
                -p:ILLinkTreatWarningsAsErrors=true -p:TrimmerSingleWarn=false
        else
            dotnet restore Consumer.csproj --configfile NuGet.Config \
                -p:SmokeVersion="$version" -p:EnableTrimAnalyzer=true
            log="$app/build.log"
            if dotnet build Consumer.csproj --no-restore -c Release \
                -p:SmokeVersion="$version" -p:EnableTrimAnalyzer=true -p:WarningsAsErrors=IL2026 >"$log" 2>&1; then
                cat "$log" >&2
                echo "Expected the trim analyzer to reject Scan on the candidate package." >&2
                exit 1
            fi
            expected='Program\.cs\([0-9]+,[0-9]+\): error IL2026: .*AssemblyScanningExtensions\.Scan\('
            if ! grep -Eq "$expected" "$log" ||
                grep -E ': error ' "$log" | grep -Ev "$expected" >/dev/null; then
                cat "$log" >&2
                echo "Expected only the Scan IL2026 error at the consumer call site." >&2
                exit 1
            fi
        fi
        for id in Wiaoj.Extensions.DependencyInjection Wiaoj.Preconditions; do
            lower="${id,,}"
            cmp "$work/candidate/$id.$version.nupkg" "$NUGET_PACKAGES/$lower/$version/$lower.$version.nupkg"
        done
        if [[ "$mode" == Jit ]]; then
            dotnet "$app/out/Consumer.dll"
        elif [[ "$mode" == Aot ]]; then
            "$app/out/Consumer"
        else
            echo "Trim analyzer reports IL2026 at the packaged Scan call site."
        fi
    )
done
