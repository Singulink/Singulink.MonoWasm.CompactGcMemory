@echo off
rem The Uno Platform app (Skia) in headless Chrome, .NET 10 and 11, interpreted and AOT, and once in checked mode.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
for %%t in (net10.0 net11.0) do (
  call "%R%" publish %%t-uno UnoApp %%t && call "%R%" browser %%t-uno 300 ""
  call "%R%" publish %%t-uno-aot UnoApp %%t "RunAOTCompilation=true" && call "%R%" browser %%t-uno-aot 300 ""
)
call "%R%" publish net10.0-uno-checked UnoApp net10.0 "MonoWasmCompactGcMemoryChecked=true" && call "%R%" browser net10.0-uno-checked 300 ""
exit /b 0
