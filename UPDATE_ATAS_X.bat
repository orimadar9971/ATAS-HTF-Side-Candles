@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0UPDATE_ATAS_X.ps1"
set "RC=%ERRORLEVEL%"
echo.
if not "%RC%"=="0" echo UPDATE FAILED. See atas-x-update-report.txt and build.log
pause
exit /b %RC%