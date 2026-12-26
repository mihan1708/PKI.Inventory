@echo off
setlocal
cd /d "%~dp0"

set "PS_SCRIPT=%~dp0Install_TrayLauncher_for_all_users.ps1"
if not exist "%PS_SCRIPT%" goto missing_script

set "PS_EXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS_EXE%" goto missing_powershell

"%PS_EXE%" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%PS_SCRIPT%"
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
  echo Installation script finished successfully.
) else (
  echo Installation failed. Exit code: %RC%
)
echo.
pause
endlocal & exit /b %RC%

:missing_script
echo ERROR: Install_TrayLauncher_for_all_users.ps1 was not found.
echo Extract the complete archive and keep both installer files in the same folder.
goto failed

:missing_powershell
echo ERROR: Windows PowerShell was not found at the expected system path.
goto failed

:failed
echo.
pause
endlocal & exit /b 1
