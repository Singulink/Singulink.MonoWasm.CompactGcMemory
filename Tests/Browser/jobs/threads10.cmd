@echo off
rem .NET 10 with threads: repeated stress runs with the allocator (normal and checked) and without it.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
call "%R%" publish t10-pages StressApp net10.0 "WasmEnableThreads=true"
call "%R%" publish t10-none StressApp net10.0 "WasmEnableThreads=true" "MonoWasmCompactGcMemory=false"
call "%R%" publish t10-checked StressApp net10.0 "WasmEnableThreads=true" "MonoWasmCompactGcMemoryChecked=true"
for /l %%i in (1,1,5) do (
  call "%R%" browser t10-pages 180 "args=mtstress 60 6"
  call "%R%" browser t10-none 180 "args=mtstress 60 6"
  call "%R%" browser t10-checked 180 "args=mtstress 60 6"
)
exit /b 0
