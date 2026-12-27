@echo off
setlocal
cd /d "%~dp0"
if not defined VSCMD_VER call "%ProgramFiles%\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat"
if errorlevel 1 exit /b 1
if not exist bin mkdir bin
rc /nologo /fo bin\Launcher.res Launcher.rc || exit /b 1
cl /nologo /utf-8 /O2 /MT /EHsc /std:c++17 /DUNICODE /D_UNICODE /Fobin\main.obj main.cpp bin\Launcher.res /link /SUBSYSTEM:WINDOWS /MANIFEST:EMBED /MANIFESTUAC:"level='asInvoker' uiAccess='false'" /OUT:bin\iZolate.exe user32.lib shell32.lib
exit /b %errorlevel%
