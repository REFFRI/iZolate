@echo off
setlocal
cd /d "%~dp0"
if not exist src\Flags mkdir src\Flags
tar.exe -xf src\Flags.zip -C src\Flags
if errorlevel 1 exit /b 1
pushd src\Launcher || exit /b 1
call Build-Launcher.cmd
if errorlevel 1 exit /b 1
popd
if not exist portable mkdir portable
copy /y src\Launcher\bin\iZolate.exe portable\iZolate.exe >nul || exit /b 1
dotnet publish src\iZolate.csproj -c Release -r win-x64 --self-contained true -o portable\App -p:DebugType=None || exit /b 1
copy /y src\Recovery.cmd portable\App\Recovery.cmd >nul
copy /y docs\Guide.md portable\App\README.md >nul
echo Copy the verified network components from the matching release into portable\App before first use.

