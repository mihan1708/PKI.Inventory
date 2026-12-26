namespace PKI.Inventory.Web.Services.Documents;

/// <summary>Filesystem-only archive maintenance. Does not touch database records.</summary>
public sealed class DocumentArchiveService(IWebHostEnvironment environment, IConfiguration configuration)
{
    public void RenameProjectFolder(string oldProjectName, string newProjectName)
    {
        var root = GetOutputDirectory();
        var source = Path.Combine(root, SafeFolder(oldProjectName));
        var destination = Path.Combine(root, SafeFolder(newProjectName));
        if (!Directory.Exists(source) || string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) return;
        if (!Directory.Exists(destination))
        {
            Directory.Move(source, destination);
            return;
        }
        // A previous archive may already exist under the target name. Merge it without deleting
        // documents; same project/serial/extension follows the agreed overwrite rule.
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target, overwrite: true);
        }
        Directory.Delete(source, recursive: true);
    }

    private string GetOutputDirectory()
    {
        var configured = configuration["DocumentExport:OutputDirectory"];
        if (string.IsNullOrWhiteSpace(configured)) return Path.Combine(environment.ContentRootPath, "App_Data", "GeneratedDocuments");
        return Path.IsPathFullyQualified(configured) ? Path.GetFullPath(configured) : Path.GetFullPath(Path.Combine(environment.ContentRootPath, configured));
    }

    private static string SafeFolder(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((value ?? "").Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "Без_названия" : clean;
    }
}
