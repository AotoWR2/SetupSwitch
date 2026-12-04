param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$outputPath = Join-Path $projectRoot 'artifacts/win-x64'
if (Test-Path -LiteralPath $outputPath) {
    throw 'artifacts/win-x64 already exists. Move the previous candidate elsewhere before building a clean candidate.'
}
Push-Location $projectRoot
try {
    & $Dotnet publish src/SetupSwitch.App/SetupSwitch.App.csproj -p:PublishProfile=WindowsX64 -c Release -o $outputPath
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed; do not distribute the partial output.' }
    $runtime = Get-Content -LiteralPath (Join-Path $outputPath 'SetupSwitch.App.runtimeconfig.json') -Raw | ConvertFrom-Json
    $packageRoot = $env:NUGET_PACKAGES
    if (-not $packageRoot) {
        $cacheOutput = & $Dotnet nuget locals global-packages --list
        if ($LASTEXITCODE -ne 0) { throw 'Cannot locate restored runtime licenses.' }
        $packageRoot = ($cacheOutput -replace '^global-packages:\s*', '').Trim()
    }
    $noticesPath = Join-Path $outputPath 'licenses'
    New-Item -ItemType Directory -Path $noticesPath | Out-Null
    foreach ($framework in $runtime.runtimeOptions.includedFrameworks) {
        $packageName = $framework.name.ToLowerInvariant() + '.runtime.win-x64'
        $packagePath = Join-Path $packageRoot "$packageName/$($framework.version)"
        $licenseName = if ($framework.name -eq 'Microsoft.NETCore.App') { 'LICENSE.TXT' } else { 'LICENSE' }
        Copy-Item -LiteralPath (Join-Path $packagePath $licenseName) -Destination (Join-Path $noticesPath "$($framework.name)-LICENSE.txt")
        if ($framework.name -eq 'Microsoft.NETCore.App') {
            Copy-Item -LiteralPath (Join-Path $packagePath 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $noticesPath 'dotnet-THIRD-PARTY-NOTICES.txt')
        }
    }
    $files = Get-ChildItem -LiteralPath $outputPath -File -Recurse | Sort-Object FullName
    $hashes = foreach ($file in $files) {
        $relative = [System.IO.Path]::GetRelativePath($outputPath, $file.FullName)
        '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash, $relative
    }
    $hashes | Set-Content -LiteralPath (Join-Path $outputPath 'SHA256SUMS.txt') -Encoding utf8
    & (Join-Path $PSScriptRoot 'Test-Candidate.ps1') -PayloadPath $outputPath
    Write-Output "Local candidate prepared at $outputPath. Manual acceptance and clean-machine verification are still required."
}
finally { Pop-Location }
