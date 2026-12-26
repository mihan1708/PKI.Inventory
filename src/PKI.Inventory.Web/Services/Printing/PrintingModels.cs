namespace PKI.Inventory.Web.Services.Printing;

public enum PrintMode { SimpleA4, DuplexA4, BookletA4 }
public enum PrintJobStatus { Queued, Printing, SentToPrinter, Error, Cancelled }

public sealed record TemplatePrintSetting(string TemplateId, PrintMode? Mode);
public sealed record PrintSettings(string? PrinterName, IReadOnlyDictionary<string, PrintMode?> TemplateModes)
{
    public static PrintSettings Empty => new(null, new Dictionary<string, PrintMode?>(StringComparer.OrdinalIgnoreCase));
}
public sealed record PrintJob(Guid Id, string DocumentName, string DocumentPath, string PrinterName,
    PrintMode Mode, string PageSelection, int Copies, PrintJobStatus Status, string? Error,
    DateTime CreatedAt, DateTime? StartedAt = null, DateTime? CompletedAt = null, string? RequestedBy = null);
public sealed record PrintDocumentInfo(string FileName, string TemplateId, bool IsPdf);
