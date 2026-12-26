using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;

namespace PKI.Inventory.Web.Services.Documents;

public sealed record DocumentTemplateInfo(string Id, string Name, string FileName);

/// <summary>Server-side DOCX template library. Template metadata is kept in filenames; no DB changes.</summary>
public sealed class DocumentTemplateLibraryService(IWebHostEnvironment environment)
{
    private string LibraryDirectory => Path.Combine(environment.ContentRootPath, "App_Data", "DocumentTemplates");
    private string LegacySeedPath => Path.Combine(environment.ContentRootPath, "Documents", "Templates", "Universal_Passport_PVM.docx");

    public Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(LibraryDirectory);
        if (!Directory.EnumerateFiles(LibraryDirectory, "*.docx", SearchOption.TopDirectoryOnly).Any() && File.Exists(LegacySeedPath))
        {
            var seedName = "Паспорт ПЭВМ КОРВЕТ.docx";
            File.Copy(LegacySeedPath, Path.Combine(LibraryDirectory, seedName), overwrite: false);
        }
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<DocumentTemplateInfo>> GetTemplatesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        return Directory.EnumerateFiles(LibraryDirectory, "*.docx", SearchOption.TopDirectoryOnly)
            .Select(path => new DocumentTemplateInfo(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path), Path.GetFileName(path)))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<string> GetPathAsync(string templateId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var fileName = ValidateId(templateId);
        var path = Path.Combine(LibraryDirectory, fileName);
        if (!File.Exists(path)) throw new FileNotFoundException("Выбранный шаблон не найден в библиотеке.", path);
        return path;
    }

    public async Task AddOrReplaceAsync(string displayName, Stream content, bool replace, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var name = SafeName(displayName);
        var path = Path.Combine(LibraryDirectory, name + ".docx");
        if (File.Exists(path) && !replace) throw new InvalidOperationException("Шаблон с таким названием уже существует. Для замены выберите соответствующую операцию.");
        var temporaryPath = Path.Combine(LibraryDirectory, ".upload_" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await content.CopyToAsync(output, cancellationToken);
            using (WordprocessingDocument.Open(temporaryPath, false)) { }
            if (File.Exists(path) && !replace) throw new InvalidOperationException("Шаблон с таким названием уже существует.");
            File.Move(temporaryPath, path, overwrite: replace);
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
            throw;
        }
    }

    public async Task RenameAsync(string templateId, string newName, CancellationToken cancellationToken = default)
    {
        var source = await GetPathAsync(templateId, cancellationToken);
        var destination = Path.Combine(LibraryDirectory, SafeName(newName) + ".docx");
        if (File.Exists(destination)) throw new InvalidOperationException("Шаблон с таким названием уже существует.");
        File.Move(source, destination);
    }

    public async Task DeleteAsync(string templateId, CancellationToken cancellationToken = default)
    {
        var path = await GetPathAsync(templateId, cancellationToken);
        File.Delete(path);
    }

    private static string ValidateId(string id)
    {
        var name = Path.GetFileName(id ?? "");
        if (!name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || name != id || name.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException("Некорректный идентификатор шаблона.");
        return name;
    }

    private static string SafeName(string value)
    {
        var name = Regex.Replace((value ?? "").Trim(), @"[<>:""/\\|?*\x00-\x1F]", "_").Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Укажите название шаблона.");
        if (name.Length > 100) name = name[..100].Trim();
        return name;
    }
}
