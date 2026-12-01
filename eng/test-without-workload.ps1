# Runs the tests as the build-and-test workflow's matrix legs do: with a .NET 10 SDK that has no WebAssembly workload. It installs that SDK into a
# folder of its own (dotnet-install.ps1), puts it first on the PATH, and runs dotnet test with the given arguments. Usage:
#   eng/test-without-workload.ps1 [-InstallDir <folder>] [-- <dotnet test arguments>]
param(
    [string] $InstallDir = (Join-Path ([System.IO.Path]::GetTempPath()) 'cgm-dotnet-without-workload'),
    [Parameter(ValueFromRemainingArguments = $true)] [string[]] $TestArguments
)

$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $InstallDir ($(if ($IsWindows -or $env:OS -eq 'Windows_NT') { 'dotnet.exe' } else { 'dotnet' }))

if (-not (Test-Path $dotnet)) {
    $script = Join-Path ([System.IO.Path]::GetTempPath()) 'dotnet-install.ps1'
    Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script -UseBasicParsing
    & $script -Channel 10.0 -InstallDir $InstallDir -NoPath
}

$env:DOTNET_ROOT = $InstallDir
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$env:PATH = $InstallDir + [System.IO.Path]::PathSeparator + $env:PATH

& $dotnet --version
& $dotnet workload list
& $dotnet test Singulink.MonoWasm.CompactGcMemory.slnx @TestArguments
$code = $LASTEXITCODE
Write-Host "dotnet test exit code: $code"
exit $code
