
# PKI.Inventory Tray Launcher
# Windows PowerShell 5.1 / Windows 11.
# Управляет окном консоли и изолированной группой процессов First_start_app.bat.
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

if (-not ('PkiTray.NativeMethods' -as [type])) {
    Add-Type -Namespace PkiTray -Name NativeMethods -MemberDefinition @'
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public struct STARTUPINFO {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public System.IntPtr lpReserved2;
            public System.IntPtr hStdInput;
            public System.IntPtr hStdOutput;
            public System.IntPtr hStdError;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct PROCESS_INFORMATION {
            public System.IntPtr hProcess;
            public System.IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public System.UIntPtr MinimumWorkingSetSize;
            public System.UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public System.UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct IO_COUNTERS {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public System.UIntPtr ProcessMemoryLimit;
            public System.UIntPtr JobMemoryLimit;
            public System.UIntPtr PeakProcessMemoryUsed;
            public System.UIntPtr PeakJobMemoryUsed;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION {
            public long TotalUserTime;
            public long TotalKernelTime;
            public long ThisPeriodTotalUserTime;
            public long ThisPeriodTotalKernelTime;
            public uint TotalPageFaultCount;
            public uint TotalProcesses;
            public uint ActiveProcesses;
            public uint TotalTerminatedProcesses;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        public static extern bool CreateProcess(string applicationName, System.Text.StringBuilder commandLine,
            System.IntPtr processAttributes, System.IntPtr threadAttributes, bool inheritHandles, uint creationFlags,
            System.IntPtr environment, string currentDirectory, ref STARTUPINFO startupInfo,
            out PROCESS_INFORMATION processInformation);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        public static extern System.IntPtr CreateJobObject(System.IntPtr jobAttributes, string name);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetInformationJobObject(System.IntPtr job, int infoClass, System.IntPtr info, uint infoLength);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AssignProcessToJobObject(System.IntPtr job, System.IntPtr process);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint ResumeThread(System.IntPtr thread);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(System.IntPtr process, uint exitCode);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateJobObject(System.IntPtr job, uint exitCode);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool QueryInformationJobObject(System.IntPtr job, int infoClass, System.IntPtr info,
            uint infoLength, out uint returnLength);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(System.IntPtr handle);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AttachConsole(uint processId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FreeConsole();

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetConsoleCtrlHandler(System.IntPtr handler, bool add);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint processGroupId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern System.IntPtr GetConsoleWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        public static extern bool ShowWindow(System.IntPtr window, int command);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(System.IntPtr icon);

        public static void ConfigureKillOnClose(System.IntPtr job) {
            JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = 0x00002000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            int size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            System.IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try {
                System.Runtime.InteropServices.Marshal.StructureToPtr(limits, buffer, false);
                if (!SetInformationJobObject(job, 9, buffer, (uint)size))
                    throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "Не удалось настроить Job Object.");
            } finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
        }

        public static uint GetActiveProcessCount(System.IntPtr job) {
            int size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(JOBOBJECT_BASIC_ACCOUNTING_INFORMATION));
            System.IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try {
                uint returned;
                if (!QueryInformationJobObject(job, 1, buffer, (uint)size, out returned))
                    throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "Не удалось получить состояние Job Object.");
                JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info =
                    (JOBOBJECT_BASIC_ACCOUNTING_INFORMATION)System.Runtime.InteropServices.Marshal.PtrToStructure(buffer, typeof(JOBOBJECT_BASIC_ACCOUNTING_INFORMATION));
                return info.ActiveProcesses;
            } finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
        }

        public static long[] GetProcessIds(System.IntPtr job) {
            int capacity = 256;
            for (int attempt = 0; attempt < 6; attempt++) {
                int size = 8 + capacity * System.IntPtr.Size;
                System.IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
                try {
                    uint returned;
                    bool ok = QueryInformationJobObject(job, 3, buffer, (uint)size, out returned);
                    int error = ok ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    uint count = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, 4));
                    if (!ok) {
                        if (error == 234) { capacity *= 2; continue; }
                        throw new System.ComponentModel.Win32Exception(error, "Не удалось получить список процессов Job Object.");
                    }
                    long[] ids = new long[count];
                    for (int i = 0; i < count; i++)
                        ids[i] = System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer, 8 + i * System.IntPtr.Size).ToInt64();
                    return ids;
                } finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
            }
            throw new InvalidOperationException("Слишком много процессов в Job Object.");
        }
