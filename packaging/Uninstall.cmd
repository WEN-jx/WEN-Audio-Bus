@echo off
rem WEN Audio Bus - double-clickable per-user uninstaller.
rem Your settings and snapshots are kept.
setlocal
set "HERE=%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%HERE%Uninstall.ps1" %*
set "CODE=%ERRORLEVEL%"
echo.
if not "%CODE%"=="0" echo Uninstaller exited with code %CODE%.
pause
exit /b %CODE%
