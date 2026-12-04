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
    $properties = Invoke-DotNet msbuild $Project -nologo '-p:Configuration=Release' '-getProperty:TargetFramework,TargetFrameworks,TargetPath,PackageId,PackageValidationBaselineVersion,EnablePackageValidation' |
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
    @{
        Path = $target
        Framework = $framework
        PackageId = $properties.Properties.PackageId
        BaselineVersion = $properties.Properties.PackageValidationBaselineVersion
        ValidationEnabled = $properties.Properties.EnablePackageValidation -eq 'true'
    }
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

function Get-PublishedDiagnostics([string] $Published, [string] $Right, [string] $RightFramework, [string] $PreviousAssembly) {
    $publishedReferences = (Split-Path $Published) + ',' + (Get-ReferenceDirectories 'net10.0' $PreviousAssembly)
    $lines = @(& $apiCompat --left-assembly $Published --right-assembly $Right `
        --left-assembly-references $publishedReferences `
        --right-assembly-references (Get-ReferenceDirectories $RightFramework $Right) 2>&1)
    $code = $LASTEXITCODE
    $diagnostics = @($lines | ForEach-Object { "$_" } | Where-Object { $_ -match '^CP[0-9]{4}:' } |
        ForEach-Object { $_.Replace($Published, '<published>').Replace($Right, '<candidate>') } | Sort-Object -CaseSensitive)
    if ($code -ne 0 -and ($code -ne 1 -or $diagnostics.Count -eq 0)) {
        $lines | Write-Host
        throw "Published API comparison tool failed ($code)."
    }
    $diagnostics
}

function Compare-PublishedPackages($Pairs, [string] $WorkPath) {
    if ($Pairs.Count -eq 0) { throw 'No published baseline packages were discovered.' }
    $download = [System.Xml.Linq.XDocument]::Parse('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup/></Project>')
    $items = $download.Root.Element('ItemGroup')
    foreach ($entry in $Pairs) {
        $id = $entry.Previous.PackageId
        $version = $entry.Previous.BaselineVersion
        if ($id -notmatch '^[a-zA-Z0-9_.-]+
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
    $publishedPairs = [Collections.Generic.List[object]]::new()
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
            if ($previous.ValidationEnabled -ne $candidate.ValidationEnabled -or
                $previous.BaselineVersion -cne $candidate.BaselineVersion -or $previous.PackageId -cne $candidate.PackageId) {
                throw 'Package validation, package identity, or the baseline version changed.'
            }
            if ($previous.ValidationEnabled -and $previous.BaselineVersion -and $previous.Framework -eq 'net10.0') {
                $publishedPairs.Add(@{ Project = $project; Previous = $previous; Candidate = $candidate })
            } else {
                Write-Host "No configured net10 published baseline: $project"
            }
        } catch {
            $failures.Add($project)
            Write-Host "FAIL: ${project}: $_"
        }
    }
    Write-Host "API comparison: $($projects.Count - $failures.Count)/$($projects.Count) passed."
    if ($failures.Count) { throw "API comparison failed for: $($failures -join ', ')" }
    Compare-PublishedPackages $publishedPairs $work.FullName
} finally {
    $work.Delete($true)
}
 -or $version -notmatch '^[0-9][a-zA-Z0-9.+-]*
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
) {
            throw "Invalid baseline identity for $($entry.Project)."
        }
        $node = [System.Xml.Linq.XElement]::new('PackageDownload')
        $node.SetAttributeValue('Include', $id)
        $node.SetAttributeValue('Version', "[$version]")
        $items.Add($node)
    }
    $projectPath = Join-Path $WorkPath 'PublishedBaselines.csproj'
    $packagesPath = Join-Path $WorkPath 'published-packages'
    $download.Save($projectPath)
    Copy-Item (Join-Path $root 'global.json') (Join-Path $WorkPath 'global.json')
    Push-Location $WorkPath
    try {
        Invoke-DotNet restore $projectPath --source https://api.nuget.org/v3/index.json --packages $packagesPath
    } finally {
        Pop-Location
    }
    $problems = [Collections.Generic.List[string]]::new()
    foreach ($pair in $Pairs) {
        $old = $pair.Previous
        $new = $pair.Candidate
        try {
            $base = Join-Path $packagesPath "$($old.PackageId.ToLowerInvariant())/$($old.BaselineVersion.ToLowerInvariant())"
            $assembly = Split-Path $old.Path -Leaf
            $published = Join-Path $base "ref/net10.0/$assembly"
            if (-not (Test-Path -LiteralPath $published -PathType Leaf)) {
                $published = Join-Path $base "lib/net10.0/$assembly"
            }
            if (-not (Test-Path -LiteralPath $published -PathType Leaf)) {
                throw 'Published package has no exact .NET 10 assembly to compare.'
            }
            $before = @(Get-PublishedDiagnostics $published $old.Path $old.Framework $old.Path)
            $after = @(Get-PublishedDiagnostics $published $new.Path $new.Framework $old.Path)
            if (($before -join [char]10) -cne ($after -join [char]10)) {
                Write-Host 'Before:'
                $before | Write-Host
                Write-Host 'After:'
                $after | Write-Host
                throw 'Published API diagnostics changed during migration.'
            }
            Write-Host "PUBLISHED PASS: $($old.PackageId) $($old.BaselineVersion) ($($before.Count) unchanged diagnostics)"
        } catch {
            $problems.Add($pair.Project)
            Write-Host "PUBLISHED FAIL: $($pair.Project): $_"
        }
    }
    Write-Host "Published baseline comparison: $($Pairs.Count - $problems.Count)/$($Pairs.Count) passed."
    if ($problems.Count) { throw "Published comparisons failed for: $($problems -join ', ')" }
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
