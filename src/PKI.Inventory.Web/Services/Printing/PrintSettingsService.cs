using System.Text.Json;

namespace PKI.Inventory.Web.Services.Printing;

public sealed class PrintSettingsService(IWebHostEnvironment environment)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string DirectoryPath => Path.Combine(environment.ContentRootPath, "App_Data", "Printing");
    private string SettingsPath => Path.Combine(DirectoryPath, "settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<PrintSettings> GetAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            if (!File.Exists(SettingsPath)) return PrintSettings.Empty;
            await using var stream = File.OpenRead(SettingsPath);
            return await JsonSerializer.DeserializeAsync<PrintSettings>(stream, JsonOptions, ct) ?? PrintSettings.Empty;
        }
        finally { _gate.Release(); }
    }

    public async Task SavePrinterAsync(string printerName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(printerName)) throw new InvalidOperationException("Выберите установленный принтер.");
        var current = await GetAsync(ct);
        await SaveAsync(current with { PrinterName = printerName.Trim() }, ct);
    }

    public async Task SaveTemplateModeAsync(string templateId, PrintMode? mode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(templateId) || Path.GetFileName(templateId) != templateId)
            throw new InvalidOperationException("Некорректный шаблон.");
        var current = await GetAsync(ct);
        var modes = current.TemplateModes.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        modes[templateId] = mode;
        await SaveAsync(current with { TemplateModes = modes }, ct);
    }

    private async Task SaveAsync(PrintSettings settings, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var temp = SettingsPath + ".tmp";
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct);
            File.Move(temp, SettingsPath, true);
        }
        finally { _gate.Release(); }
    }
}
