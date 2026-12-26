namespace PKI.Inventory.Web.Data;

public sealed class PkiType
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public int Level { get; set; }
}

public sealed class Manufacturer
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class Country
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class ProductModel
{
    public Guid Id { get; set; }
    public Guid PkiTypeId { get; set; }
    public string Name { get; set; } = "";
    public Guid? ManufacturerId { get; set; }
    public Guid? CountryId { get; set; }
}

public sealed class Item
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ProductModelId { get; set; }
    public string Designation { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string? Note { get; set; }
}

public sealed class CompositionPosition
{
    public Guid Id { get; set; }
    public Guid ParentItemId { get; set; }
    public Guid? ChildItemId { get; set; }
    public string? DesignationSnapshot { get; set; }
    public string? TypeSnapshot { get; set; }
    public string? ModelSnapshot { get; set; }
    public string? ManufacturerSnapshot { get; set; }
    public string? CountrySnapshot { get; set; }
    public string? SerialSnapshot { get; set; }
    public int Quantity { get; set; }
    public string? Note { get; set; }
    public int PositionOrder { get; set; }
    public bool LinkMode { get; set; } = true;
}

public sealed class FinishedProduct
{
    public Guid Id { get; set; }
    public Guid ItemId { get; set; }
}
