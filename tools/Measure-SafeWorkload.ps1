param([string]$OutputDirectory = "$PSScriptRoot/../artifacts/performance-active", [switch]$DisplayMonitoring)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$runRoot = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $runRoot) { throw 'Choose a new output directory; previous evidence will not be overwritten.' }
$helperPath = Join-Path $projectRoot 'tests/SetupSwitch.Tests/bin/Release/net10.0-windows/SetupSwitch.Tests.exe'
if (-not (Test-Path -LiteralPath $helperPath)) { throw 'Build SetupSwitch.sln in Release first.' }
New-Item -ItemType Directory -Path $runRoot | Out-Null
$previousOptIn = $env:SETUPSWITCH_PERFORMANCE_TESTS
$child = $null
try {
    $env:SETUPSWITCH_PERFORMANCE_TESTS = '1'
    $mode = if ($DisplayMonitoring) { 'performance-displays' } else { 'performance' }
    $child = Start-Process -FilePath $helperPath -ArgumentList @('--setupswitch-test-helper', ('"' + $runRoot + '"'), $mode) -WindowStyle Hidden -PassThru
    $readyPath = Join-Path $runRoot 'ready.json'
    $startupWatch = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path -LiteralPath $readyPath)) {
        if ($child.HasExited) { throw "Performance helper exited with code $($child.ExitCode); inspect error.json." }
        if ($startupWatch.Elapsed.TotalSeconds -gt 45) { throw 'Performance helper did not become ready.' }
        Start-Sleep -Milliseconds 250
    }
    $ready = Get-Content -LiteralPath $readyPath -Raw | ConvertFrom-Json
    if ($ready.ProcessId -ne $child.Id -or $ready.Profiles -ne 20 -or $ready.ActiveRules -ne 100 -or -not $ready.Hidden) {
        throw 'The ready workload does not match the requested measurement.'
    }
    Write-Output "Verified 20 profiles, 100 active unmatched rules, hidden real WPF window; helper PID $($child.Id)."
    if ($DisplayMonitoring -and $ready.DisplayRules -ne 32) { throw 'Expected 32 enabled display rules.' }
    $buildFiles = @('SetupSwitch.Tests.exe', 'SetupSwitch.Tests.dll', 'SetupSwitch.App.dll', 'SetupSwitch.Core.dll', 'SetupSwitch.Windows.dll')
    $buildEvidence = foreach ($name in $buildFiles) {
        [PSCustomObject]@{ File = $name; Sha256 = (Get-FileHash -LiteralPath (Join-Path (Split-Path $helperPath -Parent) $name) -Algorithm SHA256).Hash }
    }
    $buildEvidence | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot 'build.json') -Encoding utf8
    $logBytesBefore = [long](Get-ChildItem -LiteralPath $runRoot -File -Filter 'activity*.jsonl*' | Measure-Object Length -Sum).Sum
    $buildLabel = "Release WPF test host; real native scans; writes blocked; unmatched rules; display monitoring=$DisplayMonitoring"
    & (Join-Path $PSScriptRoot 'Measure-Desktop.ps1') -TargetProcessId $child.Id -Scenario Active -ProfileCount 20 -ActiveRuleCount 100 -BuildLabel $buildLabel -OutputPath (Join-Path $runRoot 'measurement.json')
    $logBytesAfter = [long](Get-ChildItem -LiteralPath $runRoot -File -Filter 'activity*.jsonl*' | Measure-Object Length -Sum).Sum
    [PSCustomObject]@{ BeforeSamplingBytes=$logBytesBefore; AfterSamplingBeforeCleanupBytes=$logBytesAfter; GrowthBytes=$logBytesAfter-$logBytesBefore } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot 'log-growth.json') -Encoding utf8
}
finally {
    $env:SETUPSWITCH_PERFORMANCE_TESTS = $previousOptIn
    if ($null -ne $child) {
        try {
            [IO.File]::WriteAllText((Join-Path $runRoot 'stop'), '')
            if (-not $child.WaitForExit(15000)) { throw 'Helper has not exited yet; no termination attempted. Inspect the helper for a blocked cleanup or dialog; workload cancellation cannot guarantee exit from those states.' }
            if ($child.ExitCode -ne 0) { throw "Helper failed with code $($child.ExitCode); inspect error.json." }
        }
        finally { $child.Dispose() }
    }
}
$finished = Get-Content -LiteralPath (Join-Path $runRoot 'finished.json') -Raw | ConvertFrom-Json
if ($finished.MutationAttempts -ne 0 -or $finished.CleanupIncomplete -or $finished.Scans -lt 150) {
    throw 'Workload safety, cleanup or scan count verification failed.'
}
$finished | ConvertTo-Json
if ($DisplayMonitoring -and ($finished.DisplayReads -lt 150 -or $finished.DisplayFailures -ne 0)) {
    throw 'Display observation count or success verification failed.'
}
Write-Output 'Safe workload measurement complete. Results cover unmatched rules and a test host, not all release scenarios.'
