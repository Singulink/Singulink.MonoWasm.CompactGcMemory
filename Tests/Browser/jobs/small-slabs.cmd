@echo off
rem The stress app with small slabs (MonoWasmCompactGcMemorySlabBlocks 8 and 4): every object graph is checked. .NET 10 and 11, interpreted and
rem AOT, under Node; .NET 10 with threads at 8, in headless Chrome.
set "R=%~dp0..\run.cmd"
call "%R%" pack || exit /b 1
for %%t in (net10.0 net11.0) do (
  for %%s in (8 4) do (
    call "%R%" publish %%t-st-s%%s StressApp %%t "MonoWasmCompactGcMemorySlabBlocks=%%s"
    call "%R%" publish %%t-aot-s%%s StressApp %%t "RunAOTCompilation=true" "MonoWasmCompactGcMemorySlabBlocks=%%s"
    for %%m in (st aot) do (
      call "%R%" node %%t-%%m-s%%s peak 300
      call "%R%" node %%t-%%m-s%%s peaksmall 300
      call "%R%" node %%t-%%m-s%%s app 300
    )
  )
)
call "%R%" publish t10-s8 StressApp net10.0 "WasmEnableThreads=true" "MonoWasmCompactGcMemorySlabBlocks=8"
for /l %%i in (1,1,3) do call "%R%" browser t10-s8 180 "args=mtstress 60 6"
exit /b 0