'@
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$batchPath = Join-Path $root 'First_start_app.bat'
if (-not (Test-Path -LiteralPath $batchPath -PathType Leaf)) {
    [System.Windows.Forms.MessageBox]::Show("Не найден файл First_start_app.bat:`r`n$batchPath", 'PKI.Inventory', 'OK', 'Error') | Out-Null
    exit 1
}

# Не допускаем несколько значков Tray Launcher в одном пользовательском сеансе.
$script:mutex = [System.Threading.Mutex]::new($false, 'Local\PKI.Inventory.TrayLauncher')
if (-not $script:mutex.WaitOne(0)) { exit 0 }
$script:jobHandle = [System.IntPtr]::Zero
$script:serverRootPid = 0
$script:closing = $false
$script:trayIconImage = $null

function Close-ServerTracking {
    if ($script:jobHandle -ne [System.IntPtr]::Zero) {
        [void][PkiTray.NativeMethods]::CloseHandle($script:jobHandle)
        $script:jobHandle = [System.IntPtr]::Zero
    }
    $script:serverRootPid = 0
}

function Get-ServerRunning {
    if ($script:jobHandle -eq [System.IntPtr]::Zero) { return $false }
    try {
        $active = [PkiTray.NativeMethods]::GetActiveProcessCount($script:jobHandle)
        if ($active -gt 0) { return $true }
        Close-ServerTracking
        return $false
    }
    catch {
        # При ошибке опроса не разрешаем второй запуск: это безопаснее, чем создать дубль.
        return $true
    }
}

function Start-Server {
    if (Get-ServerRunning) { return }

    $job = [PkiTray.NativeMethods]::CreateJobObject([System.IntPtr]::Zero, $null)
    if ($job -eq [System.IntPtr]::Zero) {
        $code = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
        [System.Windows.Forms.MessageBox]::Show("Не удалось создать группу управления процессами. Код Windows: $code", 'PKI.Inventory', 'OK', 'Error') | Out-Null
        return
    }

    $processInfo = New-Object -TypeName 'PkiTray.NativeMethods+PROCESS_INFORMATION'
    $created = $false
    $assigned = $false
    try {
        [PkiTray.NativeMethods]::ConfigureKillOnClose($job)
        $comspec = Join-Path $env:SystemRoot 'System32\cmd.exe'
        $commandLine = New-Object -TypeName System.Text.StringBuilder -ArgumentList @(('"{0}" /c ""{1}""' -f $comspec, $batchPath))
        $startup = New-Object -TypeName 'PkiTray.NativeMethods+STARTUPINFO'
        $startup.cb = [Runtime.InteropServices.Marshal]::SizeOf($startup)
        $startup.dwFlags = 0x00000009 # STARTF_USESHOWWINDOW | STARTF_USECOUNTCHARS
        $startup.dwXCountChars = 120
        $startup.dwYCountChars = 30
        $startup.wShowWindow = 0 # SW_HIDE
        # CREATE_SUSPENDED | CREATE_NEW_CONSOLE | CREATE_NEW_PROCESS_GROUP
        $flags = [uint32](0x00000004 -bor 0x00000010 -bor 0x00000200)
        $created = [PkiTray.NativeMethods]::CreateProcess($comspec, $commandLine, [System.IntPtr]::Zero, [System.IntPtr]::Zero, $false, $flags, [System.IntPtr]::Zero, $root, [ref]$startup, [ref]$processInfo)
        if (-not $created) {
            $code = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "Не удалось создать процесс запуска. Код Windows: $code"
        }

        if (-not [PkiTray.NativeMethods]::AssignProcessToJobObject($job, $processInfo.hProcess)) {
            $code = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "Не удалось включить сервер в группу управления процессами. Код Windows: $code"
        }
        $assigned = $true

        $resumeResult = [PkiTray.NativeMethods]::ResumeThread($processInfo.hThread)
        if ($resumeResult -eq [uint32]::MaxValue) {
            $code = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "Не удалось запустить процесс сервера. Код Windows: $code"
        }

        $script:jobHandle = $job
        $job = [System.IntPtr]::Zero
        $script:serverRootPid = $processInfo.dwProcessId
    }
    catch {
        if ($assigned -and $job -ne [System.IntPtr]::Zero) {
            [void][PkiTray.NativeMethods]::TerminateJobObject($job, 1)
        } elseif ($created -and $processInfo.hProcess -ne [System.IntPtr]::Zero) {
            [void][PkiTray.NativeMethods]::TerminateProcess($processInfo.hProcess, 1)
        }
        [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'PKI.Inventory', 'OK', 'Error') | Out-Null
    }
    finally {
        if ($processInfo.hThread -ne [System.IntPtr]::Zero) { [void][PkiTray.NativeMethods]::CloseHandle($processInfo.hThread) }
        if ($processInfo.hProcess -ne [System.IntPtr]::Zero) { [void][PkiTray.NativeMethods]::CloseHandle($processInfo.hProcess) }
        if ($job -ne [System.IntPtr]::Zero) { [void][PkiTray.NativeMethods]::CloseHandle($job) }
    }
}

