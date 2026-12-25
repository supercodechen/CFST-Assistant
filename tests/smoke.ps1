param([switch]$IncludeUI)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$executablePath = Join-Path $projectRoot 'dist\CFST-Assistant.exe'
if (-not (Test-Path -LiteralPath $executablePath)) { throw 'Build the project before running smoke tests.' }
function Invoke-Smoke($Argument, $ReportName) {
    $reportPath = Join-Path $projectRoot ('dist\verification\' + $ReportName)
    if (Test-Path -LiteralPath $reportPath) { Remove-Item -LiteralPath $reportPath -Force }
    $process = Start-Process -FilePath $executablePath -ArgumentList $Argument -PassThru -WindowStyle Hidden
    if (-not $process.WaitForExit(45000)) { Stop-Process -Id $process.Id -Force; throw ('Smoke test timed out: ' + $Argument) }
    if ($process.ExitCode -ne 0) { throw ('Smoke process failed: ' + $Argument) }
    if (-not (Test-Path -LiteralPath $reportPath)) { throw ('No test report produced: ' + $Argument) }
    $report = Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8
    Write-Output $report
    if ($report -match 'FAIL:' -or $report -notmatch 'PASS:') { throw ('Smoke report failed: ' + $Argument) }
}
Invoke-Smoke '--self-test' 'self-test.txt'
if ($IncludeUI) { Invoke-Smoke '--ui-smoke' 'modern-ui-test.txt' }
