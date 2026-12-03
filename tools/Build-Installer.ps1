param([string]$Compiler = "$PSScriptRoot/../.tools/inno-7.1.1/ISCC.exe")
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$payloadPath = Join-Path $projectRoot 'artifacts/win-x64'
$outputPath = Join-Path $projectRoot 'artifacts/installer'
if (-not (Test-Path -LiteralPath $Compiler)) { throw 'Install Inno Setup 7.1.1 and pass -Compiler with its ISCC.exe path.' }
$compilerVersion = & $Compiler --version
if ($LASTEXITCODE -ne 0 -or "$compilerVersion".Trim() -ne '7.1.1') {
    throw 'The installer build requires pinned Inno Setup 7.1.1.'
}
if (-not (Test-Path -LiteralPath (Join-Path $payloadPath 'SHA256SUMS.txt'))) { throw 'Run Publish-Candidate.ps1 first.' }
# Refuse modified or incomplete payloads, including missing runtime license notices.
$expectedFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in Get-Content -LiteralPath (Join-Path $payloadPath 'SHA256SUMS.txt')) {
    if ($line -notmatch '^([A-Fa-f0-9]{64})  (.+)$') { throw 'Invalid payload checksum manifest.' }
    $expectedHash = $Matches[1]
    $filePath = [IO.Path]::GetFullPath((Join-Path $payloadPath $Matches[2]))
    if (-not $filePath.StartsWith($payloadPath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid manifest path.' }
    if (-not $expectedFiles.Add($filePath)) { throw 'Duplicate manifest path.' }
    if ((Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash -ne $expectedHash) { throw "Payload changed: $filePath" }
}
foreach ($file in Get-ChildItem -LiteralPath $payloadPath -File -Recurse) {
    if ($file.FullName -eq (Join-Path $payloadPath 'SHA256SUMS.txt')) { continue }
    if (-not $expectedFiles.Contains($file.FullName)) { throw "Unexpected payload file: $($file.FullName)" }
}
$compilerLicense = Join-Path (Split-Path (Resolve-Path -LiteralPath $Compiler) -Parent) 'license.txt'
& $Compiler /Q "/DPayloadDir=$payloadPath" "/DInstallerOutput=$outputPath" "/DCompilerLicense=$compilerLicense" (Join-Path $projectRoot 'installer/SetupSwitch.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
$installerPath = Join-Path $outputPath 'SetupSwitch-0.1.0-preview-win-x64-Setup.exe'
$hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
"$hash  $([IO.Path]::GetFileName($installerPath))" | Set-Content -LiteralPath "$installerPath.sha256" -Encoding utf8
Write-Output "Built local preview installer: $installerPath"
