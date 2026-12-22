# Measures repeated Release launches on Windows. Run dotnet build -c Release first.
[CmdletBinding()]
param(
    [ValidateRange(1, 100)]
    [int]$Runs = 5,
    [ValidateRange(0, 60)]
    [int]$IdleSeconds = 3,
    [ValidateRange(5, 120)]
    [int]$TimeoutSeconds = 30,
    [string]$Executable
)

$ErrorActionPreference = 'Stop'
if (-not $Executable) {
    $Executable = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\TunnelTree.App\bin\Release\net10.0\TunnelTree.App.exe'
}
$Executable = (Resolve-Path -LiteralPath $Executable).Path
if (Get-Process -Name 'TunnelTree.App' -ErrorAction SilentlyContinue) {
    throw 'Close existing TunnelTree windows before starting the benchmark.'
}

$directory = Join-Path ([IO.Path]::GetTempPath()) ('TunnelTree-startup-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $directory | Out-Null
$variable = 'TUNNELTREE_STARTUP_TRACE'
$previous = [Environment]::GetEnvironmentVariable($variable, 'Process')
$results = @()

try {
    for ($i = 1; $i -le $Runs; $i++) {
        $path = Join-Path $directory ('run-{0:00}.json' -f $i)
        [Environment]::SetEnvironmentVariable($variable, $path, 'Process')
        $process = $null
        try {
            $timer = [Diagnostics.Stopwatch]::StartNew()
            $process = Start-Process -FilePath $Executable -WorkingDirectory (Split-Path -Parent $Executable) -PassThru
            $processStartUtc = $process.StartTime.ToUniversalTime()
            while (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
                if ($process.HasExited) { throw "Run $i exited before reporting startup." }
                if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw "Run $i did not report startup within $TimeoutSeconds seconds." }
                Start-Sleep -Milliseconds 20
            }
            $reportObservedMs = $timer.Elapsed.TotalMilliseconds
            $report = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            if ($report.schemaVersion -ne 1) { throw "Unexpected startup trace schema in run $i." }
            $mainUtc = ([DateTimeOffset]$report.mainEnteredUtc).UtcDateTime
            $beforeMain = ($mainUtc - $processStartUtc).TotalMilliseconds
            # Different clock sources: treat negative values as unavailable.
            $processToMain = if ($beforeMain -ge 0) { [Math]::Round($beforeMain, 2) } else { $null }
            $processToOpened = if ($null -ne $processToMain) { [Math]::Round($beforeMain + $report.mainToOpenedMs, 2) } else { $null }

            Start-Sleep -Seconds $IdleSeconds
            $process.Refresh()
            if ($process.HasExited) { throw "Run $i exited before memory sampling." }

            $result = [pscustomobject]@{
                Run = $i
                ProcessToMainMs = $processToMain
                MainToOpenedMs = [Math]::Round($report.mainToOpenedMs, 2)
                ProcessToOpenedMs = $processToOpened
                LaunchToReportMs = [Math]::Round($reportObservedMs, 2)
                WorkingSetMiB = [Math]::Round($process.WorkingSet64 / 1MB, 2)
                PrivateMiB = [Math]::Round($process.PrivateMemorySize64 / 1MB, 2)
            }
            $results += $result
            Write-Host "Run $i/$Runs completed."
        }
        finally {
            if ($null -ne $process) {
                try {
                    $process.Refresh()
                    if (-not $process.HasExited) {
                        $closed = $process.CloseMainWindow()
                        if (-not $closed -or -not $process.WaitForExit(5000)) {
                            throw "Benchmark process $($process.Id) did not close normally. Close it manually; no forced termination was performed."
                        }
                    }
                }
                finally { $process.Dispose() }
            }
        }
    }
}
finally {
    [Environment]::SetEnvironmentVariable($variable, $previous, 'Process')
    [pscustomobject]@{
        Executable = $Executable
        IdleSeconds = $IdleSeconds
        RunsRequested = $Runs
        LaunchType = 'Repeated launches; not a controlled cold-cache benchmark'
        Results = $results
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $directory 'summary.json') -Encoding UTF8
    Write-Host "Reports: $directory"
}
$results | Format-Table -AutoSize
