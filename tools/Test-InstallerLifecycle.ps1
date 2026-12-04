param([switch]$Run)
$ErrorActionPreference = 'Stop'
if (-not $Run) { throw 'Opt in with -Run. This installs and uninstalls an isolated test variant.' }
$project = Split-Path $PSScriptRoot -Parent
$root = Join-Path $project ('artifacts/installer-lifecycle-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$identity = [guid]::NewGuid().ToString()
$name = 'SetupSwitch-Test-' + $identity
$mutexName = 'Local\' + $name
$install = Join-Path $root 'installed'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{' + $identity + '}_is1'
$startLink = Join-Path ([Environment]::GetFolderPath('Programs')) ($name + '.lnk')
$desktopLink = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ($name + '.lnk')
$profilePath = Join-Path $env:LOCALAPPDATA 'SetupSwitch/configuration.json'
$profileHash = if (Test-Path -LiteralPath $profilePath) { (Get-FileHash -LiteralPath $profilePath).Hash } else { $null }
$checks = [Collections.Generic.List[string]]::new()
$source = Get-Content -LiteralPath (Join-Path $project 'installer/SetupSwitch.iss') -Raw
$source = $source.Replace('AppId={{92445372-76F8-45D8-A127-9C6533926A1C}', ('AppId={{' + $identity + '}'))
$source = $source.Replace('AppName=SetupSwitch', ('AppName=' + $name))
$source = $source.Replace('AppMutex=Local\SetupSwitch.Installer.v1', ('AppMutex=' + $mutexName))
$source = $source.Replace('DefaultDirName={localappdata}\Programs\SetupSwitch', ('DefaultDirName=' + $install))
$source = $source.Replace('LicenseFile=..\LICENSE', ('LicenseFile=' + (Join-Path $project 'LICENSE')))
$source = $source.Replace('{userprograms}\SetupSwitch"', ('{userprograms}\' + $name + '"'))
$source = $source.Replace('{userdesktop}\SetupSwitch"', ('{userdesktop}\' + $name + '"'))
$source = $source.Replace("'SetupSwitch',", ("'" + $name + "',"))
$source = $source.Replace("'SetupSwitch')", ("'" + $name + "')"))
if ($source.Contains('AppId={{92445372') -or $source.Contains('AppMutex=Local\SetupSwitch.Installer.v1')) { throw 'Isolation replacement failed.' }
$script = Join-Path $root 'test.iss'
Set-Content -LiteralPath $script -Value $source -Encoding utf8
$compiler = Join-Path $project '.tools/inno-7.1.1/ISCC.exe'
& $compiler /Q "/DPayloadDir=$project/artifacts/win-x64" "/DInstallerOutput=$root" $script
if ($LASTEXITCODE -ne 0) { throw 'Test installer compilation failed.' }
$installer = Join-Path $root 'SetupSwitch-0.1.0-preview-win-x64-Setup.exe'
function Invoke-Setup([string]$Executable, [string]$Label, [bool]$ExpectSuccess, [string[]]$Extra = @()) {
    $arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG="' + (Join-Path $root ($Label + '.log')) + '"')) + $Extra
    $process = Start-Process -FilePath $Executable -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        if (-not $process.WaitForExit(60000)) { throw "$Label did not exit within 60 seconds; process left alive for diagnosis." }
        if (($process.ExitCode -eq 0) -ne $ExpectSuccess) { throw "$Label unexpected exit code $($process.ExitCode)." }
        $checks.Add("$Label : exit $($process.ExitCode)")
    } finally { $process.Dispose() }
}
$uninstaller = Join-Path $install 'unins000.exe'
try {
    Invoke-Setup $installer 'fresh-install' $true @('/TASKS=desktopicon')
    if (-not (Test-Path -LiteralPath $startLink) -or -not (Test-Path -LiteralPath $desktopLink)) { throw 'Requested shortcuts missing.' }
    if (-not (Test-Path -LiteralPath $uninstallKey)) { throw 'Per-user uninstall entry missing.' }
    if ((Get-FileHash -LiteralPath (Join-Path $install 'SetupSwitch.App.exe')).Hash -ne (Get-FileHash -LiteralPath (Join-Path $project 'artifacts/win-x64/SetupSwitch.App.exe')).Hash) { throw 'Installed app differs from payload.' }
    $checks.Add('Shortcuts, per-user registration and installed app hash verified')
    if (Get-ItemProperty -LiteralPath $runKey -Name $name -ErrorAction SilentlyContinue) { throw 'Installation assigned startup.' }
    $mutex = [Threading.Mutex]::new($false, $mutexName)
    try {
        Invoke-Setup $installer 'running-update-refusal' $false
        Invoke-Setup $uninstaller 'running-uninstall-refusal' $false
        if (-not (Test-Path -LiteralPath (Join-Path $install 'SetupSwitch.App.exe'))) { throw 'Refusal removed app.' }
    } finally { $mutex.Dispose() }
    Invoke-Setup $installer 'same-version-upgrade' $true
    New-Item -Path $runKey -Force | Out-Null
    $ownedCommand = '"' + (Join-Path $install 'SetupSwitch.App.exe') + '" --startup'
    New-ItemProperty -LiteralPath $runKey -Name $name -Value $ownedCommand -PropertyType String -Force | Out-Null
    Invoke-Setup $uninstaller 'owned-startup-uninstall' $true
    if (Get-ItemProperty -LiteralPath $runKey -Name $name -ErrorAction SilentlyContinue) { throw 'Owned startup was not removed.' }
    if ((Test-Path -LiteralPath $startLink) -or (Test-Path -LiteralPath $desktopLink) -or (Test-Path -LiteralPath $uninstallKey)) { throw 'Uninstall left registration or shortcuts.' }
    Invoke-Setup $installer 'reinstall' $true
    $foreignCommand = '"C:\SetupSwitch-Test-Other\SetupSwitch.App.exe" --startup'
    New-ItemProperty -LiteralPath $runKey -Name $name -Value $foreignCommand -PropertyType String -Force | Out-Null
    Invoke-Setup $uninstaller 'foreign-startup-uninstall' $true
    if ((Get-ItemPropertyValue -LiteralPath $runKey -Name $name) -ne $foreignCommand) { throw 'Uninstall altered a foreign startup command.' }
    $afterHash = if (Test-Path -LiteralPath $profilePath) { (Get-FileHash -LiteralPath $profilePath).Hash } else { $null }
    if ($afterHash -ne $profileHash) { throw 'Existing user configuration changed.' }
    $checks.Add('Existing user configuration unchanged; unrelated startup command preserved')
    [pscustomobject]@{ Passed = $true; Checks = $checks; Isolation = 'Test-only AppId, AppName, paths, shortcuts, mutex and startup value; production installation untouched'; CleanMachine = $false } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'results.json')
    $checks
    Write-Output "Evidence: $root"
} finally {
    Remove-ItemProperty -LiteralPath $runKey -Name $name -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $uninstallKey) { Invoke-Setup $uninstaller 'cleanup-uninstall' $true }
}
