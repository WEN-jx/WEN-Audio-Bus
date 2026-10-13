@echo off
rem WEN Audio Bus - double-clickable per-user installer.
rem Needs no administrator rights and installs only for the current user.
setlocal
set "HERE=%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%HERE%Install.ps1" %*
set "CODE=%ERRORLEVEL%"
echo.
if not "%CODE%"=="0" echo Installer exited with code %CODE%.
pause
exit /b %CODE%
