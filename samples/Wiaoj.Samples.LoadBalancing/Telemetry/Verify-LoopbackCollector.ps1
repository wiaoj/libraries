[CmdletBinding()]
param([Parameter(Mandatory)][ValidateNotNullOrEmpty()][string] $CollectorExe)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $CollectorExe).Path
$project = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$config = Join-Path $PSScriptRoot 'collector.loopback.yaml'
& $exe validate --config $config
if ($LASTEXITCODE -ne 0) { throw 'Collector configuration did not validate.' }

if (Get-NetTCPConnection -State Listen -LocalPort 14318 -ErrorAction SilentlyContinue) {
    throw 'OTLP test port 14318 is already bound. No process was changed.'
}
$output = Join-Path ([IO.Path]::GetTempPath()) ("wiaoj-local-collector-" + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($output) | Out-Null
$stdout = Join-Path $output 'collector.stdout.log'
$stderr = Join-Path $output 'collector.stderr.log'
$start = @{
    FilePath = $exe
    ArgumentList = @('--config', ('"' + $config + '"'))
    RedirectStandardOutput = $stdout
    RedirectStandardError = $stderr
    WindowStyle = 'Hidden'
    PassThru = $true
}
$collector = Start-Process @start

try {
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(10)
    do {
        $collector.Refresh()
        if ($collector.HasExited) { throw "Collector exited during startup. See $stderr" }
        $listener = Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort 14318 -State Listen -OwningProcess $collector.Id -ErrorAction SilentlyContinue
        if (!$listener) { Start-Sleep -Milliseconds 100 }
    } until ($listener -or [DateTimeOffset]::UtcNow -ge $deadline)
    if (!$listener) { throw "Collector did not bind the owned loopback receiver. See $stderr" }

    & dotnet run --project $project -c Release --no-build --no-restore -- telemetry-otlp
    if ($LASTEXITCODE -ne 0) { throw 'Telemetry demo failed.' }

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(5)
    do {
        $seen = (Get-Content -LiteralPath $stdout, $stderr -Raw) -join [Environment]::NewLine
        $hasSignals = $seen.Contains('ScopeLogs') -and $seen.Contains('ScopeSpans') -and $seen.Contains('ScopeMetrics')
        if (!$hasSignals) { Start-Sleep -Milliseconds 100 }
    } until ($hasSignals -or [DateTimeOffset]::UtcNow -ge $deadline)
    if (!$hasSignals) { throw "The Collector did not receive all three signals. See $stderr" }

    $successfulSelections = [regex]::Matches($seen,
        '(?m)^Body: Str\(Load-balancing selection returned Selected[^\r\n]*\r?\n(?:[^\r\n]*\r?\n)*?Trace ID: (?<trace>[0-9a-f]{32})\r?\nSpan ID: (?<span>[0-9a-f]{16})')
    $selectionSpans = [regex]::Matches($seen,
        '(?m)^\s*Trace ID\s+: (?<trace>[0-9a-f]{32})\r?\n[^\r\n]*\r?\n\s*ID\s+: (?<span>[0-9a-f]{16})\r?\n\s*Name\s+: load_balancing\.select\r?$')
    $correlated = $false
    foreach ($log in $successfulSelections) {
        foreach ($span in $selectionSpans) {
            if ($log.Groups['trace'].Value -eq $span.Groups['trace'].Value -and
                $log.Groups['span'].Value -eq $span.Groups['span'].Value) {
                $correlated = $true
                break
            }
        }
    }
    if (!$correlated) { throw 'A successful selection log did not correlate to its exported selection span.' }
    if ($seen -notmatch '(?m)^SeverityText: Warn(?:ing)?\r?\n[^\r\n]*\r?\n[^\r\n]*\r?\nBody: Str\([^\r\n]*CooldownEntered' -or
        $seen -notmatch '(?m)^SeverityText: Information\r?\n[^\r\n]*\r?\n[^\r\n]*\r?\nBody: Str\([^\r\n]*Recovered') {
        throw 'The expected warning and recovery log were not received.'
    }
    foreach ($value in 1, 0) {
        if ($seen -notmatch "(?m)Name: wiaoj\.load_balancing\.leases\.active\r?\n(?:[^\r\n]*\r?\n){6}Value: $value\r?$") {
            throw "The active lease gauge did not report $value."
        }
    }
    foreach ($event in 'reserved', 'released') {
        if ($seen -notmatch "(?m)event: Str\($event\)\r?\n(?:[^\r\n]*\r?\n){2}Value: 5\r?$") {
            throw "The lease $event total was not five."
        }
    }
    if ($seen -match 'fixture-private|synthetic-private-work-key|synthetic-primary|example\.test') {
        throw 'Synthetic sensitive values unexpectedly appeared in collected telemetry.'
    }
    Write-Output 'Collector verified logs, metrics, and traces; gauge 1 to 0; five reserves/releases.'
    Write-Output "Synthetic capture: $output"
} finally {
    $collector.Refresh()
    if (!$collector.HasExited) {
        Stop-Process -Id $collector.Id
        $collector.WaitForExit()
    }
}
