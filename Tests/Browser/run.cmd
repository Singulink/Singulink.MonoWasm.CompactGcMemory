@echo off
rem The browser and Node runs of Tests\Browser\README.md, on Windows with the .NET SDKs and their WebAssembly workloads, Node on the PATH and
rem CHROME_PATH set. Packages restore into artifacts\browser-packages, never into the machine's NuGet cache.
rem
rem   run.cmd pack                                     packs the package into artifacts\browser-feed
rem   run.cmd publish <name> <app> <tfm> [prop=value]  publishes Tests\Browser\<app> to artifacts\browser\<name>
rem   run.cmd node <name> <arguments>                  runs a published StressApp under Node
rem   run.cmd browser <name> <seconds> <query>         runs a published app in headless Chrome
setlocal enabledelayedexpansion
set "HERE=%~dp0"
for %%r in ("%HERE%..\..") do set "ROOT=%%~fr"
set "NUGET_PACKAGES=%ROOT%\artifacts\browser-packages"
set "OUT=%ROOT%\artifacts\browser"
if not exist "%OUT%" mkdir "%OUT%"
set "NODEFLAGS="
for /f "tokens=1 delims=." %%v in ('node --version') do set "NODEMAJOR=%%v"
if "%NODEMAJOR%"=="v22" set "NODEFLAGS=--experimental-wasm-exnref"
if "%NODEMAJOR%"=="v23" set "NODEFLAGS=--experimental-wasm-exnref"

if "%1"=="pack" goto pack
if "%1"=="publish" goto publish
if "%1"=="node" goto node
if "%1"=="browser" goto browser
echo unknown command %1
exit /b 2

:pack
rem The project packs itself when it builds (GeneratePackageOnBuild).
dotnet build "%ROOT%\Source\Singulink.MonoWasm.CompactGcMemory\Singulink.MonoWasm.CompactGcMemory.csproj" -c Release -nologo -v:m || exit /b 1
if not exist "%ROOT%\artifacts\browser-feed" mkdir "%ROOT%\artifacts\browser-feed"
copy /y "%ROOT%\Source\Singulink.MonoWasm.CompactGcMemory\bin\Release\Singulink.MonoWasm.CompactGcMemory.*.nupkg" "%ROOT%\artifacts\browser-feed\" > nul
if exist "%NUGET_PACKAGES%\singulink.monowasm.compactgcmemory" rmdir /s /q "%NUGET_PACKAGES%\singulink.monowasm.compactgcmemory"
exit /b 0

:publish
set "NAME=%2"
set "APP=%3"
set "TFM=%4"
set "PROPS="
shift & shift & shift & shift
:props
if "%~1"=="" goto dopublish
set "PROPS=!PROPS! -p:%~1"
shift
goto props
:dopublish
set "BLAZOR=10.0.0"
if "%TFM%"=="net11.0" set "BLAZOR=11.0.0"
rem Uno.Sdk's projects list their target frameworks (TargetFrameworks), so the publish names the one to publish.
set "FRAMEWORK="
if "%APP%"=="UnoApp" set "FRAMEWORK=-f %TFM%-browserwasm"
pushd "%HERE%"
echo ==== publish %NAME%: %APP% %TFM% %PROPS%
rem Each publish has folders of its own, so that builds with other settings (threads, AOT) never share files.
dotnet publish "%HERE%%APP%" %FRAMEWORK% -c Release -p:AppTfm=%TFM% -p:PackageUnderTestVersion=1.0.0 -p:BlazorVersion=%BLAZOR% "-p:IntermediateOutputPath=obj\%NAME%\\" "-p:OutputPath=bin\%NAME%\\" %PROPS% -o "%OUT%\%NAME%" -nologo -v:n -tl:off > "%OUT%\%NAME%.publish.log" 2>&1
set RC=%ERRORLEVEL%
popd
findstr /c:"Singulink.MonoWasm.CompactGcMemory:" "%OUT%\%NAME%.publish.log"
for %%f in ("%OUT%\%NAME%\wwwroot\_framework\dotnet.native*.wasm") do echo SIZE %NAME% %%~nxf %%~zf
if not "%RC%"=="0" (echo PUBLISH FAILED %NAME% & findstr /i /c:"error" "%OUT%\%NAME%.publish.log")
exit /b %RC%

:node
set "NAME=%2"
shift & shift
set "ARGS="
:nodeargs
if "%~1"=="" goto donode
set "ARGS=!ARGS! %~1"
shift
goto nodeargs
:donode
pushd "%OUT%\%NAME%\wwwroot"
echo ==== node %NAME%:%ARGS%
node %NODEFLAGS% main.mjs %ARGS%
set RC=%ERRORLEVEL%
popd
exit /b %RC%

:browser
echo ==== browser %2 (%3 s): %~4
node "%HERE%run-browser.mjs" "%OUT%\%2\wwwroot" "%~4" %3
exit /b %ERRORLEVEL%
