param(
    [Parameter(Mandatory = $true)]
    [string] $ScratchDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$source = Join-Path $repo 'src/LoadBalancing'
$work = Join-Path ([IO.Path]::GetFullPath($ScratchDirectory)) ("load-balancing-smoke-" + [Guid]::NewGuid().ToString("N"))
$feed = Join-Path $work "feed"
$consumer = Join-Path $work "consumer"
$packageCache = Join-Path $work "nuget-cache"
$version = '0.0.0-lb423'
$packages = @('Wiaoj.LoadBalancing.Abstractions', 'Wiaoj.LoadBalancing', 'Wiaoj.LoadBalancing.HealthChecks',
    'Wiaoj.LoadBalancing.Http', 'Wiaoj.LoadBalancing.RateLimiting')
$previousCache = $env:NUGET_PACKAGES
$insideConsumer = $false

try {
    New-Item -ItemType Directory -Path $feed, $consumer | Out-Null
    Push-Location $source
    try {
        $candidateSdk = (dotnet --version).Trim()
        foreach ($name in $packages) {
            dotnet pack (Join-Path $source "$name/$name.csproj") -c Release --no-build --no-restore -o $feed "-p:Version=$version"
        }
    } finally {
        Pop-Location
    }

    Copy-Item (Join-Path $PSScriptRoot 'Consumer.csproj.in') (Join-Path $consumer 'Consumer.csproj')
    Copy-Item (Join-Path $PSScriptRoot 'Program.cs.in') (Join-Path $consumer 'Program.cs')
    Copy-Item (Join-Path $repo 'global.json') (Join-Path $consumer 'global.json')
    $env:NUGET_PACKAGES = $packageCache
    Push-Location $consumer
    $insideConsumer = $true
    $consumerSdk = (dotnet --version).Trim()
    if ($consumerSdk -ne $candidateSdk) { throw "Consumer SDK $consumerSdk differs from candidate SDK $candidateSdk." }
    Write-Host "External consumer SDK: $consumerSdk"
    # Pin candidates to this isolated feed; release dependencies are allowed only via the public feed.
    $feedXml = [System.Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources>
    <clear/><add key="candidate" value="$feedXml"/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/>
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="Wiaoj.LoadBalancing"/><package pattern="Wiaoj.LoadBalancing.*"/></packageSource>
    <packageSource key="nuget.org"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content NuGet.Config -Encoding utf8
    dotnet restore Consumer.csproj --configfile NuGet.Config "-p:SmokeVersion=$version"
    dotnet run --project Consumer.csproj -c Release --no-restore "-p:SmokeVersion=$version"
} finally {
    if ($insideConsumer) { Pop-Location }
    $env:NUGET_PACKAGES = $previousCache
    if (Test-Path $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
