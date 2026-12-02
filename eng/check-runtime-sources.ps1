<#
.SYNOPSIS
Checks each release of the Mono WebAssembly runtime against what the package's allocator relies on (MAINTAINING.md, "Runtime Updates").

.DESCRIPTION
For each released version of the runtime packs of eng/runtime-sources.json, for the major versions each pack lists (without previews), the
script compares:
  - the sources: the extracts of eng/runtime-sources.json (whole files, the named C functions, or the lines with the named words and two lines
    around them) of dotnet/runtime at the release's tag (v<version>), with the recorded digests;
  - the symbols: the objects of the runtime packs that define or reference mono_valloc, mono_valloc_aligned, mono_vfree and mono_account_mem
    (llvm-nm over the pack's static libraries), with the recorded list.
It fails when anything differs, and prints what. Versions in checkedVersions are skipped unless -All is given.

-Record writes the digests and the symbol lists of the versions checked into eng/runtime-sources.json and adds them to checkedVersions, after a
review of the differences: run it only when they are understood (MAINTAINING.md says what to look at).

.PARAMETER All
Checks every release, not only those missing from checkedVersions.

.PARAMETER Record
Records the results as the new baseline. Every version checked of a major version must agree.

.PARAMETER LlvmNm
The llvm-nm to read the runtime packs with. By default, the one of the newest Emscripten pack of the dotnet on the PATH (a WebAssembly workload's).
Without one, the symbols aren't checked, which the output says.
#>
param(
    [switch] $All,
    [switch] $Record,
    [string] $LlvmNm
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
$ProgressPreference = 'SilentlyContinue'

$configFile = Join-Path $PSScriptRoot 'runtime-sources.json'
$config = Get-Content $configFile -Raw | ConvertFrom-Json
$work = Join-Path ([System.IO.Path]::GetTempPath()) ('cgm-runtime-sources-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null
$symbolNames = @('mono_valloc', 'mono_valloc_aligned', 'mono_vfree', 'mono_account_mem')

function Get-Digest([string] $text) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text))
        return ([System.BitConverter]::ToString($bytes) -replace '-', '').ToLowerInvariant().Substring(0, 16)
    }
    finally {
        $sha.Dispose()
    }
}

function Get-Lines([string] $tag, [string] $path) {
    $url = "https://raw.githubusercontent.com/dotnet/runtime/$tag/$path"
    $text = (Invoke-WebRequest -Uri $url -UseBasicParsing).Content
    if ($text -is [byte[]]) { $text = [System.Text.Encoding]::UTF8.GetString($text) }
    # Line endings and trailing spaces don't count.
    return @($text -split "`n" | ForEach-Object { $_.TrimEnd("`r", ' ', "`t") })
}

# A C function in Mono's style: its name at the start of a line, the return type on the line before, the body up to a line that is only "}".
function Get-Function([string[]] $lines, [string] $name) {
    $pattern = '^' + [regex]::Escape($name) + '\s*\('
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern -and -not $lines[$i].TrimEnd().EndsWith(';')) {
            $start = [Math]::Max(0, $i - 1)
            for ($j = $i; $j -lt $lines.Count; $j++) {
                if ($lines[$j] -eq '}') {
                    return ($lines[$start..$j] -join "`n")
                }
            }
        }
    }
    return "MISSING FUNCTION $name"
}

function Get-MatchingLines([string[]] $lines, [string[]] $words) {
    $keep = New-Object 'System.Collections.Generic.SortedSet[int]'
    for ($i = 0; $i -lt $lines.Count; $i++) {
        foreach ($word in $words) {
            if ($lines[$i].Contains($word)) {
                for ($k = [Math]::Max(0, $i - 2); $k -le [Math]::Min($lines.Count - 1, $i + 2); $k++) { [void] $keep.Add($k) }
            }
        }
    }
    if ($keep.Count -eq 0) { return "MISSING LINES $($words -join ', ')" }
    return (($keep | ForEach-Object { $lines[$_] }) -join "`n")
}

