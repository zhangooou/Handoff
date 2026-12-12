param([switch]$LocalOnly, [switch]$LargeFile)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1')
$exe = Join-Path $PSScriptRoot 'dist\LanHandoff.exe'
$mode = if ($LocalOnly) { '--self-test-local' } else { '--self-test-control-channel' }
$prior = $env:LANHANDOFF_LARGE_TEST
try {
    if ($LargeFile -and $LocalOnly) { throw 'LargeFile requires the TLS tests.' }
    $env:LANHANDOFF_LARGE_TEST = if ($LargeFile) { '1' } else { '0' }
    $test = Start-Process -FilePath $exe -ArgumentList $mode -PassThru -WindowStyle Hidden
} finally { $env:LANHANDOFF_LARGE_TEST = $prior }
$timeout = if ($LargeFile) { 900000 } else { 60000 }
if (-not $test.WaitForExit($timeout)) {
    $test.Kill()
    throw "Timed out: $mode"
}
if ($test.ExitCode -ne 0) {
    $log = Join-Path $env:TEMP 'LanHandoff-control-self-test.log'
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log }
    throw "Failed: $mode ($($test.ExitCode))"
}
Write-Host "Passed $mode"
if ($LargeFile) { Get-Content -LiteralPath (Join-Path $env:TEMP 'LanHandoff-large-result.txt') }
