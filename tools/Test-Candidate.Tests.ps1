$ErrorActionPreference = 'Stop'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$fixtureRoot = Join-Path $tempRoot ('SetupSwitch.CandidateTests-' + [Guid]::NewGuid().ToString('N'))
$verify = Join-Path $PSScriptRoot 'Test-Candidate.ps1'
$cases = @{
    'changed' = 'Payload changed'
    'traversal' = 'Invalid manifest path'
    'absolute' = 'Invalid manifest path'
    'duplicate' = 'Duplicate manifest path'
    'unexpected' = 'Unexpected payload file'
    'test-dependency' = 'Test dependency in release payload'
    'missing-runtime' = 'Required candidate file missing'
    'empty' = 'Candidate manifest is empty'
}
try {
    foreach ($case in $cases.Keys) {
        $fixture = Join-Path $fixtureRoot $case
        New-Item -ItemType Directory -Path $fixture -Force | Out-Null
        $readme = Join-Path $fixture 'README.md'
        Set-Content -LiteralPath $readme -Value 'Disposable package fixture'
        $line = (Get-FileHash -LiteralPath $readme).Hash + '  README.md'
        $lines = @($line)
        switch ($case) {
            'changed' { $lines = @(('0' * 64) + '  README.md') }
            'traversal' { $lines = @(('0' * 64) + '  ../outside.txt') }
            'absolute' { $lines = @(('0' * 64) + '  ' + $readme) }
            'duplicate' { $lines = @($line, $line) }
            'unexpected' { Set-Content -LiteralPath (Join-Path $fixture 'extra.txt') -Value 'Unexpected' }
            'test-dependency' {
                $testFile = Join-Path $fixture 'xunit.fixture.dll'
                Set-Content -LiteralPath $testFile -Value 'Not an executable'
                $lines += (Get-FileHash -LiteralPath $testFile).Hash + '  xunit.fixture.dll'
            }
            'empty' { $lines = @() }
        }
        [IO.File]::WriteAllLines((Join-Path $fixture 'SHA256SUMS.txt'), [string[]]$lines)
        $rejection = $null
        try { & $verify -PayloadPath $fixture | Out-Null }
        catch { $rejection = $_.Exception.Message }
        if ($rejection -notmatch [regex]::Escape($cases[$case])) { throw "Case $case did not reject as expected: $rejection" }
    }
    Write-Output "Passed $($cases.Count) candidate rejection checks using tiny disposable fixtures."
}
finally {
    $resolved = [IO.Path]::GetFullPath($fixtureRoot)
    if (-not $resolved.StartsWith($tempRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        -not ([IO.Path]::GetFileName($resolved)).StartsWith('SetupSwitch.CandidateTests-')) { throw 'Refusing unsafe fixture cleanup path.' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
