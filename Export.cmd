@echo off
setlocal
title Argument Map - Export Console
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Export.ps1" %*
set "exportExit=%errorlevel%"
echo.
pause
exit /b %exportExit%
