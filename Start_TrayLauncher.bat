@echo off
setlocal
set "WSCRIPT=%SystemRoot%\System32\wscript.exe"
if not exist "%WSCRIPT%" set "WSCRIPT=wscript.exe"
start "" "%WSCRIPT%" //B //NoLogo "%~dp0Start_TrayLauncher.vbs"
endlocal
exit /b 0
