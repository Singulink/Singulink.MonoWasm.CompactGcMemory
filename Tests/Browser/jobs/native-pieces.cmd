@echo off
rem After the app-like peak and drop (1 object in 32 survives), native allocations in pieces of 64 KB, 1 MB, 4 MB and 16 MB, up to half, once and
rem one and a half times the peak: without the package and with slabs of 4, 8, 16, 32 and 64 blocks. .NET 11 interpreted, under Node.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
call "%R%" publish n-none StressApp net11.0 "MonoWasmCompactGcMemory=false"
for %%s in (4 8 16 32 64) do call "%R%" publish n-s%%s StressApp net11.0 "MonoWasmCompactGcMemorySlabBlocks=%%s"
for %%b in (none s4 s8 s16 s32 s64) do (
  for %%k in (64 1024 4096 16384) do (
    for %%p in (50 100 150) do call "%R%" node n-%%b appnative 300 %%k %%p
  )
)
exit /b 0
