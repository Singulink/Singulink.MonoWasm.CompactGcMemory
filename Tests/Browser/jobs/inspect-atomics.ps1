# Disassembles a published dotnet.native.wasm and counts the atomic instructions in the allocator's exported functions.
param([string] $Name, [string] $EmscriptenVersion, [string] $PackVersion)
$wasm = Get-ChildItem "artifacts\browser\$Name\wwwroot\_framework\dotnet.native*.wasm" | Select-Object -First 1
$dis = "$env:DOTNET_ROOT\packs\Microsoft.NET.Runtime.Emscripten.$EmscriptenVersion.Sdk.win-x64\$PackVersion\tools\bin\wasm-dis.exe"
$wat = Join-Path $env:TEMP "$Name.wat"
& $dis $wasm.FullName -o $wat
$lines = [System.IO.File]::ReadAllLines($wat)
$memory = $lines | Where-Object { $_ -match '\(memory ' } | Select-Object -First 1
Write-Host "$Name memory: $memory"
foreach ($export in '__wrap_mono_valloc_aligned', '__wrap_mono_vfree', 'singulink_compact_gc_memory_stats') {
    $line = $lines | Where-Object { $_ -match "\(export `"$export`" \(func (\S+)\)\)" } | Select-Object -First 1
    if (-not $line) { Write-Host "$export not exported"; continue }
    $func = ([regex]'\(func (\$[0-9]+)\)').Match($line).Groups[1].Value
    $start = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l.StartsWith(" (func $func ") })
    $end = $start + 1
    while ($end -lt $lines.Length -and -not $lines[$end].StartsWith(' (func ')) { $end++ }
    $atomics = ($lines[$start..($end - 1)] | Select-String -Pattern 'atomic' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Value }).Count
    Write-Host "$Name $export ($func): $($end - $start) lines, $atomics atomic instructions"
}
Remove-Item $wat
