@echo off
rem The builds of the timing run (run-timing.ps1): the stress app on .NET 10 and 11, interpreted and AOT, without the package and with it at
rem slabs of 16, 8 and 4 blocks. They land in artifacts\browser\<tfm>-<st|aot>-<none|s16|s8|s4>.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
for %%t in (net10.0 net11.0) do (
  call "%R%" publish %%t-st-none StressApp %%t "MonoWasmCompactGcMemory=false"
  call "%R%" publish %%t-aot-none StressApp %%t "RunAOTCompilation=true" "MonoWasmCompactGcMemory=false"
  for %%s in (16 8 4) do (
    call "%R%" publish %%t-st-s%%s StressApp %%t "MonoWasmCompactGcMemorySlabBlocks=%%s"
    call "%R%" publish %%t-aot-s%%s StressApp %%t "RunAOTCompilation=true" "MonoWasmCompactGcMemorySlabBlocks=%%s"
  )
)
exit /b 0
