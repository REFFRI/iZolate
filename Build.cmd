@echo off
setlocal
cd /d "%~dp0"
if not exist Flags mkdir Flags
tar.exe -xf Flags.zip -C Flags
if errorlevel 1 exit /b 1
call Build-Launcher.cmd || exit /b 1
if not exist portable mkdir portable
copy /y bin\iZolate.exe portable\iZolate.exe >nul || exit /b 1
dotnet publish iZolate.csproj -c Release -r win-x64 --self-contained true -o portable\App -p:DebugType=None || exit /b 1
copy /y Recovery.cmd portable\App\Recovery.cmd >nul
copy /y Guide.md portable\App\README.md >nul
echo Copy the verified network components from the matching release into portable\App before first use.