function Get-SourceDigests([string] $version) {
    $tag = "v$version"
    $digests = [ordered]@{}
    foreach ($source in $config.sources) {
        $lines = Get-Lines $tag $source.path
        $parts = @()
        if ($source.extract -eq 'file') { $parts += ($lines -join "`n") }
        if ($source.PSObject.Properties['names']) { foreach ($name in $source.names) { $parts += Get-Function $lines $name } }
        if ($source.PSObject.Properties['lines']) { $parts += Get-MatchingLines $lines $source.lines }
        $digests[$source.path] = Get-Digest ($parts -join "`n----`n")
    }
    return $digests
}

function Find-LlvmNm {
    if ($LlvmNm) { return $LlvmNm }
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) { return $null }
    $root = Split-Path (Resolve-Path $dotnet.Source).Path
    $packs = Join-Path $root 'packs'
    if (-not (Test-Path $packs)) { return $null }
    $exe = 'llvm-nm'
    if ($env:OS -eq 'Windows_NT') { $exe = 'llvm-nm.exe' }
    $found = Get-ChildItem -Path $packs -Directory -Filter 'Microsoft.NET.Runtime.Emscripten.*.Sdk.*' |
        ForEach-Object { Get-ChildItem -Path $_.FullName -Directory } |
        ForEach-Object { Join-Path $_.FullName "tools/bin/$exe" } |
        Where-Object { Test-Path $_ } |
        Select-Object -Last 1
    return $found
}

function Get-Symbols([string] $pack, [string] $version, [string] $nm) {
    $file = Join-Path $work "$pack.$version.zip"
    Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$pack/$version/$pack.$version.nupkg" -OutFile $file -UseBasicParsing
    $directory = Join-Path $work "$pack.$version"
    Expand-Archive -Path $file -DestinationPath $directory
    $native = Join-Path $directory 'runtimes/browser-wasm/native'
    $result = New-Object 'System.Collections.Generic.SortedSet[string]'
    foreach ($archive in Get-ChildItem -Path $native -Filter '*.a') {
        # llvm-nm writes "no symbols" for some objects to stderr, which Windows PowerShell 5.1 would turn into an error.
        $ErrorActionPreference = 'Continue'
        $output = & $nm -A $archive.FullName 2>$null
        $ErrorActionPreference = 'Stop'
        foreach ($line in $output) {
            # "<path>/libmonosgen-2.0.a:mono-mmap-wasm.c.o: 00000012 T mono_valloc" or "...:sgen-gc.c.o:          U mono_valloc"
            if ($line -match '([^/\\:]+\.a):([^:]+):\s+(?:[0-9a-fA-F]+\s+)?([TtUuWw])\s+(\S+)$' -and $symbolNames -contains $Matches[4]) {
                [void] $result.Add("$($Matches[1]):$($Matches[2]) $($Matches[3].ToUpperInvariant()) $($Matches[4])")
            }
        }
    }
    Remove-Item -Recurse -Force $directory, $file
    return @($result)
}

