namespace Shop.Modules.Catalog.Data;

/// <summary>Stock on hand per product, table <c>catalog.stock</c>.</summary>
internal sealed class Stock
{
    public Guid ProductId { get; set; }

    public int OnHand { get; set; }

    public Product? Product { get; set; }
}
