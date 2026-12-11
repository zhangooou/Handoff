param([switch]$LocalOnly)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1')
$exe = Join-Path $PSScriptRoot 'dist\LanHandoff.exe'
$mode = if ($LocalOnly) { '--self-test-local' } else { '--self-test-control-channel' }
$test = Start-Process -FilePath $exe -ArgumentList $mode -PassThru -WindowStyle Hidden
if (-not $test.WaitForExit(45000)) {
    $test.Kill()
    throw "Timed out: $mode"
}
if ($test.ExitCode -ne 0) {
    $log = Join-Path $env:TEMP 'LanHandoff-control-self-test.log'
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log }
    throw "Failed: $mode ($($test.ExitCode))"
}
Write-Host "Passed $mode"
