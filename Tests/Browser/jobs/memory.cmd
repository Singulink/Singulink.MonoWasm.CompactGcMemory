@echo off
rem Memory: the stress app's peaks and the app-like fragmentation case, with and without the package, interpreted and AOT, .NET 10 and 11 (Node).
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
for %%t in (net10.0 net11.0) do (
  call "%R%" publish %%t-st-pages StressApp %%t
  call "%R%" publish %%t-st-none StressApp %%t "MonoWasmCompactGcMemory=false"
  call "%R%" publish %%t-aot-pages StressApp %%t "RunAOTCompilation=true"
  call "%R%" publish %%t-aot-none StressApp %%t "RunAOTCompilation=true" "MonoWasmCompactGcMemory=false"
)
for %%b in (net10.0-st-none net10.0-st-pages net11.0-st-none net11.0-st-pages net10.0-aot-none net10.0-aot-pages net11.0-aot-none net11.0-aot-pages) do (
  call "%R%" node %%b hello
  call "%R%" node %%b peak 300
  call "%R%" node %%b peaksmall 300
  call "%R%" node %%b app 300
)
exit /b 0
