namespace Shop.Modules.Catalog.Contracts;

/// <summary>One page of products.</summary>
/// <param name="Items">Products on this page.</param>
/// <param name="Total">Total products matching the filter.</param>
/// <param name="Page">Page number, starting at 1.</param>
/// <param name="PageSize">Requested page size.</param>
public sealed record ProductPage(IReadOnlyList<ProductDto> Items, int Total, int Page, int PageSize);
