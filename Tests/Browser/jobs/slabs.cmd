@echo off
rem Slab size: the app-like and small-object scenarios with slabs of 4, 8, 16, 32 and 64 blocks (MonoWasmCompactGcMemorySlabBlocks), and
rem without the package, .NET 11 interpreted, under Node.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
call "%R%" publish s-none StressApp net11.0 "MonoWasmCompactGcMemory=false"
call "%R%" node s-none app 300
call "%R%" node s-none peaksmall 300
for %%s in (4 8 16 32 64) do (
  call "%R%" publish s%%s StressApp net11.0 "MonoWasmCompactGcMemorySlabBlocks=%%s"
  call "%R%" node s%%s app 300
  call "%R%" node s%%s peaksmall 300
)
exit /b 0
