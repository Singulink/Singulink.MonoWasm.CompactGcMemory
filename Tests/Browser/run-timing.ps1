<#
.SYNOPSIS
The timing comparison of HOW-IT-WORKS.md, "Timing": the stress app's allocation and collection benchmarks and its start-up, without the package
and with it at slabs of 16, 8 and 4 blocks, on .NET 10 and 11, interpreted and AOT-compiled, under Node.

.DESCRIPTION
Runs published builds of the stress app (Tests/Browser/jobs/timing-builds.cmd makes them), in rounds: each round runs every build once, the
builds of one framework and mode in a different order each round, so that no build always runs first. Each run is one Node process per
benchmark: bench-alloc 30 (1.1 GB of short-lived small objects), bench-gc 20 (20 full collections of a 170 MB heap), and hello, whose start-up
time (the runtime's creation) is counted with the start-up of the other two. Writes the raw results (results.csv), the Markdown tables
(table.md: medians and ranges; paired-table.md: each build against the build without the package in the same round) and the machine's description (machine.txt) to -OutDirectory, and prints how long it took.

.PARAMETER AppsDirectory
The folder of the published builds: <tfm>-<st|aot>-<none|s16|s8|s4>\wwwroot.

.PARAMETER MinimumAvailableGB
The run refuses to start when less physical memory than this is available (a machine short of memory slows the collection benchmark), unless
-AllowLowMemory is given. Available and committed memory at the start go to preflight.txt either way.

.PARAMETER Rounds
The rounds. Each round runs all 16 builds, 3 runs each. Each row of results.csv has the wall-clock time its run ended; at the end, the
script prints each benchmark's median per round over all builds.
#>
param(
    [string] $AppsDirectory = (Join-Path $PSScriptRoot 'apps'),
    [string] $OutDirectory = (Join-Path $PSScriptRoot 'results'),
    [int] $Rounds = 15,
    [int] $MinimumAvailableGB = 8,
    [switch] $AllowLowMemory
)

$ErrorActionPreference = 'Stop'
$started = Get-Date
New-Item -ItemType Directory -Force -Path $OutDirectory | Out-Null

# Preflight: the memory the run starts with.
$os = Get-CimInstance Win32_OperatingSystem
$availableMB = [int] ((Get-Counter '\Memory\Available MBytes').CounterSamples[0].CookedValue)
$committedMB = [int] ((Get-Counter '\Memory\Committed Bytes').CounterSamples[0].CookedValue / 1MB)
$commitLimitMB = [int] ((Get-Counter '\Memory\Commit Limit').CounterSamples[0].CookedValue / 1MB)
$preflight = @(
    "time: $($started.ToString('o'))",
    "physical memory: $([int] ($os.TotalVisibleMemorySize / 1024)) MB",
    "available: $availableMB MB",
    "committed: $committedMB MB of a $commitLimitMB MB limit"
)
Set-Content -Path (Join-Path $OutDirectory 'preflight.txt') -Value $preflight -Encoding UTF8
$preflight | ForEach-Object { Write-Host $_ }
if ($availableMB -lt $MinimumAvailableGB * 1024 -and -not $AllowLowMemory) {
    Write-Host "Not started: only $availableMB MB of physical memory is available, under $MinimumAvailableGB GB. Close programs and run again, or pass -AllowLowMemory."
    exit 2
}

$nodeVersion = (& node --version).Trim()
$nodeFlags = @()
if ($nodeVersion -match '^v2[23]\.') { $nodeFlags = @('--experimental-wasm-exnref') }

$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$machine = "$($cpu.Name.Trim()), $($cpu.NumberOfCores) cores, $($cpu.NumberOfLogicalProcessors) logical processors; Node $nodeVersion"
Set-Content -Path (Join-Path $OutDirectory 'machine.txt') -Value $machine -Encoding UTF8

$configs = @('net10.0-st', 'net11.0-st', 'net10.0-aot', 'net11.0-aot')
$variants = @('none', 's16', 's8', 's4')
foreach ($config in $configs) {
    foreach ($variant in $variants) {
        $wwwroot = Join-Path $AppsDirectory "$config-$variant\wwwroot"
        if (-not (Test-Path (Join-Path $wwwroot 'main.mjs'))) { throw "Missing build: $wwwroot" }
    }
}

$csv = Join-Path $OutDirectory 'results.csv'
Set-Content -Path $csv -Value 'round,config,variant,benchmark,ms,time' -Encoding UTF8
$failures = 0

function Invoke-Run([string] $config, [string] $variant, [string[]] $arguments, [int] $round) {
    $wwwroot = Join-Path $AppsDirectory "$config-$variant\wwwroot"
    Push-Location $wwwroot
    try {
        $output = & node @nodeFlags main.mjs @arguments 2>&1 | ForEach-Object { "$_" }
    }
    finally {
        Pop-Location
    }

    # The wall-clock time when the run ended, to match the results with monitor-timing.ps1's log.
    $time = (Get-Date).ToString('o')
    $lines = @()
    foreach ($line in $output) {
        if ($line -match '^APP STARTUP create_ms=([0-9.]+)') { $lines += "$round,$config,$variant,startup,$($Matches[1]),$time" }
        if ($line -match '^BENCH alloc ms=([0-9]+)') { $lines += "$round,$config,$variant,alloc,$($Matches[1]),$time" }
        if ($line -match '^BENCH gc ms=([0-9]+)') { $lines += "$round,$config,$variant,gc,$($Matches[1]),$time" }
    }
    if (-not ($output -match '^APP DONE 0')) {
        $script:failures++
        Write-Host "FAILED: $config-$variant $($arguments -join ' ')"
        $output | Select-Object -Last 5 | ForEach-Object { Write-Host "  $_" }
    }
    Add-Content -Path $csv -Value $lines -Encoding UTF8
}

$roundStarts = @{}
for ($round = 1; $round -le $Rounds; $round++) {
    $roundStarted = Get-Date
    $roundStarts[$round] = $roundStarted.ToString('o')
    foreach ($config in $configs) {
        # Rotate the order of the builds each round.
        $shift = ($round - 1) % $variants.Count
        $order = @($variants[$shift..($variants.Count - 1)]) + @(if ($shift -gt 0) { $variants[0..($shift - 1)] })
        foreach ($variant in $order) {
            Invoke-Run $config $variant @('hello') $round
            Invoke-Run $config $variant @('bench-alloc', '30') $round
            Invoke-Run $config $variant @('bench-gc', '20') $round
        }
    }
    Write-Host ("round {0} of {1}: {2:F0} s" -f $round, $Rounds, ((Get-Date) - $roundStarted).TotalSeconds)
}

# The table: median and range of each benchmark, by build.
$rows = Import-Csv $csv
function Get-Median([double[]] $values) {
    $sorted = $values | Sort-Object
    $n = $sorted.Count
    if ($n % 2 -eq 1) { return $sorted[($n - 1) / 2] }
    return ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2
}

$names = @{ 'net10.0-st' = '.NET 10 interpreted'; 'net11.0-st' = '.NET 11 interpreted'; 'net10.0-aot' = '.NET 10 AOT'; 'net11.0-aot' = '.NET 11 AOT' }
$benchmarks = [ordered]@{ 'alloc' = 'Allocation'; 'gc' = 'Full collections'; 'startup' = 'Start-up' }
$dash = [char] 0x2013
$table = @(
    "| Build | Benchmark | Without the package (ms) | Slabs of 16 (ms) | Slabs of 8 (ms) | Slabs of 4 (ms) |",
    "|---|---|---|---|---|---|"
)
foreach ($config in $configs) {
    foreach ($benchmark in $benchmarks.Keys) {
        $cells = foreach ($variant in $variants) {
            $values = [double[]] @($rows | Where-Object { $_.config -eq $config -and $_.variant -eq $variant -and $_.benchmark -eq $benchmark } | ForEach-Object { [double] $_.ms })
            if ($values.Count -eq 0) { 'n/a' }
            else { ('{0:F0} ({1:F0}' + $dash + '{2:F0})') -f (Get-Median $values), ($values | Measure-Object -Minimum).Minimum, ($values | Measure-Object -Maximum).Maximum }
        }
        $table += "| $($names[$config]) | $($benchmarks[$benchmark]) | $($cells -join ' | ') |"
    }
}

# The paired table (HOW-IT-WORKS.md, "Timing"): each build against the build without the package in the same round, which cancels whatever
# changes from one round to the next. Each cell: the median ratio over the rounds and its quartiles, as a percentage.
function Get-Quartile([double[]] $values, [double] $q) {
    $sorted = @($values | Sort-Object)
    $position = ($sorted.Count + 1) * $q - 1
    $low = [Math]::Max(0, [Math]::Min($sorted.Count - 1, [Math]::Floor($position)))
    $high = [Math]::Max(0, [Math]::Min($sorted.Count - 1, [Math]::Ceiling($position)))
    return $sorted[$low] + ($sorted[$high] - $sorted[$low]) * ($position - [Math]::Floor($position))
}
function Format-Change([double] $ratio) {
    $percent = [int] [Math]::Round(($ratio - 1) * 100)
    if ($percent -eq 0) { return '0%' }
    if ($percent -gt 0) { return "+$percent%" }
    return "$([char] 0x2212)$(-$percent)%"
}
$paired = @(
    "| Build | Benchmark | Without the package, median | Slabs of 16 | Slabs of 8 | Slabs of 4 |",
    "|---|---|---|---|---|---|"
)
foreach ($config in $configs) {
    foreach ($benchmark in $benchmarks.Keys) {
        $cellRows = @($rows | Where-Object { $_.config -eq $config -and $_.benchmark -eq $benchmark })
        $base = [double[]] @($cellRows | Where-Object { $_.variant -eq 'none' } | ForEach-Object { [double] $_.ms })
        if ($base.Count -eq 0) { continue }
        $cells = foreach ($variant in $variants[1..($variants.Count - 1)]) {
            $ratios = [double[]] @(for ($round = 1; $round -le $Rounds; $round++) {
                $with = [double[]] @($cellRows | Where-Object { $_.variant -eq $variant -and [int] $_.round -eq $round } | ForEach-Object { [double] $_.ms })
                $without = [double[]] @($cellRows | Where-Object { $_.variant -eq 'none' -and [int] $_.round -eq $round } | ForEach-Object { [double] $_.ms })
                if ($with.Count -gt 0 -and $without.Count -gt 0) { (Get-Median $with) / (Get-Median $without) }
            })
            if ($ratios.Count -eq 0) { 'n/a' }
            else { '{0} ({1} to {2})' -f (Format-Change (Get-Median $ratios)), (Format-Change (Get-Quartile $ratios 0.25)), (Format-Change (Get-Quartile $ratios 0.75)) }
        }
        $paired += "| $($names[$config]) | $($benchmarks[$benchmark]) | $('{0:F0}' -f (Get-Median $base)) ms | $($cells -join ' | ') |"
    }
}
Set-Content -Path (Join-Path $OutDirectory 'paired-table.md') -Value $paired -Encoding UTF8

$elapsed = (Get-Date) - $started
$summary = "Rounds: $Rounds. Each cell: median (fastest$($dash)slowest run). Start-up counts every run of a build ($(3 * $Rounds)). $machine. Took $([int] $elapsed.TotalMinutes) min."
Set-Content -Path (Join-Path $OutDirectory 'table.md') -Value (@($table) + @('', $summary)) -Encoding UTF8
$table | ForEach-Object { Write-Host $_ }
Write-Host $summary

# The median of each benchmark over all builds, per round: a round that ran under other conditions stands out at once. Printed and written to
# rounds.md, next to monitor.csv's log of the machine.
$roundTable = @('| Round | Started | Allocation (ms) | Full collections (ms) | Start-up (ms) |', '|---|---|---|---|---|')
for ($round = 1; $round -le $Rounds; $round++) {
    $roundRows = @($rows | Where-Object { [int] $_.round -eq $round })
    if ($roundRows.Count -eq 0) { continue }
    $medians = foreach ($benchmark in $benchmarks.Keys) {
        $values = [double[]] @($roundRows | Where-Object { $_.benchmark -eq $benchmark } | ForEach-Object { [double] $_.ms })
        '{0:F0}' -f (Get-Median $values)
    }
    $roundTable += "| $round | $($roundStarts[$round]) | $($medians -join ' | ') |"
}
Set-Content -Path (Join-Path $OutDirectory 'rounds.md') -Value $roundTable -Encoding UTF8
Write-Host ''
Write-Host 'Per-round medians over all builds:'
$roundTable | ForEach-Object { Write-Host $_ }

if ($failures -gt 0) { Write-Host "$failures runs failed: see above."; exit 1 }
exit 0
