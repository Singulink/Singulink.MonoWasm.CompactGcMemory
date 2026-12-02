@echo off
rem Real apps in headless Chrome: Blazor WebAssembly and Uno Platform (Skia), .NET 10 and 11, interpreted and AOT, with the package from the
rem local feed; one Uno build in checked mode. Each app runs its content-checked workload and prints the package's statistics.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
for %%t in (net10.0 net11.0) do (
  call "%R%" publish %%t-blazor BlazorApp %%t
  call "%R%" browser %%t-blazor 300 ""
  call "%R%" publish %%t-blazor-aot BlazorApp %%t "RunAOTCompilation=true"
  call "%R%" browser %%t-blazor-aot 300 ""
  call "%R%" publish %%t-uno UnoApp %%t
  call "%R%" browser %%t-uno 300 ""
  call "%R%" publish %%t-uno-aot UnoApp %%t "RunAOTCompilation=true"
  call "%R%" browser %%t-uno-aot 300 ""
)
call "%R%" publish net10.0-uno-checked UnoApp net10.0 "MonoWasmCompactGcMemoryChecked=true"
call "%R%" browser net10.0-uno-checked 300 ""
exit /b 0
