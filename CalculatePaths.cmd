@echo off
setlocal
title Argument Map - Minimum Time Paths
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0CalculatePaths.ps1" %*
set "pathExit=%errorlevel%"
echo.
pause
exit /b %pathExit%
