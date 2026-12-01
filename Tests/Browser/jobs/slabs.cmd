@echo off
rem Slab size: the app-like and small-object scenarios with slabs of 16, 32 and 64 pages, .NET 11, under Node. The slab size is a compile-time
rem constant (CGM_SLAB_PAGES): this job changes it in the server's copy of the source before each pack, and puts the file back after.
set "R=%~dp0..\run.cmd"
set "C=%~dp0..\..\..\Source\Singulink.MonoWasm.CompactGcMemory\native\singulink_compact_gc_memory.c"
for %%s in (16 32 64) do (
  powershell -NoProfile -Command "(Get-Content -Raw '%C%') -replace '#define CGM_SLAB_PAGES \d+', '#define CGM_SLAB_PAGES %%s' | Set-Content -NoNewline '%C%'"
  findstr /c:"#define CGM_SLAB_PAGES" "%C%"
  call "%R%" pack
  call "%R%" publish s%%s StressApp net11.0
  git checkout -- "%C%"
  call "%R%" node s%%s app 300
  call "%R%" node s%%s peaksmall 300
)
exit /b 0
