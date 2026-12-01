@echo off
rem Timing: the stress app's allocation-heavy and collection-heavy benchmarks and start-up, with and without the package, the two builds
rem alternating, 7 rounds, under Node. Uses the builds of memory.cmd. The machine's CPU load is printed before and after: it isn't quiet.
set "R=%~dp0..\run.cmd"
call :load
for %%v in (net10.0-st net11.0-st net10.0-aot net11.0-aot) do (
  for /l %%i in (1,1,7) do (
    for %%p in (none pages) do (
      call "%R%" node %%v-%%p hello
      call "%R%" node %%v-%%p bench-alloc 30
      call "%R%" node %%v-%%p bench-gc 20
    )
  )
)
call :load
exit /b 0

:load
powershell -NoProfile -Command "$l = (Get-CimInstance Win32_Processor | Measure-Object -Property LoadPercentage -Average).Average; $p = (Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors; Write-Host ('LOAD cpu={0}%% logical={1} at {2}' -f $l, $p, (Get-Date -Format s))"
exit /b 0
