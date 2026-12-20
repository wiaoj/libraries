param(
    [Parameter(Mandatory = $true)]
    [string] $ScratchDirectory,
    [ValidateSet('core', 'healthchecks', 'http', 'ratelimiting', 'all')]
    [string[]] $Profiles = @('all')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$work = Join-Path ([IO.Path]::GetFullPath($ScratchDirectory)) ("load-balancing-smoke-" + [Guid]::NewGuid().ToString("N"))
$feed = Join-Path $work "feed"
$packageCache = Join-Path $work "nuget-cache"
$version = '0.0.0-lb423'
# Keep the first-party graph on the same candidate version; no published Wiaoj artifact
# may stand in for a ProjectReference. A new first-party dependency must join this list.
$projects = @(
    'Preconditions/Wiaoj.Preconditions',
    'Extensions/Abstractions/Wiaoj.Abstractions',
    'Extensions/Concurrency/Wiaoj.Concurrency',
    'Extensions/Primitives/Wiaoj.Primitives',
    'Extensions/Wiaoj.Extensions',
    'DistributedCounter/Wiaoj.DistributedCounter.Abstractions',
    'DistributedCounter/Wiaoj.DistributedCounter',
    'RateLimiting/Wiaoj.RateLimiting.Abstractions',
    'RateLimiting/Wiaoj.RateLimiting',
    'LoadBalancing/Wiaoj.LoadBalancing.Abstractions',
    'LoadBalancing/Wiaoj.LoadBalancing',
    'LoadBalancing/Wiaoj.LoadBalancing.HealthChecks',
    'LoadBalancing/Wiaoj.LoadBalancing.Http',
    'LoadBalancing/Wiaoj.LoadBalancing.RateLimiting'
)
$packageIds = $projects | ForEach-Object { Split-Path $_ -Leaf }
$previousCache = $env:NUGET_PACKAGES

try {
    New-Item -ItemType Directory -Path $feed | Out-Null
    Push-Location $repo
    try {
        $candidateSdk = (dotnet --version).Trim()
        foreach ($project in $projects) {
            $name = Split-Path $project -Leaf
            $path = Join-Path $repo "src/$project/$name.csproj"
            # Restore and build this candidate's source graph here. A clean runner
            # must not rely on test projects (or sample compilation) for its assets.
            Write-Host "Pack isolated candidate: $name"
            dotnet pack $path -c Release --disable-build-servers -o $feed "-p:Version=$version" -p:GeneratePackageOnBuild=false
            $package = Join-Path $feed "$name.$version.nupkg"
            $archive = [IO.Compression.ZipFile]::OpenRead($package)
            try {
                $entry = $archive.GetEntry("$name.nuspec")
                $reader = [IO.StreamReader]::new($entry.Open())
                try { [xml] $spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
                if ($spec.package.metadata.id -ne $name -or $spec.package.metadata.version -ne $version) {
                    throw "Unexpected package identity: $package"
                }
                if ($name -like 'Wiaoj.LoadBalancing*') {
                    if ($spec.package.metadata.readme -ne 'README.md' -or
                        $null -eq $archive.GetEntry('README.md') -or
                        $null -eq $archive.GetEntry("lib/net11.0/$name.dll")) {
                        throw "Missing Load Balancing README or net11.0 binary: $package"
                    }
                }
                foreach ($dependency in $spec.SelectNodes("//*[local-name()='dependency']")) {
                    if ($dependency.id -like 'Wiaoj.*' -and
                        ($dependency.id -notin $packageIds -or $dependency.version -ne $version)) {
                        throw "$name has a first-party dependency outside the candidate graph: $($dependency.id) $($dependency.version)"
                    }
                }
            } finally {
                $archive.Dispose()
            }
        }
        Write-Host "Validated isolated candidates: $($packageIds.Count)"
    } finally {
        Pop-Location
    }

    $env:NUGET_PACKAGES = $packageCache
    $feedXml = [System.Security.SecurityElement]::Escape($feed)
    foreach ($profile in $Profiles) {
        $consumer = Join-Path $work "consumer-$profile"
        New-Item -ItemType Directory -Path $consumer | Out-Null
        $packages = switch ($profile) {
            'core' { @('Wiaoj.LoadBalancing') }
            'healthchecks' { @('Wiaoj.LoadBalancing', 'Wiaoj.LoadBalancing.HealthChecks') }
            'http' { @('Wiaoj.LoadBalancing', 'Wiaoj.LoadBalancing.Http') }
            'ratelimiting' { @('Wiaoj.LoadBalancing', 'Wiaoj.LoadBalancing.RateLimiting') }
            'all' {
                @('Wiaoj.LoadBalancing', 'Wiaoj.LoadBalancing.HealthChecks',
                    'Wiaoj.LoadBalancing.Http', 'Wiaoj.LoadBalancing.RateLimiting')
            }
        }
        $references = ($packages | ForEach-Object {
            "    <PackageReference Include=`"$_`" Version=`"[`$(SmokeVersion)]`" />"
        }) -join "`n"
        @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
$references
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $consumer 'Consumer.csproj') -Encoding utf8

        $program = switch ($profile) {
            'core' {
                @'
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

EndpointPool<string> pool = new([new(EndpointId.From("core"), "worker")]);
ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
if(!selector.TryAcquire(default, out var lease))
    throw new InvalidOperationException("Core-only consumption failed to acquire.");
using(lease) {
    if(lease.Endpoint != "worker")
        throw new InvalidOperationException("Core-only consumption selected the wrong endpoint.");
}
Console.WriteLine("core-only consumption");
'@
            }
            'healthchecks' {
                @'
using Wiaoj.LoadBalancing.HealthChecks;

using var probe = new HttpEndpointReadinessProbe("/ready");
if(probe is null)
    throw new InvalidOperationException("HealthChecks-only consumption failed.");
Console.WriteLine("healthchecks-alone consumption");
'@
            }
            'http' {
                @'
using Wiaoj.LoadBalancing.Http;

_ = typeof(LoadBalancedHttpMessageHandler);
Console.WriteLine("http-alone consumption");
'@
            }
            'ratelimiting' {
                @'
using Wiaoj.LoadBalancing.RateLimiting;

_ = typeof(IEndpointRateLimitedLoadBalancer<>);
Console.WriteLine("ratelimiting-alone consumption");
'@
            }
            'all' { Get-Content (Join-Path $PSScriptRoot 'Program.cs.in') -Raw }
        }
        $program | Set-Content (Join-Path $consumer 'Program.cs') -Encoding utf8
        Copy-Item (Join-Path $repo 'global.json') (Join-Path $consumer 'global.json')
        Push-Location $consumer
        try {
            $consumerSdk = (dotnet --version).Trim()
            if ($consumerSdk -ne $candidateSdk) { throw "Consumer SDK $consumerSdk differs from candidate SDK $candidateSdk." }
            Write-Host "External consumer SDK for ${profile}: $consumerSdk"
            # Pin every first-party candidate to this feed. Third-party dependencies may use NuGet.org.
            @"
<configuration>
  <packageSources>
    <clear/><add key="candidate" value="$feedXml"/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/>
  </packageSources>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="Wiaoj.*"/></packageSource>
    <packageSource key="nuget.org"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content NuGet.Config -Encoding utf8
            dotnet restore Consumer.csproj --configfile NuGet.Config "-p:SmokeVersion=$version"
            dotnet run --project Consumer.csproj -c Release --no-restore "-p:SmokeVersion=$version"
        } finally {
            Pop-Location
        }
    }
} finally {
    $env:NUGET_PACKAGES = $previousCache
    if (Test-Path $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
