using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace PKI.Inventory.Web.Services.Printing;

public sealed class PrintQueueService(IWebHostEnvironment environment, IConfiguration configuration,
    ILogger<PrintQueueService> logger) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _signal = new(0);
    private string QueueDirectory => Path.Combine(environment.ContentRootPath, "App_Data", "PrintQueue");
    private string QueuePath => Path.Combine(QueueDirectory, "queue.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<IReadOnlyList<PrintJob>> GetJobsAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await ReadAsync(ct); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<string>> GetInstalledPrintersAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return [];
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("Get-Printer | Select-Object -ExpandProperty Name");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось получить список принтеров Windows.");
        var outputTask = process.StandardOutput.ReadToEndAsync(ct);
        var errorTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidOperationException((await errorTask).Trim());
        return (await outputTask).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
    }

    public async Task EnqueueAsync(IEnumerable<(string Path, string Name, PrintMode Mode)> documents,
        string printer, string pages, int copies, string? requestedBy, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(printer)) throw new InvalidOperationException("Администратор не настроил принтер.");
        if (copies is < 1 or > 99) throw new InvalidOperationException("Количество копий должно быть от 1 до 99.");
        var list = documents.ToArray();
        if (list.Length == 0) throw new InvalidOperationException("Выберите документы для печати.");
        foreach (var item in list) if (!File.Exists(item.Path)) throw new FileNotFoundException("Документ не найден: " + item.Name, item.Path);
        await _gate.WaitAsync(ct);
        try
        {
            var jobs = (await ReadAsync(ct)).ToList();
            foreach (var item in list)
                jobs.Add(new PrintJob(Guid.NewGuid(), item.Name, item.Path, printer, item.Mode, pages.Trim(), copies,
                    PrintJobStatus.Queued, null, DateTime.Now, RequestedBy: requestedBy));
            await WriteAsync(jobs, ct);
        }
        finally { _gate.Release(); }
        _signal.Release();
    }

    public async Task CancelAsync(Guid id, CancellationToken ct = default) => await UpdateAsync(id,
        x => x.Status == PrintJobStatus.Queued ? x with { Status = PrintJobStatus.Cancelled, CompletedAt = DateTime.Now } : x, ct);

    public async Task RetryAsync(Guid id, CancellationToken ct = default)
    {
        await UpdateAsync(id, x => x.Status == PrintJobStatus.Error ? x with { Status = PrintJobStatus.Queued, Error = null, StartedAt = null, CompletedAt = null } : x, ct);
        _signal.Release();
    }

    private async Task UpdateAsync(Guid id, Func<PrintJob, PrintJob> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { var jobs = (await ReadAsync(ct)).Select(x => x.Id == id ? update(x) : x).ToList(); await WriteAsync(jobs, ct); }
        finally { _gate.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Directory.CreateDirectory(QueueDirectory);
        await _gate.WaitAsync(stoppingToken);
        try
        {
            var recovered = (await ReadAsync(stoppingToken)).Select(x => x.Status == PrintJobStatus.Printing
                ? x with { Status = PrintJobStatus.Error, Error = "Приложение было перезапущено во время печати. Проверьте принтер и повторите задание.", CompletedAt = DateTime.Now }
                : x).ToList();
            await WriteAsync(recovered, stoppingToken);
        }
        finally { _gate.Release(); }
        while (!stoppingToken.IsCancellationRequested)
        {
            PrintJob? job = null;
            await _gate.WaitAsync(stoppingToken);
            try
            {
                var jobs = (await ReadAsync(stoppingToken)).ToList();
                var index = jobs.FindIndex(x => x.Status == PrintJobStatus.Queued);
                if (index >= 0) { job = jobs[index] with { Status = PrintJobStatus.Printing, StartedAt = DateTime.Now }; jobs[index] = job; await WriteAsync(jobs, stoppingToken); }
            }
            finally { _gate.Release(); }
            if (job is null) { await _signal.WaitAsync(TimeSpan.FromSeconds(3), stoppingToken); continue; }
            try
            {
                await PrintWithLibreOfficeAsync(job, stoppingToken);
                await UpdateAsync(job.Id, x => x with { Status = PrintJobStatus.SentToPrinter, CompletedAt = DateTime.Now }, stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Print job {JobId} failed", job.Id);
                await UpdateAsync(job.Id, x => x with { Status = PrintJobStatus.Error, Error = ex.GetBaseException().Message, CompletedAt = DateTime.Now }, stoppingToken);
            }
        }
    }

    private async Task PrintWithLibreOfficeAsync(PrintJob job, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Печать через установленный принтер поддерживается на Windows 10/11.");
        var configured = configuration["DocumentExport:LibreOfficePath"];
        var programDir = Path.GetDirectoryName(configured ?? "") ?? @"C:\Program Files\LibreOffice\program";
        if (string.IsNullOrWhiteSpace(configured)) configured = Path.Combine(programDir, "soffice.exe");
        var python = Path.Combine(programDir, "python.exe");
        if (!File.Exists(configured)) throw new FileNotFoundException("Не найден LibreOffice: " + configured);
        if (!File.Exists(python)) throw new FileNotFoundException("Встроенный Python LibreOffice не найден: " + python);
        var port = ReservePort();
        var profile = Path.Combine(Path.GetTempPath(), "PKIInventoryLO", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(profile);
        var script = Path.Combine(Path.GetTempPath(), "pki_print_diag_" + Guid.NewGuid().ToString("N") + ".py");
        var trace = script + ".log";
        var consoleLauncher = Path.Combine(programDir, "soffice.com");
        var launcher = File.Exists(consoleLauncher) ? consoleLauncher : configured;
        var sofficeArgs = new ProcessStartInfo(launcher) { UseShellExecute = false, CreateNoWindow = true };
        sofficeArgs.ArgumentList.Add("--headless"); sofficeArgs.ArgumentList.Add("--norestore"); sofficeArgs.ArgumentList.Add("--nodefault"); sofficeArgs.ArgumentList.Add("--nofirststartwizard");
        sofficeArgs.ArgumentList.Add("-env:UserInstallation=" + new Uri(profile + Path.DirectorySeparatorChar).AbsoluteUri);
        sofficeArgs.ArgumentList.Add($"--accept=socket,host=127.0.0.1,port={port};urp;StarOffice.ServiceManager");
        using var office = Process.Start(sofficeArgs) ?? throw new InvalidOperationException("Не удалось запустить LibreOffice для печати.");
        var succeeded = false;
        try
        {
            var scriptText = BuildUnoScript(job, port, trace);
            await File.WriteAllTextAsync(script, scriptText, new UTF8Encoding(false), ct);
            var start = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("-u");
            start.ArgumentList.Add(script);
            start.Environment["PYTHONUNBUFFERED"] = "1";
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить Python LibreOffice.");
            var stdout = process.StandardOutput.ReadToEndAsync(ct); var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var output = await stdout; var error = await stderr;
            if (process.ExitCode != 0)
            {
                var traceText = File.Exists(trace) ? await File.ReadAllTextAsync(trace, ct) : "Файл трассировки не создан.";
                throw new InvalidOperationException($"Встроенный Python LibreOffice завершился с кодом {process.ExitCode}.\nSTDERR: {error}\nSTDOUT: {output}\nUNO TRACE: {traceText}\nДиагностический скрипт сохранён: {script}\nПрофиль LibreOffice сохранён: {profile}");
            }
            succeeded = true;
        }
        finally
        {
            try { if (!office.HasExited) office.Kill(true); } catch { }
            if (succeeded)
            {
                try { File.Delete(script); } catch { }
                try { File.Delete(trace); } catch { }
                try { Directory.Delete(profile, true); } catch { }
            }
            else
            {
                logger.LogWarning("UNO diagnostic artifacts preserved. Script: {Script}; trace: {Trace}; profile: {Profile}", script, trace, profile);
            }
        }
    }

    private static string BuildUnoScript(PrintJob job, int port, string tracePath)
    {
        // Serialize values as Python string literals. Do not double-escape paths inside
        // Python raw strings: pyuno.systemPathToFileUrl expects normal Windows separators.
        var pathLiteral = JsonSerializer.Serialize(job.DocumentPath);
        var printerLiteral = JsonSerializer.Serialize(job.PrinterName);
        var pagesLiteral = JsonSerializer.Serialize(job.PageSelection);
        var traceLiteral = JsonSerializer.Serialize(tracePath);
        var mode = job.Mode.ToString();
        return $$"""
import sys, time, uno, traceback
from com.sun.star.beans import PropertyValue
TRACE = {{traceLiteral}}
def stage(name):
    line = 'STAGE: ' + name
    print(line, flush=True)
    with open(TRACE, 'a', encoding='utf-8') as f:
        f.write(line + '\n'); f.flush()
def prop(name, value):
    p = PropertyValue(); p.Name = name; p.Value = value; return p
stage('PYTHON_STARTED')
try:
    stage('UNO_IMPORT_OK')
    local_ctx = uno.getComponentContext()
    stage('LOCAL_CONTEXT_OK')
    resolver = local_ctx.ServiceManager.createInstanceWithContext('com.sun.star.bridge.UnoUrlResolver', local_ctx)
    stage('RESOLVER_CREATED')
    ctx = None
    for attempt in range(40):
        try:
            ctx = resolver.resolve('uno:socket,host=127.0.0.1,port={{port}};urp;StarOffice.ComponentContext')
            stage('REMOTE_CONTEXT_CONNECTED')
            break
        except Exception:
            time.sleep(0.25)
    if ctx is None: raise RuntimeError('Не удалось подключиться к LibreOffice UNO.')
    smgr = ctx.ServiceManager
    desktop = smgr.createInstanceWithContext('com.sun.star.frame.Desktop', ctx)
    stage('DESKTOP_CREATED')
    stage('DOCUMENT_URL_BEGIN')
    url = uno.systemPathToFileUrl({{pathLiteral}})
    stage('DOCUMENT_URL_CREATED')
    doc = desktop.loadComponentFromURL(url, '_blank', 0, (prop('Hidden', True), prop('ReadOnly', True), prop('UpdateDocMode', 3)))
    if doc is None: raise RuntimeError('LibreOffice не открыл документ.')
    stage('DOCX_OPENED')
    try:
        stage('SET_PRINTER_BEGIN')
        doc.setPrinter((prop('Name', {{printerLiteral}}),))
        stage('SET_PRINTER_OK')

        # DuplexMode is a PrintOptions property and must be passed to doc.print(),
        # not to XPrintable.setPrinter().
        opts = [prop('Wait', True), prop('CopyCount', {{job.Copies}}), prop('PrinterName', {{printerLiteral}})]
        if '{{mode}}' == 'DuplexA4':
            opts.append(prop('DuplexMode', 2))  # duplex, long edge
        elif '{{mode}}' == 'BookletA4':
            # Writer uses PrintProspect for booklet imposition. IsPrintBooklet*
            # belongs to Draw/Impress and is not exposed by Writer documents.
            settings = doc.createInstance('com.sun.star.text.DocumentSettings')
            info = settings.getPropertySetInfo()
            available = {p.Name for p in info.getProperties()}
            if 'PrintProspect' not in available:
                raise RuntimeError('LibreOffice Writer settings do not expose PrintProspect')
            settings.setPropertyValue('PrintProspect', True)
            stage('BOOKLET_PROSPECT_SETTINGS_OK')
            opts.append(prop('DuplexMode', 3))  # duplex, short edge
        if {{pagesLiteral}}.strip(): opts.append(prop('Pages', {{pagesLiteral}}))
        stage('PRINT_BEGIN')
        doc.print(tuple(opts))
        stage('PRINT_RETURNED')
    finally:
        stage('DOC_CLOSE_BEGIN')
        doc.close(True)
        stage('DOC_CLOSE_OK')
except BaseException:
    stage('PYTHON_EXCEPTION_BEGIN')
    traceback.print_exc()
    raise
finally:
    stage('PYTHON_FINISHED')
""";
    }

    private static int ReservePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    private async Task<List<PrintJob>> ReadAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(QueueDirectory);
        if (!File.Exists(QueuePath)) return [];
        await using var stream = File.OpenRead(QueuePath);
        return await JsonSerializer.DeserializeAsync<List<PrintJob>>(stream, JsonOptions, ct) ?? [];
    }
    private async Task WriteAsync(List<PrintJob> jobs, CancellationToken ct)
    {
        Directory.CreateDirectory(QueueDirectory); var temp = QueuePath + ".tmp";
        await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) await JsonSerializer.SerializeAsync(stream, jobs, JsonOptions, ct);
        File.Move(temp, QueuePath, true);
    }
}
