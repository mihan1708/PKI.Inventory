using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PKI.Inventory.Web.Services.Printing;
using Microsoft.EntityFrameworkCore;
using PKI.Inventory.Web.Data;

namespace PKI.Inventory.Web.Services.Documents;

public sealed record DocumentCandidate(Guid Id, Guid ProjectId, string ProjectName, string Designation, string TypeName, string ModelName, string SerialNumber, bool IsFinishedProduct);
public sealed record DocumentProject(Guid Id, string Name);
public sealed record DocumentType(Guid Id, string Name);
public sealed record DocumentTemplateMatch(string Designation, string TypeName, string ProjectName, Guid ItemId, IReadOnlyList<DocumentTemplateInfo> Templates);
public sealed record GeneratedDocument(byte[] Content, string FileName, string ContentType, string StorageDirectory, int GeneratedCount = 0, IReadOnlyList<string>? Errors = null);

public sealed class DocumentGenerationService(
    IDbContextFactory<PkiDbContext> dbFactory,
    IWebHostEnvironment environment,
    IConfiguration configuration,
    DocumentTemplateLibraryService templateLibrary,
    UniversalDocumentRenderer renderer)
{
    private const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string PdfContentType = "application/pdf";

    public async Task<List<DocumentProject>> GetProjectsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Projects.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new DocumentProject(x.Id, x.Name)).ToListAsync(cancellationToken);
    }

    public async Task<List<DocumentType>> GetTypesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.PkiTypes.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new DocumentType(x.Id, x.Name)).ToListAsync(cancellationToken);
    }

    public async Task<List<DocumentCandidate>> GetCandidatesAsync(Guid? projectId, Guid? typeId, string finishedFilter,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = from item in db.Items.AsNoTracking()
                    join project in db.Projects.AsNoTracking() on item.ProjectId equals project.Id
                    join model in db.ProductModels.AsNoTracking() on item.ProductModelId equals model.Id
                    join type in db.PkiTypes.AsNoTracking() on model.PkiTypeId equals type.Id
                    select new
                    {
                        item.Id, ProjectId = project.Id, ProjectName = project.Name, item.Designation,
                        TypeId = type.Id, TypeName = type.Name, ModelName = model.Name, item.SerialNumber,
                        IsFinishedProduct = db.FinishedProducts.Any(fp => fp.ItemId == item.Id)
                    };
        if (projectId.HasValue) query = query.Where(x => x.ProjectId == projectId.Value);
        if (typeId.HasValue) query = query.Where(x => x.TypeId == typeId.Value);
        if (finishedFilter == "finished") query = query.Where(x => x.IsFinishedProduct);
        if (finishedFilter == "unfinished") query = query.Where(x => !x.IsFinishedProduct);
        var rows = await query.OrderBy(x => x.ProjectName).ThenBy(x => x.SerialNumber).ToListAsync(cancellationToken);
        return rows.Select(x => new DocumentCandidate(x.Id, x.ProjectId, x.ProjectName, x.Designation,
            x.TypeName, x.ModelName, x.SerialNumber, x.IsFinishedProduct)).ToList();
    }

    public async Task<List<DocumentCandidate>> ExpandSelectedTreeAsync(IReadOnlyCollection<Guid> roots,
        CancellationToken cancellationToken = default)
    {
        if (roots.Count == 0) return [];
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var all = new Dictionary<Guid, DocumentCandidate>();
        var queue = new Queue<Guid>(roots.Distinct());
        var visited = new HashSet<Guid>();
        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = queue.Where(visited.Add).Take(500).ToArray();
            if (batch.Length == 0) break;
            var rows = await (from item in db.Items.AsNoTracking()
                              join project in db.Projects.AsNoTracking() on item.ProjectId equals project.Id
                              join model in db.ProductModels.AsNoTracking() on item.ProductModelId equals model.Id
                              join type in db.PkiTypes.AsNoTracking() on model.PkiTypeId equals type.Id
                              where batch.Contains(item.Id)
                              select new DocumentCandidate(item.Id, project.Id, project.Name, item.Designation,
                                  type.Name, model.Name, item.SerialNumber,
                                  db.FinishedProducts.Any(fp => fp.ItemId == item.Id))).ToListAsync(cancellationToken);
            foreach (var row in rows) all.TryAdd(row.Id, row);
            var childIds = await db.CompositionPositions.AsNoTracking()
                .Where(x => batch.Contains(x.ParentItemId) && x.ChildItemId.HasValue)
                .Select(x => x.ChildItemId!.Value).Distinct().ToListAsync(cancellationToken);
            foreach (var childId in childIds) if (!visited.Contains(childId)) queue.Enqueue(childId);
        }
        return all.Values.OrderBy(x => x.ProjectName).ThenBy(x => x.SerialNumber).ToList();
    }

    public async Task<List<DocumentTemplateMatch>> MatchTemplatesAsync(IReadOnlyCollection<DocumentCandidate> items,
        CancellationToken cancellationToken = default)
    {
        var templates = await templateLibrary.GetTemplatesAsync(cancellationToken);
        return items.Where(x => !string.IsNullOrWhiteSpace(x.Designation))
            .Select(x =>
            {
                var baseDesignation = NormalizeDesignation(x.Designation);
                return new DocumentTemplateMatch(baseDesignation, x.TypeName, x.ProjectName, x.Id,
                    templates.Where(t => t.FileName.Contains(baseDesignation, StringComparison.OrdinalIgnoreCase)).ToArray());
            })
            .ToList();
    }

    public Task<GeneratedDocument> GenerateUniversalAsync(IReadOnlyCollection<Guid> itemIds,
        IReadOnlyDictionary<string, string> templateByDesignation, string format,
        CancellationToken cancellationToken = default)
        => GenerateUniversalAsync(itemIds, templateByDesignation, new[] { format }, cancellationToken);

    public async Task<GeneratedDocument> GenerateUniversalAsync(IReadOnlyCollection<Guid> itemIds,
        IReadOnlyDictionary<string, string> templateByDesignation, IReadOnlyCollection<string> formats,
        CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0) throw new InvalidOperationException("Нет изделий, готовых к формированию.");
        var normalizedFormats = formats.Select(x => x.Equals("PDF", StringComparison.OrdinalIgnoreCase) ? "PDF" : "DOCX")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (normalizedFormats.Length == 0) throw new InvalidOperationException("Выберите хотя бы один формат документов.");
        var uniqueIds = itemIds.Distinct().ToArray();
        var metadata = await GetOutputMetadataAsync(uniqueIds, cancellationToken);
        var generated = new List<(string ProjectName, string FileName, byte[] Bytes, string TemplateId)>();
        var errors = new List<string>();
        foreach (var id in uniqueIds)
        {
            var item = metadata.SingleOrDefault(x => x.Id == id);
            if (item is null) { errors.Add($"Изделие {id}: не найдено."); continue; }
            try
            {
                var designation = await GetDesignationAsync(id, cancellationToken);
                var baseDesignation = NormalizeDesignation(designation);
                if (string.IsNullOrWhiteSpace(baseDesignation) || !templateByDesignation.TryGetValue(baseDesignation, out var templateId)) continue;
                var templatePath = await templateLibrary.GetPathAsync(templateId, cancellationToken);
                var docx = await renderer.RenderAsync(id, templatePath, cancellationToken);
                var baseName = SafeFilePart(item.SerialNumber);
                foreach (var format in normalizedFormats)
                {
                    try
                    {
                        var bytes = format == "PDF" ? await ConvertToPdfAsync(docx, baseName, cancellationToken) : docx;
                        generated.Add((item.ProjectName, baseName + (format == "PDF" ? ".pdf" : ".docx"), bytes, templateId));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { errors.Add($"{item.ProjectName} / {item.SerialNumber} ({format}): {ex.GetBaseException().Message}"); }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add($"{item.ProjectName} / {item.SerialNumber}: {ex.GetBaseException().Message}"); }
        }
        if (generated.Count == 0) throw new InvalidOperationException("Не сформировано ни одного документа. " + string.Join("; ", errors));
        var duplicateNames = generated.GroupBy(x => (SafeFilePart(x.ProjectName), x.FileName)).Any(g => g.Count() > 1);
        if (duplicateNames) throw new InvalidOperationException("В наборе есть одинаковые серийные номера в одном проекте и формате.");
        var rootDirectory = GetOutputDirectory(); Directory.CreateDirectory(rootDirectory);
        foreach (var file in generated)
        {
            var directory = Path.Combine(rootDirectory, SafeFilePart(file.ProjectName));
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, file.FileName), file.Bytes, cancellationToken);
            await SavePrintMetadataAsync(directory, file.FileName, file.TemplateId, cancellationToken);
        }
        if (generated.Count == 1)
        {
            var one = generated[0];
            var isPdf = one.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
            return new GeneratedDocument(one.Bytes, one.FileName, isPdf ? PdfContentType : DocxContentType,
                Path.Combine(GetDisplayOutputDirectory(), SafeFilePart(one.ProjectName)), 1, errors);
        }
        await using var archive = new MemoryStream();
        var projectNames = generated.Select(x => x.ProjectName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true, Encoding.UTF8))
            foreach (var file in generated)
            {
                var entryName = projectNames.Length == 1 ? file.FileName : SafeFilePart(file.ProjectName) + "/" + file.FileName;
                var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                await using var stream = entry.Open(); await stream.WriteAsync(file.Bytes, cancellationToken);
            }
        var zipBytes = archive.ToArray();
        var zipName = projectNames.Length == 1 ? SafeFilePart(projectNames[0]) + ".zip" : "Все проекты.zip";
        return new GeneratedDocument(zipBytes, zipName, "application/zip", GetDisplayOutputDirectory(), generated.Count, errors);
    }

    public async Task<GeneratedDocument> DownloadProjectFilesAsync(Guid projectId, IReadOnlyCollection<string> fileNames,
        CancellationToken cancellationToken = default)
    {
        if (fileNames.Count == 0) throw new InvalidOperationException("Выберите документы для скачивания.");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(x => x.Id == projectId).Select(x => x.Name).SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Проект не найден.");
        var directory = Path.Combine(GetOutputDirectory(), SafeFilePart(project));
        await using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            foreach (var raw in fileNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(raw);
                if (name != raw || name.Contains("..", StringComparison.Ordinal)) continue;
                var path = Path.Combine(directory, name);
                if (!File.Exists(path)) continue;
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                await using var input = File.OpenRead(path); await using var output = entry.Open();
                await input.CopyToAsync(output, cancellationToken);
            }
        }
        if (archive.Length == 0) throw new InvalidOperationException("Выбранные файлы не найдены на сервере.");
        return new GeneratedDocument(archive.ToArray(), SafeFilePart(project) + ".zip", "application/zip", GetDisplayOutputDirectory());
    }

    public async Task<List<string>> GetProjectFilesAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(x => x.Id == projectId).Select(x => x.Name).SingleOrDefaultAsync(cancellationToken);
        if (project is null) return [];
        var directory = Path.Combine(GetOutputDirectory(), SafeFilePart(project));
        return Directory.Exists(directory) ? Directory.EnumerateFiles(directory).Where(x => !Path.GetFileName(x).StartsWith(".", StringComparison.Ordinal)).Select(Path.GetFileName).Where(x => x is not null).Cast<string>().OrderBy(x => x).ToList() : [];
    }


    public async Task<string> GetStoredDocumentPathAsync(Guid projectId, string fileName, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(x => x.Id == projectId).Select(x => x.Name).SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Проект не найден.");
        var name = Path.GetFileName(fileName);
        if (name != fileName || name.Contains("..", StringComparison.Ordinal)) throw new InvalidOperationException("Некорректное имя документа.");
        var path = Path.Combine(GetOutputDirectory(), SafeFilePart(project), name);
        if (!File.Exists(path)) throw new FileNotFoundException("Документ не найден.", path);
        return path;
    }

    public async Task<List<PrintDocumentInfo>> GetPrintableDocumentsAsync(Guid projectId, IReadOnlyCollection<string> fileNames,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(x => x.Id == projectId).Select(x => x.Name).SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Проект не найден.");
        var directory = Path.Combine(GetOutputDirectory(), SafeFilePart(project));
        var metadataPath = Path.Combine(directory, ".printmeta.json");
        Dictionary<string, string> metadata = new(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(metadataPath))
        {
            await using var stream = File.OpenRead(metadataPath);
            metadata = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(stream, cancellationToken: cancellationToken)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        var result = new List<PrintDocumentInfo>();
        foreach (var raw in fileNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(raw);
            if (name != raw || name.Contains("..", StringComparison.Ordinal)) continue;
            var path = Path.Combine(directory, name);
            if (!File.Exists(path)) continue;
            if (!metadata.TryGetValue(name, out var templateId) || string.IsNullOrWhiteSpace(templateId))
                throw new InvalidOperationException($"Для документа «{name}» нет сведений о шаблоне. Он был сформирован до установки поддержки печати; сформируйте его заново.");
            result.Add(new PrintDocumentInfo(name, templateId, name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)));
        }
        if (result.Count == 0) throw new InvalidOperationException("Выбранные файлы не найдены.");
        return result;
    }

    private static async Task SavePrintMetadataAsync(string directory, string fileName, string templateId, CancellationToken ct)
    {
        var path = Path.Combine(directory, ".printmeta.json");
        Dictionary<string, string> metadata = new(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(path))
        {
            await using var input = File.OpenRead(path);
            metadata = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(input, cancellationToken: ct)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        metadata[fileName] = templateId;
        var temp = path + ".tmp";
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            await JsonSerializer.SerializeAsync(output, metadata, new JsonSerializerOptions { WriteIndented = true }, ct);
        File.Move(temp, path, true);
    }

    // Исполнения с одним или несколькими числовыми суффиксами используют паспорт базового обозначения.
    public static string NormalizeDesignation(string? designation)
    {
        var value = designation?.Trim() ?? "";
        return Regex.Replace(value, @"(?:-[0-9]+)+$", "", RegexOptions.CultureInvariant);
    }

    private async Task<string> GetDesignationAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Items.AsNoTracking().Where(x => x.Id == id).Select(x => x.Designation).SingleOrDefaultAsync(cancellationToken) ?? "";
    }

    public async Task<GeneratedDocument> GenerateAsync(IReadOnlyCollection<Guid> itemIds, string format,
        string templateId, CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0) throw new InvalidOperationException("Выберите хотя бы одно изделие.");
        var normalizedFormat = format.Equals("PDF", StringComparison.OrdinalIgnoreCase) ? "PDF" : "DOCX";
        var templatePath = await templateLibrary.GetPathAsync(templateId, cancellationToken);
        var uniqueIds = itemIds.Distinct().ToArray();
        var metadata = await GetOutputMetadataAsync(uniqueIds, cancellationToken);
        if (metadata.Count != uniqueIds.Length)
            throw new InvalidOperationException("Одно или несколько выбранных изделий не найдены.");

        var generated = new List<(string ProjectName, string FileName, byte[] Bytes, string TemplateId)>();
        foreach (var id in uniqueIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = metadata.Single(x => x.Id == id);
            var docx = await renderer.RenderAsync(id, templatePath, cancellationToken);
            var baseName = SafeFilePart(item.SerialNumber);
            var bytes = normalizedFormat == "PDF"
                ? await ConvertToPdfAsync(docx, baseName, cancellationToken)
                : docx;
            generated.Add((item.ProjectName, baseName + (normalizedFormat == "PDF" ? ".pdf" : ".docx"), bytes, templateId));
        }

        var duplicateArchiveNames = generated.GroupBy(x => (SafeFilePart(x.ProjectName), x.FileName),
            EqualityComparer<(string, string)>.Default).Where(g => g.Count() > 1).ToArray();
        if (duplicateArchiveNames.Length > 0)
            throw new InvalidOperationException("В выбранном наборе есть изделия с одинаковым серийным номером в одном проекте. Их нельзя положить в один архив под одинаковыми именами файлов.");

        var rootDirectory = GetOutputDirectory();
        Directory.CreateDirectory(rootDirectory);
        foreach (var file in generated)
        {
            var projectDirectory = Path.Combine(rootDirectory, SafeFilePart(file.ProjectName));
            Directory.CreateDirectory(projectDirectory);
            await File.WriteAllBytesAsync(Path.Combine(projectDirectory, file.FileName), file.Bytes, cancellationToken);
            await SavePrintMetadataAsync(projectDirectory, file.FileName, file.TemplateId, cancellationToken);
        }

        if (generated.Count == 1)
        {
            var single = generated[0];
            return new GeneratedDocument(single.Bytes, single.FileName,
                normalizedFormat == "PDF" ? PdfContentType : DocxContentType,
                Path.Combine(GetDisplayOutputDirectory(), SafeFilePart(single.ProjectName)));
        }

        await using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            foreach (var file in generated)
            {
                var entryName = SafeFilePart(file.ProjectName) + "/" + file.FileName;
                var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(file.Bytes, cancellationToken);
            }
        }
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var zipName = $"Документы_{stamp}.zip";
        var zipBytes = archive.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(rootDirectory, zipName), zipBytes, cancellationToken);
        return new GeneratedDocument(zipBytes, zipName, "application/zip", GetDisplayOutputDirectory());
    }

    private async Task<List<OutputMetadata>> GetOutputMetadataAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await (from item in db.Items.AsNoTracking()
                      join project in db.Projects.AsNoTracking() on item.ProjectId equals project.Id
                      where ids.Contains(item.Id)
                      select new OutputMetadata(item.Id, project.Name, item.SerialNumber)).ToListAsync(cancellationToken);
    }

    private string GetOutputDirectory()
    {
        var configured = configuration["DocumentExport:OutputDirectory"];
        if (string.IsNullOrWhiteSpace(configured))
            return Path.Combine(environment.ContentRootPath, "App_Data", "GeneratedDocuments");
        return Path.IsPathFullyQualified(configured)
            ? Path.GetFullPath(configured)
            : Path.GetFullPath(Path.Combine(environment.ContentRootPath, configured));
    }

    private string GetDisplayOutputDirectory()
    {
        var configured = configuration["DocumentExport:OutputDirectory"];
        return string.IsNullOrWhiteSpace(configured) ? Path.Combine("App_Data", "GeneratedDocuments") : configured;
    }

    private async Task<byte[]> ConvertToPdfAsync(byte[] docxBytes, string baseName, CancellationToken cancellationToken)
    {
        var configured = configuration["DocumentExport:LibreOfficePath"];
        var executable = !string.IsNullOrWhiteSpace(configured) ? configured : OperatingSystem.IsWindows()
            ? @"C:\Program Files\LibreOffice\program\soffice.exe" : "soffice";
        if (Path.IsPathFullyQualified(executable) && !File.Exists(executable))
            throw new InvalidOperationException($"LibreOffice не найден по пути: {executable}. Установите LibreOffice или задайте DocumentExport:LibreOfficePath в appsettings.json.");
        var temp = Path.Combine(Path.GetTempPath(), "PKI.Inventory.Documents", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var docxPath = Path.Combine(temp, baseName + ".docx");
            await File.WriteAllBytesAsync(docxPath, docxBytes, cancellationToken);
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = temp, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            start.ArgumentList.Add("--headless");
            start.ArgumentList.Add("--convert-to");
            start.ArgumentList.Add("pdf");
            start.ArgumentList.Add("--outdir");
            start.ArgumentList.Add(temp);
            start.ArgumentList.Add(docxPath);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить LibreOffice.");
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var output = await stdout;
            var error = await stderr;
            var pdfPath = Path.Combine(temp, baseName + ".pdf");
            if (process.ExitCode != 0 || !File.Exists(pdfPath))
                throw new InvalidOperationException("LibreOffice не смог преобразовать DOCX в PDF. " + (error + " " + output).Trim());
            return await File.ReadAllBytesAsync(pdfPath, cancellationToken);
        }
        finally { try { Directory.Delete(temp, recursive: true); } catch { } }
    }

    private static string SafeFilePart(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((value ?? "").Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "Без_серийного_номера" : clean;
    }

    private sealed record OutputMetadata(Guid Id, string ProjectName, string SerialNumber);
}
