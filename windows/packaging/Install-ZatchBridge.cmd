@echo off
setlocal
rem Process-only script execution; no machine/user execution policy changes.
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-ZatchBridge.ps1"
if errorlevel 1 (
    echo.
    echo Installation failed. See the error above.
    pause
    exit /b 1
)
echo.
pause
