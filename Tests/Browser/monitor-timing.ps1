<#
.SYNOPSIS
Logs what the machine does while run-timing.ps1 runs, so that a slow stretch in its results can be traced.

.DESCRIPTION
Samples performance counters every -IntervalSeconds, which a user without elevation can read for every process, protected ones included, and
appends one row per sample to -OutFile:
  - the total CPU use (\Processor(_Total)\% Processor Time) and the processors' performance against their nominal clock
    (\Processor Information(_Total)\% Processor Performance);
  - available memory, committed memory, hard page faults (\Memory\Pages/sec), and the size of the Memory Compression process;
  - the five processes that used the most CPU over the interval: name, id and CPU seconds. A process that exited before the sample ended,
    such as one of the benchmark's Node runs, isn't in the five; its CPU is in the total.
It stops when -StopFile exists. Start it below normal priority, so that it never takes a processor from a measurement.
#>
param(
    [Parameter(Mandatory = $true)] [string] $OutFile,
    [Parameter(Mandatory = $true)] [string] $StopFile,
    [int] $IntervalSeconds = 5
)

$ErrorActionPreference = 'Continue'
Set-Content -Path $OutFile -Value 'time,cpu_percent,cpu_performance_percent,available_mb,committed_mb,pages_per_sec,memory_compression_mb,top1,top2,top3,top4,top5' -Encoding UTF8

$counters = @(
    '\Processor(_Total)\% Processor Time',
    '\Processor Information(_Total)\% Processor Performance',
    '\Memory\Available MBytes',
    '\Memory\Committed Bytes',
    '\Memory\Pages/sec',
    '\Process(*)\% Processor Time',
    '\Process(*)\ID Process',
    '\Process(*)\Working Set - Private'
)

while (-not (Test-Path $StopFile)) {
    # One sample over the interval: rates (CPU, pages/sec) are averages over it.
    $sample = Get-Counter -Counter $counters -SampleInterval $IntervalSeconds -MaxSamples 1 -ErrorAction SilentlyContinue
    if (-not $sample) { continue }

    $values = @{}
    $processCpu = @{}
    $processId = @{}
    $processMemory = @{}
    foreach ($item in $sample.CounterSamples) {
        $path = $item.Path
        if ($path -match '\\process\((.+)\)\\% processor time$') { $processCpu[$Matches[1]] = $item.CookedValue }
        elseif ($path -match '\\process\((.+)\)\\id process$') { $processId[$Matches[1]] = [int] $item.CookedValue }
        elseif ($path -match '\\process\((.+)\)\\working set - private$') { $processMemory[$Matches[1]] = $item.CookedValue }
        elseif ($path -match '\\processor\(_total\)\\% processor time$') { $values.cpu = $item.CookedValue }
        elseif ($path -match '\\processor information\(_total\)\\% processor performance$') { $values.performance = $item.CookedValue }
        elseif ($path -match '\\memory\\available mbytes$') { $values.available = $item.CookedValue }
        elseif ($path -match '\\memory\\committed bytes$') { $values.committed = $item.CookedValue / 1MB }
        elseif ($path -match '\\memory\\pages/sec$') { $values.pages = $item.CookedValue }
    }

    # % Processor Time of a process is per processor: 100 is one processor for the whole interval.
    $top = @($processCpu.GetEnumerator() |
        Where-Object { $_.Key -ne '_total' -and $_.Key -ne 'idle' -and $_.Value -gt 0 } |
        Sort-Object Value -Descending | Select-Object -First 5 |
        ForEach-Object { '{0} ({1}) {2:F1}s' -f ($_.Key -replace '#\d+$', ''), $processId[$_.Key], ($_.Value / 100 * $IntervalSeconds) })
    while ($top.Count -lt 5) { $top += '' }

    $compression = $processMemory['memory compression']
    $fields = @(
        (Get-Date).ToString('o'),
        ('{0:F1}' -f $values.cpu),
        ('{0:F0}' -f $values.performance),
        ('{0:F0}' -f $values.available),
        ('{0:F0}' -f $values.committed),
        ('{0:F0}' -f $values.pages),
        $(if ($null -ne $compression) { '{0:F0}' -f ($compression / 1MB) } else { '' })
    ) + ($top | ForEach-Object { '"' + $_ + '"' })
    Add-Content -Path $OutFile -Value ($fields -join ',') -Encoding UTF8
}
