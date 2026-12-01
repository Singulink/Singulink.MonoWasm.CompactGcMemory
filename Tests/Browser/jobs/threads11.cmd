@echo off
rem .NET 11 with threads: how often .NET 11 with threads hits the GC assertion, with the allocator, without it, and in checked mode.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
call "%R%" publish r-pages StressApp net11.0 "WasmEnableThreads=true"
call "%R%" publish r-none StressApp net11.0 "WasmEnableThreads=true" "MonoWasmCompactGcMemory=false"
call "%R%" publish r-checked StressApp net11.0 "WasmEnableThreads=true" "MonoWasmCompactGcMemoryChecked=true"
for /l %%i in (1,1,4) do (
  call "%R%" browser r-pages 120 "args=mtstress 30 6"
  call "%R%" browser r-none 120 "args=mtstress 30 6"
  call "%R%" browser r-checked 120 "args=mtstress 30 6"
  call "%R%" browser r-pages 60 "args=peak 300"
  call "%R%" browser r-none 60 "args=peak 300"
)
exit /b 0
