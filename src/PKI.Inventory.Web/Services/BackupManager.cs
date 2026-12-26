using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PKI.Inventory.Web.Data;

namespace PKI.Inventory.Web.Services;

public sealed class BackupScheduleOptions
{
    public bool Enabled { get; set; } = true;
    public string Frequency { get; set; } = "Daily"; // Daily, Weekly, Monthly
    public int DayOfWeek { get; set; } = 1; // Monday
    public int DayOfMonth { get; set; } = 1;
    public string Time { get; set; } = "02:00";
}

public sealed class BackupScheduleState
{
    public BackupScheduleOptions Settings { get; set; } = new();
    public DateTimeOffset? LastAttemptAt { get; set; }
    public DateTimeOffset? LastSuccessAt { get; set; }
    public string? LastResult { get; set; }
    public DateOnly? LastScheduledDate { get; set; }
    public int ScheduleRevision { get; set; }
    public int? LastSuccessfulScheduleRevision { get; set; }
}

public sealed record BackupRunResult(bool Success, string Message, string? FileName = null);

public sealed class BackupManager
{
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;
    private readonly IDbContextFactory<PkiDbContext> _dbFactory;
    private readonly ILogger<BackupManager> _logger;
    private readonly AutomaticBackupNotifications _notifications;
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly string _statePath;
    private BackupScheduleState? _state;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public BackupManager(IConfiguration configuration, IWebHostEnvironment environment,
        IDbContextFactory<PkiDbContext> dbFactory, ILogger<BackupManager> logger, AutomaticBackupNotifications notifications)
    {
        _configuration = configuration; _environment = environment; _dbFactory = dbFactory; _logger = logger; _notifications = notifications;
        var dataDir = Path.Combine(environment.ContentRootPath, "App_Data");
        Directory.CreateDirectory(dataDir);
        _statePath = Path.Combine(dataDir, "backup-schedule.json");
    }

    public async Task<BackupScheduleState> GetStateAsync(CancellationToken ct = default)
    {
        await _stateLock.WaitAsync(ct);
        try { return Clone(await LoadStateUnsafeAsync(ct)); }
        finally { _stateLock.Release(); }
    }

    public async Task SaveSettingsAsync(BackupScheduleOptions settings, CancellationToken ct = default)
    {
        if (settings.Frequency is not ("Daily" or "Weekly" or "Monthly")) throw new ArgumentException("Недопустимая периодичность.");
        if (settings.DayOfWeek is < 0 or > 6) throw new ArgumentException("Недопустимый день недели.");
        if (settings.DayOfMonth is < 1 or > 31) throw new ArgumentException("День месяца должен быть от 1 до 31.");
        if (!TimeOnly.TryParse(settings.Time, out var time)) throw new ArgumentException("Укажите время в формате ЧЧ:ММ.");
        settings.Time = time.ToString("HH:mm");
        await _stateLock.WaitAsync(ct);
        try
        {
            var state = await LoadStateUnsafeAsync(ct);
            var scheduleChanged = state.Settings.Enabled != settings.Enabled ||
                !string.Equals(state.Settings.Frequency, settings.Frequency, StringComparison.Ordinal) ||
                state.Settings.DayOfWeek != settings.DayOfWeek ||
                state.Settings.DayOfMonth != settings.DayOfMonth ||
                !string.Equals(state.Settings.Time, settings.Time, StringComparison.Ordinal);
            state.Settings = new BackupScheduleOptions
            {
                Enabled = settings.Enabled,
                Frequency = settings.Frequency,
                DayOfWeek = settings.DayOfWeek,
                DayOfMonth = settings.DayOfMonth,
                Time = settings.Time
            };
            // Новая редакция расписания может выполниться повторно в тот же день.
            // Повторное сохранение неизменённых параметров новую редакцию не создаёт.
            if (scheduleChanged)
            {
                state.ScheduleRevision++;
                state.LastScheduledDate = null;
            }
            await SaveStateUnsafeAsync(state, ct);
        }
        finally { _stateLock.Release(); }
    }

