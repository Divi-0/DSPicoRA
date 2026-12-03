@echo off
rem Builds dspra_rc.dll (x64, MSVC) into companion\native\bin\win-x64\. Needs Visual Studio 2022 with C++ tools.
setlocal
set "VSDIR="
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (echo Visual Studio C++ tools not found & exit /b 1)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0"
cmake -S . -B build\win-x64 -G Ninja -DCMAKE_BUILD_TYPE=Release || exit /b 1
cmake --build build\win-x64 || exit /b 1
echo Built %~dp0bin\win-x64\dspra_rc.dll
