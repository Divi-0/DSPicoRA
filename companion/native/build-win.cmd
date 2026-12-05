@echo off
rem Builds dspra_rc.dll (MSVC) into companion\native\bin\win-<cpu>\. Needs Visual Studio 2022 with the C++ tools for
rem that CPU (x64: "MSVC x64/x86 build tools", arm64: "MSVC ARM64 build tools").
rem Usage: build-win.cmd [x64|arm64]   (default: the CPU of this PC; the other one is a cross build)
setlocal
set "HOST=x64"
if /i "%PROCESSOR_ARCHITECTURE%"=="ARM64" set "HOST=arm64"
set "ARCH=%~1"
if not defined ARCH set "ARCH=%HOST%"
set "VCCOMP="
if /i "%ARCH%"=="x64" set "VCCOMP=Microsoft.VisualStudio.Component.VC.Tools.x86.x64"
if /i "%ARCH%"=="arm64" set "VCCOMP=Microsoft.VisualStudio.Component.VC.Tools.ARM64"
if not defined VCCOMP (echo Unknown CPU "%ARCH%": use x64 or arm64 & exit /b 1)
rem vcvarsall takes the target alone for a native build, host_target for a cross build
set "VCARGS=%HOST%_%ARCH%"
if /i "%HOST%"=="%ARCH%" set "VCARGS=%ARCH%"

set "VSDIR="
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires %VCCOMP% -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (echo Visual Studio C++ tools for %ARCH% not found & exit /b 1)
call "%VSDIR%\VC\Auxiliary\Build\vcvarsall.bat" %VCARGS% >nul || exit /b 1
cd /d "%~dp0"
cmake -S . -B build\win-%ARCH% -G Ninja -DCMAKE_BUILD_TYPE=Release || exit /b 1
cmake --build build\win-%ARCH% || exit /b 1
echo Built %~dp0bin\win-%ARCH%\dspra_rc.dll
