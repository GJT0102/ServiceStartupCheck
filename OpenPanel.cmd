@echo off
setlocal
cd /d "%~dp0"
set "PANEL_EXE=%~dp0bin\Release\net8.0-windows\ServiceStartupCheck.exe"
if not exist "%PANEL_EXE%" (
    dotnet build "%~dp0ServiceStartupCheck.csproj" -c Release --nologo
    if errorlevel 1 goto :build_failed
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0RegisterStartup.ps1" -Application "%PANEL_EXE%"
if errorlevel 1 (
    echo Could not register the login shortcut. The panel can still open now.
    pause
)
start "" "%PANEL_EXE%" --open
exit /b 0

:build_failed
echo The panel could not be built. Check that the .NET 8 SDK is installed.
pause
exit /b 1
