@echo off
:: Runs submit-winget.ps1 (double-click it, or run it from a terminal with the same options as the .ps1)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0submit-winget.ps1" %*
set "code=%ERRORLEVEL%"
echo.
pause
exit /b %code%
