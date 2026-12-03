param(
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$TargetProcessId,
    [ValidateRange(5, 3600)][int]$DurationSeconds = 300,
    [ValidateRange(0, 300)][int]$WarmupSeconds = 30,
    [ValidateSet('Inactive', 'Active')][string]$Scenario = 'Inactive',
    [ValidateRange(0, 100)][int]$ProfileCount = 0,
    [ValidateRange(0, 100)][int]$ActiveRuleCount = 0,
    [string]$BuildLabel = 'unspecified',
    [string]$OutputPath = "$PSScriptRoot/../artifacts/performance.json"
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputPath) { throw 'Choose a new output file; existing evidence will not be overwritten.' }
if ($Scenario -eq 'Inactive' -and $ActiveRuleCount -ne 0) { throw 'Inactive measurements cannot declare active rules.' }

# Read-only sampling of a process the operator has already configured. Never launches,
# activates, hides, stops, or modifies the target. Scenario/counts are operator declarations.
$target = Get-Process -Id $TargetProcessId
try {
    $startTime = $target.StartTime.ToUniversalTime()
    $executable = $target.Path
    $hostInfo = Get-CimInstance Win32_ComputerSystem
    $os = Get-CimInstance Win32_OperatingSystem
    $cpuModels = @(Get-CimInstance Win32_Processor | Select-Object -ExpandProperty Name)
    $logicalProcessors = [int]$hostInfo.NumberOfLogicalProcessors
    if ($logicalProcessors -lt 1) { throw 'Cannot determine the CPU normalization denominator.' }
    function Assert-TargetIdentity {
        $target.Refresh()
        if ($target.HasExited -or $target.StartTime.ToUniversalTime() -ne $startTime) {
            throw 'The target exited or changed identity; measurement is incomplete.'
        }
    }
    function Read-Sample([double]$elapsed) {
        Assert-TargetIdentity
        # CIM's PID selection avoids localized performance-counter names and duplicate
        # process-name instances. WorkingSetPrivate is resident private memory, not PrivateBytes.
        $memory = @(Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess = $TargetProcessId")
        if ($memory.Count -ne 1 -or $null -eq $memory[0].WorkingSetPrivate) {
            throw 'Private working set is unavailable; do not substitute committed memory.'
        }
        Assert-TargetIdentity
        [PSCustomObject]@{
            ElapsedSeconds = $elapsed
            CpuSeconds = $target.TotalProcessorTime.TotalSeconds
            PrivateWorkingSetBytes = [long]$memory[0].WorkingSetPrivate
            HandleCount = $target.HandleCount
        }
    }
    Write-Output "Warming up for $WarmupSeconds seconds. Target settings are not changed."
    for ($i = 0; $i -lt $WarmupSeconds; $i++) { Start-Sleep -Seconds 1; Assert-TargetIdentity }
    $processes = [Diagnostics.Process]::GetProcesses()
    $hostProcessCount = $processes.Length
    foreach ($process in $processes) { $process.Dispose() }
    $samples = [Collections.Generic.List[object]]::new()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $samples.Add((Read-Sample $watch.Elapsed.TotalSeconds))
    while ($watch.Elapsed.TotalSeconds -lt $DurationSeconds) {
        Start-Sleep -Seconds 1
        $samples.Add((Read-Sample $watch.Elapsed.TotalSeconds))
    }
    $watch.Stop()
    $first = $samples[0]
    $last = $samples[$samples.Count - 1]
    $elapsed = $last.ElapsedSeconds - $first.ElapsedSeconds
    $cpuPercent = 100 * ($last.CpuSeconds - $first.CpuSeconds) / $elapsed / $logicalProcessors
    $peakPrivate = ($samples | Measure-Object PrivateWorkingSetBytes -Maximum).Maximum
    $report = [ordered]@{
        MeasuredAtUtc = [DateTime]::UtcNow.ToString('O')
        BuildLabel = $BuildLabel
        ExecutablePath = $executable
        ExecutableSha256 = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
        ProcessId = $TargetProcessId
        ProcessStartedUtc = $startTime.ToString('O')
        ScenarioDeclaredByOperator = $Scenario
        ProfileCountDeclaredByOperator = $ProfileCount
        ActiveRuleCountDeclaredByOperator = $ActiveRuleCount
        Os = $os.Caption
        OsBuild = $os.BuildNumber
        CpuModels = $cpuModels
        LogicalProcessors = $logicalProcessors
        PhysicalMemoryBytes = [long]$hostInfo.TotalPhysicalMemory
        HostProcessCountAtStart = $hostProcessCount
        WarmupSeconds = $WarmupSeconds
        MeasuredSeconds = $elapsed
        AverageTotalCpuPercent = $cpuPercent
        PeakPrivateWorkingSetMiB = $peakPrivate / 1MB
        HandleCountStart = $first.HandleCount
        HandleCountEnd = $last.HandleCount
        MeetsDeclaredWorkloadAndDuration = ($Scenario -eq 'Active' -and $ProfileCount -eq 20 -and $ActiveRuleCount -eq 100 -and $elapsed -ge 300)
        Method = 'CPU time delta divided by elapsed time and logical processor count; one-second CIM WorkingSetPrivate samples after warm-up. No forced GC or working-set trimming. Counts/activity are declarations, not independently verified. This report alone is not release acceptance.'
        Samples = $samples.ToArray()
    }
    $fullOutputPath = [IO.Path]::GetFullPath($OutputPath)
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($fullOutputPath)) | Out-Null
    # CreateNew protects existing evidence even if it appeared during measurement.
    $reportStream = [IO.File]::Open($fullOutputPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($report | ConvertTo-Json -Depth 6))
        $reportStream.Write($bytes, 0, $bytes.Length)
    }
    finally { $reportStream.Dispose() }
    Write-Output ('Average CPU: {0:N3}% of total capacity; peak private working set: {1:N1} MiB; handles: {2} -> {3}' -f $cpuPercent, ($peakPrivate / 1MB), $first.HandleCount, $last.HandleCount)
    Write-Output "Saved read-only measurement to $fullOutputPath"
}
finally { $target.Dispose() }
