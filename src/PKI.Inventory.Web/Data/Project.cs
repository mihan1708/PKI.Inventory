namespace PKI.Inventory.Web.Data;

public sealed class Project
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = "В работе";
    public string? ContractNumber { get; set; }
}
