namespace Shop.Modules.Catalog.Data;

/// <summary>A sellable product, table <c>catalog.products</c> (docs/ARCHITECTURE.md section 4).</summary>
internal sealed class Product
{
    public Guid Id { get; set; }

    public string Sku { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public decimal Price { get; set; }

    public string Currency { get; set; } = "VND";

    /// <summary>Incremented on every change; carried by <c>ProductUpserted</c> (P2.3).</summary>
    public int Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Stock? Stock { get; set; }
}
