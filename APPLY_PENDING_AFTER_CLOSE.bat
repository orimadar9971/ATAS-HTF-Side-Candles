@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0APPLY_PENDING_AFTER_CLOSE.ps1"
set "RC=%ERRORLEVEL%"
echo.
if not "%RC%"=="0" echo PENDING UPDATE FAILED. Read error above.
pause
exit /b %RC%