    public async Task<BackupRunResult> RunBackupAsync(Guid? userId, CancellationToken ct = default)
    {
        if (!await _runLock.WaitAsync(0, ct)) return new(false, "Резервное копирование уже выполняется.");
        string? file = null;
        try
        {
            var raw = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(raw)) return await RecordFailure("Строка подключения к БД не настроена.", ct);
            var cs = new Npgsql.NpgsqlConnectionStringBuilder(raw);
            if (string.IsNullOrWhiteSpace(cs.Host) || string.IsNullOrWhiteSpace(cs.Database) || string.IsNullOrWhiteSpace(cs.Username))
                return await RecordFailure("В строке подключения должны быть указаны Host, Database и Username.", ct);
            var folder = Path.Combine(_environment.ContentRootPath, "Backups"); Directory.CreateDirectory(folder);
            file = Path.Combine(folder, $"pki_inventory_{DateTime.Now:yyyyMMdd_HHmmss_fff}.backup");
            var dump = ResolvePgDumpPath(_configuration);
            if (dump is null) return await RecordFailure("Не найден pg_dump.exe. Проверьте PostgreSqlTools:PgDumpPath, PATH или установку PostgreSQL.", ct);
            var start = new ProcessStartInfo(dump) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in new[] { "--format=custom", "--no-owner", "--no-privileges", "--host", cs.Host, "--port", cs.Port.ToString(), "--username", cs.Username, "--dbname", cs.Database, "--file", file }) start.ArgumentList.Add(arg);
            if (!string.IsNullOrEmpty(cs.Password)) start.Environment["PGPASSWORD"] = cs.Password;
            using var process = Process.Start(start);
            if (process is null) return await RecordFailure("Не удалось запустить pg_dump.", ct);
            var errorTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var error = await errorTask;
            if (process.ExitCode != 0 || !File.Exists(file) || new FileInfo(file).Length == 0)
            {
                if (File.Exists(file)) File.Delete(file);
                return await RecordFailure("Резервная копия не создана: " + error, ct);
            }
            // Резервная копия уже создана. Ошибка записи аудита не должна отменять
            // успешный backup или приводить к удалению готового файла.
            try
            {
                await using var db = await _dbFactory.CreateDbContextAsync(ct);
                db.AuditLog.Add(new AuditLogEntry
                {
                    UserId = userId,
                    Action = "BACKUP_CREATED",
                    EntityType = "Database",
                    EntityId = Path.GetFileName(file),
                    Details = userId is null
                        ? System.Text.Json.JsonSerializer.Serialize(new { detail = "Автоматическое резервное копирование" })
                        : null,
                    CreatedAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync(ct);
            }
            catch (Exception auditException)
            {
                _logger.LogWarning(auditException, "Backup succeeded, but audit log entry could not be saved");
            }
            await UpdateStateAsync(s => { s.LastAttemptAt = DateTimeOffset.Now; s.LastSuccessAt = DateTimeOffset.Now; s.LastResult = $"Успешно: {Path.GetFileName(file)}"; }, ct);
            var successMessage = $"Резервная копия создана: {Path.GetFileName(file)}";
            if (userId is null) _notifications.Publish(successMessage);
            return new(true, successMessage, Path.GetFileName(file));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Backup failed");
            if (file is not null && File.Exists(file)) try { File.Delete(file); } catch { }
            return await RecordFailure("Ошибка резервного копирования: " + ex.Message, ct);
        }
        finally { _runLock.Release(); }
    }

    public async Task<bool> TryRunScheduledAsync(CancellationToken ct)
    {
        var now = DateTime.Now;
        var state = await GetStateAsync(ct); var settings = state.Settings;
        if (!settings.Enabled || !TimeOnly.TryParse(settings.Time, out var time) || TimeOnly.FromDateTime(now) < time) return false;
        var due = settings.Frequency switch
        {
            "Daily" => true,
            "Weekly" => (int)now.DayOfWeek == settings.DayOfWeek,
            "Monthly" => now.Day == settings.DayOfMonth || (settings.DayOfMonth > DateTime.DaysInMonth(now.Year, now.Month) && now.Day == DateTime.DaysInMonth(now.Year, now.Month)),
            _ => false
        };
        var today = DateOnly.FromDateTime(now);
        // В предыдущих сборках дата отмечалась выполненной даже при ошибке.
        // Поэтому считаем день закрытым только при успешном результате; это
        // также автоматически исправляет уже сохранённое ошибочное состояние.
        var alreadySucceededForThisSchedule = state.LastScheduledDate == today &&
            state.LastSuccessfulScheduleRevision == state.ScheduleRevision;
        if (!due || alreadySucceededForThisSchedule) return false;

        // При неудачной попытке повторяем запуск через 5 минут. Раньше дата
        // помечалась выполненной даже при ошибке pg_dump, из-за чего повторов
        // до следующего дня не было.
        if (state.LastResult?.StartsWith("Ошибка:", StringComparison.OrdinalIgnoreCase) == true &&
            state.LastAttemptAt is DateTimeOffset lastAttempt &&
            DateTimeOffset.Now - lastAttempt < TimeSpan.FromMinutes(5))
            return false;

        _logger.LogInformation("Scheduled backup is due: {Frequency} at {Time} (server local time)", settings.Frequency, settings.Time);
        var result = await RunBackupAsync(null, ct);
        if (result.Success)
        {
            await UpdateStateAsync(s => { s.LastScheduledDate = today; s.LastSuccessfulScheduleRevision = s.ScheduleRevision; }, ct);
            _logger.LogInformation("Scheduled backup completed: {Message}", result.Message);
            return true;
        }
        if (result.Message != "Резервное копирование уже выполняется.")
            _logger.LogError("Scheduled backup attempt failed: {Message}", result.Message);
        return false;
    }

