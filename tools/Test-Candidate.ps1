param([string]$PayloadPath = "$PSScriptRoot/../artifacts/win-x64")
$ErrorActionPreference = 'Stop'
$payloadRoot = (Resolve-Path -LiteralPath $PayloadPath).Path.TrimEnd([IO.Path]::DirectorySeparatorChar)
$manifest = Join-Path $payloadRoot 'SHA256SUMS.txt'
if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { throw 'Candidate checksum manifest is missing.' }
$expectedFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in Get-Content -LiteralPath $manifest) {
    if ($line -notmatch '^([A-Fa-f0-9]{64})  (.+)$') { throw 'Invalid payload checksum manifest.' }
    $expectedHash = $Matches[1]
    $relative = $Matches[2]
    if ([IO.Path]::IsPathRooted($relative)) { throw 'Invalid manifest path.' }
    $filePath = [IO.Path]::GetFullPath((Join-Path $payloadRoot $relative))
    if (-not $filePath.StartsWith($payloadRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid manifest path.' }
    if (-not $expectedFiles.Add($filePath)) { throw 'Duplicate manifest path.' }
    if ((Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash -ne $expectedHash) { throw "Payload changed: $relative" }
}
if ($expectedFiles.Count -eq 0) { throw 'Candidate manifest is empty.' }
foreach ($file in Get-ChildItem -LiteralPath $payloadRoot -File -Recurse) {
    if ($file.FullName -eq $manifest) { continue }
    if (-not $expectedFiles.Contains($file.FullName)) { throw "Unexpected payload file: $($file.Name)" }
    if ($file.Name -match '^(SetupSwitch\.Tests|xunit|testhost|Microsoft\.TestPlatform)') { throw "Test dependency in release payload: $($file.Name)" }
}
$required = @('SetupSwitch.App.exe', 'SetupSwitch.App.dll', 'SetupSwitch.Core.dll', 'SetupSwitch.Windows.dll',
    'SetupSwitch.App.deps.json', 'SetupSwitch.App.runtimeconfig.json', 'coreclr.dll', 'clrjit.dll', 'hostfxr.dll', 'hostpolicy.dll',
    'System.Private.CoreLib.dll', 'PresentationFramework.dll', 'WindowsBase.dll', 'README.md', 'LICENSE',
    'licenses/Microsoft.NETCore.App-LICENSE.txt', 'licenses/Microsoft.WindowsDesktop.App-LICENSE.txt', 'licenses/dotnet-THIRD-PARTY-NOTICES.txt')
foreach ($relative in $required) {
    $requiredPath = [IO.Path]::GetFullPath((Join-Path $payloadRoot $relative))
    if (-not $expectedFiles.Contains($requiredPath) -or (Get-Item -LiteralPath $requiredPath).Length -eq 0) {
        throw "Required candidate file missing or empty: $relative"
    }
}
$runtime = (Get-Content -LiteralPath (Join-Path $payloadRoot 'SetupSwitch.App.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
$frameworks = @($runtime.includedFrameworks)
if ($runtime.framework -or $runtime.frameworks -or $frameworks.Count -ne 2 -or $runtime.tfm -ne 'net10.0') {
    throw 'Candidate must bundle both .NET 10 frameworks, not require a shared runtime.'
}
if (@($frameworks.name | Sort-Object) -join ',' -ne 'Microsoft.NETCore.App,Microsoft.WindowsDesktop.App' -or
    @($frameworks.version | Select-Object -Unique).Count -ne 1 -or ([version]$frameworks[0].version).Major -ne 10) {
    throw 'Unexpected or mismatched bundled frameworks.'
}
$reader = [IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $payloadRoot 'SetupSwitch.App.exe')))
try {
    if ($reader.ReadUInt16() -ne 0x5A4D) { throw 'Apphost is not a PE executable.' }
    $reader.BaseStream.Position = 0x3C
    $peOffset = $reader.ReadInt32()
    if ($peOffset -lt 64 -or $peOffset -gt $reader.BaseStream.Length - 6) { throw 'Invalid apphost PE offset.' }
    $reader.BaseStream.Position = $peOffset
    if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Apphost must be Windows x64 (AMD64).' }
}
finally { $reader.Dispose() }
Write-Output "Verified $($expectedFiles.Count) candidate files: hashes, x64 apphost, bundled .NET $($frameworks[0].version), notices and no test dependencies."
