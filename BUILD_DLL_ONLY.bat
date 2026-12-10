@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0BUILD_DLL_ONLY.ps1"
set "CODE=%ERRORLEVEL%"
echo.
if not "%CODE%"=="0" echo BUILD FAILED. See build.log.
pause
exit /b %CODE%
