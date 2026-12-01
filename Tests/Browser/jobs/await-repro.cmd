@echo off
rem The minimal reproduction of the .NET 11 multithreaded hang (AwaitRepro), on .NET 11 and 10, with and without threads.
set "R=%~dp0..\run.cmd"
for %%t in (net11.0 net10.0) do (
  call "%R%" publish %%t-repro-mt AwaitRepro %%t "WasmEnableThreads=true"
  call "%R%" publish %%t-repro-st AwaitRepro %%t
  for %%k in (none yield delay run thread timer) do (
    call "%R%" browser %%t-repro-mt 30 "args=%%k"
    call "%R%" browser %%t-repro-st 30 "args=%%k"
  )
)
exit /b 0
