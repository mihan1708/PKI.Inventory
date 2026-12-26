using System.Diagnostics;

namespace PKI.Inventory.Web.Services;

public sealed class GitUpdateManager(IWebHostEnvironment environment)
{
    private readonly object _gate = new();
    private GitUpdateStatus _status = new(false, false, "Проверка обновлений ещё не выполнялась.", DateTimeOffset.UtcNow);

    public GitUpdateStatus GetStatus()
    {
        lock (_gate) return _status;
    }

    public bool TryStart()
    {
        lock (_gate)
        {
            if (_status.IsRunning) return false;
            _status = new(true, false, "Подготовка обновления…", DateTimeOffset.UtcNow);
        }

        _ = Task.Run(UpdateAsync);
        return true;
    }

    private async Task UpdateAsync()
    {
        try
        {
            var root = FindRepositoryRoot(environment.ContentRootPath);
            SetMessage("Проверка локальных изменений…");
            var branch = await RunGitAsync(root, "branch", "--show-current");
            if (branch.Output.Trim() != "main")
                throw new InvalidOperationException($"Обновление доступно только из ветки main. Текущая ветка: {branch.Output.Trim()}");

            var changes = await RunGitAsync(root, "status", "--porcelain", "--untracked-files=normal");
            if (!string.IsNullOrWhiteSpace(changes.Output))
                throw new InvalidOperationException("В рабочей копии есть локальные изменения или неотслеживаемые файлы. Сохраните или уберите их перед обновлением.");

            var current = (await RunGitAsync(root, "rev-parse", "HEAD")).Output.Trim();
            SetMessage("Получение изменений из origin/main…");
            await RunGitAsync(root, "fetch", "--prune", "origin", "main");
            var ancestor = await RunProcessAsync(root, "git", ["merge-base", "--is-ancestor", "HEAD", "origin/main"], allowFailure: true);
            if (ancestor.ExitCode != 0)
                throw new InvalidOperationException("Локальная ветка содержит отдельные изменения или расходится с origin/main. Автоматическое обновление отменено.");

            var target = (await RunGitAsync(root, "rev-parse", "origin/main")).Output.Trim();
            if (target == current)
            {
                SetFinished("Уже установлена последняя версия из origin/main.");
                return;
            }

            SetMessage("Применение изменений…");
            await RunGitAsync(root, "merge", "--ff-only", "origin/main");
            SetMessage("Проверка сборки обновлённого приложения…");
            var project = Path.Combine(root, "src", "PKI.Inventory.Web", "PKI.Inventory.Web.csproj");
            var buildDirectory = Path.Combine(Path.GetTempPath(), "PKI.Inventory.UpdateBuild", Guid.NewGuid().ToString("N"));
            var build = await RunProcessAsync(root, "dotnet", ["build", project, "-o", buildDirectory], allowFailure: true);
            try { if (Directory.Exists(buildDirectory)) Directory.Delete(buildDirectory, recursive: true); }
            catch { /* Temporary build output is safe to remove later if Windows still holds a file. */ }
            if (build.ExitCode != 0)
            {
                await RunGitAsync(root, "reset", "--hard", current);
                throw new InvalidOperationException("Сборка обновления завершилась ошибкой; исходники возвращены к предыдущей версии. " + LastOutput(build.Output));
            }

            SetFinished("Обновление загружено и собрано. Перезапустите PKI.Inventory через значок Tray Launcher, чтобы применить новую версию.");
        }
        catch (Exception ex)
        {
            SetFinished("Обновление не выполнено: " + ex.GetBaseException().Message, failed: true);
        }
    }

    private static string FindRepositoryRoot(string start)
    {
        var directory = new DirectoryInfo(start);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) || File.Exists(Path.Combine(directory.FullName, ".git")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Каталог приложения не находится в Git-репозитории. Обновление доступно только для установки из исходного репозитория.");
    }

    private static async Task<ProcessResult> RunGitAsync(string root, params string[] arguments) =>
        await RunProcessAsync(root, "git", arguments, allowFailure: false);

    private static async Task<ProcessResult> RunProcessAsync(string workingDirectory, string fileName, string[] arguments, bool allowFailure)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (fileName.Equals("git", StringComparison.OrdinalIgnoreCase))
            startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = (await stdoutTask) + Environment.NewLine + (await stderrTask);
        if (!allowFailure && process.ExitCode != 0)
            throw new InvalidOperationException($"Команда {fileName} завершилась с кодом {process.ExitCode}: {LastOutput(output)}");
        return new(process.ExitCode, output);
    }

    private static string LastOutput(string output)
    {
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "Нет подробностей." : string.Join(" | ", lines.TakeLast(4));
    }

    private void SetMessage(string message)
    {
        lock (_gate) _status = new(true, false, message, DateTimeOffset.UtcNow);
    }

    private void SetFinished(string message, bool failed = false)
    {
        lock (_gate) _status = new(false, failed, message, DateTimeOffset.UtcNow);
    }

    private sealed record ProcessResult(int ExitCode, string Output);
}

public sealed record GitUpdateStatus(bool IsRunning, bool IsError, string Message, DateTimeOffset UpdatedAt);