try {
    # The released versions of each pack, newest last.
    $versions = New-Object 'System.Collections.Generic.SortedSet[string]'
    # Each pack is checked for the major versions it lists: the package never applies to the .NET 11 multithreaded runtime.
    foreach ($packConfig in $config.packs) {
        $index = Invoke-RestMethod -Uri "https://api.nuget.org/v3-flatcontainer/$($packConfig.id)/index.json" -UseBasicParsing
        foreach ($version in $index.versions) {
            foreach ($major in $packConfig.majors) {
                if ($version -match ('^' + [regex]::Escape($major) + '\.\d+$')) { [void] $versions.Add($version) }
            }
        }
    }

    $toCheck = @($versions | Sort-Object { [version] $_ } | Where-Object { $All -or ($config.checkedVersions -notcontains $_) })
    if ($toCheck.Count -eq 0) {
        Write-Host "Every released version is in checkedVersions: $($config.checkedVersions -join ', ')."
        exit 0
    }

    $nm = Find-LlvmNm
    if (-not $nm) { Write-Host 'No llvm-nm was found (no WebAssembly workload): the symbols of the runtime packs are not checked.' }

    $failed = $false
    # The baseline is kept per major version (10.0, 11.0): a release is compared with the recorded results of its own major version.
    $recordedSources = [ordered]@{}
    $recordedSymbols = [ordered]@{}

    foreach ($version in $toCheck) {
        $major = ($version -split '\.')[0..1] -join '.'
        $digests = Get-SourceDigests $version
        $differences = @()

        if ($Record) {
            if (-not $recordedSources.Contains($major)) { $recordedSources[$major] = $digests }
            foreach ($path in $digests.Keys) {
                if ($recordedSources[$major][$path] -ne $digests[$path]) { $differences += "  source $path differs between the $major versions recorded" }
            }
        }
        else {
            $baseline = $null
            if ($config.baseline.PSObject.Properties[$major]) { $baseline = $config.baseline.$major }
            foreach ($path in $digests.Keys) {
                $expected = $null
                if ($baseline -and $baseline.PSObject.Properties[$path]) { $expected = $baseline.$path }
                if ($expected -ne $digests[$path]) { $differences += "  source $path`: $($digests[$path]), recorded $expected" }
            }
        }

        if ($nm) {
            foreach ($pack in @($config.packs | Where-Object { $_.majors -contains $major } | ForEach-Object { $_.id })) {
                $symbols = Get-Symbols $pack $version $nm
                $key = "$major $pack"
                $expected = @()
                $match = $config.symbols | Where-Object { $_.major -eq $major -and $_.pack -eq $pack } | Select-Object -First 1
                if ($match) { $expected = @($match.objects) }
                if ($Record) {
                    if (-not $recordedSymbols.Contains($key)) { $recordedSymbols[$key] = $symbols }
                    $expected = $recordedSymbols[$key]
                }
                $missing = @($expected | Where-Object { $symbols -notcontains $_ })
                $added = @($symbols | Where-Object { $expected -notcontains $_ })
                foreach ($line in $missing) { $differences += "  $pack symbol gone: $line" }
                foreach ($line in $added) { $differences += "  $pack symbol new: $line" }
            }
        }

        if ($differences.Count -eq 0) {
            Write-Host "$version`: the same as recorded"
        }
        else {
            $failed = $true
            Write-Host "$version`: DIFFERENT"
            $differences | ForEach-Object { Write-Host $_ }
        }
    }

    if ($Record) {
        if ($failed) {
            Write-Host 'Nothing was recorded: the versions checked don''t agree.'
            exit 1
        }

        $baseline = [ordered]@{}
        foreach ($major in $recordedSources.Keys) { $baseline[$major] = [pscustomobject] $recordedSources[$major] }
        $config.baseline = [pscustomobject] $baseline
        if ($nm) {
            $config.symbols = @($recordedSymbols.Keys | ForEach-Object {
                $parts = $_ -split ' '
                [pscustomobject] @{ major = $parts[0]; pack = $parts[1]; objects = @($recordedSymbols[$_]) }
            })
        }
        $config.checkedVersions = @(@($config.checkedVersions) + $toCheck | Sort-Object { [version] $_ } -Unique)
        $json = $config | ConvertTo-Json -Depth 10
        [System.IO.File]::WriteAllText($configFile, ($json -replace "`r`n", "`n") + "`n")
        Write-Host "Recorded $($toCheck.Count) versions."
        exit 0
    }

    if ($failed) {
        Write-Host 'The runtime changed in what the package relies on: see MAINTAINING.md, "Runtime Updates".'
        exit 1
    }
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
