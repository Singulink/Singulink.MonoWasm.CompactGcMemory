# Fails unless every test in the TRX files of a folder passed: a skipped (inconclusive) test means that a WebAssembly workload, Emscripten or Node
# wasn't found. The webassembly job of the build-and-test workflow runs it after the tests. -AllowSkipped names tests that may be skipped there,
# because what they need can't be set up in that job; they must still not fail.
# Usage: eng/check-test-results.ps1 [-ResultsDirectory <folder>] [-AllowSkipped <test name>, ...]
param(
    [string] $ResultsDirectory = 'TestResults',
    [string[]] $AllowSkipped = @()
)

$files = @(Get-ChildItem -Path $ResultsDirectory -Filter '*.trx')
$results = @($files | ForEach-Object { ([xml] (Get-Content -Raw $_.FullName)).TestRun.Results.UnitTestResult })
$notPassed = @($results | Where-Object { $_.outcome -ne 'Passed' })
$allowed = @($notPassed | Where-Object { $_.outcome -in 'NotExecuted', 'Inconclusive' -and $AllowSkipped -contains $_.testName })
$notPassed | ForEach-Object { Write-Host "$($_.outcome): $($_.testName)$(if ($allowed -contains $_) { ' (allowed)' })" }
Write-Host "$($files.Count) result files, $($results.Count) tests, $($notPassed.Count - $allowed.Count) not passed."
if ($results.Count -eq 0 -or $notPassed.Count -gt $allowed.Count) { exit 1 }
exit 0
