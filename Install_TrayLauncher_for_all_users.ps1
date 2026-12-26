$ErrorActionPreference = 'Stop'

try {
    # Если скрипт запущен без прав администратора, повторно запускаем его через UAC.
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    $isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

    if (-not $isAdmin) {
        $scriptPath = $PSCommandPath
        $elevatedArguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $scriptPath
        try {
            $elevatedProcess = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') `
                -ArgumentList $elevatedArguments -Verb RunAs -Wait -PassThru
            exit [int]$elevatedProcess.ExitCode
        }
        catch {
            if ($_.Exception.Message -match 'canceled|отменено|отменена|отменил') {
                Write-Host 'Запрос UAC отменён. Установка не выполнена.' -ForegroundColor Yellow
                exit 2
            }
            throw
        }
    }

    $root = Split-Path -Parent $PSCommandPath
    $launcher = Join-Path $root 'TrayLauncher.ps1'
    $launcherVbs = Join-Path $root 'Start_TrayLauncher.vbs'
    if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) {
        throw "Не найден файл TrayLauncher.ps1: $launcher"
    }
    if (-not (Test-Path -LiteralPath $launcherVbs -PathType Leaf)) {
        throw "Не найден файл Start_TrayLauncher.vbs: $launcherVbs"
    }

    $startup = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonStartup)
    if ([string]::IsNullOrWhiteSpace($startup) -or -not (Test-Path -LiteralPath $startup -PathType Container)) {
        throw 'Не удалось определить общую папку автозагрузки Windows.'
    }

    $shortcutPath = Join-Path $startup 'PKI.Inventory Tray Launcher.lnk'
    $wscript = Join-Path $env:SystemRoot 'System32\wscript.exe'
    if (-not (Test-Path -LiteralPath $wscript -PathType Leaf)) {
        throw "Не найден Windows Script Host: $wscript"
    }

    $ws = New-Object -ComObject WScript.Shell
    $shortcut = $ws.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $wscript
    $shortcut.Arguments = '//B //NoLogo "{0}"' -f $launcherVbs
    $shortcut.WorkingDirectory = $root
    $shortcut.IconLocation = (Join-Path $env:SystemRoot 'System32\shell32.dll') + ',16'
    $shortcut.Description = 'Значок управления сервером PKI.Inventory в системном трее'
    $shortcut.Save()

    Write-Host ''
    Write-Host 'Автозапуск PKI.Inventory Tray Launcher включён для всех пользователей.' -ForegroundColor Green
    Write-Host "Ярлык создан: $shortcutPath"
    Write-Host 'Сам сервер автоматически запускаться не будет.'
    Write-Host 'Чтобы значок появился, выйдите из учётной записи и войдите снова.'
    exit 0
}
catch {
    Write-Host ''
    Write-Host 'ОШИБКА УСТАНОВКИ PKI.Inventory Tray Launcher' -ForegroundColor Red
    Write-Host $_.Exception.Message -ForegroundColor Red
    if ($_.ScriptStackTrace) {
        Write-Host ''
        Write-Host $_.ScriptStackTrace -ForegroundColor DarkGray
    }
    exit 1
}
