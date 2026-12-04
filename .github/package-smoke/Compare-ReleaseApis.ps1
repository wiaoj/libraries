param(
    [Parameter(Mandatory)][string] $Baseline,
    [Parameter(Mandatory)][string] $ExpectedBaselineCommit
)

$ErrorActionPreference = 'Stop'

function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($args -join ' ') failed ($LASTEXITCODE)."
    }
}

function Get-ReleaseProjects([string] $Root) {
    $filter = Get-Content (Join-Path $Root 'Wiaoj.Publish.slnf') -Raw | ConvertFrom-Json
    $filter.solution.projects | ForEach-Object { $_.Replace('\', '/') } | Sort-Object -CaseSensitive
}

function Get-Assembly([string] $Project, [string] $ExpectedFramework) {
    $properties = Invoke-DotNet msbuild $Project -nologo '-p:Configuration=Release' '-getProperty:TargetFramework,TargetFrameworks,TargetPath' |
        ConvertFrom-Json
    $framework = $properties.Properties.TargetFramework
    if (-not $framework) {
        if ($properties.Properties.TargetFrameworks -ne $ExpectedFramework) {
            throw "Unexpected target framework list for ${Project}: $($properties.Properties.TargetFrameworks)"
        }
        $framework = $ExpectedFramework
        $target = Invoke-DotNet msbuild $Project -nologo '-p:Configuration=Release' "-p:TargetFramework=$framework" '-getProperty:TargetPath'
    } else {
        $target = $properties.Properties.TargetPath
    }

    if ($framework -notin @($ExpectedFramework, 'netstandard2.0') -or -not (Test-Path -LiteralPath $target -PathType Leaf)) {
        throw "No checked assembly at the expected target for ${Project}: $framework ($target)"
    }
    @{ Path = $target; Framework = $framework }
}

function Get-ReferenceDirectories([string] $Framework, [string] $Assembly) {
    $directories = @(Split-Path $Assembly)
    if ($Framework -eq 'netstandard2.0') {
        $directories += Join-Path $nugetGlobal 'netstandard.library/2.0.3/build/netstandard2.0/ref'
    } else {
        foreach ($packName in @('Microsoft.NETCore.App.Ref', 'Microsoft.AspNetCore.App.Ref')) {
            $version = (Get-ChildItem (Join-Path $dotnetRoot "packs/$packName") -Directory |
                Where-Object { Test-Path (Join-Path $_.FullName "ref/$Framework") } |
                Sort-Object { [version] $_.Name } | Select-Object -Last 1).FullName
            if (-not $version) { throw "Cannot locate $packName references for $Framework." }
            $directories += Join-Path $version "ref/$Framework"
        }
    }
    foreach ($directory in $directories) {
        if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
            throw "Reference directory not found: $directory"
        }
    }
    $directories -join ','
}

$root = (Get-Location).Path
$Baseline = (Resolve-Path -LiteralPath $Baseline).Path
$actualCommit = & git -C $Baseline rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actualCommit -ne $ExpectedBaselineCommit) {
    throw "Unexpected baseline commit: $actualCommit"
}
$projects = @(Get-ReleaseProjects $root)
$oldProjects = @(Get-ReleaseProjects $Baseline)
if ($projects.Count -eq 0 -or ($projects | Select-Object -Unique).Count -ne $projects.Count -or
    ($projects -join [char]10) -cne ($oldProjects -join [char]10)) {
    throw 'The release inventory is empty, has duplicates, or differs from the migration baseline.'
}
Write-Host "Comparing $($projects.Count) release-filter projects."
foreach ($checkout in @($Baseline, $root)) {
    Push-Location $checkout
    try {
        Invoke-DotNet build Wiaoj.Publish.slnf -c Release '-p:GeneratePackageOnBuild=false' '-p:CopyLocalLockFileAssemblies=true'
    } finally {
        Pop-Location
    }
}

$dotnetRoot = Split-Path (Resolve-Path (Get-Command dotnet).Source).Path
if ($env:DOTNET_ROOT) { $dotnetRoot = $env:DOTNET_ROOT }
$nugetGlobal = (Invoke-DotNet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
$work = [IO.Directory]::CreateTempSubdirectory('wiaoj-api-all-')
try {
    Invoke-DotNet tool install Microsoft.DotNet.ApiCompat.Tool --tool-path $work.FullName --version 11.0.100 --source https://api.nuget.org/v3/index.json
    $apiCompat = Join-Path $work.FullName 'apicompat'
    $failures = [Collections.Generic.List[string]]::new()
    foreach ($project in $projects) {
        try {
            $previous = Get-Assembly (Join-Path $Baseline $project) 'net10.0'
            $candidate = Get-Assembly (Join-Path $root $project) 'net11.0'
            if (($previous.Framework -eq 'netstandard2.0') -ne ($candidate.Framework -eq 'netstandard2.0')) {
                throw 'An analyzer changed its netstandard2.0 host target.'
            }
            Write-Host "Comparing $project [$($previous.Framework) -> $($candidate.Framework)]"
            & $apiCompat --left-assembly $previous.Path --right-assembly $candidate.Path `
                --left-assembly-references (Get-ReferenceDirectories $previous.Framework $previous.Path) `
                --right-assembly-references (Get-ReferenceDirectories $candidate.Framework $candidate.Path)
            if ($LASTEXITCODE -ne 0) { throw "ApiCompat exited with $LASTEXITCODE." }
            Write-Host "PASS: $project"
        } catch {
            $failures.Add($project)
            Write-Host "FAIL: ${project}: $_"
        }
    }
    Write-Host "API comparison: $($projects.Count - $failures.Count)/$($projects.Count) passed."
    if ($failures.Count) { throw "API comparison failed for: $($failures -join ', ')" }
} finally {
    $work.Delete($true)
}
