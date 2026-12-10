@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0UPDATE_ATAS_X.ps1"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" echo COPY VERIFIED. Check the ATAS X reload notification or restart if necessary.
if "%RC%"=="2" echo DLL STAGED. Run APPLY_PENDING_AFTER_CLOSE.bat after closing ATAS X.
if not "%RC%"=="0" if not "%RC%"=="2" echo INSTALL FAILED. See atas-x-install-report.txt and build.log.
pause
exit /b %RC%
