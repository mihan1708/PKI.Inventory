namespace PKI.Inventory.Web.Data;

// Scoped to one Blazor circuit: the copied plan rows survive section navigation,
// but are isolated between connected users/sessions.
public sealed class CompositionClipboard
{
    public Guid ProjectId { get; private set; }
    public Guid SourceParentId { get; private set; }
    public List<CompositionClipboardRow> Rows { get; } = [];

    public void Set(Guid projectId, Guid sourceParentId, IEnumerable<CompositionClipboardRow> rows)
    {
        ProjectId = projectId;
        SourceParentId = sourceParentId;
        Rows.Clear();
        Rows.AddRange(rows);
    }

    public void Clear()
    {
        ProjectId = Guid.Empty;
        SourceParentId = Guid.Empty;
        Rows.Clear();
    }
}

public sealed class CompositionClipboardRow
{
    public string Designation { get; set; } = "";
    public string TypeName { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string ManufacturerName { get; set; } = "";
    public string CountryName { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public int Quantity { get; set; }
    public string Note { get; set; } = "";
    public bool LinkMode { get; set; } = true;
}