function Invoke-ConsoleAction([int]$command) {
    if (-not (Get-ServerRunning)) { return }
    try { $processIds = [PkiTray.NativeMethods]::GetProcessIds($script:jobHandle) }
    catch { return }

    [void][PkiTray.NativeMethods]::FreeConsole()
    try {
        foreach ($processId in $processIds) {
            if ($processId -le 0 -or $processId -gt [uint32]::MaxValue) { continue }
            if ([PkiTray.NativeMethods]::AttachConsole([uint32]$processId)) {
                $window = [PkiTray.NativeMethods]::GetConsoleWindow()
                if ($window -ne [System.IntPtr]::Zero) { [void][PkiTray.NativeMethods]::ShowWindow($window, $command) }
                break
            }
        }
    }
    finally { [void][PkiTray.NativeMethods]::FreeConsole() }
}

function Stop-Server {
    if ($script:jobHandle -eq [System.IntPtr]::Zero) { return }
    $job = $script:jobHandle
    $rootPid = $script:serverRootPid

    # Сначала просим всю исходную группу консоли завершиться штатно.
    try { $processIds = [PkiTray.NativeMethods]::GetProcessIds($job) } catch { $processIds = @() }
    [void][PkiTray.NativeMethods]::FreeConsole()
    $attached = $false
    try {
        foreach ($processId in $processIds) {
            if ($processId -le 0 -or $processId -gt [uint32]::MaxValue) { continue }
            if ([PkiTray.NativeMethods]::AttachConsole([uint32]$processId)) { $attached = $true; break }
        }
        if ($attached -and $rootPid -gt 0) {
            [void][PkiTray.NativeMethods]::SetConsoleCtrlHandler([System.IntPtr]::Zero, $true)
            [void][PkiTray.NativeMethods]::GenerateConsoleCtrlEvent(1, [uint32]$rootPid) # CTRL_BREAK_EVENT
        }
    }
    finally {
        if ($attached) { [void][PkiTray.NativeMethods]::FreeConsole() }
        [void][PkiTray.NativeMethods]::SetConsoleCtrlHandler([System.IntPtr]::Zero, $false)
    }

    # Даём dotnet штатно обработать CTRL+BREAK до принудительной остановки.
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    $active = 1
    while ([DateTime]::UtcNow -lt $deadline) {
        try { $active = [PkiTray.NativeMethods]::GetActiveProcessCount($job) }
        catch { $active = 1 }
        if ($active -eq 0) { break }
        Start-Sleep -Milliseconds 200
    }

    if ($active -gt 0) {
        # Job Object содержит только процессы, созданные этим экземпляром Launcher.
        [void][PkiTray.NativeMethods]::TerminateJobObject($job, 1)
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        while ([DateTime]::UtcNow -lt $deadline) {
            try { $active = [PkiTray.NativeMethods]::GetActiveProcessCount($job) }
            catch { $active = 0 }
            if ($active -eq 0) { break }
            Start-Sleep -Milliseconds 100
        }
    }

    # KILL_ON_JOB_CLOSE служит последней гарантией очистки дерева процессов.
    Close-ServerTracking
}