    private async Task<BackupRunResult> RecordFailure(string message, CancellationToken ct)
    {
        await UpdateStateAsync(s => { s.LastAttemptAt = DateTimeOffset.Now; s.LastResult = "Ошибка: " + message; }, ct);
        return new(false, message);
    }
    private async Task UpdateStateAsync(Action<BackupScheduleState> update, CancellationToken ct)
    {
        await _stateLock.WaitAsync(ct);
        try { var state = await LoadStateUnsafeAsync(ct); update(state); await SaveStateUnsafeAsync(state, ct); }
        finally { _stateLock.Release(); }
    }
    private async Task<BackupScheduleState> LoadStateUnsafeAsync(CancellationToken ct)
    {
        if (_state is not null) return _state;
        if (File.Exists(_statePath))
            try { _state = JsonSerializer.Deserialize<BackupScheduleState>(await File.ReadAllTextAsync(_statePath, ct), JsonOptions); } catch (Exception ex) { _logger.LogWarning(ex, "Cannot read backup schedule state"); }
        return _state ??= new BackupScheduleState();
    }
    private async Task SaveStateUnsafeAsync(BackupScheduleState state, CancellationToken ct)
    {
        var temp = _statePath + ".tmp"; await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(state, JsonOptions), ct); File.Move(temp, _statePath, true); _state = state;
    }
    private static BackupScheduleState Clone(BackupScheduleState s) => new() { Settings = new() { Enabled=s.Settings.Enabled, Frequency=s.Settings.Frequency, DayOfWeek=s.Settings.DayOfWeek, DayOfMonth=s.Settings.DayOfMonth, Time=s.Settings.Time }, LastAttemptAt=s.LastAttemptAt, LastSuccessAt=s.LastSuccessAt, LastResult=s.LastResult, LastScheduledDate=s.LastScheduledDate, ScheduleRevision=s.ScheduleRevision, LastSuccessfulScheduleRevision=s.LastSuccessfulScheduleRevision };
    private static string? ResolvePgDumpPath(IConfiguration configuration)
    {
        var configured = configuration["PostgreSqlTools:PgDumpPath"];
        if (!string.IsNullOrWhiteSpace(configured)) { var p=Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"')); if(File.Exists(p))return Path.GetFullPath(p); if(Directory.Exists(p)){var e=Path.Combine(p,OperatingSystem.IsWindows()?"pg_dump.exe":"pg_dump");if(File.Exists(e))return e;} }
        var name=OperatingSystem.IsWindows()?"pg_dump.exe":"pg_dump";
        foreach(var dir in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){var p=Path.Combine(dir.Trim('"'),name);if(File.Exists(p))return p;}
        if(OperatingSystem.IsWindows()) foreach(var root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase)){var pg=Path.Combine(root,"PostgreSQL");if(!Directory.Exists(pg))continue;foreach(var v in Directory.GetDirectories(pg).OrderByDescending(x=>Version.TryParse(Path.GetFileName(x),out var ver)?ver:new Version(0,0))){var p=Path.Combine(v,"bin",name);if(File.Exists(p))return p;}}
        return null;
    }
}

public sealed class BackupScheduler : BackgroundService
{
    private readonly BackupManager _manager;
    private readonly ILogger<BackupScheduler> _logger;
    public BackupScheduler(BackupManager manager, ILogger<BackupScheduler> logger) { _manager=manager; _logger=logger; }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Backup scheduler started. Schedule checks run every 30 seconds using server local time.");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await _manager.TryRunScheduledAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Scheduled backup check failed"); }
            try { await timer.WaitForNextTickAsync(stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}


/// <summary>Мгновенные уведомления активным административным Blazor-сессиям.</summary>
public sealed class AutomaticBackupNotifications
{
    public event Action<string>? BackupCompleted;

    public void Publish(string message)
    {
        var handlers = BackupCompleted;
        if (handlers is null) return;
        foreach (Action<string> handler in handlers.GetInvocationList())
        {
            try { handler(message); }
            catch { /* Ошибка отключённого клиентского контура не влияет на созданную копию. */ }
        }
    }
}
