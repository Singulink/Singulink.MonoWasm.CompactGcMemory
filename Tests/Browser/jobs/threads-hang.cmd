@echo off
rem Narrows down the hang of threaded .NET 11 apps, without the package: from one thread that sleeps to six that allocate.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
for %%t in (net11.0 net10.0) do (
  call "%R%" publish %%t-mt-none StressApp %%t "WasmEnableThreads=true" "MonoWasmCompactGcMemory=false"
  call "%R%" browser %%t-mt-none 60 "args=hello"
  call "%R%" browser %%t-mt-none 60 "args=threads 1 5 none"
  call "%R%" browser %%t-mt-none 60 "args=threads 1 5 spin"
  call "%R%" browser %%t-mt-none 60 "args=threads 1 5 print"
  call "%R%" browser %%t-mt-none 60 "args=threads 1 5 alloc"
  call "%R%" browser %%t-mt-none 90 "args=threads 6 10 alloc"
  call "%R%" browser %%t-mt-none 120 "args=mtstress 10 2"
)
exit /b 0