function New-PkiTrayIcon {
    $bitmap = $null
    $graphics = $null
    $path = $null
    $brush = $null
    $font = $null
    $textBrush = $null
    $format = $null
    $iconHandle = [System.IntPtr]::Zero

    try {
        $bitmap = New-Object System.Drawing.Bitmap 32, 32
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $graphics.Clear([System.Drawing.Color]::Transparent)

        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $path.AddArc(1, 1, 10, 10, 180, 90)
        $path.AddArc(21, 1, 10, 10, 270, 90)
        $path.AddArc(21, 21, 10, 10, 0, 90)
        $path.AddArc(1, 21, 10, 10, 90, 90)
        $path.CloseFigure()

        $brush = New-Object System.Drawing.SolidBrush(
            [System.Drawing.Color]::FromArgb(23, 105, 194)
        )
        $graphics.FillPath($brush, $path)

        $font = New-Object System.Drawing.Font(
            'Segoe UI',
            10,
            [System.Drawing.FontStyle]::Bold,
            [System.Drawing.GraphicsUnit]::Pixel
        )
        $textBrush = New-Object System.Drawing.SolidBrush(
            [System.Drawing.Color]::White
        )
        $format = New-Object System.Drawing.StringFormat
        $format.Alignment = [System.Drawing.StringAlignment]::Center
        $format.LineAlignment = [System.Drawing.StringAlignment]::Center

        $graphics.DrawString(
            'PKI',
            $font,
            $textBrush,
            (New-Object System.Drawing.RectangleF(0, 0, 32, 32)),
            $format
        )

        $iconHandle = $bitmap.GetHicon()
        return ([System.Drawing.Icon]::FromHandle($iconHandle)).Clone()
    }
    finally {
        if ($iconHandle -ne [System.IntPtr]::Zero) {
            [void][PkiTray.NativeMethods]::DestroyIcon($iconHandle)
        }

        if ($format) { $format.Dispose() }
        if ($textBrush) { $textBrush.Dispose() }
        if ($font) { $font.Dispose() }
        if ($brush) { $brush.Dispose() }
        if ($path) { $path.Dispose() }
        if ($graphics) { $graphics.Dispose() }
        if ($bitmap) { $bitmap.Dispose() }
    }
}

$menu = New-Object System.Windows.Forms.ContextMenuStrip
$statusItem = $menu.Items.Add('Сервер остановлен')
$statusItem.Enabled = $false
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$startItem = $menu.Items.Add('Запустить сервер')
$stopItem = $menu.Items.Add('Остановить сервер')
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$minimizeItem = $menu.Items.Add('Свернуть окно')
$restoreItem = $menu.Items.Add('Развернуть окно')
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
$exitItem = $menu.Items.Add('Завершить приложение')

$notifyIcon = New-Object System.Windows.Forms.NotifyIcon
$script:trayIconImage = New-PkiTrayIcon
$notifyIcon.Icon = $script:trayIconImage
$notifyIcon.Text = 'PKI.Inventory — Сервер остановлен'
$notifyIcon.ContextMenuStrip = $menu
$notifyIcon.Visible = $true

$startItem.add_Click({ Start-Server })
$stopItem.add_Click({ Stop-Server })
$minimizeItem.add_Click({ Invoke-ConsoleAction 0 }) # SW_HIDE
$restoreItem.add_Click({ Invoke-ConsoleAction 9 })  # SW_RESTORE
$exitItem.add_Click({
    $script:closing = $true
    [System.Windows.Forms.Application]::Exit()
})

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 1000
$timer.add_Tick({
    $running = Get-ServerRunning
    if ($running) {
        $statusItem.Text = 'Сервер запущен'
        $notifyIcon.Text = 'PKI.Inventory — Сервер запущен'
    } else {
        $statusItem.Text = 'Сервер остановлен'
        $notifyIcon.Text = 'PKI.Inventory — Сервер остановлен'
    }
    $startItem.Enabled = -not $running
    $stopItem.Enabled = $running
    $minimizeItem.Enabled = $running
    $restoreItem.Enabled = $running
})
$timer.Start()

try {
    [System.Windows.Forms.Application]::Run()
}
finally {
    Stop-Server
    $timer.Stop()
    $timer.Dispose()
    $notifyIcon.Visible = $false
    $notifyIcon.Dispose()

    if ($script:trayIconImage) {
        $script:trayIconImage.Dispose()
        $script:trayIconImage = $null
    }

    $menu.Dispose()
    try { $script:mutex.ReleaseMutex() } catch {}
    $script:mutex.Dispose()
}
