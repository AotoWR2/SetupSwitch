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
& (Join-Path $PSScriptRoot 'Test-Candidate.ps1') -PayloadPath $payloadPath
$compilerLicense = Join-Path (Split-Path (Resolve-Path -LiteralPath $Compiler) -Parent) 'license.txt'
& $Compiler /Q "/DPayloadDir=$payloadPath" "/DInstallerOutput=$outputPath" "/DCompilerLicense=$compilerLicense" (Join-Path $projectRoot 'installer/SetupSwitch.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
$installerPath = Join-Path $outputPath 'SetupSwitch-0.1.0-preview-win-x64-Setup.exe'
$hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
"$hash  $([IO.Path]::GetFileName($installerPath))" | Set-Content -LiteralPath "$installerPath.sha256" -Encoding utf8
Write-Output "Built local preview installer: $installerPath"
