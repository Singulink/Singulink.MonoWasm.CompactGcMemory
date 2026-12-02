@echo off
rem Threads (WasmEnableThreads): the stress app with the package, without it and in checked mode, .NET 10 and 11, in headless Chrome. The stress
rem scenario awaits its threads without timers (Tests/Browser/README.md, ".NET 11 Timers").
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
for %%t in (net10.0 net11.0) do (
  call "%R%" publish %%t-mt-pages StressApp %%t "WasmEnableThreads=true"
  call "%R%" publish %%t-mt-none StressApp %%t "WasmEnableThreads=true" "MonoWasmCompactGcMemory=false"
  call "%R%" publish %%t-mt-checked StressApp %%t "WasmEnableThreads=true" "MonoWasmCompactGcMemoryChecked=true"
  call "%R%" browser %%t-mt-none 180 "args=peak 300"
  call "%R%" browser %%t-mt-pages 180 "args=peak 300"
  call "%R%" browser %%t-mt-none 300 "args=mtstress 60 6"
  call "%R%" browser %%t-mt-pages 300 "args=mtstress 90 6"
  call "%R%" browser %%t-mt-checked 300 "args=mtstress 60 4"
)
rem The minimal reproduction once more, single-threaded, as the control.
for %%t in (net11.0 net10.0) do (
  call "%R%" publish %%t-repro-st AwaitRepro %%t
  for %%k in (delay timer) do call "%R%" browser %%t-repro-st 30 "args=%%k"
)
exit /b 0
