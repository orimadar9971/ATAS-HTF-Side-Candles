@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0UPDATE_EXISTING.ps1"
set "CODE=%ERRORLEVEL%"
echo.
if not "%CODE%"=="0" echo UPDATE FAILED. See update-report.txt and build.log.
pause
exit /b %CODE%