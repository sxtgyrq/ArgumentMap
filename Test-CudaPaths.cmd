@echo off
setlocal
title Argument Map - CUDA Path Tests
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Test-CudaPaths.ps1" %*
set "testExit=%errorlevel%"
echo.
pause
exit /b %testExit%
