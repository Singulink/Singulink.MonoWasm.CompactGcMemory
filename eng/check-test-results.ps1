# Fails unless every test in the TRX files of a folder passed: a skipped (inconclusive) test means that a WebAssembly workload, Emscripten or Node
# wasn't found. The webassembly job of the build-and-test workflow runs it after the tests. Usage: eng/check-test-results.ps1 [-ResultsDirectory <folder>]
param([string] $ResultsDirectory = 'TestResults')

$files = @(Get-ChildItem -Path $ResultsDirectory -Filter '*.trx')
$results = @($files | ForEach-Object { ([xml] (Get-Content -Raw $_.FullName)).TestRun.Results.UnitTestResult })
$notPassed = @($results | Where-Object { $_.outcome -ne 'Passed' })
$notPassed | ForEach-Object { Write-Host "$($_.outcome): $($_.testName)" }
Write-Host "$($files.Count) result files, $($results.Count) tests, $($notPassed.Count) not passed."
if ($results.Count -eq 0 -or $notPassed.Count -gt 0) { exit 1 }
exit 0
