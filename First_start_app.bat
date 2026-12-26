@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

echo ==========================================
echo PKI.Inventory 0.1.41 - первый запуск
echo ==========================================
echo.

dotnet --version >nul 2>&1
if errorlevel 1 goto no_dotnet

dotnet restore .\src\PKI.Inventory.Web\PKI.Inventory.Web.csproj
if errorlevel 1 goto error

dotnet build .\src\PKI.Inventory.Web\PKI.Inventory.Web.csproj
if errorlevel 1 goto error

dotnet run --project .\src\PKI.Inventory.Web\PKI.Inventory.Web.csproj --urls http://0.0.0.0:5080
goto end

:no_dotnet
echo.
echo .NET SDK не найден. Установите .NET 10 SDK и повторите запуск.
goto pause_error

:error
echo.
echo Ошибка при восстановлении пакетов или сборке. Проверьте сообщения выше.
:pause_error
pause
:end
endlocal
